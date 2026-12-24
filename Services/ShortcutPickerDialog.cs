using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace GeminiDesk.Services;

/// <summary>
/// Sleek dark-mode modal dialog allowing the user to record a custom global shortcut for Quick Ask Pill.
/// </summary>
public sealed class ShortcutPickerDialog : Window
{
    private readonly TextBlock _previewText;
    private readonly TextBlock _hintText;
    private readonly Button _saveButton;
    private string _recordedShortcut;

    public string SelectedShortcut => _recordedShortcut;

    public ShortcutPickerDialog(string currentShortcut, bool isLightTheme = false)
    {
        _recordedShortcut = string.IsNullOrWhiteSpace(currentShortcut)
            ? HotkeyService.DefaultQuickAskShortcut
            : currentShortcut;

        Title = "Change Quick Ask Shortcut";
        Width = 400;
        Height = 230;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Topmost = true;
        Background = new SolidColorBrush(isLightTheme ? Color.FromRgb(248, 250, 252) : Color.FromRgb(17, 19, 24));
        Foreground = new SolidColorBrush(isLightTheme ? Color.FromRgb(31, 31, 31) : Color.FromRgb(240, 244, 249));
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");

        var root = new StackPanel { Margin = new Thickness(22, 18, 22, 18) };

        root.Children.Add(new TextBlock
        {
            Text = "Press your new Quick Ask shortcut",
            FontSize = 15.5,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 6)
        });

        _hintText = new TextBlock
        {
            Text = "Use at least one modifier (Alt, Ctrl, Shift, or Win) + a key.",
            FontSize = 12.5,
            Foreground = new SolidColorBrush(isLightTheme ? Color.FromRgb(95, 99, 104) : Color.FromRgb(154, 160, 166)),
            Margin = new Thickness(0, 0, 0, 14)
        };
        root.Children.Add(_hintText);

        var previewBorder = new Border
        {
            Background = new SolidColorBrush(isLightTheme ? Color.FromRgb(255, 255, 255) : Color.FromRgb(26, 30, 38)),
            BorderBrush = new SolidColorBrush(isLightTheme ? Color.FromRgb(26, 115, 232) : Color.FromRgb(59, 130, 246)),
            BorderThickness = new Thickness(1.5),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(14, 12, 14, 12),
            Margin = new Thickness(0, 0, 0, 18)
        };

        _previewText = new TextBlock
        {
            Text = _recordedShortcut,
            FontSize = 18,
            FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center,
            Foreground = new SolidColorBrush(isLightTheme ? Color.FromRgb(11, 87, 208) : Color.FromRgb(219, 234, 254))
        };
        previewBorder.Child = _previewText;
        root.Children.Add(previewBorder);

        var btnRow = new DockPanel { LastChildFill = false };

        var secondaryBg = new SolidColorBrush(isLightTheme ? Color.FromRgb(229, 234, 241) : Color.FromRgb(36, 40, 50));
        var secondaryFg = isLightTheme ? new SolidColorBrush(Color.FromRgb(31, 31, 31)) : Brushes.White;

        var resetBtn = new Button
        {
            Content = "Reset (Alt+Space)",
            Padding = new Thickness(12, 6, 12, 6),
            Background = secondaryBg,
            Foreground = secondaryFg,
            BorderThickness = new Thickness(0),
            Cursor = Cursors.Hand
        };
        resetBtn.Click += (_, _) =>
        {
            _recordedShortcut = HotkeyService.DefaultQuickAskShortcut;
            _previewText.Text = _recordedShortcut;
            if (_saveButton is not null) _saveButton.IsEnabled = true;
        };
        DockPanel.SetDock(resetBtn, Dock.Left);
        btnRow.Children.Add(resetBtn);

        _saveButton = new Button
        {
            Content = "Save",
            Padding = new Thickness(18, 6, 18, 6),
            Margin = new Thickness(8, 0, 0, 0),
            Background = new SolidColorBrush(isLightTheme ? Color.FromRgb(26, 115, 232) : Color.FromRgb(37, 99, 235)),
            Foreground = Brushes.White,
            FontWeight = FontWeights.SemiBold,
            BorderThickness = new Thickness(0),
            Cursor = Cursors.Hand
        };
        _saveButton.Click += (_, _) =>
        {
            DialogResult = true;
            Close();
        };
        DockPanel.SetDock(_saveButton, Dock.Right);
        btnRow.Children.Add(_saveButton);

        var cancelBtn = new Button
        {
            Content = "Cancel",
            Padding = new Thickness(14, 6, 14, 6),
            Background = secondaryBg,
            Foreground = secondaryFg,
            BorderThickness = new Thickness(0),
            Cursor = Cursors.Hand
        };
        cancelBtn.Click += (_, _) =>
        {
            DialogResult = false;
            Close();
        };
        DockPanel.SetDock(cancelBtn, Dock.Right);
        btnRow.Children.Add(cancelBtn);

        root.Children.Add(btnRow);
        Content = root;

        PreviewKeyDown += OnRecorderKeyDown;
    }

    private void OnRecorderKeyDown(object sender, KeyEventArgs e)
    {
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;

        if (key == Key.Escape && Keyboard.Modifiers == ModifierKeys.None)
        {
            e.Handled = true;
            DialogResult = false;
            Close();
            return;
        }

        if (HotkeyService.IsModifierKey(key))
        {
            e.Handled = true;
            return;
        }

        uint mods = 0;
        var wpfMods = Keyboard.Modifiers;
        if ((wpfMods & ModifierKeys.Control) != 0) mods |= NativeMethods.MOD_CONTROL;
        if ((wpfMods & ModifierKeys.Alt) != 0) mods |= NativeMethods.MOD_ALT;
        if ((wpfMods & ModifierKeys.Shift) != 0) mods |= NativeMethods.MOD_SHIFT;
        if ((wpfMods & ModifierKeys.Windows) != 0) mods |= NativeMethods.MOD_WIN;

        e.Handled = true;

        if (mods == 0)
        {
            _hintText.Text = "Please include Alt, Ctrl, Shift, or Win with your key.";
            _hintText.Foreground = new SolidColorBrush(Color.FromRgb(251, 191, 36));
            return;
        }

        string formatted = HotkeyService.FormatShortcut(mods, key);
        if (HotkeyService.TryParseShortcut(formatted, out _, out _, out string normalized))
        {
            _recordedShortcut = normalized;
            _previewText.Text = normalized;
            _hintText.Text = "Press Save to apply this shortcut.";
            _hintText.Foreground = new SolidColorBrush(Color.FromRgb(52, 211, 153));
            _saveButton.IsEnabled = true;
        }
    }
}
