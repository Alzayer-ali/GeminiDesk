using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace GeminiDesk.Services;

public sealed record AgentAttachmentPayload(
    string FileName,
    string MimeType,
    string? Base64Data,
    string? SourcePath);

public sealed record AgySessionUpdateEvent(
    string SessionId,
    string UpdateType,
    JsonElement Update);

public sealed record AgyPermissionRequestEvent(
    string RequestKey,
    JsonElement RawRequestId,
    string SessionId,
    JsonElement Params);

public sealed record AgyEngineStateEvent(
    bool IsRunning,
    string StatusText,
    string? ErrorMessage = null);

/// <summary>
/// On-demand ACP (Agent Client Protocol) stdio client for locally installed Antigravity CLI (agy.EXE).
/// Runs completely lazily: agy.EXE is only started when the user enters Agent mode or sends a Pill Agent prompt.
/// </summary>
public sealed class AgyAgentService : IDisposable
{
    private readonly SemaphoreSlim _lifecycleLock = new(1, 1);
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly ConcurrentDictionary<string, TaskCompletionSource<JsonElement>> _pendingRequests = new();
    private readonly ConcurrentDictionary<string, JsonElement> _pendingPermissions = new();

    private Process? _process;
    private StreamWriter? _stdin;
    private CancellationTokenSource? _readerCts;
    private long _nextRequestId;
    private bool _initialized;
    private bool _disposed;

    public bool IsRunning => _process is { HasExited: false } && _initialized;
    public string? ActiveSessionId { get; set; }
    public string? CurrentModelId { get; set; }
    public string? CurrentThoughtLevel { get; set; }
    public string? CurrentModeId { get; set; }
    public string? ActiveWorkspaceDir { get; set; }

    public event Action<AgySessionUpdateEvent>? SessionUpdateReceived;
    public event Action<AgyPermissionRequestEvent>? PermissionRequested;
    public event Action<AgyEngineStateEvent>? EngineStateChanged;

    public static string? ResolveAgyExecutablePath()
    {
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string[] candidates =
        [
            Path.Combine(localAppData, "agy", "bin", "agy.EXE"),
            Path.Combine(localAppData, "agy", "bin", "agy.exe"),
            Path.Combine(localAppData, "Programs", "agy", "bin", "agy.exe")
        ];

        foreach (string path in candidates)
        {
            if (File.Exists(path))
                return path;
        }

        string? pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrWhiteSpace(pathEnv))
        {
            foreach (string dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                try
                {
                    foreach (string exeName in new[] { "agy.EXE", "agy.exe" })
                    {
                        string full = Path.Combine(dir, exeName);
                        if (File.Exists(full))
                            return full;
                    }
                }
                catch
                {
                    // Ignore malformed PATH entries.
                }
            }
        }

