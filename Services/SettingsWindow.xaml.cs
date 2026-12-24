using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace GeminiDesk.Services;

public sealed record SettingsCallbacks(
    Func<(bool CustomEnabled, string Shortcut, bool CopilotEnabled, bool Autostart, bool RunInBackground, bool AutoRefresh, bool MiniTopmost)> ReadState,
    Action<bool> SetCustomShortcutEnabled,
    Func<string?> ChangeShortcut,
    Action<bool> SetCopilotKeyEnabled,
    Action<bool> SetAutostartEnabled,
    Action<bool> SetRunInBackground,
    Action<bool> SetAutoRefreshOnOpen,
    Action<bool> SetMiniTopmost,
    Action EditCss,
    Action ReloadCss,
    Action OpenChromeExtensionSetup);

public partial class SettingsWindow : Window
{
    private const uint BorderColorDarkBgr = 0x002B2420;
    private const uint BorderColorLightBgr = 0x00E4DDD6;

    private readonly SettingsCallbacks _callbacks;
    private bool _isLightTheme;
    private bool _suppressEvents;
    private string? _pendingDownloadUrl;

    public SettingsWindow(SettingsCallbacks callbacks, bool isLightTheme)
    {
        _callbacks = callbacks ?? throw new ArgumentNullException(nameof(callbacks));
        InitializeComponent();

        string ver = UpdateService.GetCurrentVersionString();
        string arch = RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "ARM64" : "x64";
        HeaderVersionBadge.Text = $"v{ver} · {arch}";
        VersionSummaryText.Text = $"GeminiDesk v{ver} ({arch})";

        ApplyTheme(isLightTheme);
        SyncFromState();

        SourceInitialized += (_, _) => ApplyDwmFrame();
    }

    public void SyncFromState()
    {
        _suppressEvents = true;
        try
        {
            var s = _callbacks.ReadState();
            CustomShortcutToggle.IsChecked = s.CustomEnabled;
            ShortcutBadgeText.Text = string.IsNullOrWhiteSpace(s.Shortcut)
                ? HotkeyService.DefaultQuickAskShortcut
                : s.Shortcut;
            CopilotKeyToggle.IsChecked = s.CopilotEnabled;
            AutostartToggle.IsChecked = s.Autostart;
            RunInBackgroundToggle.IsChecked = s.RunInBackground;
            AutoRefreshToggle.IsChecked = s.AutoRefresh;
            MiniTopmostToggle.IsChecked = s.MiniTopmost;
            UpdateBackgroundNoticeVisual(s.RunInBackground);
        }
        finally
        {
            _suppressEvents = false;
        }
    }

