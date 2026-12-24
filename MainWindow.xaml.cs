using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using GeminiDesk.Services;
using Microsoft.Web.WebView2.Core;
using DrawingColor = System.Drawing.Color;
using WpfEllipse = System.Windows.Shapes.Ellipse;
using WpfPath = System.Windows.Shapes.Path;

namespace GeminiDesk;

public partial class MainWindow : Window
{
    private enum WindowMode
    {
        Hidden,
        MiniChat,
        Full
    }

    private enum ContentViewMode
    {
        Web,
        Agent
    }

    // BGR format for DWMWA_BORDER_COLOR
    private const uint ChromeBorderColorDarkBgr = 0x001B1716;  // #16171B
    private const uint ChromeBorderColorLightBgr = 0x00E4DDD6; // #D6DDE4
    private static readonly TimeSpan SplashMaxWaitTimeout = TimeSpan.FromSeconds(12);
    private static readonly TimeSpan SplashNavigationTimeout = TimeSpan.FromSeconds(8);

    private readonly StartupMode _initialMode;
    private readonly AppSettings _settings;
    private readonly HotkeyService _hotkeyService;
    private readonly CssManager _cssManager;
    private readonly GeminiBridge _geminiBridge;
    private readonly TrayService _trayService;
    private readonly PillWindow _pillWindow;
    private readonly AgyAgentService _agyService;
    private readonly TaskCompletionSource<bool> _webViewReadyTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly DispatcherTimer _statusToastTimer;

    private CoreWebView2Environment? _sharedWebViewEnv;
    private IntPtr _hwnd = IntPtr.Zero;
    private HwndSource? _hwndSource;
    private WindowMode _mode = WindowMode.Hidden;
    private ContentViewMode _contentView = ContentViewMode.Web;
    private bool _isTransitioning;
    private bool _webViewInitStarted;
    private bool _isSending;
    private bool _isRestoringZoom;
    private bool _isNavigating;
    private bool _isVoiceHolding;
    private bool _voiceBackgroundWake;
    private bool _voiceForcedGeminiVisible;
    private bool _disposed;
    private bool _isLightTheme;
    private bool _initialSplashCompleted;
    private bool _splashBuiltForLight;
    private Window? _splashOverlay;
    private SettingsWindow? _settingsWindow;
    private Storyboard? _splashStoryboard;
    private CancellationTokenSource? _splashReloadCts;
    private TaskCompletionSource<bool>? _nextNavigationCompletedTcs;
    private CancellationTokenSource? _pillStreamCts;
    private CancellationTokenSource? _voicePollCts;

