// File: gui/MainWindow.xaml.cs
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using Drawing = System.Drawing;
using WinForms = System.Windows.Forms;

namespace FingerSmootherGui;

public partial class MainWindow : Window
{
#if !ROY_PREVIEW
    // Windows auto start (HKCU Run) was removed in 1.0.2; SteamVR auto start covers the use case, and a Run entry
    // written from a sandboxed process (MSIX virtualization) silently never worked. Only clean-up code remains.
    private const string RunRegistryKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunAppValueName = "RoyControllerFingerSmoother";

#endif
    private readonly SharedMemoryClient _shm;
    private readonly DispatcherTimer _statusTimer;
    private readonly DispatcherTimer _saveDebounceTimer;
    private readonly DispatcherTimer _saveFeedbackTimer;
    private readonly WinForms.NotifyIcon _trayIcon;
    private readonly WinForms.ToolStripMenuItem _trayToggleItem;
    private readonly WinForms.ToolStripMenuItem _trayPresetMenu;

    /// <summary>プリセットのコンボボックスで「＊カスタム」一時項目を表す Tag</summary>
    private const string CustomPresetTag = "custom";
    private bool _suppressPresetEvents;
    private string _presetUiSignature = "";

    private readonly WinForms.ToolStripMenuItem _trayOpenItem;
    private readonly WinForms.ToolStripMenuItem _trayExitItem;
    private int _statusState;
    private string _statusIfaceInfo = "";

    private ConfigJsonModel _config;
    private bool _suppressUiEvents;
    private bool _isExplicitExit;
    private bool _cleanedUp;

    /// <summary>
    /// config.json could not be read: the defaults on screen must never be written over the user's file.
    /// Nothing is saved and nothing is sent to the driver until the user changes a value on purpose.
    /// </summary>
    private bool _isProtectedMode;
    /// <summary>The values changed since the last successful save (also true while a debounced save is pending).</summary>
    private bool _hasUnsavedChanges;
    /// <summary>Result of the start-up load that still has to be shown to the user (protected mode or a broken file).</summary>
    private ConfigLoadResult? _pendingLoadNotice;
    private int _protectedRecheckTicks;
    /// <summary>
    /// The start-up warning is open. The quiet re-check is paused meanwhile, so the app cannot silently start
    /// saving while the dialog still says "Continue without saving" (the dialog has its own Retry button).
    /// </summary>
    private bool _isProblemDialogOpen;

    private uint _lastHeartbeat;
    private uint _lastSkeletonHits;
    private int _currentIconState = -1;

    private readonly FingerCard _indexCard;
    private readonly FingerCard _middleCard;
    private readonly FingerCard _thumbCard;
    private readonly FingerCard _ringCard;
    private readonly FingerCard _pinkyCard;
    private readonly FingerCard _auxCard;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    public MainWindow(bool startMinimized, SharedMemoryClient shm)
    {
        InitializeComponent();

        var load = ConfigStorage.Load();
        _config = load.Model;
        _isProtectedMode = load.Status == ConfigLoadStatus.Unreadable;
#if ROY_OWNER_PREVIEW
        // A backup of broken JSON is not a usable preset.
        _isProtectedMode |= load.Status == ConfigLoadStatus.Corrupt;
#endif
        ConfigStorage.WritesBlocked = _isProtectedMode;
        if (load.Status is ConfigLoadStatus.Unreadable or ConfigLoadStatus.Corrupt)
        {
            _pendingLoadNotice = load;
        }
        _shm = shm;
        Loc.Apply(_config.Language);

        _indexCard = new FingerCard("S.Finger.Index.Title", "S.Finger.Index.Desc");
        _middleCard = new FingerCard("S.Finger.Middle.Title", "S.Finger.Middle.Desc");
        _thumbCard = new FingerCard("S.Finger.Thumb.Title", "S.Finger.Thumb.Desc");
        _ringCard = new FingerCard("S.Finger.Ring.Title", "S.Finger.Ring.Desc");
        _pinkyCard = new FingerCard("S.Finger.Pinky.Title", "S.Finger.Pinky.Desc");
        _auxCard = new FingerCard(
            "S.Finger.Aux.Title",
            "S.Finger.Aux.Desc",
            showQuickPresets: false,
            showSliders: false);

        _indexCard.ValueChanged += v => UpdateFinger((h, val) => h.Index = val, v);
        _middleCard.ValueChanged += v => UpdateFinger((h, val) => h.Middle = val, v);
        _thumbCard.ValueChanged += v => UpdateFinger((h, val) => h.Thumb = val, v);
        _ringCard.ValueChanged += v => UpdateFinger((h, val) => h.Ring = val, v);
        _pinkyCard.ValueChanged += v => UpdateFinger((h, val) => h.Pinky = val, v);
        _auxCard.ValueChanged += v => UpdateFinger((h, val) => h.Aux = val, v);

        PrimaryFingersGrid.Children.Add(_indexCard);
        PrimaryFingersGrid.Children.Add(_middleCard);

        SecondaryFingersGrid.Children.Add(_thumbCard);
        SecondaryFingersGrid.Children.Add(_ringCard);
        SecondaryFingersGrid.Children.Add(_pinkyCard);
        SecondaryFingersGrid.Children.Add(_auxCard);

        // システムトレイ構築
        var menu = new WinForms.ContextMenuStrip();
        _trayOpenItem = new WinForms.ToolStripMenuItem();
        _trayOpenItem.Click += (_, _) => ShowAndActivate();
        menu.Items.Add(_trayOpenItem);

        _trayToggleItem = new WinForms.ToolStripMenuItem()
        {
            CheckOnClick = true,
            Checked = _config.MasterEnabled
        };
        _trayToggleItem.Click += (_, _) =>
        {
            _config.MasterEnabled = _trayToggleItem.Checked;
            SyncUiFromConfig();
            PushAndScheduleSave();
        };
        menu.Items.Add(_trayToggleItem);

        // ユーザープリセットの追加・名前変更に追従するよう、開くたびに作り直す
        _trayPresetMenu = new WinForms.ToolStripMenuItem();
        _trayPresetMenu.DropDownOpening += (_, _) => RebuildTrayPresetMenu();
        menu.Items.Add(_trayPresetMenu);

        menu.Items.Add(new WinForms.ToolStripSeparator());
        _trayExitItem = new WinForms.ToolStripMenuItem();
        _trayExitItem.Click += (_, _) => ExitApplication();
        menu.Items.Add(_trayExitItem);
        UpdateTrayTexts();

        _trayIcon = new WinForms.NotifyIcon
        {
            Text = "Roy Controller Finger Smoother",
            Visible = true,
            ContextMenuStrip = menu
        };
        SetTrayIconState(0);
        _trayIcon.MouseClick += (_, e) =>
        {
            if (e.Button == WinForms.MouseButtons.Left)
            {
                if (IsVisible && WindowState != WindowState.Minimized)
                {
                    Hide();
                }
                else
                {
                    ShowAndActivate();
                }
            }
        };

        _saveDebounceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
        _saveDebounceTimer.Tick += (_, _) =>
        {
            _saveDebounceTimer.Stop();
            // 失敗しても共有メモリへの反映は済んでいるため、次回変更時の再保存に任せる
            if (!TrySaveConfig(out string? err))
            {
                Debug.WriteLine($"[RoyFingerSmoother] Debounced save failed: {err}");
            }
        };

        _saveFeedbackTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1500) };
        _saveFeedbackTimer.Tick += (_, _) =>
        {
            _saveFeedbackTimer.Stop();
            SaveButton.SetResourceReference(ContentProperty, "S.Footer.Save");
            SaveButton.ToolTip = null;
        };

        _statusTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
        _statusTimer.Tick += (_, _) => PollDriverStatus();
        _statusTimer.Start();

        Application.Current.SessionEnding += OnSessionEnding;

