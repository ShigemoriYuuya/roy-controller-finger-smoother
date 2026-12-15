#if ROY_OWNER_PREVIEW
using System;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using RoyAssist.Core;
using RoyAssist.Ipc;

namespace FingerSmootherGui;

internal sealed partial class PreviewHost
{
    private readonly DemoDriver? simulator;
    private readonly Window studio = new();
    private readonly TabControl pages = new();
    private readonly DockPanel shell = new() { Margin = new Thickness(18, 13, 18, 12) };
    private readonly AssistGauge[] gauges = new AssistGauge[4];
    private Button launcher = null!;
    private long nextResearch;
    private bool renderingGauges;

    private Brush Ink => (Brush)studio.Resources["Ink"];
    private Brush Muted => (Brush)studio.Resources["Muted"];
    private Brush Paper => (Brush)studio.Resources["Paper"];
    private Brush Canvas => (Brush)studio.Resources["Canvas"];
    private Brush Accent => (Brush)studio.Resources["Accent"];
    private Brush Inverse => (Brush)studio.Resources["Inverse"];
    private Brush Rule => (Brush)studio.Resources["Rule"];
    private Brush Alert => (Brush)studio.Resources["Alert"];
    private Brush Side(bool left) => (Brush)studio.Resources[left ? "Left" : "Right"];

    private void Theme(bool contrast)
    {
        void Color(string key, string normal, Brush high)
        {
            Brush brush = contrast ? high : (Brush)new BrushConverter().ConvertFromString(normal)!;
            brush.Freeze();
            studio.Resources[key] = brush;
        }
        Color("Ink", "#162844", SystemColors.WindowTextBrush);
        Color("Muted", "#475C72", SystemColors.WindowTextBrush);
        Color("Paper", "#FFFFFF", SystemColors.WindowBrush);
        Color("Canvas", "#EEF3F9", SystemColors.WindowBrush);
        Color("Rule", "#B5C6D9", SystemColors.WindowTextBrush);
        Color("Accent", "#184B92", SystemColors.HighlightBrush);
        Color("Inverse", "#FFFFFF", SystemColors.HighlightTextBrush);
        Color("Alert", "#AB263A", SystemColors.HighlightBrush);
        Color("Left", "#00796E", SystemColors.WindowTextBrush);
        Color("Right", "#5053B0", SystemColors.WindowTextBrush);
        Color("Track", "#DBE4EF", SystemColors.WindowBrush);
        studio.Background = Canvas;
        studio.Foreground = Ink;
    }

    private void SetupStudio()
    {
        var header = (StackPanel)((DockPanel)owner.Content).Children[0];
        launcher = Button(header, "OpenAssist", "Roy Assist", Open);
        if (!PreviewOptions.Isolated) header.Children.Remove(launcher);
        launcher.HorizontalAlignment = HorizontalAlignment.Center;
        launcher.Margin = new Thickness(0, 0, 0, 6);
        studio.Resources.MergedDictionaries.Add(new ResourceDictionary {
            Source = new Uri($"/{typeof(App).Assembly.GetName().Name};component/AssistTheme.xaml", UriKind.Relative) });
        Theme(SystemParameters.HighContrast);
        studio.FontFamily = new FontFamily("Segoe UI, Yu Gothic UI, Meiryo UI");
        studio.FontSize = 14;
        studio.UseLayoutRounding = true;
        studio.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        studio.MinWidth = 510;
        studio.MinHeight = 420;
        studio.Width = Math.Min(1200, SystemParameters.WorkArea.Width);
        studio.Height = Math.Min(782, SystemParameters.WorkArea.Height);
        studio.Content = shell;
        pages.Items.Add(assist);
        pages.Items.Add(research);
        pages.SelectedIndex = 0;
        pages.SelectionChanged += (_, e) =>
        {
            if (e.Source != pages) return;
            nextResearch = 0;
            UpdateVisibility();
        };
        studio.Closing += (_, e) =>
        {
            if (closed) return;
            e.Cancel = true;
            EmergencyStop();
            studio.Hide();
            owner.ShowAndActivate();
        };
        studio.IsVisibleChanged += (_, _) => UpdateVisibility();
        studio.StateChanged += (_, _) => UpdateVisibility();
        InputManager.Current.PreProcessInput += StudioShortcut;
        refresh.Interval = TimeSpan.FromMilliseconds(110);
    }