    public MainWindow(StartupMode initialMode = StartupMode.Full)
    {
        InitializeComponent();

        _initialMode = initialMode;
        _settings = AppSettings.Load();
        _isLightTheme = string.Equals(_settings.Theme, "light", StringComparison.OrdinalIgnoreCase);
        _hotkeyService = new HotkeyService(Dispatcher);
        _cssManager = new CssManager(Dispatcher, _settings.Theme);
        _geminiBridge = new GeminiBridge();
        _trayService = new TrayService(
            _settings.EnableCopilotKey,
            _settings.EnableCustomShortcut,
            _settings.QuickAskShortcut,
            _settings.AutoRefreshOnOpen,
            visible: _settings.RunInBackground);
        _pillWindow = new PillWindow(_settings);
        _agyService = new AgyAgentService();

        ApplyAppTheme(_isLightTheme, persist: false);
        ApplyBackgroundModeState();

        _statusToastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.5) };
        _statusToastTimer.Tick += (_, _) =>
        {
            _statusToastTimer.Stop();
            FadeOutStatusToast();
        };

        WireServices();

        SourceInitialized += MainWindow_SourceInitialized;
        Loaded += MainWindow_Loaded;
        Closing += MainWindow_Closing;
        Closed += MainWindow_Closed;

        ApplyInitialStartupMode();
    }

    private void WireServices()
    {
        _hotkeyService.QuickAskTriggered += OnQuickAskHotkeyTriggered;
        _hotkeyService.VoiceHoldStarted += OnVoiceHoldStarted;
        _hotkeyService.VoiceHoldReleased += OnVoiceHoldReleased;

        _pillWindow.PromptSubmitted += OnPillPromptSubmitted;
        _pillWindow.ExpandToFullRequested += () =>
        {
            CancelPillStreamPolling();
            SwitchToFullMode(forceMaximize: true, skipReopenRefresh: true);
            if (_contentView != ContentViewMode.Web)
            {
                _ = SwitchContentViewAsync(ContentViewMode.Web);
            }
        };
        _pillWindow.StopGenerationRequested += OnPillStopGenerationRequested;
        _pillWindow.NewChatRequested += OnPillNewChatRequested;
        WireAgentService();

        _cssManager.CssReloaded += _ =>
        {
            Dispatcher.BeginInvoke(() => ShowStatusToast("CSS reloaded"));
        };

        _trayService.OpenFullWindowRequested += () =>
        {
            Dispatcher.BeginInvoke(() => SwitchToFullMode());
        };

        _trayService.OpenAgentModeRequested += () =>
        {
            Dispatcher.BeginInvoke(async () =>
            {
                SwitchToFullMode(skipReopenRefresh: true);
                await SwitchContentViewAsync(ContentViewMode.Agent);
            });
        };

        _trayService.QuickAskPillRequested += () =>
        {
            Dispatcher.BeginInvoke(() => _pillWindow.ShowAndFocus());
        };

        _trayService.OpenSettingsRequested += () =>
        {
            Dispatcher.BeginInvoke(OpenSettingsModal);
        };

        _trayService.CustomShortcutToggled += enabled =>
        {
            Dispatcher.BeginInvoke(() => SetCustomShortcutEnabled(enabled));
        };

        _trayService.ChangeShortcutRequested += () =>
        {
            Dispatcher.BeginInvoke(() => ChangeQuickAskShortcut());
        };

        _trayService.CopilotKeyToggled += enabled =>
        {
            Dispatcher.BeginInvoke(() => SetCopilotKeyEnabled(enabled));
        };

        _trayService.AutoRefreshOnOpenToggled += enabled =>
        {
            Dispatcher.BeginInvoke(() => SetAutoRefreshOnOpen(enabled));
        };

        _trayService.EditCssRequested += () =>
        {
            Dispatcher.BeginInvoke(() => _cssManager.OpenCssInEditor());
        };

        _trayService.ReloadCssRequested += () =>
        {
            Dispatcher.BeginInvoke(async () => await ReloadCssWithFeedbackAsync());
        };

        _trayService.OpenChromeExtensionFolderRequested += () =>
        {
            Dispatcher.BeginInvoke(OpenChromeExtensionSetup);
        };

        _trayService.StartWithWindowsToggled += enabled =>
        {
            Dispatcher.BeginInvoke(() =>
            {
                AutostartService.SetEnabled(enabled, startInTray: _settings.RunInBackground);
                _settingsWindow?.SyncFromState();
            });
        };

        _trayService.CheckForUpdatesRequested += () =>
        {
            Dispatcher.BeginInvoke(async () => await CheckForUpdatesAsync(interactive: true));
        };

        _trayService.QuitRequested += () =>
        {
            Dispatcher.BeginInvoke(RequestQuit);
        };
    }

    private void ApplyInitialStartupMode()
    {
        StartupMode effectiveMode = _initialMode == StartupMode.Tray && !_settings.RunInBackground
            ? StartupMode.Full
            : _initialMode;

        switch (effectiveMode)
        {
            case StartupMode.Pill:
            case StartupMode.PillPreview:
            case StartupMode.Tray:
                // Create HWND and trigger Loaded off-screen so HotkeyService attaches and
                // WebView2 pre-warms silently with zero visual flash.
                _isTransitioning = true;
                try
                {
                    _mode = WindowMode.Hidden;
                    ShowInTaskbar = false;
                    ShowActivated = false;
                    Opacity = 0;
                    Width = 480;
                    Height = 480;
                    Left = -32000;
                    Top = -32000;
                    Show();
                }
                finally
                {
                    _isTransitioning = false;
                }
                break;

            case StartupMode.Full:
            default:
                SwitchToFullMode();
                break;
        }
    }

    private void MainWindow_SourceInitialized(object? sender, EventArgs e)
    {
        _hwnd = new WindowInteropHelper(this).Handle;
        _hwndSource = HwndSource.FromHwnd(_hwnd);
        _hwndSource?.AddHook(WindowProc);
        ApplyDwmFrame();

        _hotkeyService.Attach(_hwnd, _settings.EnableCopilotKey, _settings.EnableCustomShortcut, _settings.QuickAskShortcut);
        _trayService.UpdateShortcutState(_settings.EnableCopilotKey, _settings.EnableCustomShortcut, _hotkeyService.ActiveShortcutDisplay);

        if (_settings.EnableCustomShortcut && !_hotkeyService.IsCustomShortcutRegistered)
        {
            AppLogger.Warn($"Quick Ask shortcut '{_hotkeyService.ActiveShortcutDisplay}' unavailable on startup (Copilot key active={_hotkeyService.IsCopilotKeyActive}): {_hotkeyService.LastCustomShortcutWarning}");
        }
    }

    private IntPtr WindowProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == NativeMethods.WM_SIZE)
        {
            int sizeType = wParam.ToInt32();
            if (sizeType is NativeMethods.SIZE_MAXIMIZED or NativeMethods.SIZE_RESTORED)
            {
                // Always keep chrome padding, Restore/Maximize glyph, and DWM corners
                // 100% in sync with real Win32 HWND state — never gated by _isTransitioning.
                Dispatcher.BeginInvoke(DispatcherPriority.Send, () =>
                {
                    if (!_disposed)
                    {
                        UpdateMaximizedChromeState();
                        ApplyDwmFrame();
                        SyncSplashOverlayBounds();
                    }
                });
            }
        }

        return IntPtr.Zero;
    }

    private bool IsEffectivelyMaximized()
    {
        return (_hwnd != IntPtr.Zero && NativeMethods.IsZoomed(_hwnd)) ||
               WindowState == WindowState.Maximized;
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_initialMode == StartupMode.Pill)
            {
                _pillWindow.ShowAndFocus();
            }
            else if (_initialMode == StartupMode.PillPreview)
            {
                _pillWindow.ShowExpandedPreview();
            }

            if ((_initialMode == StartupMode.Tray || _initialMode == StartupMode.Pill || _initialMode == StartupMode.PillPreview) && _mode == WindowMode.Hidden)
            {
                _ = Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
                {
                    if (_mode == WindowMode.Hidden)
                    {
                        Hide();
                        Opacity = 1;
                        ShowActivated = true;
                    }
                });
            }

            await InitializeWebViewAsync();
            _ = ScheduleSilentUpdateCheckAsync();
        }
        catch (Exception ex)
        {
            AppLogger.Error("MainWindow_Loaded failed.", ex);
        }
    }

    private async Task InitializeWebViewAsync()
    {
        if (_webViewInitStarted) return;
        _webViewInitStarted = true;

        try
        {
            GeminiWebView.DefaultBackgroundColor = _isLightTheme ? DrawingColor.White : DrawingColor.Black;

            string extraArgs = Environment.GetEnvironmentVariable("WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS") ?? string.Empty;
            string bgFlags = "--disable-background-timer-throttling --disable-renderer-backgrounding";
            string combinedArgs = string.IsNullOrWhiteSpace(extraArgs) ? bgFlags : $"{extraArgs} {bgFlags}";

            var envOptions = new CoreWebView2EnvironmentOptions
            {
                AreBrowserExtensionsEnabled = true,
                AdditionalBrowserArguments = combinedArgs
            };

            var env = await CoreWebView2Environment.CreateAsync(
                browserExecutableFolder: null,
                userDataFolder: AppPaths.WebView2UserDataFolder,
                options: envOptions);
            _sharedWebViewEnv = env;

            await GeminiWebView.EnsureCoreWebView2Async(env);

            var core = GeminiWebView.CoreWebView2;
            core.Settings.AreDefaultContextMenusEnabled = true;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.AreDevToolsEnabled = true;
            core.Settings.IsZoomControlEnabled = true;
            core.Settings.AreBrowserAcceleratorKeysEnabled = true;

            core.NewWindowRequested += CoreWebView2_NewWindowRequested;
            core.NavigationStarting += CoreWebView2_NavigationStarting;
            core.NavigationCompleted += CoreWebView2_NavigationCompleted;
            core.PermissionRequested += CoreWebView2_PermissionRequested;
            core.ProcessFailed += CoreWebView2_ProcessFailed;
            core.ContextMenuRequested += CoreWebView2_ContextMenuRequested;
            core.WebMessageReceived += GeminiWebView_WebMessageReceived;

            GeminiWebView.ZoomFactorChanged += GeminiWebView_ZoomFactorChanged;
            ApplySavedZoomFactor();

            await _cssManager.AttachToWebViewAsync(core);
            await LoadBrowserExtensionsAsync(core.Profile);
            _geminiBridge.Attach(core);

            if (_mode != WindowMode.Hidden && _contentView == ContentViewMode.Web)
            {
                ShowSplashOverlayImmediate();
            }

            core.Navigate(GeminiBridge.GeminiAppUrl);
            _webViewReadyTcs.TrySetResult(true);

            AppLogger.Info("CoreWebView2 initialized and navigated to Gemini.");
        }
        catch (Exception ex)
        {
            AppLogger.Error("WebView2 initialization failed.", ex);
            HideSplashOverlayImmediate();
            LoadingOverlay.Visibility = Visibility.Visible;
            LoadingStatusText.Visibility = Visibility.Visible;
            LoadingStatusText.Text = "Microsoft Edge WebView2 Runtime is required to run GeminiDesk.\nInstall it and restart the app.";
            DownloadWebView2Button.Visibility = Visibility.Visible;
            _webViewReadyTcs.TrySetResult(false);
        }
    }

    private void ApplySavedZoomFactor()
    {
        double target = Math.Clamp(_settings.ZoomFactor, 0.5, 3.0);
        if (Math.Abs(GeminiWebView.ZoomFactor - target) < 0.005)
            return;

        _isRestoringZoom = true;
        try
        {
            GeminiWebView.ZoomFactor = target;
        }
        finally
        {
            _isRestoringZoom = false;
        }
    }

    private void CoreWebView2_NavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
    {
        _isNavigating = true;
    }

    private void GeminiWebView_ZoomFactorChanged(object? sender, EventArgs e)
    {
        if (_isRestoringZoom || _isNavigating || !_webViewInitStarted)
            return;

        double current = Math.Clamp(GeminiWebView.ZoomFactor, 0.5, 3.0);
        if (Math.Abs(current - _settings.ZoomFactor) >= 0.005)
        {
            _settings.ZoomFactor = current;
            _settings.Save();
        }
    }

    private async void CoreWebView2_NavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
    {
        ApplySavedZoomFactor();

        if (!e.IsSuccess && e.WebErrorStatus != CoreWebView2WebErrorStatus.OperationCanceled)
        {
            AppLogger.Warn($"WebView2 navigation completed with status: {e.WebErrorStatus}");
        }

        _nextNavigationCompletedTcs?.TrySetResult(e.IsSuccess);

        if (!_initialSplashCompleted)
        {
            _initialSplashCompleted = true;
            if (LoadingOverlay.Visibility != Visibility.Collapsed)
            {
                LoadingOverlay.Visibility = Visibility.Collapsed;
            }
            if (_splashOverlay is { IsVisible: true } && _splashReloadCts is null)
            {
                _ = WaitForGeminiReadyAndFadeSplashAsync();
            }
        }

        try
        {
            await Task.Delay(150);
            if (!_disposed)
            {
                ApplySavedZoomFactor();
            }
        }
        finally
        {
            _isNavigating = false;
        }
    }

    private void CoreWebView2_NewWindowRequested(object? sender, CoreWebView2NewWindowRequestedEventArgs e)
    {
        try
        {
            if (IsAuthOrInternalPopupUri(e.Uri))
            {
                AppLogger.Info($"Allowing WebView2 auth/internal popup: {e.Uri}");
                return;
            }

            if (Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri) &&
                (uri.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) ||
                 uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)))
            {
                e.Handled = true;
                Process.Start(new ProcessStartInfo(uri.AbsoluteUri)
                {
                    UseShellExecute = true
                });
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"NewWindowRequested handling error: {ex.Message}");
        }
    }

    private static bool IsAuthOrInternalPopupUri(string? uriString)
    {
        if (string.IsNullOrWhiteSpace(uriString) ||
            uriString.Equals("about:blank", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (!Uri.TryCreate(uriString, UriKind.Absolute, out var uri))
            return false;

        string host = uri.Host.ToLowerInvariant();
        if (host is "accounts.google.com"
            or "accounts.youtube.com"
            or "gds.google.com"
            or "myaccount.google.com"
            or "consent.google.com"
            or "oauth2.googleapis.com"
            or "login.microsoftonline.com"
            or "appleid.apple.com")
        {
            return true;
        }

        if (host.EndsWith(".google.com", StringComparison.Ordinal) || host == "google.com")
        {
            string path = uri.AbsolutePath;
            if (path.Contains("/ServiceLogin", StringComparison.OrdinalIgnoreCase) ||
                path.Contains("/signin", StringComparison.OrdinalIgnoreCase) ||
                path.Contains("/AccountChooser", StringComparison.OrdinalIgnoreCase) ||
                path.Contains("/o/oauth2", StringComparison.OrdinalIgnoreCase) ||
                path.Contains("/CheckCookie", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private void CoreWebView2_PermissionRequested(object? sender, CoreWebView2PermissionRequestedEventArgs e)
    {
        if (Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri) &&
            (uri.Host.Equals("gemini.google.com", StringComparison.OrdinalIgnoreCase) ||
             uri.Host.EndsWith(".google.com", StringComparison.OrdinalIgnoreCase)))
        {
            if (e.PermissionKind is CoreWebView2PermissionKind.ClipboardRead
                or CoreWebView2PermissionKind.Microphone)
            {
                e.State = CoreWebView2PermissionState.Allow;
                e.Handled = true;
                AppLogger.Info($"WebView2 permission auto-allowed: {e.PermissionKind}");
            }
        }
    }

    private void CoreWebView2_ProcessFailed(object? sender, CoreWebView2ProcessFailedEventArgs e)
    {
        AppLogger.Error($"WebView2 process failed: Kind={e.ProcessFailedKind}, Reason={e.Reason}");
        if (e.ProcessFailedKind == CoreWebView2ProcessFailedKind.RenderProcessExited)
        {
            Dispatcher.BeginInvoke(() =>
            {
                try
                {
                    GeminiWebView.CoreWebView2?.Reload();
                }
                catch (Exception ex)
                {
                    AppLogger.Error("Failed to reload WebView2 after renderer crash.", ex);
                }
            });
        }
    }

    // =========================================================================
    // EXTERNAL SINGLE-INSTANCE & HOTKEY COMMANDS
    // =========================================================================

    public void HandleExternalCommand(string command)
    {
        switch (command.ToUpperInvariant())
        {
            case "SHOW_PILL":
                _pillWindow.ShowAndFocus();
                break;
            case "SHOW_PILL_PREVIEW":
                if (_mode != WindowMode.Hidden)
                {
                    SaveCurrentModeBounds();
                    _mode = WindowMode.Hidden;
                    Hide();
                    OnMainWindowVisibilityChanged();
                }
                _pillWindow.ShowExpandedPreview();
                break;
            case "SHOW_MINI":
                SwitchToMiniChatMode(pillAnchorDip: null);
                break;
            case "RELOAD_CSS":
                _ = ReloadCssWithFeedbackAsync();
                break;
            case "QUIT":
                RequestQuit();
                break;
            case "SHOW_FULL":
            default:
                SwitchToFullMode();
                break;
        }
    }

    private void OnQuickAskHotkeyTriggered()
    {
        if (_pillWindow.IsCapturingScreen || _pillWindow.IsOpeningFileDialog)
            return;

        if (_pillWindow.IsVisible && _pillWindow.IsActive)
        {
            _pillWindow.HidePill();
        }
        else
        {
            _pillWindow.ShowAndFocus();
        }
    }

    // =========================================================================
    // 3-STATE WINDOW MODE TRANSITIONS (PILL WINDOW + MINI-CHAT + FULL)
    // =========================================================================

    private void SwitchToPillMode()
    {
        if (_mode != WindowMode.Hidden)
        {
            CancelAndHideSplashOverlay();
            SaveCurrentModeBounds();
            _mode = WindowMode.Hidden;
            Hide();
            OnMainWindowVisibilityChanged();
        }

        _pillWindow.ShowAndFocus();
    }

    private bool ShouldRefreshOnOpen() =>
        _settings.AutoRefreshOnOpen &&
        _contentView == ContentViewMode.Web &&
        _webViewInitStarted &&
        GeminiWebView.CoreWebView2 is not null &&
        !_isSending &&
        !_isVoiceHolding &&
        _geminiBridge.IsOnGeminiHost();

    private void SwitchToMiniChatMode(Rect? pillAnchorDip, bool skipReopenRefresh = false)
    {
        bool willRefreshOnOpen = _mode == WindowMode.Hidden && !skipReopenRefresh && ShouldRefreshOnOpen();
        _pillWindow.HidePill();

        if (_mode == WindowMode.Full)
        {
            SaveCurrentModeBounds();
        }

        _isTransitioning = true;
        try
        {
            _mode = WindowMode.MiniChat;

            MiniHeaderBar.Visibility = Visibility.Visible;
            FullHeaderBar.Visibility = Visibility.Collapsed;

            RootFrameBorder.Background = _isLightTheme ? Brushes.White : Brushes.Black;
            RootFrameBorder.Padding = new Thickness(0);
            Background = _isLightTheme ? Brushes.White : Brushes.Black;

            if (willRefreshOnOpen)
            {
                GeminiWebView.Visibility = Visibility.Hidden;
                LoadingOverlay.Visibility = Visibility.Visible;
            }

            if (IsEffectivelyMaximized())
            {
                WindowState = WindowState.Normal;
            }
            ResizeMode = ResizeMode.CanResize;
            AppWindowChrome.CaptionHeight = 38;
            AppWindowChrome.ResizeBorderThickness = new Thickness(6);
            if (IsVisible) Hide();
            ShowInTaskbar = false;
            Topmost = _settings.MiniTopmost;
            MiniPinToggle.IsChecked = _settings.MiniTopmost;
            UpdatePinButtonVisual();

            var workArea = NativeMethods.GetCursorMonitorWorkAreaDip();
            MinWidth = 420;
            MinHeight = 460;

            double targetWidth = Math.Clamp(_settings.MiniWidth, 420, Math.Max(420, workArea.Width - 32));
            double targetHeight = Math.Clamp(_settings.MiniHeight, 460, Math.Max(460, workArea.Height - 32));
            Width = targetWidth;
            Height = targetHeight;

            if (pillAnchorDip.HasValue)
            {
                Rect anchor = pillAnchorDip.Value;
                double desiredLeft = anchor.Left + (anchor.Width - targetWidth) / 2.0;
                double desiredTop = anchor.Top;

                Left = Math.Clamp(desiredLeft, workArea.Left + 12, Math.Max(workArea.Left + 12, workArea.Left + workArea.Width - targetWidth - 12));
                Top = Math.Clamp(desiredTop, workArea.Top + 12, Math.Max(workArea.Top + 12, workArea.Top + workArea.Height - targetHeight - 12));
            }
            else
            {
                Left = workArea.Left + Math.Max(0, (workArea.Width - targetWidth) / 2.0);
                Top = workArea.Top + Math.Max(16, (workArea.Height - targetHeight) / 2.0);
            }

            Opacity = 1;
            ShowActivated = true;
            Show();

            ApplyDwmFrame();
        }
        finally
        {
            _isTransitioning = false;
        }

        if (_hwnd != IntPtr.Zero)
        {
            NativeMethods.ForceForegroundWindow(_hwnd);
        }
        Activate();
        OnMainWindowVisibilityChanged();
        if (willRefreshOnOpen)
        {
            _ = ReloadGeminiWithModernSplashAsync(checkSafetyFirst: true, reason: "reopen-mini");
        }
        else if (_contentView == ContentViewMode.Web && GeminiWebView.Visibility != Visibility.Visible)
        {
            GeminiWebView.Visibility = Visibility.Visible;
        }
    }

    private void SwitchToFullMode(bool forceMaximize = false, bool skipReopenRefresh = false)
    {
        bool willRefreshOnOpen = _mode == WindowMode.Hidden && !skipReopenRefresh && ShouldRefreshOnOpen();
        _pillWindow.HidePill();

        if (_mode == WindowMode.MiniChat)
        {
            SaveCurrentModeBounds();
        }

        bool wantMaximized = forceMaximize || _settings.FullMaximized;
        bool wasVisibleFull = IsVisible && _mode == WindowMode.Full;
        bool alreadyNativeMax = _hwnd != IntPtr.Zero && NativeMethods.IsZoomed(_hwnd);

        _isTransitioning = true;
        try
        {
            _mode = WindowMode.Full;

            MiniHeaderBar.Visibility = Visibility.Collapsed;
            FullHeaderBar.Visibility = Visibility.Visible;

            RootFrameBorder.Background = _isLightTheme ? Brushes.White : Brushes.Black;
            Background = _isLightTheme ? Brushes.White : Brushes.Black;

            if (willRefreshOnOpen)
            {
                GeminiWebView.Visibility = Visibility.Hidden;
                LoadingOverlay.Visibility = Visibility.Visible;
            }

            Topmost = false;
            ResizeMode = ResizeMode.CanResize;
            AppWindowChrome.CaptionHeight = 36;
            AppWindowChrome.ResizeBorderThickness = new Thickness(6);

            MinWidth = 640;
            MinHeight = 480;

            // Change ShowInTaskbar ONLY while hidden so WPF never glitches the visible Win32 frame
            if (!ShowInTaskbar)
            {
                if (IsVisible) Hide();
                ShowInTaskbar = true;
                wasVisibleFull = false;
            }

            if (!wasVisibleFull)
            {
                var workArea = NativeMethods.GetCursorMonitorWorkAreaDip();
                double width = Math.Clamp(_settings.FullWidth, 640, Math.Max(640, workArea.Width));
                double height = Math.Clamp(_settings.FullHeight, 480, Math.Max(480, workArea.Height));

                double normalLeft = _settings.FullLeft.HasValue && _settings.FullTop.HasValue &&
                                    IsRectVisibleOnVirtualScreen(_settings.FullLeft.Value, _settings.FullTop.Value, width, height)
                    ? _settings.FullLeft.Value
                    : workArea.Left + Math.Max(0, (workArea.Width - width) / 2.0);
                double normalTop = _settings.FullLeft.HasValue && _settings.FullTop.HasValue &&
                                   IsRectVisibleOnVirtualScreen(_settings.FullLeft.Value, _settings.FullTop.Value, width, height)
                    ? _settings.FullTop.Value
                    : workArea.Top + Math.Max(0, (workArea.Height - height) / 2.0);

                // Never flip WindowState=Normal on an already-zoomed hidden HWND when we want Maximized:
                // doing so desyncs WPF's managed WindowState from Win32's WS_MAXIMIZE style!
                if (!alreadyNativeMax)
                {
                    WindowState = WindowState.Normal;
                    Width = width;
                    Height = height;
                    Left = normalLeft;
                    Top = normalTop;
                }

                Opacity = 1;
                ShowActivated = true;

                if (wantMaximized)
                {
                    WindowState = WindowState.Maximized;
                    _settings.FullMaximized = true;
                    _settings.Save();
                }

                Show();

                // If the hidden HWND was previously maximized but caller explicitly wanted Normal, restore cleanly now that it's visible.
                if (!wantMaximized && IsEffectivelyMaximized())
                {
                    SystemCommands.RestoreWindow(this);
                }
            }
            else if (WindowState == WindowState.Minimized)
            {
                SystemCommands.RestoreWindow(this);
            }
        }
        finally
        {
            _isTransitioning = false;
        }

        if (wantMaximized && !IsEffectivelyMaximized())
        {
            SystemCommands.MaximizeWindow(this);
            _settings.FullMaximized = true;
            _settings.Save();
        }

        UpdateMaximizedChromeState();
        ApplyDwmFrame();

        if (_hwnd != IntPtr.Zero)
        {
            NativeMethods.ForceForegroundWindow(_hwnd);
        }
        Activate();
        OnMainWindowVisibilityChanged();
        if (willRefreshOnOpen)
        {
            _ = ReloadGeminiWithModernSplashAsync(checkSafetyFirst: true, reason: "reopen-full");
        }
        else if (_contentView == ContentViewMode.Web && GeminiWebView.Visibility != Visibility.Visible)
        {
            GeminiWebView.Visibility = Visibility.Visible;
        }
    }

    private void HideToTray()
    {
        CancelAndHideSplashOverlay();
        _pillWindow.HidePill();
        SaveCurrentModeBounds();
        _mode = WindowMode.Hidden;
        Hide();
        OnMainWindowVisibilityChanged();
    }

    // =========================================================================
    // MODERN SPLASH OVERLAY & REFRESH-ON-OPEN (ZERO AIRSPACE GLITCH, ZERO LAG)
    // =========================================================================

    private UIElement BuildSplashOverlayContent(bool isLight)
    {
        var glowBrush = new RadialGradientBrush
        {
            GradientOrigin = new Point(0.5, 0.5),
            Center = new Point(0.5, 0.5)
        };
        if (isLight)
        {
            glowBrush.GradientStops.Add(new GradientStop(Color.FromArgb(0x36, 0x1A, 0x73, 0xE8), 0.0));
            glowBrush.GradientStops.Add(new GradientStop(Color.FromArgb(0x18, 0x8E, 0x67, 0xD6), 0.48));
            glowBrush.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF), 1.0));
        }
        else
        {
            glowBrush.GradientStops.Add(new GradientStop(Color.FromArgb(0x52, 0x4E, 0x8B, 0xFF), 0.0));
            glowBrush.GradientStops.Add(new GradientStop(Color.FromArgb(0x26, 0x9B, 0x72, 0xCB), 0.48));
            glowBrush.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, 0x00, 0x00, 0x00), 1.0));
        }

        var glowEllipse = new WpfEllipse
        {
            Width = 148,
            Height = 148,
            Fill = glowBrush,
            Opacity = 0.45
        };

        var starBrush = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(1, 1)
        };
        starBrush.GradientStops.Add(new GradientStop(Color.FromRgb(0x4E, 0x8B, 0xFF), 0.0));
        starBrush.GradientStops.Add(new GradientStop(Color.FromRgb(0x9B, 0x72, 0xCB), 0.52));
        starBrush.GradientStops.Add(new GradientStop(isLight ? Color.FromRgb(0x1A, 0x73, 0xE8) : Color.FromRgb(0xA8, 0xC7, 0xFA), 1.0));

        var starScale = new ScaleTransform(1.0, 1.0);
        var starViewbox = new Viewbox
        {
            Width = 54,
            Height = 54,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = starScale,
            Child = new WpfPath
            {
                Fill = starBrush,
                Data = Geometry.Parse("M 12,1 C 12,7 17,12 23,12 C 17,12 12,17 12,23 C 12,17 7,12 1,12 C 7,12 12,7 12,1 Z")
            }
        };

        var logoHost = new Grid
        {
            Width = 148,
            Height = 148,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        logoHost.Children.Add(glowEllipse);
        logoHost.Children.Add(starViewbox);

        var thumbBrush = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0.5),
            EndPoint = new Point(1, 0.5)
        };
        if (isLight)
        {
            thumbBrush.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, 0x1A, 0x73, 0xE8), 0.0));
            thumbBrush.GradientStops.Add(new GradientStop(Color.FromArgb(0xFF, 0x1A, 0x73, 0xE8), 0.5));
            thumbBrush.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, 0x1A, 0x73, 0xE8), 1.0));
        }
        else
        {
            thumbBrush.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, 0xA8, 0xC7, 0xFA), 0.0));
            thumbBrush.GradientStops.Add(new GradientStop(Color.FromArgb(0xFF, 0xA8, 0xC7, 0xFA), 0.5));
            thumbBrush.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, 0xA8, 0xC7, 0xFA), 1.0));
        }

        var barTranslate = new TranslateTransform(-44, 0);
        var progressThumb = new Border
        {
            Width = 44,
            Height = 3,
            CornerRadius = new CornerRadius(1.5),
            HorizontalAlignment = HorizontalAlignment.Left,
            Background = thumbBrush,
            RenderTransform = barTranslate
        };

        var progressTrack = new Border
        {
            Width = 96,
            Height = 3,
            Margin = new Thickness(0, 8, 0, 0),
            CornerRadius = new CornerRadius(1.5),
            Background = new SolidColorBrush(isLight
                ? Color.FromArgb(0x16, 0x0F, 0x17, 0x2A)
                : Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF)),
            ClipToBounds = true,
            HorizontalAlignment = HorizontalAlignment.Center,
            Child = progressThumb
        };

        var centerStack = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        centerStack.Children.Add(logoHost);
        centerStack.Children.Add(progressTrack);

        var root = new Border
        {
            Background = isLight ? Brushes.White : Brushes.Black,
            Child = centerStack
        };

        // Smooth breathing glow + logo pulse + sliding progress pill animations
        var sb = new Storyboard { RepeatBehavior = RepeatBehavior.Forever };

        var glowAnim = new DoubleAnimation(0.36, 0.85, TimeSpan.FromMilliseconds(1250))
        {
            AutoReverse = true,
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
        };
        Storyboard.SetTarget(glowAnim, glowEllipse);
        Storyboard.SetTargetProperty(glowAnim, new PropertyPath(UIElement.OpacityProperty));
        sb.Children.Add(glowAnim);

        var scaleXAnim = new DoubleAnimation(0.94, 1.05, TimeSpan.FromMilliseconds(1250))
        {
            AutoReverse = true,
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
        };
        Storyboard.SetTarget(scaleXAnim, starViewbox);
        Storyboard.SetTargetProperty(scaleXAnim, new PropertyPath("(UIElement.RenderTransform).(ScaleTransform.ScaleX)"));
        sb.Children.Add(scaleXAnim);

        var scaleYAnim = new DoubleAnimation(0.94, 1.05, TimeSpan.FromMilliseconds(1250))
        {
            AutoReverse = true,
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
        };
        Storyboard.SetTarget(scaleYAnim, starViewbox);
        Storyboard.SetTargetProperty(scaleYAnim, new PropertyPath("(UIElement.RenderTransform).(ScaleTransform.ScaleY)"));
        sb.Children.Add(scaleYAnim);

        var slideAnim = new DoubleAnimation(-44, 98, TimeSpan.FromMilliseconds(1150))
        {
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
        };
        Storyboard.SetTarget(slideAnim, progressThumb);
        Storyboard.SetTargetProperty(slideAnim, new PropertyPath("(UIElement.RenderTransform).(TranslateTransform.X)"));
        sb.Children.Add(slideAnim);

        _splashStoryboard = sb;
        return root;
    }

    private bool TryComputeWebViewContainerDipRect(out Rect dipRect)
    {
        dipRect = Rect.Empty;
        if (_disposed || !IsVisible || WindowState == WindowState.Minimized || Opacity < 0.5)
            return false;

        if (WebViewContainer.ActualWidth < 16 || WebViewContainer.ActualHeight < 16)
            return false;

        try
        {
            var topLeftPhys = WebViewContainer.PointToScreen(new Point(0, 0));
            var bottomRightPhys = WebViewContainer.PointToScreen(new Point(WebViewContainer.ActualWidth, WebViewContainer.ActualHeight));
            var source = PresentationSource.FromVisual(this);
            var fromDevice = source?.CompositionTarget?.TransformFromDevice ?? Matrix.Identity;
            var topLeftDip = fromDevice.Transform(topLeftPhys);
            var bottomRightDip = fromDevice.Transform(bottomRightPhys);

            double w = Math.Max(1, bottomRightDip.X - topLeftDip.X);
            double h = Math.Max(1, bottomRightDip.Y - topLeftDip.Y);
            dipRect = new Rect(topLeftDip.X, topLeftDip.Y, w, h);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private bool ShowSplashOverlayImmediate()
    {
        if (!TryComputeWebViewContainerDipRect(out var rect))
            return false;

        try
        {
            if (_splashOverlay is not null && _splashBuiltForLight != _isLightTheme)
            {
                try { _splashOverlay.Close(); } catch { }
                _splashOverlay = null;
                _splashStoryboard = null;
            }

            if (_splashOverlay is null)
            {
                _splashBuiltForLight = _isLightTheme;
                _splashOverlay = new Window
                {
                    WindowStyle = WindowStyle.None,
                    ResizeMode = ResizeMode.NoResize,
                    AllowsTransparency = true,
                    Background = _isLightTheme ? Brushes.White : Brushes.Black,
                    ShowInTaskbar = false,
                    ShowActivated = false,
                    Focusable = false,
                    IsHitTestVisible = false,
                    Owner = this,
                    Content = BuildSplashOverlayContent(_isLightTheme)
                };
                _splashOverlay.SourceInitialized += (s, _) =>
                {
                    if (s is Window w)
                    {
                        NativeMethods.ConfigureTransitionOverlay(new WindowInteropHelper(w).Handle);
                    }
                };
            }

            _splashOverlay.BeginAnimation(OpacityProperty, null);
            _splashOverlay.Left = rect.Left;
            _splashOverlay.Top = rect.Top;
            _splashOverlay.Width = rect.Width;
            _splashOverlay.Height = rect.Height;
            _splashOverlay.Opacity = 1.0;

            if (!_splashOverlay.IsVisible)
            {
                _splashOverlay.Show();
            }

            _splashStoryboard?.Begin(_splashOverlay, isControllable: true);
            return true;
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"ShowSplashOverlayImmediate warning: {ex.Message}");
            return false;
        }
    }

    private void SyncSplashOverlayBounds()
    {
        if (_splashOverlay is null || !_splashOverlay.IsVisible)
            return;

        if (_mode == WindowMode.Hidden || WindowState == WindowState.Minimized || !IsVisible)
        {
            CancelAndHideSplashOverlay();
            return;
        }

        if (TryComputeWebViewContainerDipRect(out var rect))
        {
            _splashOverlay.Left = rect.Left;
            _splashOverlay.Top = rect.Top;
            _splashOverlay.Width = rect.Width;
            _splashOverlay.Height = rect.Height;
        }
    }

    private async Task FadeOutAndHideSplashOverlayAsync(int durationMs = 240)
    {
        if (_splashOverlay is null || !_splashOverlay.IsVisible)
            return;

        try
        {
            var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var anim = new DoubleAnimation(1.0, 0.0, TimeSpan.FromMilliseconds(durationMs))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                FillBehavior = FillBehavior.Stop
            };
            anim.Completed += (_, _) => done.TrySetResult(true);
            _splashOverlay.BeginAnimation(OpacityProperty, anim);

            await Task.WhenAny(done.Task, Task.Delay(durationMs + 80));
        }
        catch
        {
        }
        finally
        {
            HideSplashOverlayImmediate();
        }
    }

    private void HideSplashOverlayImmediate()
    {
        if (_splashOverlay is null) return;
        try
        {
            _splashStoryboard?.Stop(_splashOverlay);
            _splashOverlay.BeginAnimation(OpacityProperty, null);
            _splashOverlay.Opacity = 0;
            if (_splashOverlay.IsVisible)
            {
                _splashOverlay.Hide();
            }
        }
        catch
        {
        }
    }

    private void CancelAndHideSplashOverlay()
    {
        try
        {
            _splashReloadCts?.Cancel();
            _splashReloadCts?.Dispose();
        }
        catch
        {
        }
        finally
        {
            _splashReloadCts = null;
        }

        HideSplashOverlayImmediate();
        if (LoadingOverlay.Visibility != Visibility.Collapsed && _webViewInitStarted)
        {
            LoadingOverlay.Visibility = Visibility.Collapsed;
        }
        if (_contentView == ContentViewMode.Web && GeminiWebView.Visibility != Visibility.Visible)
        {
            GeminiWebView.Visibility = Visibility.Visible;
        }
    }

    private void DisposeSplashOverlay()
    {
        CancelAndHideSplashOverlay();
        if (_splashOverlay is null) return;
        try
        {
            _splashOverlay.Close();
        }
        catch
        {
        }
        finally
        {
            _splashOverlay = null;
            _splashStoryboard = null;
        }
    }

    private async Task WaitForGeminiReadyAsync(CancellationToken ct)
    {
        var deadline = DateTime.UtcNow + SplashMaxWaitTimeout;
        while (!ct.IsCancellationRequested && !_disposed && DateTime.UtcNow < deadline)
        {
            string state = await _geminiBridge.CheckPageReadyForRevealAsync();
            if (state == "auth")
            {
                // Sign-in or account page: reveal immediately so user can log in.
                return;
            }

            if (state == "ready")
            {
                // Brief settle buffer so Angular completes final sidebar/composer paint.
                await Task.Delay(350, ct);
                return;
            }

            await Task.Delay(150, ct);
        }
    }

    private async Task WaitForGeminiReadyAndFadeSplashAsync()
    {
        var cts = new CancellationTokenSource();
        _splashReloadCts?.Cancel();
        _splashReloadCts?.Dispose();
        _splashReloadCts = cts;

        try
        {
            await WaitForGeminiReadyAsync(cts.Token);
            if (!cts.IsCancellationRequested && !_disposed)
            {
                await FadeOutAndHideSplashOverlayAsync();
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            if (ReferenceEquals(_splashReloadCts, cts))
            {
                _splashReloadCts = null;
            }
            cts.Dispose();
        }
    }

    private async Task ReloadGeminiWithModernSplashAsync(bool checkSafetyFirst, string reason)
    {
        if (_disposed || _contentView != ContentViewMode.Web || GeminiWebView.CoreWebView2 is null)
        {
            if (_contentView == ContentViewMode.Web)
            {
                GeminiWebView.Visibility = Visibility.Visible;
            }
            LoadingOverlay.Visibility = Visibility.Collapsed;
            return;
        }

        _splashReloadCts?.Cancel();
        _splashReloadCts?.Dispose();
        var cts = new CancellationTokenSource();
        _splashReloadCts = cts;

        try
        {
            // Ensure layout has settled so WebViewContainer screen bounds are exact.
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Loaded);
            cts.Token.ThrowIfCancellationRequested();

            bool splashShown = ShowSplashOverlayImmediate();
            if (splashShown)
            {
                await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Render);
                await Task.Delay(16, cts.Token);
            }

            // Reveal WebView2 underneath the opaque splash so Chromium reloads at 100% foreground speed.
            LoadingOverlay.Visibility = Visibility.Collapsed;
            if (_contentView == ContentViewMode.Web && GeminiWebView.Visibility != Visibility.Visible)
            {
                GeminiWebView.Visibility = Visibility.Visible;
            }

            if (checkSafetyFirst)
            {
                var (isSafe, safetyReason) = await _geminiBridge.CanSafelyBackgroundRefreshAsync();
                cts.Token.ThrowIfCancellationRequested();
                if (!isSafe)
                {
                    AppLogger.Info($"Skipped refresh-on-open ({reason}): {safetyReason}.");
                    await FadeOutAndHideSplashOverlayAsync(140);
                    return;
                }
            }

            var navTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _nextNavigationCompletedTcs = navTcs;

            GeminiWebView.CoreWebView2.Reload();
            AppLogger.Info($"Refresh with modern splash started ({reason}).");

            // Wait for the fresh navigation to complete before checking DOM readiness.
            using var navTimeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cts.Token);
            navTimeoutCts.CancelAfter(SplashNavigationTimeout);
            try
            {
                await navTcs.Task.WaitAsync(navTimeoutCts.Token);
            }
            catch (OperationCanceledException) when (!cts.Token.IsCancellationRequested)
            {
                // Navigation timeout hit — fall through to readiness check/max timeout.
            }

            cts.Token.ThrowIfCancellationRequested();
            await Task.Delay(150, cts.Token);
            await WaitForGeminiReadyAsync(cts.Token);

            if (!cts.Token.IsCancellationRequested && !_disposed && _mode != WindowMode.Hidden)
            {
                await FadeOutAndHideSplashOverlayAsync();
                GeminiWebView.Focus();
            }
        }
        catch (OperationCanceledException)
        {
            HideSplashOverlayImmediate();
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"ReloadGeminiWithModernSplashAsync ({reason}) warning: {ex.Message}");
            HideSplashOverlayImmediate();
        }
        finally
        {
            if (ReferenceEquals(_splashReloadCts, cts))
            {
                _splashReloadCts = null;
            }
            if (_contentView == ContentViewMode.Web && GeminiWebView.Visibility != Visibility.Visible)
            {
                GeminiWebView.Visibility = Visibility.Visible;
            }
            if (LoadingOverlay.Visibility != Visibility.Collapsed)
            {
                LoadingOverlay.Visibility = Visibility.Collapsed;
            }
            cts.Dispose();
        }
    }

    private void CancelVoicePolling()
    {
        try
        {
            _voicePollCts?.Cancel();
            _voicePollCts?.Dispose();
        }
        catch
        {
        }
        finally
        {
            _voicePollCts = null;
        }
    }

    private void EnsureWebViewActiveForVoice()
    {
        // Chromium/WebView2 blocks or aborts microphone & speech recognition when the host HWND
        // is hidden (document.visibilityState === 'hidden'). If MainWindow is hidden or minimized,
        // silently wake it off-screen at Opacity=0 with no taskbar button or focus steal.
        if (_mode != WindowMode.Hidden && IsVisible && WindowState != WindowState.Minimized)
            return;

        _voiceBackgroundWake = true;
        _isTransitioning = true;
        try
        {
            if (GeminiWebView.Visibility != Visibility.Visible)
            {
                _voiceForcedGeminiVisible = true;
                AgentWebView.Visibility = Visibility.Collapsed;
                GeminiWebView.Visibility = Visibility.Visible;
            }
            ShowInTaskbar = false;
            ShowActivated = false;
            Opacity = 0;
            WindowState = WindowState.Normal;
            Left = -32000;
            Top = -32000;
            Width = 960;
            Height = 720;
            if (!IsVisible)
            {
                Show();
            }
        }
        finally
        {
            _isTransitioning = false;
        }
    }

    private void RestoreAfterVoiceIfNeeded()
    {
        if (!_voiceBackgroundWake)
            return;

        _voiceBackgroundWake = false;
        if (_mode == WindowMode.Hidden)
        {
            _isTransitioning = true;
            try
            {
                Hide();
                if (_voiceForcedGeminiVisible)
                {
                    _voiceForcedGeminiVisible = false;
                    if (_contentView == ContentViewMode.Agent && _agentWebViewInitialized)
                    {
                        GeminiWebView.Visibility = Visibility.Collapsed;
                        AgentWebView.Visibility = Visibility.Visible;
                    }
                }
                Opacity = 1;
                ShowActivated = true;
            }
            finally
            {
                _isTransitioning = false;
            }
        }
        else if (_voiceForcedGeminiVisible)
        {
            _voiceForcedGeminiVisible = false;
            if (_contentView == ContentViewMode.Agent && _agentWebViewInitialized)
            {
                GeminiWebView.Visibility = Visibility.Collapsed;
                AgentWebView.Visibility = Visibility.Visible;
            }
        }
    }

    private async void OnVoiceHoldStarted()
    {
        if (_isVoiceHolding || _pillWindow.IsCapturingScreen || _pillWindow.IsOpeningFileDialog)
            return;

        _isVoiceHolding = true;
        CancelPillStreamPolling();
        CancelVoicePolling();

        // Keep WebView2 active (never Hide() it before starting microphone capture).
        EnsureWebViewActiveForVoice();

        _pillWindow.BeginVoiceListening();

        var pollCts = new CancellationTokenSource();
        _voicePollCts = pollCts;

        try
        {
            var readyTask = _webViewReadyTcs.Task;
            var completed = await Task.WhenAny(readyTask, Task.Delay(10000, pollCts.Token));
            if (completed != readyTask || !await readyTask)
            {
                _isVoiceHolding = false;
                RestoreAfterVoiceIfNeeded();
                _pillWindow.EndVoiceListeningWithoutSend("Gemini is still loading...");
                return;
            }

            // Give Chromium a brief moment to mark document.visibilityState='visible' if woken off-screen.
            if (_voiceBackgroundWake)
            {
                await Task.Delay(120, pollCts.Token);
            }

            bool started = await _geminiBridge.StartVoiceInputAsync(pollCts.Token);
            if (!started)
            {
                _isVoiceHolding = false;
                RestoreAfterVoiceIfNeeded();
                _pillWindow.EndVoiceListeningWithoutSend("Microphone button unavailable — check Gemini");
                return;
            }

            // Stream live recognized words into the Pill while user holds the Copilot key.
            while (!pollCts.IsCancellationRequested && _isVoiceHolding)
            {
                await Task.Delay(180, pollCts.Token);
                string liveText = await _geminiBridge.ReadLiveEditorTextAsync();
                if (!pollCts.IsCancellationRequested && _isVoiceHolding && !string.IsNullOrEmpty(liveText))
                {
                    _pillWindow.UpdateVoiceTranscript(liveText);
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            AppLogger.Error("OnVoiceHoldStarted failed.", ex);
            _isVoiceHolding = false;
            RestoreAfterVoiceIfNeeded();
            _pillWindow.EndVoiceListeningWithoutSend("Voice capture error");
        }
    }

    private async void OnVoiceHoldReleased()
    {
        if (!_isVoiceHolding)
            return;

        _isVoiceHolding = false;
        CancelVoicePolling();

        CancelPillStreamPolling();
        var streamCts = new CancellationTokenSource();
        _pillStreamCts = streamCts;
        _isSending = true;

        try
        {
            var (submitted, _) = await _geminiBridge.StopVoiceAndStreamAsync(
                transcript => Dispatcher.BeginInvoke(() => _pillWindow.CommitVoiceTurn(transcript)),
                update => Dispatcher.BeginInvoke(() => _pillWindow.UpdateStreamingResponse(update)),
                streamCts.Token);

            if (!submitted && !streamCts.IsCancellationRequested)
            {
                _pillWindow.EndVoiceListeningWithoutSend("Didn't catch any speech");
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            AppLogger.Error("OnVoiceHoldReleased failed.", ex);
            _pillWindow.EndVoiceListeningWithoutSend("Could not send voice prompt");
        }
        finally
        {
            RestoreAfterVoiceIfNeeded();
            if (ReferenceEquals(_pillStreamCts, streamCts))
            {
                _pillStreamCts = null;
            }
            streamCts.Dispose();
            _isSending = false;
        }
    }

    private void CancelPillStreamPolling()
    {
        try
        {
            _pillStreamCts?.Cancel();
            _pillStreamCts?.Dispose();
        }
        catch
        {
        }
        finally
        {
            _pillStreamCts = null;
        }
    }

    private async void OnPillStopGenerationRequested()
    {
        CancelPillStreamPolling();
        try
        {
            await _geminiBridge.StopGenerationAsync();
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"StopGenerationAsync warning: {ex.Message}");
        }

        _pillWindow.UpdateStreamingResponse(new GeminiResponseUpdate(string.Empty, false, false, true));
    }

    private async void OnPillNewChatRequested()
    {
        CancelPillStreamPolling();
        try
        {
            if (_geminiBridge.IsAttached)
            {
                await _geminiBridge.NavigateNewChatAsync();
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"OnPillNewChatRequested warning: {ex.Message}");
        }
    }

    private async void OnPillPromptSubmitted(PillSubmissionRequest request)
    {
        if (_isSending) return;
        _isSending = true;

        CancelPillStreamPolling();
        var cts = new CancellationTokenSource();
        _pillStreamCts = cts;

        try
        {
            // Keep MainWindow hidden in the background — the response streams directly inside PillWindow!
            var readyTask = _webViewReadyTcs.Task;
            var completed = await Task.WhenAny(readyTask, Task.Delay(15000, cts.Token));
            if (completed != readyTask || !await readyTask)
            {
                _pillWindow.UpdateStreamingResponse(new GeminiResponseUpdate(
                    string.Empty, false, false, true, "Gemini is still loading — please retry."));
                return;
            }

            await _geminiBridge.SubmitAndStreamPromptAsync(
                request.Prompt,
                request.Attachments,
                request.StartNewChat,
                request.IsTaskMode,
                update => Dispatcher.BeginInvoke(() => _pillWindow.UpdateStreamingResponse(update)),
                cts.Token);
        }
        catch (OperationCanceledException)
        {
            // Cancelled cleanly by Stop, New Chat, or Expand to Full Window.
        }
        catch (Exception ex)
        {
            AppLogger.Error("OnPillPromptSubmitted failed.", ex);
            _pillWindow.UpdateStreamingResponse(new GeminiResponseUpdate(
                string.Empty, false, false, true, "Could not send prompt — click Expand to check Gemini."));
        }
        finally
        {
            if (ReferenceEquals(_pillStreamCts, cts))
            {
                _pillStreamCts = null;
            }
            cts.Dispose();
            _isSending = false;
        }
    }

    private void ApplyAppTheme(bool isLight, bool persist = true)
    {
        _isLightTheme = isLight;
        string themeStr = isLight ? "light" : "dark";
        _cssManager.SetKnownTheme(themeStr);

        if (persist && !string.Equals(_settings.Theme, themeStr, StringComparison.OrdinalIgnoreCase))
        {
            _settings.Theme = themeStr;
            _settings.Save();
            AppLogger.Info($"Switched GeminiDesk theme to {themeStr}.");
        }

        static SolidColorBrush Brush(byte a, byte r, byte g, byte b)
        {
            var br = new SolidColorBrush(Color.FromArgb(a, r, g, b));
            br.Freeze();
            return br;
        }

        if (isLight)
        {
            Resources["WindowBackgroundBrush"] = Brush(0xFF, 0xFF, 0xFF, 0xFF);
            Resources["ChromeHeaderBrush"] = Brush(0xFF, 0xFF, 0xFF, 0xFF);
            Resources["ChromeBorderBrush"] = Brush(0xFF, 0xFF, 0xFF, 0xFF);
            Resources["TitleForegroundBrush"] = Brush(0xFF, 0x1F, 0x1F, 0x1F);
            Resources["HeaderButtonForegroundBrush"] = Brush(0xFF, 0x44, 0x47, 0x46);
            Resources["HeaderButtonHoverBgBrush"] = Brush(0x10, 0x0F, 0x17, 0x2A);
            Resources["HeaderButtonHoverFgBrush"] = Brush(0xFF, 0x11, 0x13, 0x15);
            Resources["HeaderButtonPressedBgBrush"] = Brush(0x1C, 0x0F, 0x17, 0x2A);
            Resources["HeaderDividerBrush"] = Brush(0x1C, 0x0F, 0x17, 0x2A);
            Resources["AccentBrush"] = Brush(0xFF, 0x0B, 0x57, 0xD0);
            Resources["AccentTintBrush"] = Brush(0xFF, 0xD3, 0xE3, 0xFD);
            Resources["TooltipBackgroundBrush"] = Brush(0xFF, 0xFF, 0xFF, 0xFF);
            Resources["TooltipForegroundBrush"] = Brush(0xFF, 0x1F, 0x1F, 0x1F);
            Resources["TooltipBorderBrush"] = Brush(0xFF, 0xDC, 0xE1, 0xE8);
            Resources["LoadingTrackBrush"] = Brush(0x16, 0x0F, 0x17, 0x2A);
            Resources["LoadingStatusBrush"] = Brush(0xFF, 0x5F, 0x63, 0x68);
            Background = Brushes.White;
            Foreground = Brush(0xFF, 0x1F, 0x1F, 0x1F);
            RootFrameBorder.Background = Brushes.White;
        }
        else
        {
            Resources["WindowBackgroundBrush"] = Brush(0xFF, 0x00, 0x00, 0x00);
            Resources["ChromeHeaderBrush"] = Brush(0xFF, 0x00, 0x00, 0x00);
            Resources["ChromeBorderBrush"] = Brush(0xFF, 0x00, 0x00, 0x00);
            Resources["TitleForegroundBrush"] = Brush(0xFF, 0xD7, 0xDA, 0xDC);
            Resources["HeaderButtonForegroundBrush"] = Brush(0xFF, 0xB8, 0xBB, 0xC2);
            Resources["HeaderButtonHoverBgBrush"] = Brush(0x14, 0xFF, 0xFF, 0xFF);
            Resources["HeaderButtonHoverFgBrush"] = Brush(0xFF, 0xFF, 0xFF, 0xFF);
            Resources["HeaderButtonPressedBgBrush"] = Brush(0x24, 0xFF, 0xFF, 0xFF);
            Resources["HeaderDividerBrush"] = Brush(0x1A, 0xFF, 0xFF, 0xFF);
            Resources["AccentBrush"] = Brush(0xFF, 0xA8, 0xC7, 0xFA);
            Resources["AccentTintBrush"] = Brush(0xFF, 0x1F, 0x2F, 0x46);
            Resources["TooltipBackgroundBrush"] = Brush(0xFF, 0x25, 0x27, 0x29);
            Resources["TooltipForegroundBrush"] = Brush(0xFF, 0xE8, 0xEA, 0xED);
            Resources["TooltipBorderBrush"] = Brush(0xFF, 0x3E, 0x41, 0x45);
            Resources["LoadingTrackBrush"] = Brush(0x18, 0xFF, 0xFF, 0xFF);
            Resources["LoadingStatusBrush"] = Brush(0xFF, 0x9A, 0xA0, 0xA6);
            Background = Brushes.Black;
            Foreground = Brush(0xFF, 0xE8, 0xEA, 0xED);
            RootFrameBorder.Background = Brushes.Black;
        }

        try
        {
            var webBg = isLight ? DrawingColor.White : DrawingColor.Black;
            GeminiWebView.DefaultBackgroundColor = webBg;
            AgentWebView.DefaultBackgroundColor = webBg;
        }
        catch { }

        ApplyDwmFrame();
        _pillWindow.ApplyTheme(isLight);
        _settingsWindow?.ApplyTheme(isLight);

        if (_agentUiReady)
        {
            PostToAgentUi(new { type = "set_theme", theme = themeStr });
        }
    }

    private void ApplyDwmFrame()
    {
        if (_hwnd == IntPtr.Zero) return;

        bool rounded = !IsEffectivelyMaximized();
        uint borderColor = _isLightTheme ? ChromeBorderColorLightBgr : ChromeBorderColorDarkBgr;
        NativeMethods.ApplyDarkModeAndRoundedCorners(_hwnd, rounded: rounded, borderColorBgr: borderColor, darkMode: !_isLightTheme);
    }

    private void UpdateMaximizedChromeState()
    {
        bool isMax = IsEffectivelyMaximized();
        double insetDip = isMax ? NativeMethods.GetMaximizedFrameInsetDip(_hwnd) : 0;
        RootFrameBorder.Padding = new Thickness(insetDip);
        AppWindowChrome.ResizeBorderThickness = isMax ? new Thickness(0) : new Thickness(6);
        MaximizeRestoreButton.Content = isMax ? "\uE923" : "\uE922";
        MaximizeRestoreButton.ToolTip = isMax ? "Restore" : "Maximize";
    }

    private void SaveCurrentModeBounds()
    {
        if (_isTransitioning || !IsLoaded) return;

        if (_mode == WindowMode.Full)
        {
            _settings.FullMaximized = WindowState == WindowState.Maximized;
            Rect bounds = WindowState == WindowState.Normal
                ? new Rect(Left, Top, Width, Height)
                : RestoreBounds;

            if (bounds.Width >= 640 && bounds.Height >= 480)
            {
                _settings.FullWidth = bounds.Width;
                _settings.FullHeight = bounds.Height;
                _settings.FullLeft = bounds.Left;
                _settings.FullTop = bounds.Top;
            }

            _settings.Save();
        }
        else if (_mode == WindowMode.MiniChat && WindowState == WindowState.Normal)
        {
            if (Width >= 420 && Height >= 460)
            {
                _settings.MiniWidth = Width;
                _settings.MiniHeight = Height;
            }
            _settings.MiniTopmost = Topmost;
            _settings.Save();
        }
    }

    private static bool IsRectVisibleOnVirtualScreen(double left, double top, double width, double height)
    {
        double vLeft = SystemParameters.VirtualScreenLeft;
        double vTop = SystemParameters.VirtualScreenTop;
        double vRight = vLeft + SystemParameters.VirtualScreenWidth;
        double vBottom = vTop + SystemParameters.VirtualScreenHeight;

        return left + width > vLeft + 80 &&
               left < vRight - 80 &&
               top + height > vTop + 80 &&
               top < vBottom - 80;
    }

    // =========================================================================
    // UI BUTTON & DRAG HANDLERS
    // =========================================================================

    private void ExpandToFull_Click(object sender, RoutedEventArgs e)
    {
        SwitchToFullMode(forceMaximize: true);
    }

    private void SwitchToMini_Click(object sender, RoutedEventArgs e)
    {
        SwitchToMiniChatMode(pillAnchorDip: null);
    }

    private void BackToPill_Click(object sender, RoutedEventArgs e)
    {
        SwitchToPillMode();
    }

    private async void NewChat_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_contentView == ContentViewMode.Agent)
            {
                PostToAgentUi(new { type = "new_chat_command" });
                ShowStatusToast("New Agent session");
                return;
            }

            await _geminiBridge.NavigateNewChatAsync();
            ShowStatusToast("New chat");
        }
        catch (Exception ex)
        {
            AppLogger.Error("NewChat_Click failed.", ex);
        }
    }

    private void MiniPinToggle_Click(object sender, RoutedEventArgs e)
    {
        bool pinned = MiniPinToggle.IsChecked == true;
        Topmost = pinned;
        _settings.MiniTopmost = pinned;
        _settings.Save();
        UpdatePinButtonVisual();
        ShowStatusToast(pinned ? "Pinned on top" : "Unpinned");
    }

    private void UpdatePinButtonVisual()
    {
        bool pinned = MiniPinToggle.IsChecked == true;
        MiniPinToggle.Content = pinned ? "\uE718" : "\uE840";
        MiniPinToggle.ToolTip = pinned ? "Always on Top (Pinned)" : "Always on Top (Off)";
    }

    private void EditCss_Click(object sender, RoutedEventArgs e)
    {
        _cssManager.OpenCssInEditor();
    }

    private void EditCss_RightClick(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        _cssManager.OpenCssInEditor();
    }

    private async void RefreshPage_Click(object sender, RoutedEventArgs e)
    {
        await RefreshPageWithFeedbackAsync();
    }

    private async Task RefreshPageWithFeedbackAsync()
    {
        try
        {
            if (_contentView == ContentViewMode.Agent && _agentUiReady)
            {
                await RefreshAgentSessionsListAsync();
                ShowStatusToast("Refreshed Agent");
                return;
            }

            if (GeminiWebView.CoreWebView2 is not null)
            {
                await ReloadGeminiWithModernSplashAsync(checkSafetyFirst: false, reason: "manual-refresh");
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error("RefreshPageWithFeedbackAsync failed.", ex);
        }
    }

    private async void ReloadCss_Click(object sender, RoutedEventArgs e)
    {
        await ReloadCssWithFeedbackAsync();
    }

    private async Task ReloadCssWithFeedbackAsync()
    {
        try
        {
            await _cssManager.ReloadAndInjectAsync();
            if (_contentView == ContentViewMode.Agent && _agentUiReady)
            {
                await RefreshAgentSessionsListAsync();
                ShowStatusToast("Refreshed Agent & CSS");
            }
            else
            {
                ShowStatusToast("CSS reloaded");
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error("ReloadCssWithFeedbackAsync failed.", ex);
        }
    }

    private void Minimize_Click(object sender, RoutedEventArgs e)
    {
        SystemCommands.MinimizeWindow(this);
    }

    private void MaximizeRestore_Click(object sender, RoutedEventArgs e)
    {
        ToggleMaximizeRestore();
    }

    private void ToggleMaximizeRestore()
    {
        bool isCurrentlyMax = IsEffectivelyMaximized();

        if (isCurrentlyMax)
        {
            SystemCommands.RestoreWindow(this);
        }
        else
        {
            SystemCommands.MaximizeWindow(this);
        }
    }

    private void HideToTray_Click(object sender, RoutedEventArgs e)
    {
        if (!_settings.RunInBackground)
        {
            RequestQuit();
            return;
        }
        HideToTray();
    }

    private void OpenSettings_Click(object sender, RoutedEventArgs e)
    {
        OpenSettingsModal();
    }

    private void OpenSettingsModal()
    {
        if (_disposed) return;

        if (_settingsWindow is { IsLoaded: true })
        {
            _settingsWindow.SyncFromState();
            _settingsWindow.ApplyTheme(_isLightTheme);
            _settingsWindow.Activate();
            return;
        }

        if (_mode == WindowMode.Hidden)
        {
            SwitchToFullMode(skipReopenRefresh: true);
        }

        var callbacks = new SettingsCallbacks(
            ReadState: () => (
                _settings.EnableCustomShortcut,
                _hotkeyService.ActiveShortcutDisplay,
                _settings.EnableCopilotKey,
                AutostartService.IsEnabled(),
                _settings.RunInBackground,
                _settings.AutoRefreshOnOpen,
                _settings.MiniTopmost),
            SetCustomShortcutEnabled: SetCustomShortcutEnabled,
            ChangeShortcut: ChangeQuickAskShortcut,
            SetCopilotKeyEnabled: SetCopilotKeyEnabled,
            SetAutostartEnabled: SetAutostartEnabled,
            SetRunInBackground: SetRunInBackground,
            SetAutoRefreshOnOpen: SetAutoRefreshOnOpen,
            SetMiniTopmost: SetMiniTopmost,
            EditCss: () => _cssManager.OpenCssInEditor(),
            ReloadCss: () => _ = ReloadCssWithFeedbackAsync(),
            OpenChromeExtensionSetup: OpenChromeExtensionSetup);

        var win = new SettingsWindow(callbacks, _isLightTheme);
        if (IsVisible && WindowState != WindowState.Minimized)
        {
            win.Owner = this;
            win.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }
        else
        {
            win.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        win.Closed += (_, _) =>
        {
            if (ReferenceEquals(_settingsWindow, win))
            {
                _settingsWindow = null;
            }
        };

        _settingsWindow = win;
        win.Show();
        win.Activate();
    }

    private void SetCustomShortcutEnabled(bool enabled)
    {
        _settings.EnableCustomShortcut = enabled;
        _settings.Save();
        var (success, warning) = _hotkeyService.SetCustomShortcut(enabled, _settings.QuickAskShortcut);
        _trayService.UpdateShortcutState(_settings.EnableCopilotKey, _settings.EnableCustomShortcut, _hotkeyService.ActiveShortcutDisplay);
        if (enabled && !success && !string.IsNullOrEmpty(warning))
        {
            _trayService.ShowBalloon("GeminiDesk Shortcut Notice", warning, isWarning: true);
        }
        else
        {
            ShowStatusToast(enabled
                ? $"{_hotkeyService.ActiveShortcutDisplay} enabled"
                : $"{_hotkeyService.ActiveShortcutDisplay} disabled");
        }
        _settingsWindow?.SyncFromState();
    }

    private string? ChangeQuickAskShortcut()
    {
        // Temporarily unregister current hotkey while recording so user can re-press it cleanly.
        _hotkeyService.SetCustomShortcut(false, _settings.QuickAskShortcut);

        var dlg = new ShortcutPickerDialog(_settings.QuickAskShortcut, _isLightTheme);
        if (_settingsWindow is { IsVisible: true })
        {
            dlg.Owner = _settingsWindow;
            dlg.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }
        else if (IsVisible && WindowState != WindowState.Minimized)
        {
            dlg.Owner = this;
            dlg.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }

        bool? result = dlg.ShowDialog();
        if (result == true && !string.IsNullOrWhiteSpace(dlg.SelectedShortcut))
        {
            _settings.QuickAskShortcut = dlg.SelectedShortcut;
            _settings.EnableCustomShortcut = true;
            _settings.Save();
        }

        var (success, warning) = _hotkeyService.SetCustomShortcut(_settings.EnableCustomShortcut, _settings.QuickAskShortcut);
        _trayService.UpdateShortcutState(_settings.EnableCopilotKey, _settings.EnableCustomShortcut, _hotkeyService.ActiveShortcutDisplay);

        if (_settings.EnableCustomShortcut && !success && !string.IsNullOrEmpty(warning))
        {
            _trayService.ShowBalloon("GeminiDesk Shortcut Notice", warning, isWarning: true);
        }
        else if (result == true)
        {
            ShowStatusToast($"Quick Ask shortcut set to {_hotkeyService.ActiveShortcutDisplay}");
        }

        _settingsWindow?.SyncFromState();
        return result == true ? _hotkeyService.ActiveShortcutDisplay : null;
    }

    private void SetCopilotKeyEnabled(bool enabled)
    {
        _settings.EnableCopilotKey = enabled;
        _settings.Save();
        _hotkeyService.SetCopilotKeyEnabled(enabled);
        _trayService.UpdateShortcutState(_settings.EnableCopilotKey, _settings.EnableCustomShortcut, _hotkeyService.ActiveShortcutDisplay);
        ShowStatusToast(enabled ? "Copilot key enabled" : "Copilot key disabled");
        _settingsWindow?.SyncFromState();
    }

    private void SetAutostartEnabled(bool enabled)
    {
        AutostartService.SetEnabled(enabled, startInTray: _settings.RunInBackground);
        ShowStatusToast(enabled ? "Start with Windows enabled" : "Start with Windows disabled");
    }

    private void SetRunInBackground(bool enabled)
    {
        _settings.RunInBackground = enabled;
        _settings.Save();
        ApplyBackgroundModeState();
        if (AutostartService.IsEnabled())
        {
            AutostartService.SetEnabled(true, startInTray: enabled);
        }
        ShowStatusToast(enabled ? "Background mode enabled" : "Background mode disabled");
    }

    private void ApplyBackgroundModeState()
    {
        _trayService.SetVisible(_settings.RunInBackground);
        FullCloseButton.ToolTip = _settings.RunInBackground ? "Hide to System Tray" : "Close GeminiDesk";
        MiniCloseButton.ToolTip = _settings.RunInBackground ? "Hide to Tray (Esc)" : "Close GeminiDesk";
    }

    private void SetAutoRefreshOnOpen(bool enabled)
    {
        _settings.AutoRefreshOnOpen = enabled;
        _settings.Save();
        _trayService.UpdateAutoRefreshState(enabled);
        ShowStatusToast(enabled ? "Auto-refresh on open enabled" : "Auto-refresh on open disabled");
        _settingsWindow?.SyncFromState();
    }

    private void SetMiniTopmost(bool pinned)
    {
        _settings.MiniTopmost = pinned;
        _settings.Save();
        MiniPinToggle.IsChecked = pinned;
        UpdatePinButtonVisual();
        if (_mode == WindowMode.MiniChat)
        {
            Topmost = pinned;
        }
        ShowStatusToast(pinned ? "Mini Chat pinned on top" : "Mini Chat unpinned");
    }

    private void OpenChromeExtensionSetup()
    {
        string scriptPath = Path.Combine(AppContext.BaseDirectory, "Extras", "gemini-in-chrome", "open-extension-setup.ps1");
        string extDir = Path.Combine(AppContext.BaseDirectory, "Extras", "gemini-in-chrome", "extension");
        if (File.Exists(scriptPath))
        {
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = "powershell.exe",
                    Arguments = $"-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{scriptPath}\"",
                    UseShellExecute = false,
                    CreateNoWindow = true
                });
            }
            catch (Exception ex)
            {
                AppLogger.Warn($"Failed to launch Chrome setup guide: {ex.Message}");
                if (Directory.Exists(extDir)) UpdateService.OpenUrl(extDir);
            }
        }
        else if (Directory.Exists(extDir))
        {
            UpdateService.OpenUrl(extDir);
        }
        else
        {
            ShowStatusToast("Gemini-in-Chrome extension folder not found");
        }
    }

    private void RequestQuit()
    {
        SaveCurrentModeBounds();
        App.RequestShutdown();
        DisposeResources();
    }

    // =========================================================================
    // KEYBOARD SHORTCUTS & WINDOW EVENTS
    // =========================================================================

    private async void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        try
        {
            if (e.Key == Key.Escape && _mode == WindowMode.MiniChat)
            {
                e.Handled = true;
                HideToTray();
                return;
            }

            if ((Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
            {
                if (e.Key == Key.N && (_mode == WindowMode.MiniChat || _mode == WindowMode.Full))
                {
                    e.Handled = true;
                    if (_contentView == ContentViewMode.Agent)
                    {
                        PostToAgentUi(new { type = "new_chat_command" });
                        ShowStatusToast("New Agent session");
                    }
                    else
                    {
                        await _geminiBridge.NavigateNewChatAsync();
                        ShowStatusToast("New chat");
                    }
                }
                else if (e.Key == Key.A && (Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift)
                {
                    e.Handled = true;
                    var next = _contentView == ContentViewMode.Web ? ContentViewMode.Agent : ContentViewMode.Web;
                    await SwitchContentViewAsync(next);
                }
                else if (e.Key == Key.OemComma && (Keyboard.Modifiers & ModifierKeys.Shift) == 0)
                {
                    e.Handled = true;
                    OpenSettingsModal();
                }
                else if (e.Key == Key.R && (Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift)
                {
                    e.Handled = true;
                    await ReloadCssWithFeedbackAsync();
                }
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error("Window_PreviewKeyDown error.", ex);
        }
    }

    private async void GeminiWebView_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        try
        {
            if (e.Key == Key.Escape && _mode == WindowMode.MiniChat)
            {
                e.Handled = true;
                HideToTray();
            }
            else if (e.Key == Key.R &&
                     (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) == (ModifierKeys.Control | ModifierKeys.Shift))
            {
                e.Handled = true;
                await ReloadCssWithFeedbackAsync();
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error("GeminiWebView_PreviewKeyDown error.", ex);
        }
    }

    private void Window_StateChanged(object? sender, EventArgs e)
    {
        UpdateMaximizedChromeState();
        ApplyDwmFrame();
        SyncSplashOverlayBounds();

        if (!_isTransitioning && _mode == WindowMode.Full && WindowState != WindowState.Minimized)
        {
            _settings.FullMaximized = IsEffectivelyMaximized();
            _settings.Save();
        }
    }

    private void Window_LocationChanged(object? sender, EventArgs e)
    {
        SyncSplashOverlayBounds();
        if (_isTransitioning || !IsLoaded || WindowState != WindowState.Normal) return;

        if (_mode == WindowMode.Full)
        {
            _settings.FullLeft = Left;
            _settings.FullTop = Top;
        }
    }

    private void Window_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        SyncSplashOverlayBounds();
        if (_isTransitioning || !IsLoaded || WindowState != WindowState.Normal) return;

        if (_mode == WindowMode.Full && Width >= 640 && Height >= 480)
        {
            _settings.FullWidth = Width;
            _settings.FullHeight = Height;
        }
        else if (_mode == WindowMode.MiniChat && Width >= 420 && Height >= 460)
        {
            _settings.MiniWidth = Width;
            _settings.MiniHeight = Height;
        }
    }

    private void MainWindow_Closing(object? sender, CancelEventArgs e)
    {
        if (!App.IsShuttingDown)
        {
            if (!_settings.RunInBackground)
            {
                RequestQuit();
                return;
            }
            e.Cancel = true;
            HideToTray();
            return;
        }

        SaveCurrentModeBounds();
    }

    private void MainWindow_Closed(object? sender, EventArgs e)
    {
        DisposeResources();
    }

    private void DisposeResources()
    {
        if (_disposed) return;
        _disposed = true;

        try { CancelVoicePolling(); } catch { }
        try { CancelPillStreamPolling(); } catch { }
        try { _statusToastTimer.Stop(); } catch { }
        try { StopAgentIdleAutoStopTimer(); } catch { }
        try { _hwndSource?.RemoveHook(WindowProc); } catch { }
        try { _pillWindow.Close(); } catch { }
        try { _settingsWindow?.Close(); } catch { }
        try { DisposeSplashOverlay(); } catch { }
        try { DisposeTransitionOverlay(); } catch { }
        try { _hotkeyService.Dispose(); } catch { }
        try { _cssManager.Dispose(); } catch { }
        try { _trayService.Dispose(); } catch { }
        try { _agyService.Dispose(); } catch { }
        try { AgentWebView.Dispose(); } catch { }
        try { GeminiWebView.Dispose(); } catch { }
    }

    // =========================================================================
    // SUBTLE HEADER STATUS TOAST
    // =========================================================================

    private void ShowStatusToast(string message)
    {
        TextBlock? target = _mode switch
        {
            WindowMode.MiniChat => MiniStatusText,
            WindowMode.Full => FullStatusText,
            _ => null
        };

        if (target is null) return;

        target.Text = message;
        target.BeginAnimation(OpacityProperty, new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(140)));

        _statusToastTimer.Stop();
        _statusToastTimer.Start();
    }

    private void FadeOutStatusToast()
    {
        var anim = new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(300));
        MiniStatusText.BeginAnimation(OpacityProperty, anim);
        FullStatusText.BeginAnimation(OpacityProperty, anim);
    }

    // =========================================================================
    // BROWSER EXTENSIONS LOADER + NATIVE DIRECTION SWITCHER (RTL / LTR)
    // =========================================================================

    private async Task LoadBrowserExtensionsAsync(CoreWebView2Profile profile)
    {
        try
        {
            Directory.CreateDirectory(AppPaths.ExtensionsDirectory);

            // Install keyboard shortcut listener for Direction Switcher (Alt+Shift+Left/Right/Down)
            // directly on Gemini pages so it works identically to the user's unpacked Chrome extension.
            if (GeminiWebView.CoreWebView2 is { } core)
            {
                const string rtlShortcutScript = """
                    (() => {
                        if (window.__geminiDeskDirectionShortcutsInstalled) return;
                        window.__geminiDeskDirectionShortcutsInstalled = true;

                        window.__geminiDeskSetDirection = function(directionMode) {
                            const styleId = 'chrome-ext-direction-override';
                            let styleTag = document.getElementById(styleId);
                            if (directionMode === 'off') {
                                if (styleTag) styleTag.remove();
                                return;
                            }
                            if (!styleTag) {
                                styleTag = document.createElement('style');
                                styleTag.id = styleId;
                                (document.head || document.documentElement).appendChild(styleTag);
                            }
                            styleTag.textContent = `* { direction: ${directionMode} !important; }`;
                        };

                        document.addEventListener('keydown', (e) => {
                            if (!e.altKey || !e.shiftKey || e.ctrlKey || e.metaKey) return;
                            if (e.key === 'ArrowLeft') {
                                e.preventDefault();
                                window.__geminiDeskSetDirection('rtl');
                            } else if (e.key === 'ArrowRight') {
                                e.preventDefault();
                                window.__geminiDeskSetDirection('ltr');
                            } else if (e.key === 'ArrowDown') {
                                e.preventDefault();
                                window.__geminiDeskSetDirection('off');
                            }
                        }, true);
                    })();
                    """;
                await core.AddScriptToExecuteOnDocumentCreatedAsync(rtlShortcutScript);
            }

            var existing = await profile.GetBrowserExtensionsAsync();
            var existingNames = new HashSet<string>(
                existing.Select(x => x.Name),
                StringComparer.OrdinalIgnoreCase);

            int loadedCount = 0;
            foreach (string dir in Directory.EnumerateDirectories(AppPaths.ExtensionsDirectory))
            {
                string manifestPath = Path.Combine(dir, "manifest.json");
                if (!File.Exists(manifestPath)) continue;

                try
                {
                    var ext = await profile.AddBrowserExtensionAsync(dir);
                    if (!existingNames.Contains(ext.Name))
                    {
                        existingNames.Add(ext.Name);
                    }
                    loadedCount++;
                    AppLogger.Info($"Loaded WebView2 extension: {ext.Name} ({dir})");
                }
                catch (Exception ex)
                {
                    AppLogger.Warn($"Failed to load extension from '{dir}': {ex.Message}");
                }
            }

            AppLogger.Info($"Browser extensions ready (loaded={loadedCount}, total={existingNames.Count}, folder={AppPaths.ExtensionsDirectory}).");
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"LoadBrowserExtensionsAsync warning: {ex.Message}");
        }
    }

    private void CoreWebView2_ContextMenuRequested(object? sender, CoreWebView2ContextMenuRequestedEventArgs e)
    {
        try
        {
            var core = GeminiWebView.CoreWebView2;
            if (core is null) return;

            var env = core.Environment;

            var sep = env.CreateContextMenuItem(string.Empty, null, CoreWebView2ContextMenuItemKind.Separator);
            e.MenuItems.Add(sep);

            var dirSubmenu = env.CreateContextMenuItem("Page Direction", null, CoreWebView2ContextMenuItemKind.Submenu);

            var rtlItem = env.CreateContextMenuItem("RTL ←  (Alt+Shift+Left)", null, CoreWebView2ContextMenuItemKind.Command);
            rtlItem.CustomItemSelected += (_, _) => _ = SetPageDirectionAsync("rtl");

            var ltrItem = env.CreateContextMenuItem("LTR →  (Alt+Shift+Right)", null, CoreWebView2ContextMenuItemKind.Command);
            ltrItem.CustomItemSelected += (_, _) => _ = SetPageDirectionAsync("ltr");

            var resetItem = env.CreateContextMenuItem("Reset ↺  (Alt+Shift+Down)", null, CoreWebView2ContextMenuItemKind.Command);
            resetItem.CustomItemSelected += (_, _) => _ = SetPageDirectionAsync("off");

            dirSubmenu.Children.Add(rtlItem);
            dirSubmenu.Children.Add(ltrItem);
            dirSubmenu.Children.Add(resetItem);
            e.MenuItems.Add(dirSubmenu);

            var extFolderItem = env.CreateContextMenuItem("Open Extensions Folder...", null, CoreWebView2ContextMenuItemKind.Command);
            extFolderItem.CustomItemSelected += (_, _) =>
            {
                try
                {
                    Directory.CreateDirectory(AppPaths.ExtensionsDirectory);
                    Process.Start(new ProcessStartInfo(AppPaths.ExtensionsDirectory) { UseShellExecute = true });
                }
                catch (Exception ex)
                {
                    AppLogger.Warn($"Failed to open extensions folder: {ex.Message}");
                }
            };
            e.MenuItems.Add(extFolderItem);
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"ContextMenuRequested error: {ex.Message}");
        }
    }

    private async Task SetPageDirectionAsync(string mode)
    {
        if (GeminiWebView.CoreWebView2 is null) return;

        string script = $$"""
            (() => {
                if (typeof window.__geminiDeskSetDirection === 'function') {
                    window.__geminiDeskSetDirection('{{mode}}');
                } else {
                    const styleId = 'chrome-ext-direction-override';
                    let styleTag = document.getElementById(styleId);
                    if ('{{mode}}' === 'off') {
                        if (styleTag) styleTag.remove();
                        return;
                    }
                    if (!styleTag) {
                        styleTag = document.createElement('style');
                        styleTag.id = styleId;
                        (document.head || document.documentElement).appendChild(styleTag);
                    }
                    styleTag.textContent = '* { direction: {{mode}} !important; }';
                }
            })();
            """;

        try
        {
            await GeminiWebView.CoreWebView2.ExecuteScriptAsync(script);
            ShowStatusToast(mode == "off" ? "Direction reset" : $"Direction: {mode.ToUpperInvariant()}");
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"SetPageDirectionAsync warning: {ex.Message}");
        }
    }

    private void DownloadWebView2Button_Click(object sender, RoutedEventArgs e)
    {
        UpdateService.OpenUrl("https://go.microsoft.com/fwlink/p/?LinkId=2124703");
    }

    private async Task ScheduleSilentUpdateCheckAsync()
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(12));
            if (_disposed) return;
            await CheckForUpdatesAsync(interactive: false);
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"Silent update check skipped: {ex.Message}");
        }
    }

    private async Task CheckForUpdatesAsync(bool interactive)
    {
        var result = await UpdateService.CheckForUpdatesAsync();
        if (_disposed) return;

        if (!result.Succeeded)
        {
            if (interactive)
            {
                System.Windows.MessageBox.Show(
                    $"Could not check for updates right now.\n\nCurrent version: v{result.CurrentVersion}\nDetails: {result.ErrorMessage}",
                    "GeminiDesk Updates",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
            return;
        }

        if (!result.UpdateAvailable)
        {
            if (interactive)
            {
                ShowStatusToast($"GeminiDesk v{result.CurrentVersion} is up to date");
                System.Windows.MessageBox.Show(
                    $"You are running the latest version of GeminiDesk (v{result.CurrentVersion}).",
                    "GeminiDesk Updates",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
            return;
        }

        string targetUrl = result.InstallerDownloadUrl ?? result.ReleaseUrl ?? UpdateService.ReleasesPageUrl;
        if (!interactive)
        {
            _trayService.ShowBalloon(
                "GeminiDesk Update Available",
                $"Version v{result.LatestVersion} is available (you have v{result.CurrentVersion}). Right-click the tray icon -> Check for Updates to download.");
            return;
        }

        var answer = System.Windows.MessageBox.Show(
            $"A new version of GeminiDesk is available!\n\nCurrent version: v{result.CurrentVersion}\nLatest version: v{result.LatestVersion}\n\nOpen download page now?",
            "GeminiDesk Update Available",
            MessageBoxButton.YesNo,
            MessageBoxImage.Information);

        if (answer == MessageBoxResult.Yes)
        {
            UpdateService.OpenUrl(targetUrl);
        }
    }
}
