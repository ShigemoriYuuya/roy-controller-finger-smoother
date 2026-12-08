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
    public const string AppKey = "royfingersmoother.gui";

    private const int VRApplication_Utility = 4;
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

            string? registered = null;
            if (File.Exists(ManifestPath))
            {
                registered = JsonNode.Parse(File.ReadAllText(ManifestPath))?["applications"]?[0]?["binary_path_windows"]?.GetValue<string>();
            }
            if (string.IsNullOrEmpty(registered) ||
                (!string.Equals(registered, exePath, StringComparison.OrdinalIgnoreCase) && !File.Exists(registered)))
            {
                TryWriteManifest(exePath, out _);
            }
        }
        catch
        {
            // 失敗しても既存の登録はそのまま（次回起動時に再試行）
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

        if (enable)
        {
            if (!TryWriteManifest(exePath!, out error)) return false;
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
                int addErr = add(ManifestPath, false);
                if (addErr != 0)
                {
                    error = Loc.Format("S.Svr.AddFailed", addErr);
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
                setAuto(AppKey, false);  // 未登録の場合のエラーは無視し、下で結果を確認する
                var remove = GetTableFn<RemoveApplicationManifestFn>(table, FnRemoveApplicationManifest);
                remove(ManifestPath);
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
                        ["arguments"] = "--minimized",
                        // ダッシュボードオーバーレイ扱いにすると、SteamVR 設定の
                        // 「起動時に開くオーバーレイアプリ」一覧に表示され、自動起動の対象になる
                        ["is_dashboard_overlay"] = true,
                        ["strings"] = new JsonObject
                        {
                            ["en_us"] = new JsonObject
                            {
                                ["name"] = "Roy Controller Finger Smoother",
                                ["description"] = "Finger tracking smoothing for Steam Frame controllers (Roy)"
                            },
                            ["ja_jp"] = new JsonObject
                            {
                                ["name"] = "Roy Controller Finger Smoother",
                                ["description"] = "Steam Frame コントローラー（Roy）の指トラッキング補正"
                            }
                        }
                    }
                }
            };
            Directory.CreateDirectory(ConfigStorage.ConfigDirectory);
            // SteamVR が読み込み中に書きかけの内容を読まないよう、一時ファイル経由で置き換える
            string tmpPath = ManifestPath + ".tmp";
            File.WriteAllText(tmpPath, manifest.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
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
