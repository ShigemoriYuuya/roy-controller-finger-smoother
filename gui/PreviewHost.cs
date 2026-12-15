#if ROY_PREVIEW
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using RoyAssist.Core;
using RoyAssist.Ipc;

namespace FingerSmootherGui;

#if !ROY_OWNER_PREVIEW
internal static class PreviewOptions
{
    public static Guid Channel { get; } = Guid.NewGuid();
    public static string Settings { get; private set; } = "";
    public static bool Demo { get; private set; } = true;

    // The distributed build has no device switch. An explicitly reviewed source build
    // would still require separate consent and a matching, independently registered map.
    public static bool Configure(string[] args)
    {
        string? root = null;
        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i].ToLowerInvariant())
            {
                case "--preview-demo": case "--minimized": case "--quit": break;
                case "--preview-root" when ++i < args.Length && root == null: root = args[i]; break;
#if ROY_REVIEWED_DEVICE_BUILD
                case "--preview-device": Demo = false; break;
#endif
                default: return false;
            }
        }
        try
        {
            bool custom = root != null;
            if (custom && (!Demo || !args.Contains("--preview-demo") || !Path.IsPathFullyQualified(root!)))
                return false;
            root ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "RoyFingerSmootherPreview");
            if (!Path.IsPathFullyQualified(root) || root.StartsWith(@"\\", StringComparison.Ordinal)) return false;
            root = Path.GetFullPath(root);
            if (custom && (Directory.Exists(root) || File.Exists(root))) return false;
            Settings = Path.GetFullPath(Demo ? Path.Combine(root, "Demo") : root);
            for (string? part = Settings; part != null; part = Path.GetDirectoryName(part))
            {
                if (Path.GetFileName(part).TrimEnd(' ', '.').ToLowerInvariant() is
                    "royfingersmoother" or "roycontrollerfix" or "roy-controller-finger-smoother") return false;
                try { if (File.GetAttributes(part).HasFlag(FileAttributes.ReparsePoint)) return false; }
                catch (FileNotFoundException) { }
                catch (DirectoryNotFoundException) { }
            }
            foreach (string entry in new[] { "config.json", "config.bak.json", "gui.log", "assist.json", "Research" })
            {
                try { if (File.GetAttributes(Path.Combine(Settings, entry)).HasFlag(FileAttributes.ReparsePoint)) return false; }
                catch (FileNotFoundException) { }
                catch (DirectoryNotFoundException) { }
            }
            return true;
        }
        catch (Exception) { return false; }
    }
}

#endif

internal sealed partial class PreviewHost : IDisposable
{
    private readonly MainWindow owner;
    private readonly SharedMemoryClient shm;
    private readonly SessionController session;
#if !ROY_OWNER_PREVIEW
    private readonly DemoDriver? demo;
#endif
    private readonly DispatcherTimer refresh = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly TabItem assist = new(), research = new();
    private readonly List<Action<SessionSnapshot>> renders = new();
    private bool closed;
    private static string L(string ja, string en) => Loc.Language == Loc.Japanese ? ja : en;

    public PreviewHost(MainWindow owner, TabControl tabs, SharedMemoryClient shm)
    {
        this.owner = owner;
        this.shm = shm;
#if ROY_OWNER_PREVIEW
        if (PreviewOptions.Demo) simulator = new DemoDriver(PreviewOptions.Channel, studio: true);
        session = new SessionController(Path.Combine(PreviewOptions.Settings, "assist.json"),
            PreviewOptions.Isolated ? () => AlphaTransport.ForTest(PreviewOptions.Channel) : AlphaTransport.ForOwnerPreview);
#else
        Func<IAlphaTransport?> connect = () => AlphaTransport.ForTest(PreviewOptions.Channel);
#if ROY_REVIEWED_DEVICE_BUILD
        if (!PreviewOptions.Demo) connect = () => new AlphaTransport();
        else
#endif
        demo = new DemoDriver(PreviewOptions.Channel, gripSets: true);
        session = new SessionController(Path.Combine(PreviewOptions.Settings, "assist.json"), connect);
#endif
        shm.SmoothingChanged += session.SmoothingChanged;
#if ROY_OWNER_PREVIEW
        SetupStudio();
#else
        tabs.Items.Add(assist);
        tabs.Items.Add(research);
        owner.PreviewKeyDown += Shortcut;
#endif
        Loc.LanguageChanged += Build;
        Build();
        refresh.Tick += (_, _) => Render();
        refresh.Start();
#if ROY_OWNER_PREVIEW
        if (PreviewOptions.Isolated && PreviewOptions.TestRecord) Control(StartRecording);
#endif
    }

#if !ROY_OWNER_PREVIEW
    private void Shortcut(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && !e.Handled)
        {
            e.Handled = true;
            session.AllOff();
            Render();
        }
    }

