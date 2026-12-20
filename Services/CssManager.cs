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
    private volatile bool _disposed;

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

    private const string BuiltinSwitcherCss = """
        [data-geminidesk-mode-switch="wrap"]{width:100%!important;margin:0 0 10px 0!important;padding:0!important;box-sizing:border-box!important}
        bard-sidenav:not(.sidenav-open) [data-geminidesk-mode-switch="wrap"],.sidenav-with-history-container:not(.expanded) [data-geminidesk-mode-switch="wrap"]{display:none!important}
        [data-geminidesk-mode-switch="pill"]{position:relative!important;display:grid!important;grid-template-columns:1fr 1fr!important;align-items:center!important;width:100%!important;height:38px!important;padding:3px!important;box-sizing:border-box!important;border-radius:9999px!important;background:rgba(255,255,255,0.055)!important;backdrop-filter:blur(22px) saturate(145%)!important;-webkit-backdrop-filter:blur(22px) saturate(145%)!important;border:1px solid rgba(255,255,255,0.13)!important;box-shadow:0 6px 18px rgba(0,0,0,0.30),inset 0 1px 0 rgba(255,255,255,0.07)!important}
        [data-geminidesk-mode-switch="thumb"]{position:absolute!important;top:3px!important;left:3px!important;width:calc(50% - 3px)!important;height:calc(100% - 6px)!important;border-radius:9999px!important;pointer-events:none!important;z-index:0!important;box-sizing:border-box!important;background:rgba(255,255,255,0.16)!important;border:1px solid rgba(255,255,255,0.14)!important;box-shadow:inset 0 1px 0 rgba(255,255,255,0.14),0 2px 8px rgba(0,0,0,0.22)!important;transform:translateX(0%)!important;transition:transform 145ms cubic-bezier(0.22,1,0.36,1)!important;will-change:transform!important}
        [data-geminidesk-mode-switch="pill"][data-active="agent"] [data-geminidesk-mode-switch="thumb"]{transform:translateX(100%)!important}
        [data-geminidesk-mode-switch="pill"].gd-no-anim [data-geminidesk-mode-switch="thumb"]{transition:none!important}
        bard-sidenav [data-geminidesk-mode-switch="btn"],[data-geminidesk-mode-switch="btn"]{position:relative!important;z-index:1!important;width:100%!important;height:100%!important;margin:0!important;padding:0 10px!important;border:none!important;border-radius:9999px!important;background:transparent!important;background-color:transparent!important;box-shadow:none!important;color:rgba(255,255,255,0.68)!important;font-family:'Google Sans Flex','Google Sans','Segoe UI',sans-serif!important;font-size:13px!important;font-weight:500!important;line-height:17px!important;display:inline-flex!important;align-items:center!important;justify-content:center!important;gap:6px!important;cursor:pointer!important;user-select:none!important;outline:none!important;box-sizing:border-box!important;transition:color 180ms ease!important}
        bard-sidenav [data-geminidesk-mode-switch="btn"]:hover,[data-geminidesk-mode-switch="btn"]:hover{background:transparent!important;color:rgba(255,255,255,0.94)!important}
        bard-sidenav [data-geminidesk-mode-switch="btn"][aria-selected="true"],[data-geminidesk-mode-switch="btn"][aria-selected="true"]{background:transparent!important;color:#FFFFFF!important}
        [data-geminidesk-mode-switch="btn"] svg{flex-shrink:0!important;display:block!important}
        """;

    private static string BuildDocumentCreatedScript(string css)
    {
        string cssJson = JsonSerializer.Serialize(css);
        string builtinCssJson = JsonSerializer.Serialize(BuiltinSwitcherCss);
        return $$"""
            (() => {
                if (location.hostname !== 'gemini.google.com' && !location.hostname.endsWith('.gemini.google.com')) return;

                const BUILTIN_STYLE_ID = 'geminidesk-builtin-css';
                const STYLE_ID = 'geminidesk-custom-css';
                const BUILTIN_CSS = {{builtinCssJson}};
                window.__geminiDeskCssText = {{cssJson}};

                let applying = false;

                function applyCss(cssText) {
                    if (applying) return;
                    const parent = document.head || document.documentElement;
                    if (!parent) return;

                    applying = true;
                    try {
                        let builtin = document.getElementById(BUILTIN_STYLE_ID);
                        if (!builtin) {
                            builtin = document.createElement('style');
                            builtin.id = BUILTIN_STYLE_ID;
                            builtin.type = 'text/css';
                            builtin.textContent = BUILTIN_CSS;
                            parent.appendChild(builtin);
                        }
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

                // Forward GeminiDesk app-level shortcuts reliably even while WebView2 holds Win32 keyboard focus.
                if (!window.__geminiDeskGlobalShortcutsInstalled) {
                    window.__geminiDeskGlobalShortcutsInstalled = true;
                    document.addEventListener('keydown', (e) => {
                        if (!window.chrome || !window.chrome.webview) return;
                        if (e.ctrlKey && e.shiftKey && !e.altKey && !e.metaKey) {
                            const k = (e.key || '').toLowerCase();
                            if (k === 'a') {
                                e.preventDefault();
                                e.stopPropagation();
                                window.chrome.webview.postMessage({ type: 'switch_to_agent', animated: false });
                            } else if (k === 'r') {
                                e.preventDefault();
                                e.stopPropagation();
                                window.chrome.webview.postMessage({ type: 'reload_css' });
                            }
                        } else if (e.ctrlKey && !e.shiftKey && !e.altKey && !e.metaKey && (e.key || '').toLowerCase() === 'n') {
                            e.preventDefault();
                            e.stopPropagation();
                            window.chrome.webview.postMessage({ type: 'new_chat' });
                        } else if (e.key === 'Escape' && !e.ctrlKey && !e.shiftKey && !e.altKey && !e.metaKey) {
                            const hasOpenOverlay = document.querySelector('.cdk-overlay-pane [role="menu"], .cdk-overlay-pane [role="dialog"], .cdk-overlay-pane [role="listbox"]');
                            if (!hasOpenOverlay) {
                                window.chrome.webview.postMessage({ type: 'escape_pressed' });
                            }
                        }
                    }, true);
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

                        // 2b) Inject a Trusted-Types-safe, frosted-glass "Gemini | Agent" segmented pill switcher
                        //     inside Gemini's left sidebar (below the Gemini brand header and right above "New chat").
                        //     NEVER use innerHTML on gemini.google.com!
                        const existingOldBtn = document.querySelector('[data-geminidesk-agent-btn="sidebar"]');
                        if (existingOldBtn) existingOldBtn.remove();

                        if (!document.querySelector('[data-geminidesk-mode-switch="wrap"]')) {
                            const createModeSwitcher = () => {
                                const wrap = document.createElement('div');
                                wrap.setAttribute('data-geminidesk-mode-switch', 'wrap');

                                const pill = document.createElement('div');
                                pill.setAttribute('data-geminidesk-mode-switch', 'pill');
                                pill.setAttribute('data-active', 'gemini');
                                pill.setAttribute('role', 'tablist');
                                pill.setAttribute('aria-label', 'Workspace mode');

                                const thumb = document.createElement('div');
                                thumb.setAttribute('data-geminidesk-mode-switch', 'thumb');
                                thumb.setAttribute('aria-hidden', 'true');
                                pill.appendChild(thumb);

                                const svgNS = 'http://www.w3.org/2000/svg';

                                const makeBtn = (mode, labelText, buildSvg) => {
                                    const btn = document.createElement('button');
                                    btn.type = 'button';
                                    btn.setAttribute('data-geminidesk-mode-switch', 'btn');
                                    btn.setAttribute('data-mode', mode);
                                    btn.setAttribute('role', 'tab');
                                    btn.setAttribute('aria-selected', mode === 'gemini' ? 'true' : 'false');
                                    btn.title = mode === 'agent'
                                        ? 'Switch to Agent mode (Ctrl+Shift+A)'
                                        : 'Gemini Web mode';

                                    const svg = buildSvg(svgNS);
                                    const span = document.createElement('span');
                                    span.textContent = labelText;

                                    btn.appendChild(svg);
                                    btn.appendChild(span);

                                    btn.addEventListener('click', (ev) => {
                                        ev.preventDefault();
                                        ev.stopPropagation();
                                        if (mode === 'agent') {
                                            if (pill.getAttribute('data-active') === 'agent') return;
                                            if (typeof window.__geminiDeskSetModeSwitch === 'function') {
                                                window.__geminiDeskSetModeSwitch('agent', true);
                                            }
                                            if (window.chrome && window.chrome.webview) {
                                                window.chrome.webview.postMessage({ type: 'switch_to_agent', animated: true });
                                            }
                                        } else {
                                            if (typeof window.__geminiDeskSetModeSwitch === 'function') {
                                                window.__geminiDeskSetModeSwitch('gemini', true);
                                            }
                                        }
                                    });
                                    return btn;
                                };

                                const buildGeminiIcon = (ns) => {
                                    const svg = document.createElementNS(ns, 'svg');
                                    svg.setAttribute('width', '14');
                                    svg.setAttribute('height', '14');
                                    svg.setAttribute('viewBox', '0 0 24 24');
                                    svg.setAttribute('fill', 'currentColor');
                                    svg.setAttribute('aria-hidden', 'true');
                                    const path = document.createElementNS(ns, 'path');
                                    path.setAttribute('d', 'M12 2C12 7.5 16.5 12 22 12C16.5 12 12 16.5 12 22C12 16.5 7.5 12 2 12C7.5 12 12 7.5 12 2Z');
                                    svg.appendChild(path);
                                    return svg;
                                };

                                const buildAgentIcon = (ns) => {
                                    const svg = document.createElementNS(ns, 'svg');
                                    svg.setAttribute('width', '14');
                                    svg.setAttribute('height', '14');
                                    svg.setAttribute('viewBox', '0 0 24 24');
                                    svg.setAttribute('fill', 'none');
                                    svg.setAttribute('stroke', 'currentColor');
                                    svg.setAttribute('stroke-width', '2');
                                    svg.setAttribute('stroke-linecap', 'round');
                                    svg.setAttribute('stroke-linejoin', 'round');
                                    svg.setAttribute('aria-hidden', 'true');
                                    const poly = document.createElementNS(ns, 'polyline');
                                    poly.setAttribute('points', '4 17 10 11 4 5');
                                    const line = document.createElementNS(ns, 'line');
                                    line.setAttribute('x1', '12');
                                    line.setAttribute('y1', '19');
                                    line.setAttribute('x2', '20');
                                    line.setAttribute('y2', '19');
                                    svg.appendChild(poly);
                                    svg.appendChild(line);
                                    return svg;
                                };

                                pill.appendChild(makeBtn('gemini', 'Gemini', buildGeminiIcon));
                                pill.appendChild(makeBtn('agent', 'Agent', buildAgentIcon));
                                wrap.appendChild(pill);
                                return wrap;
                            };

                            window.__geminiDeskSetModeSwitch = (mode, animate, ackToken) => {
                                const pill = document.querySelector('[data-geminidesk-mode-switch="pill"]');
                                if (pill) {
                                    if (!animate) {
                                        pill.classList.add('gd-no-anim');
                                    } else {
                                        pill.classList.remove('gd-no-anim');
                                    }
                                    pill.setAttribute('data-active', mode === 'agent' ? 'agent' : 'gemini');
                                    for (const b of pill.querySelectorAll('[data-geminidesk-mode-switch="btn"]')) {
                                        b.setAttribute('aria-selected', b.getAttribute('data-mode') === mode ? 'true' : 'false');
                                    }
                                    if (!animate) {
                                        void pill.offsetWidth;
                                        pill.classList.remove('gd-no-anim');
                                    }
                                }
                                if (ackToken && window.chrome && window.chrome.webview) {
                                    requestAnimationFrame(() => {
                                        requestAnimationFrame(() => {
                                            window.chrome.webview.postMessage({ type: 'paint_ack', token: ackToken });
                                        });
                                    });
                                }
                            };

                            const topActionList = document.querySelector('side-navigation-content .top-action-list, bard-sidenav .top-action-list');
                            if (topActionList) {
                                topActionList.insertBefore(createModeSwitcher(), topActionList.firstChild);
                            } else {
                                // Fallback: locate "New chat" and insert immediately above it
                                const navEls = document.querySelectorAll('a, button, [role="button"]');
                                let newChatEl = null;
                                for (const el of navEls) {
                                    const rect = el.getBoundingClientRect();
                                    if (rect.width <= 20 || rect.height <= 16 || rect.left > 240 || rect.top > 240) continue;
                                    const aria = (el.getAttribute('aria-label') || '').trim().toLowerCase();
                                    const txt = (el.textContent || '').replace(/\s+/g, ' ').trim().toLowerCase();
                                    if (aria === 'new chat' || aria === 'محادثة جديدة' || txt === 'new chat' || txt === 'محادثة جديدة') {
                                        newChatEl = el;
                                        break;
                                    }
                                }
                                if (newChatEl && newChatEl.parentElement) {
                                    const insertTarget = newChatEl.closest('mat-nav-list, side-nav-action-button, gem-nav-list-item') || newChatEl;
                                    insertTarget.parentElement.insertBefore(createModeSwitcher(), insertTarget);
                                }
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
