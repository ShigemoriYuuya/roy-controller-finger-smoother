// File: gui/SteamVrStartup.cs
using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FingerSmootherGui;

/// <summary>
/// SteamVR の「起動時に自動で開くアプリ」への登録/解除。
/// SteamVR に同梱されている openvr_api.dll を動的に読み込み、
/// IVRApplications::AddApplicationManifest / SetApplicationAutoLaunch を呼ぶ（OpenVR公式の方法）。
/// </summary>
public static class SteamVrStartup
{
#if ROY_OWNER_PREVIEW
    public const string AppKey = "royfingersmoother.publicpreview.gui";
    private const string LaunchArgs = "--preview-device --minimized";
    private const string DisplayName = "Roy Finger Smoother (Preview)";
#else
    public const string AppKey = "royfingersmoother.gui";
    private const string LaunchArgs = "--minimized";
    private const string DisplayName = "Roy Controller Finger Smoother";
#endif

    private const int VRApplication_Utility = 4;
    private const int VRApplicationError_InvalidManifest = 107;
    private const string IVRApplicationsVersion = "IVRApplications_007";

    // IVRApplications_007 の関数テーブル上のインデックス（openvr.h v2.12.14 の宣言順）
    private const int FnAddApplicationManifest = 0;
    private const int FnRemoveApplicationManifest = 1;
    private const int FnSetApplicationAutoLaunch = 17;
    private const int FnGetApplicationAutoLaunch = 18;

    public static string ManifestPath => Path.Combine(ConfigStorage.ConfigDirectory, "roy_finger_smoother.vrmanifest");

    // ---- OpenVR P/Invoke (関数ポインタ経由) ----
    // エクスポート関数は VR_CALLTYPE (= __cdecl)、FnTable の関数は OPENVR_FNTABLE_CALLTYPE (= __stdcall)。
    // x64 ではどちらも同じ呼び出し規約になるが、ヘッダの定義に合わせて明示する。

    // openvr_api.dll は一度読み込んだらプロセス終了まで保持する
    // （VR_ShutdownInternal で IPC は切れるため、DLL 内部の後始末と FreeLibrary の競合を避ける）
    private static readonly object s_libLock = new();
    private static IntPtr s_lib = IntPtr.Zero;
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate uint VR_InitInternal2Fn(ref int peError, int eApplicationType, [MarshalAs(UnmanagedType.LPStr)] string? pStartupInfo);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void VR_ShutdownInternalFn();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr VR_GetGenericInterfaceFn([MarshalAs(UnmanagedType.LPStr)] string pchInterfaceVersion, ref int peError);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr VR_GetVRInitErrorAsEnglishDescriptionFn(int error);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int AddApplicationManifestFn([MarshalAs(UnmanagedType.LPUTF8Str)] string path, [MarshalAs(UnmanagedType.I1)] bool temporary);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int RemoveApplicationManifestFn([MarshalAs(UnmanagedType.LPUTF8Str)] string path);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int SetApplicationAutoLaunchFn([MarshalAs(UnmanagedType.LPStr)] string appKey, [MarshalAs(UnmanagedType.I1)] bool autoLaunch);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    [return: MarshalAs(UnmanagedType.I1)]
    private delegate bool GetApplicationAutoLaunchFn([MarshalAs(UnmanagedType.LPStr)] string appKey);

    /// <summary>
    /// SteamVR の設定ファイル (config/vrappconfig/&lt;appkey&gt;.vrappconfig) を読んで現在の状態を返す。
    /// OpenVR を初期化しないので、GUI 起動時に毎回呼んでも SteamVR を起こさない。
    /// </summary>
    public static bool IsEnabledCached()
    {
        try
        {
            foreach (var configDir in ReadOpenVrPaths("config"))
            {
                string path = Path.Combine(configDir, "vrappconfig", AppKey + ".vrappconfig");
                if (!File.Exists(path)) continue;
                var node = JsonNode.Parse(File.ReadAllText(path));
                return node?["autolaunch"]?.GetValue<bool>() == true;
            }
        }
        catch
        {
            // 読めなければ未設定扱い
        }
        return false;
    }