    public void ApplyTheme(bool isLight)
    {
        _isLightTheme = isLight;

        static SolidColorBrush Br(byte a, byte r, byte g, byte b)
        {
            var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
            brush.Freeze();
            return brush;
        }

        if (isLight)
        {
            Resources["ModalBgBrush"] = Br(0xFF, 0xF7, 0xF9, 0xFC);
            Resources["HeaderBgBrush"] = Br(0xFF, 0xFF, 0xFF, 0xFF);
            Resources["CardBgBrush"] = Br(0xFF, 0xFF, 0xFF, 0xFF);
            Resources["CardBorderBrush"] = Br(0xFF, 0xE2, 0xE7, 0xF0);
            Resources["DividerBrush"] = Br(0x16, 0x0F, 0x17, 0x2A);
            Resources["PrimaryTextBrush"] = Br(0xFF, 0x18, 0x1C, 0x22);
            Resources["SecondaryTextBrush"] = Br(0xFF, 0x5F, 0x66, 0x72);
            Resources["SectionTitleBrush"] = Br(0xFF, 0x0B, 0x57, 0xD0);
            Resources["BadgeBgBrush"] = Br(0xFF, 0xEE, 0xF4, 0xFF);
            Resources["BadgeFgBrush"] = Br(0xFF, 0x0B, 0x57, 0xD0);
            Resources["BadgeBorderBrush"] = Br(0xFF, 0xC8, 0xDC, 0xFA);
            Resources["SecondaryBtnBgBrush"] = Br(0xFF, 0xF1, 0xF4, 0xF9);
            Resources["SecondaryBtnHoverBgBrush"] = Br(0xFF, 0xE4, 0xEA, 0xF3);
            Resources["SecondaryBtnFgBrush"] = Br(0xFF, 0x1F, 0x23, 0x29);
            Resources["AccentBtnBgBrush"] = Br(0xFF, 0x1A, 0x73, 0xE8);
            Resources["AccentBtnHoverBgBrush"] = Br(0xFF, 0x15, 0x5E, 0xC4);
            Resources["CloseHoverBgBrush"] = Br(0x14, 0x0F, 0x17, 0x2A);
            Resources["ToggleOffTrackBrush"] = Br(0xFF, 0xCB, 0xD2, 0xDF);
            Resources["ToggleOnTrackBrush"] = Br(0xFF, 0x1A, 0x73, 0xE8);
            Resources["ToggleThumbBrush"] = Br(0xFF, 0xFF, 0xFF, 0xFF);
            Resources["WarningBgBrush"] = Br(0xFF, 0xFF, 0xF8, 0xE6);
            Resources["WarningBorderBrush"] = Br(0xFF, 0xF3, 0xD1, 0x8A);
            Resources["WarningTextBrush"] = Br(0xFF, 0x9A, 0x5B, 0x00);
            Resources["InfoBgBrush"] = Br(0xFF, 0xF4, 0xF7, 0xFB);
            Resources["InfoBorderBrush"] = Br(0xFF, 0xE3, 0xE8, 0xF2);
            Resources["InfoTextBrush"] = Br(0xFF, 0x56, 0x5E, 0x6B);
            Resources["ScrollThumbBrush"] = Br(0x30, 0x0F, 0x17, 0x2A);
        }
        else
        {
            Resources["ModalBgBrush"] = Br(0xFF, 0x0D, 0x0F, 0x14);
            Resources["HeaderBgBrush"] = Br(0xFF, 0x10, 0x12, 0x18);
            Resources["CardBgBrush"] = Br(0xFF, 0x15, 0x18, 0x21);
            Resources["CardBorderBrush"] = Br(0xFF, 0x25, 0x2A, 0x38);
            Resources["DividerBrush"] = Br(0x18, 0xFF, 0xFF, 0xFF);
            Resources["PrimaryTextBrush"] = Br(0xFF, 0xF1, 0xF3, 0xF4);
            Resources["SecondaryTextBrush"] = Br(0xFF, 0x9A, 0xA0, 0xA6);
            Resources["SectionTitleBrush"] = Br(0xFF, 0x8A, 0xB4, 0xF8);
            Resources["BadgeBgBrush"] = Br(0xFF, 0x1B, 0x23, 0x33);
            Resources["BadgeFgBrush"] = Br(0xFF, 0xA8, 0xC7, 0xFA);
            Resources["BadgeBorderBrush"] = Br(0xFF, 0x2E, 0x3B, 0x55);
            Resources["SecondaryBtnBgBrush"] = Br(0xFF, 0x20, 0x25, 0x32);
            Resources["SecondaryBtnHoverBgBrush"] = Br(0xFF, 0x2B, 0x31, 0x42);
            Resources["SecondaryBtnFgBrush"] = Br(0xFF, 0xE8, 0xEA, 0xED);
            Resources["AccentBtnBgBrush"] = Br(0xFF, 0x25, 0x63, 0xEB);
            Resources["AccentBtnHoverBgBrush"] = Br(0xFF, 0x3B, 0x82, 0xF6);
            Resources["CloseHoverBgBrush"] = Br(0x18, 0xFF, 0xFF, 0xFF);
            Resources["ToggleOffTrackBrush"] = Br(0xFF, 0x31, 0x37, 0x47);
            Resources["ToggleOnTrackBrush"] = Br(0xFF, 0x3B, 0x82, 0xF6);
            Resources["ToggleThumbBrush"] = Br(0xFF, 0xFF, 0xFF, 0xFF);
            Resources["WarningBgBrush"] = Br(0xFF, 0x26, 0x1F, 0x12);
            Resources["WarningBorderBrush"] = Br(0xFF, 0x5E, 0x46, 0x18);
            Resources["WarningTextBrush"] = Br(0xFF, 0xF7, 0xC9, 0x7E);
            Resources["InfoBgBrush"] = Br(0xFF, 0x12, 0x15, 0x1E);
            Resources["InfoBorderBrush"] = Br(0xFF, 0x23, 0x2A, 0x39);
            Resources["InfoTextBrush"] = Br(0xFF, 0xA0, 0xA8, 0xB8);
            Resources["ScrollThumbBrush"] = Br(0x2B, 0xFF, 0xFF, 0xFF);
        }

        UpdateBackgroundNoticeVisual(RunInBackgroundToggle.IsChecked == true);
        ApplyDwmFrame();
    }

