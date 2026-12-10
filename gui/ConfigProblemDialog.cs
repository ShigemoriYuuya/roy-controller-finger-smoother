// File: gui/ConfigProblemDialog.cs
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace FingerSmootherGui;

public enum ConfigProblemChoice
{
    ContinueWithoutSaving,
    Retry,
    Exit
}

/// <summary>
/// Shown when config.json could not be read (Windows 95 style, like PresetNameDialog).
/// WPF's MessageBox has no Retry / custom three-button layout, so this is a small window of its own.
/// Only opened after the main window is visible (Owner must already be shown).
/// </summary>
public sealed class ConfigProblemDialog : Window
{
    public ConfigProblemChoice Choice { get; private set; } = ConfigProblemChoice.ContinueWithoutSaving;

    public ConfigProblemDialog(Window owner, string? error)
    {
        Owner = owner;
        Title = Loc.Get("S.ConfigError.Title");
        Width = 460;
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
            Text = Loc.Get("S.ConfigError.Message"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 8)
        });
        if (!string.IsNullOrWhiteSpace(error))
        {
            root.Children.Add(new TextBox
            {
                Text = error,
                IsReadOnly = true,
                TextWrapping = TextWrapping.Wrap,
                Foreground = new SolidColorBrush(Color.FromRgb(64, 64, 64)),
                Margin = new Thickness(0, 0, 0, 4)
            });
        }

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 12, 0, 0)
        };
        buttons.Children.Add(MakeButton("S.ConfigError.Retry", ConfigProblemChoice.Retry, isDefault: true));
        buttons.Children.Add(MakeButton("S.ConfigError.Continue", ConfigProblemChoice.ContinueWithoutSaving, isCancel: true));
        buttons.Children.Add(MakeButton("S.ConfigError.Exit", ConfigProblemChoice.Exit, last: true));
        root.Children.Add(buttons);

        Content = root;
    }

    private Button MakeButton(string key, ConfigProblemChoice choice, bool isDefault = false, bool isCancel = false, bool last = false)
    {
        var button = new Button
        {
            Content = Loc.Get(key),
            MinWidth = 76,
            Height = 26,
            Padding = new Thickness(8, 0, 8, 0),
            IsDefault = isDefault,
            IsCancel = isCancel,
            Margin = new Thickness(0, 0, last ? 0 : 8, 0)
        };
        button.Click += (_, _) =>
        {
            Choice = choice;
            DialogResult = true;
        };
        return button;
    }
}