#endif

    private static T Add<T>(Panel panel, T element, string? id = null) where T : FrameworkElement
    {
        if (id != null) AutomationProperties.SetAutomationId(element, id);
        panel.Children.Add(element);
        return element;
    }

    private static TextBlock Line(Panel p, string text, bool heading = false) =>
        Add(p, new TextBlock {
            Text = text, Margin = new Thickness(4, 3, 4, 3), TextWrapping = TextWrapping.Wrap,
            Foreground = SystemParameters.HighContrast ? SystemColors.WindowTextBrush :
                heading ? Brushes.Navy : Brushes.Black,
            FontWeight = heading ? FontWeights.Bold : FontWeights.Normal
        });

    private static Button Button(Panel p, string id, string text, Action click)
    {
        var b = Add(p, new Button { Content = text, Margin = new Thickness(3), MinHeight = 27 }, id);
        b.Click += (_, _) => click();
        return b;
    }

    private static StackPanel Page(TabItem item, string heading, string id)
    {
        item.Header = heading;
        AutomationProperties.SetAutomationId(item, id);
        var body = new StackPanel { Margin = new Thickness(8) };
        item.FontSize = 13;
        item.Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = body };
        return body;
    }

    private void Build()
    {
#if ROY_OWNER_PREVIEW
        BuildStudio();
#else
        string mode = PreviewOptions.Demo ? L("デモ・実機接続なし", "DEMO • No device") : L("実験版", "Experimental");
        owner.Title = $"Roy Controller Finger Smoother   /   1.0.3-preview.1   /   {mode}";
        renders.Clear();
        var panel = Page(assist, "Roy Assist", "AssistTab");
        Line(panel, L("追加補正   /   薬指・小指のみ   •   選んだ指から開始   •   最大 ±10°",
                      "Extra correction   /   Ring and little fingers only   •   Select to enable   •   ±10° limit"), true);
        var bar = Add(panel, new WrapPanel());
        Button(bar, "AllOff", L("補正を全て OFF  (Esc)", "All Assist OFF  (Esc)"), () => { session.AllOff(); Render(); });
        var state = Line(bar, "", true);
        var note = Line(panel, "");
        Line(panel, L("全体 OFF は平滑化と研究記録を止めません。D：握り側の遊び　L：補正量　開き側は初期状態で D と連動。",
                      "Assist OFF leaves smoothing and research unchanged. D: grip dead zone. L: strength. Open follows D by default."));
        var manual = Add(panel, new WrapPanel());
        var left = Button(manual, "MeasureLeft", L("左手を手動校正", "Measure left"), () => session.StartCalibration(Hand.Left));
        var right = Button(manual, "MeasureRight", L("右手を手動校正", "Measure right"), () => session.StartCalibration(Hand.Right));
        var cancel = Button(manual, "CancelMeasure", L("校正を中断", "Cancel measurement"), session.CancelCalibration);
        var step = Line(panel, "");
        renders.Add(s =>
        {
            state.Text = (s.Connected ? L("入力あり", "Input present") : L("入力待ち", "Waiting for input"))
                + L("   選択 / 応答   ", "   Selected / acknowledged   ")
                + $"{s.Rows.Count(x => x.Settings.Selected)} / {s.Rows.Count(x => x.Applied)}"
                + (s.Saving ? L("   保存中", "   Saving") : "");
            note.Foreground = s.CanEdit ? Brushes.Black : Brushes.DarkRed;
            note.Text = !s.CanEdit ? L("補正設定の保存失敗・全体 OFF：", "Assist save failed • OFF: ") + s.SaveError :
                (PreviewOptions.Demo ? L("合成入力のみ。", "Synthetic input only. ") : "")
                + (Loc.Language == Loc.Japanese ? s.Message : "Settings are saved automatically. Calibration is optional.");
            bool idle = s.Phase == "idle";
            left.IsEnabled = idle && s.CanEdit && s.Rows.Any(x => x.Hand == Hand.Left && x.Seen);
            right.IsEnabled = idle && s.CanEdit && s.Rows.Any(x => x.Hand == Hand.Right && x.Seen);
            cancel.IsEnabled = !idle;
            step.Text = idle ? L("手動校正だけが個人値を更新できます。測定後、指ごとに選びます。",
                                   "Only manual measurements can update a personal profile. Choose per finger after measuring.")
                : (s.MeasuringHand == Hand.Left ? L("左手：", "Left: ") : L("右手：", "Right: "))
                    + (s.Phase == "prep" ? L("開いて準備", "Open your hand")
                        : L("握る・開くたびに少し止め、3往復以上。最後は開く。", "Close, hold, open, hold. Repeat at least 3 times. Finish open."))
                    + $"  {s.Remaining:0.0} s";
        });
        var grid = Add(panel, new System.Windows.Controls.Primitives.UniformGrid { Columns = 2 });
        foreach (Finger finger in new[] { Finger.Ring, Finger.Pinky })
            foreach (Hand hand in new[] { Hand.Left, Hand.Right }) Card(grid, hand, finger);
#endif
        BuildResearch();
        Render();
    }

