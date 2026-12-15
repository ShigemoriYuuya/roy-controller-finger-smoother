#if ROY_OWNER_PREVIEW
using System;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Media;

namespace FingerSmootherGui;

internal sealed class AssistGauge : FrameworkElement
{
    private readonly Brush accent, track, ink, tick;
    private readonly FormattedText?[] labels = new FormattedText[102];
    private double? value;

    internal AssistGauge(Brush accent, Brush track, Brush ink, Brush tick)
    {
        this.accent = accent;
        this.track = track;
        this.ink = ink;
        this.tick = tick;
        Height = 36;
    }

    internal void Set(double? input)
    {
        if (input == value) return;
        value = input;
        InvalidateVisual();
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        Array.Clear(labels);
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = Math.Max(0, RenderSize.Width - 53);
        dc.DrawRoundedRectangle(track, null, new Rect(0, 8, w, 16), 4, 4);
        if (value is double v && v > 0)
            dc.DrawRoundedRectangle(accent, null, new Rect(0, 8, w * v, 16), 4, 4);
        for (int n = 0; n <= 10; n++)
            dc.DrawRectangle(tick, null, new Rect((w - 1) * n / 10, 26, 1, n % 5 == 0 ? 6 : 3));
        int pct = value.HasValue ? (int)Math.Round(value.Value * 100) : 101;
        var label = labels[pct] ??= new FormattedText(pct == 101 ? "—" : pct + "%",
            CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Consolas"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal),
            18, ink, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        dc.DrawText(label, new Point(RenderSize.Width - label.Width - 2, (32 - label.Height) / 2));
    }
}
#endif
