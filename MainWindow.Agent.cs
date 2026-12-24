using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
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

public partial class MainWindow
{
    private const string AgentVirtualHostName = "agent.geminidesk.local";
    private static readonly TimeSpan AgentIdleAutoStopDelay = TimeSpan.FromMinutes(5);

    private readonly SemaphoreSlim _agentInitLock = new(1, 1);
    private readonly List<AgyPermissionRequestEvent> _pendingPermissionEvents = new();
    private readonly Dictionary<string, TaskCompletionSource<bool>> _paintAckWaiters = new();
    private DispatcherTimer? _agentIdleStopTimer;
    private bool _agentWebViewInitialized;
    private bool _agentUiReady;
    private bool _agentUiTurnRunning;
    private int _activeAgentPermissionPrompts;
    private bool _agentAutoStoppedForIdle;
    private TaskCompletionSource<bool>? _agentUiReadyTcs;
    private bool _isSwitchingContentView;
    private Window? _transitionOverlay;
    private System.Windows.Controls.Image? _transitionOverlayImage;
    private string? _pendingAgentSessionToLoad;
    private string? _agentUiSessionId;
    private string? _lastActiveAgentSessionId;
    private string? _lastActiveAgentCwd;
    private bool _isCapturingAgentScreen;

    private void WireAgentService()
    {
        _agyService.EngineStateChanged += ev =>
        {
            Dispatcher.BeginInvoke(() =>
            {
                if (!ev.IsRunning)
                {
                    _activeAgentPermissionPrompts = 0;
                }

                PostToAgentUi(new
                {
                    type = "engine_state",
                    isRunning = ev.IsRunning,
                    statusText = ev.StatusText,
                    errorMessage = ev.ErrorMessage
                });

                UpdateAgentIdleAutoStopState();
            });
        };

        _agyService.SessionUpdateReceived += ev =>
        {
            Dispatcher.BeginInvoke(() => HandleAgySessionUpdateOnUiThread(ev));
        };

        _agyService.PermissionRequested += ev =>
        {
            Dispatcher.BeginInvoke(() => HandleAgyPermissionOnUiThread(ev));
        };
    }

    private bool IsAgentBusy =>
        _agentUiTurnRunning || _activeAgentPermissionPrompts > 0;

    private bool ShouldScheduleAgentIdleStop() =>
        !_disposed &&
        !_isCapturingAgentScreen &&
        _agyService.IsRunning &&
        !IsAgentBusy &&
        (_mode == WindowMode.Hidden || _contentView != ContentViewMode.Agent);

    private void UpdateAgentIdleAutoStopState()
    {
        if (_disposed)
        {
            _agentIdleStopTimer?.Stop();
            return;
        }

        if (_agentIdleStopTimer is null)
        {
            _agentIdleStopTimer = new DispatcherTimer
            {
                Interval = AgentIdleAutoStopDelay
            };
            _agentIdleStopTimer.Tick += OnAgentIdleStopTimerTick;
        }

        if (ShouldScheduleAgentIdleStop())
        {
            if (!_agentIdleStopTimer.IsEnabled)
            {
                _agentIdleStopTimer.Start();
                AppLogger.Info($"AGY idle auto-stop scheduled ({AgentIdleAutoStopDelay.TotalMinutes:0} min; mode={_mode}, view={_contentView}).");
            }
        }
        else if (_agentIdleStopTimer.IsEnabled)
        {
            _agentIdleStopTimer.Stop();
            AppLogger.Info("AGY idle auto-stop cancelled (Agent active or engine stopped).");
        }
    }

    private async void OnAgentIdleStopTimerTick(object? sender, EventArgs e)
    {
        _agentIdleStopTimer?.Stop();

        if (!ShouldScheduleAgentIdleStop())
            return;

        if (!string.IsNullOrWhiteSpace(_agentUiSessionId))
        {
            _lastActiveAgentSessionId = _agentUiSessionId;
            _lastActiveAgentCwd = _agyService.ActiveWorkspaceDir ?? AgyAgentService.ResolveDefaultWorkspace(_settings);
        }

        await _agyService.StopEngineAsync();
        _agentUiSessionId = null;
        _activeAgentPermissionPrompts = 0;
        _agentAutoStoppedForIdle = true;

        AppLogger.Info("AGY engine auto-stopped after 5 minutes of inactivity (RAM freed).");
    }

    private void OnMainWindowVisibilityChanged()
    {
        UpdateAgentIdleAutoStopState();

        if (_mode != WindowMode.Hidden &&
            _contentView == ContentViewMode.Agent &&
            _agentAutoStoppedForIdle &&
            _agentUiReady &&
            !_agyService.IsRunning)
        {
            _agentAutoStoppedForIdle = false;
            _ = ResumeOrBootstrapAgentUiAsync();
        }
    }

    private void StopAgentIdleAutoStopTimer()
    {
        try
        {
            _agentIdleStopTimer?.Stop();
        }
        catch { }
    }

    // =========================================================================
    // IN-APP MODE SWITCHING (Web <-> Agent)
    // =========================================================================

    private async void GeminiWebView_WebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            using var doc = JsonDocument.Parse(e.WebMessageAsJson);
            var root = doc.RootElement;
            string type = root.TryGetProperty("type", out var tEl) ? (tEl.GetString() ?? string.Empty) : string.Empty;