#if !ROY_OWNER_PREVIEW
    private void Card(Panel grid, Hand hand, Finger finger)
    {
        string key = $"{hand}{finger}";
        var box = Add(grid, new GroupBox { Margin = new Thickness(3), Padding = new Thickness(4),
            Header = (hand == Hand.Left ? L("左手　", "Left ") : L("右手　", "Right "))
                + (finger == Finger.Ring ? L("薬指", "ring finger") : L("小指", "little finger")) });
        var card = new StackPanel();
        box.Content = card;
        var top = Add(card, new WrapPanel());
        var enabled = Add(top, new CheckBox { Content = L("補正", "Enable"), Margin = new Thickness(4) }, "Enable_" + key);
        var status = Line(top, "");
        var gauge = Add(card, new ProgressBar { Height = 6, Maximum = 1, Margin = new Thickness(4, 0, 4, 2) });
        bool rendering = true;
        void Edit(Func<FingerSettings, FingerSettings> change)
        {
            if (!rendering) session.Adjust(hand, finger, change);
        }
        enabled.Click += (_, _) => Edit(s => s with { Selected = enabled.IsChecked == true });

        Slider SliderRow(string name, string label, Func<FingerSettings, int, FingerSettings> edit)
        {
            var line = Add(card, new DockPanel());
            var caption = Line(line, label);
            caption.Width = 66;
            var value = Line(line, "");
            value.Width = 32;
            DockPanel.SetDock(value, Dock.Right);
            var slider = Add(line, new Slider { Maximum = 100, IsSnapToTickEnabled = true,
                TickFrequency = 1, VerticalAlignment = VerticalAlignment.Center }, name + "_" + key);
            AutomationProperties.SetName(slider, $"{box.Header} {label}");
            slider.ValueChanged += (_, args) =>
            {
                value.Text = args.NewValue.ToString("0");
                Edit(s => edit(s, (int)Math.Round(args.NewValue)));
            };
            value.Text = "0";
            return slider;
        }

        var dead = SliderRow("Dead", "D", (s, v) => s with { DeadZone = v });
        var level = SliderRow("Level", "L", (s, v) => s with { Level = v });
        var separate = Add(card, new CheckBox { Content = L("開き側を別指定", "Separate open dead zone"), Margin = new Thickness(4) }, "Separate_" + key);
        separate.Click += (_, _) => Edit(s => s with { OpenOverride = separate.IsChecked == true ? s.DeadZone : null });
        var open = SliderRow("Open", L("開き側", "Open"), (s, v) => s.OpenOverride.HasValue ? s with { OpenOverride = v } : s);
        var choice = Add(card, new WrapPanel());
        var standard = Button(choice, "Standard_" + key, L("標準", "Standard"), () => Edit(s => s with { Base = "standard" }));
        var personal = Button(choice, "Personal_" + key, L("個人", "Personal"), () => Edit(s => s with { Base = "personal" }));
        var result = Line(card, "");
        var decision = Add(card, new WrapPanel());
        var accept = Button(decision, "Accept_" + key, L("手動測定値を保存", "Save measurement"), () => session.AcceptCalibration(hand, finger));
        Button(decision, "Keep_" + key, L("変更しない", "Keep current"), () => session.RejectCalibration(hand, finger));
        renders.Add(s =>
        {
            var row = s.Rows[(int)hand * 2 + (int)finger];
            rendering = true;
            try
            {
                var v = row.Settings;
                box.IsEnabled = s.CanEdit;
                enabled.IsChecked = v.Selected;
                status.Text = L(row.Text, row.Status == "active" ? $"Active  {row.Delta:0.0}°" : row.Status);
                gauge.Value = row.Seen && double.IsFinite(row.Gauge) ? Math.Clamp(row.Gauge, 0, 1) : 0;
                dead.Value = v.DeadZone;
                level.Value = v.Level;
                separate.IsChecked = open.IsEnabled = v.OpenOverride.HasValue;
                open.Value = v.OpenOverride ?? v.DeadZone;
                standard.IsEnabled = row.ActiveBase != "standard";
                personal.IsEnabled = row.HasPersonal && row.ActiveBase != "personal";
                result.Visibility = decision.Visibility = row.Result == null ? Visibility.Collapsed : Visibility.Visible;
                accept.Visibility = row.Result?.Ok == true ? Visibility.Visible : Visibility.Collapsed;
                result.Text = row.Result is { } m ? L(m.Text, (m.Ok ? "Measured" : "Not usable") + $" • {m.Used}/{m.Cycles}") : "";
            }
            finally { rendering = false; }
        });
        rendering = false;
    }