    private void StudioShortcut(object sender, PreProcessInputEventArgs e)
    {
        // WPF input on this Dispatcher only. Escape still dismisses open dialogs.
        if (e.StagingItem.Input is KeyEventArgs key && key.RoutedEvent == Keyboard.PreviewKeyDownEvent &&
            key.Key == Key.Escape && !key.IsRepeat) EmergencyStop();
    }

    internal void EmergencyStop()
    {
        if (closed) return;
        session.AllOff();
        Render();
    }

    internal void Open()
    {
        if (closed) return;
        if (studio.WindowState == WindowState.Minimized) studio.WindowState = WindowState.Normal;
        studio.Show();
        studio.Activate();
        UpdateVisibility();
    }

    private void UpdateVisibility()
    {
        bool visible = !closed && studio.IsVisible && studio.WindowState != WindowState.Minimized;
        bool draw = visible && assist.IsSelected;
        if (renderingGauges != draw)
        {
            renderingGauges = draw;
            if (draw) CompositionTarget.Rendering += RenderGauges;
            else CompositionTarget.Rendering -= RenderGauges;
        }
        if (draw) RenderGauges(null, EventArgs.Empty);
        if (visible) Render();
    }

    private void StopStudio()
    {
        InputManager.Current.PreProcessInput -= StudioShortcut;
        CompositionTarget.Rendering -= RenderGauges;
        if (studio.IsVisible) studio.Hide();
    }

