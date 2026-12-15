#if ROY_PREVIEW
using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using RoyPreview.Research;

namespace FingerSmootherGui;

internal sealed partial class PreviewHost
{
    private ResearchRecorder? recorder;
    private Action? renderResearch;
    private bool paused, finishing, exporting;
    private string feedback = "";
    private Window ResearchWindow =>
#if ROY_OWNER_PREVIEW
        studio;
#else
        owner;
#endif
    private string ResearchRoot => Path.Combine(PreviewOptions.Settings, "Research");

    private void StartRecording()
    {
#if ROY_OWNER_PREVIEW
        recordingRequested = true;
        if (recorder is { IsStopped: true, HasCompletedSummary: false }) researchFailed = true;
#endif
        recorder ??= new ResearchRecorder(ResearchRoot);
        recorder.Start();
        paused = finishing = false;
        session.Observation = recorder.Offer;
    }

    private void BuildResearch()
    {
        var panel = Page(research, L("にぎにぎ研究", "Grip research"), "ResearchTab");
        Line(panel, L("任意参加   /   起動ごとに OFF   /   補正と独立   /   外部送信なし",
                      "Opt in each launch   /   Independent of Assist   /   No uploads"), true);
#if ROY_OWNER_PREVIEW
        Line(panel, L("平滑化後の薬指と小指の反復開閉、角度候補、棄却理由、欠測、任意の申告をローカルに記録します。" +
                      "連続骨格は保存せず、候補の反映・学習もしません。平滑化画面の「×」で記録を確定して終了します。",
                      "Record grip cycles, candidates, rejections, gaps and optional labels locally. " +
                      "No continuous skeleton log, application or learning. Close the Smoother to finish recording and quit."));
#else
        Line(panel, L("平滑化後・補正前の薬指と小指を観測し、反復開閉、角度候補、棄却理由、欠測、任意の申告をローカルに記録します。"
                    + "連続骨格は保存せず、候補の反映・学習もしません。補正が OFF でも使えます。× はトレイに格納するだけです。",
                      "Observe ring and little fingers after smoothing, before Assist. Save repeated grips, angle candidates, rejection reasons, gaps and optional labels locally. "
                    + "No continuous skeleton log, application or learning. Works with Assist off. Closing the window only hides it in the tray."));
#endif
        Line(panel, L("記録上限 8 MiB。本人が確認して書き出す匿名集計は別。保存先：", "8 MiB log cap; confirmed summary exports are separate. Folder: ") + ResearchRoot);
        var bar = Add(panel, new WrapPanel());
        var start = Button(bar, "RecordStart", L("研究記録を開始", "Start recording"), () => Control(StartRecording));
        var pause = Button(bar, "RecordPause", L("一時停止", "Pause"), () => Control(() =>
        {
            session.Observation = null;
            recorder!.Pause();
            paused = true;
        }));
        var resume = Button(bar, "RecordResume", L("再開", "Resume"), () => Control(() =>
        {
            recorder!.Resume();
            paused = false;
            session.Observation = recorder.Offer;
        }));
        var stop = Button(bar, "RecordStop", L("研究記録を終了", "End recording"), () => Control(() =>
        {
            session.Observation = null;
            finishing = true;
            paused = false;
            recorder!.Stop();
        }));
        var status = Line(panel, "", true);
        Line(panel, L("受付は左右別に24秒間です。開く・握るを3往復、両端で短く止めます。受付や申告がなくても観測できます。",
                      "Arm either hand for 24 seconds. Repeat three open–close cycles with short holds at both ends. Arming and labels are optional."));
        var hands = Add(panel, new StackPanel());
        foreach (int hand in new[] { 0, 1 })
        {
            string side = hand == 0 ? "Left" : "Right";
            var row = Add(hands, new WrapPanel());
            Button(row, "Arm" + side, hand == 0 ? L("左手を受付", "Arm left") : L("右手を受付", "Arm right"),
                () => Control(() => recorder!.Arm(hand)));
            var kinds = new[] {
                ("normal", L("通常操作", "Normal use")), ("regrip", L("持ち替え", "Regrip")),
                ("intent", L("校正目的", "Intentional grips")), ("cancel", L("中断", "Interrupted")),
                ("unknown", L("意図不明", "Unknown")), ("game_ok", L("本人確認：成立", "I confirmed success")),
                ("game_no", L("本人確認：不成立", "I confirmed failure"))
            };
            var label = Add(row, new ComboBox { Margin = new Thickness(3), MinWidth = 166,
                VerticalContentAlignment = VerticalAlignment.Center }, "Kind" + side);
            foreach (var kind in kinds)
#if ROY_OWNER_PREVIEW
                if (!PreviewOptions.Isolated || !kind.Item1.StartsWith("game_", StringComparison.Ordinal)) label.Items.Add(kind.Item2);
#else
                if (!PreviewOptions.Demo || !kind.Item1.StartsWith("game_", StringComparison.Ordinal)) label.Items.Add(kind.Item2);
#endif
            label.SelectedIndex = 0;
            Button(row, "Label" + side, hand == 0 ? L("左手の申告を記録", "Label left") : L("右手の申告を記録", "Label right"),
                () => Control(() => recorder!.Label(hand, kinds[label.SelectedIndex].Item1)));
        }
        Line(panel, L("終了後は最新の1回を確認・削除できます。次の開始後は以前の記録をフォルダーで管理してください。集計は別ファイルです。",
                      "After stopping, review or delete the last session. Manage earlier sessions and exported copies in the folder."));
        var files = Add(panel, new WrapPanel());
        var open = Button(files, "OpenResearch", L("保存先を開く", "Open folder"), () => Control(() =>
        {
            CheckFolder();
            Process.Start(new ProcessStartInfo(ResearchRoot) { UseShellExecute = true });
        }));
        var export = Button(files, "ExportResearch", L("匿名集計を確認", "Review summary"), () => Control(ReviewSummary));
        var delete = Button(files, "DeleteResearch", L("今回の記録を削除", "Delete this session"), () => Control(() =>
        {
            if (MessageBox.Show(ResearchWindow, L("今回の研究記録だけを削除しますか？ 書き出した集計は残ります。",
                "Delete only this session? Exported summaries are kept."), "Roy Preview",
                MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            recorder!.DeleteSession();
            recorder.Dispose();
            recorder = null;
            feedback = L("今回の研究記録を削除しました。", "Deleted this session.");
        }));
        var result = Line(panel, "");
        result.Foreground = SystemParameters.HighContrast ? SystemColors.WindowTextBrush : Brushes.DarkRed;
        renderResearch = () =>
        {
            bool stopped = recorder?.IsStopped != false;
            bool recording = recorder?.IsRunning == true;
            if (stopped) session.Observation = null;
            start.IsEnabled = stopped && !exporting;
            pause.IsEnabled = hands.IsEnabled = recording;
            resume.IsEnabled = paused && !stopped && !finishing;
            stop.IsEnabled = !stopped && !finishing;
            open.IsEnabled = recorder != null;
            delete.IsEnabled = recorder != null && stopped && !exporting;
            export.IsEnabled = recorder?.HasCompletedSummary == true && !exporting;
            bool incomplete = recorder != null && stopped && !recorder.HasCompletedSummary;
#if ROY_OWNER_PREVIEW
            researchFailed |= incomplete;
#endif
            status.Foreground = SystemParameters.HighContrast ? SystemColors.WindowTextBrush :
                incomplete ? Brushes.DarkRed : Brushes.Navy;
            status.Text = (recorder?.StatusText ?? L("研究 OFF", "Research off"))
                + (session.ObservationErrors > 0 ? L("  観測エラー：", "   Observer errors: ") + session.ObservationErrors : "");
            result.Text = feedback;
            research.Header = L("にぎにぎ研究", "Grip research")
                + (incomplete ? L("  ! 記録失敗", "  ! Log failed") : recording ? " ● REC" : paused && !stopped ? " Ⅱ" : "");
        };
    }

    private void Control(Action action)
    {
        feedback = "";
        try { action(); }
        catch (Exception ex) { ShowResearchError(ex); }
        RefreshResearch();
    }

    private void RefreshResearch()
    {
        try { renderResearch?.Invoke(); }
        catch (Exception ex) { ShowResearchError(ex); }
    }

    private void ShowResearchError(Exception ex)
    {
        feedback = L("研究操作が失敗しました。補正と平滑化は継続します。", "Research operation failed. Smoothing and Assist continue. ")
            + " (" + ex.GetType().Name + ")";
    }

    private void CheckFolder()
    {
        for (string? d = ResearchRoot; d != null; d = Path.GetDirectoryName(d))
            if ((File.GetAttributes(d) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory)
                throw new IOException("Invalid research directory.");
    }

    private void ReviewSummary()
    {
        if (recorder?.HasCompletedSummary != true || exporting) return;
        string text = recorder.ExportSummary();
        var body = new DockPanel { Margin = new Thickness(12) };
        var confirm = new Window { Title = L("保存する内容の確認", "Check the exact contents"), Owner = ResearchWindow,
            Width = 590, Height = 420, WindowStartupLocation = WindowStartupLocation.CenterOwner, Content = body };
        var caption = Line(body, L("この内容だけを研究フォルダーに保存します。送信はしません。",
                                   "Only these contents will be saved in the research folder. Nothing is sent."), true);
        DockPanel.SetDock(caption, Dock.Top);
        var buttons = Add(body, new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right });
        DockPanel.SetDock(buttons, Dock.Bottom);
        Button(buttons, "CancelExport", L("キャンセル", "Cancel"), () => confirm.DialogResult = false).IsCancel = true;
        Button(buttons, "ConfirmExport", L("確認して保存", "Confirm and save"), () => confirm.DialogResult = true);
        Add(body, new TextBox { Text = text, IsReadOnly = true, TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, FontFamily = new FontFamily("Consolas"), Padding = new Thickness(8) });
        if (confirm.ShowDialog() == true && !closed) _ = WriteSummary(text);
    }

    private async Task WriteSummary(string text)
    {
        exporting = true;
        try
        {
            string name = $"summary-{Guid.NewGuid():N}.json";
            await Task.Run(() =>
            {
                CheckFolder();
                using var file = new FileStream(Path.Combine(ResearchRoot, name), FileMode.CreateNew, FileAccess.Write);
                file.Write(Encoding.UTF8.GetBytes(text));
            });
            feedback = L("集計を保存しました：", "Summary saved: ") + name;
        }
        catch (Exception ex) { ShowResearchError(ex); }
        finally { exporting = false; }
    }
}
#endif
