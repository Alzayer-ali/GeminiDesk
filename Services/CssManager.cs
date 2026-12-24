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
    private const string ThemeVersionMarker = "/* GeminiDesk-Theme-Version: 10 */";
    private const int DebounceMs = 250;

    private readonly Dispatcher _dispatcher;
    private readonly object _watcherSync = new();

    private CoreWebView2? _webView;
    private string? _documentCreatedScriptId;
    private FileSystemWatcher? _watcher;
    private System.Threading.Timer? _debounceTimer;
    private string _initialTheme = "dark";
    private volatile bool _disposed;

    public string CssFilePath => AppPaths.UserCssPath;
    public string CurrentCss { get; private set; } = string.Empty;

    public event Action<string>? CssReloaded;

    public CssManager(Dispatcher dispatcher, string? initialTheme = null)
    {
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _initialTheme = string.Equals(initialTheme, "light", StringComparison.OrdinalIgnoreCase) ? "light" : "dark";
        EnsureCssFileSeeded();
        CurrentCss = ReadCssWithRetry();
    }

    public void EnsureCssFileSeeded()
    {
        try
        {
            Directory.CreateDirectory(AppPaths.DataDirectory);

            bool shouldSeed = !File.Exists(CssFilePath);
            bool isLegacyDarkOnlyUpgrade = false;
            if (!shouldSeed)
            {
                var existing = File.ReadAllText(CssFilePath, Encoding.UTF8);
                if (string.IsNullOrWhiteSpace(existing) ||
                    existing.TrimStart().StartsWith(PlaceholderMarker, StringComparison.Ordinal))
                {
                    shouldSeed = true;
                }
                else if (!existing.Contains(ThemeVersionMarker, StringComparison.Ordinal) &&
                         existing.Contains("GeminiDesk custom.css", StringComparison.Ordinal) &&
                         (existing.Contains("/* GeminiDesk-Theme-Version: 2 */", StringComparison.Ordinal) ||
                          existing.Contains("/* GeminiDesk-Theme-Version: 3 */", StringComparison.Ordinal) ||
                          existing.Contains("/* GeminiDesk-Theme-Version: 4 */", StringComparison.Ordinal) ||
                          existing.Contains("/* GeminiDesk-Theme-Version: 5 */", StringComparison.Ordinal) ||
                          existing.Contains("/* GeminiDesk-Theme-Version: 6 */", StringComparison.Ordinal) ||
                          existing.Contains("/* GeminiDesk-Theme-Version: 7 */", StringComparison.Ordinal) ||
                          existing.Contains("/* GeminiDesk-Theme-Version: 8 */", StringComparison.Ordinal) ||
                          existing.Contains("/* GeminiDesk-Theme-Version: 9 */", StringComparison.Ordinal) ||
                          (existing.Contains("body.lm-component-theme", StringComparison.Ordinal) &&
                           !existing.Contains("data-geminidesk-theme=\"light\"", StringComparison.Ordinal))))
                {
                    // Upgrade older bundled custom.css versions cleanly while keeping a backup.
                    shouldSeed = true;
                    isLegacyDarkOnlyUpgrade = true;
                }
            }

            if (shouldSeed && File.Exists(AppPaths.BundledCssPath))
            {
                if (isLegacyDarkOnlyUpgrade && File.Exists(CssFilePath))
                {
                    string backupPath = CssFilePath + ".prev.bak";
                    try
                    {
                        File.Copy(CssFilePath, backupPath, overwrite: true);
                    }
                    catch
                    {
                        // Best-effort backup.
                    }
                }

                File.Copy(AppPaths.BundledCssPath, CssFilePath, overwrite: true);
                AppLogger.Info(isLegacyDarkOnlyUpgrade
                    ? $"Upgraded custom.css to floating-sidebar v3 at {CssFilePath}"
                    : $"Seeded custom.css to {CssFilePath}");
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

        string script = BuildDocumentCreatedScript(css, _initialTheme);
        _documentCreatedScriptId = await _webView.AddScriptToExecuteOnDocumentCreatedAsync(script);
    }

    public void SetKnownTheme(string theme)
    {
        _initialTheme = string.Equals(theme, "light", StringComparison.OrdinalIgnoreCase) ? "light" : "dark";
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
                    if (typeof window.__geminiDeskSyncTheme === 'function') {
                        window.__geminiDeskSyncTheme(true);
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
        [data-geminidesk-mode-switch="pill"]{position:relative!important;display:grid!important;grid-template-columns:1fr 1fr!important;align-items:center!important;width:100%!important;height:38px!important;padding:3px!important;box-sizing:border-box!important;border-radius:9999px!important;background:rgba(255,255,255,0.055)!important;border:1px solid rgba(255,255,255,0.13)!important;box-shadow:inset 0 1px 0 rgba(255,255,255,0.07)!important}
        [data-geminidesk-mode-switch="thumb"]{position:absolute!important;top:3px!important;left:3px!important;width:calc(50% - 3px)!important;height:calc(100% - 6px)!important;border-radius:9999px!important;pointer-events:none!important;z-index:0!important;box-sizing:border-box!important;background:rgba(255,255,255,0.16)!important;border:1px solid rgba(255,255,255,0.14)!important;box-shadow:inset 0 1px 0 rgba(255,255,255,0.14),0 2px 8px rgba(0,0,0,0.22)!important;transform:translateX(0%)!important;transition:transform 145ms cubic-bezier(0.22,1,0.36,1)!important;will-change:transform!important}
        [data-geminidesk-mode-switch="pill"][data-active="agent"] [data-geminidesk-mode-switch="thumb"]{transform:translateX(100%)!important}
        [data-geminidesk-mode-switch="pill"].gd-no-anim [data-geminidesk-mode-switch="thumb"]{transition:none!important}
        bard-sidenav [data-geminidesk-mode-switch="btn"],[data-geminidesk-mode-switch="btn"]{position:relative!important;z-index:1!important;width:100%!important;height:100%!important;margin:0!important;padding:0 10px!important;border:none!important;border-radius:9999px!important;background:transparent!important;background-color:transparent!important;box-shadow:none!important;color:rgba(255,255,255,0.68)!important;font-family:'Google Sans Flex','Google Sans','Segoe UI',sans-serif!important;font-size:13px!important;font-weight:500!important;line-height:17px!important;display:inline-flex!important;align-items:center!important;justify-content:center!important;gap:6px!important;cursor:pointer!important;user-select:none!important;outline:none!important;box-sizing:border-box!important;transition:color 180ms ease!important}
        bard-sidenav [data-geminidesk-mode-switch="btn"]:hover,[data-geminidesk-mode-switch="btn"]:hover{background:transparent!important;color:rgba(255,255,255,0.94)!important}
        bard-sidenav [data-geminidesk-mode-switch="btn"][aria-selected="true"],[data-geminidesk-mode-switch="btn"][aria-selected="true"]{background:transparent!important;color:#FFFFFF!important}
        :root[data-geminidesk-theme="light"] [data-geminidesk-mode-switch="pill"],body.light-theme [data-geminidesk-mode-switch="pill"]{background:rgba(15,23,42,0.055)!important;border:1px solid rgba(15,23,42,0.08)!important;box-shadow:inset 0 1px 2px rgba(15,23,42,0.05)!important}
        :root[data-geminidesk-theme="light"] [data-geminidesk-mode-switch="thumb"],body.light-theme [data-geminidesk-mode-switch="thumb"]{background:rgba(255,255,255,0.96)!important;border:1px solid rgba(15,23,42,0.08)!important;box-shadow:0 2px 8px rgba(15,23,42,0.10),0 1px 2px rgba(15,23,42,0.05)!important}
        :root[data-geminidesk-theme="light"] bard-sidenav [data-geminidesk-mode-switch="btn"],:root[data-geminidesk-theme="light"] [data-geminidesk-mode-switch="btn"],body.light-theme bard-sidenav [data-geminidesk-mode-switch="btn"],body.light-theme [data-geminidesk-mode-switch="btn"]{color:#5F6368!important}
        :root[data-geminidesk-theme="light"] bard-sidenav [data-geminidesk-mode-switch="btn"]:hover,:root[data-geminidesk-theme="light"] [data-geminidesk-mode-switch="btn"]:hover,body.light-theme bard-sidenav [data-geminidesk-mode-switch="btn"]:hover,body.light-theme [data-geminidesk-mode-switch="btn"]:hover{background:transparent!important;color:#1F1F1F!important}
        :root[data-geminidesk-theme="light"] bard-sidenav [data-geminidesk-mode-switch="btn"][aria-selected="true"],:root[data-geminidesk-theme="light"] [data-geminidesk-mode-switch="btn"][aria-selected="true"],body.light-theme bard-sidenav [data-geminidesk-mode-switch="btn"][aria-selected="true"],body.light-theme [data-geminidesk-mode-switch="btn"][aria-selected="true"]{background:transparent!important;color:#1F1F1F!important}
        [data-geminidesk-mode-switch="btn"] svg{flex-shrink:0!important;display:block!important}
        """;

    private static string BuildDocumentCreatedScript(string css, string initialTheme)
    {
        string cssJson = JsonSerializer.Serialize(css);
        string builtinCssJson = JsonSerializer.Serialize(BuiltinSwitcherCss);
        string initialThemeJson = JsonSerializer.Serialize(initialTheme);
        return $$"""
            (() => {
                if (location.hostname !== 'gemini.google.com' && !location.hostname.endsWith('.gemini.google.com')) return;

                const BUILTIN_STYLE_ID = 'geminidesk-builtin-css';
                const STYLE_ID = 'geminidesk-custom-css';
                const BUILTIN_CSS = {{builtinCssJson}};
                const INITIAL_THEME = {{initialThemeJson}};
                window.__geminiDeskCssText = {{cssJson}};

                if (document.documentElement && !document.documentElement.getAttribute('data-geminidesk-theme')) {
                    document.documentElement.setAttribute('data-geminidesk-theme', INITIAL_THEME);
                }

                function parseColorLuminance(col) {
                    if (!col) return null;
                    const s = col.trim();
                    const rgb = s.match(/rgba?\(\s*(\d+)\s*,\s*(\d+)\s*,\s*(\d+)/);
                    if (rgb) {
                        return 0.299 * Number(rgb[1]) + 0.587 * Number(rgb[2]) + 0.114 * Number(rgb[3]);
                    }
                    const hex = s.match(/^#([0-9a-f]{3}|[0-9a-f]{6})$/i);
                    if (hex) {
                        let h = hex[1];
                        if (h.length === 3) h = h[0]+h[0]+h[1]+h[1]+h[2]+h[2];
                        const r = parseInt(h.slice(0, 2), 16);
                        const g = parseInt(h.slice(2, 4), 16);
                        const b = parseInt(h.slice(4, 6), 16);
                        return 0.299 * r + 0.587 * g + 0.114 * b;
                    }
                    return null;
                }

                function detectGeminiTheme() {
                    const body = document.body;
                    const host = document.querySelector('.theme-host');
                    const hasLight = (body && body.classList.contains('light-theme')) ||
                                     (host && host.classList.contains('light-theme'));
                    const hasDark = (body && body.classList.contains('dark-theme')) ||
                                    (host && host.classList.contains('dark-theme'));
                    if (hasLight && !hasDark) return 'light';
                    if (hasDark && !hasLight) return 'dark';

                    // Only inspect computed styles once Gemini's Angular shell is mounted (prevents pre-boot black-text false light flash).
                    const appMounted = !!(host || document.querySelector('bard-sidenav, chat-window, input-area-container, main'));
                    if (!appMounted) return INITIAL_THEME || 'dark';

                    try {
                        const probe = host || document.querySelector('bard-sidenav, chat-window, main') || body;
                        if (probe) {
                            const cs = getComputedStyle(probe);
                            const onSurface = cs.getPropertyValue('--gem-sys-color--on-surface') ||
                                              cs.getPropertyValue('--lumi-sys-color--on-surface') || '';
                            const tokenLum = parseColorLuminance(onSurface);
                            if (tokenLum !== null) {
                                return tokenLum < 128 ? 'light' : 'dark';
                            }
                            const scheme = (cs.colorScheme || '').toLowerCase();
                            if (scheme === 'light') return 'light';
                            if (scheme === 'dark') return 'dark';
                            const textLum = parseColorLuminance(cs.color);
                            if (textLum !== null) {
                                return textLum < 128 ? 'light' : 'dark';
                            }
                        }
                    } catch (_) {}
                    return INITIAL_THEME || 'dark';
                }

                function syncGeminiTheme(forcePost) {
                    try {
                        const theme = detectGeminiTheme();
                        if (document.documentElement && document.documentElement.getAttribute('data-geminidesk-theme') !== theme) {
                            document.documentElement.setAttribute('data-geminidesk-theme', theme);
                        }
                        if (forcePost || window.__geminiDeskLastTheme !== theme) {
                            window.__geminiDeskLastTheme = theme;
                            if (window.chrome && window.chrome.webview) {
                                window.chrome.webview.postMessage({ type: 'theme_changed', theme });
                            }
                        }
                    } catch (_) {}
                }

                window.__geminiDeskSyncTheme = syncGeminiTheme;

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
                        } else if (e.ctrlKey && !e.shiftKey && !e.altKey && !e.metaKey && e.key === ',') {
                            e.preventDefault();
                            e.stopPropagation();
                            window.chrome.webview.postMessage({ type: 'open_settings' });
                        } else if (e.key === 'Escape' && !e.ctrlKey && !e.shiftKey && !e.altKey && !e.metaKey) {
                            const hasOpenOverlay = document.querySelector('.cdk-overlay-pane [role="menu"], .cdk-overlay-pane [role="dialog"], .cdk-overlay-pane [role="listbox"]');
                            if (!hasOpenOverlay) {
                                window.chrome.webview.postMessage({ type: 'escape_pressed' });
                            }
                        }
                    }, true);
                }

                window.__geminiDeskApplyCss = applyCss;

                let sidenavAnimUntil = 0;
                let sidenavOpeningFlushUntil = 0;
                const queuedIdleCallbacks = new Map();

                // 1) Smart requestIdleCallback scheduler:
                //    - Track pending rIC callbacks so when sidebar OPENS we flush them immediately BEFORE frame 1
                //      of the GPU glide (so Notebooks is already mounted — ZERO late pop-in & ZERO mid-glide stall!).
                //    - Once the 240ms GPU glide is in motion, defer any subsequent non-urgent idle work until after the glide.
                if (!window.__geminiDeskRicPatched && typeof window.requestIdleCallback === 'function') {
                    window.__geminiDeskRicPatched = true;
                    const origRIC = window.requestIdleCallback.bind(window);
                    const origCancelRIC = typeof window.cancelIdleCallback === 'function' ? window.cancelIdleCallback.bind(window) : null;
                    let fakeRicId = 900000;

                    window.__geminiDeskFlushIdle = function() {
                        if (queuedIdleCallbacks.size === 0) return 0;
                        const items = Array.from(queuedIdleCallbacks.values());
                        queuedIdleCallbacks.clear();
                        for (const item of items) {
                            if (origCancelRIC && item.nativeId) {
                                try { origCancelRIC(item.nativeId); } catch (_) {}
                            }
                            try {
                                item.cb({ didTimeout: true, timeRemaining: () => 50 });
                            } catch (_) {}
                        }
                        return items.length;
                    };

                    if (origCancelRIC) {
                        window.cancelIdleCallback = function(id) {
                            const item = queuedIdleCallbacks.get(id);
                            if (item) {
                                queuedIdleCallbacks.delete(id);
                                if (item.nativeId) {
                                    try { origCancelRIC(item.nativeId); } catch (_) {}
                                }
                                return;
                            }
                            return origCancelRIC(id);
                        };
                    }

                    window.requestIdleCallback = function(cb, opts) {
                        if (typeof cb !== 'function') return origRIC(cb, opts);
                        const id = ++fakeRicId;
                        if (Date.now() < sidenavOpeningFlushUntil) {
                            Promise.resolve().then(() => {
                                try { cb({ didTimeout: true, timeRemaining: () => 50 }); } catch (_) {}
                            });
                            return id;
                        }
                        const entry = { id, cb, opts, nativeId: 0 };
                        queuedIdleCallbacks.set(id, entry);
                        const scheduleNative = () => {
                            if (!queuedIdleCallbacks.has(id)) return;
                            entry.nativeId = origRIC(function(deadline) {
                                if (!queuedIdleCallbacks.has(id)) return;
                                const rem = sidenavAnimUntil - Date.now();
                                if (rem > 0) {
                                    setTimeout(scheduleNative, rem + 24);
                                    return;
                                }
                                queuedIdleCallbacks.delete(id);
                                return cb(deadline);
                            }, opts);
                        };
                        scheduleNative();
                        return id;
                    };
                }

                // 2) Intercept Angular's 30-frame `width` WAAPI animation on bard-sidenav on desktop (>= 960px)
                //    so we drive a 100% GPU-composited clip-path + translate3d FLIP animation with ZERO per-frame reflows!
                const origElemAnimate = Element.prototype.animate;
                if (!window.__geminiDeskAnimatePatched && typeof origElemAnimate === 'function') {
                    window.__geminiDeskAnimatePatched = true;
                    Element.prototype.animate = function(keyframes, options) {
                        if (this && this.tagName === 'BARD-SIDENAV' && window.innerWidth >= 960) {
                            const kfArr = Array.isArray(keyframes) ? keyframes : (keyframes ? [keyframes] : []);
                            const touchesWidth = kfArr.some(k => k && ('width' in k));
                            if (touchesWidth) {
                                return origElemAnimate.call(this, [{ opacity: 1 }, { opacity: 1 }], { duration: 1, fill: 'none' });
                            }
                        }
                        return origElemAnimate.call(this, keyframes, options);
                    };
                }

                function beginSidenavAnimationWindow(ms, isOpening) {
                    if (isOpening) {
                        sidenavOpeningFlushUntil = Date.now() + 60;
                    } else {
                        sidenavAnimUntil = Math.max(sidenavAnimUntil, Date.now() + (ms || 290));
                    }
                }

                // 3) Pure GPU-composited sidebar open/close controller (clip-path on card + translate3d FLIP on chat content)
                function installGpuSidenavController() {
                    const sidenav = document.querySelector('bard-sidenav');
                    const container = document.querySelector('bard-sidenav-container');
                    if (!sidenav || !container || sidenav.__gdGpuBound) return;
                    sidenav.__gdGpuBound = true;

                    let lastOpen = sidenav.classList.contains('sidenav-open');
                    if (window.innerWidth >= 960) {
                        container.classList.toggle('gd-content-open', lastOpen);
                    }

                    let settleTimer = null;
                    let startRafId = 0;
                    let activeClipAnim = null;
                    let activeCapAnim = null;
                    let activeContentAnims = [];

                    const cancelActive = () => {
                        if (startRafId) { cancelAnimationFrame(startRafId); startRafId = 0; }
                        if (settleTimer) { clearTimeout(settleTimer); settleTimer = null; }
                        sidenav.style.clipPath = '';
                        if (activeClipAnim) { try { activeClipAnim.cancel(); } catch (_) {} activeClipAnim = null; }
                        if (activeCapAnim) { try { activeCapAnim.cancel(); } catch (_) {} activeCapAnim = null; }
                        for (const a of activeContentAnims) {
                            try { a.cancel(); } catch (_) {}
                        }
                        activeContentAnims = [];
                    };

                    const readWidths = () => {
                        const cs = getComputedStyle(sidenav);
                        const openW = parseFloat(cs.getPropertyValue('--bard-sidenav-open-width')) || 288;
                        const closedW = parseFloat(cs.getPropertyValue('--bard-sidenav-closed-width')) || 52;
                        const diff = Math.max(120, Math.round(openW - closedW));
                        return { openW: Math.round(openW), closedW: Math.round(closedW), diff };
                    };

                    const syncVars = (w) => {
                        document.documentElement.style.setProperty('--gd-sidenav-open-w', w.openW + 'px');
                        document.documentElement.style.setProperty('--gd-sidenav-closed-w', w.closedW + 'px');
                        document.documentElement.style.setProperty('--gd-content-open-pad', (w.openW + 10) + 'px');
                        document.documentElement.style.setProperty('--gd-content-closed-pad', (w.closedW + 10) + 'px');
                    };
                    syncVars(readWidths());

                    const runGpuMorph = (isOpen) => {
                        if (window.innerWidth < 960) {
                            cancelActive();
                            sidenav.classList.remove('gd-hold-open-width', 'gd-gpu-animating');
                            container.classList.remove('gd-content-open');
                            return;
                        }

                        cancelActive();
                        const w = readWidths();
                        syncVars(w);
                        const isRtl = (document.documentElement.dir || document.body.dir || getComputedStyle(document.documentElement).direction) === 'rtl';
                        const dur = 240;
                        const ease = 'cubic-bezier(0.22, 1, 0.36, 1)';
                        const dx = Math.round(w.diff / 2) * (isRtl ? -1 : 1);
                        const closedR = Math.ceil(w.closedW / 2);
                        const clipClosed = isRtl
                            ? `inset(0px 0px 0px ${w.diff}px round ${closedR}px)`
                            : `inset(0px ${w.diff}px 0px 0px round ${closedR}px)`;
                        const clipOpen = 'inset(0px 0px 0px 0px round 22px)';
                        const capClosed = isRtl
                            ? `translate3d(${w.diff}px, 0, 0)`
                            : `translate3d(${-w.diff}px, 0, 0)`;
                        const capOpen = 'translate3d(0px, 0, 0)';
                        const scroller = document.querySelector('infinite-scroller.chat-history');
                        const inputC = document.querySelector('input-container');
                        const contentTargets = [scroller, inputC].filter(Boolean);

                        if (isOpen) {
                            // Flush Angular @defer (Notebooks) immediately while card is held clipped at 52px for 1 frame,
                            // then start the locked 90/120fps GPU glide once Notebooks is already mounted (ZERO pop-in, ZERO mid-glide stall!)
                            sidenavOpeningFlushUntil = Date.now() + 50;
                            container.classList.remove('gd-content-open');
                            sidenav.classList.add('gd-hold-open-width', 'gd-gpu-animating');
                            sidenav.style.clipPath = clipClosed;

                            if (typeof window.__geminiDeskFlushIdle === 'function') {
                                window.__geminiDeskFlushIdle();
                            }

                            startRafId = requestAnimationFrame(() => {
                                startRafId = 0;
                                if (!lastOpen || window.innerWidth < 960) {
                                    sidenav.style.clipPath = '';
                                    return;
                                }
                                if (typeof window.__geminiDeskFlushIdle === 'function') {
                                    window.__geminiDeskFlushIdle();
                                }
                                sidenavOpeningFlushUntil = 0;
                                sidenavAnimUntil = Math.max(sidenavAnimUntil, Date.now() + dur + 45);
                                sidenav.style.clipPath = '';
                                activeClipAnim = origElemAnimate.call(
                                    sidenav,
                                    [{ clipPath: clipClosed }, { clipPath: clipOpen }],
                                    { duration: dur, easing: ease, fill: 'forwards' }
                                );
                                try {
                                    activeCapAnim = origElemAnimate.call(
                                        sidenav,
                                        [{ transform: capClosed }, { transform: capOpen }],
                                        { duration: dur, easing: ease, fill: 'forwards', pseudoElement: '::after' }
                                    );
                                } catch (_) {}
                                for (const el of contentTargets) {
                                    activeContentAnims.push(origElemAnimate.call(
                                        el,
                                        [{ transform: 'translate3d(0px, 0, 0)' }, { transform: `translate3d(${dx}px, 0, 0)` }],
                                        { duration: dur, easing: ease, fill: 'forwards' }
                                    ));
                                }
                                settleTimer = setTimeout(() => {
                                    settleTimer = null;
                                    sidenav.classList.remove('gd-hold-open-width', 'gd-gpu-animating');
                                    if (activeClipAnim) { try { activeClipAnim.cancel(); } catch (_) {} activeClipAnim = null; }
                                    if (activeCapAnim) { try { activeCapAnim.cancel(); } catch (_) {} activeCapAnim = null; }
                                    if (lastOpen && window.innerWidth >= 960) {
                                        container.classList.add('gd-content-open');
                                    }
                                    for (const a of activeContentAnims) { try { a.cancel(); } catch (_) {} }
                                    activeContentAnims = [];
                                    tagBrandLogosFast();
                                }, dur + 16);
                            });
                        } else {
                            // Commit closed padding ONCE immediately, FLIP chat content smoothly from open center -> closed center on GPU!
                            sidenavOpeningFlushUntil = 0;
                            sidenav.style.clipPath = '';
                            beginSidenavAnimationWindow(dur + 45, false);
                            sidenav.classList.add('gd-hold-open-width', 'gd-gpu-animating');
                            container.classList.remove('gd-content-open');
                            activeClipAnim = origElemAnimate.call(
                                sidenav,
                                [{ clipPath: clipOpen }, { clipPath: clipClosed }],
                                { duration: dur, easing: ease, fill: 'forwards' }
                            );
                            try {
                                activeCapAnim = origElemAnimate.call(
                                    sidenav,
                                    [{ transform: capOpen }, { transform: capClosed }],
                                    { duration: dur, easing: ease, fill: 'forwards', pseudoElement: '::after' }
                                );
                            } catch (_) {}
                            for (const el of contentTargets) {
                                activeContentAnims.push(origElemAnimate.call(
                                    el,
                                    [{ transform: `translate3d(${dx}px, 0, 0)` }, { transform: 'translate3d(0px, 0, 0)' }],
                                    { duration: dur, easing: ease }
                                ));
                            }
                            settleTimer = setTimeout(() => {
                                settleTimer = null;
                                sidenav.classList.remove('gd-hold-open-width', 'gd-gpu-animating');
                                if (activeClipAnim) { try { activeClipAnim.cancel(); } catch (_) {} activeClipAnim = null; }
                                if (activeCapAnim) { try { activeCapAnim.cancel(); } catch (_) {} activeCapAnim = null; }
                                for (const a of activeContentAnims) { try { a.cancel(); } catch (_) {} }
                                activeContentAnims = [];
                                tagBrandLogosFast();
                            }, dur + 16);
                        }
                    };

                    const classObs = new MutationObserver(() => {
                        const isOpen = sidenav.classList.contains('sidenav-open');
                        if (isOpen === lastOpen) return;
                        lastOpen = isOpen;
                        runGpuMorph(isOpen);
                    });
                    classObs.observe(sidenav, { attributes: true, attributeFilter: ['class'] });

                    window.addEventListener('resize', () => {
                        if (window.innerWidth < 960) {
                            cancelActive();
                            sidenav.classList.remove('gd-hold-open-width', 'gd-gpu-animating');
                            container.classList.remove('gd-content-open');
                        } else {
                            container.classList.toggle('gd-content-open', sidenav.classList.contains('sidenav-open'));
                        }
                    }, { passive: true });
                }

                function tagBrandLogosFast() {
                    try {
                        // Clean up any stray tags inside top-bar-actions (e.g. Task "Computer" button or conversation "..." menu)
                        for (const stray of document.querySelectorAll('top-bar-actions [data-geminidesk-brand-logo], computer-use-action-menu [data-geminidesk-brand-logo]')) {
                            stray.removeAttribute('data-geminidesk-brand-logo');
                        }
                        // Strict selector targeting ONLY Gemini's top-left floating brand logo / sidenav toggle
                        const brandCandidates = document.querySelectorAll('bard-logo:not([data-geminidesk-brand-logo]), [data-test-id*="bard-logo" i]:not([data-geminidesk-brand-logo]), [data-test-id*="side-nav-menu-button" i]:not([data-geminidesk-brand-logo]), a.side-nav-sparkle-button:not([data-geminidesk-brand-logo]), button.side-nav-sparkle-button:not([data-geminidesk-brand-logo]), a[href="/app"]:not([data-geminidesk-brand-logo]), a[href^="/app?"]:not([data-geminidesk-brand-logo]), button[aria-label*="sidebar" i]:not([data-geminidesk-brand-logo]), button[aria-label*="navigation" i]:not([data-geminidesk-brand-logo])');
                        for (const el of brandCandidates) {
                            if (el.closest('side-navigation-content, bard-sidenav, top-bar-actions, computer-use-action-menu, remy-plan-pill, chat-window, input-area-container, .cdk-overlay-container, [data-geminidesk-brand-logo="1"]')) continue;
                            el.setAttribute('data-geminidesk-brand-logo', '1');
                        }
                    } catch (_) {}
                }

                function tagOverlaysFast() {
                    try {
                        const panes = document.querySelectorAll('.cdk-overlay-pane');
                        for (const pane of panes) {
                            if (pane.childElementCount === 0) continue;
                            const tooltipEl = pane.querySelector('[role="tooltip"], .mdc-tooltip__surface, .mat-mdc-tooltip-surface, mat-tooltip-component');
                            if (tooltipEl) {
                                if (pane.getAttribute('data-geminidesk-overlay') !== 'tooltip') {
                                    pane.setAttribute('data-geminidesk-overlay', 'tooltip');
                                }
                                continue;
                            }
                            const highlightAsk = pane.querySelector('highlight-to-ask-menu');
                            if (highlightAsk) {
                                if (highlightAsk.getAttribute('data-geminidesk-overlay') !== 'highlight-ask') {
                                    highlightAsk.setAttribute('data-geminidesk-overlay', 'highlight-ask');
                                }
                                continue;
                            }
                            if (pane.classList.contains('image-expansion-dialog-panel') || pane.querySelector('expansion-dialog')) {
                                const dlgSurf = pane.querySelector('.mat-mdc-dialog-surface');
                                if (dlgSurf && dlgSurf.getAttribute('data-geminidesk-overlay') !== 'image-lightbox') {
                                    dlgSurf.setAttribute('data-geminidesk-overlay', 'image-lightbox');
                                }
                                continue;
                            }
                            const menuTarget = pane.querySelector('.mat-mdc-menu-panel, .mdc-menu-surface, .mat-mdc-select-panel, .mat-mdc-dialog-surface, [role="menu"], [role="listbox"]')
                                || pane.firstElementChild;
                            if (menuTarget && menuTarget.getAttribute('data-geminidesk-overlay') !== 'glass-menu' &&
                                menuTarget.querySelector('button, [role="menuitem"], [role="option"], [role="switch"], a, textarea, input')) {
                                menuTarget.setAttribute('data-geminidesk-overlay', 'glass-menu');
                            }
                        }
                    } catch (_) {}
                }

                function markGeminiDeskDom() {
                    try {
                        // 1) Tag exact "Get app" promo button/link so CSS can reliably hide it
                        const candidates = document.querySelectorAll('button:not([data-geminidesk-hidden]), a:not([data-geminidesk-hidden]), [data-test-id*="get-app" i]:not([data-geminidesk-hidden]), upsell-button:not([data-geminidesk-hidden]), get-app-button:not([data-geminidesk-hidden])');
                        for (const el of candidates) {
                            const aria = (el.getAttribute('aria-label') || '').trim().toLowerCase();
                            const tag = el.tagName;
                            if (tag === 'GET-APP-BUTTON' || tag === 'UPSELL-BUTTON' ||
                                aria.includes('get app') || aria.includes('get the app') || aria.includes('download app')) {
                                el.setAttribute('data-geminidesk-hidden', 'get-app');
                                continue;
                            }
                            const txt = (el.textContent || '').replace(/\s+/g, ' ').trim().toLowerCase();
                            if (txt === 'get app' || txt === 'download app') {
                                el.setAttribute('data-geminidesk-hidden', 'get-app');
                            }
                        }

                        // 2) Tag the Chat | Task segmented pill container & segments (skip expensive scan once tagged)
                        if (!document.querySelector('[data-geminidesk-pill="container"]')) {
                            const buttons = document.querySelectorAll('button, [role="tab"], [role="radio"], [role="button"]');
                            let chatBtn = null;
                            let taskBtn = null;
                            for (const btn of buttons) {
                                const txt = (btn.textContent || '').trim().toLowerCase();
                                if (txt === 'chat') {
                                    chatBtn = btn;
                                } else if (txt === 'task') {
                                    taskBtn = btn;
                                }
                                if (chatBtn && taskBtn) break;
                            }

                            if (chatBtn && taskBtn) {
                                let container = chatBtn.parentElement;
                                for (let depth = 0; depth < 4 && container; depth++) {
                                    if (container.contains(taskBtn)) {
                                        const containerText = (container.textContent || '').replace(/\s+/g, ' ').trim().toLowerCase();
                                        if (containerText.length <= 24) {
                                            container.setAttribute('data-geminidesk-pill', 'container');
                                            chatBtn.setAttribute('data-geminidesk-pill', 'segment');
                                            taskBtn.setAttribute('data-geminidesk-pill', 'segment');
                                        }
                                        break;
                                    }
                                    container = container.parentElement;
                                }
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

                        // 2c) Clean up any legacy synthetic dock and keep Gemini's own viewport-fixed top-left logo aligned
                        const legacyDock = document.querySelector('[data-geminidesk-dock="rail"]');
                        if (legacyDock) legacyDock.remove();
                        installGpuSidenavController();
                        tagBrandLogosFast();
                        tagOverlaysFast();
                    } catch (_) {
                        // Never interfere with page execution
                    }
                }

                window.__geminiDeskMarkDom = markGeminiDeskDom;

                let domMarkTimer = null;
                function scheduleDomMark(delayMs) {
                    if (domMarkTimer !== null) return;
                    const wait = Math.max(delayMs || 180, sidenavAnimUntil - Date.now() + 40);
                    domMarkTimer = setTimeout(() => {
                        domMarkTimer = null;
                        if (Date.now() < sidenavAnimUntil) {
                            scheduleDomMark(120);
                            return;
                        }
                        if (typeof requestIdleCallback === 'function') {
                            requestIdleCallback(() => markGeminiDeskDom(), { timeout: 300 });
                        } else {
                            markGeminiDeskDom();
                        }
                    }, wait);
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
                        // Separate lightweight theme observer on body only (never triggered by sidebar class toggles!)
                        const bodyThemeObs = new MutationObserver(() => syncGeminiTheme(false));
                        bodyThemeObs.observe(document.body, { attributes: true, attributeFilter: ['class'] });

                        // Child-list observer ONLY (ignores all attribute/class animations during sidebar open/close for 120fps smoothness!)
                        const domObserver = new MutationObserver((mutations) => {
                            let hasOverlay = false;
                            let hasNewNodes = false;
                            let hasTopBrandNode = false;
                            for (const m of mutations) {
                                if (m.addedNodes && m.addedNodes.length > 0) {
                                    hasNewNodes = true;
                                    const t = m.target;
                                    if (t && t.classList && (t.classList.contains('cdk-overlay-container') || t.classList.contains('cdk-overlay-pane'))) {
                                        hasOverlay = true;
                                    } else if (t && t.closest && !t.closest('bard-sidenav, side-navigation-content, chat-window, infinite-scroller')) {
                                        hasTopBrandNode = true;
                                    }
                                }
                            }
                            if (hasOverlay) tagOverlaysFast();
                            if (hasTopBrandNode) tagBrandLogosFast();
                            if (hasNewNodes && Date.now() >= sidenavAnimUntil) {
                                scheduleDomMark(260);
                            }
                        });
                        domObserver.observe(document.body, { childList: true, subtree: true });
                        window.__geminiDeskDomObserver = domObserver;
                        syncGeminiTheme(true);
                        markGeminiDeskDom();
                    }

                    if (!window.__geminiDeskThemeMediaInstalled) {
                        window.__geminiDeskThemeMediaInstalled = true;
                        if (window.matchMedia) {
                            try {
                                window.matchMedia('(prefers-color-scheme: dark)').addEventListener('change', () => {
                                    setTimeout(() => syncGeminiTheme(true), 80);
                                });
                            } catch (_) {}
                        }
                        if (document.documentElement) {
                            try {
                                const htmlObs = new MutationObserver(() => syncGeminiTheme(false));
                                htmlObs.observe(document.documentElement, { attributes: true, attributeFilter: ['class', 'style'] });
                            } catch (_) {}
                        }
                        document.addEventListener('pointerdown', (ev) => {
                            const t = ev.target;
                            if (!t || !t.closest) return;
                            const sn = t.closest('bard-sidenav, .mat-drawer.mat-sidenav');
                            const isBrand = t.closest('[data-geminidesk-brand-logo="1"]');
                            const btn = t.closest('button, [role="button"]');
                            const aria = btn ? (btn.getAttribute('aria-label') || btn.getAttribute('mattooltip') || btn.title || '').toLowerCase() : '';
                            const isToggleBtn = aria.includes('menu') || aria.includes('sidebar') || aria.includes('navigation') || aria.includes('collapse') || aria.includes('expand') || aria.includes('القائمة') || aria.includes('الشريط');
                            if (isBrand || isToggleBtn || (sn && !sn.classList.contains('sidenav-open'))) {
                                const isExpanding = !!(sn && !sn.classList.contains('sidenav-open')) || (isBrand && !document.querySelector('bard-sidenav.sidenav-open'));
                                beginSidenavAnimationWindow(290, isExpanding);
                            }
                        }, true);
                        document.addEventListener('click', (ev) => {
                            if (ev.target && ev.target.closest && ev.target.closest('.cdk-overlay-pane, [role="menu"], [role="dialog"]')) {
                                setTimeout(() => syncGeminiTheme(false), 120);
                                setTimeout(() => syncGeminiTheme(false), 380);
                            }
                        }, true);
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