    /// <summary>
    /// Returns true if any trace of a SteamVR auto start registration exists, read from files only
    /// (our .vrmanifest, config/vrappconfig/&lt;appkey&gt;.vrappconfig, or the manifest listed in
    /// config/appconfig.json). Used by "--unregister-startup" to avoid starting vrserver when
    /// there is nothing to remove. Errors count as "registered" so cleanup is still attempted.
    /// </summary>
    public static bool IsRegisteredAnywhere()
    {
        try
        {
            if (File.Exists(ManifestPath)) return true;
            string manifestName = Path.GetFileName(ManifestPath);
            foreach (var configDir in ReadOpenVrPaths("config"))
            {
                if (File.Exists(Path.Combine(configDir, "vrappconfig", AppKey + ".vrappconfig"))) return true;
                string appConfig = Path.Combine(configDir, "appconfig.json");
                if (!File.Exists(appConfig)) continue;
                if (JsonNode.Parse(File.ReadAllText(appConfig))?["manifest_paths"] is JsonArray paths &&
                    paths.Any(p => p?.GetValue<string>()?.EndsWith(manifestName, StringComparison.OrdinalIgnoreCase) == true))
                {
                    return true;
                }
            }
            return false;
        }
        catch
        {
            return true;
        }
    }

    /// <summary>
    /// 自動起動が有効なのに、manifest に記録された exe がもう存在しない場合
    /// （exe を別フォルダへ移動・リネームした場合など）、現在の exe で manifest ファイルだけを書き直す。
    /// 記録された exe がまだ存在する場合は上書きしない（複数の exe を併用していても登録が勝手に切り替わらない。
    /// 切り替えたいときはチェックを OFF → ON すれば明示的に登録し直せる）。
    /// SteamVR は起動時に manifest を読み直すので、OpenVR を初期化しなくても次回から新しい場所で起動される。
    /// </summary>
    public static void RefreshManifestPathIfStale()
    {
        try
        {
            if (!IsEnabledCached()) return;
            string? exePath = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exePath) ||
                exePath.EndsWith("dotnet.exe", StringComparison.OrdinalIgnoreCase)) return;

