using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using GeminiDesk.Services;
using Microsoft.Web.WebView2.Core;
using Microsoft.Win32;
using DrawingColor = System.Drawing.Color;

namespace GeminiDesk;

public partial class MainWindow
{
    private const string AgentVirtualHostName = "agent.geminidesk.local";

    private readonly SemaphoreSlim _agentInitLock = new(1, 1);
    private readonly List<AgyPermissionRequestEvent> _pendingPermissionEvents = new();
    private bool _agentWebViewInitialized;
    private bool _agentUiReady;
    private string? _pendingAgentSessionToLoad;
    private string? _agentUiSessionId;
    private string? _pillAgentSessionId;
    private bool _lastPillWasAgent;
    private bool _pillAgentRunning;
    private readonly StringBuilder _pillAgentMarkdown = new();
    private string? _pillAgentTitle;

    private void WireAgentService()
    {
        _agyService.EngineStateChanged += ev =>
        {
            Dispatcher.BeginInvoke(() =>
            {
                PostToAgentUi(new
                {
                    type = "engine_state",
                    isRunning = ev.IsRunning,
                    statusText = ev.StatusText,
                    errorMessage = ev.ErrorMessage
                });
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
                await SwitchContentViewAsync(ContentViewMode.Agent);
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"GeminiWebView_WebMessageReceived warning: {ex.Message}");
        }
    }

    private async Task SwitchContentViewAsync(ContentViewMode target, string? sessionIdToLoad = null, string? webSubMode = null)
    {
        _contentView = target;

        bool isAgent = target == ContentViewMode.Agent;
        if (!isAgent)
        {
            AgentWebView.Visibility = Visibility.Collapsed;
            GeminiWebView.Visibility = Visibility.Visible;

            if (string.Equals(webSubMode, "task", StringComparison.OrdinalIgnoreCase))
            {
                _ = _geminiBridge.EnsurePromptModeAsync(true);
            }
            else if (string.Equals(webSubMode, "chat", StringComparison.OrdinalIgnoreCase))
            {
                _ = _geminiBridge.EnsurePromptModeAsync(false);
            }

            ShowStatusToast("Gemini");
            return;
        }

        GeminiWebView.Visibility = Visibility.Collapsed;
        AgentWebView.Visibility = Visibility.Visible;

        if (!string.IsNullOrWhiteSpace(sessionIdToLoad))
        {
            _pendingAgentSessionToLoad = sessionIdToLoad;
        }

        await EnsureAgentWebViewInitializedAsync();

        if (_agentUiReady)
        {
            if (!string.IsNullOrWhiteSpace(_pendingAgentSessionToLoad))
            {
                string sid = _pendingAgentSessionToLoad;
                _pendingAgentSessionToLoad = null;
                await LoadSessionIntoAgentUiAsync(sid, AgyAgentService.ResolveDefaultWorkspace(_settings));
            }
            else if (string.IsNullOrWhiteSpace(_agentUiSessionId) || !_agyService.IsRunning)
            {
                await BootstrapAgentUiAsync();
            }

            PostToAgentUi(new { type = "focus_input" });
        }

        ShowStatusToast("Agent mode");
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

            AgentWebView.DefaultBackgroundColor = DrawingColor.Black;

            var env = _sharedWebViewEnv;
            if (env is null)
            {
                var envOptions = new CoreWebView2EnvironmentOptions
                {
                    AreBrowserExtensionsEnabled = true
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

            AgentWebView.ZoomFactor = Math.Clamp(_settings.ZoomFactor, 0.5, 3.0);

            _agentWebViewInitialized = true;
            core.Navigate($"https://{AgentVirtualHostName}/index.html");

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
                    if (!string.IsNullOrWhiteSpace(_pendingAgentSessionToLoad))
                    {
                        string sid = _pendingAgentSessionToLoad;
                        _pendingAgentSessionToLoad = null;
                        await RefreshAgentSessionsListAsync();
                        await LoadSessionIntoAgentUiAsync(sid, AgyAgentService.ResolveDefaultWorkspace(_settings));
                    }
                    else
                    {
                        await BootstrapAgentUiAsync();
                    }
                    PostToAgentUi(new { type = "focus_input" });
                    FlushPendingPermissionsToAgentUi();
                    break;

                case "new_session":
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
                    await _agyService.RespondToPermissionAsync(reqKey, optId, cancelled);
                    break;
                }

                case "pick_files":
                    HandleAgentPickFiles();
                    break;

                case "pick_workspace":
                    await HandleAgentPickWorkspaceAsync();
                    break;

                case "stop_engine":
                    _agyService.StopEngine();
                    _agentUiSessionId = null;
                    _pillAgentSessionId = null;
                    ShowStatusToast("Agent engine stopped (RAM freed)");
                    break;

                case "switch_to_web":
                {
                    string? mode = root.TryGetProperty("mode", out var mEl) && mEl.ValueKind == JsonValueKind.String
                        ? mEl.GetString()
                        : null;
                    await SwitchContentViewAsync(ContentViewMode.Web, webSubMode: mode);
                    break;
                }
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error("AgentWebView_WebMessageReceived error.", ex);
        }
    }

    private async Task BootstrapAgentUiAsync()
    {
        try
        {
            string cwd = AgyAgentService.ResolveDefaultWorkspace(_settings);
            PostToAgentUi(new { type = "workspace_changed", workspaceDir = cwd });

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
                    sessions = sessionsEl
                });
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"RefreshAgentSessionsListAsync warning: {ex.Message}");
        }
    }

    private async Task CreateNewSessionForAgentUiAsync()
    {
        try
        {
            string cwd = AgyAgentService.ResolveDefaultWorkspace(_settings);
            var res = await _agyService.NewSessionAsync(cwd);
            _agentUiSessionId = _agyService.ActiveSessionId;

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
            SendSessionReadyToAgentUi(res, cwd);
        }
        catch (Exception ex)
        {
            AppLogger.Error($"LoadSessionIntoAgentUiAsync failed for {sessionId}.", ex);
            PostToAgentUi(new { type = "turn_completed", errorMessage = $"Failed to load session: {ex.Message}" });
        }
    }

    private async Task<JsonElement> ApplySavedAgentPreferencesAsync(string? sessionId, JsonElement sessionResult)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
            return sessionResult;

        JsonElement latest = sessionResult;

        try
        {
            if (!string.IsNullOrWhiteSpace(_settings.AgentModel) &&
                !string.Equals(_agyService.CurrentModelId, _settings.AgentModel, StringComparison.OrdinalIgnoreCase))
            {
                var updated = await _agyService.SetConfigOptionAsync(sessionId, "model", _settings.AgentModel);
                if (updated.ValueKind == JsonValueKind.Object && updated.TryGetProperty("configOptions", out _))
                    latest = MergeConfigOptions(latest, updated);
            }

            if (!string.IsNullOrWhiteSpace(_settings.AgentThoughtLevel) &&
                !string.Equals(_agyService.CurrentThoughtLevel, _settings.AgentThoughtLevel, StringComparison.OrdinalIgnoreCase))
            {
                var updated = await _agyService.SetConfigOptionAsync(sessionId, "thought_level", _settings.AgentThoughtLevel);
                if (updated.ValueKind == JsonValueKind.Object && updated.TryGetProperty("configOptions", out _))
                    latest = MergeConfigOptions(latest, updated);
            }

            if (!string.IsNullOrWhiteSpace(_settings.AgentMode) &&
                !string.Equals(_agyService.CurrentModeId, _settings.AgentMode, StringComparison.OrdinalIgnoreCase))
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
                await _agyService.SetConfigOptionAsync(_agentUiSessionId, configId, value);
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"HandleAgentSetConfigAsync({configId}={value}) warning: {ex.Message}");
        }
    }

    private async Task HandleAgentUiSendPromptAsync(string text, IReadOnlyList<AgentAttachmentPayload> attachments)
    {
        try
        {
            if (!_agyService.IsRunning || string.IsNullOrWhiteSpace(_agentUiSessionId))
            {
                await BootstrapAgentUiAsync();
            }

            if (string.IsNullOrWhiteSpace(_agentUiSessionId))
            {
                throw new InvalidOperationException("No active Agent session.");
            }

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

        var picked = new List<object>();
        foreach (string path in dialog.FileNames)
        {
            try
            {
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
                AppLogger.Warn($"HandleAgentPickFiles skipped '{path}': {ex.Message}");
            }
        }

        if (picked.Count > 0)
        {
            PostToAgentUi(new { type = "files_picked", files = picked });
        }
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

        _settings.AgentWorkspaceDir = dialog.FolderName;
        _settings.Save();

        PostToAgentUi(new { type = "workspace_changed", workspaceDir = dialog.FolderName });
        ShowStatusToast($"Workspace: {Path.GetFileName(dialog.FolderName)}");

        if (_agyService.IsRunning)
        {
            await CreateNewSessionForAgentUiAsync();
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
    // LIVE AGY EVENT DISPATCH (Main Agent UI + Floating Pill Agent Mode)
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

        // Stream into Floating Pill if Pill Agent turn is running for this session
        if (_pillAgentRunning && string.Equals(ev.SessionId, _pillAgentSessionId, StringComparison.OrdinalIgnoreCase))
        {
            switch (ev.UpdateType)
            {
                case "session_info_update":
                    if (ev.Update.TryGetProperty("title", out var tEl) && tEl.ValueKind == JsonValueKind.String)
                    {
                        _pillAgentTitle = tEl.GetString();
                    }
                    break;

                case "agent_thought_chunk":
                    _pillWindow.UpdateStreamingStatus("Agent is thinking...");
                    break;

                case "tool_call":
                case "tool_call_update":
                {
                    string toolLabel = ev.Update.TryGetProperty("title", out var tl) && tl.ValueKind == JsonValueKind.String
                        ? tl.GetString()!
                        : (ev.Update.TryGetProperty("name", out var nm) && nm.ValueKind == JsonValueKind.String ? nm.GetString()! : "tool");
                    string status = ev.Update.TryGetProperty("status", out var st) && st.ValueKind == JsonValueKind.String
                        ? st.GetString()!
                        : "in_progress";
                    string msg = status == "completed" ? $"Finished: {toolLabel}" : $"Running: {toolLabel}...";
                    _pillWindow.UpdateStreamingStatus(msg);
                    break;
                }

                case "agent_message_chunk":
                    if (ev.Update.TryGetProperty("content", out var contentEl) &&
                        contentEl.ValueKind == JsonValueKind.Object &&
                        contentEl.TryGetProperty("text", out var txtEl) &&
                        txtEl.ValueKind == JsonValueKind.String)
                    {
                        _pillAgentMarkdown.Append(txtEl.GetString());
                        _pillWindow.UpdateStreamingResponse(new GeminiResponseUpdate(
                            Markdown: _pillAgentMarkdown.ToString(),
                            IsThinking: false,
                            IsStreaming: true,
                            IsComplete: false,
                            ErrorMessage: null,
                            ConversationTitle: _pillAgentTitle));
                    }
                    break;
            }
        }
    }

    private async void HandleAgyPermissionOnUiThread(AgyPermissionRequestEvent ev)
    {
        // If permission arrived while user is in Pill Agent mode or Web view, open MainWindow in Agent mode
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

    // =========================================================================
    // FLOATING PILL AGENT MODE RUNNER
    // =========================================================================

    private async Task HandlePillAgentPromptAsync(PillSubmissionRequest request)
    {
        if (_pillAgentRunning) return;
        _pillAgentRunning = true;
        _lastPillWasAgent = true;
        _pillAgentMarkdown.Clear();

        try
        {
            _pillWindow.UpdateStreamingStatus("Starting Agent...");
            await _agyService.EnsureInitializedAsync();

            if (request.StartNewChat || string.IsNullOrWhiteSpace(_pillAgentSessionId))
            {
                string cwd = AgyAgentService.ResolveDefaultWorkspace(_settings);
                var sessionRes = await _agyService.NewSessionAsync(cwd);
                _pillAgentSessionId = _agyService.ActiveSessionId;
                _pillAgentTitle = null;
                await ApplySavedAgentPreferencesAsync(_pillAgentSessionId, sessionRes);
            }

            if (string.IsNullOrWhiteSpace(_pillAgentSessionId))
            {
                throw new InvalidOperationException("Failed to create Agent session.");
            }

            var payloads = request.Attachments.Select(a => new AgentAttachmentPayload(
                a.FileName,
                a.MimeType,
                a.IsImage && a.Data.Length > 0 ? Convert.ToBase64String(a.Data) : null,
                a.SourcePath)).ToList();

            await _agyService.SendPromptAsync(_pillAgentSessionId, request.Prompt, payloads);

            _pillWindow.UpdateStreamingResponse(new GeminiResponseUpdate(
                Markdown: _pillAgentMarkdown.ToString(),
                IsThinking: false,
                IsStreaming: false,
                IsComplete: true,
                ErrorMessage: null,
                ConversationTitle: _pillAgentTitle));
        }
        catch (OperationCanceledException)
        {
            _pillWindow.UpdateStreamingResponse(new GeminiResponseUpdate(
                _pillAgentMarkdown.ToString(), false, false, true));
        }
        catch (Exception ex)
        {
            AppLogger.Error("HandlePillAgentPromptAsync failed.", ex);
            _pillWindow.UpdateStreamingResponse(new GeminiResponseUpdate(
                _pillAgentMarkdown.ToString(), false, false, true, $"Agent error: {ex.Message}"));
        }
        finally
        {
            _pillAgentRunning = false;
        }
    }

    private async Task CancelPillAgentTurnAsync()
    {
        if (!string.IsNullOrWhiteSpace(_pillAgentSessionId))
        {
            await _agyService.CancelSessionAsync(_pillAgentSessionId);
        }
    }

    private void ResetPillAgentSession()
    {
        _pillAgentSessionId = null;
        _pillAgentTitle = null;
        _pillAgentMarkdown.Clear();
    }
}
