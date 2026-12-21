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
using Microsoft.Win32;
using DrawingColor = System.Drawing.Color;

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
    private const uint ChromeBorderColorBgr = 0x001B1716; // #16171B
    private static readonly TimeSpan BackgroundRefreshInterval = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan BackgroundRefreshMinCooldown = TimeSpan.FromSeconds(45);
    private static readonly TimeSpan ReopenRefreshMinHiddenDuration = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan ReopenRefreshMinStaleDuration = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan WakeRefreshDelay = TimeSpan.FromSeconds(3);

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
    private readonly DispatcherTimer _backgroundRefreshTimer;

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
    private bool _isBackgroundRefreshing;
    private DateTime _lastGeminiRefreshUtc = DateTime.UtcNow;
    private DateTime? _lastHiddenUtc;
    private CancellationTokenSource? _pillStreamCts;
    private CancellationTokenSource? _voicePollCts;
    private CancellationTokenSource? _wakeRefreshCts;

    public MainWindow(StartupMode initialMode = StartupMode.Full)
    {
        InitializeComponent();

        _initialMode = initialMode;
        _settings = AppSettings.Load();
        _hotkeyService = new HotkeyService(Dispatcher);
        _cssManager = new CssManager(Dispatcher);
        _geminiBridge = new GeminiBridge();
        _trayService = new TrayService(
            _settings.EnableCopilotKey,
            _settings.EnableCustomShortcut,
            _settings.QuickAskShortcut,
            _settings.AutoRefreshInBackground);
        _pillWindow = new PillWindow(_settings);
        _agyService = new AgyAgentService();

        _statusToastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.5) };
        _statusToastTimer.Tick += (_, _) =>
        {
            _statusToastTimer.Stop();
            FadeOutStatusToast();
        };

        _backgroundRefreshTimer = new DispatcherTimer { Interval = BackgroundRefreshInterval };
        _backgroundRefreshTimer.Tick += async (_, _) => await TryBackgroundRefreshAsync("periodic-hidden");

        SystemEvents.SessionSwitch += SystemEvents_SessionSwitch;
        SystemEvents.PowerModeChanged += SystemEvents_PowerModeChanged;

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
            SwitchToFullMode(forceMaximize: true);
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
                SwitchToFullMode();
                await SwitchContentViewAsync(ContentViewMode.Agent);
            });
        };

        _trayService.QuickAskPillRequested += () =>
        {
            Dispatcher.BeginInvoke(SwitchToPillMode);
        };

        _trayService.CustomShortcutToggled += enabled =>
        {
            Dispatcher.BeginInvoke(() =>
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
            });
        };

        _trayService.ChangeShortcutRequested += () =>
        {
            Dispatcher.BeginInvoke(() =>
            {
                // Temporarily unregister current hotkey while recording so user can re-press it cleanly.
                _hotkeyService.SetCustomShortcut(false, _settings.QuickAskShortcut);

                var dlg = new ShortcutPickerDialog(_settings.QuickAskShortcut);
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
            });
        };

        _trayService.CopilotKeyToggled += enabled =>
        {
            Dispatcher.BeginInvoke(() =>
            {
                _settings.EnableCopilotKey = enabled;
                _settings.Save();
                _hotkeyService.SetCopilotKeyEnabled(enabled);
                ShowStatusToast(enabled ? "Copilot key enabled" : "Copilot key disabled");
            });
        };

        _trayService.AutoRefreshInBackgroundToggled += enabled =>
        {
            Dispatcher.BeginInvoke(() =>
            {
                _settings.AutoRefreshInBackground = enabled;
                _settings.Save();
                UpdateBackgroundRefreshTimerState();
                ShowStatusToast(enabled ? "Background auto-refresh enabled" : "Background auto-refresh disabled");
            });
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
            Dispatcher.BeginInvoke(() =>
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
        switch (_initialMode)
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
            GeminiWebView.DefaultBackgroundColor = DrawingColor.Black;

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

            core.Navigate(GeminiBridge.GeminiAppUrl);
            _lastGeminiRefreshUtc = DateTime.UtcNow;
            _webViewReadyTcs.TrySetResult(true);
            UpdateBackgroundRefreshTimerState();

            AppLogger.Info("CoreWebView2 initialized and navigated to Gemini.");
        }
        catch (Exception ex)
        {
            AppLogger.Error("WebView2 initialization failed.", ex);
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

        if (LoadingOverlay.Visibility != Visibility.Collapsed)
        {
            LoadingOverlay.Visibility = Visibility.Collapsed;
        }

        if (!e.IsSuccess && e.WebErrorStatus != CoreWebView2WebErrorStatus.OperationCanceled)
        {
            AppLogger.Warn($"WebView2 navigation completed with status: {e.WebErrorStatus}");
        }
        else if (e.IsSuccess)
        {
            _lastGeminiRefreshUtc = DateTime.UtcNow;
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
                SwitchToPillMode();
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
            SwitchToPillMode();
        }
    }

    // =========================================================================
    // 3-STATE WINDOW MODE TRANSITIONS (PILL WINDOW + MINI-CHAT + FULL)
    // =========================================================================

    private void SwitchToPillMode()
    {
        if (_mode != WindowMode.Hidden)
        {
            SaveCurrentModeBounds();
            _mode = WindowMode.Hidden;
            _lastHiddenUtc = DateTime.UtcNow;
            Hide();
            UpdateBackgroundRefreshTimerState();
            OnMainWindowVisibilityChanged();
        }

        _pillWindow.ShowAndFocus();
    }

    private void SwitchToMiniChatMode(Rect? pillAnchorDip)
    {
        bool wasHidden = _mode == WindowMode.Hidden;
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

            RootFrameBorder.Background = Brushes.Black;
            RootFrameBorder.Padding = new Thickness(0);
            Background = Brushes.Black;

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
        UpdateBackgroundRefreshTimerState();
        OnMainWindowVisibilityChanged();
        if (wasHidden)
        {
            _ = TryReopenRefreshAsync();
        }
    }

    private void SwitchToFullMode(bool forceMaximize = false)
    {
        bool wasHidden = _mode == WindowMode.Hidden;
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

            RootFrameBorder.Background = Brushes.Black;
            Background = Brushes.Black;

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
        UpdateBackgroundRefreshTimerState();
        OnMainWindowVisibilityChanged();
        if (wasHidden)
        {
            _ = TryReopenRefreshAsync();
        }
    }

    private void HideToTray()
    {
        _pillWindow.HidePill();
        SaveCurrentModeBounds();
        _mode = WindowMode.Hidden;
        _lastHiddenUtc = DateTime.UtcNow;
        Hide();
        UpdateBackgroundRefreshTimerState();
        OnMainWindowVisibilityChanged();
    }

    // =========================================================================
    // SILENT BACKGROUND AUTO-REFRESH (KEEPS PHONE CHATS SYNCED WITH 0MS OPEN)
    // =========================================================================

    private void UpdateBackgroundRefreshTimerState()
    {
        if (_disposed || !_settings.AutoRefreshInBackground || _mode != WindowMode.Hidden || !_webViewInitStarted)
        {
            _backgroundRefreshTimer.Stop();
            CancelPendingWakeRefresh();
            return;
        }

        if (!_backgroundRefreshTimer.IsEnabled)
        {
            _backgroundRefreshTimer.Start();
        }
    }

    private void CancelPendingWakeRefresh()
    {
        try
        {
            _wakeRefreshCts?.Cancel();
            _wakeRefreshCts?.Dispose();
        }
        catch
        {
        }
        finally
        {
            _wakeRefreshCts = null;
        }
    }

    private void SystemEvents_SessionSwitch(object? sender, SessionSwitchEventArgs e)
    {
        if (e.Reason == SessionSwitchReason.SessionUnlock)
        {
            Dispatcher.BeginInvoke(() => ScheduleWakeBackgroundRefresh("session-unlock"));
        }
    }

    private void SystemEvents_PowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Resume)
        {
            Dispatcher.BeginInvoke(() => ScheduleWakeBackgroundRefresh("power-resume"));
        }
    }

    private async void ScheduleWakeBackgroundRefresh(string trigger)
    {
        if (_disposed || !_settings.AutoRefreshInBackground || _mode != WindowMode.Hidden)
            return;

        CancelPendingWakeRefresh();
        var cts = new CancellationTokenSource();
        _wakeRefreshCts = cts;

        try
        {
            // Give Windows a brief moment to reconnect Wi-Fi/network after wake or unlock.
            await Task.Delay(WakeRefreshDelay, cts.Token);
            if (!cts.IsCancellationRequested)
            {
                await TryBackgroundRefreshAsync(trigger);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"ScheduleWakeBackgroundRefresh ({trigger}) warning: {ex.Message}");
        }
        finally
        {
            if (ReferenceEquals(_wakeRefreshCts, cts))
            {
                _wakeRefreshCts = null;
            }
            cts.Dispose();
        }
    }

    private async Task TryBackgroundRefreshAsync(string trigger)
    {
        if (_disposed ||
            !_settings.AutoRefreshInBackground ||
            _mode != WindowMode.Hidden ||
            _isSending ||
            _isVoiceHolding ||
            _isNavigating ||
            _isBackgroundRefreshing ||
            _pillWindow.IsVisible ||
            GeminiWebView.CoreWebView2 is null)
        {
            return;
        }

        if (DateTime.UtcNow - _lastGeminiRefreshUtc < BackgroundRefreshMinCooldown)
            return;

        _isBackgroundRefreshing = true;
        try
        {
            var (isSafe, reason) = await _geminiBridge.CanSafelyBackgroundRefreshAsync();
            if (!isSafe)
            {
                AppLogger.Info($"Skipped silent background refresh ({trigger}): {reason}.");
                return;
            }

            // Re-verify state after async JS check in case user opened the window or Pill.
            if (_disposed ||
                !_settings.AutoRefreshInBackground ||
                _mode != WindowMode.Hidden ||
                _isSending ||
                _isVoiceHolding ||
                _isNavigating ||
                _pillWindow.IsVisible ||
                GeminiWebView.CoreWebView2 is null)
            {
                return;
            }

            _lastGeminiRefreshUtc = DateTime.UtcNow;
            GeminiWebView.CoreWebView2.Reload();
            AppLogger.Info($"Silent background refresh triggered ({trigger}).");
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"TryBackgroundRefreshAsync ({trigger}) warning: {ex.Message}");
        }
        finally
        {
            _isBackgroundRefreshing = false;
        }
    }

    private async Task TryReopenRefreshAsync()
    {
        if (_disposed ||
            !_settings.AutoRefreshInBackground ||
            _mode == WindowMode.Hidden ||
            _contentView != ContentViewMode.Web ||
            _isSending ||
            _isVoiceHolding ||
            _isNavigating ||
            _isBackgroundRefreshing ||
            !_webViewInitStarted ||
            !_lastHiddenUtc.HasValue ||
            GeminiWebView.CoreWebView2 is null)
        {
            return;
        }

        var now = DateTime.UtcNow;
        if (now - _lastHiddenUtc.Value < ReopenRefreshMinHiddenDuration)
            return;

        if (now - _lastGeminiRefreshUtc < ReopenRefreshMinStaleDuration)
            return;

        _isBackgroundRefreshing = true;
        try
        {
            var (isSafe, reason) = await _geminiBridge.CanSafelyBackgroundRefreshAsync();
            if (!isSafe)
            {
                AppLogger.Info($"Skipped reopen refresh: {reason}.");
                return;
            }

            if (_disposed ||
                _mode == WindowMode.Hidden ||
                _contentView != ContentViewMode.Web ||
                _isSending ||
                _isVoiceHolding ||
                _isNavigating ||
                GeminiWebView.CoreWebView2 is null)
            {
                return;
            }

            _lastGeminiRefreshUtc = DateTime.UtcNow;
            GeminiWebView.CoreWebView2.Reload();
            ShowStatusToast("Refreshing Gemini...");
            AppLogger.Info("Reopen auto-refresh triggered.");
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"TryReopenRefreshAsync warning: {ex.Message}");
        }
        finally
        {
            _isBackgroundRefreshing = false;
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

    private void ApplyDwmFrame()
    {
        if (_hwnd == IntPtr.Zero) return;

        bool rounded = !IsEffectivelyMaximized();
        NativeMethods.ApplyDarkModeAndRoundedCorners(_hwnd, rounded: rounded, borderColorBgr: ChromeBorderColorBgr);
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

            if (GeminiWebView.CoreWebView2 is { } core)
            {
                _lastGeminiRefreshUtc = DateTime.UtcNow;
                core.Reload();
                ShowStatusToast("Refreshing Gemini...");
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
        HideToTray();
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

        if (!_isTransitioning && _mode == WindowMode.Full && WindowState != WindowState.Minimized)
        {
            _settings.FullMaximized = IsEffectivelyMaximized();
            _settings.Save();
        }
    }

    private void Window_LocationChanged(object? sender, EventArgs e)
    {
        if (_isTransitioning || !IsLoaded || WindowState != WindowState.Normal) return;

        if (_mode == WindowMode.Full)
        {
            _settings.FullLeft = Left;
            _settings.FullTop = Top;
        }
    }

    private void Window_SizeChanged(object sender, SizeChangedEventArgs e)
    {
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
        try { CancelPendingWakeRefresh(); } catch { }
        try { _statusToastTimer.Stop(); } catch { }
        try { _backgroundRefreshTimer.Stop(); } catch { }
        try { SystemEvents.SessionSwitch -= SystemEvents_SessionSwitch; } catch { }
        try { SystemEvents.PowerModeChanged -= SystemEvents_PowerModeChanged; } catch { }
        try { StopAgentIdleAutoStopTimer(); } catch { }
        try { _hwndSource?.RemoveHook(WindowProc); } catch { }
        try { _pillWindow.Close(); } catch { }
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
