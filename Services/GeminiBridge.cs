using System.Text.Json;
using Microsoft.Web.WebView2.Core;

namespace GeminiDesk.Services;

public sealed record GeminiResponseUpdate(
    string Markdown,
    bool IsThinking,
    bool IsStreaming,
    bool IsComplete,
    string? ErrorMessage = null,
    string? ConversationTitle = null);

/// <summary>
/// Bridges native WPF Quick Ask Pill actions (prompt submission, image/file paste attachments,
/// live response streaming, new chat navigation, and focus) into the live gemini.google.com SPA inside CoreWebView2.
/// </summary>
public sealed class GeminiBridge
{
    public const string GeminiAppUrl = "https://gemini.google.com/app";

    private CoreWebView2? _webView;

    public bool IsAttached => _webView is not null;

    public GeminiBridge(CoreWebView2? webView = null)
    {
        _webView = webView;
    }

    public void Attach(CoreWebView2 webView)
    {
        _webView = webView ?? throw new ArgumentNullException(nameof(webView));
    }

    /// <summary>
    /// Submits a prompt and optional attachments (screenshots, pasted images, local files)
    /// into the live gemini.google.com page.
    /// </summary>
    public async Task<bool> SubmitPromptAsync(
        string prompt,
        IReadOnlyList<AttachmentItem>? attachments = null,
        bool startNewChat = false,
        bool taskMode = false,
        CancellationToken cancellationToken = default)
    {
        if (_webView is null)
        {
            AppLogger.Warn("GeminiBridge.SubmitPromptAsync called before CoreWebView2 was attached.");
            return false;
        }

        bool hasText = !string.IsNullOrWhiteSpace(prompt);
        bool hasAttachments = attachments is { Count: > 0 };
        if (!hasText && !hasAttachments)
            return false;

        try
        {
            // Ensure we are on gemini.google.com
            string currentUri = _webView.Source ?? string.Empty;
            bool onGemini = Uri.TryCreate(currentUri, UriKind.Absolute, out var uri) &&
                            uri.Host.Equals("gemini.google.com", StringComparison.OrdinalIgnoreCase);

            if (startNewChat)
            {
                await NavigateNewChatAsync();
                await Task.Delay(250, cancellationToken);
            }
            else if (!onGemini)
            {
                _webView.Navigate(GeminiAppUrl);
                await Task.Delay(400, cancellationToken);
            }

            // Wait for the Gemini prompt editor to be present and ready in the DOM.
            bool editorReady = await WaitForEditorAsync(timeoutMs: 5000, cancellationToken);
            if (!editorReady)
            {
                AppLogger.Warn("Gemini prompt editor was not found (user may need to sign in).");
                return false;
            }

            // 0. Sync Chat / Task mode toggle on gemini.google.com if available.
            bool switchedMode = await EnsurePromptModeAsync(taskMode);
            if (switchedMode)
            {
                await Task.Delay(250, cancellationToken);
                await WaitForEditorAsync(timeoutMs: 2000, cancellationToken);
            }

            // 1. Attach files/images via synthetic paste ClipboardEvent (just like Ctrl+V).
            if (hasAttachments)
            {
                bool pasted = await PasteAttachmentsAsync(attachments!);
                AppLogger.Info($"GeminiBridge pasted {attachments!.Count} attachment(s), result={pasted}.");
                await Task.Delay(500, cancellationToken);
            }

            // 2. Insert prompt text cleanly so Angular/Quill registers it.
            if (hasText)
            {
                bool inserted = await InsertTextAsync(prompt);
                if (!inserted)
                {
                    AppLogger.Warn("GeminiBridge failed to insert prompt text.");
                    return false;
                }
            }

            // 3. Wait briefly and click the Send button (longer window if attachments are uploading).
            int maxSendWaitMs = hasAttachments ? 2600 : 1200;
            bool sent = await WaitAndClickSendAsync(maxSendWaitMs, cancellationToken);

            if (!sent)
            {
                AppLogger.Info("Send button not matched; falling back to Enter key on editor.");
                await DispatchEnterFallbackAsync();
            }

            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (Exception ex)
        {
            AppLogger.Error("GeminiBridge.SubmitPromptAsync failed.", ex);
            return false;
        }
    }

    /// <summary>
    /// Submits a prompt to the live gemini.google.com WebView2 session and streams the latest
    /// model response back as clean Markdown updates until generation completes.
    /// </summary>
    public async Task<bool> SubmitAndStreamPromptAsync(
        string prompt,
        IReadOnlyList<AttachmentItem>? attachments,
        bool startNewChat,
        bool taskMode,
        Action<GeminiResponseUpdate> onUpdate,
        CancellationToken cancellationToken = default)
    {
        if (_webView is null)
        {
            onUpdate(new GeminiResponseUpdate(string.Empty, false, false, true, "Gemini is still loading — please retry."));
            return false;
        }

        // Capture baseline response count & last response snapshot before submitting.
        var baseline = await ReadResponseSnapshotAsync();
        int baselineCount = startNewChat ? 0 : baseline.Count;
        string baselineText = startNewChat ? string.Empty : baseline.Markdown;

        onUpdate(new GeminiResponseUpdate(string.Empty, true, true, false));

        bool submitted = await SubmitPromptAsync(prompt, attachments, startNewChat, taskMode, cancellationToken);
        if (!submitted)
        {
            onUpdate(new GeminiResponseUpdate(string.Empty, false, false, true, "Could not send prompt — open Full Window to sign in."));
            return false;
        }

        string lastMarkdown = string.Empty;
        string? lastTitle = null;
        bool sawNewResponse = false;
        int stableTicksAfterStop = 0;
        int elapsedMs = 0;
        const int pollMs = 150;
        const int maxTotalMs = 180_000;
        const int firstTokenTimeoutMs = 45_000;

        try
        {
            while (elapsedMs < maxTotalMs)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await Task.Delay(pollMs, cancellationToken);
                elapsedMs += pollMs;

                var snap = await ReadResponseSnapshotAsync();
                if (!string.IsNullOrWhiteSpace(snap.ConversationTitle))
                {
                    lastTitle = snap.ConversationTitle;
                }

                bool isNewByCount = snap.Count > baselineCount;
                bool isNewByDiff = snap.Count > 0 &&
                                   !string.IsNullOrWhiteSpace(snap.Markdown) &&
                                   !string.Equals(snap.Markdown, baselineText, StringComparison.Ordinal);

                if (isNewByCount || isNewByDiff)
                {
                    sawNewResponse = true;
                }

                if (sawNewResponse)
                {
                    bool changed = !string.Equals(snap.Markdown, lastMarkdown, StringComparison.Ordinal);
                    if (changed)
                    {
                        lastMarkdown = snap.Markdown;
                        stableTicksAfterStop = 0;
                    }

                    bool stillThinking = string.IsNullOrWhiteSpace(lastMarkdown) && snap.IsGenerating;
                    onUpdate(new GeminiResponseUpdate(lastMarkdown, stillThinking, snap.IsGenerating || changed, false, null, lastTitle));

                    if (!snap.IsGenerating && !changed && !string.IsNullOrWhiteSpace(lastMarkdown))
                    {
                        stableTicksAfterStop++;
                        if (stableTicksAfterStop >= 5) // ~750ms stable with no Stop button
                        {
                            onUpdate(new GeminiResponseUpdate(lastMarkdown, false, false, true, null, lastTitle));
                            return true;
                        }
                    }
                    else if (!snap.IsGenerating && string.IsNullOrWhiteSpace(lastMarkdown) && elapsedMs > 12_000)
                    {
                        stableTicksAfterStop++;
                        if (stableTicksAfterStop >= 10)
                        {
                            onUpdate(new GeminiResponseUpdate(string.Empty, false, false, true, "Response ready in Full Window.", lastTitle));
                            return true;
                        }
                    }
                }
                else if (elapsedMs >= firstTokenTimeoutMs && !snap.IsGenerating)
                {
                    onUpdate(new GeminiResponseUpdate(string.Empty, false, false, true, "Timed out waiting for Gemini — open Full Window to view.", lastTitle));
                    return false;
                }
            }

            onUpdate(new GeminiResponseUpdate(lastMarkdown, false, false, true, null, lastTitle));
            return true;
        }
        catch (OperationCanceledException)
        {
            return true;
        }
        catch (Exception ex)
        {
            AppLogger.Error("SubmitAndStreamPromptAsync failed.", ex);
            onUpdate(new GeminiResponseUpdate(lastMarkdown, false, false, true, "Streaming interrupted — open Full Window to view.", lastTitle));
            return false;
        }
    }

