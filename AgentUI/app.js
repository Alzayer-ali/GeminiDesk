(() => {
  'use strict';

  const hasWebViewHost = !!(window.chrome && window.chrome.webview);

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
    isStreaming: false,
    isLoadingSession: false,
    sessions: [],
    searchQuery: '',
    commands: [],
    slashOpen: false,
    slashMatches: [],
    slashActiveIndex: 0,
    slashTokenStart: -1,
    slashTokenEnd: -1,
    models: [],
    thoughtLevels: [],
    modes: [],
    currentModel: '',
    currentThoughtLevel: '',
    currentMode: 'default',
    tierName: 'Pro',
    attachments: [],
    activeTurn: null,
    replayUserEl: null
  };

  // =========================================================================
  // DOM REFERENCES
  // =========================================================================

  const appShell = document.getElementById('app');
  const mainCanvas = document.getElementById('mainCanvas');
  const brandHomeBtn = document.getElementById('brandHomeBtn');
  const searchToggleBtn = document.getElementById('searchToggleBtn');
  const sidebarSearchWrap = document.getElementById('sidebarSearchWrap');
  const sidebarSearchInput = document.getElementById('sidebarSearchInput');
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
  const engineStatusDot = document.getElementById('engineStatusDot');
  const engineStatusText = document.getElementById('engineStatusText');
  const tierBadge = document.getElementById('tierBadge');
  const stopEngineBtn = document.getElementById('stopEngineBtn');
  const chatTitleText = document.getElementById('chatTitleText');
  const contextUsagePill = document.getElementById('contextUsagePill');
  const messagesScroll = document.getElementById('messagesScroll');
  const messagesContainer = document.getElementById('messagesContainer');
  const composerShell = document.getElementById('composerShell');
  const composerDropHint = document.getElementById('composerDropHint');
  const attachmentsRow = document.getElementById('attachmentsRow');
  const promptInput = document.getElementById('promptInput');
  const attachBtn = document.getElementById('attachBtn');
  const fileInputFallback = document.getElementById('fileInputFallback');
  const modePickerBtn = document.getElementById('modePickerBtn');
  const modePickerLabel = document.getElementById('modePickerLabel');
  const modePopover = document.getElementById('modePopover');
  const modelPickerBtn = document.getElementById('modelPickerBtn');
  const modelPickerLabel = document.getElementById('modelPickerLabel');
  const modelPopover = document.getElementById('modelPopover');
  const modelOptionsList = document.getElementById('modelOptionsList');
  const thinkingRowBtn = document.getElementById('thinkingRowBtn');
  const thinkingCurrentSub = document.getElementById('thinkingCurrentSub');
  const thinkingPopover = document.getElementById('thinkingPopover');
  const slashPopover = document.getElementById('slashPopover');
  const slashList = document.getElementById('slashList');
  const slashCountBadge = document.getElementById('slashCountBadge');
  const sendStopBtn = document.getElementById('sendStopBtn');
  const sendIcon = document.getElementById('sendIcon');
  const stopIcon = document.getElementById('stopIcon');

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

  function friendlyModeLabel(id, name) {
    if (id === 'default') return 'Ask';
    if (id === 'accept-edits') return 'Accept Edits';
    if (id === 'auto') return 'Auto';
    if (id === 'plan') return 'Plan';
    return name || id || 'Ask';
  }

  function shortWorkspaceName(path) {
    if (!path) return 'Select folder';
    const trimmed = path.replace(/[\\/]+$/, '');
    const parts = trimmed.split(/[\\/]/);
    if (parts.length <= 2) return trimmed;
    return `…\\${parts[parts.length - 1]}`;
  }

  // --- LaTeX Math Pretty Renderer ---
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
    let start = idx + 1;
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
    let s = String(tex || '').trim();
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
    const stash = (html) => {
      const key = `\uE000${placeholders.length}\uE001`;
      placeholders.push(html);
      return key;
    };

    let s = String(raw || '');
    s = s.replace(/`([^`\n]+)`/g, (_, code) => stash(`<code class="inline-code">${escapeHtml(code)}</code>`));
    s = s.replace(/\\\((.+?)\\\)/g, (_, tex) => stash(`<span class="math-inline" dir="ltr">${renderLatexToHtml(tex)}</span>`));
    s = s.replace(/(^|[^\\$])\$(?!\s)([^\n$]+?)(?<!\s)\$(?!\$)/g, (_, pre, tex) =>
      `${pre}${stash(`<span class="math-inline" dir="ltr">${renderLatexToHtml(tex)}</span>`)}`);

    s = escapeHtml(s);
    s = s.replace(/\[([^\]]+)\]\((https?:\/\/[^\s)]+)\)/g, (_, label, url) =>
      `<a href="${url}" target="_blank" rel="noopener noreferrer">${label}</a>`);
    s = s.replace(/\*\*\*(.+?)\*\*\*/g, '<strong><em>$1</em></strong>');
    s = s.replace(/\*\*(.+?)\*\*/g, '<strong>$1</strong>');
    s = s.replace(/__(.+?)__/g, '<strong>$1</strong>');
    s = s.replace(/(^|[\s(])\*([^*\n]+)\*(?=[\s).,!?:;]|$)/g, '$1<em>$2</em>');
    s = s.replace(/~~(.+?)~~/g, '<del>$1</del>');
    s = s.replace(/\uE000(\d+)\uE001/g, (_, idx) => placeholders[Number(idx)] || '');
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

    let work = text.replace(/```([a-zA-Z0-9_+#.-]*)\n([\s\S]*?)```/g, (_, lang, code) => {
      const safeLang = escapeHtml(lang || 'code');
      const trimmed = code.replace(/\n$/, '');
      return stashBlock(
        `<div class="code-block-wrap" dir="ltr">` +
          `<div class="code-block-header"><span>${safeLang}</span>` +
          `<button type="button" class="code-copy-btn" data-copy-code="1">Copy</button></div>` +
          `<pre><code>${escapeHtml(trimmed)}</code></pre>` +
        `</div>`
      );
    });

    const openFenceIdx = work.indexOf('```');
    if (openFenceIdx !== -1) {
      const rest = work.slice(openFenceIdx + 3);
      const nl = rest.indexOf('\n');
      const lang = nl === -1 ? '' : rest.slice(0, nl).trim();
      const code = nl === -1 ? '' : rest.slice(nl + 1);
      work = work.slice(0, openFenceIdx) + stashBlock(
        `<div class="code-block-wrap" dir="ltr">` +
          `<div class="code-block-header"><span>${escapeHtml(lang || 'code')}</span>` +
          `<button type="button" class="code-copy-btn" data-copy-code="1">Copy</button></div>` +
          `<pre><code>${escapeHtml(code)}</code></pre>` +
        `</div>`
      );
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

      const hMatch = trimmed.match(/^(#{1,4})\s+(.+)$/);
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
          items.push(lines[i].replace(/^\s*[-*+]\s+/, ''));
          i++;
        }
        const dir = isRtlText(items[0]) ? 'rtl' : 'ltr';
        htmlParts.push(`<ul dir="${dir}">${items.map((it) => `<li dir="${isRtlText(it) ? 'rtl' : dir}">${renderInlineMarkdown(it)}</li>`).join('')}</ul>`);
        continue;
      }

      if (/^\d+\.\s+/.test(trimmed)) {
        const items = [];
        while (i < lines.length && /^\s*\d+\.\s+/.test(lines[i])) {
          items.push(lines[i].replace(/^\s*\d+\.\s+/, ''));
          i++;
        }
        const dir = isRtlText(items[0]) ? 'rtl' : 'ltr';
        htmlParts.push(`<ol dir="${dir}">${items.map((it) => `<li dir="${isRtlText(it) ? 'rtl' : dir}">${renderInlineMarkdown(it)}</li>`).join('')}</ol>`);
        continue;
      }

      const pLines = [];
      while (
        i < lines.length &&
        lines[i].trim() &&
        !/^@@BLOCK_\d+@@$/.test(lines[i].trim()) &&
        !/^(#{1,4})\s+/.test(lines[i].trim()) &&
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
    } else if (align === 'right-side') {
      left = a.right + 10;
      top = a.top - 4;
      if (left + p.width > vw - margin) left = a.left - p.width - 10;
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
    closeSlashPopover();
    modelPickerBtn.classList.remove('open');
  }

  // =========================================================================
  // SLASH COMMANDS & SKILLS AUTOCOMPLETE (/)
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

    // Match a slash token at the start of input or immediately after whitespace
    const match = beforeCaret.match(/(^|\s)\/([a-zA-Z0-9_-]*)$/);
    if (!match) {
      closeSlashPopover();
      return;
    }

    const query = (match[2] || '').toLowerCase();
    const tokenStart = caret - match[2].length - 1; // index of '/'
    const tokenEnd = caret;

    const prefixMatches = [];
    const nameMatches = [];
    const descMatches = [];

    for (const cmd of state.commands) {
      const name = String(cmd.name || '');
      const nameLower = name.toLowerCase();
      const descLower = String(cmd.description || '').toLowerCase();
      if (!query || nameLower.startsWith(query)) {
        prefixMatches.push(cmd);
      } else if (nameLower.includes(query)) {
        nameMatches.push(cmd);
      } else if (descLower.includes(query)) {
        descMatches.push(cmd);
      }
    }

    const combined = [...prefixMatches, ...nameMatches, ...descMatches];
    if (combined.length === 0) {
      closeSlashPopover();
      return;
    }

    state.slashMatches = combined;
    state.slashTokenStart = tokenStart;
    state.slashTokenEnd = tokenEnd;
    state.slashActiveIndex = Math.min(state.slashActiveIndex, combined.length - 1);
    if (state.slashActiveIndex < 0) state.slashActiveIndex = 0;
    state.slashOpen = true;

    renderSlashPopover();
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
        // Prevent textarea blur before insertion
        e.preventDefault();
        applySlashSelection(cmd);
      });
      slashList.appendChild(btn);
    });

    // Anchor cleanly above the composer pill (left-aligned with the composer)
    slashPopover.classList.remove('hidden');
    const cRect = composerShell.getBoundingClientRect();
    const pRect = slashPopover.getBoundingClientRect();
    const margin = 10;
    let left = cRect.left + 8;
    let top = cRect.top - pRect.height - 10;
    if (top < margin) top = cRect.bottom + 10;
    left = Math.max(margin, Math.min(left, window.innerWidth - pRect.width - margin));
    top = Math.max(margin, Math.min(top, window.innerHeight - pRect.height - margin));
    slashPopover.style.left = `${Math.round(left)}px`;
    slashPopover.style.top = `${Math.round(top)}px`;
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

  // =========================================================================
  // UI STATE HELPERS
  // =========================================================================

  function setEmptyState(isEmpty) {
    mainCanvas.classList.toggle('empty-state', isEmpty);
    newChatBtn.classList.toggle('is-active', isEmpty);
    if (isEmpty) {
      chatTitleText.classList.add('hidden');
      contextUsagePill.classList.add('hidden');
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

  function scrollToBottom(force = false) {
    const nearBottom = messagesScroll.scrollHeight - messagesScroll.scrollTop - messagesScroll.clientHeight < 140;
    if (force || nearBottom) {
      messagesScroll.scrollTop = messagesScroll.scrollHeight;
    }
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
    engineStatusDot.classList.remove('connected', 'error', 'stopped');
    if (errorMessage) {
      engineStatusDot.classList.add('error');
      engineStatusText.textContent = statusText || 'Error';
      engineStatusText.title = errorMessage;
    } else if (isRunning) {
      engineStatusDot.classList.add('connected');
      engineStatusText.textContent = 'Connected';
      engineStatusText.title = 'AGY ACP engine is running';
    } else if (statusText === 'Stopped') {
      engineStatusDot.classList.add('stopped');
      engineStatusText.textContent = 'Stopped';
      engineStatusText.title = 'Stopped to save RAM';
    } else {
      engineStatusText.textContent = statusText || 'Starting...';
    }
  }

  function renderSessionsList() {
    const q = state.searchQuery.trim().toLowerCase();
    const filtered = q
      ? state.sessions.filter((s) => (s.title || '').toLowerCase().includes(q))
      : state.sessions;

    if (!filtered || filtered.length === 0) {
      sessionsList.innerHTML = `<div class="sessions-empty">${q ? 'No matching chats' : 'No saved chats'}</div>`;
      return;
    }

    sessionsList.innerHTML = '';
    for (const s of filtered) {
      const btn = document.createElement('button');
      btn.type = 'button';
      btn.className = `session-item${s.sessionId === state.sessionId ? ' active' : ''}`;
      const title = s.title || 'Untitled session';
      btn.dir = isRtlText(title) ? 'rtl' : 'ltr';
      btn.textContent = title;
      btn.title = s.cwd ? `${title}\n${s.cwd}` : title;
      btn.addEventListener('click', () => {
        if (s.sessionId === state.sessionId) return;
        loadExistingSession(s.sessionId, s.cwd || state.workspaceDir, title);
      });
      sessionsList.appendChild(btn);
    }
  }

  function applyConfigOptions(configOptions) {
    if (!Array.isArray(configOptions)) return;
    for (const opt of configOptions) {
      if (opt.id === 'model') {
        state.models = Array.isArray(opt.options) ? opt.options : [];
        if (opt.currentValue) state.currentModel = opt.currentValue;
      } else if (opt.id === 'thought_level') {
        state.thoughtLevels = Array.isArray(opt.options) ? opt.options : [];
        if (opt.currentValue) state.currentThoughtLevel = opt.currentValue;
      } else if (opt.id === 'mode') {
        state.modes = Array.isArray(opt.options) ? opt.options : [];
        if (opt.currentValue) state.currentMode = opt.currentValue;
      }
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
          `<span class="popover-item-sub">${escapeHtml(shortModelLabel(m.name, m.value))}</span>` +
        `</div>` +
        `<span class="popover-check">${isSelected ? '✓' : ''}</span>`;
      btn.addEventListener('click', () => {
        selectConfigOption('model', m.value);
        closeAllPopovers();
      });
      modelOptionsList.appendChild(btn);
    }

    const activeThought = state.thoughtLevels.find((t) => t.value === state.currentThoughtLevel);
    const thoughtName = activeThought ? activeThought.name : (state.currentThoughtLevel || 'High');
    thinkingCurrentSub.textContent = thoughtName;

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
      const thumb = att.previewUrl ? `<img src="${att.previewUrl}" alt="" />` : '';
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
  // CONVERSATION TURN RENDERING
  // =========================================================================

  function appendUserMessage(text, attachments = []) {
    setEmptyState(false);
    const row = document.createElement('div');
    row.className = 'msg-row-user';

    if (attachments && attachments.length > 0) {
      const attWrap = document.createElement('div');
      attWrap.className = 'user-attachments';
      for (const a of attachments) {
        const b = document.createElement('span');
        b.className = 'user-attach-badge';
        b.textContent = `📎 ${a.fileName}`;
        attWrap.appendChild(b);
      }
      row.appendChild(attWrap);
    }

    const bubble = document.createElement('div');
    bubble.className = 'user-bubble';
    bubble.dir = isRtlText(text) ? 'rtl' : 'ltr';
    bubble.textContent = text;
    row.appendChild(bubble);

    messagesContainer.appendChild(row);
    scrollToBottom(true);
    return bubble;
  }

  function createAssistantTurn(streaming = true) {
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
        `<span>Thinking</span>` +
        `<svg class="thinking-chevron" width="13" height="13" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><polyline points="6 9 12 15 18 9"></polyline></svg>` +
      `</button>` +
      `<div class="thinking-content"></div>`;
    thinkingBox.querySelector('.thinking-toggle').addEventListener('click', () => {
      thinkingBox.classList.toggle('open');
    });
    row.appendChild(thinkingBox);

    const toolsStack = document.createElement('div');
    toolsStack.className = 'tools-stack hidden';
    row.appendChild(toolsStack);

    const markdownEl = document.createElement('div');
    markdownEl.className = 'assistant-markdown';
    row.appendChild(markdownEl);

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
    actionsEl.appendChild(copyBtn);
    row.appendChild(actionsEl);

    messagesContainer.appendChild(row);

    const turn = {
      el: row,
      headerSpark: header.querySelector('.gemini-spark-icon'),
      statusLabel: header.querySelector('.turn-status-label'),
      thinkingBox,
      thinkingContent: thinkingBox.querySelector('.thinking-content'),
      thinkingRaw: '',
      toolsStack,
      toolCards: new Map(),
      markdownEl,
      markdownRaw: '',
      actionsEl
    };

    copyBtn.addEventListener('click', async () => {
      try {
        await navigator.clipboard.writeText(turn.markdownRaw || '');
        const span = copyBtn.querySelector('span');
        span.textContent = 'Copied';
        setTimeout(() => { span.textContent = 'Copy'; }, 1400);
      } catch {}
    });

    state.activeTurn = turn;
    scrollToBottom(true);
    return turn;
  }

  function ensureActiveTurn() {
    if (!state.activeTurn) createAssistantTurn(state.isStreaming);
    return state.activeTurn;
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
        rawOutput: null
      };
      turn.toolCards.set(id, cardObj);
    }

    if (update.name) cardObj.nameEl.textContent = update.name;
    if (!cardObj.nameEl.textContent) cardObj.nameEl.textContent = update.kind || 'tool';
    if (update.title) cardObj.titleEl.textContent = update.title;

    const status = (update.status || '').toLowerCase();
    cardObj.statusEl.classList.remove('running', 'completed', 'failed');
    if (status === 'completed' || status === 'done' || status === 'success') {
      cardObj.statusEl.classList.add('completed');
      cardObj.statusEl.textContent = 'Done ✓';
    } else if (status === 'failed' || status === 'error' || status === 'cancelled') {
      cardObj.statusEl.classList.add('failed');
      cardObj.statusEl.textContent = status === 'cancelled' ? 'Cancelled' : 'Failed';
    } else {
      cardObj.statusEl.classList.add('running');
      cardObj.statusEl.textContent = 'Running...';
    }

    if (update.rawInput !== undefined) cardObj.rawInput = update.rawInput;
    else if (update.args !== undefined) cardObj.rawInput = update.args;
    if (update.rawOutput !== undefined) cardObj.rawOutput = update.rawOutput;
    else if (update.content !== undefined) cardObj.rawOutput = update.content;

    let bodyHtml = '';
    const inText = formatToolPayload(cardObj.rawInput);
    const outText = formatToolPayload(cardObj.rawOutput);
    if (inText) bodyHtml += `<div class="tool-detail-label">Input</div><pre class="tool-detail-pre">${escapeHtml(inText.slice(0, 6000))}</pre>`;
    if (outText) bodyHtml += `<div class="tool-detail-label">Output</div><pre class="tool-detail-pre">${escapeHtml(outText.slice(0, 8000))}</pre>`;
    cardObj.bodyEl.innerHTML = bodyHtml || '<div class="tool-detail-label">No details</div>';

    scrollToBottom();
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

  function finishActiveTurn(errorMessage = null) {
    state.isStreaming = false;
    updateSendButton();

    if (state.activeTurn) {
      state.activeTurn.headerSpark.classList.remove('pulsing');
      state.activeTurn.statusLabel.textContent = errorMessage ? 'Error' : 'Agent';

      if (errorMessage) {
        const errEl = document.createElement('div');
        errEl.className = 'error-banner';
        errEl.textContent = errorMessage;
        state.activeTurn.el.appendChild(errEl);
      }

      if (state.activeTurn.markdownRaw.trim()) {
        state.activeTurn.actionsEl.classList.remove('hidden');
      }
      state.activeTurn = null;
    }
    scrollToBottom();
  }

  // =========================================================================
  // ACTIONS TO HOST
  // =========================================================================

  function sendCurrentPrompt() {
    if (state.isStreaming) {
      postToHost({ type: 'cancel_turn' });
      return;
    }

    const text = promptInput.value.trim();
    const attachments = state.attachments.slice();
    if (!text && attachments.length === 0) return;

    closeAllPopovers();
    promptInput.value = '';
    autoResizeTextarea();
    state.attachments = [];
    renderAttachments();

    appendUserMessage(text || 'Attached files', attachments);
    state.isStreaming = true;
    createAssistantTurn(true);
    updateSendButton();

    postToHost({
      type: 'send_prompt',
      text,
      attachments: attachments.map((a) => ({
        fileName: a.fileName,
        mimeType: a.mimeType,
        base64Data: a.base64Data,
        sourcePath: a.sourcePath
      }))
    });
  }

  function startNewChat() {
    closeAllPopovers();
    if (state.isStreaming) postToHost({ type: 'cancel_turn' });
    state.isStreaming = false;
    state.activeTurn = null;
    state.replayUserEl = null;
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
    if (state.isStreaming) postToHost({ type: 'cancel_turn' });
    state.isStreaming = false;
    state.isLoadingSession = true;
    state.activeTurn = null;
    state.replayUserEl = null;
    state.sessionId = sessionId;
    messagesContainer.innerHTML = '';
    chatTitleText.textContent = title || '';
    chatTitleText.classList.toggle('hidden', !title);
    setEmptyState(false);
    renderSessionsList();
    updateSendButton();
    postToHost({ type: 'load_session', sessionId, cwd });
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
        workspaceLabel.textContent = shortWorkspaceName(state.workspaceDir);
        workspaceBtn.title = `Working folder: ${state.workspaceDir}\nClick to change`;
        break;

      case 'sessions_list':
        state.sessions = Array.isArray(msg.sessions) ? msg.sessions : [];
        renderSessionsList();
        break;

      case 'session_ready': {
        state.isLoadingSession = false;
        state.replayUserEl = null;
        if (state.activeTurn && !state.isStreaming) finishActiveTurn();
        state.sessionId = msg.sessionId || state.sessionId;
        if (msg.workspaceDir) {
          state.workspaceDir = msg.workspaceDir;
          workspaceLabel.textContent = shortWorkspaceName(state.workspaceDir);
          workspaceBtn.title = `Working folder: ${state.workspaceDir}\nClick to change`;
        }
        if (msg.tierName) {
          state.tierName = msg.tierName;
          tierBadge.textContent = msg.tierName.replace(/^Google AI\s+/i, '');
        }
        applyConfigOptions(msg.configOptions);
        renderSessionsList();
        if (messagesContainer.children.length === 0) setEmptyState(true);
        break;
      }

      case 'session_update': {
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
            chatTitleText.textContent = u.title;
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
            contextUsagePill.textContent = `${formatCompactNumber(u.used)} / ${formatCompactNumber(u.size)}`;
            if (!mainCanvas.classList.contains('empty-state')) {
              contextUsagePill.classList.remove('hidden');
            }
          }
          return;
        }

        if (kind === 'user_message_chunk') {
          if (state.activeTurn) finishActiveTurn();
          const chunk = u.content?.text || '';
          if (!chunk) return;
          if (!state.replayUserEl) state.replayUserEl = appendUserMessage(chunk, []);
          else {
            state.replayUserEl.textContent += chunk;
            state.replayUserEl.dir = isRtlText(state.replayUserEl.textContent) ? 'rtl' : 'ltr';
          }
          return;
        }

        if (kind === 'agent_thought_chunk') {
          state.replayUserEl = null;
          const chunk = u.content?.text || '';
          if (!chunk) return;
          const turn = ensureActiveTurn();
          turn.thinkingBox.classList.remove('hidden');
          turn.thinkingRaw += chunk;
          turn.thinkingContent.textContent = turn.thinkingRaw;
          turn.thinkingContent.dir = isRtlText(turn.thinkingRaw) ? 'rtl' : 'ltr';
          turn.statusLabel.textContent = state.isStreaming ? 'Thinking...' : 'Agent';
          scrollToBottom();
          return;
        }

        if (kind === 'tool_call' || kind === 'tool_call_update') {
          state.replayUserEl = null;
          const turn = ensureActiveTurn();
          upsertToolCard(turn, u);
          if (state.isStreaming) {
            turn.statusLabel.textContent = u.title ? `Running: ${u.title}` : 'Running tool...';
          }
          return;
        }

        if (kind === 'agent_message_chunk') {
          state.replayUserEl = null;
          const chunk = u.content?.text || '';
          if (!chunk) return;
          const turn = ensureActiveTurn();
          turn.markdownRaw += chunk;
          turn.markdownEl.innerHTML = renderMarkdown(turn.markdownRaw);
          if (state.isStreaming) turn.statusLabel.textContent = 'Responding...';
          scrollToBottom();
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

  brandHomeBtn.addEventListener('click', () => triggerSwitchToGemini('chat'));
  if (modeSwitchGeminiBtn) {
    modeSwitchGeminiBtn.addEventListener('click', () => triggerSwitchToGemini('chat'));
  }
  if (modeSwitchAgentBtn) {
    modeSwitchAgentBtn.addEventListener('click', () => setModeSwitchUi('agent', true));
  }

  searchToggleBtn.addEventListener('click', () => {
    const open = sidebarSearchWrap.classList.toggle('hidden');
    if (!open) {
      sidebarSearchInput.focus();
    } else {
      sidebarSearchInput.value = '';
      state.searchQuery = '';
      renderSessionsList();
    }
  });

  sidebarSearchInput.addEventListener('input', () => {
    state.searchQuery = sidebarSearchInput.value;
    renderSessionsList();
  });

  sidebarToggleBtn.addEventListener('click', () => appShell.classList.add('sidebar-collapsed'));
  sidebarExpandBtn.addEventListener('click', () => appShell.classList.remove('sidebar-collapsed'));
  newChatBtn.addEventListener('click', startNewChat);
  refreshSessionsBtn.addEventListener('click', () => postToHost({ type: 'list_sessions' }));
  workspaceBtn.addEventListener('click', () => postToHost({ type: 'pick_workspace' }));
  stopEngineBtn.addEventListener('click', () => postToHost({ type: 'stop_engine' }));

  attachBtn.addEventListener('click', () => {
    if (hasWebViewHost) postToHost({ type: 'pick_files' });
    else fileInputFallback.click();
  });

  fileInputFallback.addEventListener('change', () => {
    for (const f of fileInputFallback.files || []) addBrowserFile(f);
    fileInputFallback.value = '';
  });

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

  document.addEventListener('click', (e) => {
    if (
      !e.target.closest('.glass-popover') &&
      !e.target.closest('#modelPickerBtn') &&
      !e.target.closest('#modePickerBtn') &&
      !e.target.closest('#promptInput')
    ) {
      closeAllPopovers();
    }
  });

  window.addEventListener('resize', () => closeAllPopovers());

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
  });

  promptInput.addEventListener('click', () => {
    if (state.slashOpen) updateSlashAutocomplete();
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
        closeSlashPopover();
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
    if (!items) return;
    for (const item of items) {
      if (item.type && item.type.startsWith('image/')) {
        const file = item.getAsFile();
        if (file) addBrowserFile(file);
      }
    }
  });

  composerShell.addEventListener('dragover', (e) => {
    e.preventDefault();
    composerShell.classList.add('drag-over');
    composerDropHint.classList.remove('hidden');
  });

  composerShell.addEventListener('dragleave', () => {
    composerShell.classList.remove('drag-over');
    composerDropHint.classList.add('hidden');
  });

  composerShell.addEventListener('drop', (e) => {
    e.preventDefault();
    composerShell.classList.remove('drag-over');
    composerDropHint.classList.add('hidden');
    for (const file of e.dataTransfer?.files || []) addBrowserFile(file);
  });

  sendStopBtn.addEventListener('click', sendCurrentPrompt);

  document.addEventListener('keydown', (e) => {
    if (e.key === 'Escape') closeAllPopovers();
    if (e.altKey && e.shiftKey && !e.ctrlKey && !e.metaKey) {
      if (e.key === 'ArrowLeft') { e.preventDefault(); applyDirectionOverride('rtl'); }
      else if (e.key === 'ArrowRight') { e.preventDefault(); applyDirectionOverride('ltr'); }
      else if (e.key === 'ArrowDown') { e.preventDefault(); applyDirectionOverride('off'); }
    }
  });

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
