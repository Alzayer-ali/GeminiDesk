(() => {
  'use strict';

  const hasWebViewHost = !!(window.chrome && window.chrome.webview);

  function applyTheme(theme) {
    const isLight = String(theme || '').toLowerCase() === 'light';
    document.documentElement.setAttribute('data-theme', isLight ? 'light' : 'dark');
    document.body.classList.toggle('light-theme', isLight);
    document.body.classList.toggle('dark-theme', !isLight);
  }

  try {
    const initialTheme = new URLSearchParams(location.search).get('theme');
    if (initialTheme === 'light' || initialTheme === 'dark') {
      applyTheme(initialTheme);
    }
  } catch {}

  function postToHost(payload) {
    if (hasWebViewHost) {
      window.chrome.webview.postMessage(payload);
    }
  }

  // =========================================================================
  // STATE
  // =========================================================================

  const state = {
    sessionId: null,
    workspaceDir: '',
    recentWorkspaces: [],
    engineRunning: false,
    engineStatusText: 'Connecting...',
    engineError: null,
    isStreaming: false,
    isLoadingSession: false,
    sessions: [],
    pinnedIds: [],
    renamedTitles: {},
    searchQuery: '',
    commands: [],
    slashOpen: false,
    slashMatches: [],
    slashActiveIndex: 0,
    slashTokenStart: -1,
    slashTokenEnd: -1,
    mentionOpen: false,
    mentionMatches: [],
    mentionActiveIndex: 0,
    mentionTokenStart: -1,
    mentionTokenEnd: -1,
    mentionReqId: 0,
    mentionDebounceTimer: null,
    models: [],
    thoughtLevels: [],
    modes: [],
    currentModel: '',
    currentThoughtLevel: '',
    currentMode: 'default',
    tierName: 'Pro',
    attachments: [],
    turnsHistory: [], // [{ role: 'user'|'assistant', text, attachments }]
    activeTurn: null,
    replayUserEl: null,
    replayUserRow: null,
    openSessionMenuId: null,
    speakingBtn: null,
    wasNarrowViewport: window.innerWidth <= 720
  };

  // =========================================================================
  // DOM REFERENCES
  // =========================================================================

  const appShell = document.getElementById('app');
  const sidebarBackdrop = document.getElementById('sidebarBackdrop');
  const mainCanvas = document.getElementById('mainCanvas');
  const brandHomeBtn = document.getElementById('brandHomeBtn');
  const searchToggleBtn = document.getElementById('searchToggleBtn');
  const sidebarSearchWrap = document.getElementById('sidebarSearchWrap');
  const sidebarSearchInput = document.getElementById('sidebarSearchInput');
  const sidebarSearchClearBtn = document.getElementById('sidebarSearchClearBtn');
  const sidebar = document.getElementById('sidebar');
  const sidebarToggleBtn = document.getElementById('sidebarToggleBtn');
  const sidebarExpandBtn = document.getElementById('sidebarExpandBtn');
  const newChatBtn = document.getElementById('newChatBtn');
  const modeSwitchPill = document.getElementById('modeSwitchPill');
  const modeSwitchGeminiBtn = document.getElementById('modeSwitchGeminiBtn');
  const modeSwitchAgentBtn = document.getElementById('modeSwitchAgentBtn');
  const refreshSessionsBtn = document.getElementById('refreshSessionsBtn');
  const sessionsList = document.getElementById('sessionsList');
  const workspaceBtn = document.getElementById('workspaceBtn');
  const workspaceLabel = document.getElementById('workspaceLabel');
  const footerProfileBtn = document.getElementById('footerProfileBtn');
  const engineStatusDot = document.getElementById('engineStatusDot');
  const engineStatusText = document.getElementById('engineStatusText');
  const tierBadge = document.getElementById('tierBadge');
  const stopEngineBtn = document.getElementById('stopEngineBtn');
  const chatTitleText = document.getElementById('chatTitleText');
  const contextUsagePill = document.getElementById('contextUsagePill');
  const exportChatBtn = document.getElementById('exportChatBtn');
  const engineBanner = document.getElementById('engineBanner');
  const engineBannerText = document.getElementById('engineBannerText');
  const engineBannerInstallBtn = document.getElementById('engineBannerInstallBtn');
  const engineBannerStartBtn = document.getElementById('engineBannerStartBtn');
  const engineBannerLoginBtn = document.getElementById('engineBannerLoginBtn');
  const messagesScroll = document.getElementById('messagesScroll');
  const sessionLoadingBar = document.getElementById('sessionLoadingBar');
  const messagesContainer = document.getElementById('messagesContainer');
  const scrollBottomBtn = document.getElementById('scrollBottomBtn');
  const composerShell = document.getElementById('composerShell');
  const composerDropHint = document.getElementById('composerDropHint');
  const attachmentsRow = document.getElementById('attachmentsRow');
  const promptInput = document.getElementById('promptInput');
  const attachBtn = document.getElementById('attachBtn');
  const micBtn = document.getElementById('micBtn');
  const fileInputFallback = document.getElementById('fileInputFallback');
  const modePickerBtn = document.getElementById('modePickerBtn');
  const modePickerLabel = document.getElementById('modePickerLabel');
  const workspacePopover = document.getElementById('workspacePopover');
  const modePopover = document.getElementById('modePopover');
  const attachPopover = document.getElementById('attachPopover');
  const attachUploadBtn = document.getElementById('attachUploadBtn');
  const attachScreenshotBtn = document.getElementById('attachScreenshotBtn');
  const attachMentionBtn = document.getElementById('attachMentionBtn');
  const attachSlashBtn = document.getElementById('attachSlashBtn');
  const attachWorkspaceBtn = document.getElementById('attachWorkspaceBtn');
  const attachWorkspaceSub = document.getElementById('attachWorkspaceSub');
  const modelPickerBtn = document.getElementById('modelPickerBtn');
  const modelPickerLabel = document.getElementById('modelPickerLabel');
  const modelPopover = document.getElementById('modelPopover');
  const modelOptionsList = document.getElementById('modelOptionsList');
  const thinkingSectionDivider = document.getElementById('thinkingSectionDivider');
  const thinkingRowBtn = document.getElementById('thinkingRowBtn');
  const thinkingCurrentSub = document.getElementById('thinkingCurrentSub');
  const thinkingPopover = document.getElementById('thinkingPopover');
  const slashPopover = document.getElementById('slashPopover');
  const slashList = document.getElementById('slashList');
  const slashCountBadge = document.getElementById('slashCountBadge');
  const mentionPopover = document.getElementById('mentionPopover');
  const mentionList = document.getElementById('mentionList');
  const mentionCountBadge = document.getElementById('mentionCountBadge');
  const sessionMenuPopover = document.getElementById('sessionMenuPopover');
  const statusPopover = document.getElementById('statusPopover');
  const refreshStatusBtn = document.getElementById('refreshStatusBtn');
  const statusQuotaBody = document.getElementById('statusQuotaBody');
  const statusMcpCount = document.getElementById('statusMcpCount');
  const statusMcpBody = document.getElementById('statusMcpBody');
  const statusRestartBtn = document.getElementById('statusRestartBtn');
  const statusToggleEngineBtn = document.getElementById('statusToggleEngineBtn');
  const statusLoginBtn = document.getElementById('statusLoginBtn');
  const modalBackdrop = document.getElementById('modalBackdrop');
  const modalTitle = document.getElementById('modalTitle');
  const modalMessage = document.getElementById('modalMessage');
  const modalInput = document.getElementById('modalInput');
  const modalCancelBtn = document.getElementById('modalCancelBtn');
  const modalConfirmBtn = document.getElementById('modalConfirmBtn');
  const imageLightbox = document.getElementById('imageLightbox');
  const lightboxCloseBtn = document.getElementById('lightboxCloseBtn');
  const lightboxImg = document.getElementById('lightboxImg');
  const lightboxCaption = document.getElementById('lightboxCaption');
  const toastStack = document.getElementById('toastStack');
  const sendStopBtn = document.getElementById('sendStopBtn');
  const sendIcon = document.getElementById('sendIcon');
  const stopIcon = document.getElementById('stopIcon');
  const starterChips = document.getElementById('starterChips');

  // =========================================================================
  // UTILITIES
  // =========================================================================

  const RTL_REGEX = /[\u0590-\u05FF\u0600-\u06FF\u0750-\u077F\u08A0-\u08FF\uFB50-\uFDFF\uFE70-\uFEFF]/;

  function isRtlText(text) {
    if (!text) return false;
    for (let i = 0; i < text.length; i++) {
      const ch = text[i];
      if (RTL_REGEX.test(ch)) return true;
      if (/[A-Za-z]/.test(ch)) return false;
    }
    return false;
  }

  function escapeHtml(str) {
    return String(str ?? '')
      .replace(/&/g, '&amp;')
      .replace(/</g, '&lt;')
      .replace(/>/g, '&gt;')
      .replace(/"/g, '&quot;')
      .replace(/'/g, '&#39;');
  }

  function formatCompactNumber(n) {
    if (typeof n !== 'number' || isNaN(n)) return '0';
    if (n >= 1_000_000) return `${(n / 1_000_000).toFixed(n % 1_000_000 === 0 ? 0 : 1)}M`;
    if (n >= 1_000) return `${Math.round(n / 1_000)}k`;
    return String(n);
  }

  function shortModelLabel(name, value) {
    if (!name) return value || 'Model';
    return name
      .replace(/^Gemini\s+/i, '')
      .replace(/^Claude\s+/i, 'Claude ')
      .trim();
  }

  function modelSubtitle(name, value) {
    const v = String(value || '').toLowerCase();
    if (v.includes('orchestrator')) return 'Multi-agent routing';
    if (v.includes('carbon')) return 'Deep reasoning flagship';
    if (v.includes('neon')) return 'Balanced coding & tools';
    if (v.includes('helium')) return 'Fast everyday tasks';
    if (v.includes('hydrogen')) return 'Ultra-fast lightweight';
    if (v.includes('opus')) return 'Anthropic flagship';
    if (v.includes('sonnet')) return 'Anthropic balanced';
    return value || '';
  }

  function friendlyModeLabel(id, name) {
    if (id === 'default') return 'Ask';
    if (id === 'accept-edits') return 'Accept Edits';
    if (id === 'auto') return 'Auto';
    if (id === 'plan') return 'Plan';
    return name || id || 'Ask';
  }

  function shortWorkspaceName(path) {
    if (!path) return 'Workspace';
    const trimmed = path.replace(/[\\/]+$/, '');
    const parts = trimmed.split(/[\\/]/);
    if (parts.length <= 2) return trimmed || 'Workspace';
    return `…\\${parts[parts.length - 1]}`;
  }

  function cleanDisplayPath(raw) {
    if (!raw) return '';
    let s = String(raw).trim();
    if (s.startsWith('file:///')) {
      try { s = decodeURIComponent(s.slice(8)); } catch { s = s.slice(8); }
    } else if (/^\/[A-Za-z]:\//.test(s)) {
      s = s.slice(1);
    }
    return s.split('#')[0];
  }

  function basenameOfPath(raw) {
    const cleaned = cleanDisplayPath(raw);
    const parts = cleaned.replace(/[\\/]+$/, '').split(/[\\/]/);
    return parts[parts.length - 1] || cleaned;
  }

  function showToast(text, durationMs = 2200) {
    const el = document.createElement('div');
    el.className = 'ui-toast';
    el.textContent = text;
    toastStack.appendChild(el);
    setTimeout(() => {
      el.style.opacity = '0';
      el.style.transition = 'opacity 180ms ease';
      setTimeout(() => el.remove(), 200);
    }, durationMs);
  }

  function getDisplaySessionTitle(session) {
    if (!session) return 'Untitled session';
    const renamed = state.renamedTitles && state.renamedTitles[session.sessionId];
    if (renamed && renamed.trim()) return renamed.trim();
    return session.title || 'Untitled session';
  }

  // =========================================================================
  // LIGHTWEIGHT SYNTAX HIGHLIGHTER (Single-Pass, Safe HTML Escaping)
  // =========================================================================

  const CODE_KEYWORDS = new Set([
    'const', 'let', 'var', 'function', 'return', 'if', 'else', 'for', 'while', 'do', 'switch',
    'case', 'break', 'continue', 'default', 'try', 'catch', 'finally', 'throw', 'new', 'class',
    'extends', 'implements', 'interface', 'type', 'enum', 'struct', 'record', 'namespace',
    'using', 'import', 'export', 'from', 'as', 'public', 'private', 'protected', 'internal',
    'static', 'readonly', 'sealed', 'abstract', 'override', 'virtual', 'async', 'await',
    'void', 'bool', 'int', 'long', 'double', 'float', 'string', 'char', 'object', 'null',
    'undefined', 'true', 'false', 'None', 'True', 'False', 'def', 'lambda', 'yield', 'with',
    'pass', 'in', 'not', 'and', 'or', 'is', 'elif', 'self', 'this', 'super', 'fn', 'mut',
    'pub', 'match', 'impl', 'trait', 'go', 'defer', 'chan', 'func', 'package', 'select',
    'SELECT', 'FROM', 'WHERE', 'INSERT', 'INTO', 'UPDATE', 'DELETE', 'JOIN', 'LEFT', 'RIGHT',
    'GROUP', 'ORDER', 'BY', 'LIMIT', 'CREATE', 'TABLE', 'ALTER', 'DROP', 'param', 'foreach'
  ]);

  function highlightCode(rawCode, lang) {
    const l = String(lang || '').toLowerCase();
    const text = String(rawCode || '');
    if (text.length > 24000 || l === 'text' || l === 'txt' || l === 'plain') {
      return escapeHtml(text);
    }

    const tokenRe = /(\/\/[^\n]*|\/\*[\s\S]*?\*\/|#[^\n]*|"(?:\\.|[^"\\])*"|'(?:\\.|[^'\\])*'|`(?:\\.|[^`\\])*`|\b\d+(?:\.\d+)?\b|\b[A-Za-z_$][A-Za-z0-9_$]*\b)/g;
    let out = '';
    let last = 0;
    let m;

    while ((m = tokenRe.exec(text)) !== null) {
      if (m.index > last) out += escapeHtml(text.slice(last, m.index));
      const tok = m[0];
      last = tokenRe.lastIndex;

      if (tok.startsWith('//') || tok.startsWith('/*') || (tok.startsWith('#') && !['c', 'cpp', 'cs', 'csharp', 'css', 'html'].includes(l))) {
        out += `<span class="hl-cmt">${escapeHtml(tok)}</span>`;
      } else if (tok.startsWith('"') || tok.startsWith("'") || tok.startsWith('`')) {
        out += `<span class="hl-str">${escapeHtml(tok)}</span>`;
      } else if (/^\d/.test(tok)) {
        out += `<span class="hl-num">${escapeHtml(tok)}</span>`;
      } else if (CODE_KEYWORDS.has(tok)) {
        out += `<span class="hl-kw">${escapeHtml(tok)}</span>`;
      } else if (/^[A-Z][A-Za-z0-9_]+$/.test(tok)) {
        out += `<span class="hl-type">${escapeHtml(tok)}</span>`;
      } else {
        out += escapeHtml(tok);
      }
    }

    if (last < text.length) out += escapeHtml(text.slice(last));
    return out;
  }

  // =========================================================================
  // LATEX MATH + UPGRADED MARKDOWN RENDERER
  // =========================================================================

  const LATEX_SYMBOLS = {
    alpha: 'α', beta: 'β', gamma: 'γ', delta: 'δ', epsilon: 'ε', varepsilon: 'ε',
    zeta: 'ζ', eta: 'η', theta: 'θ', vartheta: 'ϑ', iota: 'ι', kappa: 'κ',
    lambda: 'λ', mu: 'μ', nu: 'ν', xi: 'ξ', pi: 'π', rho: 'ρ', sigma: 'σ',
    tau: 'τ', upsilon: 'υ', phi: 'φ', varphi: 'φ', chi: 'χ', psi: 'ψ', omega: 'ω',
    Gamma: 'Γ', Delta: 'Δ', Theta: 'Θ', Lambda: 'Λ', Xi: 'Ξ', Pi: 'Π',
    Sigma: 'Σ', Phi: 'Φ', Psi: 'Ψ', Omega: 'Ω',
    times: '×', cdot: '·', div: '÷', pm: '±', mp: '∓', neq: '≠', ne: '≠',
    leq: '≤', le: '≤', geq: '≥', ge: '≥', approx: '≈', equiv: '≡', sim: '∼',
    infty: '∞', partial: '∂', nabla: '∇', sum: '∑', prod: '∏', int: '∫',
    forall: '∀', exists: '∃', in: '∈', notin: '∉', subset: '⊂', subseteq: '⊆',
    cup: '∪', cap: '∩', to: '→', rightarrow: '→', leftarrow: '←', Rightarrow: '⇒',
    Leftrightarrow: '⇔', ldots: '…', cdots: '⋯', deg: '°', angle: '∠', perp: '⊥',
    parallel: '∥', therefore: '∴', because: '∵', propto: '∝', land: '∧', lor: '∨', lnot: '¬'
  };

  function readBracedGroup(str, idx) {
    while (idx < str.length && str[idx] === ' ') idx++;
    if (idx >= str.length) return { content: '', next: idx };
    if (str[idx] !== '{') {
      if (str[idx] === '\\') {
        let j = idx + 1;
        while (j < str.length && /[A-Za-z]/.test(str[j])) j++;
        return { content: str.slice(idx, j), next: j };
      }
      return { content: str[idx], next: idx + 1 };
    }
    let depth = 0;
    const start = idx + 1;
    for (let i = idx; i < str.length; i++) {
      if (str[i] === '{') depth++;
      else if (str[i] === '}') {
        depth--;
        if (depth === 0) return { content: str.slice(start, i), next: i + 1 };
      }
    }
    return { content: str.slice(start), next: str.length };
  }

  function renderLatexToHtml(tex) {
    const s = String(tex || '').trim();
    let out = '';
    let i = 0;

    while (i < s.length) {
      const ch = s[i];
      if (ch === '\\') {
        const nextCh = s[i + 1];
        if (!nextCh) { i++; continue; }
        if (nextCh === ',' || nextCh === ';' || nextCh === ':' || nextCh === ' ') { out += '&thinsp;'; i += 2; continue; }
        if (nextCh === '!') { i += 2; continue; }
        if (nextCh === '\\') { out += '<br/>'; i += 2; continue; }
        if ('{}%$_'.includes(nextCh)) { out += escapeHtml(nextCh); i += 2; continue; }

        let j = i + 1;
        while (j < s.length && /[A-Za-z]/.test(s[j])) j++;
        const cmd = s.slice(i + 1, j);
        i = j;

        if (cmd === 'frac' || cmd === 'dfrac' || cmd === 'tfrac') {
          const num = readBracedGroup(s, i);
          const den = readBracedGroup(s, num.next);
          i = den.next;
          out += `<span class="math-frac"><span class="math-frac-num">${renderLatexToHtml(num.content)}</span><span class="math-frac-den">${renderLatexToHtml(den.content)}</span></span>`;
          continue;
        }
        if (cmd === 'sqrt') {
          let rootHtml = '';
          if (s[i] === '[') {
            const endBr = s.indexOf(']', i + 1);
            if (endBr > i) {
              rootHtml = `<sup>${escapeHtml(s.slice(i + 1, endBr))}</sup>`;
              i = endBr + 1;
            }
          }
          const body = readBracedGroup(s, i);
          i = body.next;
          out += `${rootHtml}√<span style="border-top:1px solid #D8DCE3;padding:0 2px">${renderLatexToHtml(body.content)}</span>`;
          continue;
        }
        if (cmd === 'text' || cmd === 'mathrm' || cmd === 'mathbf' || cmd === 'textbf') {
          const grp = readBracedGroup(s, i);
          i = grp.next;
          const style = cmd.includes('bf') ? 'font-weight:700;' : '';
          out += `<span style="font-family:var(--font-ui);${style}">${escapeHtml(grp.content)}</span>`;
          continue;
        }
        if (cmd === 'left' || cmd === 'right' || cmd === 'displaystyle') continue;
        if (cmd === 'quad') { out += '&emsp;'; continue; }
        if (cmd === 'qquad') { out += '&emsp;&emsp;'; continue; }
        if (LATEX_SYMBOLS[cmd]) { out += LATEX_SYMBOLS[cmd]; continue; }
        out += escapeHtml(cmd);
        continue;
      }

      if (ch === '^' || ch === '_') {
        const tag = ch === '^' ? 'sup' : 'sub';
        const grp = readBracedGroup(s, i + 1);
        i = grp.next;
        out += `<${tag}>${renderLatexToHtml(grp.content)}</${tag}>`;
        continue;
      }

      if (ch === '{' || ch === '}') { i++; continue; }
      out += escapeHtml(ch);
      i++;
    }
    return out;
  }

  function renderInlineMarkdown(raw) {
    const placeholders = [];
    const stash = (html, rawText = null) => {
      const key = `\uE000${placeholders.length}\uE001`;
      placeholders.push({ html, rawText });
      return key;
    };

    let s = String(raw || '');

    // 1) Stash inline code first
    s = s.replace(/`([^`\n]+)`/g, (_, code) => stash(`<code class="inline-code">${escapeHtml(code)}</code>`, code));

    // 2) Markdown images ![alt](url)
    s = s.replace(/!\[([^\]]*)\]\((https?:\/\/[^\s)]+|data:image\/[^\s)]+)\)/g, (_, alt, url) =>
      stash(`<img class="md-image" src="${escapeHtml(url)}" alt="${escapeHtml(alt)}" data-lightbox-src="${escapeHtml(url)}" data-lightbox-caption="${escapeHtml(alt)}" />`));

    // 3) Markdown links — supports BOTH https?:// (with balanced parens) AND file:/// links (including [`file`](file:///...))
    s = s.replace(/\[([^\]]+)\]\(((?:https?|file):\/\/(?:[^\s()]+|\([^\s()]*\))+)\)/g, (_, label, url) => {
      const resolvedLabel = label.replace(/\uE000(\d+)\uE001/g, (__, idx) => {
        const entry = placeholders[Number(idx)];
        if (!entry) return '';
        return entry.rawText !== null ? entry.rawText : entry.html.replace(/<[^>]+>/g, '');
      });
      if (/^file:\/\//i.test(url)) {
        const cleanLabel = resolvedLabel.trim() || basenameOfPath(url);
        return stash(
          `<a href="#" class="file-link-chip" data-open-path="${escapeHtml(url)}" title="Click to open · Alt+Click to show in Explorer&#10;${escapeHtml(cleanDisplayPath(url))}">` +
            `${escapeHtml(cleanLabel)}` +
          `</a>`
        );
      }
      return stash(`<a href="${escapeHtml(url)}" target="_blank" rel="noopener noreferrer">${escapeHtml(resolvedLabel)}</a>`);
    });

    // 4) Inline LaTeX math (currency-safe: skips "$50 to $100" prose!)
    s = s.replace(/\\\((.+?)\\\)/g, (_, tex) => stash(`<span class="math-inline" dir="ltr">${renderLatexToHtml(tex)}</span>`));
    s = s.replace(/(^|[^\\$])\$(?!\s)([^\n$]+?)(?<!\s)\$(?!\$)/g, (full, pre, tex) => {
      // Avoid misparsing currency amounts like "$50 and $100"
      if (/^\d[\d,.]*\s+[A-Za-z\u0600-\u06FF]/.test(tex) && !/[\\^_={}+\-*/]/.test(tex)) {
        return full;
      }
      return `${pre}${stash(`<span class="math-inline" dir="ltr">${renderLatexToHtml(tex)}</span>`)}`;
    });

    s = escapeHtml(s);
    s = s.replace(/\*\*\*(.+?)\*\*\*/g, '<strong><em>$1</em></strong>');
    s = s.replace(/\*\*(.+?)\*\*/g, '<strong>$1</strong>');
    s = s.replace(/__(.+?)__/g, '<strong>$1</strong>');
    s = s.replace(/(^|[\s(])\*([^*\n]+)\*(?=[\s).,!?:;]|$)/g, '$1<em>$2</em>');
    s = s.replace(/~~(.+?)~~/g, '<del>$1</del>');
    s = s.replace(/\uE000(\d+)\uE001/g, (_, idx) => placeholders[Number(idx)]?.html || '');
    return s;
  }

  function renderMarkdown(md) {
    if (!md) return '';
    const text = String(md).replace(/\r\n/g, '\n');

    const blocks = [];
    const stashBlock = (html) => {
      const token = `\n@@BLOCK_${blocks.length}@@\n`;
      blocks.push(html);
      return token;
    };

    const buildCodeBlock = (lang, code) => {
      const safeLang = escapeHtml(lang || 'code');
      const trimmed = code.replace(/\n$/, '');
      return (
        `<div class="code-block-wrap" dir="ltr">` +
          `<div class="code-block-header"><span>${safeLang}</span>` +
          `<button type="button" class="code-copy-btn" data-copy-code="1">Copy</button></div>` +
          `<pre><code>${highlightCode(trimmed, lang)}</code></pre>` +
        `</div>`
      );
    };

    let work = text.replace(/```([a-zA-Z0-9_+#.-]*)\n([\s\S]*?)```/g, (_, lang, code) =>
      stashBlock(buildCodeBlock(lang, code)));

    const openFenceIdx = work.indexOf('```');
    if (openFenceIdx !== -1) {
      const rest = work.slice(openFenceIdx + 3);
      const nl = rest.indexOf('\n');
      const lang = nl === -1 ? '' : rest.slice(0, nl).trim();
      const code = nl === -1 ? '' : rest.slice(nl + 1);
      work = work.slice(0, openFenceIdx) + stashBlock(buildCodeBlock(lang, code));
    }

    work = work.replace(/\$\$([\s\S]+?)\$\$/g, (_, tex) =>
      stashBlock(`<div class="math-block" dir="ltr">${renderLatexToHtml(tex)}</div>`));
    work = work.replace(/\\\[([\s\S]+?)\\\]/g, (_, tex) =>
      stashBlock(`<div class="math-block" dir="ltr">${renderLatexToHtml(tex)}</div>`));

    const lines = work.split('\n');
    const htmlParts = [];
    let i = 0;

    while (i < lines.length) {
      const trimmed = lines[i].trim();
      if (!trimmed) { i++; continue; }

      const blockMatch = trimmed.match(/^@@BLOCK_(\d+)@@$/);
      if (blockMatch) { htmlParts.push(blocks[Number(blockMatch[1])] || ''); i++; continue; }

      if (/^([-*_])\1{2,}$/.test(trimmed)) { htmlParts.push('<hr/>'); i++; continue; }

      const hMatch = trimmed.match(/^(#{1,6})\s+(.+)$/);
      if (hMatch) {
        const level = hMatch[1].length;
        const dir = isRtlText(hMatch[2]) ? 'rtl' : 'ltr';
        htmlParts.push(`<h${level} dir="${dir}">${renderInlineMarkdown(hMatch[2])}</h${level}>`);
        i++;
        continue;
      }

      if (trimmed.includes('|') && i + 1 < lines.length && /^\s*\|?[\s:-]+\|[\s|:-]*$/.test(lines[i + 1])) {
        const parseRow = (r) => r.trim().replace(/^\||\|$/g, '').split('|').map((c) => c.trim());
        const headers = parseRow(lines[i]);
        i += 2;
        const rows = [];
        while (i < lines.length && lines[i].trim() && lines[i].includes('|')) {
          rows.push(parseRow(lines[i]));
          i++;
        }
        const tableDir = isRtlText(headers.join(' ')) ? 'rtl' : 'ltr';
        let thtml = `<div class="md-table-wrap" dir="${tableDir}"><table><thead><tr>`;
        for (const h of headers) thtml += `<th>${renderInlineMarkdown(h)}</th>`;
        thtml += '</tr></thead><tbody>';
        for (const row of rows) {
          thtml += '<tr>';
          for (let c = 0; c < headers.length; c++) thtml += `<td>${renderInlineMarkdown(row[c] || '')}</td>`;
          thtml += '</tr>';
        }
        thtml += '</tbody></table></div>';
        htmlParts.push(thtml);
        continue;
      }

      if (trimmed.startsWith('>')) {
        const qLines = [];
        while (i < lines.length && lines[i].trim().startsWith('>')) {
          qLines.push(lines[i].trim().replace(/^>\s?/, ''));
          i++;
        }
        const dir = isRtlText(qLines.join('\n')) ? 'rtl' : 'ltr';
        htmlParts.push(`<blockquote dir="${dir}">${qLines.map(renderInlineMarkdown).join('<br/>')}</blockquote>`);
        continue;
      }

      if (/^[-*+]\s+/.test(trimmed)) {
        const items = [];
        while (i < lines.length && /^\s*[-*+]\s+/.test(lines[i])) {
          const indent = lines[i].match(/^(\s*)/)[1].length;
          items.push({ indent, text: lines[i].replace(/^\s*[-*+]\s+/, '') });
          i++;
        }
        const dir = isRtlText(items[0].text) ? 'rtl' : 'ltr';
        const liHtml = items.map((it) => {
          const taskMatch = it.text.match(/^\[([ xX])\]\s+([\s\S]+)$/);
          const pad = it.indent >= 2 ? ` style="margin-inline-start:${Math.min(it.indent * 8, 36)}px"` : '';
          if (taskMatch) {
            const checked = taskMatch[1].toLowerCase() === 'x';
            const content = taskMatch[2];
            return `<li class="md-task-item" dir="${isRtlText(content) ? 'rtl' : dir}"${pad}>` +
              `<span class="md-checkbox${checked ? ' checked' : ''}">${checked ? '✓' : ''}</span>` +
              `<span>${renderInlineMarkdown(content)}</span></li>`;
          }
          return `<li dir="${isRtlText(it.text) ? 'rtl' : dir}"${pad}>${renderInlineMarkdown(it.text)}</li>`;
        }).join('');
        htmlParts.push(`<ul dir="${dir}">${liHtml}</ul>`);
        continue;
      }

      if (/^\d+\.\s+/.test(trimmed)) {
        const items = [];
        while (i < lines.length && /^\s*\d+\.\s+/.test(lines[i])) {
          const indent = lines[i].match(/^(\s*)/)[1].length;
          items.push({ indent, text: lines[i].replace(/^\s*\d+\.\s+/, '') });
          i++;
        }
        const dir = isRtlText(items[0].text) ? 'rtl' : 'ltr';
        const liHtml = items.map((it) => {
          const pad = it.indent >= 2 ? ` style="margin-inline-start:${Math.min(it.indent * 8, 36)}px"` : '';
          return `<li dir="${isRtlText(it.text) ? 'rtl' : dir}"${pad}>${renderInlineMarkdown(it.text)}</li>`;
        }).join('');
        htmlParts.push(`<ol dir="${dir}">${liHtml}</ol>`);
        continue;
      }

      const pLines = [];
      while (
        i < lines.length &&
        lines[i].trim() &&
        !/^@@BLOCK_\d+@@$/.test(lines[i].trim()) &&
        !/^(#{1,6})\s+/.test(lines[i].trim()) &&
        !/^[-*+]\s+/.test(lines[i].trim()) &&
        !/^\d+\.\s+/.test(lines[i].trim()) &&
        !lines[i].trim().startsWith('>') &&
        !/^([-*_])\1{2,}$/.test(lines[i].trim())
      ) {
        pLines.push(lines[i]);
        i++;
      }
      const dir = isRtlText(pLines.join('\n')) ? 'rtl' : 'ltr';
      htmlParts.push(`<p dir="${dir}">${pLines.map(renderInlineMarkdown).join('<br/>')}</p>`);
    }

    return htmlParts.join('');
  }

  function stripMarkdownForSpeech(md) {
    return String(md || '')
      .replace(/```[\s\S]*?```/g, ' code block. ')
      .replace(/`([^`]+)`/g, '$1')
      .replace(/!\[([^\]]*)\]\([^)]+\)/g, '$1')
      .replace(/\[([^\]]+)\]\([^)]+\)/g, '$1')
      .replace(/[#>*_~|]/g, ' ')
      .replace(/\s+/g, ' ')
      .trim();
  }

  // =========================================================================
  // COLORED DIFF GENERATOR (For edit_file / write_file ACP content blocks)
  // =========================================================================

  function renderDiffBlock(path, oldText, newText) {
    const fileLabel = basenameOfPath(path || 'file');
    const fullPath = cleanDisplayPath(path || '');
    const oldLines = typeof oldText === 'string' ? oldText.replace(/\r\n/g, '\n').split('\n') : null;
    const newLines = typeof newText === 'string' ? newText.replace(/\r\n/g, '\n').split('\n') : [];

    const diffRows = [];
    if (oldLines === null) {
      const cap = Math.min(newLines.length, 60);
      for (let i = 0; i < cap; i++) diffRows.push({ type: 'add', text: `+ ${newLines[i]}` });
      if (newLines.length > cap) diffRows.push({ type: 'ctx', text: `… (+${newLines.length - cap} more lines)` });
    } else {
      // Fast prefix/suffix trim + line diff window (instant even for large files)
      let start = 0;
      while (start < oldLines.length && start < newLines.length && oldLines[start] === newLines[start]) start++;
      let endOld = oldLines.length - 1;
      let endNew = newLines.length - 1;
      while (endOld >= start && endNew >= start && oldLines[endOld] === newLines[endNew]) {
        endOld--;
        endNew--;
      }

      const ctxBefore = Math.max(0, start - 2);
      for (let i = ctxBefore; i < start; i++) diffRows.push({ type: 'ctx', text: `  ${oldLines[i]}` });

      const removedCount = Math.max(0, endOld - start + 1);
      const addedCount = Math.max(0, endNew - start + 1);
      const maxSlice = 80;
      for (let i = 0; i < Math.min(removedCount, maxSlice); i++) {
        diffRows.push({ type: 'del', text: `- ${oldLines[start + i]}` });
      }
      if (removedCount > maxSlice) diffRows.push({ type: 'ctx', text: `… (-${removedCount - maxSlice} more removed lines)` });

      for (let i = 0; i < Math.min(addedCount, maxSlice); i++) {
        diffRows.push({ type: 'add', text: `+ ${newLines[start + i]}` });
      }
      if (addedCount > maxSlice) diffRows.push({ type: 'ctx', text: `… (+${addedCount - maxSlice} more added lines)` });

      const ctxAfter = Math.min(newLines.length, endNew + 3);
      for (let i = endNew + 1; i < ctxAfter; i++) diffRows.push({ type: 'ctx', text: `  ${newLines[i]}` });
    }

    const linesHtml = diffRows.map((r) => `<div class="diff-line ${r.type}">${escapeHtml(r.text)}</div>`).join('');
    return (
      `<div class="tool-diff-wrap">` +
        `<div class="tool-diff-header">` +
          `<a href="#" class="file-link-chip" data-open-path="${escapeHtml(fullPath)}" title="Open ${escapeHtml(fullPath)}">${escapeHtml(fileLabel)}</a>` +
          `<span>diff</span>` +
        `</div>` +
        `<div class="tool-diff-lines">${linesHtml || '<div class="diff-line ctx">(no changes)</div>'}</div>` +
      `</div>`
    );
  }

  // =========================================================================
  // FIXED PORTAL POPOVER POSITIONING (TRUE FROSTED GLASS BLUR!)
  // =========================================================================

  function positionPopoverNear(popoverEl, anchorEl, align = 'right-above') {
    popoverEl.classList.remove('hidden');
    const a = anchorEl.getBoundingClientRect();
    const p = popoverEl.getBoundingClientRect();
    const vw = window.innerWidth;
    const vh = window.innerHeight;
    const margin = 10;

    let left = a.left;
    let top = a.top - p.height - 10;

    if (align === 'right-above') {
      left = a.right - p.width;
      top = a.top - p.height - 12;
      if (top < margin) top = a.bottom + 10;
    } else if (align === 'left-above') {
      left = a.left;
      top = a.top - p.height - 12;
      if (top < margin) top = a.bottom + 10;
    } else if (align === 'right-side') {
      left = a.right + 10;
      top = a.top - 4;
      if (left + p.width > vw - margin) left = a.left - p.width - 10;
    } else if (align === 'right-bottom') {
      left = a.right + 10;
      top = a.bottom - p.height;
      if (left + p.width > vw - margin) left = a.left;
    } else if (align === 'left-submenu') {
      left = a.left - p.width - 8;
      top = a.bottom - p.height + 7;
      if (left < margin) left = a.right + 8;
    }

    left = Math.max(margin, Math.min(left, vw - p.width - margin));
    top = Math.max(margin, Math.min(top, vh - p.height - margin));

    popoverEl.style.left = `${Math.round(left)}px`;
    popoverEl.style.top = `${Math.round(top)}px`;
  }

  function closeAllPopovers() {
    modelPopover.classList.add('hidden');
    thinkingPopover.classList.add('hidden');
    modePopover.classList.add('hidden');
    workspacePopover.classList.add('hidden');
    attachPopover.classList.add('hidden');
    sessionMenuPopover.classList.add('hidden');
    statusPopover.classList.add('hidden');
    closeSlashPopover();
    closeMentionPopover();
    modelPickerBtn.classList.remove('open');
    if (state.openSessionMenuId) {
      state.openSessionMenuId = null;
      document.querySelectorAll('.session-row.menu-open').forEach((el) => el.classList.remove('menu-open'));
    }
  }

  // =========================================================================
  // FROSTED MODAL & IMAGE LIGHTBOX
  // =========================================================================

  let modalConfirmHandler = null;

  function openModal({ title, message = '', inputValue = null, placeholder = '', confirmLabel = 'Save', danger = false, onConfirm }) {
    closeAllPopovers();
    modalTitle.textContent = title;
    if (message) {
      modalMessage.textContent = message;
      modalMessage.classList.remove('hidden');
    } else {
      modalMessage.classList.add('hidden');
    }

    if (inputValue !== null) {
      modalInput.value = inputValue;
      modalInput.placeholder = placeholder;
      modalInput.classList.remove('hidden');
    } else {
      modalInput.classList.add('hidden');
    }

    modalConfirmBtn.textContent = confirmLabel;
    modalConfirmBtn.className = `modal-btn ${danger ? 'danger' : 'primary'}`;
    modalConfirmHandler = onConfirm;
    modalBackdrop.classList.remove('hidden');

    if (inputValue !== null) {
      requestAnimationFrame(() => {
        modalInput.focus();
        modalInput.select();
      });
    } else {
      requestAnimationFrame(() => modalConfirmBtn.focus());
    }
  }

  function closeModal() {
    modalBackdrop.classList.add('hidden');
    modalConfirmHandler = null;
  }

  function openLightbox(src, caption = '') {
    if (!src) return;
    lightboxImg.src = src;
    lightboxCaption.textContent = caption || '';
    lightboxCaption.classList.toggle('hidden', !caption);
    imageLightbox.classList.remove('hidden');
  }

  function closeLightbox() {
    imageLightbox.classList.add('hidden');
    lightboxImg.src = '';
  }

  // =========================================================================
  // SLASH COMMANDS (/) & WORKSPACE FILE MENTIONS (@) AUTOCOMPLETE
  // =========================================================================

  function closeSlashPopover() {
    state.slashOpen = false;
    state.slashMatches = [];
    state.slashActiveIndex = 0;
    state.slashTokenStart = -1;
    state.slashTokenEnd = -1;
    slashPopover.classList.add('hidden');
  }

  function updateSlashAutocomplete() {
    if (!state.commands || state.commands.length === 0) {
      closeSlashPopover();
      return;
    }

    const val = promptInput.value;
    const caret = promptInput.selectionStart ?? val.length;
    const beforeCaret = val.slice(0, caret);

    const match = beforeCaret.match(/(^|\s)\/([a-zA-Z0-9_-]*)$/);
    if (!match) {
      closeSlashPopover();
      return;
    }

    closeMentionPopover();
    const query = (match[2] || '').toLowerCase();
    const tokenStart = caret - match[2].length - 1;
    const tokenEnd = caret;

    const prefixMatches = [];
    const nameMatches = [];
    const descMatches = [];

    for (const cmd of state.commands) {
      const name = String(cmd.name || '');
      const nameLower = name.toLowerCase();
      const descLower = String(cmd.description || '').toLowerCase();
      if (!query || nameLower.startsWith(query)) prefixMatches.push(cmd);
      else if (nameLower.includes(query)) nameMatches.push(cmd);
      else if (descLower.includes(query)) descMatches.push(cmd);
    }

    const combined = [...prefixMatches, ...nameMatches, ...descMatches];
    if (combined.length === 0) {
      closeSlashPopover();
      return;
    }

    state.slashMatches = combined;
    state.slashTokenStart = tokenStart;
    state.slashTokenEnd = tokenEnd;
    state.slashActiveIndex = Math.max(0, Math.min(state.slashActiveIndex, combined.length - 1));
    state.slashOpen = true;
    renderSlashPopover();
  }

  function anchorAutocompleteAboveComposer(el) {
    el.classList.remove('hidden');
    const cRect = composerShell.getBoundingClientRect();
    const pRect = el.getBoundingClientRect();
    const margin = 10;
    let left = cRect.left + 8;
    let top = cRect.top - pRect.height - 10;
    if (top < margin) top = cRect.bottom + 10;
    left = Math.max(margin, Math.min(left, window.innerWidth - pRect.width - margin));
    top = Math.max(margin, Math.min(top, window.innerHeight - pRect.height - margin));
    el.style.left = `${Math.round(left)}px`;
    el.style.top = `${Math.round(top)}px`;
  }

  function renderSlashPopover() {
    slashCountBadge.textContent = `${state.slashMatches.length}`;
    slashList.innerHTML = '';

    state.slashMatches.forEach((cmd, idx) => {
      const btn = document.createElement('button');
      btn.type = 'button';
      btn.className = `slash-item${idx === state.slashActiveIndex ? ' active' : ''}`;
      btn.setAttribute('role', 'option');
      btn.setAttribute('aria-selected', idx === state.slashActiveIndex ? 'true' : 'false');
      btn.innerHTML =
        `<span class="slash-item-name"><span class="slash-prefix">/</span>${escapeHtml(cmd.name)}</span>` +
        (cmd.description ? `<span class="slash-item-desc">${escapeHtml(cmd.description)}</span>` : '');

      btn.addEventListener('mouseenter', () => {
        state.slashActiveIndex = idx;
        refreshSlashHighlight();
      });
      btn.addEventListener('mousedown', (e) => {
        e.preventDefault();
        applySlashSelection(cmd);
      });
      slashList.appendChild(btn);
    });

    anchorAutocompleteAboveComposer(slashPopover);
  }

  function refreshSlashHighlight() {
    const items = slashList.querySelectorAll('.slash-item');
    items.forEach((el, idx) => {
      const active = idx === state.slashActiveIndex;
      el.classList.toggle('active', active);
      el.setAttribute('aria-selected', active ? 'true' : 'false');
      if (active) el.scrollIntoView({ block: 'nearest' });
    });
  }

  function applySlashSelection(cmd) {
    if (!cmd || state.slashTokenStart < 0) return;
    const val = promptInput.value;
    const before = val.slice(0, state.slashTokenStart);
    const after = val.slice(state.slashTokenEnd);
    const inserted = `/${cmd.name} `;
    promptInput.value = before + inserted + after.replace(/^\s+/, '');
    const newCaret = before.length + inserted.length;
    promptInput.focus();
    promptInput.setSelectionRange(newCaret, newCaret);
    closeSlashPopover();
    autoResizeTextarea();
    updateSendButton();
  }

  // --- @ Workspace File Mentions ---

  function closeMentionPopover() {
    state.mentionOpen = false;
    state.mentionMatches = [];
    state.mentionActiveIndex = 0;
    state.mentionTokenStart = -1;
    state.mentionTokenEnd = -1;
    if (state.mentionDebounceTimer) {
      clearTimeout(state.mentionDebounceTimer);
      state.mentionDebounceTimer = null;
    }
    mentionPopover.classList.add('hidden');
  }

  function updateMentionAutocomplete() {
    const val = promptInput.value;
    const caret = promptInput.selectionStart ?? val.length;
    const beforeCaret = val.slice(0, caret);

    const match = beforeCaret.match(/(^|\s)@([^\s@]{0,80})$/);
    if (!match) {
      closeMentionPopover();
      return;
    }

    closeSlashPopover();
    const query = match[2] || '';
    state.mentionTokenStart = caret - query.length - 1;
    state.mentionTokenEnd = caret;

    if (state.mentionDebounceTimer) clearTimeout(state.mentionDebounceTimer);
    state.mentionDebounceTimer = setTimeout(() => {
      const reqId = ++state.mentionReqId;
      postToHost({ type: 'search_workspace_files', query, requestId: reqId });
    }, 75);
  }

  function handleWorkspaceFilesResult(requestId, files) {
    if (requestId !== state.mentionReqId || state.mentionTokenStart < 0) return;
    if (!Array.isArray(files) || files.length === 0) {
      closeMentionPopover();
      return;
    }

    state.mentionMatches = files;
    state.mentionActiveIndex = Math.max(0, Math.min(state.mentionActiveIndex, files.length - 1));
    state.mentionOpen = true;
    renderMentionPopover();
  }

  function renderMentionPopover() {
    mentionCountBadge.textContent = `${state.mentionMatches.length}`;
    mentionList.innerHTML = '';

    state.mentionMatches.forEach((f, idx) => {
      const btn = document.createElement('button');
      btn.type = 'button';
      btn.className = `slash-item${idx === state.mentionActiveIndex ? ' active' : ''}`;
      btn.setAttribute('role', 'option');
      btn.setAttribute('aria-selected', idx === state.mentionActiveIndex ? 'true' : 'false');
      const icon = f.isDir ? '📁' : '📄';
      btn.innerHTML =
        `<span class="slash-item-name"><span class="slash-prefix">${icon} </span>${escapeHtml(f.name)}</span>` +
        `<span class="slash-item-desc">${escapeHtml(f.relativePath)}</span>`;

      btn.addEventListener('mouseenter', () => {
        state.mentionActiveIndex = idx;
        refreshMentionHighlight();
      });
      btn.addEventListener('mousedown', (e) => {
        e.preventDefault();
        applyMentionSelection(f);
      });
      mentionList.appendChild(btn);
    });

    anchorAutocompleteAboveComposer(mentionPopover);
  }

  function refreshMentionHighlight() {
    const items = mentionList.querySelectorAll('.slash-item');
    items.forEach((el, idx) => {
      const active = idx === state.mentionActiveIndex;
      el.classList.toggle('active', active);
      el.setAttribute('aria-selected', active ? 'true' : 'false');
      if (active) el.scrollIntoView({ block: 'nearest' });
    });
  }

  function applyMentionSelection(fileObj) {
    if (!fileObj || state.mentionTokenStart < 0) return;
    const val = promptInput.value;
    const before = val.slice(0, state.mentionTokenStart);
    const after = val.slice(state.mentionTokenEnd);
    const refPath = fileObj.relativePath.includes(' ') ? `"${fileObj.relativePath}"` : fileObj.relativePath;
    const inserted = `@${refPath} `;
    promptInput.value = before + inserted + after.replace(/^\s+/, '');
    const newCaret = before.length + inserted.length;
    promptInput.focus();
    promptInput.setSelectionRange(newCaret, newCaret);
    closeMentionPopover();
    autoResizeTextarea();
    updateSendButton();
  }

  // =========================================================================
  // RESPONSIVE SIDEBAR & UI STATE HELPERS
  // =========================================================================

  function syncSidebarBackdrop() {
    const narrow = window.innerWidth <= 720;
    const collapsed = appShell.classList.contains('sidebar-collapsed');
    sidebarBackdrop.classList.toggle('hidden', !(narrow && !collapsed));
  }

  let sidebarAnimTimer = null;
  let sidebarClipAnim = null;
  let sidebarCapAnim = null;
  let sidebarContentAnims = [];

  if (window.innerWidth > 720 && !appShell.classList.contains('sidebar-collapsed')) {
    appShell.classList.add('gd-content-open');
  }

  window.addEventListener('resize', () => {
    if (window.innerWidth <= 720) {
      cancelAgentSidebarAnims();
      sidebar.classList.remove('gd-hold-open-width', 'gd-gpu-animating');
      appShell.classList.remove('gd-content-open');
    } else {
      appShell.classList.toggle('gd-content-open', !appShell.classList.contains('sidebar-collapsed'));
    }
  }, { passive: true });

  function cancelAgentSidebarAnims() {
    if (sidebarAnimTimer) { clearTimeout(sidebarAnimTimer); sidebarAnimTimer = null; }
    if (sidebarClipAnim) { try { sidebarClipAnim.cancel(); } catch {} sidebarClipAnim = null; }
    if (sidebarCapAnim) { try { sidebarCapAnim.cancel(); } catch {} sidebarCapAnim = null; }
    for (const a of sidebarContentAnims) { try { a.cancel(); } catch {} }
    sidebarContentAnims = [];
  }

  function setSidebarCollapsed(collapsed) {
    const wasCollapsed = appShell.classList.contains('sidebar-collapsed');
    appShell.classList.toggle('sidebar-collapsed', collapsed);
    syncSidebarBackdrop();

    if (window.innerWidth <= 720) {
      cancelAgentSidebarAnims();
      sidebar.classList.remove('gd-hold-open-width', 'gd-gpu-animating');
      appShell.classList.remove('gd-content-open');
      return;
    }

    if (wasCollapsed === collapsed) {
      appShell.classList.toggle('gd-content-open', !collapsed);
      return;
    }

    cancelAgentSidebarAnims();
    const diff = 232; // 288 - 56
    const dx = 116;   // diff / 2
    const dur = 240;
    const ease = 'cubic-bezier(0.22, 1, 0.36, 1)';
    const composerDock = document.querySelector('.composer-dock');
    const targets = [messagesScroll, composerDock].filter(Boolean);

    sidebar.classList.add('gd-hold-open-width', 'gd-gpu-animating');

    if (!collapsed) {
      appShell.classList.remove('gd-content-open');
      sidebarClipAnim = sidebar.animate(
        [{ clipPath: `inset(0px ${diff}px 0px 0px round 22px)` }, { clipPath: 'inset(0px 0px 0px 0px round 22px)' }],
        { duration: dur, easing: ease, fill: 'forwards' }
      );
      try {
        sidebarCapAnim = sidebar.animate(
          [{ transform: `translate3d(${-diff}px, 0, 0)` }, { transform: 'translate3d(0px, 0, 0)' }],
          { duration: dur, easing: ease, fill: 'forwards', pseudoElement: '::after' }
        );
      } catch {}
      for (const el of targets) {
        sidebarContentAnims.push(el.animate(
          [{ transform: 'translate3d(0px, 0, 0)' }, { transform: `translate3d(${dx}px, 0, 0)` }],
          { duration: dur, easing: ease, fill: 'forwards' }
        ));
      }
      sidebarAnimTimer = setTimeout(() => {
        sidebarAnimTimer = null;
        sidebar.classList.remove('gd-hold-open-width', 'gd-gpu-animating');
        if (sidebarClipAnim) { try { sidebarClipAnim.cancel(); } catch {} sidebarClipAnim = null; }
        if (sidebarCapAnim) { try { sidebarCapAnim.cancel(); } catch {} sidebarCapAnim = null; }
        if (!appShell.classList.contains('sidebar-collapsed') && window.innerWidth > 720) {
          appShell.classList.add('gd-content-open');
        }
        for (const a of sidebarContentAnims) { try { a.cancel(); } catch {} }
        sidebarContentAnims = [];
      }, dur + 16);
    } else {
      appShell.classList.remove('gd-content-open');
      sidebarClipAnim = sidebar.animate(
        [{ clipPath: 'inset(0px 0px 0px 0px round 22px)' }, { clipPath: `inset(0px ${diff}px 0px 0px round 22px)` }],
        { duration: dur, easing: ease, fill: 'forwards' }
      );
      try {
        sidebarCapAnim = sidebar.animate(
          [{ transform: 'translate3d(0px, 0, 0)' }, { transform: `translate3d(${-diff}px, 0, 0)` }],
          { duration: dur, easing: ease, fill: 'forwards', pseudoElement: '::after' }
        );
      } catch {}
      for (const el of targets) {
        sidebarContentAnims.push(el.animate(
          [{ transform: `translate3d(${dx}px, 0, 0)` }, { transform: 'translate3d(0px, 0, 0)' }],
          { duration: dur, easing: ease }
        ));
      }
      sidebarAnimTimer = setTimeout(() => {
        sidebarAnimTimer = null;
        sidebar.classList.remove('gd-hold-open-width', 'gd-gpu-animating');
        if (sidebarClipAnim) { try { sidebarClipAnim.cancel(); } catch {} sidebarClipAnim = null; }
        if (sidebarCapAnim) { try { sidebarCapAnim.cancel(); } catch {} sidebarCapAnim = null; }
        for (const a of sidebarContentAnims) { try { a.cancel(); } catch {} }
        sidebarContentAnims = [];
      }, dur + 16);
    }
  }

  function collapseSidebarIfNarrow() {
    if (window.innerWidth <= 720) {
      setSidebarCollapsed(true);
    }
  }

  function setEmptyState(isEmpty) {
    mainCanvas.classList.toggle('empty-state', isEmpty);
    newChatBtn.classList.toggle('is-active', isEmpty);
    exportChatBtn.classList.toggle('hidden', isEmpty);
    if (isEmpty) {
      chatTitleText.classList.add('hidden');
      contextUsagePill.classList.add('hidden');
      scrollBottomBtn.classList.add('hidden');
    } else if (chatTitleText.textContent.trim()) {
      chatTitleText.classList.remove('hidden');
    }
  }

  function setModeSwitchUi(mode, animate = true) {
    if (!modeSwitchPill) return;
    if (!animate) modeSwitchPill.classList.add('gd-no-anim');
    else modeSwitchPill.classList.remove('gd-no-anim');
    const target = mode === 'gemini' ? 'gemini' : 'agent';
    modeSwitchPill.setAttribute('data-active', target);
    if (modeSwitchGeminiBtn) modeSwitchGeminiBtn.setAttribute('aria-selected', target === 'gemini' ? 'true' : 'false');
    if (modeSwitchAgentBtn) modeSwitchAgentBtn.setAttribute('aria-selected', target === 'agent' ? 'true' : 'false');
    if (!animate) {
      void modeSwitchPill.offsetWidth;
      modeSwitchPill.classList.remove('gd-no-anim');
    }
  }

  function triggerSwitchToGemini(mode = 'chat') {
    if (modeSwitchPill && modeSwitchPill.getAttribute('data-active') === 'gemini') return;
    setModeSwitchUi('gemini', true);
    postToHost({ type: 'switch_to_web', mode, animated: true });
  }

  function isNearBottom() {
    return messagesScroll.scrollHeight - messagesScroll.scrollTop - messagesScroll.clientHeight < 140;
  }

  function scrollToBottom(force = false, smooth = false) {
    if (force || isNearBottom()) {
      if (smooth) {
        messagesScroll.scrollTo({ top: messagesScroll.scrollHeight, behavior: 'smooth' });
      } else {
        messagesScroll.scrollTop = messagesScroll.scrollHeight;
      }
      scrollBottomBtn.classList.add('hidden');
    } else {
      updateScrollBottomButton();
    }
  }

  function updateScrollBottomButton() {
    if (mainCanvas.classList.contains('empty-state')) {
      scrollBottomBtn.classList.add('hidden');
      return;
    }
    const dist = messagesScroll.scrollHeight - messagesScroll.scrollTop - messagesScroll.clientHeight;
    scrollBottomBtn.classList.toggle('hidden', dist <= 140);
  }

  function updateSendButton() {
    sendStopBtn.classList.remove('ready', 'streaming');
    if (state.isStreaming) {
      sendStopBtn.classList.add('streaming');
      sendStopBtn.title = 'Stop Agent';
      sendIcon.classList.add('hidden');
      stopIcon.classList.remove('hidden');
    } else {
      sendIcon.classList.remove('hidden');
      stopIcon.classList.add('hidden');
      const hasContent = promptInput.value.trim().length > 0 || state.attachments.length > 0;
      if (hasContent) sendStopBtn.classList.add('ready');
      sendStopBtn.title = 'Send (Enter)';
    }
  }

  function updateEngineStatus(isRunning, statusText, errorMessage) {
    state.engineRunning = !!isRunning;
    state.engineStatusText = statusText || (isRunning ? 'Connected' : 'Stopped');
    state.engineError = errorMessage || null;

    engineStatusDot.classList.remove('connected', 'error', 'stopped');
    stopEngineBtn.classList.remove('is-stopped');

    if (errorMessage) {
      engineStatusDot.classList.add('error');
      engineStatusText.textContent = statusText || 'Error';
      engineStatusText.title = errorMessage;
      stopEngineBtn.classList.add('is-stopped');
      stopEngineBtn.title = 'Start / Reconnect Agent engine';
      engineBannerText.textContent = errorMessage;
      engineBannerStartBtn.textContent = 'Retry';
      const looksLikeMissingCli = /not found|Install Antigravity CLI/i.test(errorMessage);
      const looksLikeAuth = !looksLikeMissingCli && /login|auth|sign|credential|unauthenticated/i.test(errorMessage);
      if (engineBannerInstallBtn) {
        engineBannerInstallBtn.classList.toggle('hidden', !looksLikeMissingCli);
      }
      engineBannerStartBtn.classList.toggle('primary', !looksLikeMissingCli);
      engineBannerLoginBtn.classList.toggle('hidden', !looksLikeAuth);
      engineBanner.classList.remove('hidden');
    } else if (isRunning) {
      engineStatusDot.classList.add('connected');
      engineStatusText.textContent = 'Connected';
      engineStatusText.title = 'AGY ACP engine is running';
      stopEngineBtn.title = 'Stop Agent engine to free RAM';
      engineBanner.classList.add('hidden');
    } else if (statusText === 'Stopped' || statusText === 'Disconnected') {
      engineStatusDot.classList.add('stopped');
      engineStatusText.textContent = statusText;
      engineStatusText.title = 'Click power button to start engine';
      stopEngineBtn.classList.add('is-stopped');
      stopEngineBtn.title = 'Start Agent engine';
      engineBannerText.textContent = statusText === 'Stopped'
        ? 'Agent engine stopped to save RAM. Start it anytime or just send a message.'
        : 'Agent engine disconnected.';
      engineBannerStartBtn.textContent = 'Start engine';
      engineBannerStartBtn.classList.add('primary');
      if (engineBannerInstallBtn) engineBannerInstallBtn.classList.add('hidden');
      engineBannerLoginBtn.classList.add('hidden');
      engineBanner.classList.remove('hidden');
    } else {
      engineStatusText.textContent = statusText || 'Starting...';
      engineBanner.classList.add('hidden');
    }

    // Keep footer popover toggle button label synced
    if (statusToggleEngineBtn) {
      if (state.engineRunning) {
        statusToggleEngineBtn.textContent = 'Stop Engine';
        statusToggleEngineBtn.className = 'status-action-btn danger';
      } else {
        statusToggleEngineBtn.textContent = 'Start Engine';
        statusToggleEngineBtn.className = 'status-action-btn primary';
      }
    }
  }

  // =========================================================================
  // SIDEBAR SESSIONS (GROUPED BY PINNED / TODAY / YESTERDAY / 7 DAYS / OLDER + '...' MENU)
  // =========================================================================

  function classifySessionDateGroup(updatedAt) {
    if (!updatedAt) return 'Older';
    const d = new Date(updatedAt);
    if (isNaN(d.getTime())) return 'Older';
    const now = new Date();
    const startOfToday = new Date(now.getFullYear(), now.getMonth(), now.getDate()).getTime();
    const ts = d.getTime();
    const diffDays = (startOfToday - ts) / 86400000;
    if (ts >= startOfToday) return 'Today';
    if (diffDays <= 1) return 'Yesterday';
    if (diffDays <= 7) return 'Previous 7 days';
    return 'Older';
  }

  function renderSessionsList() {
    const q = state.searchQuery.trim().toLowerCase();
    const pinnedSet = new Set((state.pinnedIds || []).map((id) => String(id).toLowerCase()));

    const filtered = q
      ? state.sessions.filter((s) => {
          const title = getDisplaySessionTitle(s).toLowerCase();
          const cwd = String(s.cwd || '').toLowerCase();
          return title.includes(q) || cwd.includes(q);
        })
      : state.sessions;

    if (!filtered || filtered.length === 0) {
      sessionsList.innerHTML = `<div class="sessions-empty">${q ? 'No matching chats' : 'No saved chats'}</div>`;
      return;
    }

    const groups = {
      Pinned: [],
      Today: [],
      Yesterday: [],
      'Previous 7 days': [],
      Older: []
    };

    for (const s of filtered) {
      if (pinnedSet.has(String(s.sessionId || '').toLowerCase())) {
        groups.Pinned.push(s);
      } else {
        groups[classifySessionDateGroup(s.updatedAt)].push(s);
      }
    }

    sessionsList.innerHTML = '';
    const order = ['Pinned', 'Today', 'Yesterday', 'Previous 7 days', 'Older'];
    const nonEmptyGroupCount = order.filter((k) => groups[k].length > 0).length;

    for (const groupName of order) {
      const list = groups[groupName];
      if (list.length === 0) continue;

      if (nonEmptyGroupCount > 1 || groupName === 'Pinned') {
        const lbl = document.createElement('div');
        lbl.className = 'session-group-label';
        lbl.textContent = groupName;
        sessionsList.appendChild(lbl);
      }

      for (const s of list) {
        const isActive = s.sessionId === state.sessionId;
        const isPinned = pinnedSet.has(String(s.sessionId || '').toLowerCase());
        const title = getDisplaySessionTitle(s);

        const row = document.createElement('div');
        row.className = `session-row${isActive ? ' active' : ''}${state.openSessionMenuId === s.sessionId ? ' menu-open' : ''}`;

        const btn = document.createElement('button');
        btn.type = 'button';
        btn.className = 'session-item';
        btn.title = s.cwd ? `${title}\n${s.cwd}` : title;

        if (isPinned) {
          const pinSpan = document.createElement('span');
          pinSpan.className = 'session-pin-icon';
          pinSpan.innerHTML = '<svg width="11" height="11" viewBox="0 0 24 24" fill="currentColor"><path d="M16 12V4h1V2H7v2h1v8l-2 2v2h5.2v6h1.6v-6H18v-2l-2-2z"/></svg>';
          btn.appendChild(pinSpan);
        }

        const titleSpan = document.createElement('span');
        titleSpan.className = 'session-item-title';
        titleSpan.dir = isRtlText(title) ? 'rtl' : 'ltr';
        titleSpan.textContent = title;
        btn.appendChild(titleSpan);

        btn.addEventListener('click', () => {
          collapseSidebarIfNarrow();
          if (s.sessionId === state.sessionId) return;
          loadExistingSession(s.sessionId, s.cwd || state.workspaceDir, title);
        });

        const menuBtn = document.createElement('button');
        menuBtn.type = 'button';
        menuBtn.className = 'session-menu-btn';
        menuBtn.title = 'Chat options';
        menuBtn.setAttribute('aria-label', 'Chat options');
        menuBtn.innerHTML =
          '<svg width="15" height="15" viewBox="0 0 24 24" fill="currentColor">' +
            '<circle cx="5" cy="12" r="1.7"></circle>' +
            '<circle cx="12" cy="12" r="1.7"></circle>' +
            '<circle cx="19" cy="12" r="1.7"></circle>' +
          '</svg>';

        menuBtn.addEventListener('click', (e) => {
          e.stopPropagation();
          openSessionContextMenu(s, menuBtn, row, isPinned);
        });

        row.appendChild(btn);
        row.appendChild(menuBtn);
        sessionsList.appendChild(row);
      }
    }
  }

  function openSessionContextMenu(session, anchorEl, rowEl, isPinned) {
    const wasSame = state.openSessionMenuId === session.sessionId && !sessionMenuPopover.classList.contains('hidden');
    closeAllPopovers();
    if (wasSame) return;

    state.openSessionMenuId = session.sessionId;
    rowEl.classList.add('menu-open');
    const title = getDisplaySessionTitle(session);

    sessionMenuPopover.innerHTML = '';

    const makeItem = (label, iconSvg, onClick, danger = false) => {
      const b = document.createElement('button');
      b.type = 'button';
      b.className = `popover-item${danger ? ' danger' : ''}`;
      b.innerHTML =
        `<span class="popover-item-icon">${iconSvg}</span>` +
        `<span class="popover-item-main"><span class="popover-item-title">${escapeHtml(label)}</span></span>`;
      b.addEventListener('click', () => {
        closeAllPopovers();
        onClick();
      });
      return b;
    };

    sessionMenuPopover.appendChild(makeItem(
      isPinned ? 'Unpin' : 'Pin',
      '<svg width="15" height="15" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round"><path d="M12 17v5"></path><path d="M9 10.76a2 2 0 0 1-1.11 1.79l-1.78.9A2 2 0 0 0 5 15.24V16a1 1 0 0 0 1 1h12a1 1 0 0 0 1-1v-.76a2 2 0 0 0-1.11-1.79l-1.78-.9A2 2 0 0 1 15 10.76V7a1 1 0 0 1 1-1 2 2 0 0 0 0-4H8a2 2 0 0 0 0 4 1 1 0 0 1 1 1z"></path></svg>',
      () => postToHost({ type: 'pin_session', sessionId: session.sessionId })
    ));

    sessionMenuPopover.appendChild(makeItem(
      'Rename',
      '<svg width="15" height="15" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round"><path d="M17 3a2.828 2.828 0 1 1 4 4L7.5 20.5 2 22l1.5-5.5L17 3z"></path></svg>',
      () => {
        openModal({
          title: 'Rename conversation',
          inputValue: title,
          placeholder: 'Conversation title...',
          confirmLabel: 'Save',
          onConfirm: (val) => {
            postToHost({ type: 'rename_session', sessionId: session.sessionId, title: val });
            if (session.sessionId === state.sessionId && val.trim()) {
              chatTitleText.textContent = val.trim();
            }
          }
        });
      }
    ));

    sessionMenuPopover.appendChild(makeItem(
      'Fork chat',
      '<svg width="15" height="15" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round"><circle cx="18" cy="18" r="3"></circle><circle cx="6" cy="6" r="3"></circle><circle cx="18" cy="6" r="3"></circle><path d="M6 9v6a3 3 0 0 0 3 3h6"></path><path d="M18 9v6"></path></svg>',
      () => {
        sessionLoadingBar.classList.remove('hidden');
        postToHost({ type: 'fork_session', sessionId: session.sessionId, cwd: session.cwd || state.workspaceDir });
      }
    ));

    if (session.cwd) {
      sessionMenuPopover.appendChild(makeItem(
        'Open folder',
        '<svg width="15" height="15" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round"><path d="M22 19a2 2 0 0 1-2 2H4a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2h5l2 3h9a2 2 0 0 1 2 2z"></path></svg>',
        () => postToHost({ type: 'open_workspace_folder', path: session.cwd })
      ));
    }

    const div = document.createElement('div');
    div.className = 'popover-divider';
    sessionMenuPopover.appendChild(div);

    sessionMenuPopover.appendChild(makeItem(
      'Delete',
      '<svg width="15" height="15" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round"><polyline points="3 6 5 6 21 6"></polyline><path d="M19 6l-1 14a2 2 0 0 1-2 2H8a2 2 0 0 1-2-2L5 6"></path><path d="M10 11v6"></path><path d="M14 11v6"></path></svg>',
      () => {
        openModal({
          title: 'Delete conversation?',
          message: `"${title}" will be permanently removed from disk.`,
          confirmLabel: 'Delete',
          danger: true,
          onConfirm: () => {
            if (session.sessionId === state.sessionId && state.isStreaming) {
              postToHost({ type: 'cancel_turn' });
            }
            postToHost({ type: 'delete_session', sessionId: session.sessionId });
          }
        });
      },
      true
    ));

    positionPopoverNear(sessionMenuPopover, anchorEl, 'right-side');
  }

  // =========================================================================
  // WORKSPACE POPOVER + CONFIG PICKERS (MODEL / THINKING / PERMISSIONS)
  // =========================================================================

  function renderWorkspacePopover() {
    workspacePopover.innerHTML = '';

    const chooseBtn = document.createElement('button');
    chooseBtn.type = 'button';
    chooseBtn.className = 'popover-item';
    chooseBtn.innerHTML =
      `<span class="popover-item-icon"><svg width="15" height="15" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8"><path d="M22 19a2 2 0 0 1-2 2H4a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2h5l2 3h9a2 2 0 0 1 2 2z"></path></svg></span>` +
      `<span class="popover-item-main"><span class="popover-item-title">Choose folder...</span><span class="popover-item-sub">Pick a new working directory</span></span>`;
    chooseBtn.addEventListener('click', () => {
      closeAllPopovers();
      postToHost({ type: 'pick_workspace' });
    });
    workspacePopover.appendChild(chooseBtn);

    if (state.workspaceDir) {
      const openBtn = document.createElement('button');
      openBtn.type = 'button';
      openBtn.className = 'popover-item';
      openBtn.innerHTML =
        `<span class="popover-item-icon"><svg width="15" height="15" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8"><path d="M18 13v6a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V8a2 2 0 0 1 2-2h6"></path><polyline points="15 3 21 3 21 9"></polyline><line x1="10" y1="14" x2="21" y2="3"></line></svg></span>` +
        `<span class="popover-item-main"><span class="popover-item-title">Open in Explorer</span><span class="popover-item-sub">${escapeHtml(shortWorkspaceName(state.workspaceDir))}</span></span>`;
      openBtn.addEventListener('click', () => {
        closeAllPopovers();
        postToHost({ type: 'open_workspace_folder', path: state.workspaceDir });
      });
      workspacePopover.appendChild(openBtn);
    }

    const recents = (state.recentWorkspaces || []).filter((w) => w && w.trim());
    if (recents.length > 0) {
      const div = document.createElement('div');
      div.className = 'popover-divider';
      workspacePopover.appendChild(div);

      const hdr = document.createElement('div');
      hdr.className = 'popover-section-header';
      hdr.textContent = 'Recent Workspaces';
      workspacePopover.appendChild(hdr);

      const list = document.createElement('div');
      list.className = 'popover-list';
      for (const dir of recents) {
        const active = dir.toLowerCase() === (state.workspaceDir || '').toLowerCase();
        const b = document.createElement('button');
        b.type = 'button';
        b.className = `popover-item${active ? ' selected' : ''}`;
        b.title = dir;
        b.innerHTML =
          `<span class="popover-item-main"><span class="popover-item-title">${escapeHtml(basenameOfPath(dir))}</span><span class="popover-item-sub">${escapeHtml(dir)}</span></span>` +
          `<span class="popover-check">${active ? '✓' : ''}</span>`;
        b.addEventListener('click', () => {
          closeAllPopovers();
          if (!active) postToHost({ type: 'select_workspace', workspaceDir: dir });
        });
        list.appendChild(b);
      }
      workspacePopover.appendChild(list);
    }
  }

  function applyConfigOptions(configOptions) {
    if (!Array.isArray(configOptions)) return;
    let sawThought = false;
    for (const opt of configOptions) {
      if (opt.id === 'model') {
        state.models = Array.isArray(opt.options) ? opt.options : [];
        if (opt.currentValue) state.currentModel = opt.currentValue;
      } else if (opt.id === 'thought_level') {
        sawThought = true;
        state.thoughtLevels = Array.isArray(opt.options) ? opt.options : [];
        if (opt.currentValue) state.currentThoughtLevel = opt.currentValue;
      } else if (opt.id === 'mode') {
        state.modes = Array.isArray(opt.options) ? opt.options : [];
        if (opt.currentValue) state.currentMode = opt.currentValue;
      }
    }
    if (!sawThought) {
      state.thoughtLevels = [];
    }
    renderConfigPickers();
  }

  function renderConfigPickers() {
    const activeModel = state.models.find((m) => m.value === state.currentModel) || state.models[0];
    modelPickerLabel.textContent = activeModel ? shortModelLabel(activeModel.name, activeModel.value) : 'Neon';

    modelOptionsList.innerHTML = '';
    for (const m of state.models) {
      const isSelected = m.value === state.currentModel;
      const btn = document.createElement('button');
      btn.type = 'button';
      btn.className = `popover-item${isSelected ? ' selected' : ''}`;
      btn.innerHTML =
        `<div class="popover-item-main">` +
          `<span class="popover-item-title">${escapeHtml(m.name || m.value)}</span>` +
          `<span class="popover-item-sub">${escapeHtml(modelSubtitle(m.name, m.value))}</span>` +
        `</div>` +
        `<span class="popover-check">${isSelected ? '✓' : ''}</span>`;
      btn.addEventListener('click', () => {
        selectConfigOption('model', m.value);
        closeAllPopovers();
      });
      modelOptionsList.appendChild(btn);
    }

    const hasThoughts = Array.isArray(state.thoughtLevels) && state.thoughtLevels.length > 0;
    thinkingSectionDivider.classList.toggle('hidden', !hasThoughts);
    thinkingRowBtn.classList.toggle('hidden', !hasThoughts);

    if (hasThoughts) {
      const activeThought = state.thoughtLevels.find((t) => t.value === state.currentThoughtLevel) || state.thoughtLevels[0];
      thinkingCurrentSub.textContent = activeThought ? (activeThought.name || activeThought.value) : 'High';

      thinkingPopover.innerHTML = '';
      for (const t of state.thoughtLevels) {
        const isSelected = t.value === state.currentThoughtLevel;
        const btn = document.createElement('button');
        btn.type = 'button';
        btn.className = `popover-item${isSelected ? ' selected' : ''}`;
        btn.innerHTML =
          `<span class="popover-item-title">${escapeHtml(t.name || t.value)}</span>` +
          `<span class="popover-check">${isSelected ? '✓' : ''}</span>`;
        btn.addEventListener('click', (e) => {
          e.stopPropagation();
          selectConfigOption('thought_level', t.value);
          closeAllPopovers();
        });
        thinkingPopover.appendChild(btn);
      }
    } else {
      thinkingPopover.classList.add('hidden');
    }

    const activeMode = state.modes.find((m) => m.value === state.currentMode);
    modePickerLabel.textContent = friendlyModeLabel(state.currentMode, activeMode?.name);

    modePopover.innerHTML = '';
    const modesToRender = state.modes.length > 0 ? state.modes : [
      { value: 'default', name: 'Default', description: 'Ask before edits and commands, per your permission settings.' },
      { value: 'accept-edits', name: 'Accept edits', description: 'Approve file edits in the workspace without asking.' },
      { value: 'auto', name: 'Auto', description: 'Approve edits and safe commands; ask before irreversible actions.' },
      { value: 'plan', name: 'Plan', description: 'Plan carefully before executing a task.' }
    ];

    for (const m of modesToRender) {
      const isSelected = m.value === state.currentMode;
      const btn = document.createElement('button');
      btn.type = 'button';
      btn.className = `popover-item${isSelected ? ' selected' : ''}`;
      btn.innerHTML =
        `<div class="popover-item-main">` +
          `<span class="popover-item-title">${escapeHtml(friendlyModeLabel(m.value, m.name))}</span>` +
          (m.description ? `<span class="popover-item-sub">${escapeHtml(m.description)}</span>` : '') +
        `</div>` +
        `<span class="popover-check">${isSelected ? '✓' : ''}</span>`;
      btn.addEventListener('click', () => {
        selectConfigOption('mode', m.value);
        closeAllPopovers();
      });
      modePopover.appendChild(btn);
    }
  }

  function selectConfigOption(configId, value) {
    if (configId === 'model') state.currentModel = value;
    else if (configId === 'thought_level') state.currentThoughtLevel = value;
    else if (configId === 'mode') state.currentMode = value;
    renderConfigPickers();
    postToHost({ type: 'set_config', configId, value });
  }

  // =========================================================================
  // FOOTER STATUS & QUOTA POPOVER
  // =========================================================================

  function renderAgentStatusPopover(data) {
    const groups = data?.usage?.command?.data?.groups;
    if (Array.isArray(groups) && groups.length > 0) {
      let html = '';
      for (const g of groups) {
        html += `<div class="quota-group"><div class="quota-group-name">${escapeHtml(g.name || '')}</div>`;
        for (const b of g.buckets || []) {
          const pct = Math.max(0, Math.min(100, Math.round((b.remaining_fraction ?? 0) * 100)));
          const barCls = pct <= 20 ? 'low' : (pct <= 45 ? 'warn' : '');
          const label = b.window === '5h' ? '5-Hour Limit' : (b.window === 'weekly' ? 'Weekly Limit' : (b.name || 'Limit'));
          html +=
            `<div class="quota-row" title="${escapeHtml(b.description || '')}">` +
              `<div class="quota-row-head"><span>${escapeHtml(label)}</span><span>${pct}% left</span></div>` +
              `<div class="quota-bar"><div class="quota-fill ${barCls}" style="width:${pct}%"></div></div>` +
            `</div>`;
        }
        html += '</div>';
      }
      statusQuotaBody.innerHTML = html;
    } else {
      statusQuotaBody.innerHTML = `<div class="status-loading">${data?.agyFound === false ? 'Antigravity CLI (agy.EXE) not found.' : 'Quota info unavailable right now.'}</div>`;
    }

    const servers = Array.isArray(data?.mcpServers) ? data.mcpServers : [];
    const enabledCount = servers.filter((s) => String(s.status || '').toLowerCase() === 'enabled').length;
    statusMcpCount.textContent = servers.length > 0 ? `${enabledCount}/${servers.length} active` : '0';

    if (servers.length === 0) {
      statusMcpBody.innerHTML = '<div class="status-loading">No MCP servers configured.</div>';
    } else {
      statusMcpBody.innerHTML = servers.map((s) => {
        const on = String(s.status || '').toLowerCase() === 'enabled';
        return `<span class="mcp-badge" title="${escapeHtml(s.command || '')}"><span class="mcp-dot${on ? '' : ' off'}"></span>${escapeHtml(s.name)}</span>`;
      }).join('');
    }

    if (!statusPopover.classList.contains('hidden')) {
      positionPopoverNear(statusPopover, footerProfileBtn, 'right-bottom');
    }
  }

  function openStatusPopover() {
    const wasHidden = statusPopover.classList.contains('hidden');
    closeAllPopovers();
    if (!wasHidden) return;
    statusQuotaBody.innerHTML = '<div class="status-loading">Checking quota...</div>';
    statusMcpBody.innerHTML = '<div class="status-loading">Loading...</div>';
    positionPopoverNear(statusPopover, footerProfileBtn, 'right-bottom');
    postToHost({ type: 'get_agent_status' });
  }

  // =========================================================================
  // ATTACHMENTS
  // =========================================================================

  function renderAttachments() {
    if (state.attachments.length === 0) {
      attachmentsRow.classList.add('hidden');
      attachmentsRow.innerHTML = '';
      updateSendButton();
      return;
    }

    attachmentsRow.classList.remove('hidden');
    attachmentsRow.innerHTML = '';
    for (const att of state.attachments) {
      const chip = document.createElement('div');
      chip.className = 'attach-chip';
      const thumb = att.previewUrl ? `<img src="${att.previewUrl}" alt="" data-lightbox-src="${att.previewUrl}" data-lightbox-caption="${escapeHtml(att.fileName)}" />` : '';
      chip.innerHTML =
        `${thumb}<span class="attach-chip-name" title="${escapeHtml(att.sourcePath || att.fileName)}">${escapeHtml(att.fileName)}</span>` +
        `<button type="button" class="attach-chip-remove" title="Remove">&times;</button>`;
      chip.querySelector('.attach-chip-remove').addEventListener('click', () => {
        state.attachments = state.attachments.filter((x) => x.id !== att.id);
        renderAttachments();
      });
      attachmentsRow.appendChild(chip);
    }
    updateSendButton();
  }

  function addBrowserFile(file) {
    const id = `${Date.now()}-${Math.random().toString(36).slice(2, 7)}`;
    const mime = file.type || 'application/octet-stream';
    if (mime.startsWith('image/')) {
      const reader = new FileReader();
      reader.onload = () => {
        const dataUrl = String(reader.result || '');
        const comma = dataUrl.indexOf(',');
        const b64 = comma >= 0 ? dataUrl.slice(comma + 1) : '';
        state.attachments.push({
          id,
          fileName: file.name || `pasted-${Date.now()}.png`,
          mimeType: mime,
          base64Data: b64,
          sourcePath: null,
          previewUrl: dataUrl
        });
        renderAttachments();
      };
      reader.readAsDataURL(file);
    } else {
      state.attachments.push({
        id,
        fileName: file.name,
        mimeType: mime,
        base64Data: null,
        sourcePath: file.name,
        previewUrl: null
      });
      renderAttachments();
    }
  }

  // =========================================================================
  // CONVERSATION TURN RENDERING (rAF-BATCHED STREAMING + DIFFS + PLANS + ACTIONS)
  // =========================================================================

  function stopSpeech() {
    try {
      if (window.speechSynthesis) window.speechSynthesis.cancel();
    } catch {}
    if (state.speakingBtn) {
      state.speakingBtn.classList.remove('active');
      const sp = state.speakingBtn.querySelector('span');
      if (sp) sp.textContent = 'Listen';
      state.speakingBtn = null;
    }
  }

  function toggleReadAloud(text, btn) {
    if (!window.speechSynthesis) {
      showToast('Speech synthesis unavailable');
      return;
    }
    if (state.speakingBtn === btn) {
      stopSpeech();
      return;
    }
    stopSpeech();

    const plain = stripMarkdownForSpeech(text);
    if (!plain) return;

    const utter = new SpeechSynthesisUtterance(plain);
    const rtl = isRtlText(plain);
    utter.lang = rtl ? 'ar-SA' : 'en-US';
    const voices = window.speechSynthesis.getVoices() || [];
    const match = voices.find((v) => v.lang && v.lang.toLowerCase().startsWith(rtl ? 'ar' : 'en'));
    if (match) utter.voice = match;

    state.speakingBtn = btn;
    btn.classList.add('active');
    const sp = btn.querySelector('span');
    if (sp) sp.textContent = 'Stop';

    utter.onend = () => {
      if (state.speakingBtn === btn) stopSpeech();
    };
    utter.onerror = () => {
      if (state.speakingBtn === btn) stopSpeech();
    };
    window.speechSynthesis.speak(utter);
  }

  function appendUserMessage(text, attachments = []) {
    setEmptyState(false);
    const row = document.createElement('div');
    row.className = 'msg-row-user';

    const images = (attachments || []).filter((a) => a.previewUrl || (a.mimeType?.startsWith('image/') && a.base64Data));
    const nonImages = (attachments || []).filter((a) => !images.includes(a));

    if (images.length > 0) {
      const imgWrap = document.createElement('div');
      imgWrap.className = 'user-attach-img-wrap';
      for (const img of images) {
        const src = img.previewUrl || `data:${img.mimeType};base64,${img.base64Data}`;
        const el = document.createElement('img');
        el.className = 'user-attach-thumb';
        el.src = src;
        el.alt = img.fileName || 'Attached image';
        el.dataset.lightboxSrc = src;
        el.dataset.lightboxCaption = img.fileName || 'Image';
        imgWrap.appendChild(el);
      }
      row.appendChild(imgWrap);
    }

    if (nonImages.length > 0) {
      const attWrap = document.createElement('div');
      attWrap.className = 'user-attachments';
      for (const a of nonImages) {
        const b = document.createElement('span');
        b.className = 'user-attach-badge';
        b.textContent = `📎 ${a.fileName}`;
        if (a.sourcePath) b.title = a.sourcePath;
        attWrap.appendChild(b);
      }
      row.appendChild(attWrap);
    }

    const bubble = document.createElement('div');
    bubble.className = 'user-bubble';
    bubble.dir = isRtlText(text) ? 'rtl' : 'ltr';
    bubble.textContent = text;
    row.appendChild(bubble);

    // Gemini-style hover actions on user messages (Copy)
    const actions = document.createElement('div');
    actions.className = 'user-actions';

    const copyBtn = document.createElement('button');
    copyBtn.type = 'button';
    copyBtn.className = 'turn-action-btn';
    copyBtn.innerHTML =
      `<svg width="13" height="13" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round">` +
        `<rect x="9" y="9" width="13" height="13" rx="2" ry="2"></rect>` +
        `<path d="M5 15H4a2 2 0 0 1-2-2V4a2 2 0 0 1 2-2h9a2 2 0 0 1 2 2v1"></path>` +
      `</svg><span>Copy</span>`;
    copyBtn.addEventListener('click', async () => {
      try {
        await navigator.clipboard.writeText(bubble.textContent || '');
        const sp = copyBtn.querySelector('span');
        sp.textContent = 'Copied';
        setTimeout(() => { sp.textContent = 'Copy'; }, 1300);
      } catch {}
    });

    actions.appendChild(copyBtn);
    row.appendChild(actions);

    messagesContainer.appendChild(row);
    state.turnsHistory.push({ role: 'user', text: text || '', attachments: attachments || [] });
    if (!state.isLoadingSession) scrollToBottom(true);
    return { bubble, row };
  }

  function appendImageToRow(row, mimeType, base64Data, caption = 'Image') {
    if (!row || !base64Data) return;
    let imgWrap = row.querySelector('.user-attach-img-wrap');
    if (!imgWrap) {
      imgWrap = document.createElement('div');
      imgWrap.className = 'user-attach-img-wrap';
      row.insertBefore(imgWrap, row.firstChild);
    }
    const src = `data:${mimeType || 'image/png'};base64,${base64Data}`;
    const el = document.createElement('img');
    el.className = 'user-attach-thumb';
    el.src = src;
    el.alt = caption;
    el.dataset.lightboxSrc = src;
    el.dataset.lightboxCaption = caption;
    imgWrap.appendChild(el);
  }

  function createAssistantTurn(streaming = true, promptTextForRegen = null) {
    setEmptyState(false);
    const row = document.createElement('div');
    row.className = 'msg-row-assistant';

    const header = document.createElement('div');
    header.className = 'assistant-turn-header';
    header.innerHTML =
      `<svg class="gemini-spark-icon${streaming ? ' pulsing' : ''}" viewBox="0 0 24 24">` +
        `<path fill="#A8C7FA" d="M12,1 C12,7 17,12 23,12 C17,12 12,17 12,23 C12,17 7,12 1,12 C7,12 12,7 12,1 Z" />` +
      `</svg>` +
      `<span class="turn-status-label">${streaming ? 'Working...' : 'Agent'}</span>`;
    row.appendChild(header);

    const thinkingBox = document.createElement('div');
    thinkingBox.className = 'thinking-box hidden';
    thinkingBox.innerHTML =
      `<button type="button" class="thinking-toggle">` +
        `<span class="thinking-label">Thinking</span>` +
        `<svg class="thinking-chevron" width="13" height="13" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><polyline points="6 9 12 15 18 9"></polyline></svg>` +
      `</button>` +
      `<div class="thinking-content"></div>`;
    thinkingBox.querySelector('.thinking-toggle').addEventListener('click', () => {
      thinkingBox.classList.toggle('open');
    });
    row.appendChild(thinkingBox);

    const planCard = document.createElement('div');
    planCard.className = 'plan-card hidden';
    row.appendChild(planCard);

    const toolsStack = document.createElement('div');
    toolsStack.className = 'tools-stack hidden';
    const toolsGroupToggle = document.createElement('button');
    toolsGroupToggle.type = 'button';
    toolsGroupToggle.className = 'tools-group-toggle hidden';
    toolsGroupToggle.innerHTML =
      `<span class="tools-group-label">Tools</span>` +
      `<svg class="group-chevron" width="12" height="12" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><polyline points="6 9 12 15 18 9"></polyline></svg>`;
    toolsGroupToggle.addEventListener('click', () => {
      const collapsed = toolsStack.classList.contains('grouped-collapsed');
      toolsStack.classList.toggle('grouped-collapsed', !collapsed);
      toolsStack.classList.toggle('grouped-expanded', collapsed);
    });
    toolsStack.appendChild(toolsGroupToggle);
    row.appendChild(toolsStack);

    const markdownEl = document.createElement('div');
    markdownEl.className = 'assistant-markdown';
    row.appendChild(markdownEl);

    // Complete Gemini-style Assistant Action Row: Copy | Regenerate | Listen | Export
    const actionsEl = document.createElement('div');
    actionsEl.className = 'assistant-actions hidden';

    const copyBtn = document.createElement('button');
    copyBtn.type = 'button';
    copyBtn.className = 'turn-action-btn';
    copyBtn.innerHTML =
      `<svg width="14" height="14" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round">` +
        `<rect x="9" y="9" width="13" height="13" rx="2" ry="2"></rect>` +
        `<path d="M5 15H4a2 2 0 0 1-2-2V4a2 2 0 0 1 2-2h9a2 2 0 0 1 2 2v1"></path>` +
      `</svg><span>Copy</span>`;

    const regenBtn = document.createElement('button');
    regenBtn.type = 'button';
    regenBtn.className = 'turn-action-btn';
    regenBtn.title = 'Regenerate response';
    regenBtn.innerHTML =
      `<svg width="14" height="14" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round">` +
        `<polyline points="23 4 23 10 17 10"></polyline>` +
        `<path d="M20.49 15a9 9 0 1 1-2.12-9.36L23 10"></path>` +
      `</svg><span>Retry</span>`;

    const speakBtn = document.createElement('button');
    speakBtn.type = 'button';
    speakBtn.className = 'turn-action-btn';
    speakBtn.title = 'Read aloud';
    speakBtn.innerHTML =
      `<svg width="14" height="14" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round">` +
        `<polygon points="11 5 6 9 2 9 2 15 6 15 11 19 11 5"></polygon>` +
        `<path d="M15.54 8.46a5 5 0 0 1 0 7.07"></path>` +
      `</svg><span>Listen</span>`;

    actionsEl.appendChild(copyBtn);
    actionsEl.appendChild(regenBtn);
    actionsEl.appendChild(speakBtn);
    row.appendChild(actionsEl);

    messagesContainer.appendChild(row);

    const lastUserEntry = [...state.turnsHistory].reverse().find((t) => t.role === 'user');
    const turn = {
      el: row,
      headerSpark: header.querySelector('.gemini-spark-icon'),
      statusLabel: header.querySelector('.turn-status-label'),
      thinkingBox,
      thinkingLabel: thinkingBox.querySelector('.thinking-label'),
      thinkingContent: thinkingBox.querySelector('.thinking-content'),
      thinkingRaw: '',
      thinkingStartTs: 0,
      planCard,
      toolsStack,
      toolsGroupToggle,
      toolsGroupLabel: toolsGroupToggle.querySelector('.tools-group-label'),
      toolCards: new Map(),
      markdownEl,
      markdownRaw: '',
      renderRafId: null,
      actionsEl,
      sourcePrompt: promptTextForRegen ?? lastUserEntry?.text ?? ''
    };

    copyBtn.addEventListener('click', async () => {
      try {
        await navigator.clipboard.writeText(turn.markdownRaw || '');
        const span = copyBtn.querySelector('span');
        span.textContent = 'Copied ✓';
        setTimeout(() => { span.textContent = 'Copy'; }, 1400);
      } catch {}
    });

    regenBtn.addEventListener('click', () => {
      if (state.isStreaming || !turn.sourcePrompt) return;
      sendPromptText(turn.sourcePrompt, []);
    });

    speakBtn.addEventListener('click', () => toggleReadAloud(turn.markdownRaw, speakBtn));

    state.activeTurn = turn;
    if (!state.isLoadingSession) scrollToBottom(true);
    return turn;
  }

  function scheduleTurnMarkdownRender(turn, immediate = false) {
    if (!turn) return;
    if (immediate) {
      if (turn.renderRafId) {
        cancelAnimationFrame(turn.renderRafId);
        turn.renderRafId = null;
      }
      turn.markdownEl.innerHTML = renderMarkdown(turn.markdownRaw);
      if (!state.isLoadingSession) scrollToBottom();
      return;
    }
    if (turn.renderRafId) return;
    turn.renderRafId = requestAnimationFrame(() => {
      turn.renderRafId = null;
      turn.markdownEl.innerHTML = renderMarkdown(turn.markdownRaw);
      if (!state.isLoadingSession) scrollToBottom();
    });
  }

  function ensureActiveTurn() {
    if (!state.activeTurn) createAssistantTurn(state.isStreaming);
    return state.activeTurn;
  }

  function renderPlanUpdate(turn, entries) {
    if (!Array.isArray(entries) || entries.length === 0) return;
    turn.planCard.classList.remove('hidden');
    const done = entries.filter((e) => e.status === 'completed').length;
    turn.planCard.innerHTML =
      `<div class="plan-card-title">` +
        `<svg width="13" height="13" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2"><polyline points="9 11 12 14 22 4"></polyline><path d="M21 12v7a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2h11"></path></svg>` +
        `<span>Plan (${done}/${entries.length})</span>` +
      `</div>` +
      entries.map((e) => {
        const st = String(e.status || 'pending').toLowerCase();
        const txt = e.content || e.title || '';
        return `<div class="plan-step ${escapeHtml(st)}" dir="${isRtlText(txt) ? 'rtl' : 'ltr'}"><span class="plan-step-dot"></span><span>${escapeHtml(txt)}</span></div>`;
      }).join('');
    if (!state.isLoadingSession) scrollToBottom();
  }

  function toolIconSvg(kind) {
    if (kind === 'execute') {
      return '<svg width="13" height="13" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><polyline points="4 17 10 11 4 5"></polyline><line x1="12" y1="19" x2="20" y2="19"></line></svg>';
    }
    if (kind === 'edit' || kind === 'write') {
      return '<svg width="13" height="13" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="M12 20h9"></path><path d="M16.5 3.5a2.121 2.121 0 0 1 3 3L7 19l-4 1 1-4L16.5 3.5z"></path></svg>';
    }
    if (kind === 'read' || kind === 'search') {
      return '<svg width="13" height="13" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><circle cx="11" cy="11" r="8"></circle><line x1="21" y1="21" x2="16.65" y2="16.65"></line></svg>';
    }
    return '<svg width="13" height="13" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="M14.7 6.3a1 1 0 0 0 0 1.4l1.6 1.6a1 1 0 0 0 1.4 0l3.77-3.77a6 6 0 0 1-7.94 7.94l-6.91 6.91a2.12 2.12 0 0 1-3-3l6.91-6.91a6 6 0 0 1 7.94-7.94l-3.76 3.76z"></path></svg>';
  }

  function formatToolPayload(val) {
    if (val === undefined || val === null) return '';
    if (typeof val === 'string') return val;
    if (typeof val === 'object' && typeof val.output === 'string') return val.output;
    try { return JSON.stringify(val, null, 2); } catch { return String(val); }
  }

  function updateToolsGroupSummary(turn) {
    const count = turn.toolCards.size;
    if (count < 3) {
      turn.toolsGroupToggle.classList.add('hidden');
      turn.toolsStack.classList.remove('grouped-collapsed', 'grouped-expanded');
      return;
    }

    let runningCount = 0;
    for (const c of turn.toolCards.values()) {
      if (c.isRunning) runningCount++;
    }

    turn.toolsGroupToggle.classList.remove('hidden');
    turn.toolsGroupLabel.textContent = runningCount > 0
      ? `Running ${runningCount} of ${count} steps`
      : `Used ${count} tools`;

    if (!turn.toolsStack.classList.contains('grouped-expanded') && !turn.toolsStack.classList.contains('grouped-collapsed')) {
      turn.toolsStack.classList.add('grouped-collapsed');
    }
  }

  function upsertToolCard(turn, update) {
    const id = update.toolCallId || `tool-${turn.toolCards.size + 1}`;
    turn.toolsStack.classList.remove('hidden');

    let cardObj = turn.toolCards.get(id);
    if (!cardObj) {
      const el = document.createElement('div');
      el.className = 'tool-card';
      el.innerHTML =
        `<button type="button" class="tool-card-header">` +
          `<span class="tool-card-icon">${toolIconSvg(update.kind)}</span>` +
          `<span class="tool-card-info">` +
            `<span class="tool-card-name"></span>` +
            `<span class="tool-card-title"></span>` +
          `</span>` +
          `<span class="tool-card-status running">Running</span>` +
        `</button>` +
        `<div class="tool-card-body"></div>`;

      el.querySelector('.tool-card-header').addEventListener('click', () => el.classList.toggle('open'));
      turn.toolsStack.appendChild(el);
      cardObj = {
        el,
        nameEl: el.querySelector('.tool-card-name'),
        titleEl: el.querySelector('.tool-card-title'),
        statusEl: el.querySelector('.tool-card-status'),
        bodyEl: el.querySelector('.tool-card-body'),
        rawInput: null,
        rawOutput: null,
        contentBlocks: null,
        locations: null,
        isRunning: true
      };
      turn.toolCards.set(id, cardObj);
    }

    if (update.name) cardObj.nameEl.textContent = update.name;
    if (!cardObj.nameEl.textContent) cardObj.nameEl.textContent = update.kind || 'tool';
    if (update.title) cardObj.titleEl.textContent = update.title;

    const status = (update.status || (state.isLoadingSession ? 'completed' : '')).toLowerCase();
    cardObj.statusEl.classList.remove('running', 'completed', 'failed');
    if (status === 'completed' || status === 'done' || status === 'success') {
      cardObj.statusEl.classList.add('completed');
      cardObj.statusEl.textContent = 'Done ✓';
      cardObj.isRunning = false;
      cardObj.el.classList.remove('is-running');
    } else if (status === 'failed' || status === 'error' || status === 'cancelled') {
      cardObj.statusEl.classList.add('failed');
      cardObj.statusEl.textContent = status === 'cancelled' ? 'Cancelled' : 'Failed';
      cardObj.isRunning = false;
      cardObj.el.classList.remove('is-running');
    } else {
      cardObj.statusEl.classList.add('running');
      cardObj.statusEl.textContent = 'Running...';
      cardObj.isRunning = true;
      cardObj.el.classList.add('is-running');
    }

    if (update.rawInput !== undefined) cardObj.rawInput = update.rawInput;
    else if (update.args !== undefined) cardObj.rawInput = update.args;
    if (update.rawOutput !== undefined) cardObj.rawOutput = update.rawOutput;
    if (Array.isArray(update.content)) cardObj.contentBlocks = update.content;
    else if (update.content !== undefined && cardObj.rawOutput === null) cardObj.rawOutput = update.content;
    if (Array.isArray(update.locations)) cardObj.locations = update.locations;

    let bodyHtml = '';

    // Clickable locations chips
    if (Array.isArray(cardObj.locations) && cardObj.locations.length > 0) {
      bodyHtml += '<div class="tool-locations">';
      for (const loc of cardObj.locations) {
        if (!loc?.path) continue;
        const p = cleanDisplayPath(loc.path);
        bodyHtml += `<a href="#" class="file-link-chip" data-open-path="${escapeHtml(p)}" title="Open ${escapeHtml(p)}">${escapeHtml(basenameOfPath(p))}</a>`;
      }
      bodyHtml += '</div>';
    }

    // Colored diff blocks from ACP content
    let renderedDiff = false;
    if (Array.isArray(cardObj.contentBlocks)) {
      for (const blk of cardObj.contentBlocks) {
        if (blk && blk.type === 'diff') {
          bodyHtml += renderDiffBlock(blk.path, blk.oldText, blk.newText);
          renderedDiff = true;
        }
      }
    }

    const inText = formatToolPayload(cardObj.rawInput);
    const outText = formatToolPayload(cardObj.rawOutput);
    if (inText && !renderedDiff) {
      bodyHtml += `<div class="tool-detail-label">Input</div><pre class="tool-detail-pre">${escapeHtml(inText.slice(0, 6000))}</pre>`;
    }
    if (outText) {
      bodyHtml += `<div class="tool-detail-label">Output</div><pre class="tool-detail-pre">${escapeHtml(outText.slice(0, 8000))}</pre>`;
    }
    cardObj.bodyEl.innerHTML = bodyHtml || '<div class="tool-detail-label">No details</div>';

    updateToolsGroupSummary(turn);
    if (!state.isLoadingSession) scrollToBottom();
  }

  function renderPermissionCard(requestKey, params) {
    const turn = ensureActiveTurn();
    turn.toolsStack.classList.remove('hidden');

    const tc = params?.toolCall || {};
    const title = tc.title || tc.name || 'Action requires approval';
    const rawIn = tc.rawInput || tc.args;
    const summaryText = rawIn ? formatToolPayload(rawIn) : title;
    const options = Array.isArray(params?.options) ? params.options : [
      { optionId: 'allow_once', name: 'Allow once', kind: 'allow_once' },
      { optionId: 'reject_once', name: 'Deny', kind: 'reject_once' }
    ];

    const card = document.createElement('div');
    card.className = 'permission-card';
    card.innerHTML =
      `<div class="permission-header">` +
        `<svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="M12 22s8-4 8-10V5l-8-3-8 3v7c0 6 8 10 8 10z"></path></svg>` +
        `<span>Approval needed: ${escapeHtml(title)}</span>` +
      `</div>` +
      `<div class="permission-summary">${escapeHtml(summaryText.slice(0, 2000))}</div>` +
      `<div class="permission-actions"></div>`;

    const actions = card.querySelector('.permission-actions');
    for (const opt of options) {
      const btn = document.createElement('button');
      btn.type = 'button';
      const kind = String(opt.kind || '').toLowerCase();
      let cls = 'perm-btn';
      if (kind.startsWith('allow')) cls += ' primary';
      else if (kind.startsWith('reject') || kind.startsWith('deny')) cls += ' danger';
      btn.className = cls;
      btn.textContent = opt.name || opt.optionId || 'Select';
      btn.addEventListener('click', () => {
        postToHost({ type: 'permission_response', requestKey, optionId: opt.optionId, cancelled: false });
        card.classList.add('resolved');
        actions.innerHTML = `<span class="permission-resolved-label">Selected: ${escapeHtml(opt.name || opt.optionId)}</span>`;
      });
      actions.appendChild(btn);
    }

    turn.toolsStack.appendChild(card);
    scrollToBottom(true);
  }

  function showStandaloneErrorBanner(errorMessage) {
    if (!errorMessage) return;
    setEmptyState(false);
    const errEl = document.createElement('div');
    errEl.className = 'error-banner';
    errEl.textContent = errorMessage;
    messagesContainer.appendChild(errEl);
    scrollToBottom(true);
  }

  function finishActiveTurn(errorMessage = null) {
    state.isStreaming = false;
    updateSendButton();

    if (state.activeTurn) {
      const t = state.activeTurn;
      if (t.markdownRaw) {
        scheduleTurnMarkdownRender(t, true);
      }
      t.headerSpark.classList.remove('pulsing');
      t.statusLabel.textContent = errorMessage ? 'Error' : 'Agent';

      if (t.thinkingStartTs > 0 && t.thinkingRaw) {
        const secs = Math.max(1, Math.round((Date.now() - t.thinkingStartTs) / 1000));
        t.thinkingLabel.textContent = `Thought for ${secs}s`;
      }

      if (errorMessage) {
        const errEl = document.createElement('div');
        errEl.className = 'error-banner';
        errEl.textContent = errorMessage;
        t.el.appendChild(errEl);
      }

      if (t.markdownRaw.trim()) {
        t.actionsEl.classList.remove('hidden');
        state.turnsHistory.push({ role: 'assistant', text: t.markdownRaw });
      }
      state.activeTurn = null;
    } else if (errorMessage) {
      showStandaloneErrorBanner(errorMessage);
    }
    if (!state.isLoadingSession) scrollToBottom();
  }

  // =========================================================================
  // ACTIONS TO HOST
  // =========================================================================

  function sendPromptText(text, attachments) {
    closeAllPopovers();
    stopSpeech();

    appendUserMessage(text || 'Attached files', attachments);
    state.isStreaming = true;
    createAssistantTurn(true, text);
    updateSendButton();

    postToHost({
      type: 'send_prompt',
      text,
      attachments: (attachments || []).map((a) => ({
        fileName: a.fileName,
        mimeType: a.mimeType,
        base64Data: a.base64Data,
        sourcePath: a.sourcePath
      }))
    });
  }

  function sendCurrentPrompt() {
    if (state.isStreaming) {
      postToHost({ type: 'cancel_turn' });
      return;
    }

    const text = promptInput.value.trim();
    const attachments = state.attachments.slice();
    if (!text && attachments.length === 0) return;

    promptInput.value = '';
    autoResizeTextarea();
    state.attachments = [];
    renderAttachments();

    sendPromptText(text, attachments);
  }

  function startNewChat() {
    closeAllPopovers();
    stopSpeech();
    collapseSidebarIfNarrow();
    if (state.isStreaming) postToHost({ type: 'cancel_turn' });
    state.isStreaming = false;
    state.isLoadingSession = false;
    state.activeTurn = null;
    state.replayUserEl = null;
    state.replayUserRow = null;
    state.turnsHistory = [];
    sessionLoadingBar.classList.add('hidden');
    messagesContainer.innerHTML = '';
    chatTitleText.textContent = '';
    chatTitleText.classList.add('hidden');
    contextUsagePill.classList.add('hidden');
    setEmptyState(true);
    updateSendButton();
    postToHost({ type: 'new_session' });
    promptInput.focus();
  }

  function loadExistingSession(sessionId, cwd, title) {
    closeAllPopovers();
    stopSpeech();
    if (state.isStreaming) postToHost({ type: 'cancel_turn' });
    state.isStreaming = false;
    state.isLoadingSession = true;
    state.activeTurn = null;
    state.replayUserEl = null;
    state.replayUserRow = null;
    state.turnsHistory = [];
    state.sessionId = sessionId;
    messagesContainer.innerHTML = '';
    sessionLoadingBar.classList.remove('hidden');
    chatTitleText.textContent = title || '';
    chatTitleText.classList.toggle('hidden', !title);
    setEmptyState(false);
    renderSessionsList();
    updateSendButton();
    postToHost({ type: 'load_session', sessionId, cwd });
  }

  function exportCurrentConversation() {
    if (state.turnsHistory.length === 0) {
      showToast('Nothing to export yet');
      return;
    }
    const title = chatTitleText.textContent.trim() || 'Agent Conversation';
    const parts = [`# ${title}\n`];
    for (const t of state.turnsHistory) {
      parts.push(t.role === 'user' ? `## User\n\n${t.text}\n` : `## Agent\n\n${t.text}\n`);
    }
    postToHost({ type: 'export_markdown', title, content: parts.join('\n---\n\n') });
  }

  function autoResizeTextarea() {
    promptInput.style.height = 'auto';
    promptInput.style.height = `${Math.min(promptInput.scrollHeight, 170)}px`;
    const val = promptInput.value;
    promptInput.dir = !val ? 'ltr' : (isRtlText(val) ? 'rtl' : 'ltr');
  }

  // =========================================================================
  // HOST MESSAGE RECEIVER
  // =========================================================================

  function handleHostMessage(msg) {
    if (!msg || typeof msg !== 'object') return;

    switch (msg.type) {
      case 'engine_state':
        updateEngineStatus(!!msg.isRunning, msg.statusText, msg.errorMessage);
        break;

      case 'workspace_changed':
        state.workspaceDir = msg.workspaceDir || '';
        if (Array.isArray(msg.recentWorkspaces)) state.recentWorkspaces = msg.recentWorkspaces;
        workspaceLabel.textContent = shortWorkspaceName(state.workspaceDir);
        workspaceBtn.title = `Working folder: ${state.workspaceDir}\nClick to change or open`;
        if (attachWorkspaceSub) attachWorkspaceSub.textContent = shortWorkspaceName(state.workspaceDir);
        break;

      case 'sessions_list':
        state.sessions = Array.isArray(msg.sessions) ? msg.sessions : [];
        if (Array.isArray(msg.pinnedIds)) state.pinnedIds = msg.pinnedIds;
        if (msg.renamedTitles && typeof msg.renamedTitles === 'object') state.renamedTitles = msg.renamedTitles;
        if (Array.isArray(msg.recentWorkspaces)) state.recentWorkspaces = msg.recentWorkspaces;
        renderSessionsList();
        break;

      case 'session_meta_updated':
        if (Array.isArray(msg.pinnedIds)) state.pinnedIds = msg.pinnedIds;
        if (msg.renamedTitles && typeof msg.renamedTitles === 'object') state.renamedTitles = msg.renamedTitles;
        if (Array.isArray(msg.recentWorkspaces)) state.recentWorkspaces = msg.recentWorkspaces;
        renderSessionsList();
        break;

      case 'session_deleted':
        if (msg.success && msg.wasActive) {
          messagesContainer.innerHTML = '';
          state.turnsHistory = [];
          chatTitleText.textContent = '';
          setEmptyState(true);
        } else if (!msg.success && msg.errorMessage) {
          showToast(msg.errorMessage, 3200);
        }
        break;

      case 'session_load_error':
        state.isLoadingSession = false;
        sessionLoadingBar.classList.add('hidden');
        showStandaloneErrorBanner(msg.errorMessage || 'Failed to load conversation.');
        break;

      case 'session_ready': {
        const wasLoading = state.isLoadingSession;
        state.isLoadingSession = false;
        sessionLoadingBar.classList.add('hidden');
        state.replayUserEl = null;
        state.replayUserRow = null;
        if (state.activeTurn && !state.isStreaming) finishActiveTurn();
        state.sessionId = msg.sessionId || state.sessionId;
        if (msg.workspaceDir) {
          state.workspaceDir = msg.workspaceDir;
          workspaceLabel.textContent = shortWorkspaceName(state.workspaceDir);
          workspaceBtn.title = `Working folder: ${state.workspaceDir}\nClick to change or open`;
          if (attachWorkspaceSub) attachWorkspaceSub.textContent = shortWorkspaceName(state.workspaceDir);
        }
        if (msg.tierName) {
          state.tierName = msg.tierName;
          tierBadge.textContent = msg.tierName.replace(/^Google AI\s+/i, '');
        }
        applyConfigOptions(msg.configOptions);
        renderSessionsList();
        if (messagesContainer.children.length === 0) {
          setEmptyState(true);
        } else if (wasLoading) {
          scrollToBottom(true);
        }
        break;
      }

      case 'session_update': {
        // Strict sessionId guard so rapid session switches never interleave replayed updates!
        if (msg.sessionId && state.sessionId && msg.sessionId.toLowerCase() !== state.sessionId.toLowerCase()) {
          return;
        }

        const u = msg.update;
        if (!u || typeof u !== 'object') return;
        const kind = u.sessionUpdate;

        if (kind === 'available_commands_update') {
          if (Array.isArray(u.availableCommands)) {
            state.commands = u.availableCommands
              .filter((c) => c && c.name)
              .sort((a, b) => String(a.name).localeCompare(String(b.name)));
          }
          return;
        }

        if (kind === 'config_option_update') {
          applyConfigOptions(u.configOptions);
          return;
        }

        if (kind === 'session_info_update') {
          if (u.title) {
            const custom = state.renamedTitles && state.renamedTitles[state.sessionId];
            const display = (custom && custom.trim()) ? custom.trim() : u.title;
            chatTitleText.textContent = display;
            if (!mainCanvas.classList.contains('empty-state')) {
              chatTitleText.classList.remove('hidden');
            }
            const found = state.sessions.find((s) => s.sessionId === state.sessionId);
            if (found) { found.title = u.title; renderSessionsList(); }
          }
          return;
        }

        if (kind === 'usage_update') {
          if (typeof u.used === 'number' && u.used > 0 && typeof u.size === 'number' && u.size > 0) {
            const pct = Math.min(100, Math.round((u.used / u.size) * 100));
            contextUsagePill.textContent = `${formatCompactNumber(u.used)} / ${formatCompactNumber(u.size)}`;
            contextUsagePill.title = `Context window: ${pct}% (${u.used.toLocaleString()} / ${u.size.toLocaleString()} tokens)`;
            if (!mainCanvas.classList.contains('empty-state')) {
              contextUsagePill.classList.remove('hidden');
            }
          }
          return;
        }

        if (kind === 'plan') {
          const turn = ensureActiveTurn();
          renderPlanUpdate(turn, u.entries);
          return;
        }

        if (kind === 'user_message_chunk') {
          if (state.activeTurn) finishActiveTurn();
          const c = u.content;
          if (!c) return;
          if (c.type === 'image' && c.data) {
            if (!state.replayUserRow) {
              const res = appendUserMessage('', []);
              state.replayUserEl = res.bubble;
              state.replayUserRow = res.row;
            }
            appendImageToRow(state.replayUserRow, c.mimeType || 'image/png', c.data, 'Attached image');
            return;
          }
          const chunk = c.text || '';
          if (!chunk) return;
          if (!state.replayUserEl) {
            const res = appendUserMessage(chunk, []);
            state.replayUserEl = res.bubble;
            state.replayUserRow = res.row;
          } else {
            state.replayUserEl.textContent += chunk;
            state.replayUserEl.dir = isRtlText(state.replayUserEl.textContent) ? 'rtl' : 'ltr';
            const last = state.turnsHistory[state.turnsHistory.length - 1];
            if (last && last.role === 'user') last.text = state.replayUserEl.textContent;
          }
          return;
        }

        if (kind === 'agent_thought_chunk') {
          state.replayUserEl = null;
          state.replayUserRow = null;
          const chunk = u.content?.text || '';
          if (!chunk) return;
          const turn = ensureActiveTurn();
          if (!turn.thinkingStartTs && state.isStreaming) turn.thinkingStartTs = Date.now();
          turn.thinkingBox.classList.remove('hidden');
          turn.thinkingRaw += chunk;
          turn.thinkingContent.textContent = turn.thinkingRaw;
          turn.thinkingContent.dir = isRtlText(turn.thinkingRaw) ? 'rtl' : 'ltr';
          turn.statusLabel.textContent = state.isStreaming ? 'Thinking...' : 'Agent';
          if (!state.isLoadingSession) scrollToBottom();
          return;
        }

        if (kind === 'tool_call' || kind === 'tool_call_update') {
          state.replayUserEl = null;
          state.replayUserRow = null;
          const turn = ensureActiveTurn();
          upsertToolCard(turn, u);
          if (state.isStreaming) {
            turn.statusLabel.textContent = u.title ? `Running: ${u.title}` : 'Running tool...';
          }
          return;
        }

        if (kind === 'agent_message_chunk') {
          state.replayUserEl = null;
          state.replayUserRow = null;
          const c = u.content;
          if (!c) return;
          const turn = ensureActiveTurn();
          if (c.type === 'image' && c.data) {
            const dataUrl = `data:${c.mimeType || 'image/png'};base64,${c.data}`;
            turn.markdownRaw += `\n\n![Agent image](${dataUrl})\n\n`;
            scheduleTurnMarkdownRender(turn, state.isLoadingSession);
            return;
          }
          const chunk = c.text || '';
          if (!chunk) return;
          turn.markdownRaw += chunk;
          scheduleTurnMarkdownRender(turn, false);
          if (state.isStreaming) turn.statusLabel.textContent = 'Responding...';
          return;
        }
        break;
      }

      case 'permission_request':
        renderPermissionCard(msg.requestKey, msg.params);
        break;

      case 'turn_completed':
        finishActiveTurn(msg.errorMessage || null);
        break;

      case 'files_picked':
        if (Array.isArray(msg.files)) {
          for (const f of msg.files) {
            state.attachments.push({
              id: `${Date.now()}-${Math.random().toString(36).slice(2, 7)}`,
              fileName: f.fileName,
              mimeType: f.mimeType || 'application/octet-stream',
              base64Data: f.base64Data || null,
              sourcePath: f.sourcePath || null,
              previewUrl: f.mimeType?.startsWith('image/') && f.base64Data
                ? `data:${f.mimeType};base64,${f.base64Data}`
                : null
            });
          }
          renderAttachments();
          promptInput.focus();
        }
        break;

      case 'workspace_files_result':
        handleWorkspaceFilesResult(msg.requestId, msg.files);
        break;

      case 'agent_status':
        renderAgentStatusPopover(msg);
        break;

      case 'new_chat_command':
        startNewChat();
        break;

      case 'focus_input':
        promptInput.focus();
        break;

      case 'sync_mode_switch':
        setModeSwitchUi(msg.mode || 'agent', !!msg.animate);
        if (msg.ackToken) {
          requestAnimationFrame(() => {
            requestAnimationFrame(() => {
              postToHost({ type: 'paint_ack', token: msg.ackToken });
            });
          });
        }
        break;

      case 'enter_view':
        break;

      case 'set_direction':
        applyDirectionOverride(msg.mode || 'off');
        break;

      case 'set_theme':
        applyTheme(msg.theme || 'dark');
        break;
    }
  }

  function applyDirectionOverride(mode) {
    const id = 'geminidesk-agent-dir-override';
    let styleTag = document.getElementById(id);
    if (mode === 'off') {
      if (styleTag) styleTag.remove();
      return;
    }
    if (!styleTag) {
      styleTag = document.createElement('style');
      styleTag.id = id;
      document.head.appendChild(styleTag);
    }
    styleTag.textContent = `.assistant-markdown, .user-bubble { direction: ${mode} !important; }`;
  }

  // =========================================================================
  // EVENT WIRING
  // =========================================================================

  if (hasWebViewHost) {
    window.chrome.webview.addEventListener('message', (ev) => handleHostMessage(ev.data));
  }

  brandHomeBtn.addEventListener('click', () => {
    if (appShell.classList.contains('sidebar-collapsed')) {
      setSidebarCollapsed(false);
      return;
    }
    triggerSwitchToGemini('chat');
  });
  if (modeSwitchGeminiBtn) modeSwitchGeminiBtn.addEventListener('click', () => triggerSwitchToGemini('chat'));
  if (modeSwitchAgentBtn) modeSwitchAgentBtn.addEventListener('click', () => setModeSwitchUi('agent', true));

  searchToggleBtn.addEventListener('click', () => {
    const closed = sidebarSearchWrap.classList.toggle('hidden');
    if (!closed) {
      sidebarSearchInput.focus();
    } else {
      sidebarSearchInput.value = '';
      sidebarSearchClearBtn.classList.add('hidden');
      state.searchQuery = '';
      renderSessionsList();
    }
  });

  sidebarSearchInput.addEventListener('input', () => {
    state.searchQuery = sidebarSearchInput.value;
    sidebarSearchClearBtn.classList.toggle('hidden', !state.searchQuery);
    renderSessionsList();
  });

  sidebarSearchClearBtn.addEventListener('click', () => {
    sidebarSearchInput.value = '';
    sidebarSearchClearBtn.classList.add('hidden');
    state.searchQuery = '';
    renderSessionsList();
    sidebarSearchInput.focus();
  });

  sidebarToggleBtn.addEventListener('click', () => setSidebarCollapsed(true));
  sidebarExpandBtn.addEventListener('click', () => setSidebarCollapsed(false));
  sidebarBackdrop.addEventListener('click', () => setSidebarCollapsed(true));
  if (sidebar) {
    sidebar.addEventListener('click', (e) => {
      if (!appShell.classList.contains('sidebar-collapsed')) return;
      if (!e.target.closest('button, a, input')) {
        setSidebarCollapsed(false);
      }
    });
  }
  newChatBtn.addEventListener('click', startNewChat);
  refreshSessionsBtn.addEventListener('click', () => postToHost({ type: 'list_sessions' }));
  exportChatBtn.addEventListener('click', exportCurrentConversation);

  workspaceBtn.addEventListener('click', (e) => {
    e.stopPropagation();
    const wasHidden = workspacePopover.classList.contains('hidden');
    closeAllPopovers();
    if (wasHidden) {
      renderWorkspacePopover();
      positionPopoverNear(workspacePopover, workspaceBtn, 'right-side');
    }
  });

  footerProfileBtn.addEventListener('click', (e) => {
    e.stopPropagation();
    openStatusPopover();
  });

  refreshStatusBtn.addEventListener('click', () => {
    statusQuotaBody.innerHTML = '<div class="status-loading">Refreshing...</div>';
    postToHost({ type: 'get_agent_status' });
  });

  statusRestartBtn.addEventListener('click', () => {
    closeAllPopovers();
    postToHost({ type: 'restart_engine' });
  });

  statusToggleEngineBtn.addEventListener('click', () => {
    closeAllPopovers();
    postToHost({ type: state.engineRunning ? 'stop_engine' : 'start_engine' });
  });

  statusLoginBtn.addEventListener('click', () => {
    closeAllPopovers();
    postToHost({ type: 'open_agy_login' });
  });

  stopEngineBtn.addEventListener('click', () => {
    postToHost({ type: state.engineRunning ? 'stop_engine' : 'start_engine' });
  });

  if (engineBannerInstallBtn) {
    engineBannerInstallBtn.addEventListener('click', () => postToHost({ type: 'install_agy_cli' }));
  }
  engineBannerStartBtn.addEventListener('click', () => postToHost({ type: 'start_engine' }));
  engineBannerLoginBtn.addEventListener('click', () => postToHost({ type: 'open_agy_login' }));

  // Frosted + Attach & Tools Menu
  attachBtn.addEventListener('click', (e) => {
    e.stopPropagation();
    const wasHidden = attachPopover.classList.contains('hidden');
    closeAllPopovers();
    if (wasHidden) {
      positionPopoverNear(attachPopover, attachBtn, 'left-above');
    }
  });

  attachUploadBtn.addEventListener('click', () => {
    closeAllPopovers();
    if (hasWebViewHost) postToHost({ type: 'pick_files' });
    else fileInputFallback.click();
  });

  attachScreenshotBtn.addEventListener('click', () => {
    closeAllPopovers();
    postToHost({ type: 'capture_screen' });
  });

  attachMentionBtn.addEventListener('click', () => {
    closeAllPopovers();
    const sep = promptInput.value && !/\s$/.test(promptInput.value) ? ' ' : '';
    promptInput.value += `${sep}@`;
    promptInput.focus();
    autoResizeTextarea();
    updateMentionAutocomplete();
  });

  attachSlashBtn.addEventListener('click', () => {
    closeAllPopovers();
    const sep = promptInput.value && !/\s$/.test(promptInput.value) ? ' ' : '';
    promptInput.value += `${sep}/`;
    promptInput.focus();
    autoResizeTextarea();
    updateSlashAutocomplete();
  });

  attachWorkspaceBtn.addEventListener('click', () => {
    closeAllPopovers();
    postToHost({ type: 'pick_workspace' });
  });

  micBtn.addEventListener('click', () => {
    promptInput.focus();
    postToHost({ type: 'start_voice_typing' });
  });

  fileInputFallback.addEventListener('change', () => {
    for (const f of fileInputFallback.files || []) addBrowserFile(f);
    fileInputFallback.value = '';
  });

  // Zero-state starter quick actions
  if (starterChips) {
    starterChips.addEventListener('click', (e) => {
      const btn = e.target.closest('.starter-chip');
      if (!btn) return;
      const action = btn.dataset.starter;
      if (action === 'workspace') {
        promptInput.value = 'Summarize the structure and key files of my current workspace.';
        autoResizeTextarea();
        updateSendButton();
        sendCurrentPrompt();
      } else if (action === 'screenshot') {
        postToHost({ type: 'capture_screen' });
      } else if (action === 'skills') {
        promptInput.value = '/';
        promptInput.focus();
        autoResizeTextarea();
        updateSlashAutocomplete();
      } else if (action === 'quota') {
        openStatusPopover();
      }
    });
  }

  modePickerBtn.addEventListener('click', (e) => {
    e.stopPropagation();
    const wasHidden = modePopover.classList.contains('hidden');
    closeAllPopovers();
    if (wasHidden) {
      positionPopoverNear(modePopover, modePickerBtn, 'right-side');
    }
  });

  modelPickerBtn.addEventListener('click', (e) => {
    e.stopPropagation();
    const wasHidden = modelPopover.classList.contains('hidden');
    closeAllPopovers();
    if (wasHidden) {
      modelPickerBtn.classList.add('open');
      positionPopoverNear(modelPopover, modelPickerBtn, 'right-above');
    }
  });

  thinkingRowBtn.addEventListener('click', (e) => {
    e.stopPropagation();
    const wasHidden = thinkingPopover.classList.contains('hidden');
    if (wasHidden) {
      positionPopoverNear(thinkingPopover, thinkingRowBtn, 'left-submenu');
    } else {
      thinkingPopover.classList.add('hidden');
    }
  });

  modalCancelBtn.addEventListener('click', closeModal);
  modalBackdrop.addEventListener('click', (e) => {
    if (e.target === modalBackdrop) closeModal();
  });
  modalConfirmBtn.addEventListener('click', () => {
    const fn = modalConfirmHandler;
    const val = modalInput.value;
    closeModal();
    if (fn) fn(val);
  });
  modalInput.addEventListener('keydown', (e) => {
    if (e.key === 'Enter') {
      e.preventDefault();
      modalConfirmBtn.click();
    } else if (e.key === 'Escape') {
      e.preventDefault();
      closeModal();
    }
  });

  lightboxCloseBtn.addEventListener('click', closeLightbox);
  imageLightbox.addEventListener('click', (e) => {
    if (e.target === imageLightbox) closeLightbox();
  });

  document.addEventListener('click', (e) => {
    const lbTarget = e.target.closest('[data-lightbox-src]');
    if (lbTarget) {
      e.preventDefault();
      openLightbox(lbTarget.dataset.lightboxSrc, lbTarget.dataset.lightboxCaption || '');
      return;
    }

    const fileLink = e.target.closest('[data-open-path]');
    if (fileLink) {
      e.preventDefault();
      const path = fileLink.dataset.openPath;
      if (path) {
        postToHost({ type: e.altKey ? 'reveal_path' : 'open_path', path });
      }
      return;
    }

    if (
      !e.target.closest('.glass-popover') &&
      !e.target.closest('#modelPickerBtn') &&
      !e.target.closest('#modePickerBtn') &&
      !e.target.closest('#workspaceBtn') &&
      !e.target.closest('#attachBtn') &&
      !e.target.closest('#footerProfileBtn') &&
      !e.target.closest('.session-menu-btn') &&
      !e.target.closest('#promptInput') &&
      !e.target.closest('.starter-chip')
    ) {
      closeAllPopovers();
    }
  });

  messagesScroll.addEventListener('scroll', updateScrollBottomButton, { passive: true });
  scrollBottomBtn.addEventListener('click', () => scrollToBottom(true, true));

  window.addEventListener('resize', () => {
    closeAllPopovers();
    const isNarrow = window.innerWidth <= 720;
    if (isNarrow && !state.wasNarrowViewport) {
      setSidebarCollapsed(true);
    } else if (!isNarrow && state.wasNarrowViewport) {
      setSidebarCollapsed(false);
    }
    state.wasNarrowViewport = isNarrow;
    syncSidebarBackdrop();
  });

  messagesContainer.addEventListener('click', async (e) => {
    const btn = e.target.closest('button[data-copy-code]');
    if (!btn) return;
    const code = btn.closest('.code-block-wrap')?.querySelector('pre code')?.textContent || '';
    try {
      await navigator.clipboard.writeText(code);
      btn.textContent = 'Copied ✓';
      setTimeout(() => { btn.textContent = 'Copy'; }, 1400);
    } catch {}
  });

  promptInput.addEventListener('input', () => {
    autoResizeTextarea();
    updateSendButton();
    updateSlashAutocomplete();
    updateMentionAutocomplete();
  });

  promptInput.addEventListener('click', () => {
    if (state.slashOpen) updateSlashAutocomplete();
    if (state.mentionOpen) updateMentionAutocomplete();
  });

  promptInput.addEventListener('keydown', (e) => {
    if (state.slashOpen && state.slashMatches.length > 0) {
      if (e.key === 'ArrowDown') {
        e.preventDefault();
        state.slashActiveIndex = (state.slashActiveIndex + 1) % state.slashMatches.length;
        refreshSlashHighlight();
        return;
      }
      if (e.key === 'ArrowUp') {
        e.preventDefault();
        state.slashActiveIndex = (state.slashActiveIndex - 1 + state.slashMatches.length) % state.slashMatches.length;
        refreshSlashHighlight();
        return;
      }
      if (e.key === 'Tab' || (e.key === 'Enter' && !e.shiftKey && !e.isComposing)) {
        e.preventDefault();
        applySlashSelection(state.slashMatches[state.slashActiveIndex]);
        return;
      }
      if (e.key === 'Escape') {
        e.preventDefault();
        e.stopPropagation();
        closeSlashPopover();
        return;
      }
    }

    if (state.mentionOpen && state.mentionMatches.length > 0) {
      if (e.key === 'ArrowDown') {
        e.preventDefault();
        state.mentionActiveIndex = (state.mentionActiveIndex + 1) % state.mentionMatches.length;
        refreshMentionHighlight();
        return;
      }
      if (e.key === 'ArrowUp') {
        e.preventDefault();
        state.mentionActiveIndex = (state.mentionActiveIndex - 1 + state.mentionMatches.length) % state.mentionMatches.length;
        refreshMentionHighlight();
        return;
      }
      if (e.key === 'Tab' || (e.key === 'Enter' && !e.shiftKey && !e.isComposing)) {
        e.preventDefault();
        applyMentionSelection(state.mentionMatches[state.mentionActiveIndex]);
        return;
      }
      if (e.key === 'Escape') {
        e.preventDefault();
        e.stopPropagation();
        closeMentionPopover();
        return;
      }
    }

    if (e.key === 'Enter' && !e.shiftKey && !e.isComposing) {
      e.preventDefault();
      sendCurrentPrompt();
    }
  });

  promptInput.addEventListener('paste', (e) => {
    const items = e.clipboardData?.items;
    let handledImage = false;
    let hasText = false;
    if (items) {
      for (const item of items) {
        if (item.type && item.type.startsWith('image/')) {
          const file = item.getAsFile();
          if (file) {
            addBrowserFile(file);
            handledImage = true;
          }
        } else if (item.type === 'text/plain') {
          hasText = true;
        }
      }
    }
    // If clipboard has no text or browser image (e.g. files copied in Windows Explorer), ask C# host!
    if (!handledImage && !hasText && hasWebViewHost) {
      postToHost({ type: 'paste_clipboard_files' });
    }
  });

  composerShell.addEventListener('dragover', (e) => {
    e.preventDefault();
    composerShell.classList.add('drag-over');
    composerDropHint.classList.remove('hidden');
  });

  composerShell.addEventListener('dragleave', (e) => {
    if (!composerShell.contains(e.relatedTarget)) {
      composerShell.classList.remove('drag-over');
      composerDropHint.classList.add('hidden');
    }
  });

  composerShell.addEventListener('drop', (e) => {
    e.preventDefault();
    composerShell.classList.remove('drag-over');
    composerDropHint.classList.add('hidden');
    const files = Array.from(e.dataTransfer?.files || []);
    if (files.length === 0) return;

    // Use WebView2 postMessageWithAdditionalObjects to resolve real full local file paths!
    if (hasWebViewHost && typeof window.chrome.webview.postMessageWithAdditionalObjects === 'function') {
      try {
        window.chrome.webview.postMessageWithAdditionalObjects({ type: 'files_dropped' }, files);
        return;
      } catch {}
    }
    for (const file of files) addBrowserFile(file);
  });

  sendStopBtn.addEventListener('click', sendCurrentPrompt);

  // Full App-Level Keyboard Shortcuts Parity with Gemini Web
  document.addEventListener('keydown', (e) => {
    if (e.key === 'Escape') {
      if (!imageLightbox.classList.contains('hidden')) {
        e.preventDefault();
        closeLightbox();
        return;
      }
      if (!modalBackdrop.classList.contains('hidden')) {
        e.preventDefault();
        closeModal();
        return;
      }
      const anyPopoverOpen = !modelPopover.classList.contains('hidden') ||
        !thinkingPopover.classList.contains('hidden') ||
        !modePopover.classList.contains('hidden') ||
        !workspacePopover.classList.contains('hidden') ||
        !attachPopover.classList.contains('hidden') ||
        !sessionMenuPopover.classList.contains('hidden') ||
        !statusPopover.classList.contains('hidden') ||
        state.slashOpen ||
        state.mentionOpen;
      if (anyPopoverOpen) {
        closeAllPopovers();
        return;
      }
      postToHost({ type: 'shortcut_escape' });
      return;
    }

    if (e.ctrlKey && !e.altKey && !e.metaKey) {
      const k = (e.key || '').toLowerCase();
      if (e.shiftKey && k === 'a') {
        e.preventDefault();
        triggerSwitchToGemini('chat');
        return;
      }
      if (e.shiftKey && k === 's') {
        e.preventDefault();
        postToHost({ type: 'capture_screen' });
        return;
      }
      if (!e.shiftKey && k === 'n') {
        e.preventDefault();
        startNewChat();
        return;
      }
      if (!e.shiftKey && k === 'k') {
        e.preventDefault();
        setSidebarCollapsed(false);
        sidebarSearchWrap.classList.remove('hidden');
        sidebarSearchInput.focus();
        sidebarSearchInput.select();
        return;
      }
    }

    if (e.altKey && e.shiftKey && !e.ctrlKey && !e.metaKey) {
      if (e.key === 'ArrowLeft') { e.preventDefault(); applyDirectionOverride('rtl'); }
      else if (e.key === 'ArrowRight') { e.preventDefault(); applyDirectionOverride('ltr'); }
      else if (e.key === 'ArrowDown') { e.preventDefault(); applyDirectionOverride('off'); }
    }
  });

  window.addEventListener('beforeunload', stopSpeech);

  // Initial responsive state for Mini-Chat widths
  if (window.innerWidth <= 720) {
    setSidebarCollapsed(true);
  }
  updateSendButton();

  const signalUiReady = () => {
    requestAnimationFrame(() => {
      requestAnimationFrame(() => {
        postToHost({ type: 'ui_ready' });
      });
    });
  };
  if (document.fonts && document.fonts.ready) {
    Promise.race([document.fonts.ready, new Promise((r) => setTimeout(r, 260))]).then(signalUiReady);
  } else {
    signalUiReady();
  }
})();