    /// <summary>
    /// Clicks Gemini's Stop button inside WebView2 if generation is in progress.
    /// </summary>
    public async Task StopGenerationAsync()
    {
        if (_webView is null) return;

        const string script = """
            (() => {
                const selectors = [
                    'button[aria-label*="Stop" i]',
                    'button[aria-label*="إيقاف"]',
                    'button.stop-button',
                    'button:has(mat-icon[fonticon="stop"])',
                    'button:has(.stop-icon)'
                ];
                for (const sel of selectors) {
                    try {
                        const btns = document.querySelectorAll(sel);
                        for (const btn of btns) {
                            const rect = btn.getBoundingClientRect();
                            if (rect.width > 0 && rect.height > 0 && !btn.disabled) {
                                btn.click();
                                return true;
                            }
                        }
                    } catch { }
                }
                return false;
            })();
            """;

        try
        {
            await _webView.ExecuteScriptAsync(script);
        }
        catch
        {
        }
    }

    /// <summary>
    /// Clears any stale draft in Gemini's prompt editor and clicks Gemini's built-in Microphone
    /// button to start live speech dictation (Push-to-Talk).
    /// </summary>
    public async Task<bool> StartVoiceInputAsync(CancellationToken ct = default)
    {
        if (_webView is null) return false;

        try
        {
            string currentUri = _webView.Source ?? string.Empty;
            bool onGemini = Uri.TryCreate(currentUri, UriKind.Absolute, out var uri) &&
                            uri.Host.Equals("gemini.google.com", StringComparison.OrdinalIgnoreCase);
            if (!onGemini)
            {
                _webView.Navigate(GeminiAppUrl);
                await Task.Delay(400, ct);
            }

            if (!await WaitForEditorAsync(3000, ct))
                return false;

            // Step 1: Clear any stale draft in Gemini's editor so Angular restores the Mic button
            // (when text is present, Gemini replaces the Mic button with the Send button).
            string clearScript = $$"""
                (() => {
                    {{FindEditorJsHelper}}
                    const ed = findEditor();
                    if (!ed) return 'no-editor';
                    const hadText = ((ed.tagName === 'TEXTAREA' || ed.tagName === 'INPUT')
                        ? (ed.value || '')
                        : (ed.innerText || ed.textContent || '')).trim().length > 0;
                    if (hadText) {
                        ed.focus();
                        try {
                            const sel = window.getSelection();
                            const range = document.createRange();
                            range.selectNodeContents(ed);
                            sel.removeAllRanges();
                            sel.addRange(range);
                            document.execCommand('delete', false);
                        } catch { }
                        if (ed.tagName === 'TEXTAREA' || ed.tagName === 'INPUT') {
                            ed.value = '';
                        } else if ((ed.innerText || '').trim().length > 0) {
                            ed.innerHTML = '';
                        }
                        ed.dispatchEvent(new InputEvent('input', { bubbles: true }));
                    }
                    return hadText ? 'cleared' : 'empty';
                })();
                """;

            string clearRes = await _webView.ExecuteScriptAsync(clearScript);
            if (clearRes.Contains("cleared", StringComparison.OrdinalIgnoreCase))
            {
                // Give Angular a moment to swap Send -> Mic button.
                await Task.Delay(160, ct);
            }

            // Step 2: Poll briefly for the Mic button and click it (or detect if already recording).
            const string clickMicScript = """
                (() => {
                    const vis = document.visibilityState;
                    const vw = window.innerWidth;
                    const vh = window.innerHeight;

                    // If already actively dictating, keep recording instead of toggling off.
                    const activeStopSelectors = [
                        'button[aria-label*="Stop listening" i]',
                        'button[aria-label*="Stop dictation" i]',
                        'button[aria-label*="Stop recording" i]',
                        'button[aria-label*="إيقاف الاستماع"]',
                        'speech-dictation-mic-button button[aria-pressed="true"]'
                    ];
                    for (const sel of activeStopSelectors) {
                        try {
                            const b = document.querySelector(sel);
                            if (b && !b.disabled) {
                                const r = b.getBoundingClientRect();
                                if (r.width > 0 && r.height > 0) {
                                    return JSON.stringify({ ok: true, mode: 'already-active', sel, vis, vw, vh });
                                }
                            }
                        } catch { }
                    }

                    const selectors = [
                        'speech-dictation-mic-button button',
                        'button[aria-label*="Microphone" i]',
                        'button[aria-label*="Use microphone" i]',
                        'button[aria-label*="Dictate" i]',
                        'button[aria-label*="Voice" i]',
                        'button[aria-label*="ميكروفون"]',
                        'button[aria-label*="الميكروفون"]',
                        'button[mattooltip*="Microphone" i]',
                        'button[mattooltip*="Dictate" i]',
                        'button:has(mat-icon[fonticon="mic"])',
                        'button:has(mat-icon[fonticon="mic_none"])',
                        'button:has(mat-icon[data-mat-icon-name="mic"])'
                    ];

                    for (const sel of selectors) {
                        try {
                            const btns = document.querySelectorAll(sel);
                            for (const btn of btns) {
                                if (btn.disabled) continue;
                                const r = btn.getBoundingClientRect();
                                if (r.width > 0 && r.height > 0) {
                                    btn.click();
                                    return JSON.stringify({ ok: true, mode: 'clicked', sel, label: btn.getAttribute('aria-label') || '', vis, vw, vh });
                                }
                            }
                        } catch { }
                    }

                    // Fallback: ligature <mat-icon>mic</mat-icon> inside input area
                    for (const icon of document.querySelectorAll('mat-icon')) {
                        const txt = (icon.textContent || '').trim().toLowerCase();
                        const fi = (icon.getAttribute('fonticon') || icon.getAttribute('data-mat-icon-name') || '').toLowerCase();
                        if (txt === 'mic' || txt === 'mic_none' || fi === 'mic' || fi === 'mic_none') {
                            const btn = icon.closest('button');
                            if (btn && !btn.disabled) {
                                const r = btn.getBoundingClientRect();
                                if (r.width > 0 && r.height > 0) {
                                    btn.click();
                                    return JSON.stringify({ ok: true, mode: 'icon-fallback', label: btn.getAttribute('aria-label') || '', vis, vw, vh });
                                }
                            }
                        }
                    }

                    // Diagnostic dump of buttons near the input area
                    const area = document.querySelector('input-area-v2, .input-area, .input-area-container') || document.body;
                    const dbg = Array.from(area.querySelectorAll('button')).slice(0, 12).map(b => {
                        const r = b.getBoundingClientRect();
                        const ic = b.querySelector('mat-icon');
                        return {
                            label: b.getAttribute('aria-label') || '',
                            icon: ic ? (ic.getAttribute('fonticon') || ic.getAttribute('data-mat-icon-name') || (ic.textContent || '').trim()) : '',
                            dis: !!b.disabled,
                            w: Math.round(r.width),
                            h: Math.round(r.height)
                        };
                    });
                    return JSON.stringify({ ok: false, vis, vw, vh, buttons: dbg });
                })();
                """;

            string lastDiag = string.Empty;
            for (int attempt = 0; attempt < 6; attempt++)
            {
                ct.ThrowIfCancellationRequested();
                string raw = await _webView.ExecuteScriptAsync(clickMicScript);
                lastDiag = string.IsNullOrWhiteSpace(raw) ? string.Empty : (JsonSerializer.Deserialize<string>(raw) ?? raw);
                if (lastDiag.Contains("\"ok\":true", StringComparison.OrdinalIgnoreCase))
                {
                    AppLogger.Info($"StartVoiceInputAsync result=True (attempt={attempt + 1}): {lastDiag}");
                    return true;
                }

                await Task.Delay(120, ct);
            }

            AppLogger.Warn($"StartVoiceInputAsync result=False: {lastDiag}");
            return false;
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"StartVoiceInputAsync warning: {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// Reads the live text currently dictated into Gemini's prompt editor.
    /// </summary>
    public async Task<string> ReadLiveEditorTextAsync()
    {
        if (_webView is null) return string.Empty;

        string script = $$"""
            (() => {
                {{FindEditorJsHelper}}
                const ed = findEditor();
                if (!ed) return '';
                const text = (ed.tagName === 'TEXTAREA' || ed.tagName === 'INPUT')
                    ? (ed.value || '')
                    : (ed.innerText || ed.textContent || '');
                return text.trim();
            })();
            """;

        try
        {
            string raw = await _webView.ExecuteScriptAsync(script);
            if (string.IsNullOrWhiteSpace(raw) || raw == "null") return string.Empty;
            return JsonSerializer.Deserialize<string>(raw) ?? string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }

    private async Task<string> StopMicAndReadFinalTranscriptAsync(CancellationToken ct)
    {
        if (_webView is null)
            return string.Empty;

        const string stopMicScript = """
            (() => {
                const selectors = [
                    'speech-dictation-mic-button button',
                    'button[aria-label*="Stop listening" i]',
                    'button[aria-label*="Stop dictation" i]',
                    'button[aria-label*="Microphone" i]',
                    'button[aria-label*="ميكروفون"]',
                    'button:has(mat-icon[fonticon="mic"])',
                    'button:has(mat-icon[fonticon="mic_off"])',
                    'button:has(mat-icon[fonticon="stop"])'
                ];
                for (const sel of selectors) {
                    try {
                        const btns = document.querySelectorAll(sel);
                        for (const btn of btns) {
                            const r = btn.getBoundingClientRect();
                            if (r.width > 0 && r.height > 0 && !btn.disabled) {
                                btn.click();
                                return true;
                            }
                        }
                    } catch { }
                }
                return false;
            })();
            """;

        string stopRes = await _webView.ExecuteScriptAsync(stopMicScript);

        string transcript = string.Empty;
        for (int i = 0; i < 8; i++)
        {
            ct.ThrowIfCancellationRequested();
            await Task.Delay(130, ct);
            string current = await ReadLiveEditorTextAsync();
            if (!string.IsNullOrWhiteSpace(current))
            {
                if (string.Equals(current, transcript, StringComparison.Ordinal) && i >= 2)
                    break;
                transcript = current;
            }
        }

        AppLogger.Info($"StopMicAndReadFinalTranscriptAsync stopClicked={stopRes}, transcriptLen={transcript.Length}.");
        return transcript;
    }

    /// <summary>
    /// Stops Gemini's active microphone recording, waits briefly for final speech recognition tokens,
    /// submits the dictated prompt, and streams Gemini's response via onUpdate.
    /// </summary>
    public async Task<(bool Submitted, string Transcript)> StopVoiceAndStreamAsync(
        Action<string> onTranscriptFinalized,
        Action<GeminiResponseUpdate> onUpdate,
        CancellationToken ct = default)
    {
        if (_webView is null)
            return (false, string.Empty);

        try
        {
            string transcript = await StopMicAndReadFinalTranscriptAsync(ct);

            if (string.IsNullOrWhiteSpace(transcript))
            {
                return (false, string.Empty);
            }

            // Capture baseline response state BEFORE sending.
            var baseline = await ReadResponseSnapshotAsync();
            int baselineCount = baseline.Count;
            string baselineText = baseline.Markdown;

            onTranscriptFinalized(transcript);
            onUpdate(new GeminiResponseUpdate(string.Empty, true, true, false));

            bool sent = await WaitAndClickSendAsync(1200, ct);
            if (!sent)
            {
                await DispatchEnterFallbackAsync();
            }

            // Stream the response using the exact same resilient loop.
            string lastMarkdown = string.Empty;
            string? lastTitle = null;
            bool sawNewResponse = false;
            int stableTicksAfterStop = 0;
            int elapsedMs = 0;
            const int pollMs = 150;
            const int maxTotalMs = 180_000;
            const int firstTokenTimeoutMs = 45_000;

            while (elapsedMs < maxTotalMs)
            {
                ct.ThrowIfCancellationRequested();
                await Task.Delay(pollMs, ct);
                elapsedMs += pollMs;

                var snap = await ReadResponseSnapshotAsync();
                if (!string.IsNullOrWhiteSpace(snap.ConversationTitle))
                    lastTitle = snap.ConversationTitle;

                bool isNewByCount = snap.Count > baselineCount;
                bool isNewByDiff = snap.Count > 0 &&
                                   !string.IsNullOrWhiteSpace(snap.Markdown) &&
                                   !string.Equals(snap.Markdown, baselineText, StringComparison.Ordinal);

                if (isNewByCount || isNewByDiff)
                    sawNewResponse = true;

                if (sawNewResponse)
                {
                    bool changed = !string.Equals(snap.Markdown, lastMarkdown, StringComparison.Ordinal);
                    if (changed)
                    {
                        lastMarkdown = snap.Markdown;
                        stableTicksAfterStop = 0;
                    }

                    bool stillThinking = string.IsNullOrWhiteSpace(lastMarkdown) && snap.IsGenerating;
                    onUpdate(new GeminiResponseUpdate(lastMarkdown, stillThinking, snap.IsGenerating || changed, false, ConversationTitle: lastTitle));

                    if (!snap.IsGenerating && !changed && !string.IsNullOrWhiteSpace(lastMarkdown))
                    {
                        stableTicksAfterStop++;
                        if (stableTicksAfterStop >= 5)
                        {
                            onUpdate(new GeminiResponseUpdate(lastMarkdown, false, false, true, ConversationTitle: lastTitle));
                            return (true, transcript);
                        }
                    }
                }
                else if (elapsedMs >= firstTokenTimeoutMs && !snap.IsGenerating)
                {
                    onUpdate(new GeminiResponseUpdate(string.Empty, false, false, true, "Timed out waiting for Gemini — open Full Window to view.", lastTitle));
                    return (true, transcript);
                }
            }

            onUpdate(new GeminiResponseUpdate(lastMarkdown, false, false, true, ConversationTitle: lastTitle));
            return (true, transcript);
        }
        catch (OperationCanceledException)
        {
            return (true, string.Empty);
        }
        catch (Exception ex)
        {
            AppLogger.Error("StopVoiceAndStreamAsync failed.", ex);
            return (false, string.Empty);
        }
    }

    private sealed record ResponseSnapshot(int Count, string Markdown, bool IsGenerating, string? ConversationTitle);

    private async Task<ResponseSnapshot> ReadResponseSnapshotAsync()
    {
        if (_webView is null)
            return new ResponseSnapshot(0, string.Empty, false, null);

        const string script = """
            (() => {
                function isUiChrome(el) {
                    if (!el || el.nodeType !== 1) return false;
                    const tag = el.tagName.toLowerCase();
                    if (tag === 'button' || tag === 'mat-icon' || tag === 'svg' || tag === 'style' || tag === 'script') return true;
                    if (tag === 'model-thoughts' || tag === 'thought-container' || tag === 'tts-control' || tag === 'message-actions') return true;
                    const cls = (typeof el.className === 'string' ? el.className : '').toLowerCase();
                    if (cls.includes('code-block-decoration') || cls.includes('header-formatted') || cls.includes('copy-button') || cls.includes('table-footer')) return true;
                    if (tag === 'annotation' || cls.includes('katex-mathml')) return true;
                    if (el.getAttribute('aria-hidden') === 'true' && tag !== 'span') return true;
                    return false;
                }

                function extractMathTex(el) {
                    const dataMath = el.getAttribute && el.getAttribute('data-math');
                    if (dataMath && dataMath.trim()) return dataMath.trim();
                    const ann = el.querySelector && el.querySelector('annotation[encoding="application/x-tex"], annotation');
                    if (ann && ann.textContent && ann.textContent.trim()) return ann.textContent.trim();
                    const html = el.querySelector && el.querySelector('.katex-html');
                    if (html && html.textContent && html.textContent.trim()) return html.textContent.trim();
                    return (el.textContent || '').trim();
                }

                function domToMd(node, listDepth = 0) {
                    if (!node) return '';
                    if (node.nodeType === 3) {
                        return node.nodeValue || '';
                    }
                    if (node.nodeType !== 1 || isUiChrome(node)) return '';

                    const tag = node.tagName.toLowerCase();
                    const cls = (typeof node.className === 'string' ? node.className : '').toLowerCase();

                    // KaTeX / Gemini math blocks & inline math — extract clean LaTeX ONCE (no duplicate mathml+html)
                    const isBlockMath = cls.includes('math-block') || cls.includes('katex-display');
                    const isInlineMath = !isBlockMath && (cls.includes('math-inline') || (cls.split(/\s+/).includes('katex') && !node.closest('.math-inline, .math-block, .katex-display')));
                    if (isBlockMath || isInlineMath) {
                        const tex = extractMathTex(node);
                        if (!tex) return '';
                        if (isBlockMath) {
                            return '\n$$\n' + tex + '\n$$\n\n';
                        }
                        return '$' + tex + '$';
                    }

                    if (tag === 'br') return '\n';
                    if (tag === 'hr') return '\n---\n\n';

                    if (tag === 'pre') {
                        const codeEl = node.querySelector('code') || node;
                        const langMatch = (codeEl.className || '').match(/language-([\w+-]+)/i);
                        const lang = langMatch ? langMatch[1] : '';
                        const codeText = (codeEl.textContent || '').replace(/\n+$/, '');
                        return '\n```' + lang + '\n' + codeText + '\n```\n\n';
                    }

                    if (tag === 'code') {
                        if (node.closest('pre')) return node.textContent || '';
                        return '`' + (node.textContent || '').replace(/`/g, '') + '`';
                    }

                    let inner = '';
                    for (const child of node.childNodes) {
                        inner += domToMd(child, tag === 'ul' || tag === 'ol' ? listDepth + 1 : listDepth);
                    }

                    if (tag === 'strong' || tag === 'b') {
                        const t = inner.trim();
                        return t ? '**' + t + '**' : '';
                    }
                    if (tag === 'em' || tag === 'i') {
                        const t = inner.trim();
                        return t ? '*' + t + '*' : '';
                    }
                    if (tag === 'a') {
                        const href = node.getAttribute('href') || '';
                        const t = inner.trim();
                        if (href && /^https?:\/\//i.test(href) && t) {
                            return '[' + t + '](' + href + ')';
                        }
                        return t;
                    }
                    if (tag === 'h1') return '\n# ' + inner.trim() + '\n\n';
                    if (tag === 'h2') return '\n## ' + inner.trim() + '\n\n';
                    if (tag === 'h3' || tag === 'h4') return '\n### ' + inner.trim() + '\n\n';
                    if (tag === 'blockquote') {
                        const lines = inner.trim().split('\n').map(l => '> ' + l);
                        return '\n' + lines.join('\n') + '\n\n';
                    }
                    if (tag === 'li') {
                        const parentTag = node.parentElement ? node.parentElement.tagName.toLowerCase() : 'ul';
                        const cleaned = inner.trim().replace(/\n+/g, '\n  ');
                        if (!cleaned) return '';
                        if (parentTag === 'ol') {
                            const siblings = Array.from(node.parentElement.children).filter(c => c.tagName.toLowerCase() === 'li');
                            const idx = siblings.indexOf(node) + 1;
                            return idx + '. ' + cleaned + '\n';
                        }
                        return '- ' + cleaned + '\n';
                    }
                    if (tag === 'ul' || tag === 'ol') {
                        return '\n' + inner.trimEnd() + '\n\n';
                    }
                    if (tag === 'p') {
                        const t = inner.trim();
                        return t ? t + '\n\n' : '';
                    }
                    if (tag === 'tr') {
                        const cells = Array.from(node.querySelectorAll('th, td')).map(c => (c.textContent || '').trim().replace(/\s+/g, ' '));
                        return cells.length ? cells.join('  |  ') + '\n' : '';
                    }
                    if (tag === 'table') {
                        return '\n' + inner.trim() + '\n\n';
                    }
                    if (tag === 'code-block') {
                        const pre = node.querySelector('pre');
                        if (pre) return domToMd(pre, listDepth);
                    }

                    return inner;
                }

                // Locate model responses in order
                let responses = Array.from(document.querySelectorAll('model-response'));
                if (responses.length === 0) {
                    responses = Array.from(document.querySelectorAll('message-content, .model-response-text'));
                }

                let md = '';
                if (responses.length > 0) {
                    const latest = responses[responses.length - 1];
                    const contentRoot = latest.querySelector('.markdown') ||
                                        latest.querySelector('message-content') ||
                                        latest.querySelector('.model-response-text') ||
                                        latest;
                    md = domToMd(contentRoot)
                        .replace(/\n{3,}/g, '\n\n')
                        .trim();
                }

                // Detect active streaming / thinking state
                let generating = false;
                const stopSelectors = [
                    'button[aria-label*="Stop" i]',
                    'button[aria-label*="إيقاف"]',
                    'button.stop-button',
                    '.stop-icon',
                    'mat-icon[fonticon="stop"]'
                ];
                for (const sel of stopSelectors) {
                    try {
                        const els = document.querySelectorAll(sel);
                        for (const el of els) {
                            const r = el.getBoundingClientRect();
                            if (r.width > 0 && r.height > 0) {
                                generating = true;
                                break;
                            }
                        }
                    } catch { }
                    if (generating) break;
                }

                if (!generating && responses.length > 0) {
                    const latest = responses[responses.length - 1];
                    if (latest.querySelector('.loading, mat-progress-spinner, .response-streaming, bard-avatar[is-thinking="true"]')) {
                        generating = true;
                    }
                }

                // Extract live conversation title (e.g., active sidebar conversation or header title)
                function cleanTitle(raw) {
                    if (!raw) return '';
                    let t = raw.replace(/\s+/g, ' ').trim();
                    t = t.replace(/\s*[-–—|]\s*(Google\s+Gemini|Gemini)\s*$/i, '').trim();
                    const lower = t.toLowerCase();
                    if (!t || lower === 'gemini' || lower === 'google gemini' || lower === 'new chat' || t === 'محادثة جديدة') {
                        return '';
                    }
                    return t;
                }

                let title = '';
                const titleSelectors = [
                    '[data-test-id="conversation-title"]',
                    'conversation-title',
                    '.conversation-title-container',
                    'side-navigation-content .conversation.selected .conversation-title',
                    'side-navigation-content .conversation.selected',
                    'bard-sidenav [aria-current="page"] .conversation-title',
                    'bard-sidenav [aria-current="page"]',
                    'a.conversation.selected .conversation-title',
                    'a.conversation.selected',
                    '.conversation.selected .conversation-title',
                    '.conversation.selected'
                ];
                for (const sel of titleSelectors) {
                    try {
                        const el = document.querySelector(sel);
                        if (el) {
                            const candidate = cleanTitle(el.textContent || el.getAttribute('aria-label') || '');
                            if (candidate) {
                                title = candidate;
                                break;
                            }
                        }
                    } catch { }
                }

                if (!title) {
                    title = cleanTitle(document.title || '');
                }

                return JSON.stringify({ count: responses.length, markdown: md, generating, title });
            })();
            """;

        try
        {
            string raw = await _webView.ExecuteScriptAsync(script);
            if (string.IsNullOrWhiteSpace(raw) || raw == "null")
                return new ResponseSnapshot(0, string.Empty, false, null);

            // ExecuteScriptAsync returns a JSON-encoded string literal when JS returns JSON.stringify(...)
            string json = JsonSerializer.Deserialize<string>(raw) ?? string.Empty;
            if (string.IsNullOrWhiteSpace(json))
                return new ResponseSnapshot(0, string.Empty, false, null);

            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            int count = root.TryGetProperty("count", out var c) ? c.GetInt32() : 0;
            string md = root.TryGetProperty("markdown", out var m) ? (m.GetString() ?? string.Empty) : string.Empty;
            bool gen = root.TryGetProperty("generating", out var g) && g.GetBoolean();
            string? title = root.TryGetProperty("title", out var t) ? t.GetString() : null;
            if (string.IsNullOrWhiteSpace(title)) title = null;
            return new ResponseSnapshot(count, md, gen, title);
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"ReadResponseSnapshotAsync warning: {ex.Message}");
            return new ResponseSnapshot(0, string.Empty, false, null);
        }
    }

    /// <summary>
    /// Synchronously checks whether the attached WebView2 is currently on gemini.google.com.
    /// </summary>
    public bool IsOnGeminiHost()
    {
        if (_webView is null) return false;
        string currentUri = _webView.Source ?? string.Empty;
        return Uri.TryCreate(currentUri, UriKind.Absolute, out var uri) &&
               uri.Host.Equals("gemini.google.com", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Checks whether the Gemini SPA has finished hydrating and is ready to be revealed
    /// from behind the splash overlay without visible lag or layout jump.
    /// Returns "ready", "auth" (if on a sign-in/non-Gemini page so overlay should reveal immediately),
    /// or "loading".
    /// </summary>
    public async Task<string> CheckPageReadyForRevealAsync()
    {
        if (_webView is null)
            return "loading";

        string currentUri = _webView.Source ?? string.Empty;
        if (Uri.TryCreate(currentUri, UriKind.Absolute, out var uri))
        {
            if (!uri.Host.Equals("gemini.google.com", StringComparison.OrdinalIgnoreCase))
            {
                // Sign-in page, account chooser, consent screen, etc. -> reveal immediately.
                return "auth";
            }
        }

        const string script = """
            (() => {
                if (document.readyState !== 'complete') return 'loading';

                // Check for visible prompt editor (means Angular SPA has hydrated)
                const editorSelectors = [
                    'rich-textarea .ql-editor',
                    'div.ql-editor[contenteditable="true"]',
                    'div[contenteditable="true"][role="textbox"]',
                    'textarea[aria-label]',
                    'rich-textarea [contenteditable="true"]'
                ];
                let editorVisible = false;
                for (const sel of editorSelectors) {
                    try {
                        const el = document.querySelector(sel);
                        if (el) {
                            const r = el.getBoundingClientRect();
                            if (r.width > 40 && r.height > 12) {
                                editorVisible = true;
                                break;
                            }
                        }
                    } catch { }
                }
                if (!editorVisible) return 'loading';

                // Ensure main shell & custom CSS are applied so there is no style flash
                const hasShell = !!document.querySelector('chat-window, bard-sidenav, input-area-container, main');
                if (!hasShell) return 'loading';

                const hasCustomCss = !!document.getElementById('geminidesk-custom-css');
                if (!hasCustomCss) {
                    if (typeof window.__geminiDeskApplyCss === 'function' && window.__geminiDeskCssText) {
                        try { window.__geminiDeskApplyCss(window.__geminiDeskCssText); } catch { }
                    }
                }

                if (typeof window.__geminiDeskMarkDom === 'function') {
                    try { window.__geminiDeskMarkDom(); } catch { }
                }

                return 'ready';
            })();
            """;

        try
        {
            string raw = await _webView.ExecuteScriptAsync(script);
            string status = JsonSerializer.Deserialize<string>(raw) ?? string.Empty;
            return string.IsNullOrWhiteSpace(status) ? "loading" : status;
        }
        catch
        {
            return "loading";
        }
    }

    /// <summary>
    /// Checks whether it is safe to silently reload the hidden Gemini page in the background.
    /// Allows reload even when plain text is typed (Gemini persists drafts locally),
    /// but blocks if Gemini is actively generating a response, has unsent attachments,
    /// or is not currently on gemini.google.com (e.g., sign-in page).
    /// </summary>
    public async Task<(bool IsSafe, string Reason)> CanSafelyBackgroundRefreshAsync()
    {
        if (_webView is null)
            return (false, "not-attached");

        string currentUri = _webView.Source ?? string.Empty;
        if (!Uri.TryCreate(currentUri, UriKind.Absolute, out var uri) ||
            !uri.Host.Equals("gemini.google.com", StringComparison.OrdinalIgnoreCase))
        {
            return (false, "not-on-gemini");
        }

        const string script = """
            (() => {
                // 1. Do not interrupt active response generation or thinking
                const stopSelectors = [
                    'button[aria-label*="Stop" i]',
                    'button[aria-label*="إيقاف"]',
                    'button.stop-button',
                    '.stop-icon',
                    'mat-icon[fonticon="stop"]'
                ];
                for (const sel of stopSelectors) {
                    try {
                        for (const el of document.querySelectorAll(sel)) {
                            const r = el.getBoundingClientRect();
                            if (r.width > 0 && r.height > 0) {
                                return 'generating';
                            }
                        }
                    } catch { }
                }

                const responses = document.querySelectorAll('model-response');
                if (responses.length > 0) {
                    const latest = responses[responses.length - 1];
                    if (latest.querySelector('.loading, mat-progress-spinner, .response-streaming, bard-avatar[is-thinking="true"]')) {
                        return 'generating';
                    }
                }

                // 2. Do not discard unsent file/image attachments in the prompt area
                const attachmentSelectors = [
                    'input-area-v2 uploader-file-preview',
                    'input-area-v2 file-preview',
                    'input-area-v2 .file-preview-container',
                    'input-area-v2 .attachment-preview',
                    'input-area-v2 [data-test-id*="file-preview"]',
                    'input-area-v2 img[src^="blob:"]',
                    'input-area-v2 img[src^="data:"]'
                ];
                for (const sel of attachmentSelectors) {
                    try {
                        for (const el of document.querySelectorAll(sel)) {
                            const r = el.getBoundingClientRect();
                            if (r.width > 0 && r.height > 0) {
                                return 'unsent-attachment';
                            }
                        }
                    } catch { }
                }

                return 'safe';
            })();
            """;

        try
        {
            string raw = await _webView.ExecuteScriptAsync(script);
            string status = JsonSerializer.Deserialize<string>(raw) ?? string.Empty;
            return string.Equals(status, "safe", StringComparison.OrdinalIgnoreCase)
                ? (true, "safe")
                : (false, string.IsNullOrWhiteSpace(status) ? "unknown" : status);
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"CanSafelyBackgroundRefreshAsync warning: {ex.Message}");
            return (false, "script-error");
        }
    }

    /// <summary>
    /// Starts a new chat in Gemini (prefers instant SPA click, falls back to direct navigation).
    /// </summary>
    public async Task NavigateNewChatAsync()
    {
        if (_webView is null) return;

        try
        {
            const string script = """
                (() => {
                    const selectors = [
                        '[data-test-id="new-chat-button"] button',
                        '[data-test-id="new-chat-button"]',
                        'a[href="/app"]',
                        'button[aria-label*="New chat"]',
                        'button[aria-label*="محادثة جديدة"]',
                        'a[aria-label*="New chat"]',
                        'a[aria-label*="محادثة جديدة"]'
                    ];
                    for (const sel of selectors) {
                        const el = document.querySelector(sel);
                        if (el && el.offsetParent !== null) {
                            el.click();
                            return true;
                        }
                    }
                    return false;
                })();
                """;

            var result = await _webView.ExecuteScriptAsync(script);
            if (!string.Equals(result, "true", StringComparison.OrdinalIgnoreCase))
            {
                _webView.Navigate(GeminiAppUrl);
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"NavigateNewChatAsync fallback to URL navigation: {ex.Message}");
            _webView.Navigate(GeminiAppUrl);
        }
    }

    /// <summary>
    /// Focuses the Gemini prompt editor inside WebView2.
    /// </summary>
    public async Task<bool> FocusPromptAsync()
    {
        if (_webView is null) return false;

        try
        {
            string script = $$"""
                (() => {
                    {{FindEditorJsHelper}}
                    const ed = findEditor();
                    if (!ed) return false;
                    ed.focus();
                    return true;
                })();
                """;

            var result = await _webView.ExecuteScriptAsync(script);
            return string.Equals(result, "true", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"FocusPromptAsync failed: {ex.Message}");
            return false;
        }
    }

    public async Task<bool> EnsurePromptModeAsync(bool taskMode)
    {
        if (_webView is null) return false;

        string targetModeJs = taskMode ? "true" : "false";
        string script = $$"""
            (() => {
                const wantTask = {{targetModeJs}};
                const isVisible = (el) => !!el && el.offsetParent !== null;
                const isSelected = (el) => {
                    if (!el) return false;
                    if (el.getAttribute('aria-selected') === 'true') return true;
                    if (el.getAttribute('aria-pressed') === 'true') return true;
                    const cur = el.getAttribute('aria-current');
                    if (cur === 'true' || cur === 'page') return true;
                    if (el.getAttribute('data-selected') === 'true') return true;
                    const cls = (typeof el.className === 'string' ? el.className : '').toLowerCase();
                    return /\b(selected|active|is-active|is-selected|mdc-tab--active|mat-mdc-tab-active)\b/.test(cls);
                };

                const candidates = Array.from(document.querySelectorAll('button, [role="tab"], [role="button"]'))
                    .filter(isVisible);

                const findByLabel = (labelLower) => candidates.find(el => {
                    const txt = (el.textContent || '').trim().toLowerCase();
                    return txt === labelLower;
                });

                const taskBtn = findByLabel('task');
                const chatBtn = findByLabel('chat');

                if (wantTask) {
                    if (taskBtn && !isSelected(taskBtn)) {
                        taskBtn.click();
                        return true;
                    }
                    return false;
                } else {
                    if (chatBtn && !isSelected(chatBtn) && (!taskBtn || isSelected(taskBtn))) {
                        chatBtn.click();
                        return true;
                    }
                    return false;
                }
            })();
            """;

        try
        {
            var result = await _webView.ExecuteScriptAsync(script);
            bool clicked = string.Equals(result, "true", StringComparison.OrdinalIgnoreCase);
            if (clicked)
            {
                AppLogger.Info($"GeminiBridge switched Gemini web mode to {(taskMode ? "Task" : "Chat")}.");
            }
            return clicked;
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"EnsurePromptModeAsync warning: {ex.Message}");
            return false;
        }
    }

    private async Task<bool> WaitForEditorAsync(int timeoutMs, CancellationToken ct)
    {
        if (_webView is null) return false;

        string script = $$"""
            (() => {
                {{FindEditorJsHelper}}
                return !!findEditor();
            })();
            """;

        int elapsed = 0;
        const int stepMs = 120;
        while (elapsed <= timeoutMs)
        {
            ct.ThrowIfCancellationRequested();
            var res = await _webView.ExecuteScriptAsync(script);
            if (string.Equals(res, "true", StringComparison.OrdinalIgnoreCase))
                return true;

            await Task.Delay(stepMs, ct);
            elapsed += stepMs;
        }

        return false;
    }

    private async Task<bool> PasteAttachmentsAsync(IReadOnlyList<AttachmentItem> attachments)
    {
        if (_webView is null) return false;

        var payload = attachments.Select(a => new
        {
            name = a.FileName,
            mime = a.MimeType,
            base64 = Convert.ToBase64String(a.Data)
        });

        string payloadJson = JsonSerializer.Serialize(payload);

        string script = $$"""
            (() => {
                {{FindEditorJsHelper}}
                const ed = findEditor();
                if (!ed) return false;
                ed.focus();

                const items = {{payloadJson}};
                const dt = new DataTransfer();

                for (const item of items) {
                    const binary = atob(item.base64);
                    const len = binary.length;
                    const bytes = new Uint8Array(len);
                    for (let i = 0; i < len; i++) {
                        bytes[i] = binary.charCodeAt(i);
                    }
                    const file = new File([bytes], item.name, { type: item.mime || 'application/octet-stream' });
                    dt.items.add(file);
                }

                let pasteEvent;
                try {
                    pasteEvent = new ClipboardEvent('paste', {
                        bubbles: true,
                        cancelable: true,
                        clipboardData: dt
                    });
                } catch {
                    pasteEvent = new Event('paste', { bubbles: true, cancelable: true });
                    Object.defineProperty(pasteEvent, 'clipboardData', { value: dt });
                }

                if (!pasteEvent.clipboardData || pasteEvent.clipboardData.files.length === 0) {
                    try {
                        Object.defineProperty(pasteEvent, 'clipboardData', { value: dt });
                    } catch { }
                }

                ed.dispatchEvent(pasteEvent);
                return true;
            })();
            """;

        var result = await _webView.ExecuteScriptAsync(script);
        return string.Equals(result, "true", StringComparison.OrdinalIgnoreCase);
    }

    private async Task<bool> InsertTextAsync(string prompt)
    {
        if (_webView is null) return false;

        string promptJson = JsonSerializer.Serialize(prompt);

        string script = $$"""
            (() => {
                {{FindEditorJsHelper}}
                const ed = findEditor();
                if (!ed) return false;

                const text = {{promptJson}};
                ed.focus();

                if (ed.tagName === 'TEXTAREA' || ed.tagName === 'INPUT') {
                    const proto = Object.getPrototypeOf(ed);
                    const setter = Object.getOwnPropertyDescriptor(proto, 'value')?.set;
                    if (setter) setter.call(ed, text);
                    else ed.value = text;
                    ed.dispatchEvent(new InputEvent('input', { bubbles: true, inputType: 'insertText', data: text }));
                    ed.dispatchEvent(new Event('change', { bubbles: true }));
                    return true;
                }

                // Select existing contents so we replace cleanly without duplicate fragments.
                try {
                    const sel = window.getSelection();
                    const range = document.createRange();
                    range.selectNodeContents(ed);
                    sel.removeAllRanges();
                    sel.addRange(range);
                    document.execCommand('insertText', false, text);
                } catch { }

                // Fallback if Quill/contenteditable did not accept execCommand.
                if (!ed.innerText || ed.innerText.trim().length === 0) {
                    ed.innerHTML = '';
                    const lines = text.split(/\r?\n/);
                    for (const line of lines) {
                        const p = document.createElement('p');
                        p.textContent = line;
                        ed.appendChild(p);
                    }
                    ed.dispatchEvent(new InputEvent('input', { bubbles: true, inputType: 'insertText', data: text }));
                    ed.dispatchEvent(new Event('change', { bubbles: true }));
                }

                return true;
            })();
            """;

        var result = await _webView.ExecuteScriptAsync(script);
        return string.Equals(result, "true", StringComparison.OrdinalIgnoreCase);
    }

    private async Task<bool> WaitAndClickSendAsync(int timeoutMs, CancellationToken ct)
    {
        if (_webView is null) return false;

        const string script = """
            (() => {
                const selectors = [
                    'button.send-button',
                    'button[aria-label*="Send"]',
                    'button[aria-label*="send"]',
                    'button[aria-label*="إرسال"]',
                    'button[mattooltip*="Send"]',
                    '.send-button-container button'
                ];
                for (const sel of selectors) {
                    const buttons = document.querySelectorAll(sel);
                    for (const btn of buttons) {
                        const disabled = btn.disabled || btn.getAttribute('aria-disabled') === 'true';
                        if (!disabled && btn.offsetParent !== null) {
                            btn.click();
                            return true;
                        }
                    }
                }
                return false;
            })();
            """;

        int elapsed = 0;
        const int stepMs = 120;
        await Task.Delay(100, ct);

        while (elapsed <= timeoutMs)
        {
            ct.ThrowIfCancellationRequested();
            var res = await _webView.ExecuteScriptAsync(script);
            if (string.Equals(res, "true", StringComparison.OrdinalIgnoreCase))
                return true;

            await Task.Delay(stepMs, ct);
            elapsed += stepMs;
        }

        return false;
    }

    private async Task DispatchEnterFallbackAsync()
    {
        if (_webView is null) return;

        string script = $$"""
            (() => {
                {{FindEditorJsHelper}}
                const ed = findEditor();
                if (!ed) return false;
                ed.focus();
                const opts = { key: 'Enter', code: 'Enter', keyCode: 13, which: 13, bubbles: true, cancelable: true };
                ed.dispatchEvent(new KeyboardEvent('keydown', opts));
                ed.dispatchEvent(new KeyboardEvent('keypress', opts));
                ed.dispatchEvent(new KeyboardEvent('keyup', opts));
                return true;
            })();
            """;

        await _webView.ExecuteScriptAsync(script);
    }

    private const string FindEditorJsHelper = """
        function findEditor() {
            const selectors = [
                'rich-textarea .ql-editor[contenteditable="true"]',
                'div.ql-editor[contenteditable="true"]',
                '[role="textbox"][contenteditable="true"]',
                'textarea'
            ];
            for (const sel of selectors) {
                const el = document.querySelector(sel);
                if (el && el.offsetParent !== null) return el;
            }
            for (const sel of selectors) {
                const el = document.querySelector(sel);
                if (el) return el;
            }
            return null;
        }
        """;
}
