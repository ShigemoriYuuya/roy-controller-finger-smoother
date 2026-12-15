// File: gui/App.xaml.cs
using System;
using System.Linq;
using System.Threading;
using System.Windows;

namespace FingerSmootherGui;

public partial class App : Application
{
#if ROY_OWNER_PREVIEW
    // Names and exit receipt are scoped by mode in OwnerPreview.cs.
#elif ROY_PREVIEW
    private const string SingleInstanceMutexName = @"Local\RoyFingerSmootherPreviewSingleInstance";
    private const string ActivateEventName = @"Local\RoyFingerSmootherPreviewActivate";
    private const string QuitEventName = @"Local\RoyFingerSmootherPreviewQuit";
#else
    private const string SingleInstanceMutexName = "Local\\RoyFingerSmootherSingleInstance";
    private const string ActivateEventName = "Local\\RoyFingerSmootherActivate";
    /// <summary>Signalled by "--quit" (used by the installer) to make a running instance exit cleanly.</summary>
    private const string QuitEventName = "Local\\RoyFingerSmootherQuit";

#endif
    private Mutex? _singleInstanceMutex;
    private bool _ownsMutex;
    private EventWaitHandle? _activateEvent;
    private RegisteredWaitHandle? _activateWait;
    private EventWaitHandle? _quitEvent;
    private RegisteredWaitHandle? _quitWait;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Follow the Windows language until config.json is loaded (MainWindow applies the saved setting).
        Loc.Apply(Loc.Auto);

        bool HasArg(string name) => e.Args.Any(a => a.Equals(name, StringComparison.OrdinalIgnoreCase));

#if ROY_PREVIEW
#if ROY_OWNER_DEMO_ONLY
        if (e.Args is not (["--preview-demo"] or ["--preview-demo", "--preview-root", _]))
        {
            Shutdown(2);
            return;
        }
#endif
        if (!PreviewOptions.Configure(e.Args))
        {
            Shutdown(2);
            return;
        }
#endif
        // ----- Installer / uninstaller switches (no window, no single-instance check) -----
        if (HasArg("--quit"))
        {
#if ROY_OWNER_PREVIEW
            Shutdown(RequestOwnerExit());
#else
            // Return only after the running instance has really exited, so the installer can replace
            // or delete RoyFingerSmoother.exe / .dll without a sharing violation.
            if (SignalNamedEvent(QuitEventName))
            {
                WaitForOtherInstancesToExit(TimeSpan.FromSeconds(5));
            }
            Shutdown(0);
#endif
            return;
        }
#if !ROY_PREVIEW
        if (HasArg("--unregister-startup"))
        {
            // Remove the auto start registrations that belong to this copy of the app (SteamVR and Windows).
            // A registration that points to another copy which still exists (for example a developer build next to
            // the installed one; both use the same AppKey / Run value name) is left alone.
            // Failures are ignored on purpose: the uninstaller must not stop because SteamVR is missing or the
            // app was never registered. OpenVR is only initialized when something is actually registered, and a
            // broken SteamVR install cannot hang the uninstaller longer than the timeout.
            // Only a manifest that names this exe (or an exe that no longer exists) is removed. An unreadable or
            // unidentifiable manifest is left alone: it may be another copy's. With no manifest file at all, a
            // registration SteamVR still lists is an orphan and is turned off.
            var state = SteamVrStartup.ReadRegisteredExe(out string? registeredExe);
            if (state == SteamVrStartup.ManifestState.Readable && BelongsToThisCopy(registeredExe))
            {
                bool turnedOff = true;
                if (SteamVrStartup.IsRegisteredAnywhere())
                {
                    try
                    {
                        var task = System.Threading.Tasks.Task.Run(() => SteamVrStartup.TrySetEnabled(false, out _));
                        turnedOff = task.Wait(TimeSpan.FromSeconds(8)) && task.Result;
                    }
                    catch
                    {
                        turnedOff = false;
                    }
                }
                if (turnedOff)
                {
                    SteamVrStartup.DeleteManifestFile();
                }
                else
                {
                    // SteamVR was not reachable in time (or refused): the file stays, so the registration is not left
                    // pointing at nothing, and a later "--unregister-startup" or the settings app can finish it.
                    ConfigStorage.Log("Uninstall: SteamVR auto start could not be turned off; the manifest file was kept.");
                }
            }
            else if (state == SteamVrStartup.ManifestState.Missing && SteamVrStartup.IsRegisteredAnywhere())
            {
                // The manifest path is shared by every copy, so with no file there is no other copy's file to
                // protect: SteamVR still lists a registration whose file is gone (for example after the settings
                // folder was deleted by hand). Turn it off so it is not left behind.
                try
                {
                    var task = System.Threading.Tasks.Task.Run(() => SteamVrStartup.TrySetEnabled(false, out _));
                    if (!(task.Wait(TimeSpan.FromSeconds(8)) && task.Result))
                    {
                        ConfigStorage.Log("Uninstall: an orphaned SteamVR auto start entry could not be turned off.");
                    }
                }
                catch
                {
                }
            }
            else if (state == SteamVrStartup.ManifestState.Unreadable)
            {
                ConfigStorage.Log("Uninstall: the SteamVR manifest file could not be read; it was left alone.");
            }
            // Windows auto start entry left by an older version (1.0.1 or earlier)
            FingerSmootherGui.MainWindow.RemoveLegacyAutoStartIfOwned();
            Shutdown(0);
            return;
        }

#endif
        _singleInstanceMutex = new Mutex(true, SingleInstanceMutexName, out bool createdNew);
        _ownsMutex = createdNew;
        bool startMinimized = HasArg("--minimized");

        if (!createdNew && startMinimized)
        {
            // Started twice by auto start (Windows / SteamVR): exit silently
            Shutdown();
            return;
        }

