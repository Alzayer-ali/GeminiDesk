using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;

namespace GeminiDesk.Services;

/// <summary>
/// Manages persistent custom.css storage, live FileSystemWatcher hot-reloading,
/// and SPA-resilient injection into CoreWebView2.
/// </summary>
public sealed class CssManager : IDisposable
{
    private const string PlaceholderMarker = "/* GeminiDesk custom.css placeholder";
    private const int DebounceMs = 250;

    private readonly Dispatcher _dispatcher;
    private readonly object _watcherSync = new();

    private CoreWebView2? _webView;
    private string? _documentCreatedScriptId;
    private FileSystemWatcher? _watcher;
    private System.Threading.Timer? _debounceTimer;
    private bool _disposed;

    public string CssFilePath => AppPaths.UserCssPath;
    public string CurrentCss { get; private set; } = string.Empty;

    public event Action<string>? CssReloaded;

    public CssManager(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        EnsureCssFileSeeded();
        CurrentCss = ReadCssWithRetry();
    }

    public void EnsureCssFileSeeded()
    {
        try
        {
            Directory.CreateDirectory(AppPaths.DataDirectory);

            bool shouldSeed = !File.Exists(CssFilePath);
            if (!shouldSeed)
            {
                var existing = File.ReadAllText(CssFilePath, Encoding.UTF8);
                if (string.IsNullOrWhiteSpace(existing) ||
                    existing.TrimStart().StartsWith(PlaceholderMarker, StringComparison.Ordinal))
                {
                    shouldSeed = true;
                }
            }

            if (shouldSeed && File.Exists(AppPaths.BundledCssPath))
            {
                File.Copy(AppPaths.BundledCssPath, CssFilePath, overwrite: true);
                AppLogger.Info($"Seeded custom.css to {CssFilePath}");
            }
            else if (!File.Exists(CssFilePath))
            {
                File.WriteAllText(CssFilePath, "/* GeminiDesk custom.css */\n", Encoding.UTF8);
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error("Failed to seed custom.css.", ex);
        }
    }

    /// <summary>
    /// Attaches CSS injection and live FileSystemWatcher reloading to the given CoreWebView2.
    /// Must be called on the WPF UI thread.
    /// </summary>
    public async Task AttachToWebViewAsync(CoreWebView2 webView)
    {
        _webView = webView ?? throw new ArgumentNullException(nameof(webView));

        CurrentCss = ReadCssWithRetry();
        await RegisterDocumentCreatedScriptAsync(CurrentCss);
        await InjectIntoLiveDocumentAsync(CurrentCss);

        StartWatcher();
    }

    /// <summary>
    /// Re-reads custom.css from disk, updates future document-created injection,
    /// and immediately updates the live style element in WebView2.
    /// </summary>
    public async Task ReloadAndInjectAsync()
    {
        if (_disposed) return;

        try
        {
            var css = ReadCssWithRetry();
            CurrentCss = css;

            if (_webView is not null)
            {
                await RegisterDocumentCreatedScriptAsync(css);
                await InjectIntoLiveDocumentAsync(css);
            }

            CssReloaded?.Invoke(css);
            AppLogger.Info($"Reloaded custom.css ({css.Length} chars).");
        }
        catch (Exception ex)
        {
            AppLogger.Error("Failed to reload and inject custom.css.", ex);
        }
    }

    public void OpenCssInEditor()
    {
        try
        {
            EnsureCssFileSeeded();
            Process.Start(new ProcessStartInfo(CssFilePath)
            {
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            AppLogger.Error($"Failed to open custom.css in editor: {CssFilePath}", ex);
        }
    }

    private async Task RegisterDocumentCreatedScriptAsync(string css)
    {
        if (_webView is null) return;

        if (!string.IsNullOrEmpty(_documentCreatedScriptId))
        {
            try
            {
                _webView.RemoveScriptToExecuteOnDocumentCreated(_documentCreatedScriptId);
            }
            catch
            {
                // Ignore if already removed.
            }
            _documentCreatedScriptId = null;
        }

        string script = BuildDocumentCreatedScript(css);
        _documentCreatedScriptId = await _webView.AddScriptToExecuteOnDocumentCreatedAsync(script);
    }

    private async Task InjectIntoLiveDocumentAsync(string css)
    {
        if (_webView is null) return;

        try
        {
            string cssJson = JsonSerializer.Serialize(css);
            string script = $$"""
                (() => {
                    if (location.hostname !== 'gemini.google.com' && !location.hostname.endsWith('.gemini.google.com')) return;
                    const cssText = {{cssJson}};
                    window.__geminiDeskCssText = cssText;
                    if (typeof window.__geminiDeskApplyCss === 'function') {
                        window.__geminiDeskApplyCss(cssText);
                    } else {
                        const parent = document.head || document.documentElement;
                        if (!parent) return;
                        let style = document.getElementById('geminidesk-custom-css');
                        if (!style) {
                            style = document.createElement('style');
                            style.id = 'geminidesk-custom-css';
                            style.type = 'text/css';
                        }
                        if (style.textContent !== cssText) {
                            style.textContent = cssText;
                        }
                        if (style.parentNode !== parent || parent.lastElementChild !== style) {
                            parent.appendChild(style);
                        }
                    }
                    if (typeof window.__geminiDeskMarkDom === 'function') {
                        window.__geminiDeskMarkDom();
                    }
                })();
                """;

            await _webView.ExecuteScriptAsync(script);
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"Live CSS injection skipped or failed: {ex.Message}");
        }
    }

    private static string BuildDocumentCreatedScript(string css)
    {
        string cssJson = JsonSerializer.Serialize(css);
        return $$"""
            (() => {
                if (location.hostname !== 'gemini.google.com' && !location.hostname.endsWith('.gemini.google.com')) return;

                const STYLE_ID = 'geminidesk-custom-css';
                window.__geminiDeskCssText = {{cssJson}};

                let applying = false;

                function applyCss(cssText) {
                    if (applying) return;
                    const parent = document.head || document.documentElement;
                    if (!parent) return;

                    applying = true;
                    try {
                        let style = document.getElementById(STYLE_ID);
                        if (!style) {
                            style = document.createElement('style');
                            style.id = STYLE_ID;
                            style.type = 'text/css';
                        }
                        if (style.textContent !== cssText) {
                            style.textContent = cssText;
                        }
                        if (style.parentNode !== parent || parent.lastElementChild !== style) {
                            parent.appendChild(style);
                        }
                    } finally {
                        applying = false;
                    }
                }

                window.__geminiDeskApplyCss = applyCss;

                function markGeminiDeskDom() {
                    try {
                        // 1) Tag exact "Get app" promo button/link so CSS can reliably hide it
                        const candidates = document.querySelectorAll('button, a, [role="button"], [data-test-id*="get-app" i], upsell-button, get-app-button');
                        for (const el of candidates) {
                            const txt = (el.textContent || '').replace(/\s+/g, ' ').trim().toLowerCase();
                            const aria = (el.getAttribute('aria-label') || '').replace(/\s+/g, ' ').trim().toLowerCase();
                            const isGetApp = txt === 'get app' || txt === 'download app' ||
                                             aria === 'get app' || aria.includes('get app') ||
                                             aria.includes('get the app') || aria.includes('download app') ||
                                             el.tagName === 'GET-APP-BUTTON' || el.tagName === 'UPSELL-BUTTON';
                            if (isGetApp && txt.length <= 32) {
                                if (el.getAttribute('data-geminidesk-hidden') !== 'get-app') {
                                    el.setAttribute('data-geminidesk-hidden', 'get-app');
                                }
                            }
                        }

                        // 2) Tag the Chat | Task segmented pill container & segments semantically
                        const buttons = document.querySelectorAll('button, [role="tab"], [role="radio"], [role="button"]');
                        let chatBtn = null;
                        let taskBtn = null;
                        for (const btn of buttons) {
                            const txt = (btn.textContent || '').replace(/\s+/g, ' ').trim().toLowerCase();
                            if (txt === 'chat' && btn.offsetParent !== null) {
                                chatBtn = btn;
                            } else if (txt === 'task' && btn.offsetParent !== null) {
                                taskBtn = btn;
                            }
                        }

                        if (chatBtn && taskBtn) {
                            let container = chatBtn.parentElement;
                            for (let depth = 0; depth < 4 && container; depth++) {
                                if (container.contains(taskBtn)) {
                                    const containerText = (container.textContent || '').replace(/\s+/g, ' ').trim().toLowerCase();
                                    if (containerText.length <= 24) {
                                        if (container.getAttribute('data-geminidesk-pill') !== 'container') {
                                            container.setAttribute('data-geminidesk-pill', 'container');
                                        }
                                        for (const seg of [chatBtn, taskBtn]) {
                                            if (seg.getAttribute('data-geminidesk-pill') !== 'segment') {
                                                seg.setAttribute('data-geminidesk-pill', 'segment');
                                            }
                                        }
                                    }
                                    break;
                                }
                                container = container.parentElement;
                            }
                        }

                        // 2b) Inject a Trusted-Types-safe, native-styled "Agent" nav item inside Gemini's left sidebar
                        //     (right under "New chat" / right above "Library"). NEVER use innerHTML on gemini.google.com!
                        if (!document.querySelector('[data-geminidesk-agent-btn="sidebar"]')) {
                            const getCleanLabel = (el) => {
                                const aria = (el.getAttribute('aria-label') || '').replace(/\s+/g, ' ').trim().toLowerCase();
                                const cloneText = [];
                                const walk = (node) => {
                                    if (!node) return;
                                    if (node.nodeType === 3) {
                                        const t = (node.nodeValue || '').trim();
                                        if (t) cloneText.push(t);
                                        return;
                                    }
                                    if (node.nodeType !== 1) return;
                                    const tag = node.tagName;
                                    if (tag === 'SVG' || tag === 'MAT-ICON' || tag === 'STYLE' || tag === 'SCRIPT') return;
                                    const cls = typeof node.className === 'string' ? node.className : '';
                                    if (/\b(mat-icon|google-symbols|material-icons|material-symbols)\b/i.test(cls)) return;
                                    for (const child of node.childNodes) walk(child);
                                };
                                walk(el);
                                const text = cloneText.join(' ').replace(/\s+/g, ' ').trim().toLowerCase();
                                return text || aria;
                            };

                            const createAgentSidebarButton = () => {
                                const btn = document.createElement('button');
                                btn.type = 'button';
                                btn.setAttribute('data-geminidesk-agent-btn', 'sidebar');
                                btn.title = 'Switch to Agent mode (Ctrl+Shift+A)';

                                const svgNS = 'http://www.w3.org/2000/svg';
                                const svg = document.createElementNS(svgNS, 'svg');
                                svg.setAttribute('width', '18');
                                svg.setAttribute('height', '18');
                                svg.setAttribute('viewBox', '0 0 24 24');
                                svg.setAttribute('fill', 'none');
                                svg.setAttribute('stroke', 'currentColor');
                                svg.setAttribute('stroke-width', '1.8');
                                svg.setAttribute('stroke-linecap', 'round');
                                svg.setAttribute('stroke-linejoin', 'round');

                                const poly = document.createElementNS(svgNS, 'polyline');
                                poly.setAttribute('points', '4 17 10 11 4 5');
                                const line = document.createElementNS(svgNS, 'line');
                                line.setAttribute('x1', '12');
                                line.setAttribute('y1', '19');
                                line.setAttribute('x2', '20');
                                line.setAttribute('y2', '19');
                                svg.appendChild(poly);
                                svg.appendChild(line);

                                const label = document.createElement('span');
                                label.textContent = 'Agent';

                                btn.appendChild(svg);
                                btn.appendChild(label);

                                btn.addEventListener('click', (ev) => {
                                    ev.preventDefault();
                                    ev.stopPropagation();
                                    if (window.chrome && window.chrome.webview) {
                                        window.chrome.webview.postMessage({ type: 'switch_to_agent' });
                                    }
                                });
                                return btn;
                            };

                            const navEls = document.querySelectorAll('a, button, [role="button"], [role="menuitem"], [role="listitem"]');
                            let libraryEl = null;
                            let newChatEl = null;

                            for (const el of navEls) {
                                const rect = el.getBoundingClientRect();
                                if (rect.width <= 20 || rect.height <= 16 || rect.left > 240 || rect.top > 420) continue;
                                const lbl = getCleanLabel(el);
                                if (!libraryEl && (lbl === 'library' || lbl === 'المكتبة' || lbl === 'images' || lbl === 'الصور')) {
                                    libraryEl = el;
                                }
                                if (!newChatEl && (lbl === 'new chat' || lbl === 'محادثة جديدة')) {
                                    newChatEl = el;
                                }
                            }

                            if (libraryEl && libraryEl.parentElement) {
                                // Climb up to the direct nav-row item inside the Library/Images/Scheduled list
                                let row = libraryEl;
                                for (let d = 0; d < 3 && row.parentElement; d++) {
                                    if (row.parentElement.children.length >= 3) break;
                                    row = row.parentElement;
                                }
                                const sideBtn = createAgentSidebarButton();
                                row.parentElement.insertBefore(sideBtn, row);
                            } else if (newChatEl && newChatEl.parentElement) {
                                const insertTarget = newChatEl.closest('side-nav-action-button') || newChatEl;
                                const sideBtn = createAgentSidebarButton();
                                insertTarget.insertAdjacentElement('afterend', sideBtn);
                            }
                        }

                        // 3) Tag Angular CDK overlay panes (tooltips & popup menus/submenus like Model Picker, Thinking level, More tools)
                        const panes = document.querySelectorAll('.cdk-overlay-pane');
                        for (const pane of panes) {
                            const rect = pane.getBoundingClientRect();
                            if (rect.width <= 0 && rect.height <= 0) continue;
                            const tooltipEl = pane.querySelector('[role="tooltip"], .mdc-tooltip__surface, .mat-mdc-tooltip-surface, mat-tooltip-component');
                            if (tooltipEl) {
                                if (pane.getAttribute('data-geminidesk-overlay') !== 'tooltip') {
                                    pane.setAttribute('data-geminidesk-overlay', 'tooltip');
                                }
                                continue;
                            }
                            const menuTarget = pane.querySelector('.mat-mdc-menu-panel, .mdc-menu-surface, .mat-mdc-select-panel, .mat-mdc-dialog-surface, [role="menu"], [role="listbox"]')
                                || pane.firstElementChild;
                            if (menuTarget && menuTarget.querySelector('button, [role="menuitem"], [role="option"], [role="switch"], a')) {
                                if (menuTarget.getAttribute('data-geminidesk-overlay') !== 'glass-menu') {
                                    menuTarget.setAttribute('data-geminidesk-overlay', 'glass-menu');
                                }
                            }
                        }
                    } catch (_) {
                        // Never interfere with page execution
                    }
                }

                window.__geminiDeskMarkDom = markGeminiDeskDom;

                let domMarkQueued = false;
                function scheduleDomMark() {
                    if (domMarkQueued) return;
                    domMarkQueued = true;
                    requestAnimationFrame(() => {
                        domMarkQueued = false;
                        markGeminiDeskDom();
                    });
                }

                function installObserver() {
                    if (!window.__geminiDeskCssObserver) {
                        const target = document.head || document.documentElement;
                        if (target) {
                            const observer = new MutationObserver(() => {
                                if (applying) return;
                                const parent = document.head || document.documentElement;
                                if (!parent) return;
                                const style = document.getElementById(STYLE_ID);
                                if (!style || style.parentNode !== parent || parent.lastElementChild !== style) {
                                    applyCss(window.__geminiDeskCssText || '');
                                }
                            });
                            observer.observe(target, { childList: true });
                            window.__geminiDeskCssObserver = observer;
                        }
                    }

                    if (!window.__geminiDeskDomObserver && document.body) {
                        const domObserver = new MutationObserver(() => scheduleDomMark());
                        domObserver.observe(document.body, { childList: true, subtree: true, attributes: true, attributeFilter: ['aria-selected', 'aria-pressed', 'aria-checked', 'class'] });
                        window.__geminiDeskDomObserver = domObserver;
                        markGeminiDeskDom();
                    }
                }

                if (document.head || document.documentElement) {
                    applyCss(window.__geminiDeskCssText);
                    installObserver();
                }

                document.addEventListener('DOMContentLoaded', () => {
                    applyCss(window.__geminiDeskCssText);
                    if (window.__geminiDeskCssObserver) {
                        window.__geminiDeskCssObserver.disconnect();
                        window.__geminiDeskCssObserver = null;
                    }
                    if (window.__geminiDeskDomObserver) {
                        window.__geminiDeskDomObserver.disconnect();
                        window.__geminiDeskDomObserver = null;
                    }
                    installObserver();
                }, { once: true });
            })();
            """;
    }

    private void StartWatcher()
    {
        lock (_watcherSync)
        {
            if (_disposed || _watcher is not null) return;

            var dir = Path.GetDirectoryName(CssFilePath);
            if (string.IsNullOrEmpty(dir)) return;

            Directory.CreateDirectory(dir);

            _debounceTimer = new System.Threading.Timer(_ =>
            {
                if (_disposed) return;
                _dispatcher.BeginInvoke(async () =>
                {
                    if (!_disposed)
                    {
                        await ReloadAndInjectAsync();
                    }
                });
            }, null, Timeout.Infinite, Timeout.Infinite);

            // Watch all files in DataDirectory and filter to custom.css so atomic rename-saves are caught.
            _watcher = new FileSystemWatcher(dir)
            {
                Filter = "*.*",
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName | NotifyFilters.CreationTime,
                IncludeSubdirectories = false,
                EnableRaisingEvents = true
            };

            _watcher.Changed += OnFileEvent;
            _watcher.Created += OnFileEvent;
            _watcher.Renamed += OnRenamedEvent;
        }
    }

    private void OnFileEvent(object sender, FileSystemEventArgs e)
    {
        if (string.Equals(e.Name, Path.GetFileName(CssFilePath), StringComparison.OrdinalIgnoreCase))
        {
            ScheduleDebouncedReload();
        }
    }

    private void OnRenamedEvent(object sender, RenamedEventArgs e)
    {
        if (string.Equals(e.Name, Path.GetFileName(CssFilePath), StringComparison.OrdinalIgnoreCase) ||
            string.Equals(e.OldName, Path.GetFileName(CssFilePath), StringComparison.OrdinalIgnoreCase))
        {
            ScheduleDebouncedReload();
        }
    }

    private void ScheduleDebouncedReload()
    {
        lock (_watcherSync)
        {
            if (_disposed) return;
            _debounceTimer?.Change(DebounceMs, Timeout.Infinite);
        }
    }

    private string ReadCssWithRetry()
    {
        for (int attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                if (!File.Exists(CssFilePath))
                    return string.Empty;

                using var fs = new FileStream(CssFilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(fs, Encoding.UTF8);
                return reader.ReadToEnd();
            }
            catch (IOException) when (attempt < 4)
            {
                Thread.Sleep(60);
            }
            catch (Exception ex)
            {
                AppLogger.Warn($"Error reading custom.css: {ex.Message}");
                return CurrentCss;
            }
        }

        return CurrentCss;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        lock (_watcherSync)
        {
            if (_watcher is not null)
            {
                _watcher.EnableRaisingEvents = false;
                _watcher.Changed -= OnFileEvent;
                _watcher.Created -= OnFileEvent;
                _watcher.Renamed -= OnRenamedEvent;
                _watcher.Dispose();
                _watcher = null;
            }

            _debounceTimer?.Dispose();
            _debounceTimer = null;
        }
    }
}