#endif

    private void Render()
    {
        if (closed) return;
        var snapshot = session.Snapshot;
#if ROY_OWNER_PREVIEW
        if (!studio.IsVisible || studio.WindowState == WindowState.Minimized) return;
        foreach (var update in renders) update(snapshot);
        if (Environment.TickCount64 >= nextResearch)
        {
            nextResearch = Environment.TickCount64 + 240;
            RefreshResearch();
        }
#else
        if (assist.IsSelected)
            foreach (var update in renders) update(snapshot);
        RefreshResearch();
#endif
    }

    public void Dispose()
    {
        if (closed) return;
        closed = true;
        refresh.Stop();
#if ROY_OWNER_PREVIEW
        StopStudio();
#else
        owner.PreviewKeyDown -= Shortcut;
#endif
        Loc.LanguageChanged -= Build;
        shm.SmoothingChanged -= session.SmoothingChanged;
        session.Observation = null;
        bool saved;
        try { saved = session.Close(); }
        catch (Exception) { saved = false; }
#if ROY_OWNER_PREVIEW
        simulator?.Dispose();
        // No callback or IPC lock remains active past SessionController.Close().
        // The bounded wait runs only here, never in the smoothing/observer path.
        try { researchFailed |= recorder?.CloseAndWait(5000) == false; }
        catch (Exception) { researchFailed = true; }
        if (researchFailed)
            ConfigStorage.Log("Research finalization failed or timed out. Check for a complete stop row.");
        sessionFailed = !saved;
#else
        finally
        {
            demo?.Dispose();
            try { recorder?.Dispose(); } catch (Exception) { /* Only research is affected. */ }
        }
        if (!saved)
        {
            Environment.ExitCode = 4;
            ConfigStorage.Log("Preview: final Assist save failed; output stopped.");
        }
#endif
    }

#if ROY_OWNER_PREVIEW
    // No Dispatcher queue or interpolation: consume only the most recent immutable snapshot.
    private void RenderGauges(object? sender, EventArgs args)
    {
        if (closed || !assist.IsSelected) return;
        var snapshot = session.Snapshot;
        for (int i = 0; i < gauges.Length; i++)
        {
            var row = snapshot.Rows[i];
            gauges[i].Set(row.Seen && double.IsFinite(row.Gauge) ? Math.Clamp(row.Gauge, 0, 1) : null);
        }
    }

    private bool sessionFailed, researchFailed, recordingRequested;
    internal int FinishOwnerExit(bool unsaved)
    {
        int code = researchFailed ? 5 : sessionFailed || unsaved ? 4 : 0;
        if (!PreviewOptions.Isolated) return code;
        try
        {
            if (!PreviewOptions.SafeDirectory()) return 6;
            using var report = new FileStream(Path.Combine(PreviewOptions.Settings, "owner-test.json"),
                FileMode.CreateNew, FileAccess.Write);
            System.Text.Json.JsonSerializer.Serialize(report, new {
                observationOnly = session.ObservationOnly,
                connectedEver = session.ReceivedFrames != 0,
                receivedFrames = session.ReceivedFrames,
                selectedEver = session.SelectedEver,
                appliedEver = session.AppliedEver,
                recordingRequested,
                researchCompleted = !researchFailed && recorder?.HasCompletedSummary == true,
                observationErrors = session.ObservationErrors,
                exitCode = code
            });
        }
        catch (Exception) { return 6; }
        return code;
    }
#endif
}
#endif
