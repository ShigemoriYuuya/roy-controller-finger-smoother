// File: gui/App.xaml.cs
using System;
using System.Linq;
using System.Threading;
using System.Windows;

namespace FingerSmootherGui;

public partial class App : Application
{
    private const string SingleInstanceMutexName = "Local\\RoyFingerSmootherSingleInstance";
    private const string ActivateEventName = "Local\\RoyFingerSmootherActivate";
    /// <summary>Signalled by "--quit" (used by the installer) to make a running instance exit cleanly.</summary>
    private const string QuitEventName = "Local\\RoyFingerSmootherQuit";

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

        // ----- Installer / uninstaller switches (no window, no single-instance check) -----
        if (HasArg("--quit"))
        {
            // Return only after the running instance has really exited, so the installer can replace
            // or delete RoyFingerSmoother.exe / .dll without a sharing violation.
            if (SignalNamedEvent(QuitEventName))
            {
                WaitForOtherInstancesToExit(TimeSpan.FromSeconds(5));
            }
            Shutdown(0);
            return;
        }
        if (HasArg("--unregister-startup"))
        {
            // Remove the auto start registrations that belong to this copy of the app (SteamVR and Windows).
            // A registration that points to another copy which still exists (for example a developer build next to
            // the installed one; both use the same AppKey / Run value name) is left alone.
            // Failures are ignored on purpose: the uninstaller must not stop because SteamVR is missing or the
            // app was never registered. OpenVR is only initialized when something is actually registered, and a
            // broken SteamVR install cannot hang the uninstaller longer than the timeout.
            if (BelongsToThisCopy(SteamVrStartup.ReadRegisteredExe()))
            {
                if (SteamVrStartup.IsRegisteredAnywhere())
                {
                    try
                    {
                        System.Threading.Tasks.Task.Run(() => SteamVrStartup.TrySetEnabled(false, out _))
                            .Wait(TimeSpan.FromSeconds(8));
                    }
                    catch
                    {
                    }
                }
                // Also when SteamVR could not be reached: the file is ours (the installer no longer deletes it blindly).
                SteamVrStartup.DeleteManifestFile();
            }
            // Windows auto start entry left by an older version (1.0.1 or earlier)
            FingerSmootherGui.MainWindow.RemoveLegacyAutoStartIfOwned();
            Shutdown(0);
            return;
        }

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
            mainWindow.Show();
        }

        _activateEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ActivateEventName);
        _activateWait = ThreadPool.RegisterWaitForSingleObject(
            _activateEvent,
            (_, _) => Dispatcher.BeginInvoke(() => (MainWindow as MainWindow)?.ShowAndActivate()),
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
    }

    /// <summary>
    /// True if a registration recorded for <paramref name="registeredExe"/> may be removed by this copy:
    /// nothing recorded, this exe itself, or an exe that no longer exists (an orphan).
    /// </summary>
    internal static bool BelongsToThisCopy(string? registeredExe)
    {
        if (string.IsNullOrEmpty(registeredExe)) return true;
        string? self = Environment.ProcessPath;
        try
        {
            if (!string.IsNullOrEmpty(self) && string.Equals(
                    System.IO.Path.GetFullPath(registeredExe), System.IO.Path.GetFullPath(self), StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
            return !System.IO.File.Exists(registeredExe);
        }
        catch
        {
            return true;  // an unreadable path cannot belong to another working copy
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