            // Rewritten only when the file is missing or registers an exe that certainly no longer exists.
            // An unreadable file, or one naming another copy that exists, is left alone.
            var state = ReadRegisteredExe(out string? registered);
            bool stale = state == ManifestState.Missing ||
                         (state == ManifestState.Readable &&
                          !string.Equals(registered, exePath, StringComparison.OrdinalIgnoreCase) &&
                          App.BelongsToThisCopy(registered));
            if (stale)
            {
                TryWriteManifest(exePath, out _);
            }
        }
        catch
        {
            // 失敗しても既存の登録はそのまま（次回起動時に再試行）
        }
    }

    /// <summary>The exe recorded in our .vrmanifest, or null when there is no manifest.</summary>
    public enum ManifestState
    {
        /// <summary>There is no manifest file.</summary>
        Missing,
        /// <summary>The file was read and names an exe (in <c>exe</c>).</summary>
        Readable,
        /// <summary>The file exists (or could not be checked) but its exe could not be determined.</summary>
        Unreadable,
    }

    /// <summary>
    /// Reads which exe our manifest file registers. File.Exists returns false on access errors too, so
    /// "missing" is decided from the exception type: an unreadable file is never mistaken for a missing one.
    /// </summary>
    public static ManifestState ReadRegisteredExe(out string? exe)
    {
        exe = null;
        try
        {
            string text = File.ReadAllText(ManifestPath);
            exe = JsonNode.Parse(text)?["applications"]?[0]?["binary_path_windows"]?.GetValue<string>();
            return string.IsNullOrWhiteSpace(exe) ? ManifestState.Unreadable : ManifestState.Readable;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return ManifestState.Missing;
        }
        catch
        {
            exe = null;
            return ManifestState.Unreadable;
        }
    }

    /// <summary>The exe our manifest registers, or null if there is none or it cannot be determined.</summary>
    public static string? ReadRegisteredExe() =>
        ReadRegisteredExe(out string? exe) == ManifestState.Readable ? exe : null;

    /// <summary>Deletes our .vrmanifest file (best effort).</summary>
    public static void DeleteManifestFile()
    {
        try
        {
            if (File.Exists(ManifestPath)) File.Delete(ManifestPath);
        }
        catch
        {
        }
    }

    /// <summary>登録/解除を行う。時間がかかる場合があるのでUIスレッド外から呼ぶこと。</summary>
    public static bool TrySetEnabled(bool enable, out string? error)
    {
        error = null;
        string? exePath = Environment.ProcessPath;
        if (enable && (string.IsNullOrEmpty(exePath) ||
                       exePath.EndsWith("dotnet.exe", StringComparison.OrdinalIgnoreCase)))
        {
            error = Loc.Get("S.Msg.DotnetRun");
            return false;
        }

        string? runtimeDir = ReadOpenVrPaths("runtime").FirstOrDefault(d => File.Exists(Path.Combine(d, "bin", "win64", "openvr_api.dll")));
        if (runtimeDir == null)
        {
            error = Loc.Get("S.Svr.NoRuntime");
            return false;
        }

        // Turning on replaces the manifest file before SteamVR is asked to register it. If a later step fails,
        // the previous file (possibly another copy's registration) is put back, or our new file is removed.
        bool manifestReplaced = false;
        bool succeeded = false;
        string? previousManifest = null;
        bool hadPreviousManifest = false;
        if (enable)
        {
            try
            {
                previousManifest = File.ReadAllText(ManifestPath);
                hadPreviousManifest = true;
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
            }
            catch (Exception ex)
            {
                // Cannot tell what is there: do not overwrite something that might belong to another copy
                error = Loc.Format("S.Svr.ManifestWriteFailed", ex.Message);
                return false;
            }
            if (!TryWriteManifest(exePath!, out error)) return false;
            manifestReplaced = true;
        }

        IntPtr lib;
        bool initialized = false;
        VR_ShutdownInternalFn? shutdown = null;
        try
        {
            lock (s_libLock)
            {
                if (s_lib == IntPtr.Zero)
                {
                    s_lib = NativeLibrary.Load(Path.Combine(runtimeDir, "bin", "win64", "openvr_api.dll"));
                }
                lib = s_lib;
            }
            var init = GetExport<VR_InitInternal2Fn>(lib, "VR_InitInternal2");
            shutdown = GetExport<VR_ShutdownInternalFn>(lib, "VR_ShutdownInternal");
            var getIface = GetExport<VR_GetGenericInterfaceFn>(lib, "VR_GetGenericInterface");
            var describe = GetExport<VR_GetVRInitErrorAsEnglishDescriptionFn>(lib, "VR_GetVRInitErrorAsEnglishDescription");

            int initErr = 0;
            init(ref initErr, VRApplication_Utility, null);
            if (initErr != 0)
            {
                error = Loc.Format("S.Svr.ConnectFailed", Marshal.PtrToStringAnsi(describe(initErr)));
                return false;
            }
            initialized = true;

            int ifaceErr = 0;
            IntPtr table = getIface("FnTable:" + IVRApplicationsVersion, ref ifaceErr);
            if (table == IntPtr.Zero || ifaceErr != 0)
            {
                error = Loc.Format("S.Svr.NoInterface", Marshal.PtrToStringAnsi(describe(ifaceErr)));
                return false;
            }

            var setAuto = GetTableFn<SetApplicationAutoLaunchFn>(table, FnSetApplicationAutoLaunch);
            if (enable)
            {
                var add = GetTableFn<AddApplicationManifestFn>(table, FnAddApplicationManifest);
                // SteamVR reads the file in its own process; if another program still holds it, the read fails.
                // Wait until it can be read with normal sharing, and retry a few times.
                int[] retryDelaysMs = { 200, 500 };
                int addErr = 0;
                for (int attempt = 0; ; attempt++)
                {
                    WaitUntilReadable(ManifestPath, TimeSpan.FromSeconds(1));
                    addErr = add(ManifestPath, false);
                    if (addErr == 0) break;
                    ConfigStorage.Log($"SteamVR: AddApplicationManifest failed with {addErr} (attempt {attempt + 1}).");
                    if (attempt >= retryDelaysMs.Length) break;  // no wait after the last attempt
                    System.Threading.Thread.Sleep(retryDelaysMs[attempt]);
                }
                if (addErr != 0)
                {
                    error = Loc.Format("S.Svr.AddFailed", addErr);
                    if (AppDataVirtualization.IsVirtualized())
                    {
                        // Our AppData writes are redirected into another app's MSIX package, where SteamVR cannot see them.
                        error += "\n\n" + Loc.Get("S.Msg.Virtualized");
                    }
                    else if (addErr == VRApplicationError_InvalidManifest)
                    {
                        // 107 = InvalidManifest: vrserver could not open or parse the file.
                        error += "\n\n" + Loc.Get("S.Msg.ManifestUnreadable");
                    }
                    return false;
                }
                int autoErr = setAuto(AppKey, true);
                if (autoErr != 0)
                {
                    error = Loc.Format("S.Svr.SetFailed", autoErr);
                    return false;
                }
                var getAuto = GetTableFn<GetApplicationAutoLaunchFn>(table, FnGetApplicationAutoLaunch);
                if (!getAuto(AppKey))
                {
                    error = Loc.Get("S.Svr.NotEnabled");
                    return false;
                }
            }
            else
            {
                // Errors are logged, not fatal: when the app is not registered these calls fail harmlessly.
                // The result is decided by GetApplicationAutoLaunch below.
                int setErr = setAuto(AppKey, false);
                var remove = GetTableFn<RemoveApplicationManifestFn>(table, FnRemoveApplicationManifest);
                int removeErr = remove(ManifestPath);
                if (setErr != 0 || removeErr != 0)
                {
                    ConfigStorage.Log($"SteamVR: turning off returned SetApplicationAutoLaunch={setErr}, RemoveApplicationManifest={removeErr}.");
                }
                var getAuto = GetTableFn<GetApplicationAutoLaunchFn>(table, FnGetApplicationAutoLaunch);
                if (getAuto(AppKey))
                {
                    error = Loc.Get("S.Svr.DisableFailed");
                    return false;
                }
                // SteamVR no longer references the manifest: delete the file too, so nothing is left
                // behind (and IsRegisteredAnywhere() stays false for the uninstaller)
                try
                {
                    if (File.Exists(ManifestPath)) File.Delete(ManifestPath);
                }
                catch
                {
                }
            }
            succeeded = true;
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
        finally
        {
            if (initialized) shutdown?.Invoke();
            if (manifestReplaced && !succeeded) RestorePreviousManifest(hadPreviousManifest, previousManifest);
        }
    }

    private static void RestorePreviousManifest(bool hadPrevious, string? previous)
    {
        try
        {
            if (hadPrevious)
            {
                // Same as TryWriteManifest: write a temporary file, then replace in one step
                string tmpPath = ManifestPath + ".tmp";
                File.WriteAllText(tmpPath, previous!, new System.Text.UTF8Encoding(false));
                File.Move(tmpPath, ManifestPath, overwrite: true);
            }
            else
            {
                File.Delete(ManifestPath);
            }
        }
        catch (Exception ex)
        {
            ConfigStorage.Log($"SteamVR: could not restore the previous manifest file. {ex.GetType().Name}");
        }
    }

    /// <summary>Waits (up to the timeout) until the file can be opened for reading while allowing only other readers.</summary>
    private static void WaitUntilReadable(string path, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (true)
        {
            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (DateTime.UtcNow >= deadline) return;
                System.Threading.Thread.Sleep(100);
            }
        }
    }

    private static bool TryWriteManifest(string exePath, out string? error)
    {
        error = null;
        try
        {
            var manifest = new JsonObject
            {
                ["source"] = "builtin",
                ["applications"] = new JsonArray
                {
                    new JsonObject
                    {
                        ["app_key"] = AppKey,
                        ["launch_type"] = "binary",
                        ["binary_path_windows"] = exePath,
                        ["arguments"] = LaunchArgs,
                        // ダッシュボードオーバーレイ扱いにすると、SteamVR 設定の
                        // 「起動時に開くオーバーレイアプリ」一覧に表示され、自動起動の対象になる
                        ["is_dashboard_overlay"] = true,
                        ["strings"] = new JsonObject
                        {
                            ["en_us"] = new JsonObject
                            {
                                ["name"] = DisplayName,
                                ["description"] = "Finger tracking smoothing for Steam Frame controllers (Roy)"
                            },
                            ["ja_jp"] = new JsonObject
                            {
                                ["name"] = DisplayName,
                                ["description"] = "Steam Frame コントローラー（Roy）の指トラッキング補正"
                            }
                        }
                    }
                }
            };
            Directory.CreateDirectory(ConfigStorage.ConfigDirectory);
            // Plain UTF-8 (no \uXXXX escapes, no BOM), like SteamVR's own manifests.
            string json = manifest.ToJsonString(new JsonSerializerOptions
            {
                WriteIndented = true,
                Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
            });

            // Do not rewrite an identical file: a freshly written file is often held by antivirus software
            // for a moment, and SteamVR then fails to read it ("Unable to read manifest").
            try
            {
                if (File.Exists(ManifestPath) && File.ReadAllText(ManifestPath) == json) return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }

            // SteamVR が読み込み中に書きかけの内容を読まないよう、一時ファイル経由で置き換える
            string tmpPath = ManifestPath + ".tmp";
            File.WriteAllText(tmpPath, json, new System.Text.UTF8Encoding(false));
            File.Move(tmpPath, ManifestPath, overwrite: true);
            return true;
        }
        catch (Exception ex)
        {
            error = Loc.Format("S.Svr.ManifestWriteFailed", ex.Message);
            return false;
        }
    }

    /// <summary>%LOCALAPPDATA%\openvr\openvrpaths.vrpath から "runtime" / "config" の一覧を読む</summary>
    private static string[] ReadOpenVrPaths(string key)
    {
        try
        {
            string path = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "openvr", "openvrpaths.vrpath");
            if (!File.Exists(path)) return Array.Empty<string>();
            var arr = JsonNode.Parse(File.ReadAllText(path))?[key] as JsonArray;
            return arr?.Select(n => n?.GetValue<string>()).Where(s => !string.IsNullOrEmpty(s)).Select(s => s!).ToArray()
                   ?? Array.Empty<string>();
        }
        catch
        {
            return Array.Empty<string>();
        }
    }

    private static T GetExport<T>(IntPtr lib, string name) where T : Delegate =>
        Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(lib, name));

    private static T GetTableFn<T>(IntPtr table, int index) where T : Delegate =>
        Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(table, index * IntPtr.Size));
}