#if ROY_PREVIEW
        _preview = new PreviewHost(this, MainTabs, _shm);
#if ROY_OWNER_PREVIEW
        _trayIcon.Text = PreviewOptions.Demo ? "Roy Owner.3 • DEMO" :
            PreviewOptions.Isolated ? "Roy Owner.3 • IPC TEST" : "Roy Owner.3";
        if (!PreviewOptions.Isolated) _trayIcon.Text = "Roy Finger Smoother (Preview)";
#else
        _trayIcon.Text = "Roy Finger Smoother • Preview";
#endif
#if ROY_OWNER_PREVIEW && !ROY_OWNER_DEMO_ONLY
        if (!PreviewOptions.Isolated) SteamVrStartup.RefreshManifestPathIfStale();
        else
#endif
            SteamVrStartupCheck.Visibility = StartupNote.Visibility = Visibility.Collapsed;
#else
        // Windows auto start was removed in 1.0.2: drop an entry left by an older version (only our own)
        RemoveLegacyAutoStartIfOwned();
        // exe を移動した場合でも SteamVR の自動起動が壊れないよう、登録済みのパスを現在の exe に合わせる
        SteamVrStartup.RefreshManifestPathIfStale();
#endif
        SyncStartupChecks();
        SyncUiFromConfig();
        SyncLanguageCombo();
        RefreshPresetUi();
        RebuildUserPresetList(null);
        RebuildTrayPresetMenu();
        Loc.LanguageChanged += OnLanguageChanged;
        ApplyProtectedModeUi();
        // In protected mode the driver keeps the values it read from config.json itself; the defaults shown here are not sent.
        if (!_isProtectedMode)
        {
            _shm.PushConfig(_config);
        }

        // The first time the window is really shown (right away, or later from the tray when started with --minimized),
        // tell the user about a load problem. A modal dialog at a hidden start-up would block the app and be invisible in VR.
        ContentRendered += (_, _) => Dispatcher.BeginInvoke(ShowPendingLoadNotice, DispatcherPriority.Background);

        if (startMinimized)
        {
            Hide();
        }
    }

    private HandJsonModel ActiveHand =>
        (_config.LinkLeftRight || HandSelectorCombo.SelectedIndex == 0) ? _config.Left : _config.Right;

    private void SyncUiFromConfig()
    {
        _suppressUiEvents = true;
        MasterEnabledCheck.IsChecked = _config.MasterEnabled;
        _trayToggleItem.Checked = _config.MasterEnabled;
        LinkLeftRightCheck.IsChecked = _config.LinkLeftRight;
        HandSelectorCombo.IsEnabled = !_config.LinkLeftRight;

        var hand = ActiveHand;
        _indexCard.LoadFrom(hand.Index);
        _middleCard.LoadFrom(hand.Middle);
        _thumbCard.LoadFrom(hand.Thumb);
        _ringCard.LoadFrom(hand.Ring);
        _pinkyCard.LoadFrom(hand.Pinky);
        _auxCard.LoadFrom(hand.Aux);
        _suppressUiEvents = false;
    }

    private void UpdateFinger(Action<HandJsonModel, FingerJsonModel> setter, FingerJsonModel value)
    {
        if (_suppressUiEvents) return;
        if (_config.LinkLeftRight)
        {
            setter(_config.Left, value.Clone());
            setter(_config.Right, value.Clone());
        }
        else
        {
            setter(ActiveHand, value.Clone());
        }
        PushAndScheduleSave();
        RefreshPresetUi();
    }

    private void PushAndScheduleSave()
    {
#if ROY_OWNER_PREVIEW
        if (!_config.MasterEnabled) _preview?.EmergencyStop();
        // An edit sends the entire payload, including every unrelated default.
        if (_isProtectedMode) return;
#else
        // Also in protected mode: the user changed a value on purpose, so it is applied for this session (but never saved).
#endif
        _shm.PushConfig(_config);
        ScheduleSave();
    }

    private void ScheduleSave()
    {
        _hasUnsavedChanges = true;
        _saveDebounceTimer.Stop();
        if (!_isProtectedMode)
        {
            _saveDebounceTimer.Start();
        }
    }

    /// <summary>The only way the window writes config.json. Refuses in protected mode.</summary>
    private bool TrySaveConfig(out string? error)
    {
        if (_isProtectedMode)
        {
            error = Loc.Get("S.Protected.Banner");
            return false;
        }
        if (!ConfigStorage.TrySave(_config, out error))
        {
#if ROY_OWNER_PREVIEW
            _smoothingSaveFailed = true;
            _preview?.EmergencyStop();
#endif
            // Remember it, so the exit path tries again (also for preset edits that did not go through ScheduleSave).
            _hasUnsavedChanges = true;
            return false;
        }
#if ROY_OWNER_PREVIEW
        _smoothingSaveFailed = false;
#endif
        _hasUnsavedChanges = false;
        return true;
    }

    // -------------------------------------------------------------------------
    // Protected mode (config.json could not be read)
    // -------------------------------------------------------------------------

    private void ApplyProtectedModeUi()
    {
        ProtectedBanner.Visibility = _isProtectedMode ? Visibility.Visible : Visibility.Collapsed;
        SaveButton.SetResourceReference(ContentProperty, _isProtectedMode ? "S.Footer.Reload" : "S.Footer.Save");
#if ROY_OWNER_PREVIEW
        MasterEnabledCheck.IsEnabled = LinkLeftRightCheck.IsEnabled = PresetCombo.IsEnabled =
            PrimaryFingersGrid.IsEnabled = SecondaryFingersGrid.IsEnabled = LanguageCombo.IsEnabled =
            _trayToggleItem.Enabled = _trayPresetMenu.Enabled = !_isProtectedMode;
#endif
        SaveNewPresetButton.IsEnabled = !_isProtectedMode;
        ResetButton.IsEnabled = !_isProtectedMode;
        _presetUiSignature = "";
        RefreshPresetUi();
        UpdateManageButtons();
    }

    /// <summary>Tries to read config.json again; on success leaves protected mode and shows the real settings.</summary>
    private bool TryLeaveProtectedMode(bool retry)
    {
        if (!_isProtectedMode) return true;
        var load = ConfigStorage.Load(retry);
#if ROY_OWNER_PREVIEW
        if (load.Status != ConfigLoadStatus.Loaded) return false;
#else
        if (load.Status == ConfigLoadStatus.Unreadable) return false;
#endif

        ConfigStorage.Log($"Protected mode ended ({load.Status}).");
        _config = load.Model;
        _isProtectedMode = false;
        ConfigStorage.WritesBlocked = false;
        _hasUnsavedChanges = false;
        _pendingLoadNotice = load.Status == ConfigLoadStatus.Corrupt ? load : null;

        Loc.Apply(_config.Language);
        _suppressUiEvents = true;
        HandSelectorCombo.SelectedIndex = 0;
        _suppressUiEvents = false;
        SyncUiFromConfig();
        SyncLanguageCombo();
        RebuildUserPresetList(null);
        RebuildTrayPresetMenu();
        ApplyProtectedModeUi();
        _shm.PushConfig(_config);
        if (_pendingLoadNotice != null && IsVisible)
        {
            Dispatcher.BeginInvoke(ShowPendingLoadNotice, DispatcherPriority.Background);
        }
        return true;
    }

    private void ShowPendingLoadNotice()
    {
        var notice = _pendingLoadNotice;
        if (notice == null || !IsVisible || _cleanedUp) return;
        _pendingLoadNotice = null;

        if (notice.Status == ConfigLoadStatus.Corrupt)
        {
            MessageBox.Show(this, Loc.Format("S.Msg.CorruptBackedUp", notice.BackupFileName, notice.Error),
                Loc.Get("S.AppName"), MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (!_isProtectedMode) return;  // already recovered in the background
        _isProblemDialogOpen = true;
        try
        {
            while (true)
            {
                var dialog = new ConfigProblemDialog(this, notice.Error);
                dialog.ShowDialog();
                switch (dialog.Choice)
                {
                    case ConfigProblemChoice.Retry:
                        if (TryLeaveProtectedMode(retry: true)) return;
                        continue;
                    case ConfigProblemChoice.Exit:
                        ExitApplication();
                        return;
                    default:
                        return;  // keep running in protected mode
                }
            }
        }
        finally
        {
            _isProblemDialogOpen = false;
        }
    }

    private void PollDriverStatus()
    {
        // In protected mode, quietly check again about every 3 s (single attempt, no waiting).
        // Not after the user changed values here, so their temporary values are not replaced under their hands.
        if (_isProtectedMode && !_isProblemDialogOpen && !_hasUnsavedChanges && ++_protectedRecheckTicks >= 4)
        {
            _protectedRecheckTicks = 0;
            TryLeaveProtectedMode(retry: false);
        }

        var status = _shm.ReadDriverStatus();
        bool driverAlive = status.DriverHeartbeat != _lastHeartbeat;
        bool receivingFingers = status.SkeletonHookHits != _lastSkeletonHits;
        _lastHeartbeat = status.DriverHeartbeat;
        _lastSkeletonHits = status.SkeletonHookHits;

        var ifaceParts = new System.Collections.Generic.List<string>(3);
        if ((status.HookedInterfaceMask & 1u) != 0) ifaceParts.Add("v003");
        if ((status.HookedInterfaceMask & 2u) != 0) ifaceParts.Add("v004");
        if ((status.HookedInterfaceMask & 4u) != 0) ifaceParts.Add("v005");
        string ifaceInfo = string.Join("+", ifaceParts);

        _statusIfaceInfo = ifaceInfo;
        _statusState = (driverAlive && receivingFingers) ? 2 : driverAlive ? 1 : 0;
        RenderStatus();
        SetTrayIconState(_statusState);
    }

    /// <summary>Draws the status badge from the last polled state (also used when the language changes).</summary>
    private void RenderStatus()
    {
        switch (_statusState)
        {
            case 2:
                StatusText.Text = Loc.Format("S.Status.Active", _statusIfaceInfo);
                StatusBadge.Background = new SolidColorBrush(Color.FromRgb(0, 255, 0));
                break;
            case 1:
                StatusText.Text = Loc.Format("S.Status.Waiting", _statusIfaceInfo);
                StatusBadge.Background = new SolidColorBrush(Color.FromRgb(255, 255, 0));
                break;
            default:
                StatusText.Text = Loc.Get("S.Status.Disconnected");
                StatusBadge.Background = new SolidColorBrush(Color.FromRgb(192, 192, 192));
                break;
        }
    }

    // -------------------------------------------------------------------------
    // Language
    // -------------------------------------------------------------------------

    private void UpdateTrayTexts()
    {
        _trayOpenItem.Text = Loc.Get("S.Tray.Open");
        _trayToggleItem.Text = Loc.Get("S.Master");
        _trayPresetMenu.Text = Loc.Get("S.Tray.Presets");
        _trayExitItem.Text = Loc.Get("S.Tray.Exit");
    }

    private void SyncLanguageCombo()
    {
        _suppressUiEvents = true;
        foreach (var item in LanguageCombo.Items)
        {
            if (item is ComboBoxItem { Tag: string tag } cbi && tag == _config.Language)
            {
                LanguageCombo.SelectedItem = cbi;
            }
        }
        _suppressUiEvents = false;
    }

    private void OnLanguageSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressUiEvents || !IsLoaded) return;
        if (LanguageCombo.SelectedItem is not ComboBoxItem { Tag: string tag } || tag == _config.Language) return;
        _config.Language = tag;
        Loc.Apply(tag);
        ScheduleSave();
    }

    /// <summary>XAML follows automatically via DynamicResource; refresh the texts that code sets directly.</summary>
    private void OnLanguageChanged()
    {
        UpdateTrayTexts();
        RenderStatus();
        RebuildTrayPresetMenu();
        _presetUiSignature = "";
        RefreshPresetUi();
    }

    private void SetTrayIconState(int state)
    {
        if (_currentIconState == state) return;
        _currentIconState = state;

        Drawing.Color color = state switch
        {
            2 => Drawing.Color.FromArgb(46, 204, 113), // 緑: 補正動作中
            1 => Drawing.Color.FromArgb(241, 196, 15), // 黄: SteamVR接続済
            _ => Drawing.Color.FromArgb(149, 165, 166) // 灰: 未接続
        };

        using var bmp = new Drawing.Bitmap(16, 16);
        using (var g = Drawing.Graphics.FromImage(bmp))
        {
            g.SmoothingMode = Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.Clear(Drawing.Color.Transparent);
            using var brush = new Drawing.SolidBrush(color);
            using var pen = new Drawing.Pen(Drawing.Color.White, 1.5f);
            g.FillEllipse(brush, 2, 2, 12, 12);
            g.DrawEllipse(pen, 2, 2, 12, 12);
        }

        IntPtr hIcon = bmp.GetHicon();
        var oldIcon = _trayIcon.Icon;
        using (var tempIcon = Drawing.Icon.FromHandle(hIcon))
        {
            _trayIcon.Icon = (Drawing.Icon)tempIcon.Clone();
        }
        DestroyIcon(hIcon);
        oldIcon?.Dispose();
    }


    /// <summary>自動起動のチェック表示を実際の登録状態に合わせる（SteamVR 側 UI での変更も反映）</summary>
    private void SyncStartupChecks()
    {
#if ROY_OWNER_PREVIEW && !ROY_OWNER_DEMO_ONLY
        if (PreviewOptions.Isolated) return;
#endif
#if !ROY_PREVIEW || (ROY_OWNER_PREVIEW && !ROY_OWNER_DEMO_ONLY)
        bool prev = _suppressUiEvents;
        _suppressUiEvents = true;
        if (SteamVrStartupCheck.IsEnabled)  // 登録処理の実行中は上書きしない
        {
            SteamVrStartupCheck.IsChecked = SteamVrStartup.IsEnabledCached();
        }
        _suppressUiEvents = prev;
#endif
    }

    public void ShowAndActivate()
    {
        if (_isProtectedMode && !_isProblemDialogOpen && !_hasUnsavedChanges)
        {
            TryLeaveProtectedMode(retry: false);
        }
        SyncStartupChecks();
        Show();
        WindowState = WindowState.Normal;
        Activate();
        // 他ウィンドウ（VRオーバーレイ等）の背後に回り込まないよう一瞬だけ最前面化
        Topmost = true;
        Topmost = false;
        Focus();
    }

    private void CleanupResources()
    {
        if (_cleanedUp) return;
        _cleanedUp = true;
#if ROY_PREVIEW
        _preview.Dispose();
#endif

        _saveDebounceTimer.Stop();
        _saveFeedbackTimer.Stop();
        _statusTimer.Stop();
        Application.Current.SessionEnding -= OnSessionEnding;
        Loc.LanguageChanged -= OnLanguageChanged;

        // Only write when something changed (a pending debounced save or an earlier failed save).
        // Exiting without changes never touches config.json; protected mode never writes at all.
        if (_hasUnsavedChanges && !_isProtectedMode)
        {
            TrySaveConfig(out _);
        }

        _trayIcon.Visible = false;
        var icon = _trayIcon.Icon;
        var menu = _trayIcon.ContextMenuStrip;
        _trayIcon.Icon = null;
        _trayIcon.ContextMenuStrip = null;
        _trayIcon.Dispose();
        icon?.Dispose();
        menu?.Dispose();
        _shm.Dispose();
#if ROY_OWNER_PREVIEW
        OwnerExitCode = _preview.FinishOwnerExit(_hasUnsavedChanges);
#endif
    }

    private void OnSessionEnding(object sender, SessionEndingCancelEventArgs e)
    {
        _isExplicitExit = true;
        CleanupResources();
    }

