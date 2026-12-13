// File: gui/FingerCard.cs
using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace FingerSmootherGui;

public sealed class FingerCard : Border
{
    private readonly CheckBox _enabledCheck;
    private readonly SliderRow _minCutoffRow;
    private readonly SliderRow _betaRow;
    private readonly SliderRow _deadzoneRow;
    private readonly SliderRow _dCutoffRow;

    private bool _suppressEvents;
    public event Action<FingerJsonModel>? ValueChanged;

    /// <param name="titleKey">String resource key of the finger name (follows the UI language)</param>
    /// <param name="subtitleKey">String resource key of the description</param>
    public FingerCard(string titleKey, string subtitleKey, bool showQuickPresets = true, bool showSliders = true)
    {
        // 90年代のHTML <fieldset> 風: 溝のある枠（GroupBox）の見出しに指名のチェックボックスを置く
        Margin = new Thickness(6);
        var group = new GroupBox { Padding = new Thickness(8, 6, 8, 4) };

        var root = new StackPanel();

        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        _enabledCheck = new CheckBox
        {
            FontSize = 14,
            FontWeight = FontWeights.Bold,
            Foreground = new SolidColorBrush(Color.FromRgb(0, 0, 128)),
            VerticalContentAlignment = VerticalAlignment.Center
        };
        _enabledCheck.SetResourceReference(ContentControl.ContentProperty, titleKey);
        _enabledCheck.Checked += (_, _) => RaiseChanged();
        _enabledCheck.Unchecked += (_, _) => RaiseChanged();
        group.Header = _enabledCheck;

        if (showQuickPresets)
        {
            var presetPanel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Left
            };
            var onlyLabel = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
            onlyLabel.SetResourceReference(TextBlock.TextProperty, "S.Card.ThisFingerOnly");
            presetPanel.Children.Add(onlyLabel);
            presetPanel.Children.Add(MakeQuickButton("S.Card.Weak", () => ApplyQuick(2.0f, 1.2f, 1.0f, 0.5f)));
            presetPanel.Children.Add(MakeQuickButton("S.Card.Medium", () => ApplyQuick(1.0f, 0.5f, 0.9f, 0.6f)));
            presetPanel.Children.Add(MakeQuickButton("S.Card.Strong", () => ApplyQuick(0.5f, 0.3f, 0.8f, 0.7f)));
            header.Children.Add(presetPanel);
        }

        if (header.Children.Count > 0)
        {
            root.Children.Add(header);
        }