/// <summary>
/// Detects when this process runs inside another app's MSIX package (for example when it was started from a
/// Microsoft Store app's terminal). Windows then silently redirects NEW files and folders under %APPDATA% into
/// %LOCALAPPDATA%\Packages\(package)\LocalCache, and HKCU writes into a private registry, so SteamVR and
/// Windows never see the auto start registrations.
/// Only things that do not exist yet are redirected (writes into a real folder that already exists go to the
/// real disk), so the check creates a brand-new probe folder and asks where it really ended up.
/// </summary>
public static class AppDataVirtualization
{
    private const uint FILE_READ_ATTRIBUTES = 0x80;
    private const uint FILE_SHARE_ALL = 0x7;
    private const uint OPEN_EXISTING = 3;
    private const uint FILE_FLAG_BACKUP_SEMANTICS = 0x02000000;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFileW(
        string lpFileName, uint dwDesiredAccess, uint dwShareMode, IntPtr lpSecurityAttributes,
        uint dwCreationDisposition, uint dwFlagsAndAttributes, IntPtr hTemplateFile);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandleW(
        Microsoft.Win32.SafeHandles.SafeFileHandle hFile, System.Text.StringBuilder lpszFilePath, uint cchFilePath, uint dwFlags);

    private static bool? s_cached;