        return null;
    }

    public static string ResolveDefaultWorkspace(AppSettings settings)
    {
        if (!string.IsNullOrWhiteSpace(settings.AgentWorkspaceDir) && Directory.Exists(settings.AgentWorkspaceDir))
            return settings.AgentWorkspaceDir;

        string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return Directory.Exists(userProfile) ? userProfile : Environment.CurrentDirectory;
    }

    public async Task EnsureInitializedAsync(CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (IsRunning)
            return;

        await _lifecycleLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (IsRunning)
                return;

            StopProcessInternal();

            string? agyPath = ResolveAgyExecutablePath();
            if (string.IsNullOrWhiteSpace(agyPath))
            {
                const string err = "Antigravity CLI (agy.EXE) was not found. Install Antigravity CLI to use Agent mode.";
                EngineStateChanged?.Invoke(new AgyEngineStateEvent(false, "Unavailable", err));
                throw new FileNotFoundException(err);
            }

            EngineStateChanged?.Invoke(new AgyEngineStateEvent(false, "Starting Agent engine..."));
            AppLogger.Info($"Starting AGY ACP engine: \"{agyPath}\" acp --stdio");

            var psi = new ProcessStartInfo
            {
                FileName = agyPath,
                Arguments = "acp --stdio",
                WorkingDirectory = Directory.Exists(ActiveWorkspaceDir)
                    ? ActiveWorkspaceDir
                    : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardInputEncoding = new UTF8Encoding(false),
                StandardOutputEncoding = new UTF8Encoding(false),
                StandardErrorEncoding = new UTF8Encoding(false)
            };

            var proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
            if (!proc.Start())
            {
                throw new InvalidOperationException("Failed to start agy.EXE process.");
            }

            _process = proc;
            _stdin = proc.StandardInput;
            _stdin.AutoFlush = true;

            var readerCts = new CancellationTokenSource();
            _readerCts = readerCts;

            proc.Exited += (_, _) => OnProcessExited(proc);

            _ = Task.Run(() => ReadStdoutLoopAsync(proc, readerCts.Token));
            _ = Task.Run(() => ReadStderrLoopAsync(proc, readerCts.Token));

            var initParams = new
            {
                protocolVersion = 1,
                clientCapabilities = new
                {
                    fs = new { readTextFile = false, writeTextFile = false },
                    terminal = false
                },
                clientInfo = new
                {
                    name = "GeminiDesk",
                    version = "1.0.0"
                }
            };

            using var initTimeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            initTimeoutCts.CancelAfter(TimeSpan.FromSeconds(20));

            await SendRequestInternalAsync("initialize", initParams, initTimeoutCts.Token).ConfigureAwait(false);
            _initialized = true;

            AppLogger.Info($"AGY ACP engine initialized (PID={proc.Id}).");
            EngineStateChanged?.Invoke(new AgyEngineStateEvent(true, "Connected"));
        }
        catch (Exception ex)
        {
            AppLogger.Error("Failed to initialize AGY ACP engine.", ex);
            StopProcessInternal();
            EngineStateChanged?.Invoke(new AgyEngineStateEvent(false, "Error", ex.Message));
            throw;
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    public async Task<JsonElement> ListSessionsAsync(CancellationToken ct = default)
    {
        await EnsureInitializedAsync(ct).ConfigureAwait(false);
        return await SendRequestInternalAsync("session/list", new { }, ct).ConfigureAwait(false);
    }

    public async Task<JsonElement> NewSessionAsync(string cwd, CancellationToken ct = default)
    {
        await EnsureInitializedAsync(ct).ConfigureAwait(false);
        string safeCwd = Directory.Exists(cwd) ? cwd : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        ActiveWorkspaceDir = safeCwd;

        var result = await SendRequestInternalAsync("session/new", new
        {
            cwd = safeCwd,
            mcpServers = Array.Empty<object>()
        }, ct).ConfigureAwait(false);

        UpdateLocalStateFromSessionResult(result);
        return result;
    }

    public async Task<JsonElement> LoadSessionAsync(string sessionId, string cwd, CancellationToken ct = default)
    {
        await EnsureInitializedAsync(ct).ConfigureAwait(false);
        string safeCwd = Directory.Exists(cwd) ? cwd : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        ActiveWorkspaceDir = safeCwd;

        var result = await SendRequestInternalAsync("session/load", new
        {
            sessionId,
            cwd = safeCwd,
            mcpServers = Array.Empty<object>()
        }, ct).ConfigureAwait(false);

        UpdateLocalStateFromSessionResult(result);
        return result;
    }

    public async Task<JsonElement> SetConfigOptionAsync(string sessionId, string configId, string value, CancellationToken ct = default)
    {
        await EnsureInitializedAsync(ct).ConfigureAwait(false);
        var result = await SendRequestInternalAsync("session/set_config_option", new
        {
            sessionId,
            configId,
            value
        }, ct).ConfigureAwait(false);

        if (configId == "model") CurrentModelId = value;
        else if (configId == "thought_level") CurrentThoughtLevel = value;
        else if (configId == "mode") CurrentModeId = value;

        return result;
    }

    public async Task<JsonElement> SendPromptAsync(
        string sessionId,
        string text,
        IReadOnlyList<AgentAttachmentPayload>? attachments = null,
        CancellationToken ct = default)
    {
        await EnsureInitializedAsync(ct).ConfigureAwait(false);

        var promptBlocks = new List<object>();
        var extraFileRefs = new List<string>();

        if (attachments is { Count: > 0 })
        {
            foreach (var att in attachments)
            {
                if (!string.IsNullOrWhiteSpace(att.MimeType) &&
                    att.MimeType.StartsWith("image/", StringComparison.OrdinalIgnoreCase) &&
                    !string.IsNullOrWhiteSpace(att.Base64Data))
                {
                    promptBlocks.Add(new
                    {
                        type = "image",
                        mimeType = att.MimeType,
                        data = att.Base64Data
                    });
                }
                else if (!string.IsNullOrWhiteSpace(att.SourcePath))
                {
                    extraFileRefs.Add($"[Attached file: {att.SourcePath}]");
                }
                else if (!string.IsNullOrWhiteSpace(att.FileName))
                {
                    extraFileRefs.Add($"[Attached file: {att.FileName}]");
                }
            }
        }

        string combinedText = text?.Trim() ?? string.Empty;
        if (extraFileRefs.Count > 0)
        {
            string refsBlock = string.Join("\n", extraFileRefs);
            combinedText = string.IsNullOrWhiteSpace(combinedText)
                ? refsBlock
                : $"{combinedText}\n\n{refsBlock}";
        }

        if (!string.IsNullOrWhiteSpace(combinedText))
        {
            promptBlocks.Insert(0, new
            {
                type = "text",
                text = combinedText
            });
        }

        if (promptBlocks.Count == 0)
        {
            throw new ArgumentException("Prompt text or attachment is required.", nameof(text));
        }

        return await SendRequestInternalAsync("session/prompt", new
        {
            sessionId,
            prompt = promptBlocks
        }, ct).ConfigureAwait(false);
    }

    public async Task CancelSessionAsync(string sessionId)
    {
        if (!IsRunning || string.IsNullOrWhiteSpace(sessionId))
            return;

        try
        {
            var notification = new
            {
                jsonrpc = "2.0",
                method = "session/cancel",
                @params = new { sessionId }
            };
            await WriteLineAsync(JsonSerializer.Serialize(notification), CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"CancelSessionAsync warning: {ex.Message}");
        }
    }

    public async Task RespondToPermissionAsync(string requestKey, string? optionId, bool cancelled)
    {
        if (!_pendingPermissions.TryRemove(requestKey, out JsonElement rawId))
        {
            AppLogger.Warn($"RespondToPermissionAsync: unknown or already-answered requestKey={requestKey}");
            return;
        }

        if (!IsRunning)
            return;

        try
        {
            var responseObj = new JsonObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = JsonNode.Parse(rawId.GetRawText())
            };

            JsonObject outcomeObj = cancelled || string.IsNullOrWhiteSpace(optionId)
                ? new JsonObject { ["outcome"] = "cancelled" }
                : new JsonObject { ["outcome"] = "selected", ["optionId"] = optionId };

            responseObj["result"] = new JsonObject
            {
                ["outcome"] = outcomeObj
            };

            await WriteLineAsync(responseObj.ToJsonString(), CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            AppLogger.Error($"RespondToPermissionAsync failed for {requestKey}.", ex);
        }
    }

    public void StopEngine()
    {
        _lifecycleLock.Wait();
        try
        {
            StopProcessInternal();
            EngineStateChanged?.Invoke(new AgyEngineStateEvent(false, "Stopped"));
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    private void UpdateLocalStateFromSessionResult(JsonElement result)
    {
        if (result.TryGetProperty("sessionId", out var sidProp) && sidProp.ValueKind == JsonValueKind.String)
        {
            ActiveSessionId = sidProp.GetString();
        }

        if (result.TryGetProperty("configOptions", out var cfgArr) && cfgArr.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in cfgArr.EnumerateArray())
            {
                string? id = item.TryGetProperty("id", out var idEl) ? idEl.GetString() : null;
                string? val = item.TryGetProperty("currentValue", out var valEl) ? valEl.GetString() : null;
                if (id == "model" && !string.IsNullOrWhiteSpace(val)) CurrentModelId = val;
                else if (id == "thought_level" && !string.IsNullOrWhiteSpace(val)) CurrentThoughtLevel = val;
                else if (id == "mode" && !string.IsNullOrWhiteSpace(val)) CurrentModeId = val;
            }
        }
    }

    private async Task<JsonElement> SendRequestInternalAsync(string method, object @params, CancellationToken ct)
    {
        if (_process is null || _process.HasExited || _stdin is null)
            throw new InvalidOperationException("AGY ACP process is not running.");

        long id = Interlocked.Increment(ref _nextRequestId);
        string idKey = id.ToString();

        var tcs = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pendingRequests[idKey] = tcs;

        using var reg = ct.Register(() =>
        {
            if (_pendingRequests.TryRemove(idKey, out var pending))
            {
                pending.TrySetCanceled(ct);
            }
        });

        try
        {
            var req = new
            {
                jsonrpc = "2.0",
                id,
                method,
                @params
            };
            string json = JsonSerializer.Serialize(req);
            await WriteLineAsync(json, ct).ConfigureAwait(false);
        }
        catch
        {
            _pendingRequests.TryRemove(idKey, out _);
            throw;
        }

        return await tcs.Task.ConfigureAwait(false);
    }

    private async Task WriteLineAsync(string jsonLine, CancellationToken ct)
    {
        await _writeLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_stdin is null || _process is null || _process.HasExited)
                throw new InvalidOperationException("AGY ACP stdin is closed.");

            await _stdin.WriteLineAsync(jsonLine.AsMemory(), ct).ConfigureAwait(false);
            await _stdin.FlushAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private async Task ReadStdoutLoopAsync(Process proc, CancellationToken ct)
    {
        try
        {
            var reader = proc.StandardOutput;
            while (!ct.IsCancellationRequested)
            {
                string? line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
                if (line is null)
                    break;

                if (string.IsNullOrWhiteSpace(line))
                    continue;

                ProcessIncomingLine(line);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            if (!_disposed)
            {
                AppLogger.Warn($"AGY stdout reader stopped: {ex.Message}");
            }
        }
    }

    private async Task ReadStderrLoopAsync(Process proc, CancellationToken ct)
    {
        try
        {
            var reader = proc.StandardError;
            while (!ct.IsCancellationRequested)
            {
                string? line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
                if (line is null)
                    break;

                if (!string.IsNullOrWhiteSpace(line))
                {
                    AppLogger.Info($"[agy stderr] {line}");
                }
            }
        }
        catch
        {
            // Ignore shutdown stream exceptions.
        }
    }

    private void ProcessIncomingLine(string line)
    {
        try
        {
            using var doc = JsonDocument.Parse(line);
            JsonElement root = doc.RootElement;

            bool hasId = root.TryGetProperty("id", out JsonElement idEl) && idEl.ValueKind != JsonValueKind.Null;
            bool hasMethod = root.TryGetProperty("method", out JsonElement methodEl) && methodEl.ValueKind == JsonValueKind.String;

            if (hasId && !hasMethod)
            {
                // JSON-RPC response to one of our outgoing requests
                string idKey = idEl.ValueKind == JsonValueKind.String ? (idEl.GetString() ?? "") : idEl.GetRawText();
                if (_pendingRequests.TryRemove(idKey, out var tcs))
                {
                    if (root.TryGetProperty("error", out JsonElement errEl) && errEl.ValueKind != JsonValueKind.Null)
                    {
                        string msg = errEl.TryGetProperty("message", out var msgEl) ? (msgEl.GetString() ?? "ACP error") : errEl.GetRawText();
                        tcs.TrySetException(new InvalidOperationException(msg));
                    }
                    else if (root.TryGetProperty("result", out JsonElement resEl))
                    {
                        tcs.TrySetResult(resEl.Clone());
                    }
                    else
                    {
                        tcs.TrySetResult(default);
                    }
                }
                return;
            }

            if (hasMethod)
            {
                string method = methodEl.GetString() ?? string.Empty;
                root.TryGetProperty("params", out JsonElement paramsEl);

                if (hasId && method == "session/request_permission")
                {
                    string reqKey = Guid.NewGuid().ToString("N");
                    JsonElement clonedId = idEl.Clone();
                    _pendingPermissions[reqKey] = clonedId;

                    string sid = paramsEl.ValueKind == JsonValueKind.Object &&
                                 paramsEl.TryGetProperty("sessionId", out var sidEl)
                        ? (sidEl.GetString() ?? ActiveSessionId ?? string.Empty)
                        : (ActiveSessionId ?? string.Empty);

                    PermissionRequested?.Invoke(new AgyPermissionRequestEvent(
                        reqKey,
                        clonedId,
                        sid,
                        paramsEl.ValueKind != JsonValueKind.Undefined ? paramsEl.Clone() : default));
                    return;
                }

                if (method == "session/update" && paramsEl.ValueKind == JsonValueKind.Object)
                {
                    string sid = paramsEl.TryGetProperty("sessionId", out var sidEl)
                        ? (sidEl.GetString() ?? string.Empty)
                        : string.Empty;

                    if (paramsEl.TryGetProperty("update", out JsonElement updEl) && updEl.ValueKind == JsonValueKind.Object)
                    {
                        string updateType = updEl.TryGetProperty("sessionUpdate", out var utEl)
                            ? (utEl.GetString() ?? string.Empty)
                            : string.Empty;

                        if (updateType == "config_option_update" &&
                            updEl.TryGetProperty("configOptions", out var cfgArr) &&
                            cfgArr.ValueKind == JsonValueKind.Array)
                        {
                            foreach (var item in cfgArr.EnumerateArray())
                            {
                                string? cid = item.TryGetProperty("id", out var cidEl) ? cidEl.GetString() : null;
                                string? val = item.TryGetProperty("currentValue", out var valEl) ? valEl.GetString() : null;
                                if (cid == "model" && !string.IsNullOrWhiteSpace(val)) CurrentModelId = val;
                                else if (cid == "thought_level" && !string.IsNullOrWhiteSpace(val)) CurrentThoughtLevel = val;
                                else if (cid == "mode" && !string.IsNullOrWhiteSpace(val)) CurrentModeId = val;
                            }
                        }

                        SessionUpdateReceived?.Invoke(new AgySessionUpdateEvent(sid, updateType, updEl.Clone()));
                    }
                    return;
                }

                // Unsupported server->client request: return JSON-RPC method-not-found so server doesn't hang.
                if (hasId)
                {
                    var errResp = new JsonObject
                    {
                        ["jsonrpc"] = "2.0",
                        ["id"] = JsonNode.Parse(idEl.GetRawText()),
                        ["error"] = new JsonObject
                        {
                            ["code"] = -32601,
                            ["message"] = $"Method not supported by GeminiDesk client: {method}"
                        }
                    };
                    _ = WriteLineAsync(errResp.ToJsonString(), CancellationToken.None);
                }
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"Failed to parse AGY JSON line: {ex.Message}");
        }
    }

    private void OnProcessExited(Process proc)
    {
        if (!ReferenceEquals(_process, proc))
            return;

        int exitCode = -1;
        try { exitCode = proc.ExitCode; } catch { }

        _initialized = false;
        FailAllPending("AGY Agent engine exited unexpectedly.");

        if (!_disposed)
        {
            AppLogger.Warn($"AGY ACP process exited (code={exitCode}).");
            EngineStateChanged?.Invoke(new AgyEngineStateEvent(false, "Disconnected", exitCode != 0 ? $"Agent exited (code {exitCode})" : null));
        }
    }

    private void FailAllPending(string reason)
    {
        foreach (var kv in _pendingRequests)
        {
            if (_pendingRequests.TryRemove(kv.Key, out var tcs))
            {
                tcs.TrySetException(new InvalidOperationException(reason));
            }
        }
        _pendingPermissions.Clear();
    }

    private void StopProcessInternal()
    {
        _initialized = false;

        try
        {
            _readerCts?.Cancel();
            _readerCts?.Dispose();
        }
        catch { }
        _readerCts = null;

        if (_process is { } proc)
        {
            _process = null;
            _stdin = null;

            try
            {
                if (!proc.HasExited)
                {
                    proc.Kill(entireProcessTree: true);
                }
            }
            catch { }

            try { proc.Dispose(); } catch { }
        }

        FailAllPending("AGY Agent engine stopped.");
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        StopProcessInternal();
        _lifecycleLock.Dispose();
        _writeLock.Dispose();
    }
}