        if (!string.IsNullOrWhiteSpace(subtitleKey))
        {
            var subtitleBlock = new TextBlock
            {
                Foreground = new SolidColorBrush(Color.FromRgb(64, 64, 64)),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 10)
            };
            subtitleBlock.SetResourceReference(TextBlock.TextProperty, subtitleKey);
            root.Children.Add(subtitleBlock);
        }

        _minCutoffRow = new SliderRow(
            "S.Card.MinCutoff",
            0.3, 10.0, 0.1, "0.0", RaiseChanged);
        _betaRow = new SliderRow(
            "S.Card.Beta",
            0.0, 5.0, 0.1, "0.0", RaiseChanged);
        _deadzoneRow = new SliderRow(
            "S.Card.Deadzone",
            0.0, 5.0, 0.1, "0.0°", RaiseChanged);
        _dCutoffRow = new SliderRow(
            "S.Card.DCutoff",
            0.5, 5.0, 0.1, "0.0", RaiseChanged);

        // showSliders=false でも行は生成して値を保持する（ReadCurrent で JSON の値を壊さないため）
        group.Content = root;
        Child = group;
        if (!showSliders)
        {
            return;
        }

        root.Children.Add(_minCutoffRow);
        root.Children.Add(_betaRow);
        root.Children.Add(_deadzoneRow);

        var advancedExpander = new Expander
        {
            Margin = new Thickness(0, 2, 0, 0),
            Content = _dCutoffRow
        };
        advancedExpander.SetResourceReference(HeaderedContentControl.HeaderProperty, "S.Card.Advanced");
        root.Children.Add(advancedExpander);
    }

    public void LoadFrom(FingerJsonModel model)
    {
        _suppressEvents = true;
        _enabledCheck.IsChecked = model.Enabled;
        _minCutoffRow.SetValue(model.MinCutoff);
        _betaRow.SetValue(model.Beta);
        _deadzoneRow.SetValue(model.DeadzoneDeg);
        _dCutoffRow.SetValue(model.DCutoff);
        _suppressEvents = false;
    }

    public FingerJsonModel ReadCurrent() => new()
    {
        Enabled = _enabledCheck.IsChecked == true,
        MinCutoff = (float)_minCutoffRow.Value,
        Beta = (float)_betaRow.Value,
        DeadzoneDeg = (float)_deadzoneRow.Value,
        DCutoff = (float)_dCutoffRow.Value
    };

    // 組み込みプリセット（[標準] 強め / 弱め）と同じスケール。dCutoff も揃える。
    private void ApplyQuick(float minCutoff, float beta, float dCutoff, float deadzone)
    {
        _suppressEvents = true;
        _enabledCheck.IsChecked = true;
        _minCutoffRow.SetValue(minCutoff);
        _betaRow.SetValue(beta);
        _dCutoffRow.SetValue(dCutoff);
        _deadzoneRow.SetValue(deadzone);
        _suppressEvents = false;
        RaiseChanged();
    }

    private void RaiseChanged()
    {
        if (_suppressEvents) return;
        ValueChanged?.Invoke(ReadCurrent());
    }

    private static Button MakeQuickButton(string labelKey, Action onClick)
    {
        var btn = new Button
        {
            // VRレーザーポインターでも誤爆しにくいサイズ
            Width = 54,
            MinWidth = 54,
            Height = 26,
            Padding = new Thickness(0),
            Margin = new Thickness(4, 0, 0, 0)
        };
        btn.SetResourceReference(ContentControl.ContentProperty, labelKey);
        btn.Click += (_, _) => onClick();
        return btn;
    }

    private sealed class SliderRow : StackPanel
    {
        private readonly Slider _slider;
        private readonly TextBox _box;
        private readonly string _format;
        private bool _updating;
        // The value this row stands for. A value loaded from config.json may be outside the slider's range
        // (or between its ticks); it is kept as it is until the user edits this row, so editing another
        // setting of the card does not silently change it.
        private double _value;

        public double Value => _value;

        /// <summary>
        /// Text for a value. Uses the row's format, but when that would show a different number (0.15 as "0.2"),
        /// shows up to 3 decimals instead, so the box does not hide a value loaded from config.json.
        /// </summary>
        private string FormatValue(double v)
        {
            string text = v.ToString(_format, CultureInfo.InvariantCulture);
            string number = text.Replace("°", "");
            if (!double.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out double shown) ||
                Math.Abs(shown - v) > 1e-6)
            {
                text = v.ToString("0.0##", CultureInfo.InvariantCulture) + (_format.EndsWith("°") ? "°" : "");
            }
            return text;
        }

        public SliderRow(string labelKey, double min, double max, double step, string format, Action onChanged)
        {
            _format = format;
            Margin = new Thickness(0, 0, 0, 10);

            var top = new DockPanel();
            var labelBlock = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
            labelBlock.SetResourceReference(TextBlock.TextProperty, labelKey);
            top.Children.Add(labelBlock);

            _box = new TextBox
            {
                Width = 58,
                Height = 22,
                HorizontalAlignment = HorizontalAlignment.Right,
                HorizontalContentAlignment = HorizontalAlignment.Right,
                VerticalContentAlignment = VerticalAlignment.Center
            };
            DockPanel.SetDock(_box, Dock.Right);
            top.Children.Add(_box);
            Children.Add(top);

            _slider = new Slider
            {
                Minimum = min,
                Maximum = max,
                TickFrequency = step,
                IsSnapToTickEnabled = true,
                // トラックをクリックした位置へ一発で移動（VR内で小さなつまみを掴まなくてよい）
                IsMoveToPointEnabled = true,
                Height = 28,
                Margin = new Thickness(0, 2, 0, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            Children.Add(_slider);

            _slider.ValueChanged += (_, _) =>
            {
                if (_updating) return;
                _value = _slider.Value;
                _updating = true;
                try
                {
                    _box.Text = FormatValue(_slider.Value);
                }
                finally
                {
                    _updating = false;
                }
                onChanged();
            };

            _box.LostFocus += (_, _) => CommitTextBox(onChanged);
            _box.KeyDown += (_, e) =>
            {
                if (e.Key == Key.Enter) CommitTextBox(onChanged);
            };
        }

        /// <summary>Shows a value (from a preset or config.json) without changing it. Non-finite values are ignored.</summary>
        public void SetValue(double val)
        {
            if (!double.IsFinite(val)) return;
            _value = val;
            _updating = true;
            try
            {
                _slider.Value = Math.Clamp(val, _slider.Minimum, _slider.Maximum);
                _box.Text = FormatValue(val);
            }
            finally
            {
                _updating = false;
            }
        }

        private void CommitTextBox(Action onChanged)
        {
            if (_updating) return;
            // Focus left the box (or Enter was pressed) without an edit: keep the value as it is, so a value
            // outside the slider's range is not changed by just clicking into the box.
            if (_box.Text.Trim() == FormatValue(_value)) return;
            string cleaned = _box.Text.Replace("°", "").Trim();
            // double.TryParse accepts "NaN" and "Infinity"; only finite numbers are taken. A typed value is
            // limited to the slider's range.
            if (double.TryParse(cleaned, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed) &&
                double.IsFinite(parsed))
            {
                SetValue(Math.Clamp(parsed, _slider.Minimum, _slider.Maximum));
                onChanged();
            }
            else
            {
                _updating = true;
                try
                {
                    _box.Text = FormatValue(_value);
                }
                finally
                {
                    _updating = false;
                }
            }
        }
    }
}