    public static bool IsVirtualized()
    {
        if (s_cached.HasValue) return s_cached.Value;
        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        if (string.IsNullOrEmpty(appData) || appData.Contains(@"\Packages\", StringComparison.OrdinalIgnoreCase))
        {
            return false;  // unusual setup; do not guess
        }
        string probe = Path.Combine(appData, $".RoyFingerSmoother_probe_{Environment.ProcessId}_{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(probe);
            string? finalPath = null;
            using (var handle = CreateFileW(probe, FILE_READ_ATTRIBUTES, FILE_SHARE_ALL, IntPtr.Zero,
                       OPEN_EXISTING, FILE_FLAG_BACKUP_SEMANTICS, IntPtr.Zero))
            {
                if (!handle.IsInvalid)
                {
                    var sb = new System.Text.StringBuilder(1024);
                    uint len = GetFinalPathNameByHandleW(handle, sb, (uint)sb.Capacity, 0);
                    if (len > 0 && len < sb.Capacity) finalPath = sb.ToString();
                }
            }
            if (finalPath == null) return false;  // not cached: a later call may succeed
            bool result = finalPath.Contains(@"\Packages\", StringComparison.OrdinalIgnoreCase) &&
                          finalPath.Contains(@"\LocalCache\", StringComparison.OrdinalIgnoreCase);
            s_cached = result;
            return result;
        }
        catch
        {
            return false;
        }
        finally
        {
            try
            {
                if (Directory.Exists(probe)) Directory.Delete(probe);
            }
            catch
            {
            }
        }
    }
}