    private TextBlock Label(Panel p, string text, double size = 14, Brush? brush = null, bool bold = false)
    {
        return Add(p, new TextBlock {
            Text = text, FontSize = size, Foreground = brush ?? Ink, VerticalAlignment = VerticalAlignment.Center,
            FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4, 2, 4, 2)
        });
    }

    private void BuildStudio()
    {
        string mode = PreviewOptions.Demo ? L("デモ  /  合成入力のみ", "Demo  /  Synthetic input")
            : PreviewOptions.Isolated ? L("隔離試験  /  実機なし", "Isolated IPC test") : L("実験版  /  実機用", "Experimental device preview");
        if (PreviewOptions.Isolated) owner.Title = $"Roy Finger Smoother   /   1.0.3-owner.3   /   {mode}";
        studio.Title = $"Roy Assist   /   Preview   /   {mode}";
        launcher.Content = L("Roy Assist   /   追加補正と研究を開く", "Open Roy Assist   /   Correction & research");
        renders.Clear();
        shell.Children.Clear();
        var top = Add(shell, new StackPanel());
        DockPanel.SetDock(top, Dock.Top);
        var title = Add(top, new DockPanel());
        var off = Button(title, "AllOff", L("追加補正をすべて OFF   Esc", "All Assist OFF   Esc"), EmergencyStop);
        off.Background = off.BorderBrush = Alert;
        off.Foreground = Inverse;
        off.FontSize = 15;
        off.Padding = new Thickness(18, 9, 18, 9);
        off.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(off, Dock.Right);
        var intro = Add(title, new WrapPanel { VerticalAlignment = VerticalAlignment.Center });
        Label(intro, "Roy Assist", 26, Ink, true);
        Label(intro, "  OWNER.3    /   " + mode, 14, Muted, true);
        var strip = Add(top, new WrapPanel { Margin = new Thickness(0, 5, 0, 6) });
        TextBlock Status(double width, Brush brush, string id)
        {
            var text = Label(strip, "", 14, brush, true);
            text.Width = width;
            AutomationProperties.SetAutomationId(text, id);
            return text;
        }
        var left = Status(140, Side(true), "LeftStatus");
        var right = Status(140, Side(false), "RightStatus");
        var count = Status(238, Ink, "ResponseCount");
        var saved = Status(145, Muted, "SaveStatus");
        Button(strip, "OpenSmoother", L("平滑化の設定", "Smoother"), owner.ShowAndActivate);
        CheckBox? hold = null;
        if (simulator != null)
        {
            hold = Add(strip, new CheckBox { Content = L("比較入力を固定", "Hold example"),
                ToolTip = "20%  /  40%  /  60%  /  80%", VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(12, 0, 0, 0), IsChecked = simulator.HoldExample }, "HoldExample");
            void Hold(object sender, RoutedEventArgs e) => simulator.HoldExample = hold.IsChecked == true;
            hold.Checked += Hold;
            hold.Unchecked += Hold;
        }
        var notice = Label(top, "", 13, Ink, true);
        var foot = Add(shell, new DockPanel { Margin = new Thickness(0, 6, 0, 0) });
        DockPanel.SetDock(foot, Dock.Bottom);
        var quit = Button(foot, "ExitOwner", L("アプリを終了", "Quit app"), () => studio.Dispatcher.BeginInvoke(owner.ExitApplication));
        DockPanel.SetDock(quit, Dock.Right);
        Label(foot, L("× は追加補正だけを停止して平滑化画面へ。最小化中は継続。トレイから再表示できます。終了時は研究記録も確定します。",
            "Close stops Assist only. Minimize keeps it running. Reopen from the tray. Quit finalizes research."), 13, Muted);
        Add(shell, pages);
        assist.Header = L("4 指の調整", "Finger controls");
        AutomationProperties.SetAutomationId(assist, "AssistTab");
        var body = new StackPanel { Margin = new Thickness(14, 8, 14, 12), MinWidth = 1076 };
        assist.Content = new ScrollViewer { Content = body, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var headings = Add(body, GridOf(41));
        string[] names = [L("補正する指", "Enable"), L("入力   /   握り具合", "Input   /   Grip"),
            L("応答・最大角", "Reply / peak"), L("デッドゾーン", "Dead zone"),
            L("補正の強さ (%)", "Strength (%)"), L("開き側", "Open side"), L("基準", "Profile")];
        for (int i = 0; i < names.Length; i++)
        {
            var text = Label(headings, names[i], 13, Muted, true);
            text.Margin = new Thickness(9, 0, 0, 0);
            Grid.SetColumn(text, i);
        }
        for (int i = 0; i < 4; i++) BuildFinger(body, i);
        Label(body, L("指を選ぶと補正を開始します。開き側はデッドゾーンと連動し、「個別」で独立します。OFF にしても平滑化と研究記録は変わりません。",
            "Check fingers to enable B2. Open follows dead zone unless separate. Assist OFF leaves smoothing and research unchanged."), 13, Muted)
            .Margin = new Thickness(6, 10, 6, 8);
        BuildMeasurement(body, hold);
        Label(body, simulator != null
                ? L("デモ専用   /   応答・角度はシミュレーションです。比較入力は 20・40・60・80% に固定します。手動校正を試すときは固定を解除してください。",
                    "Demo   /   Simulated replies and angles. Hold example sets 20, 40, 60 and 80%. Uncheck it to try manual calibration.")
                : L("入力は平滑化後の握り具合です。応答欄はドライバーが返した補正量の最大値で、ゲーム内の動作判定ではありません。",
                    "Input shows smoothed grip. Reply shows peak correction reported by the driver, not an in-game result."), 13, Muted)
            .Margin = new Thickness(6, 9, 6, 1);
        renders.Add(s =>
        {
            string HandState(int i) => s.Rows[i].Seen ? L("入力あり", "Live") :
                s.Linked ? L("入力待ち", "Waiting") : L("未接続", "Offline");
            left.Text = L("左手   /   ", "Left   /   ") + HandState(0);
            right.Text = L("右手   /   ", "Right   /   ") + HandState(2);
            count.Text = L("選択 ", "Selected ") + s.Rows.Count(x => x.Settings.Selected)
                + L(" 指     応答 ", "     Replies ") + s.Rows.Count(x => x.Applied) + L(" 指", "");
            saved.Text = !s.CanEdit || owner.SmoothingError ? L("設定保護中", "Settings locked")
                : s.Saving ? L("保存中…", "Saving…") : L("自動保存", "Auto-save");
            string message = !s.CanEdit ? L("補正の設定を保存できません。全指 OFF：", "Assist locked, all OFF: ") + s.SaveError
                : owner.SmoothingError ? L("平滑化設定を復旧してください。追加補正は停止中です。", "Restore smoothing settings. Assist is locked.")
                : !owner.AssistPermitted ? L("平滑化マスターが OFF です。追加補正も停止中です。", "Smoothing master OFF. Assist disabled.")
                : s.Message.Contains(".bad") ? s.Message : "";
            notice.Text = message;
            notice.Visibility = message.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        });
        UpdateVisibility();
    }

    private static Grid GridOf(double height)
    {
        var grid = new Grid { Height = height };
        foreach (int width in new[] { 126, 208, 110, 149, 149, 164, 170 })
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(width, GridUnitType.Star) });
        return grid;
    }

    private void BuildFinger(Panel body, int i)
    {
        var hand = (Hand)(i / 2);
        var finger = (Finger)(i % 2);
        string key = $"{hand}{finger}";
        string name = FingerName(i);
        var accent = Side(i < 2);
        var grid = GridOf(74);
        Add(body, new Border { Child = grid, BorderBrush = Rule,
            BorderThickness = new Thickness(0, i == 2 ? 2 : 1, 0, 0) });
        Add(grid, new Border { Background = accent, Width = 4, CornerRadius = new CornerRadius(2),
            Margin = new Thickness(0, 9, 0, 9), HorizontalAlignment = HorizontalAlignment.Left });
        StackPanel Cell(int index)
        {
            var cell = Add(grid, new StackPanel { Margin = new Thickness(7, 0, 7, 0), VerticalAlignment = VerticalAlignment.Center });
            Grid.SetColumn(cell, index);
            return cell;
        }
        var box = Add(Cell(0), new CheckBox { Content = name, FontSize = 15, FontWeight = FontWeights.SemiBold }, "Enable_" + key);
        var gauge = Add(Cell(1), new AssistGauge(accent, (Brush)studio.Resources["Track"], Ink, Muted), "Input_" + key);
        AutomationProperties.SetName(gauge, name + L(" 握り具合", " input"));
        gauges[i] = gauge;
        var response = Cell(2);
        var status = Label(response, "", 13, Muted, true);
        var degrees = Label(response, "", 15, Ink, true);
        degrees.FontFamily = new FontFamily("Consolas");
        bool updating = true;
        void Edit(Func<FingerSettings, FingerSettings> change)
        {
            if (updating || closed) return;
            session.Adjust(hand, finger, change);
        }
        void SelectFinger(object sender, RoutedEventArgs e)
        {
            if (updating) return;
            Edit(s => s with { Selected = owner.AssistPermitted && box.IsChecked == true });
            Render();
        }
        box.Checked += SelectFinger;
        box.Unchecked += SelectFinger;
        Slider ControlAt(Panel p, string id, string caption, Func<FingerSettings, int, FingerSettings> edit)
        {
            var line = Add(p, new DockPanel());
            var number = Label(line, "0", 15, Ink, true);
            if (id == "Sensitivity") number.Text = "100";
            number.FontFamily = new FontFamily("Consolas");
            number.Width = 38;
            number.TextAlignment = TextAlignment.Right;
            DockPanel.SetDock(number, Dock.Right);
            var slider = Add(line, new Slider { Maximum = 100, Foreground = accent, IsMoveToPointEnabled = true,
                TickFrequency = 1, SmallChange = 1, LargeChange = 10, IsSnapToTickEnabled = true }, id + "_" + key);
            AutomationProperties.SetName(slider, name + " " + caption);
            slider.PreviewMouseWheel += (_, e) => e.Handled = true;
            slider.ValueChanged += (_, e) =>
            {
                int v = (int)Math.Round(e.NewValue);
                number.Text = v.ToString();
                Edit(s => edit(s, v));
            };
            return slider;
        }
        var dead = ControlAt(Cell(3), "Dead", L("デッドゾーン", "dead zone"), (s,v) => s with { DeadZone = v });
        var level = ControlAt(Cell(4), "Level", L("補正の強さ", "strength"), (s,v) => s with { Level = v });
        Slider? limit = null, sensitivity = null;
        StackPanel? extra = null;
        if (finger == Finger.Pinky)
        {
            level.Maximum = 300;
            extra = Add(body, new StackPanel { Orientation = Orientation.Horizontal,
                Margin = new Thickness(12, 0, 12, 8) });
            Label(extra, L("小指の上限 (°)", "Pinky limit (°)"), 14, accent, true);
            limit = ControlAt(extra, "Limit", "Limit", (s,v) => s with { Limit = v });
            limit.Width = 170;
            limit.Maximum = 45;
            Label(extra, L("入力感度 (%)", "Input gain (%)"), 14, accent, true);
            sensitivity = ControlAt(extra, "Sensitivity", "Sensitivity", (s,v) => s with { Sensitivity = v });
            sensitivity.Width = 180;
            sensitivity.Maximum = 300;
            sensitivity.Minimum = 100;
            Label(extra, L("初期値 10° / 100%　弱い入力から徐々に調整", "Default 10° / 100% · increase gradually"), 13, Muted);
        }
        var openCell = Cell(5);
        var separate = Add(openCell, new CheckBox { FontSize = 13 }, "Separate_" + key);
        void SeparateOpen(object sender, RoutedEventArgs e)
        {
            if (updating) return;
            Edit(s => s with { OpenOverride = separate.IsChecked == true ? s.DeadZone : null });
            Render();
        }
        separate.Checked += SeparateOpen;
        separate.Unchecked += SeparateOpen;
        var open = ControlAt(openCell, "Open", L("開き側", "open"), (s,v) => s.OpenOverride.HasValue ? s with { OpenOverride = v } : s);
        var choice = Add(Cell(6), new System.Windows.Controls.Primitives.UniformGrid { Rows = 1, Columns = 2 });
        var standard = Button(choice, "Standard_" + key, L("標準", "Default"), () => Edit(s => s with { Base = "standard" }));
        var personal = Button(choice, "Personal_" + key, L("個人", "Custom"), () => Edit(s => s with { Base = "personal" }));
        standard.Padding = personal.Padding = new Thickness(0, 7, 0, 7);
        personal.ToolTip = L("手動校正で採用した指だけ選べます。", "Requires an accepted manual measurement.");
        ToolTipService.SetShowOnDisabled(personal, true);
        void Chosen(Button b, bool selected)
        {
            b.Background = selected ? accent : Paper;
            b.Foreground = selected ? Paper : Ink;
            string title = b == standard ? L("標準", "Default") : L("個人", "Custom");
            string text = selected ? "✓ " + title : title;
            if (b.Content as string != text) b.Content = text;
            b.FontWeight = selected ? FontWeights.Bold : FontWeights.Normal;
            b.BorderBrush = selected ? accent : Rule;
            b.BorderThickness = new Thickness(selected ? 2 : 1);
            AutomationProperties.SetItemStatus(b, selected ? L("選択中", "Selected") : "");
        }
        renders.Add(s =>
        {
            var row = s.Rows[i];
            var v = row.Settings;
            updating = true;
            try
            {
                grid.IsEnabled = s.CanEdit;
                box.IsEnabled = owner.AssistPermitted;
                box.IsChecked = v.Selected;
                status.Text = row.Status switch {
                    "active" => L("補正中", "Active"), "nochange" => L("変化なし", "No change"),
                    "paused" => L("計測中", "Paused"), "pending" => L("応答待ち", "Pending"),
                    "waiting" => L("入力待ち", "No input"), _ => "OFF"
                };
                status.Foreground = row.Applied ? accent : Muted;
                degrees.Text = row.Delta is double d ? $"{d:0.0}°" : "—";
                if (!dead.IsMouseCaptureWithin) dead.Value = v.DeadZone;
                if (!level.IsMouseCaptureWithin) level.Value = v.Level;
                if (extra != null) extra.IsEnabled = s.CanEdit;
                if (limit != null && !limit.IsMouseCaptureWithin) limit.Value = v.Limit;
                if (sensitivity != null && !sensitivity.IsMouseCaptureWithin) sensitivity.Value = v.Sensitivity;
                separate.IsChecked = open.IsEnabled = v.OpenOverride.HasValue;
                separate.Content = v.OpenOverride.HasValue ? L("個別", "Separate") : L("個別  /  連動中", "Separate · linked");
                if (!open.IsMouseCaptureWithin) open.Value = v.OpenOverride ?? v.DeadZone;
                personal.IsEnabled = row.HasPersonal;
                Chosen(standard, row.ActiveBase == "standard");
                Chosen(personal, row.ActiveBase == "personal");
            }
            finally { updating = false; }
        });
        updating = false;
    }

    private static string FingerName(int i) => (i < 2 ? L("左  ", "L  ") : L("右  ", "R  "))
        + (i % 2 == 0 ? L("薬指", "Ring") : L("小指", "Little"));

    private void BuildMeasurement(Panel body, CheckBox? hold)
    {
        var wrap = new StackPanel { Margin = new Thickness(11, 7, 11, 9) };
        Add(body, new Border { Background = Canvas, Child = wrap, CornerRadius = new CornerRadius(8) });
        var bar = Add(wrap, new WrapPanel());
        Label(bar, L("手動校正  /  任意", "Manual calibration"), 16, Ink, true).Width = 165;
        void Measure(Hand? hand)
        {
            if (simulator is { HoldExample: false }) simulator.PrepareExample();
            session.StartCalibration(hand);
            Render();
        }
        var left = Button(bar, "MeasureLeft", L("左手", "Left"), () => Measure(Hand.Left));
        var right = Button(bar, "MeasureRight", L("右手", "Right"), () => Measure(Hand.Right));
        var both = Button(bar, "MeasureBoth", L("両手", "Both"), () => Measure(null));
        var cancel = Button(bar, "CancelMeasure", L("中止", "Cancel"), () => { session.CancelCalibration(); Render(); });
        var phase = Label(bar, "", 14, Ink, true);
        var help = Label(wrap, "", 13, Muted);
        renders.Add(s =>
        {
            bool idle = s.Phase == "idle";
            if (hold != null) hold.IsEnabled = idle;
            left.IsEnabled = idle && s.CanEdit && s.Rows[0].Seen;
            right.IsEnabled = idle && s.CanEdit && s.Rows[2].Seen;
            both.IsEnabled = left.IsEnabled && right.IsEnabled;
            cancel.IsEnabled = !idle;
            string hand = s.MeasuringHand switch { Hand.Left => L("左手", "Left"), Hand.Right => L("右手", "Right"), _ => L("両手", "Both") };
            phase.Text = idle ? (s.Rows.Any(x => x.Result != null) ? L("結果を指ごとに確認   ↓", "Check each result   ↓") : "")
                : hand + (s.Phase == "prep" ? L("   準備   ", "   Ready   ") : L("   計測   残り ", "   Measuring   ")) + $"{s.Remaining:0.0} s";
            help.Text = !idle ? L("計測する指の補正を一時停止中。開いた状態から 10 秒で 3 往復。握る・開くたびに少し止め、最後は開きます。",
                "Assist paused on measured fingers. Start open. Grip and release three times in 10 seconds. Hold at each end; finish open.")
                : L("10 秒間で 3 往復。採用した指だけ個人基準に切り替えます。再計測するには、もう一度手を選んでください。",
                    "Three grips in 10 seconds. Only accepted measurements change profiles. Select a hand again to retry.");
        });
        for (int i = 0; i < 4; i++)
        {
            int index = i;
            Hand hand = (Hand)(i / 2);
            Finger finger = (Finger)(i % 2);
            string key = $"{hand}{finger}";
            var line = Add(wrap, new DockPanel());
            var buttons = Add(line, new WrapPanel());
            DockPanel.SetDock(buttons, Dock.Right);
            var accept = Button(buttons, "Accept_" + key, L("採用して保存", "Accept & save"), () => session.AcceptCalibration(hand, finger));
            Button(buttons, "Keep_" + key, L("却下", "Discard"), () => { session.RejectCalibration(hand, finger); Render(); });
            var result = Label(line, "", 13, Ink);
            renders.Add(s =>
            {
                var m = s.Rows[index].Result;
                line.Visibility = m == null ? Visibility.Collapsed : Visibility.Visible;
                if (m == null) return;
                accept.Visibility = m.Ok ? Visibility.Visible : Visibility.Collapsed;
                buttons.IsEnabled = s.CanEdit && s.Phase == "idle" && !s.Saving;
                result.Text = FingerName(index) + "    " + L(m.Text,
                    (m.Ok ? "Ready" : "Not usable • Keep profile and retry") + $"    {m.Used}/{m.Cycles} cycles");
            });
        }
    }
}
#endif