#if ROY_OWNER_PREVIEW
    private bool _smoothingSaveFailed;
    internal bool AssistPermitted => _config.MasterEnabled && !_isProtectedMode && !_smoothingSaveFailed;
    internal bool SmoothingError => _smoothingSaveFailed || _isProtectedMode;
    internal void OpenAssist() => _preview.Open();
    internal int OwnerExitCode { get; private set; }
#endif

    internal void ExitApplication()
    {
        _isExplicitExit = true;
        CleanupResources();
#if ROY_OWNER_PREVIEW
        Application.Current.Shutdown(OwnerExitCode);
#else
        Application.Current.Shutdown();
#endif
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_isExplicitExit)
        {
            e.Cancel = true;
#if ROY_OWNER_PREVIEW
            // Defer shutdown until WPF has left OnClosing; tray Exit and --quit
            // use this same cleanup path without trying to close a window twice.
            Dispatcher.BeginInvoke(ExitApplication);
#else
            Hide();
#endif
            return;
        }
        base.OnClosing(e);
    }

    private void OnHeaderControlChanged(object sender, RoutedEventArgs e)
    {
        if (_suppressUiEvents) return;
        _config.MasterEnabled = MasterEnabledCheck.IsChecked == true;
        _trayToggleItem.Checked = _config.MasterEnabled;
        PushAndScheduleSave();
    }

    private void OnLinkChanged(object sender, RoutedEventArgs e)
    {
        if (_suppressUiEvents) return;
        bool link = LinkLeftRightCheck.IsChecked == true;
        if (link && !_config.LinkLeftRight)
        {
            // 連動ON時は「直前まで画面に表示していた側」の設定で両手を揃える
            bool showingRight = HandSelectorCombo.SelectedIndex == 1;
            var source = showingRight ? _config.Right : _config.Left;
            var copy = source.Clone();
            if (showingRight) _config.Left = copy; else _config.Right = copy;
        }
        _config.LinkLeftRight = link;
        if (link)
        {
            // 連動中は左手(=適用される設定)の表示に戻しておく
            _suppressUiEvents = true;
            HandSelectorCombo.SelectedIndex = 0;
            _suppressUiEvents = false;
        }
        SyncUiFromConfig();
        PushAndScheduleSave();
        RefreshPresetUi();
    }

    private void OnHandSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressUiEvents || !IsLoaded) return;
        SyncUiFromConfig();
    }


    private void OnSaveClick(object sender, RoutedEventArgs e)
    {
        if (_isProtectedMode)
        {
            // In protected mode this button reloads config.json instead of saving.
            if (!TryLeaveProtectedMode(retry: true))
            {
                MessageBox.Show(this, Loc.Get("S.Msg.ReloadFailed"),
                    Loc.Get("S.AppName"), MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            return;
        }

        _saveDebounceTimer.Stop();
        _shm.PushConfig(_config);
        bool ok = TrySaveConfig(out string? err);
        SaveButton.Content = Loc.Get(ok ? "S.Footer.Saved" : "S.Footer.SaveFailed");
        if (!ok)
        {
            SaveButton.ToolTip = err;
        }

        _saveFeedbackTimer.Stop();
        _saveFeedbackTimer.Start();
    }

    private void OnResetClick(object sender, RoutedEventArgs e)
    {
        string message = Loc.Format("S.Msg.ResetConfirm", PresetCatalog.BuiltinDisplayName(PresetCatalog.DefaultId));
        if (MessageBox.Show(this, message, Loc.Get("S.Msg.ResetTitle"), MessageBoxButton.OKCancel, MessageBoxImage.Question)
            != MessageBoxResult.OK)
        {
            return;
        }
        ApplyPresetById(PresetCatalog.DefaultId);
    }

    // -------------------------------------------------------------------------
    // プリセット
    // -------------------------------------------------------------------------

    private UserPresetModel? ActivePreset => PresetCatalog.Resolve(_config, _config.ActivePresetId);

    /// <summary>現在の値が、最後に適用・保存したプリセットと食い違っているか</summary>
    private bool IsPresetDirty()
    {
        var active = ActivePreset;
        return active == null || !active.Matches(_config);
    }

    private bool IsActivePresetId(string id) =>
        string.Equals(_config.ActivePresetId, id, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// 上部のプリセットコンボと [上書き保存] の状態を、現在の値に合わせる。
    /// 値がプリセットと食い違ったら先頭に「＊カスタム」を出して選択する（元のプリセットを選び直すと元の値に戻せる）。
    /// </summary>
    private void RefreshPresetUi()
    {
        bool dirty = IsPresetDirty();
        string? editingUser = ActivePreset != null ? PresetCatalog.UserNameFromId(_config.ActivePresetId) : null;
        OverwritePresetButton.IsEnabled = dirty && editingUser != null && !_isProtectedMode;

        string signature = string.Join("|",
            dirty ? "1" : "0",
            _config.ActivePresetId,
            string.Join("/", _config.Presets.ConvertAll(p => p.Name)));
        if (signature == _presetUiSignature) return;
        _presetUiSignature = signature;

        _suppressPresetEvents = true;
        try
        {
            PresetCombo.Items.Clear();
            ComboBoxItem? selected = null;

            if (dirty)
            {
                selected = new ComboBoxItem
                {
                    Content = editingUser != null
                        ? Loc.Format("S.Preset.CustomEditing", editingUser)
                        : Loc.Get("S.Preset.CustomUnsaved"),
                    Tag = CustomPresetTag,
                    Foreground = new SolidColorBrush(Color.FromRgb(128, 0, 0))
                };
                PresetCombo.Items.Add(selected);
            }

            foreach (string builtinId in PresetCatalog.BuiltinIds)
            {
                var item = new ComboBoxItem { Content = PresetCatalog.BuiltinDisplayName(builtinId), Tag = builtinId };
                PresetCombo.Items.Add(item);
                if (!dirty && IsActivePresetId(builtinId)) selected = item;
            }

            if (_config.Presets.Count > 0)
            {
                PresetCombo.Items.Add(new Separator { IsEnabled = false });
            }

            foreach (var preset in _config.Presets)
            {
                string id = PresetCatalog.UserId(preset.Name);
                var item = new ComboBoxItem { Content = preset.Name, Tag = id };
                PresetCombo.Items.Add(item);
                if (!dirty && IsActivePresetId(id)) selected = item;
            }

            PresetCombo.SelectedItem = selected;
        }
        finally
        {
            _suppressPresetEvents = false;
        }
    }

    private void OnPresetComboSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressPresetEvents) return;
        if (PresetCombo.SelectedItem is ComboBoxItem { Tag: string id } && id != CustomPresetTag)
        {
            // SelectionChanged の中でコンボの項目を作り直さないよう、処理を後回しにする
            Dispatcher.BeginInvoke(() => ApplyPresetById(id), DispatcherPriority.Background);
        }
    }

    /// <summary>プリセットを適用する（masterEnabled は変えない）</summary>
    private void ApplyPresetById(string id)
    {
        var preset = PresetCatalog.Resolve(_config, id);
        if (preset == null)
        {
            RefreshPresetUi();
            return;
        }

        preset.ApplyTo(_config);
        _config.ActivePresetId = PresetCatalog.IsUserId(id) ? PresetCatalog.UserId(preset.Name) : id;

        if (_config.LinkLeftRight)
        {
            _suppressUiEvents = true;
            HandSelectorCombo.SelectedIndex = 0;
            _suppressUiEvents = false;
        }
        SyncUiFromConfig();
        PushAndScheduleSave();
        _presetUiSignature = "";
        RefreshPresetUi();
    }

    private void RebuildTrayPresetMenu()
    {
        _trayPresetMenu.DropDownItems.Clear();
        bool dirty = IsPresetDirty();

        foreach (string builtinId in PresetCatalog.BuiltinIds)
        {
            _trayPresetMenu.DropDownItems.Add(MakeTrayPresetItem(
                PresetCatalog.BuiltinDisplayName(builtinId), builtinId, !dirty && IsActivePresetId(builtinId)));
        }
        if (_config.Presets.Count > 0)
        {
            _trayPresetMenu.DropDownItems.Add(new WinForms.ToolStripSeparator());
        }
        foreach (var preset in _config.Presets)
        {
            string id = PresetCatalog.UserId(preset.Name);
            _trayPresetMenu.DropDownItems.Add(MakeTrayPresetItem(preset.Name, id, !dirty && IsActivePresetId(id)));
        }
    }

    private WinForms.ToolStripMenuItem MakeTrayPresetItem(string label, string id, bool isChecked)
    {
        // "&" はメニューのアクセスキーとして解釈されるのでエスケープする
        var item = new WinForms.ToolStripMenuItem(label.Replace("&", "&&")) { Checked = isChecked };
        item.Click += (_, _) => ApplyPresetById(id);
        return item;
    }

    /// <summary>プリセット操作の結果をすぐにファイルへ書く（デバウンスを待たない）</summary>
    private void SavePresetChangesNow()
    {
        _saveDebounceTimer.Stop();
        if (!TrySaveConfig(out string? err))
        {
            MessageBox.Show(this, Loc.Format("S.Msg.SaveFailed", err),
                Loc.Get("S.AppName"), MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        RefreshPresetUi();
    }

    private bool CheckPresetLimit()
    {
        if (_config.Presets.Count < PresetCatalog.MaxUserPresets) return true;
        MessageBox.Show(this, Loc.Format("S.Msg.PresetLimit", PresetCatalog.MaxUserPresets),
            Loc.Get("S.AppName"), MessageBoxButton.OK, MessageBoxImage.Information);
        return false;
    }

    private void OnOverwritePresetClick(object sender, RoutedEventArgs e)
    {
        string? name = PresetCatalog.UserNameFromId(_config.ActivePresetId);
        var target = name != null ? _config.FindUserPreset(name) : null;
        if (target == null) return;

        int index = _config.Presets.IndexOf(target);
        _config.Presets[index] = UserPresetModel.FromConfig(target.Name, _config);
        SavePresetChangesNow();
        RebuildUserPresetList(target.Name);
    }

    private void OnSaveNewPresetClick(object sender, RoutedEventArgs e)
    {
        if (!CheckPresetLimit()) return;

        var dialog = new PresetNameDialog(this, Loc.Get("S.Dialog.SaveTitle"), PresetCatalog.NextDefaultName(_config), PresetCatalog.ValidateName);
        if (dialog.ShowDialog() != true) return;
        string name = dialog.EnteredName;

        var existing = _config.FindUserPreset(name);
        if (existing != null)
        {
            if (MessageBox.Show(this, Loc.Format("S.Msg.OverwriteExisting", existing.Name),
                    Loc.Get("S.Dialog.SaveTitle"), MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            {
                return;
            }
            name = existing.Name;
            _config.Presets[_config.Presets.IndexOf(existing)] = UserPresetModel.FromConfig(name, _config);
        }
        else
        {
            _config.Presets.Add(UserPresetModel.FromConfig(name, _config));
        }

        _config.ActivePresetId = PresetCatalog.UserId(name);
        SavePresetChangesNow();
        RebuildUserPresetList(name);
    }

    // ----- 管理画面（「常駐・設定」タブ） -----

    private UserPresetModel? SelectedManagedPreset =>
        UserPresetListBox.SelectedIndex >= 0 && UserPresetListBox.SelectedIndex < _config.Presets.Count
            ? _config.Presets[UserPresetListBox.SelectedIndex]
            : null;

    private void RebuildUserPresetList(string? selectName)
    {
        selectName ??= SelectedManagedPreset?.Name;
        UserPresetListBox.Items.Clear();
        int selectIndex = -1;
        for (int i = 0; i < _config.Presets.Count; i++)
        {
            string name = _config.Presets[i].Name;
            UserPresetListBox.Items.Add(name);
            if (selectName != null && string.Equals(name, selectName, StringComparison.OrdinalIgnoreCase))
            {
                selectIndex = i;
            }
        }
        UserPresetListBox.SelectedIndex = selectIndex;
        UpdateManageButtons();
    }

    private void UpdateManageButtons()
    {
        int index = UserPresetListBox.SelectedIndex;
        bool has = index >= 0 && index < _config.Presets.Count;
        // Preset edits are only kept in config.json, so they are not offered in protected mode.
        bool canEdit = has && !_isProtectedMode;
        PresetApplyButton.IsEnabled = has;
        PresetOverwriteButton.IsEnabled = canEdit;
        PresetRenameButton.IsEnabled = canEdit;
        PresetDuplicateButton.IsEnabled = canEdit;
        PresetDeleteButton.IsEnabled = canEdit;
        PresetUpButton.IsEnabled = canEdit && index > 0;
        PresetDownButton.IsEnabled = canEdit && index < _config.Presets.Count - 1;
    }

    private void OnUserPresetListSelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateManageButtons();

    private void OnManageApplyClick(object sender, RoutedEventArgs e)
    {
        if (SelectedManagedPreset is { } preset)
        {
            ApplyPresetById(PresetCatalog.UserId(preset.Name));
        }
    }

    private void OnManageOverwriteClick(object sender, RoutedEventArgs e)
    {
        if (SelectedManagedPreset is not { } preset) return;
        if (MessageBox.Show(this, Loc.Format("S.Msg.OverwriteConfirm", preset.Name),
                Loc.Get("S.Msg.OverwriteTitle"), MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK)
        {
            return;
        }
        _config.Presets[_config.Presets.IndexOf(preset)] = UserPresetModel.FromConfig(preset.Name, _config);
        _config.ActivePresetId = PresetCatalog.UserId(preset.Name);
        SavePresetChangesNow();
        RebuildUserPresetList(preset.Name);
    }

    private void OnManageRenameClick(object sender, RoutedEventArgs e)
    {
        if (SelectedManagedPreset is not { } preset) return;
        var dialog = new PresetNameDialog(this, Loc.Get("S.Dialog.RenameTitle"), preset.Name, name =>
            PresetCatalog.ValidateName(name) ??
            (_config.FindUserPreset(name) is { } other && !ReferenceEquals(other, preset)
                ? Loc.Get("S.Name.Duplicate")
                : null));
        if (dialog.ShowDialog() != true) return;

        bool wasActive = IsActivePresetId(PresetCatalog.UserId(preset.Name));
        preset.Name = dialog.EnteredName;
        if (wasActive)
        {
            _config.ActivePresetId = PresetCatalog.UserId(preset.Name);
        }
        SavePresetChangesNow();
        RebuildUserPresetList(preset.Name);
    }

    private void OnManageDuplicateClick(object sender, RoutedEventArgs e)
    {
        if (SelectedManagedPreset is not { } preset) return;
        if (!CheckPresetLimit()) return;

        var copy = preset.Clone();
        copy.Name = PresetCatalog.DuplicateName(_config, preset.Name);
        _config.Presets.Insert(_config.Presets.IndexOf(preset) + 1, copy);
        SavePresetChangesNow();
        RebuildUserPresetList(copy.Name);
    }

    private void OnManageMoveUpClick(object sender, RoutedEventArgs e) => MoveSelectedPreset(-1);

    private void OnManageMoveDownClick(object sender, RoutedEventArgs e) => MoveSelectedPreset(+1);

    private void MoveSelectedPreset(int delta)
    {
        if (SelectedManagedPreset is not { } preset) return;
        int index = _config.Presets.IndexOf(preset);
        int target = index + delta;
        if (target < 0 || target >= _config.Presets.Count) return;

        _config.Presets.RemoveAt(index);
        _config.Presets.Insert(target, preset);
        SavePresetChangesNow();
        RebuildUserPresetList(preset.Name);
    }

    private void OnManageDeleteClick(object sender, RoutedEventArgs e)
    {
        if (SelectedManagedPreset is not { } preset) return;
        if (MessageBox.Show(this, Loc.Format("S.Msg.DeleteConfirm", preset.Name),
                Loc.Get("S.Msg.DeleteTitle"), MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK)
        {
            return;
        }

        int index = _config.Presets.IndexOf(preset);
        if (IsActivePresetId(PresetCatalog.UserId(preset.Name)))
        {
            // 値はそのまま残し、「＊カスタム（未保存）」の状態にする
            _config.ActivePresetId = "";
        }
        _config.Presets.RemoveAt(index);
        SavePresetChangesNow();

        string? next = _config.Presets.Count == 0 ? null : _config.Presets[Math.Min(index, _config.Presets.Count - 1)].Name;
        RebuildUserPresetList(next);
    }

    private void OnOpenConfigFolderClick(object sender, RoutedEventArgs e)
    {
        // Flush only real pending changes; never in protected mode (the user may be checking that config.json is intact).
        if (_hasUnsavedChanges && !_isProtectedMode)
        {
            _saveDebounceTimer.Stop();
            TrySaveConfig(out _);
        }
        try
        {
            System.IO.Directory.CreateDirectory(ConfigStorage.ConfigDirectory);
            Process.Start(new ProcessStartInfo
            {
                FileName = ConfigStorage.ConfigDirectory,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, Loc.Format("S.Msg.OpenFolderFailed", ex.Message),
                Loc.Get("S.AppName"), MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

#if ROY_PREVIEW
    private readonly PreviewHost _preview;
#endif
#if ROY_PREVIEW && (!ROY_OWNER_PREVIEW || ROY_OWNER_DEMO_ONLY)
    private void OnSteamVrStartupChanged(object sender, RoutedEventArgs e) { }
#else
    /// <summary>
    /// When this process runs inside another app's MSIX package, the SteamVR registration would land in a private
    /// copy of AppData that SteamVR never reads. Explain instead of pretending it worked.
    /// </summary>
    private bool RefuseWhenVirtualized(CheckBox box)
    {
        if (!AppDataVirtualization.IsVirtualized()) return false;
        _suppressUiEvents = true;
        box.IsChecked = false;
        _suppressUiEvents = false;
        MessageBox.Show(this, Loc.Get("S.Msg.Virtualized"),
            Loc.Get("S.AppName"), MessageBoxButton.OK, MessageBoxImage.Warning);
        return true;
    }

    private async void OnSteamVrStartupChanged(object sender, RoutedEventArgs e)
    {
        if (_suppressUiEvents || !IsLoaded) return;
#if ROY_OWNER_PREVIEW
        if (PreviewOptions.Isolated) return;
#endif
        bool want = SteamVrStartupCheck.IsChecked == true;
        if (want && RefuseWhenVirtualized(SteamVrStartupCheck)) return;

        SteamVrStartupCheck.IsEnabled = false;
        string? error = null;
        bool ok = await System.Threading.Tasks.Task.Run(() => SteamVrStartup.TrySetEnabled(want, out error));
        if (_cleanedUp) return;  // 待機中にトレイから終了された
        SteamVrStartupCheck.IsEnabled = true;

        if (!ok)
        {
            _suppressUiEvents = true;
            SteamVrStartupCheck.IsChecked = !want;
            _suppressUiEvents = false;
            MessageBox.Show(this, error ?? Loc.Get("S.Msg.SteamVrStartupFailed"),
                Loc.Get("S.AppName"), MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    /// <summary>"C:\path\app.exe" --args 形式のコマンドラインから exe のパスを取り出す</summary>
#endif
#if !ROY_PREVIEW
    internal static string? ExtractExePathFromCommand(string command)
    {
        command = command.Trim();
        if (command.StartsWith('"'))
        {
            int endQuote = command.IndexOf('"', 1);
            return endQuote > 1 ? command[1..endQuote] : null;
        }
        int space = command.IndexOf(' ');
        return space > 0 ? command[..space] : command;
    }

    /// <summary>
    /// Removes the Windows auto start entry of an older version when it belongs to this copy (this exe, or an exe
    /// that no longer exists). An entry of another copy that still exists is left alone. Failures are ignored.
    /// </summary>
    internal static void RemoveLegacyAutoStartIfOwned()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunRegistryKeyPath, true);
            if (key?.GetValue(RunAppValueName) is not string command) return;
            if (!App.BelongsToThisCopy(ExtractExePathFromCommand(command))) return;
            key.DeleteValue(RunAppValueName, false);
            ConfigStorage.Log("Removed the Windows auto start entry of an older version (no longer supported).");
        }
        catch
        {
        }
    }
#endif
}