        if (!createdNew)
        {
            // Ask the running instance to bring its window to the front
            // (so the user does not have to find the small tray icon while wearing the headset)
            if (!SignalNamedEvent(ActivateEventName))
            {
                MessageBox.Show(
                    Loc.Get("S.Msg.AlreadyRunning"),
                    Loc.Get("S.AppName"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
            Shutdown();
            return;
        }

#if ROY_OWNER_PREVIEW && !ROY_OWNER_DEMO_ONLY
        if (!PreviewOptions.Isolated && !PreviewImport.Prepare(startMinimized))
        {
            Shutdown(2);
            return;
        }
#endif
        SharedMemoryClient shm;
        try
        {
            shm = new SharedMemoryClient();
        }
        catch (UnauthorizedAccessException)
        {
            MessageBox.Show(
                Loc.Get("S.Msg.ShmAccessDenied"),
                Loc.Get("S.AppName"),
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            Shutdown(1);
            return;
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                Loc.Format("S.Msg.ShmInitFailed", ex.Message),
                Loc.Get("S.AppName"),
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            Shutdown(1);
            return;
        }

        var mainWindow = new MainWindow(startMinimized, shm);
        MainWindow = mainWindow;
        if (!startMinimized)
        {
#if ROY_OWNER_PREVIEW
            if (!PreviewOptions.Isolated) { mainWindow.Show(); mainWindow.OpenAssist(); }
            else if (PreviewOptions.Demo) mainWindow.OpenAssist();
            else
#endif
                mainWindow.Show();
        }

        _activateEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ActivateEventName);
        _activateWait = ThreadPool.RegisterWaitForSingleObject(
            _activateEvent,
            (_, _) => Dispatcher.BeginInvoke(() => {
                (MainWindow as MainWindow)?.ShowAndActivate();
#if ROY_OWNER_PREVIEW
                if (!PreviewOptions.Isolated) mainWindow.OpenAssist();
#endif
            }),
            null,
            Timeout.Infinite,
            executeOnlyOnce: false);

        _quitEvent = new EventWaitHandle(false, EventResetMode.AutoReset, QuitEventName);
        _quitWait = ThreadPool.RegisterWaitForSingleObject(
            _quitEvent,
            (_, _) => Dispatcher.BeginInvoke(() => (MainWindow as MainWindow)?.ExitApplication()),
            null,
            Timeout.Infinite,
            executeOnlyOnce: true);
#if ROY_OWNER_PREVIEW
        PublishOwnerProcess();
        if (PreviewOptions.Isolated)
        {
            long hwnd = new System.Windows.Interop.WindowInteropHelper(mainWindow).EnsureHandle().ToInt64();
            using var ready = new System.IO.FileStream(System.IO.Path.Combine(PreviewOptions.Settings, "owner-ready.json"),
                System.IO.FileMode.CreateNew, System.IO.FileAccess.Write);
            System.Text.Json.JsonSerializer.Serialize(ready, new { hwnd });
        }
#endif
    }

    /// <summary>
    /// True if a registration recorded for <paramref name="registeredExe"/> may be removed by this copy:
    /// this exe itself, or an exe that certainly no longer exists (an orphan). Anything that cannot be decided
    /// (nothing recorded, an invalid path, an exe that cannot be checked) is false: it may be another copy's.
    /// </summary>
    internal static bool BelongsToThisCopy(string? registeredExe)
    {
        if (string.IsNullOrWhiteSpace(registeredExe)) return false;
        string? self = Environment.ProcessPath;
        try
        {
            string registeredFull = System.IO.Path.GetFullPath(registeredExe);
            if (!string.IsNullOrEmpty(self) &&
                string.Equals(registeredFull, System.IO.Path.GetFullPath(self), StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
            // File.Exists is also false when the file cannot be accessed; only "not found" counts as an orphan
            System.IO.File.GetAttributes(registeredFull);
            return false;  // another copy that exists
        }
        catch (Exception ex) when (ex is System.IO.FileNotFoundException or System.IO.DirectoryNotFoundException)
        {
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool SignalNamedEvent(string name)
    {
        try
        {
            using var ev = EventWaitHandle.OpenExisting(name);
            return ev.Set();
        }
        catch
        {
            return false;
        }
    }

    private static void WaitForOtherInstancesToExit(TimeSpan timeout)
    {
        using var self = System.Diagnostics.Process.GetCurrentProcess();
        var deadline = DateTime.UtcNow + timeout;
        foreach (var proc in System.Diagnostics.Process.GetProcessesByName(self.ProcessName))
        {
            using (proc)
            {
                try
                {
                    if (proc.Id == self.Id || proc.SessionId != self.SessionId) continue;
                    var remaining = deadline - DateTime.UtcNow;
                    if (remaining <= TimeSpan.Zero) break;
                    proc.WaitForExit((int)remaining.TotalMilliseconds);
                }
                catch
                {
                    // Access denied or already gone: nothing to wait for
                }
            }
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
#if ROY_OWNER_PREVIEW
        if (MainWindow is MainWindow window && window.OwnerExitCode != 0)
            e.ApplicationExitCode = window.OwnerExitCode;
        result?.Write(4, e.ApplicationExitCode);
        result?.Dispose();
        resultMap?.Dispose();
#endif
        _activateWait?.Unregister(null);
        _activateEvent?.Dispose();
        _quitWait?.Unregister(null);
        _quitEvent?.Dispose();
        if (_singleInstanceMutex != null)
        {
            if (_ownsMutex)
            {
                try { _singleInstanceMutex.ReleaseMutex(); } catch { }
            }
            _singleInstanceMutex.Dispose();
        }
        base.OnExit(e);
    }
}
