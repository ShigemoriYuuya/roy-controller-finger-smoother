// File: gui/PresetNameDialog.cs
using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace FingerSmootherGui;

/// <summary>
/// プリセット名の入力ダイアログ（Windows 95 風）。
/// 初期値を全選択した状態で開くので、VR 内ではキーボードを使わずに [OK] だけで確定できる。
/// </summary>
public sealed class PresetNameDialog : Window
{
    private readonly TextBox _box;
    private readonly Func<string, string?> _validate;

    public string EnteredName => _box.Text.Trim();

    /// <param name="validate">入力値を検証し、問題があればエラー文、なければ null を返す</param>
    public PresetNameDialog(Window owner, string title, string initialName, Func<string, string?> validate)
    {
        _validate = validate;
        Owner = owner;
        Title = title;
        Width = 360;
        SizeToContent = SizeToContent.Height;
        WindowStyle = WindowStyle.SingleBorderWindow;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        Background = new SolidColorBrush(Color.FromRgb(192, 192, 192));
        if (Application.Current.TryFindResource("RetroFont") is FontFamily font)
        {
            FontFamily = font;
        }
        FontSize = 12;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
        TextOptions.SetTextRenderingMode(this, TextRenderingMode.Aliased);
        UseLayoutRounding = true;

        var root = new StackPanel { Margin = new Thickness(12) };
        root.Children.Add(new TextBlock
        {
            Text = Loc.Format("S.Dialog.Prompt", PresetCatalog.MaxNameLength),
            Margin = new Thickness(0, 0, 0, 6)
        });

        _box = new TextBox
        {
            Text = initialName,
            MaxLength = PresetCatalog.MaxNameLength,
            Height = 24,
            VerticalContentAlignment = VerticalAlignment.Center
        };
        root.Children.Add(_box);

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 12, 0, 0)
        };
        var ok = new Button { Content = Loc.Get("S.Dialog.Ok"), Width = 76, Height = 26, IsDefault = true, Margin = new Thickness(0, 0, 8, 0) };
        var cancel = new Button { Content = Loc.Get("S.Dialog.Cancel"), Width = 76, Height = 26, IsCancel = true };
        ok.Click += (_, _) => OnOk();
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        root.Children.Add(buttons);

        Content = root;
        Loaded += (_, _) =>
        {
            _box.Focus();
            _box.SelectAll();
        };
    }

    private void OnOk()
    {
        string? error = _validate(EnteredName);
        if (error != null)
        {
            // ダイアログは閉じずに再入力させる
            MessageBox.Show(this, error, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            _box.Focus();
            _box.SelectAll();
            return;
        }
        DialogResult = true;
    }
}