            if (type == "switch_to_agent")
            {
                bool animated = root.TryGetProperty("animated", out var animEl) && animEl.ValueKind == JsonValueKind.True;
                await SwitchContentViewAsync(ContentViewMode.Agent, animatedFromPill: animated);
            }
            else if (type == "paint_ack")
            {
                string token = root.TryGetProperty("token", out var tokEl) ? (tokEl.GetString() ?? string.Empty) : string.Empty;
                ResolvePaintAck(token);
            }
            else if (type == "reload_css")
            {
                await ReloadCssWithFeedbackAsync();
            }
            else if (type == "new_chat")
            {
                await _geminiBridge.NavigateNewChatAsync();
                ShowStatusToast("New chat");
            }
            else if (type == "theme_changed")
            {
                string theme = root.TryGetProperty("theme", out var thEl) ? (thEl.GetString() ?? "dark") : "dark";
                bool isLight = string.Equals(theme, "light", StringComparison.OrdinalIgnoreCase);
                ApplyAppTheme(isLight, persist: true);
            }
            else if (type == "open_settings")
            {
                OpenSettingsModal();
            }
            else if (type == "escape_pressed" && _mode == WindowMode.MiniChat)
            {
                HideToTray();
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"GeminiWebView_WebMessageReceived warning: {ex.Message}");
        }
    }

    private void ResolvePaintAck(string token)
    {
        if (string.IsNullOrEmpty(token)) return;
        if (_paintAckWaiters.Remove(token, out var tcs))
        {
            tcs.TrySetResult(true);
        }
    }

    private async Task WaitForGeminiSwitchAndPaintAsync(string mode, int timeoutMs = 150)
    {
        if (GeminiWebView.CoreWebView2 is null) return;

        string token = Guid.NewGuid().ToString("N");
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _paintAckWaiters[token] = tcs;
        try
        {
            await GeminiWebView.CoreWebView2.ExecuteScriptAsync(
                $"window.__geminiDeskSetModeSwitch && window.__geminiDeskSetModeSwitch('{mode}', false, '{token}');");
            await Task.WhenAny(tcs.Task, Task.Delay(timeoutMs));
        }
        catch { }
        finally
        {
            _paintAckWaiters.Remove(token);
        }
    }

    private async Task WaitForAgentSwitchAndPaintAsync(string mode, int timeoutMs = 160)
    {
        if (!_agentWebViewInitialized || AgentWebView.CoreWebView2 is null) return;

        string token = Guid.NewGuid().ToString("N");
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _paintAckWaiters[token] = tcs;
        try
        {
            PostToAgentUi(new { type = "sync_mode_switch", mode, animate = false, ackToken = token });
            await Task.WhenAny(tcs.Task, Task.Delay(timeoutMs));
        }
        catch { }
        finally
        {
            _paintAckWaiters.Remove(token);
        }
    }

    private async Task<bool> ShowTransitionOverlaySnapshotAsync()
    {
        if (_disposed || !IsVisible || WindowState == WindowState.Minimized || Opacity < 0.5)
            return false;

        if (WebViewContainer.ActualWidth < 16 || WebViewContainer.ActualHeight < 16)
            return false;

        try
        {
            var topLeftPhys = WebViewContainer.PointToScreen(new System.Windows.Point(0, 0));
            var bottomRightPhys = WebViewContainer.PointToScreen(new System.Windows.Point(WebViewContainer.ActualWidth, WebViewContainer.ActualHeight));

            int physX = (int)Math.Round(topLeftPhys.X);
            int physY = (int)Math.Round(topLeftPhys.Y);
            int physW = (int)Math.Round(bottomRightPhys.X - topLeftPhys.X);
            int physH = (int)Math.Round(bottomRightPhys.Y - topLeftPhys.Y);

            var snapshot = ScreenCaptureService.CaptureRegionBitmapSource(physX, physY, physW, physH);
            if (snapshot is null)
                return false;

            var source = PresentationSource.FromVisual(this);
            var fromDevice = source?.CompositionTarget?.TransformFromDevice ?? Matrix.Identity;
            var topLeftDip = fromDevice.Transform(new System.Windows.Point(physX, physY));
            var bottomRightDip = fromDevice.Transform(new System.Windows.Point(physX + physW, physY + physH));

            if (_transitionOverlay is null)
            {
                _transitionOverlayImage = new System.Windows.Controls.Image
                {
                    Stretch = Stretch.Fill,
                    SnapsToDevicePixels = true,
                    UseLayoutRounding = true
                };
                RenderOptions.SetBitmapScalingMode(_transitionOverlayImage, BitmapScalingMode.NearestNeighbor);

                _transitionOverlay = new Window
                {
                    WindowStyle = WindowStyle.None,
                    ResizeMode = ResizeMode.NoResize,
                    AllowsTransparency = true,
                    Background = Brushes.Transparent,
                    ShowInTaskbar = false,
                    ShowActivated = false,
                    Focusable = false,
                    IsHitTestVisible = false,
                    Owner = this,
                    Content = _transitionOverlayImage
                };
                _transitionOverlay.SourceInitialized += (s, _) =>
                {
                    if (s is Window w)
                    {
                        NativeMethods.ConfigureTransitionOverlay(new WindowInteropHelper(w).Handle);
                    }
                };
            }

            _transitionOverlay.BeginAnimation(OpacityProperty, null);
            _transitionOverlay.Left = topLeftDip.X;
            _transitionOverlay.Top = topLeftDip.Y;
            _transitionOverlay.Width = Math.Max(1, bottomRightDip.X - topLeftDip.X);
            _transitionOverlay.Height = Math.Max(1, bottomRightDip.Y - topLeftDip.Y);
            _transitionOverlayImage!.Source = snapshot;
            _transitionOverlay.Opacity = 1.0;

            if (!_transitionOverlay.IsVisible)
            {
                _transitionOverlay.Show();
            }

            // Ensure DWM has composited the opaque snapshot before touching either WebView2 underneath
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Render);
            await Task.Delay(16);
            return true;
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"ShowTransitionOverlaySnapshotAsync warning: {ex.Message}");
            return false;
        }
    }

    private async Task FadeOutAndHideTransitionOverlayAsync(int durationMs = 230)
    {
        if (_transitionOverlay is null || !_transitionOverlay.IsVisible)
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
            _transitionOverlay.BeginAnimation(OpacityProperty, anim);

            await Task.WhenAny(done.Task, Task.Delay(durationMs + 80));
        }
        catch { }
        finally
        {
            HideTransitionOverlayImmediate();
        }
    }

    private void HideTransitionOverlayImmediate()
    {
        if (_transitionOverlay is null) return;
        try
        {
            _transitionOverlay.BeginAnimation(OpacityProperty, null);
            _transitionOverlay.Opacity = 0;
            if (_transitionOverlay.IsVisible)
            {
                _transitionOverlay.Hide();
            }
            if (_transitionOverlayImage is not null)
            {
                _transitionOverlayImage.Source = null;
            }
        }
        catch { }
    }

    private void DisposeTransitionOverlay()
    {
        if (_transitionOverlay is null) return;
        try
        {
            _transitionOverlay.Close();
        }
        catch { }
        finally
        {
            _transitionOverlay = null;
            _transitionOverlayImage = null;
        }
    }

    private async Task SwitchContentViewAsync(
        ContentViewMode target,
        string? sessionIdToLoad = null,
        string? webSubMode = null,
        bool animatedFromPill = false)
    {
        if (_isSwitchingContentView)
            return;

        _isSwitchingContentView = true;
        bool overlayActive = false;
        try
        {
            _contentView = target;
            bool isAgent = target == ContentViewMode.Agent;
            if (isAgent)
            {
                CancelAndHideSplashOverlay();
            }

            if (!isAgent)
            {
                if (AgentWebView.Visibility == Visibility.Visible)
                {
                    if (!animatedFromPill && _agentUiReady)
                    {
                        PostToAgentUi(new { type = "sync_mode_switch", mode = "gemini", animate = true });
                    }
                    // Let the frosted thumb glide smoothly from Agent -> Gemini before cross-fade
                    await Task.Delay(145);
                }

                // Freeze current screen (with thumb already seated on Gemini) over WebViewContainer
                overlayActive = await ShowTransitionOverlaySnapshotAsync();

                // Reset departing AgentWebView's thumb back to "Agent" WHILE STILL VISIBLE behind the overlay
                // so Chromium commits a clean GPU texture before hiding (zero flash on next visit!)
                if (overlayActive && _agentUiReady && AgentWebView.Visibility == Visibility.Visible)
                {
                    await WaitForAgentSwitchAndPaintAsync("agent", 140);
                }

                // Keep exact zoom parity when returning from Agent -> Gemini Web
                try
                {
                    if (_agentWebViewInitialized)
                    {
                        double targetZoom = Math.Clamp(AgentWebView.ZoomFactor, 0.5, 3.0);
                        if (Math.Abs(GeminiWebView.ZoomFactor - targetZoom) >= 0.005)
                        {
                            _isRestoringZoom = true;
                            try { GeminiWebView.ZoomFactor = targetZoom; }
                            finally { _isRestoringZoom = false; }
                        }
                    }
                }
                catch { }

                GeminiWebView.Visibility = Visibility.Visible;
                AgentWebView.Visibility = Visibility.Collapsed;

                // Ensure arriving GeminiWebView has freshly composited with thumb on "Gemini"
                await WaitForGeminiSwitchAndPaintAsync("gemini", 140);
                if (overlayActive)
                {
                    await Task.Delay(12);
                    await FadeOutAndHideTransitionOverlayAsync(200);
                    overlayActive = false;
                }

                if (string.Equals(webSubMode, "task", StringComparison.OrdinalIgnoreCase))
                {
                    _ = _geminiBridge.EnsurePromptModeAsync(true);
                }
                else if (string.Equals(webSubMode, "chat", StringComparison.OrdinalIgnoreCase))
                {
                    _ = _geminiBridge.EnsurePromptModeAsync(false);
                }

                ShowStatusToast("Gemini");
                UpdateAgentIdleAutoStopState();
                return;
            }

            _agentAutoStoppedForIdle = false;
            UpdateAgentIdleAutoStopState();

            if (!string.IsNullOrWhiteSpace(sessionIdToLoad))
            {
                _pendingAgentSessionToLoad = sessionIdToLoad;
            }

            if (GeminiWebView.Visibility == Visibility.Visible)
            {
                if (!animatedFromPill && GeminiWebView.CoreWebView2 is not null)
                {
                    try
                    {
                        await GeminiWebView.CoreWebView2.ExecuteScriptAsync(
                            "window.__geminiDeskSetModeSwitch && window.__geminiDeskSetModeSwitch('agent', true);");
                    }
                    catch { }
                }

                // Pre-warm AgentWebView while the frosted thumb glides Gemini -> Agent
                Task glideDelay = Task.Delay(145);
                if (!_agentWebViewInitialized && _agentUiReadyTcs is null)
                {
                    _agentUiReadyTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                }
                await Task.WhenAll(glideDelay, EnsureAgentWebViewInitializedAsync());
            }
            else
            {
                if (!_agentWebViewInitialized && _agentUiReadyTcs is null)
                {
                    _agentUiReadyTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                }
                await EnsureAgentWebViewInitializedAsync();
            }

            // Freeze current screen (with thumb already seated on Agent) over WebViewContainer
            overlayActive = await ShowTransitionOverlaySnapshotAsync();

            // Reset departing GeminiWebView's thumb back to "Gemini" WHILE STILL VISIBLE behind the overlay
            // so Chromium commits a clean GPU texture before hiding (zero flash on next visit!)
            if (overlayActive && GeminiWebView.Visibility == Visibility.Visible)
            {
                await WaitForGeminiSwitchAndPaintAsync("gemini", 140);
            }

            // Keep exact zoom parity between Gemini Web and Agent UI
            try
            {
                double targetZoom = Math.Clamp(GeminiWebView.ZoomFactor, 0.5, 3.0);
                if (Math.Abs(AgentWebView.ZoomFactor - targetZoom) >= 0.005)
                {
                    AgentWebView.ZoomFactor = targetZoom;
                }
            }
            catch { }

            AgentWebView.Visibility = Visibility.Visible;
            GeminiWebView.Visibility = Visibility.Collapsed;

            // On very first visit, wait behind the opaque overlay until Agent HTML + fonts finish loading
            if (!_agentUiReady && _agentUiReadyTcs is not null)
            {
                await Task.WhenAny(_agentUiReadyTcs.Task, Task.Delay(1800));
            }

            if (_agentUiReady)
            {
                await WaitForAgentSwitchAndPaintAsync("agent", 160);
            }

            if (overlayActive)
            {
                await Task.Delay(12);
                await FadeOutAndHideTransitionOverlayAsync(200);
                overlayActive = false;
            }

            if (_agentUiReady)
            {
                PostToAgentUi(new { type = "focus_input" });

                if (!string.IsNullOrWhiteSpace(_pendingAgentSessionToLoad))
                {
                    string sid = _pendingAgentSessionToLoad;
                    _pendingAgentSessionToLoad = null;
                    _ = LoadSessionIntoAgentUiAsync(sid, AgyAgentService.ResolveDefaultWorkspace(_settings));
                }
                else if (string.IsNullOrWhiteSpace(_agentUiSessionId) && !_agyService.IsRunning)
                {
                    _ = ResumeOrBootstrapAgentUiAsync();
                }
            }

            ShowStatusToast("Agent mode");
        }
        finally
        {
            if (overlayActive)
            {
                HideTransitionOverlayImmediate();
            }
            _isSwitchingContentView = false;
        }
    }

    private async Task EnsureAgentWebViewInitializedAsync()
    {
        if (_agentWebViewInitialized)
            return;

        await _agentInitLock.WaitAsync();
        try
        {
            if (_agentWebViewInitialized)
                return;

            AgentWebView.DefaultBackgroundColor = _isLightTheme ? DrawingColor.White : DrawingColor.Black;

            var env = _sharedWebViewEnv;
            if (env is null)
            {
                var envOptions = new CoreWebView2EnvironmentOptions
                {
                    AreBrowserExtensionsEnabled = true,
                    AdditionalBrowserArguments = Environment.GetEnvironmentVariable("WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS")
                };
                env = await CoreWebView2Environment.CreateAsync(
                    browserExecutableFolder: null,
                    userDataFolder: AppPaths.WebView2UserDataFolder,
                    options: envOptions);
                _sharedWebViewEnv = env;
            }

            await AgentWebView.EnsureCoreWebView2Async(env);

            var core = AgentWebView.CoreWebView2;
            core.Settings.AreDefaultContextMenusEnabled = true;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.AreDevToolsEnabled = true;
            core.Settings.IsZoomControlEnabled = true;
            core.Settings.AreBrowserAcceleratorKeysEnabled = true;

            core.SetVirtualHostNameToFolderMapping(
                AgentVirtualHostName,
                AppPaths.AgentUiDirectory,
                CoreWebView2HostResourceAccessKind.Allow);

            core.WebMessageReceived += AgentWebView_WebMessageReceived;
            core.NewWindowRequested += AgentWebView_NewWindowRequested;
            core.ContextMenuRequested += AgentWebView_ContextMenuRequested;
            core.PermissionRequested += AgentWebView_PermissionRequested;
            core.ProcessFailed += AgentWebView_ProcessFailed;

            AgentWebView.ZoomFactorChanged += AgentWebView_ZoomFactorChanged;
            _isRestoringZoom = true;
            try
            {
                AgentWebView.ZoomFactor = Math.Clamp(_settings.ZoomFactor, 0.5, 3.0);
            }
            finally
            {
                _isRestoringZoom = false;
            }

            _agentWebViewInitialized = true;
            core.Navigate($"https://{AgentVirtualHostName}/index.html?theme={(_isLightTheme ? "light" : "dark")}");

            AppLogger.Info("AgentWebView initialized and navigated to Agent UI.");
        }
        catch (Exception ex)
        {
            AppLogger.Error("EnsureAgentWebViewInitializedAsync failed.", ex);
            ShowStatusToast("Failed to initialize Agent UI");
        }
        finally
        {
            _agentInitLock.Release();
        }
    }

    private void AgentWebView_ZoomFactorChanged(object? sender, EventArgs e)
    {
        if (_isRestoringZoom || !_agentWebViewInitialized)
            return;

        double current = Math.Clamp(AgentWebView.ZoomFactor, 0.5, 3.0);
        if (Math.Abs(current - _settings.ZoomFactor) >= 0.005)
        {
            _settings.ZoomFactor = current;
            _settings.Save();
        }
    }

    private void AgentWebView_PermissionRequested(object? sender, CoreWebView2PermissionRequestedEventArgs e)
    {
        if (Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri) &&
            uri.Host.Equals(AgentVirtualHostName, StringComparison.OrdinalIgnoreCase))
        {
            if (e.PermissionKind is CoreWebView2PermissionKind.ClipboardRead
                or CoreWebView2PermissionKind.Microphone)
            {
                e.State = CoreWebView2PermissionState.Allow;
                e.Handled = true;
                AppLogger.Info($"AgentWebView permission auto-allowed: {e.PermissionKind}");
            }
        }
    }

    private void AgentWebView_ProcessFailed(object? sender, CoreWebView2ProcessFailedEventArgs e)
    {
        AppLogger.Error($"AgentWebView process failed: Kind={e.ProcessFailedKind}, Reason={e.Reason}");
        if (e.ProcessFailedKind == CoreWebView2ProcessFailedKind.RenderProcessExited)
        {
            _agentUiReady = false;
            Dispatcher.BeginInvoke(() =>
            {
                try
                {
                    AgentWebView.CoreWebView2?.Reload();
                }
                catch (Exception ex)
                {
                    AppLogger.Error("Failed to reload AgentWebView after renderer crash.", ex);
                }
            });
        }
    }

    private void AgentWebView_NewWindowRequested(object? sender, CoreWebView2NewWindowRequestedEventArgs e)
    {
        try
        {
            if (Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri) &&
                (uri.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) ||
                 uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)) &&
                !uri.Host.Equals(AgentVirtualHostName, StringComparison.OrdinalIgnoreCase))
            {
                e.Handled = true;
                Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"AgentWebView_NewWindowRequested warning: {ex.Message}");
        }
    }

    private void AgentWebView_ContextMenuRequested(object? sender, CoreWebView2ContextMenuRequestedEventArgs e)
    {
        try
        {
            var core = AgentWebView.CoreWebView2;
            if (core is null) return;

            var env = core.Environment;
            var sep = env.CreateContextMenuItem(string.Empty, null, CoreWebView2ContextMenuItemKind.Separator);
            e.MenuItems.Add(sep);

            var dirSubmenu = env.CreateContextMenuItem("Page Direction", null, CoreWebView2ContextMenuItemKind.Submenu);

            var rtlItem = env.CreateContextMenuItem("RTL ←  (Alt+Shift+Left)", null, CoreWebView2ContextMenuItemKind.Command);
            rtlItem.CustomItemSelected += (_, _) => PostToAgentUi(new { type = "set_direction", mode = "rtl" });

            var ltrItem = env.CreateContextMenuItem("LTR →  (Alt+Shift+Right)", null, CoreWebView2ContextMenuItemKind.Command);
            ltrItem.CustomItemSelected += (_, _) => PostToAgentUi(new { type = "set_direction", mode = "ltr" });

            var resetItem = env.CreateContextMenuItem("Reset ↺  (Alt+Shift+Down)", null, CoreWebView2ContextMenuItemKind.Command);
            resetItem.CustomItemSelected += (_, _) => PostToAgentUi(new { type = "set_direction", mode = "off" });

            dirSubmenu.Children.Add(rtlItem);
            dirSubmenu.Children.Add(ltrItem);
            dirSubmenu.Children.Add(resetItem);
            e.MenuItems.Add(dirSubmenu);

            var newChatItem = env.CreateContextMenuItem("New Agent Chat  (Ctrl+N)", null, CoreWebView2ContextMenuItemKind.Command);
            newChatItem.CustomItemSelected += (_, _) => PostToAgentUi(new { type = "new_chat_command" });
            e.MenuItems.Add(newChatItem);

            var switchWebItem = env.CreateContextMenuItem("Switch to Gemini  (Ctrl+Shift+A)", null, CoreWebView2ContextMenuItemKind.Command);
            switchWebItem.CustomItemSelected += (_, _) => _ = SwitchContentViewAsync(ContentViewMode.Web);
            e.MenuItems.Add(switchWebItem);
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"AgentWebView_ContextMenuRequested warning: {ex.Message}");
        }
    }

    private async void AgentWebView_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        try
        {
            if (e.Key == Key.Escape && _mode == WindowMode.MiniChat)
            {
                e.Handled = true;
                HideToTray();
            }
            else if (e.Key == Key.A &&
                     (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) == (ModifierKeys.Control | ModifierKeys.Shift))
            {
                e.Handled = true;
                await SwitchContentViewAsync(ContentViewMode.Web);
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error("AgentWebView_PreviewKeyDown error.", ex);
        }
    }

    // =========================================================================
    // AGENT UI <-> C# BRIDGE
    // =========================================================================

    private void PostToAgentUi(object payload)
    {
        if (!_agentWebViewInitialized || AgentWebView.CoreWebView2 is null)
            return;

        try
        {
            string json = JsonSerializer.Serialize(payload);
            AgentWebView.CoreWebView2.PostWebMessageAsJson(json);
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"PostToAgentUi warning: {ex.Message}");
        }
    }

    private async void AgentWebView_WebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            using var doc = JsonDocument.Parse(e.WebMessageAsJson);
            var root = doc.RootElement;
            string type = root.TryGetProperty("type", out var tEl) ? (tEl.GetString() ?? string.Empty) : string.Empty;

            switch (type)
            {
                case "ui_ready":
                    _agentUiReady = true;
                    _agentUiReadyTcs?.TrySetResult(true);
                    PostToAgentUi(new { type = "set_theme", theme = _isLightTheme ? "light" : "dark" });
                    if (!string.IsNullOrWhiteSpace(_pendingAgentSessionToLoad))
                    {
                        string sid = _pendingAgentSessionToLoad;
                        _pendingAgentSessionToLoad = null;
                        await RefreshAgentSessionsListAsync();
                        await LoadSessionIntoAgentUiAsync(sid, AgyAgentService.ResolveDefaultWorkspace(_settings));
                    }
                    else
                    {
                        await ResumeOrBootstrapAgentUiAsync();
                    }
                    PostToAgentUi(new { type = "focus_input" });
                    FlushPendingPermissionsToAgentUi();
                    break;

                case "new_session":
                    _lastActiveAgentSessionId = null;
                    await CreateNewSessionForAgentUiAsync();
                    break;

                case "list_sessions":
                    await RefreshAgentSessionsListAsync();
                    break;

                case "load_session":
                {
                    string sid = root.TryGetProperty("sessionId", out var sidEl) ? (sidEl.GetString() ?? "") : "";
                    string cwd = root.TryGetProperty("cwd", out var cwdEl) ? (cwdEl.GetString() ?? "") : "";
                    if (!string.IsNullOrWhiteSpace(sid))
                    {
                        await LoadSessionIntoAgentUiAsync(sid, string.IsNullOrWhiteSpace(cwd) ? AgyAgentService.ResolveDefaultWorkspace(_settings) : cwd);
                    }
                    break;
                }

                case "fork_session":
                {
                    string sid = root.TryGetProperty("sessionId", out var sidEl) ? (sidEl.GetString() ?? "") : "";
                    string cwd = root.TryGetProperty("cwd", out var cwdEl) ? (cwdEl.GetString() ?? "") : "";
                    if (!string.IsNullOrWhiteSpace(sid))
                    {
                        await HandleAgentForkSessionAsync(sid, string.IsNullOrWhiteSpace(cwd) ? AgyAgentService.ResolveDefaultWorkspace(_settings) : cwd);
                    }
                    break;
                }

                case "delete_session":
                {
                    string sid = root.TryGetProperty("sessionId", out var sidEl) ? (sidEl.GetString() ?? "") : "";
                    if (!string.IsNullOrWhiteSpace(sid))
                    {
                        await HandleAgentDeleteSessionAsync(sid);
                    }
                    break;
                }

                case "pin_session":
                {
                    string sid = root.TryGetProperty("sessionId", out var sidEl) ? (sidEl.GetString() ?? "") : "";
                    if (!string.IsNullOrWhiteSpace(sid))
                    {
                        HandleAgentTogglePinSession(sid);
                    }
                    break;
                }

                case "rename_session":
                {
                    string sid = root.TryGetProperty("sessionId", out var sidEl) ? (sidEl.GetString() ?? "") : "";
                    string title = root.TryGetProperty("title", out var ttlEl) ? (ttlEl.GetString() ?? "") : "";
                    if (!string.IsNullOrWhiteSpace(sid))
                    {
                        HandleAgentRenameSession(sid, title);
                    }
                    break;
                }

                case "set_config":
                {
                    string configId = root.TryGetProperty("configId", out var cEl) ? (cEl.GetString() ?? "") : "";
                    string value = root.TryGetProperty("value", out var vEl) ? (vEl.GetString() ?? "") : "";
                    await HandleAgentSetConfigAsync(configId, value);
                    break;
                }

                case "send_prompt":
                {
                    string text = root.TryGetProperty("text", out var txtEl) ? (txtEl.GetString() ?? "") : "";
                    var attachments = ParseAttachmentsFromJson(root);
                    await HandleAgentUiSendPromptAsync(text, attachments);
                    break;
                }

                case "cancel_turn":
                    if (!string.IsNullOrWhiteSpace(_agentUiSessionId))
                    {
                        await _agyService.CancelSessionAsync(_agentUiSessionId);
                    }
                    break;

                case "permission_response":
                {
                    string reqKey = root.TryGetProperty("requestKey", out var rkEl) ? (rkEl.GetString() ?? "") : "";
                    string? optId = root.TryGetProperty("optionId", out var optEl) && optEl.ValueKind == JsonValueKind.String ? optEl.GetString() : null;
                    bool cancelled = root.TryGetProperty("cancelled", out var canEl) && canEl.ValueKind == JsonValueKind.True;
                    _activeAgentPermissionPrompts = Math.Max(0, _activeAgentPermissionPrompts - 1);
                    UpdateAgentIdleAutoStopState();
                    await _agyService.RespondToPermissionAsync(reqKey, optId, cancelled);
                    break;
                }

                case "pick_files":
                    HandleAgentPickFiles();
                    break;

                case "files_dropped":
                    HandleAgentFilesDropped(e.AdditionalObjects);
                    break;

                case "paste_clipboard_files":
                    HandleAgentPasteClipboardFiles();
                    break;

                case "capture_screen":
                    await HandleAgentCaptureScreenAsync();
                    break;

                case "start_voice_typing":
                    HandleAgentStartVoiceTyping();
                    break;

                case "search_workspace_files":
                {
                    string query = root.TryGetProperty("query", out var qEl) ? (qEl.GetString() ?? "") : "";
                    int reqId = root.TryGetProperty("requestId", out var rEl) && rEl.ValueKind == JsonValueKind.Number ? rEl.GetInt32() : 0;
                    await HandleSearchWorkspaceFilesAsync(query, reqId);
                    break;
                }

                case "pick_workspace":
                    await HandleAgentPickWorkspaceAsync();
                    break;

                case "select_workspace":
                {
                    string folder = root.TryGetProperty("workspaceDir", out var wEl) ? (wEl.GetString() ?? "") : "";
                    if (!string.IsNullOrWhiteSpace(folder) && Directory.Exists(folder))
                    {
                        await ApplyAgentWorkspaceChangeAsync(folder);
                    }
                    break;
                }

                case "open_workspace_folder":
                {
                    string folder = root.TryGetProperty("path", out var pEl) ? (pEl.GetString() ?? "") : "";
                    if (string.IsNullOrWhiteSpace(folder))
                        folder = AgyAgentService.ResolveDefaultWorkspace(_settings);
                    HandleOpenLocalPath(folder, revealInExplorer: false);
                    break;
                }

                case "open_path":
                {
                    string path = root.TryGetProperty("path", out var pEl) ? (pEl.GetString() ?? "") : "";
                    HandleOpenLocalPath(path, revealInExplorer: false);
                    break;
                }

                case "reveal_path":
                {
                    string path = root.TryGetProperty("path", out var pEl) ? (pEl.GetString() ?? "") : "";
                    HandleOpenLocalPath(path, revealInExplorer: true);
                    break;
                }

                case "export_markdown":
                {
                    string title = root.TryGetProperty("title", out var ttlEl) ? (ttlEl.GetString() ?? "agent-chat") : "agent-chat";
                    string content = root.TryGetProperty("content", out var cntEl) ? (cntEl.GetString() ?? "") : "";
                    HandleExportMarkdown(title, content);
                    break;
                }

                case "get_agent_status":
                    await HandleGetAgentStatusAsync();
                    break;

                case "start_engine":
                    _agentAutoStoppedForIdle = false;
                    await ResumeOrBootstrapAgentUiAsync();
                    break;

                case "restart_engine":
                    _agentAutoStoppedForIdle = false;
                    _activeAgentPermissionPrompts = 0;
                    if (!string.IsNullOrWhiteSpace(_agentUiSessionId))
                    {
                        _lastActiveAgentSessionId = _agentUiSessionId;
                        _lastActiveAgentCwd = _agyService.ActiveWorkspaceDir ?? AgyAgentService.ResolveDefaultWorkspace(_settings);
                    }
                    await _agyService.StopEngineAsync();
                    _agentUiSessionId = null;
                    await ResumeOrBootstrapAgentUiAsync();
                    ShowStatusToast("Agent engine restarted");
                    break;

                case "open_agy_login":
                    if (AgyAgentService.LaunchInteractiveLogin())
                    {
                        ShowStatusToast("Opened Antigravity sign-in terminal");
                    }
                    else
                    {
                        ShowStatusToast("Antigravity CLI (agy.exe) not found");
                    }
                    break;

                case "install_agy_cli":
                    if (AgyAgentService.LaunchInteractiveInstall())
                    {
                        ShowStatusToast("Opened Antigravity CLI installer terminal");
                    }
                    else
                    {
                        ShowStatusToast("Could not launch PowerShell installer");
                    }
                    break;

                case "stop_engine":
                    _agentAutoStoppedForIdle = false;
                    _activeAgentPermissionPrompts = 0;
                    if (!string.IsNullOrWhiteSpace(_agentUiSessionId))
                    {
                        _lastActiveAgentSessionId = _agentUiSessionId;
                        _lastActiveAgentCwd = _agyService.ActiveWorkspaceDir ?? AgyAgentService.ResolveDefaultWorkspace(_settings);
                    }
                    await _agyService.StopEngineAsync();
                    _agentUiSessionId = null;
                    UpdateAgentIdleAutoStopState();
                    ShowStatusToast("Agent engine stopped (RAM freed)");
                    break;

                case "shortcut_escape":
                    if (_mode == WindowMode.MiniChat)
                    {
                        HideToTray();
                    }
                    break;

                case "paint_ack":
                {
                    string token = root.TryGetProperty("token", out var tokEl) ? (tokEl.GetString() ?? string.Empty) : string.Empty;
                    ResolvePaintAck(token);
                    break;
                }

                case "switch_to_web":
                {
                    string? mode = root.TryGetProperty("mode", out var mEl) && mEl.ValueKind == JsonValueKind.String
                        ? mEl.GetString()
                        : null;
                    bool animated = root.TryGetProperty("animated", out var animEl) && animEl.ValueKind == JsonValueKind.True;
                    await SwitchContentViewAsync(ContentViewMode.Web, webSubMode: mode, animatedFromPill: animated);
                    break;
                }
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error("AgentWebView_WebMessageReceived error.", ex);
        }
    }

    private async Task ResumeOrBootstrapAgentUiAsync()
    {
        if (!string.IsNullOrWhiteSpace(_lastActiveAgentSessionId))
        {
            string sid = _lastActiveAgentSessionId;
            string cwd = !string.IsNullOrWhiteSpace(_lastActiveAgentCwd) && Directory.Exists(_lastActiveAgentCwd)
                ? _lastActiveAgentCwd
                : AgyAgentService.ResolveDefaultWorkspace(_settings);

            try
            {
                PostWorkspaceStateToUi(cwd);
                await _agyService.EnsureInitializedAsync();
                await RefreshAgentSessionsListAsync();
                var res = await _agyService.ResumeSessionAsync(sid, cwd);
                _agentUiSessionId = _agyService.ActiveSessionId ?? sid;
                _lastActiveAgentSessionId = _agentUiSessionId;
                _lastActiveAgentCwd = cwd;
                res = await ApplySavedAgentPreferencesAsync(_agentUiSessionId, res);
                SendSessionReadyToAgentUi(res, cwd);
                return;
            }
            catch (Exception ex)
            {
                AppLogger.Warn($"ResumeSessionAsync({sid}) failed, falling back to new session: {ex.Message}");
                _lastActiveAgentSessionId = null;
            }
        }

        await BootstrapAgentUiAsync();
    }

    private void PostWorkspaceStateToUi(string cwd)
    {
        _settings.RememberAgentWorkspace(cwd);
        PostToAgentUi(new
        {
            type = "workspace_changed",
            workspaceDir = cwd,
            recentWorkspaces = _settings.RecentAgentWorkspaces
        });
    }

    private async Task BootstrapAgentUiAsync()
    {
        try
        {
            string cwd = AgyAgentService.ResolveDefaultWorkspace(_settings);
            PostWorkspaceStateToUi(cwd);

            await _agyService.EnsureInitializedAsync();
            await RefreshAgentSessionsListAsync();
            await CreateNewSessionForAgentUiAsync();
        }
        catch (Exception ex)
        {
            AppLogger.Error("BootstrapAgentUiAsync failed.", ex);
            PostToAgentUi(new
            {
                type = "engine_state",
                isRunning = false,
                statusText = "Error",
                errorMessage = ex.Message
            });
        }
    }

    private async Task RefreshAgentSessionsListAsync()
    {
        try
        {
            var result = await _agyService.ListSessionsAsync();
            if (result.ValueKind == JsonValueKind.Object && result.TryGetProperty("sessions", out var sessionsEl))
            {
                PostToAgentUi(new
                {
                    type = "sessions_list",
                    sessions = sessionsEl,
                    pinnedIds = _settings.PinnedAgentSessions,
                    renamedTitles = _settings.RenamedAgentSessions,
                    recentWorkspaces = _settings.RecentAgentWorkspaces
                });
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"RefreshAgentSessionsListAsync warning: {ex.Message}");
        }
    }

    private void PostSessionMetadataToUi()
    {
        PostToAgentUi(new
        {
            type = "session_meta_updated",
            pinnedIds = _settings.PinnedAgentSessions,
            renamedTitles = _settings.RenamedAgentSessions,
            recentWorkspaces = _settings.RecentAgentWorkspaces
        });
    }

    private async Task CreateNewSessionForAgentUiAsync()
    {
        try
        {
            string cwd = AgyAgentService.ResolveDefaultWorkspace(_settings);
            var res = await _agyService.NewSessionAsync(cwd);
            _agentUiSessionId = _agyService.ActiveSessionId;
            _lastActiveAgentSessionId = _agentUiSessionId;
            _lastActiveAgentCwd = cwd;

            res = await ApplySavedAgentPreferencesAsync(_agentUiSessionId, res);
            SendSessionReadyToAgentUi(res, cwd);
        }
        catch (Exception ex)
        {
            AppLogger.Error("CreateNewSessionForAgentUiAsync failed.", ex);
            PostToAgentUi(new { type = "turn_completed", errorMessage = ex.Message });
        }
    }

    private async Task LoadSessionIntoAgentUiAsync(string sessionId, string cwd)
    {
        try
        {
            _agentUiSessionId = sessionId;
            var res = await _agyService.LoadSessionAsync(sessionId, cwd);
            _agentUiSessionId = _agyService.ActiveSessionId ?? sessionId;
            _lastActiveAgentSessionId = _agentUiSessionId;
            _lastActiveAgentCwd = cwd;
            SendSessionReadyToAgentUi(res, cwd);
        }
        catch (Exception ex)
        {
            AppLogger.Error($"LoadSessionIntoAgentUiAsync failed for {sessionId}.", ex);
            PostToAgentUi(new { type = "session_load_error", sessionId, errorMessage = $"Failed to load session: {ex.Message}" });
        }
    }

    private static bool ConfigHasAllowedValue(JsonElement sessionResult, string configId, string value)
    {
        if (sessionResult.ValueKind != JsonValueKind.Object ||
            !sessionResult.TryGetProperty("configOptions", out var cfgArr) ||
            cfgArr.ValueKind != JsonValueKind.Array)
        {
            return true;
        }

        foreach (var opt in cfgArr.EnumerateArray())
        {
            if (opt.TryGetProperty("id", out var idEl) &&
                string.Equals(idEl.GetString(), configId, StringComparison.OrdinalIgnoreCase))
            {
                if (!opt.TryGetProperty("options", out var optionsEl) || optionsEl.ValueKind != JsonValueKind.Array)
                    return false;

                foreach (var choice in optionsEl.EnumerateArray())
                {
                    if (choice.TryGetProperty("value", out var vEl) &&
                        string.Equals(vEl.GetString(), value, StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }
                return false;
            }
        }
        return false;
    }

    private async Task<JsonElement> ApplySavedAgentPreferencesAsync(string? sessionId, JsonElement sessionResult)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
            return sessionResult;

        JsonElement latest = sessionResult;

        try
        {
            if (!string.IsNullOrWhiteSpace(_settings.AgentModel) &&
                !string.Equals(_agyService.CurrentModelId, _settings.AgentModel, StringComparison.OrdinalIgnoreCase) &&
                ConfigHasAllowedValue(latest, "model", _settings.AgentModel))
            {
                var updated = await _agyService.SetConfigOptionAsync(sessionId, "model", _settings.AgentModel);
                if (updated.ValueKind == JsonValueKind.Object && updated.TryGetProperty("configOptions", out _))
                    latest = MergeConfigOptions(latest, updated);
            }

            if (!string.IsNullOrWhiteSpace(_settings.AgentThoughtLevel) &&
                !string.Equals(_agyService.CurrentThoughtLevel, _settings.AgentThoughtLevel, StringComparison.OrdinalIgnoreCase) &&
                ConfigHasAllowedValue(latest, "thought_level", _settings.AgentThoughtLevel))
            {
                var updated = await _agyService.SetConfigOptionAsync(sessionId, "thought_level", _settings.AgentThoughtLevel);
                if (updated.ValueKind == JsonValueKind.Object && updated.TryGetProperty("configOptions", out _))
                    latest = MergeConfigOptions(latest, updated);
            }

            if (!string.IsNullOrWhiteSpace(_settings.AgentMode) &&
                !string.Equals(_agyService.CurrentModeId, _settings.AgentMode, StringComparison.OrdinalIgnoreCase) &&
                ConfigHasAllowedValue(latest, "mode", _settings.AgentMode))
            {
                var updated = await _agyService.SetConfigOptionAsync(sessionId, "mode", _settings.AgentMode);
                if (updated.ValueKind == JsonValueKind.Object && updated.TryGetProperty("configOptions", out _))
                    latest = MergeConfigOptions(latest, updated);
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"ApplySavedAgentPreferencesAsync warning: {ex.Message}");
        }

        return latest;
    }

    private static JsonElement MergeConfigOptions(JsonElement sessionResult, JsonElement configResult)
    {
        try
        {
            var dict = new Dictionary<string, JsonElement>();
            if (sessionResult.ValueKind == JsonValueKind.Object)
            {
                foreach (var prop in sessionResult.EnumerateObject())
                    dict[prop.Name] = prop.Value;
            }
            if (configResult.ValueKind == JsonValueKind.Object && configResult.TryGetProperty("configOptions", out var cfg))
            {
                dict["configOptions"] = cfg;
            }
            using var doc = JsonDocument.Parse(JsonSerializer.Serialize(dict));
            return doc.RootElement.Clone();
        }
        catch
        {
            return sessionResult;
        }
    }

    private void SendSessionReadyToAgentUi(JsonElement res, string cwd)
    {
        string? tierName = null;
        if (res.ValueKind == JsonValueKind.Object &&
            res.TryGetProperty("_meta", out var metaEl) &&
            metaEl.TryGetProperty("antigravity", out var agyMeta) &&
            agyMeta.TryGetProperty("tier", out var tierEl) &&
            tierEl.TryGetProperty("name", out var tierNameEl))
        {
            tierName = tierNameEl.GetString();
        }

        object? configOptions = null;
        if (res.ValueKind == JsonValueKind.Object && res.TryGetProperty("configOptions", out var cfgEl))
        {
            configOptions = cfgEl;
        }

        PostToAgentUi(new
        {
            type = "session_ready",
            sessionId = _agentUiSessionId,
            workspaceDir = cwd,
            tierName = tierName ?? "Pro",
            configOptions
        });
    }

    private async Task HandleAgentSetConfigAsync(string configId, string value)
    {
        if (string.IsNullOrWhiteSpace(configId) || string.IsNullOrWhiteSpace(value))
            return;

        if (configId == "model") _settings.AgentModel = value;
        else if (configId == "thought_level") _settings.AgentThoughtLevel = value;
        else if (configId == "mode") _settings.AgentMode = value;
        _settings.Save();

        try
        {
            if (string.IsNullOrWhiteSpace(_agentUiSessionId))
            {
                await CreateNewSessionForAgentUiAsync();
            }

            if (!string.IsNullOrWhiteSpace(_agentUiSessionId))
            {
                var updated = await _agyService.SetConfigOptionAsync(_agentUiSessionId, configId, value);
                if (updated.ValueKind == JsonValueKind.Object &&
                    updated.TryGetProperty("configOptions", out var cfgEl))
                {
                    PostToAgentUi(new
                    {
                        type = "session_update",
                        sessionId = _agentUiSessionId,
                        update = new
                        {
                            sessionUpdate = "config_option_update",
                            configOptions = cfgEl
                        }
                    });
                }
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"HandleAgentSetConfigAsync({configId}={value}) warning: {ex.Message}");
        }
    }

    private async Task HandleAgentUiSendPromptAsync(string text, IReadOnlyList<AgentAttachmentPayload> attachments)
    {
        _agentUiTurnRunning = true;
        _agentAutoStoppedForIdle = false;
        UpdateAgentIdleAutoStopState();
        try
        {
            if (!_agyService.IsRunning || string.IsNullOrWhiteSpace(_agentUiSessionId))
            {
                await ResumeOrBootstrapAgentUiAsync();
            }

            if (string.IsNullOrWhiteSpace(_agentUiSessionId))
            {
                throw new InvalidOperationException("No active Agent session.");
            }

            _lastActiveAgentSessionId = _agentUiSessionId;
            await _agyService.SendPromptAsync(_agentUiSessionId, text, attachments);
            PostToAgentUi(new { type = "turn_completed" });
            await RefreshAgentSessionsListAsync();
        }
        catch (OperationCanceledException)
        {
            PostToAgentUi(new { type = "turn_completed" });
        }
        catch (Exception ex)
        {
            AppLogger.Error("HandleAgentUiSendPromptAsync failed.", ex);
            PostToAgentUi(new { type = "turn_completed", errorMessage = ex.Message });
        }
        finally
        {
            _agentUiTurnRunning = false;
            UpdateAgentIdleAutoStopState();
        }
    }

    private void HandleAgentPickFiles()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Attach files to Agent",
            Multiselect = true,
            Filter = "All Files|*.*|Images|*.png;*.jpg;*.jpeg;*.webp;*.gif;*.bmp"
        };

        if (dialog.ShowDialog(this) != true)
            return;

        PostPickedPathsToAgentUi(dialog.FileNames);
    }

    private void HandleAgentFilesDropped(IReadOnlyList<object>? additionalObjects)
    {
        if (additionalObjects is null || additionalObjects.Count == 0)
            return;

        var paths = new List<string>();
        foreach (object obj in additionalObjects)
        {
            if (obj is CoreWebView2File file && !string.IsNullOrWhiteSpace(file.Path) && File.Exists(file.Path))
            {
                paths.Add(file.Path);
            }
        }

        if (paths.Count > 0)
        {
            PostPickedPathsToAgentUi(paths);
        }
    }

    private void HandleAgentPasteClipboardFiles()
    {
        try
        {
            if (!Clipboard.ContainsFileDropList())
                return;

            var files = Clipboard.GetFileDropList();
            var paths = new List<string>();
            foreach (string? file in files)
            {
                if (!string.IsNullOrWhiteSpace(file) && File.Exists(file))
                {
                    paths.Add(file);
                }
            }

            if (paths.Count > 0)
            {
                PostPickedPathsToAgentUi(paths);
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"HandleAgentPasteClipboardFiles warning: {ex.Message}");
        }
    }

    private void PostPickedPathsToAgentUi(IEnumerable<string> filePaths)
    {
        var picked = new List<object>();
        foreach (string path in filePaths)
        {
            try
            {
                if (!File.Exists(path)) continue;
                string fileName = Path.GetFileName(path);
                string mime = AttachmentItem.GuessMimeType(Path.GetExtension(path));
                string? b64 = null;

                if (mime.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
                {
                    var fi = new FileInfo(path);
                    if (fi.Length <= 15 * 1024 * 1024)
                    {
                        b64 = Convert.ToBase64String(File.ReadAllBytes(path));
                    }
                }

                picked.Add(new
                {
                    fileName,
                    mimeType = mime,
                    base64Data = b64,
                    sourcePath = path
                });
            }
            catch (Exception ex)
            {
                AppLogger.Warn($"PostPickedPathsToAgentUi skipped '{path}': {ex.Message}");
            }
        }

        if (picked.Count > 0)
        {
            PostToAgentUi(new { type = "files_picked", files = picked });
        }
    }

    private async Task HandleAgentCaptureScreenAsync()
    {
        if (_isCapturingAgentScreen) return;
        _isCapturingAgentScreen = true;
        bool wasVisible = IsVisible;
        try
        {
            if (wasVisible)
            {
                Hide();
                await Task.Delay(130);
            }

            AttachmentItem item = await Task.Run(ScreenCaptureService.CaptureActiveMonitorAttachment);

            if (wasVisible && !_disposed)
            {
                Show();
                if (_hwnd != IntPtr.Zero)
                {
                    NativeMethods.ForceForegroundWindow(_hwnd);
                }
                Activate();
            }

            PostToAgentUi(new
            {
                type = "files_picked",
                files = new[]
                {
                    new
                    {
                        fileName = item.FileName,
                        mimeType = item.MimeType,
                        base64Data = Convert.ToBase64String(item.Data),
                        sourcePath = (string?)null
                    }
                }
            });
            ShowStatusToast("Screenshot attached");
        }
        catch (Exception ex)
        {
            AppLogger.Error("HandleAgentCaptureScreenAsync failed.", ex);
            if (wasVisible && !_disposed && !IsVisible)
            {
                Show();
                Activate();
            }
            ShowStatusToast("Screen capture failed");
        }
        finally
        {
            _isCapturingAgentScreen = false;
            UpdateAgentIdleAutoStopState();
        }
    }

    private void HandleAgentStartVoiceTyping()
    {
        try
        {
            if (_hwnd != IntPtr.Zero)
            {
                NativeMethods.ForceForegroundWindow(_hwnd);
            }
            Activate();
            AgentWebView.Focus();
            NativeMethods.SendWinHVoiceTypingShortcut();
            ShowStatusToast("Voice typing (Win+H)");
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"HandleAgentStartVoiceTyping warning: {ex.Message}");
        }
    }

    private async Task HandleSearchWorkspaceFilesAsync(string query, int requestId)
    {
        string cwd = _agyService.ActiveWorkspaceDir ?? AgyAgentService.ResolveDefaultWorkspace(_settings);
        var files = await Task.Run(() => AgyAgentService.SearchWorkspaceFiles(cwd, query, maxResults: 30));
        PostToAgentUi(new
        {
            type = "workspace_files_result",
            requestId,
            files
        });
    }

    private async Task HandleAgentPickWorkspaceAsync()
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Choose working folder for Agent",
            InitialDirectory = AgyAgentService.ResolveDefaultWorkspace(_settings)
        };

        if (dialog.ShowDialog(this) != true || string.IsNullOrWhiteSpace(dialog.FolderName))
            return;

        await ApplyAgentWorkspaceChangeAsync(dialog.FolderName);
    }

    private async Task ApplyAgentWorkspaceChangeAsync(string folder)
    {
        _settings.AgentWorkspaceDir = folder;
        _settings.RememberAgentWorkspace(folder);
        _settings.Save();

        PostWorkspaceStateToUi(folder);
        ShowStatusToast($"Workspace: {Path.GetFileName(folder.TrimEnd('\\', '/'))}");

        if (_agyService.IsRunning)
        {
            _lastActiveAgentSessionId = null;
            await CreateNewSessionForAgentUiAsync();
        }
    }

    private void HandleAgentTogglePinSession(string sessionId)
    {
        _settings.PinnedAgentSessions ??= new List<string>();
        int idx = _settings.PinnedAgentSessions.FindIndex(id => string.Equals(id, sessionId, StringComparison.OrdinalIgnoreCase));
        bool pinned;
        if (idx >= 0)
        {
            _settings.PinnedAgentSessions.RemoveAt(idx);
            pinned = false;
        }
        else
        {
            _settings.PinnedAgentSessions.Insert(0, sessionId);
            pinned = true;
        }

        _settings.Save();
        PostSessionMetadataToUi();
        ShowStatusToast(pinned ? "Chat pinned" : "Chat unpinned");
    }

    private void HandleAgentRenameSession(string sessionId, string newTitle)
    {
        _settings.RenamedAgentSessions ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string cleaned = newTitle.Trim();
        if (string.IsNullOrEmpty(cleaned))
        {
            _settings.RenamedAgentSessions.Remove(sessionId);
        }
        else
        {
            _settings.RenamedAgentSessions[sessionId] = cleaned;
        }

        _settings.Save();
        PostSessionMetadataToUi();
        ShowStatusToast("Chat renamed");
    }

    private async Task HandleAgentDeleteSessionAsync(string sessionId)
    {
        try
        {
            var (ok, output) = await AgyAgentService.DeleteConversationAsync(sessionId);
            if (!ok)
            {
                ShowStatusToast("Could not delete chat");
                AppLogger.Warn($"DeleteConversationAsync({sessionId}) failed: {output}");
                PostToAgentUi(new { type = "session_deleted", sessionId, success = false, errorMessage = output });
                return;
            }

            _settings.PinnedAgentSessions?.RemoveAll(id => string.Equals(id, sessionId, StringComparison.OrdinalIgnoreCase));
            _settings.RenamedAgentSessions?.Remove(sessionId);
            _settings.Save();

            bool wasActive = string.Equals(_agentUiSessionId, sessionId, StringComparison.OrdinalIgnoreCase) ||
                             string.Equals(_lastActiveAgentSessionId, sessionId, StringComparison.OrdinalIgnoreCase);
            if (wasActive)
            {
                _agentUiSessionId = null;
                _lastActiveAgentSessionId = null;
            }

            PostToAgentUi(new { type = "session_deleted", sessionId, success = true, wasActive });
            await RefreshAgentSessionsListAsync();
            if (wasActive)
            {
                await CreateNewSessionForAgentUiAsync();
            }
            ShowStatusToast("Chat deleted");
        }
        catch (Exception ex)
        {
            AppLogger.Error($"HandleAgentDeleteSessionAsync({sessionId}) failed.", ex);
            PostToAgentUi(new { type = "session_deleted", sessionId, success = false, errorMessage = ex.Message });
        }
    }

    private async Task HandleAgentForkSessionAsync(string sessionId, string cwd)
    {
        try
        {
            var res = await _agyService.ForkSessionAsync(sessionId, cwd);
            string? forkedId = _agyService.ActiveSessionId;
            await RefreshAgentSessionsListAsync();

            if (!string.IsNullOrWhiteSpace(forkedId))
            {
                await LoadSessionIntoAgentUiAsync(forkedId, cwd);
                ShowStatusToast("Conversation forked");
            }
            else
            {
                SendSessionReadyToAgentUi(res, cwd);
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error($"HandleAgentForkSessionAsync({sessionId}) failed.", ex);
            PostToAgentUi(new { type = "session_load_error", sessionId, errorMessage = $"Failed to fork conversation: {ex.Message}" });
        }
    }

    private void HandleOpenLocalPath(string rawPath, bool revealInExplorer)
    {
        if (string.IsNullOrWhiteSpace(rawPath))
            return;

        try
        {
            string target = rawPath.Trim();
            if (target.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
            {
                if (Uri.TryCreate(target, UriKind.Absolute, out var fileUri))
                {
                    target = fileUri.LocalPath;
                }
            }

            // Strip any #L12-L34 line anchor suffix if still present
            int hashIdx = target.IndexOf('#');
            if (hashIdx > 0)
            {
                target = target[..hashIdx];
            }

            // Normalize leading slash on Windows paths like /C:/Users/...
            if (target.Length >= 3 && target[0] == '/' && char.IsLetter(target[1]) && target[2] == ':')
            {
                target = target[1..];
            }
            target = target.Replace('/', '\\');

            if (!File.Exists(target) && !Directory.Exists(target))
            {
                string cwd = _agyService.ActiveWorkspaceDir ?? AgyAgentService.ResolveDefaultWorkspace(_settings);
                string combined = Path.GetFullPath(Path.Combine(cwd, target));
                if (File.Exists(combined) || Directory.Exists(combined))
                {
                    target = combined;
                }
                else
                {
                    ShowStatusToast("Path not found");
                    return;
                }
            }

            if (revealInExplorer && File.Exists(target))
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{target}\"") { UseShellExecute = true });
            }
            else
            {
                Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"HandleOpenLocalPath('{rawPath}') warning: {ex.Message}");
            ShowStatusToast("Could not open path");
        }
    }

    private void HandleExportMarkdown(string title, string content)
    {
        if (string.IsNullOrWhiteSpace(content))
            return;

        try
        {
            string safeName = string.Concat(title.Split(Path.GetInvalidFileNameChars())).Trim();
            if (string.IsNullOrWhiteSpace(safeName)) safeName = "agent-chat";
            if (safeName.Length > 60) safeName = safeName[..60].Trim();

            var dlg = new SaveFileDialog
            {
                Title = "Export Conversation as Markdown",
                Filter = "Markdown File (*.md)|*.md|Text File (*.txt)|*.txt",
                FileName = $"{safeName}.md",
                DefaultExt = ".md"
            };

            if (dlg.ShowDialog(this) == true)
            {
                File.WriteAllText(dlg.FileName, content, Encoding.UTF8);
                ShowStatusToast("Conversation exported");
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error("HandleExportMarkdown failed.", ex);
            ShowStatusToast("Export failed");
        }
    }

    private async Task HandleGetAgentStatusAsync()
    {
        try
        {
            var usageTask = AgyAgentService.GetAccountUsageAsync();
            var mcpTask = AgyAgentService.GetMcpServersAsync();
            await Task.WhenAll(usageTask, mcpTask);

            PostToAgentUi(new
            {
                type = "agent_status",
                agyFound = AgyAgentService.ResolveAgyExecutablePath() is not null,
                isRunning = _agyService.IsRunning,
                workspaceDir = _agyService.ActiveWorkspaceDir ?? AgyAgentService.ResolveDefaultWorkspace(_settings),
                usage = await usageTask,
                mcpServers = await mcpTask
            });
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"HandleGetAgentStatusAsync warning: {ex.Message}");
            PostToAgentUi(new
            {
                type = "agent_status",
                agyFound = AgyAgentService.ResolveAgyExecutablePath() is not null,
                isRunning = _agyService.IsRunning,
                workspaceDir = _agyService.ActiveWorkspaceDir ?? AgyAgentService.ResolveDefaultWorkspace(_settings),
                usage = (object?)null,
                mcpServers = Array.Empty<object>()
            });
        }
    }

    private static List<AgentAttachmentPayload> ParseAttachmentsFromJson(JsonElement root)
    {
        var list = new List<AgentAttachmentPayload>();
        if (!root.TryGetProperty("attachments", out var arr) || arr.ValueKind != JsonValueKind.Array)
            return list;

        foreach (var item in arr.EnumerateArray())
        {
            string fileName = item.TryGetProperty("fileName", out var fn) ? (fn.GetString() ?? "file") : "file";
            string mimeType = item.TryGetProperty("mimeType", out var mt) ? (mt.GetString() ?? "application/octet-stream") : "application/octet-stream";
            string? base64Data = item.TryGetProperty("base64Data", out var b64) && b64.ValueKind == JsonValueKind.String ? b64.GetString() : null;
            string? sourcePath = item.TryGetProperty("sourcePath", out var sp) && sp.ValueKind == JsonValueKind.String ? sp.GetString() : null;
            list.Add(new AgentAttachmentPayload(fileName, mimeType, base64Data, sourcePath));
        }
        return list;
    }

    // =========================================================================
    // LIVE AGY EVENT DISPATCH (Main Agent UI)
    // =========================================================================

    private void HandleAgySessionUpdateOnUiThread(AgySessionUpdateEvent ev)
    {
        // Forward to Main Agent UI when initialized and matching active session
        if (_agentWebViewInitialized && _agentUiReady &&
            (string.IsNullOrWhiteSpace(_agentUiSessionId) || string.Equals(ev.SessionId, _agentUiSessionId, StringComparison.OrdinalIgnoreCase)))
        {
            PostToAgentUi(new
            {
                type = "session_update",
                sessionId = ev.SessionId,
                update = ev.Update
            });
        }
    }

    private async void HandleAgyPermissionOnUiThread(AgyPermissionRequestEvent ev)
    {
        _activeAgentPermissionPrompts++;
        UpdateAgentIdleAutoStopState();

        // If permission arrived while user is in Web view or hidden, bring MainWindow into Agent mode
        // so the user immediately sees the interactive frosted Permission Card and can Allow/Deny safely.
        if (_mode == WindowMode.Hidden || _contentView != ContentViewMode.Agent || !_agentUiReady)
        {
            _pendingPermissionEvents.Add(ev);
            SwitchToFullMode(forceMaximize: false);
            await SwitchContentViewAsync(ContentViewMode.Agent, ev.SessionId);
            if (_agentUiReady)
            {
                FlushPendingPermissionsToAgentUi();
            }
            return;
        }

        PostToAgentUi(new
        {
            type = "permission_request",
            requestKey = ev.RequestKey,
            sessionId = ev.SessionId,
            @params = ev.Params
        });
    }

    private void FlushPendingPermissionsToAgentUi()
    {
        if (!_agentUiReady || _pendingPermissionEvents.Count == 0)
            return;

        var pending = _pendingPermissionEvents.ToArray();
        _pendingPermissionEvents.Clear();
        foreach (var ev in pending)
        {
            PostToAgentUi(new
            {
                type = "permission_request",
                requestKey = ev.RequestKey,
                sessionId = ev.SessionId,
                @params = ev.Params
            });
        }
    }
}