    private void UpdateBackgroundNoticeVisual(bool runInBackground)
    {
        if (runInBackground)
        {
            BackgroundNoticeBorder.SetResourceReference(BackgroundProperty, "InfoBgBrush");
            BackgroundNoticeBorder.SetResourceReference(BorderBrushProperty, "InfoBorderBrush");
            BackgroundNoticeText.SetResourceReference(ForegroundProperty, "InfoTextBrush");
            BackgroundNoticeText.Text = "If disabled, closing the window quits GeminiDesk completely. You may lose background features (instant Quick Ask shortcuts & Copilot key capture), and opening the app will be slightly slower.";
        }
        else
        {
            BackgroundNoticeBorder.SetResourceReference(BackgroundProperty, "WarningBgBrush");
            BackgroundNoticeBorder.SetResourceReference(BorderBrushProperty, "WarningBorderBrush");
            BackgroundNoticeText.SetResourceReference(ForegroundProperty, "WarningTextBrush");
            BackgroundNoticeText.Text = "Background mode is OFF — closing the window will fully quit GeminiDesk. Background Quick Ask shortcuts won't run while closed, and launching the app next time will be slightly slower.";
        }
    }

    private void ApplyDwmFrame()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;

        uint borderColor = _isLightTheme ? BorderColorLightBgr : BorderColorDarkBgr;
        NativeMethods.ApplyDarkModeAndRoundedCorners(hwnd, rounded: true, borderColorBgr: borderColor, darkMode: !_isLightTheme);
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close();
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }

    private void CustomShortcutToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents) return;
        _callbacks.SetCustomShortcutEnabled(CustomShortcutToggle.IsChecked == true);
        SyncFromState();
    }

    private void ChangeShortcut_Click(object sender, RoutedEventArgs e)
    {
        string? updated = _callbacks.ChangeShortcut();
        if (!string.IsNullOrWhiteSpace(updated))
        {
            ShortcutBadgeText.Text = updated;
        }
        SyncFromState();
    }

    private void CopilotKeyToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents) return;
        _callbacks.SetCopilotKeyEnabled(CopilotKeyToggle.IsChecked == true);
        SyncFromState();
    }

    private void AutostartToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents) return;
        _callbacks.SetAutostartEnabled(AutostartToggle.IsChecked == true);
        SyncFromState();
    }

    private void RunInBackgroundToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents) return;
        bool enabled = RunInBackgroundToggle.IsChecked == true;
        _callbacks.SetRunInBackground(enabled);
        UpdateBackgroundNoticeVisual(enabled);
    }

    private void AutoRefreshToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents) return;
        _callbacks.SetAutoRefreshOnOpen(AutoRefreshToggle.IsChecked == true);
    }

    private void MiniTopmostToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents) return;
        _callbacks.SetMiniTopmost(MiniTopmostToggle.IsChecked == true);
    }

    private void EditCss_Click(object sender, RoutedEventArgs e)
    {
        _callbacks.EditCss();
    }

    private void ReloadCss_Click(object sender, RoutedEventArgs e)
    {
        _callbacks.ReloadCss();
    }

    private void ChromeExt_Click(object sender, RoutedEventArgs e)
    {
        _callbacks.OpenChromeExtensionSetup();
    }

    private async void CheckUpdates_Click(object sender, RoutedEventArgs e)
    {
        CheckUpdatesButton.IsEnabled = false;
        CheckUpdatesButton.Content = "Checking...";
        DownloadUpdateButton.Visibility = Visibility.Collapsed;
        _pendingDownloadUrl = null;
        UpdateStatusText.Text = "Checking GitHub Releases...";

        try
        {
            var result = await UpdateService.CheckForUpdatesAsync();
            if (!result.Succeeded)
            {
                UpdateStatusText.Text = $"Could not check for updates: {result.ErrorMessage}";
            }
            else if (!result.UpdateAvailable)
            {
                UpdateStatusText.Text = $"You are running the latest version (v{result.CurrentVersion}).";
            }
            else
            {
                _pendingDownloadUrl = result.InstallerDownloadUrl ?? result.ReleaseUrl ?? UpdateService.ReleasesPageUrl;
                UpdateStatusText.Text = $"Update available: v{result.LatestVersion} (current: v{result.CurrentVersion}).";
                DownloadUpdateButton.Visibility = Visibility.Visible;
            }
        }
        catch (Exception ex)
        {
            UpdateStatusText.Text = $"Update check failed: {ex.Message}";
        }
        finally
        {
            CheckUpdatesButton.Content = "Check for Updates";
            CheckUpdatesButton.IsEnabled = true;
        }
    }

    private void DownloadUpdate_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(_pendingDownloadUrl))
        {
            UpdateService.OpenUrl(_pendingDownloadUrl);
        }
    }
}
