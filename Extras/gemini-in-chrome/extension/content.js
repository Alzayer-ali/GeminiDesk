(() => {
  if (window.__AG_BROWSER_INJECTED__) return;
  window.__AG_BROWSER_INJECTED__ = true;

  // Abort epoch: incremented whenever the user hits Stop or AG_STOP_CONTROL arrives
  let stopEpoch = 0;

  function assertNotStopped(epoch) {
    if (typeof epoch === "number" && epoch !== stopEpoch) {
      throw new Error("Stopped by user");
    }
  }

  async function sleepInterruptible(ms, epoch) {
    const end = Date.now() + ms;
    while (Date.now() < end) {
      assertNotStopped(epoch);
      const remaining = end - Date.now();
      await new Promise((r) => setTimeout(r, Math.min(80, Math.max(10, remaining))));
    }
    assertNotStopped(epoch);
  }

  // ==========================================================================
  // Visual Control Layer (Isolated Shadow DOM — Claude-in-Chrome Grade UI)
  // ==========================================================================
  class AntigravityVisualUI {
    constructor() {
      this.host = null;
      this.shadow = null;
      this.borderEl = null;
      this.cursorEl = null;
      this.barEl = null;
      this.statusEl = null;
      this.highlightEl = null;
      this.rippleLayer = null;
      this.active = false;
      this.idleTimer = null;
      this.cursorX = Math.round(window.innerWidth * 0.5);
      this.cursorY = Math.round(window.innerHeight * 0.82);
      this.settings = {
        speed: "smooth",
        showBorder: true,
        showCursor: true,
        showBottomBar: true,
      };
    }

    updateSettings(newSettings) {
      if (!newSettings) return;
      this.settings = { ...this.settings, ...newSettings };
      if (this.borderEl) {
        this.borderEl.style.display = this.settings.showBorder ? "block" : "none";
      }
      if (this.cursorEl) {
        this.cursorEl.style.display = this.settings.showCursor ? "flex" : "none";
      }
      if (this.barEl) {
        this.barEl.style.display = this.settings.showBottomBar ? "flex" : "none";
      }
    }

    ensureMounted() {
      if (this.host && document.documentElement.contains(this.host)) return;

      this.host = document.createElement("div");
      this.host.id = "antigravity-browser-ui-host";
      this.host.style.cssText =
        "all:initial;position:fixed;inset:0;z-index:2147483647;pointer-events:none;display:block;";

      this.shadow = this.host.attachShadow({ mode: "open" });
      this.shadow.innerHTML = `
        <style>
          :host {
            all: initial;
            position: fixed;
            inset: 0;
            z-index: 2147483647;
            pointer-events: none;
            font-family: -apple-system, BlinkMacSystemFont, "Segoe UI", Inter, Roboto, sans-serif;
          }

          /* 1. Animated Viewport Edge Glow Aura */
          .ag-border {
            position: fixed;
            inset: 0;
            pointer-events: none;
            opacity: 0;
            transition: opacity 0.35s cubic-bezier(0.16, 1, 0.3, 1);
            box-shadow:
              inset 0 0 0 2.5px rgba(99, 102, 241, 0.78),
              inset 0 0 22px 2px rgba(99, 102, 241, 0.32),
              inset 0 0 48px 4px rgba(56, 189, 248, 0.14);
            animation: ag-aura-breathe 3.2s ease-in-out infinite;
          }
          .ag-border.visible {
            opacity: 1;
          }
          .ag-border.pulse {
            box-shadow:
              inset 0 0 0 3px rgba(129, 140, 248, 0.95),
              inset 0 0 32px 4px rgba(99, 102, 241, 0.48),
              inset 0 0 64px 6px rgba(56, 189, 248, 0.24);
          }
          @keyframes ag-aura-breathe {
            0%, 100% { filter: hue-rotate(0deg) brightness(1); }
            50% { filter: hue-rotate(14deg) brightness(1.12); }
          }

          /* 2. Target Element Highlight Ring */
          .ag-highlight {
            position: fixed;
            pointer-events: none;
            border-radius: 8px;
            border: 2px solid rgba(129, 140, 248, 0.9);
            background: rgba(99, 102, 241, 0.12);
            box-shadow: 0 0 0 4px rgba(99, 102, 241, 0.16), 0 0 18px rgba(56, 189, 248, 0.28);
            opacity: 0;
            transition: opacity 0.22s ease, transform 0.22s cubic-bezier(0.16, 1, 0.3, 1);
            transform: scale(0.96);
          }
          .ag-highlight.visible {
            opacity: 1;
            transform: scale(1);
          }

          /* 3. Smooth Virtual Cursor */
          .ag-cursor {
            position: fixed;
            left: 0;
            top: 0;
            pointer-events: none;
            display: flex;
            align-items: flex-start;
            gap: 4px;
            opacity: 0;
            will-change: transform, opacity;
            transition: opacity 0.25s ease;
            filter: drop-shadow(0 4px 10px rgba(15, 23, 42, 0.42));
          }
          .ag-cursor.visible {
            opacity: 1;
          }
          .ag-cursor-svg {
            width: 24px;
            height: 24px;
            transform-origin: 2px 2px;
            transition: transform 0.12s cubic-bezier(0.22, 1, 0.36, 1);
          }
          .ag-cursor.clicking .ag-cursor-svg {
            transform: scale(0.82);
          }
          .ag-cursor-tag {
            margin-top: 14px;
            margin-left: -4px;
            padding: 2px 8px;
            border-radius: 999px;
            background: linear-gradient(135deg, #4f46e5, #0ea5e9);
            color: #ffffff;
            font-size: 10.5px;
            font-weight: 600;
            letter-spacing: 0.02em;
            line-height: 1.4;
            white-space: nowrap;
            box-shadow: 0 3px 10px rgba(79, 70, 229, 0.45);
            border: 1px solid rgba(255, 255, 255, 0.28);
          }

          /* 4. Click Ripple Layer */
          .ag-ripple-layer {
            position: fixed;
            inset: 0;
            pointer-events: none;
          }
          .ag-ripple {
            position: fixed;
            width: 16px;
            height: 16px;
            margin-left: -8px;
            margin-top: -8px;
            border-radius: 50%;
            border: 2.5px solid #818cf8;
            background: rgba(99, 102, 241, 0.28);
            box-shadow: 0 0 14px rgba(56, 189, 248, 0.55);
            animation: ag-ripple-expand 0.52s cubic-bezier(0.16, 1, 0.3, 1) forwards;
          }
          .ag-ripple.outer {
            border-color: rgba(56, 189, 248, 0.85);
            background: transparent;
            animation-delay: 0.06s;
            animation-duration: 0.62s;
          }
          @keyframes ag-ripple-expand {
            0% { transform: scale(0.4); opacity: 1; }
            100% { transform: scale(3.4); opacity: 0; }
          }

          /* 5. Floating Glassmorphic Bottom Control Pill */
          .ag-bar-wrap {
            position: fixed;
            left: 50%;
            bottom: 20px;
            transform: translateX(-50%) translateY(28px);
            opacity: 0;
            pointer-events: none;
            transition: transform 0.38s cubic-bezier(0.16, 1, 0.3, 1), opacity 0.28s ease;
          }
          .ag-bar-wrap.visible {
            transform: translateX(-50%) translateY(0);
            opacity: 1;
            pointer-events: auto;
          }
          .ag-bar {
            display: flex;
            align-items: center;
            gap: 12px;
            padding: 8px 10px 8px 14px;
            border-radius: 999px;
            background: rgba(15, 18, 30, 0.86);
            backdrop-filter: blur(18px) saturate(160%);
            -webkit-backdrop-filter: blur(18px) saturate(160%);
            border: 1px solid rgba(129, 140, 248, 0.38);
            box-shadow:
              0 12px 36px rgba(0, 0, 0, 0.42),
              0 0 24px rgba(99, 102, 241, 0.24),
              inset 0 1px 0 rgba(255, 255, 255, 0.12);
            color: #f8fafc;
            max-width: min(90vw, 540px);
          }
          .ag-logo-wrap {
            position: relative;
            width: 24px;
            height: 24px;
            flex-shrink: 0;
            border-radius: 7px;
            overflow: hidden;
            display: flex;
            align-items: center;
            justify-content: center;
            box-shadow: 0 0 12px rgba(59, 130, 246, 0.55);
            animation: ag-logo-pulse 2.2s ease-in-out infinite;
          }
          .ag-logo-img {
            width: 24px;
            height: 24px;
            display: block;
            object-fit: contain;
          }
          @keyframes ag-logo-pulse {
            0%, 100% { box-shadow: 0 0 10px rgba(59, 130, 246, 0.45); transform: scale(1); }
            50% { box-shadow: 0 0 16px rgba(99, 102, 241, 0.78); transform: scale(1.04); }
          }
          .ag-text-group {
            display: flex;
            flex-direction: column;
            min-width: 0;
            margin-right: 4px;
          }
          .ag-title {
            font-size: 12px;
            font-weight: 600;
            color: #e2e8f0;
            letter-spacing: 0.01em;
            line-height: 1.25;
            white-space: nowrap;
          }
          .ag-status {
            font-size: 11px;
            color: #94a3b8;
            line-height: 1.25;
            white-space: nowrap;
            overflow: hidden;
            text-overflow: ellipsis;
            max-width: 300px;
          }
          .ag-stop-btn {
            appearance: none;
            border: 1px solid rgba(248, 113, 113, 0.35);
            background: rgba(239, 68, 68, 0.16);
            color: #fca5a5;
            font-family: inherit;
            font-size: 11.5px;
            font-weight: 600;
            padding: 6px 12px;
            border-radius: 999px;
            cursor: pointer;
            display: flex;
            align-items: center;
            gap: 6px;
            transition: background 0.16s ease, color 0.16s ease, transform 0.12s ease, border-color 0.16s ease;
            flex-shrink: 0;
          }
          .ag-stop-btn:hover {
            background: rgba(239, 68, 68, 0.9);
            color: #ffffff;
            border-color: rgba(248, 113, 113, 0.95);
            transform: scale(1.03);
          }
          .ag-stop-btn:active {
            transform: scale(0.97);
          }
          .ag-stop-square {
            width: 8px;
            height: 8px;
            border-radius: 2px;
            background: currentColor;
          }
        </style>

        <div class="ag-border" id="ag-border"></div>
        <div class="ag-highlight" id="ag-highlight"></div>
        <div class="ag-ripple-layer" id="ag-ripple-layer"></div>
        <div class="ag-cursor" id="ag-cursor">
          <svg class="ag-cursor-svg" viewBox="0 0 24 24" fill="none" xmlns="http://www.w3.org/2000/svg">
            <defs>
              <linearGradient id="agCurGrad" x1="2" y1="2" x2="20" y2="20" gradientUnits="userSpaceOnUse">
                <stop offset="0%" stop-color="#818cf8"/>
                <stop offset="100%" stop-color="#0ea5e9"/>
              </linearGradient>
            </defs>
            <path d="M4 2.5L20.5 11.2L12.6 13.4L9.2 21L4 2.5Z" fill="url(#agCurGrad)" stroke="#ffffff" stroke-width="1.8" stroke-linejoin="round"/>
          </svg>
          <span class="ag-cursor-tag">Antigravity</span>
        </div>
        <div class="ag-bar-wrap" id="ag-bar-wrap">
          <div class="ag-bar">
            <div class="ag-logo-wrap">
              <img class="ag-logo-img" src="${chrome.runtime.getURL("icons/icon48.png")}" alt="Antigravity" />
            </div>
            <div class="ag-text-group">
              <span class="ag-title">Antigravity is controlling this tab</span>
              <span class="ag-status" id="ag-status">Ready</span>
            </div>
            <button class="ag-stop-btn" id="ag-stop-btn" title="Stop Antigravity control immediately">
              <span class="ag-stop-square"></span>
              Stop
            </button>
          </div>
        </div>
      `;

      document.documentElement.appendChild(this.host);
      this.borderEl = this.shadow.getElementById("ag-border");
      this.highlightEl = this.shadow.getElementById("ag-highlight");
      this.rippleLayer = this.shadow.getElementById("ag-ripple-layer");
      this.cursorEl = this.shadow.getElementById("ag-cursor");
      this.barEl = this.shadow.getElementById("ag-bar-wrap");
      this.statusEl = this.shadow.getElementById("ag-status");

      const stopBtn = this.shadow.getElementById("ag-stop-btn");
      stopBtn.addEventListener("click", (e) => {
        e.preventDefault();
        e.stopPropagation();
        stopEpoch++;
        this.hide();
        chrome.runtime.sendMessage({ type: "USER_STOP_CONTROL" }).catch(() => {});
      });

      this.cursorEl.style.transform = `translate3d(${this.cursorX}px, ${this.cursorY}px, 0)`;
      this.updateSettings(this.settings);
    }

    show(statusText = "Working...") {
      this.ensureMounted();
      this.active = true;
      if (this.statusEl && statusText) {
        this.statusEl.textContent = statusText;
      }
      if (this.settings.showBorder) this.borderEl.classList.add("visible");
      if (this.settings.showBottomBar) this.barEl.classList.add("visible");
      this._pulseBorder();
      this._resetIdleTimer();
    }

    _pulseBorder() {
      if (!this.borderEl || !this.settings.showBorder) return;
      this.borderEl.classList.add("pulse");
      setTimeout(() => this.borderEl?.classList.remove("pulse"), 260);
    }

    _resetIdleTimer() {
      if (this.idleTimer) clearTimeout(this.idleTimer);
      this.idleTimer = setTimeout(() => this.hide(), 18000);
    }

    setTempHidden(hidden) {
      if (!this.host) return;
      this.host.style.visibility = hidden ? "hidden" : "";
    }

    hide() {
      this.active = false;
      if (this.idleTimer) {
        clearTimeout(this.idleTimer);
        this.idleTimer = null;
      }
      if (this.borderEl) this.borderEl.classList.remove("visible", "pulse");
      if (this.barEl) this.barEl.classList.remove("visible");
      if (this.cursorEl) this.cursorEl.classList.remove("visible", "clicking");
      if (this.highlightEl) this.highlightEl.classList.remove("visible");
    }

    getMoveDuration() {
      if (this.settings.speed === "minimal") return 20;
      if (this.settings.speed === "turbo") return 95;
      return 230; // 'smooth' — silky & snappy
    }

    async moveCursorTo(targetX, targetY, epoch) {
      assertNotStopped(epoch);
      this.ensureMounted();
      if (!this.settings.showCursor || this.settings.speed === "minimal") {
        this.cursorX = targetX;
        this.cursorY = targetY;
        return;
      }

      this.cursorEl.classList.add("visible");
      const startX = this.cursorX;
      const startY = this.cursorY;
      const dx = targetX - startX;
      const dy = targetY - startY;
      const dist = Math.hypot(dx, dy);

      if (dist < 4) {
        this.cursorEl.style.transform = `translate3d(${targetX}px, ${targetY}px, 0)`;
        return;
      }

      // Natural curved arc control point
      const midX = (startX + targetX) / 2;
      const midY = (startY + targetY) / 2;
      const curveOffset = Math.min(55, dist * 0.14) * (dx >= 0 ? -1 : 1);
      const ctrlX = midX + (-dy / dist) * curveOffset;
      const ctrlY = midY + (dx / dist) * curveOffset;

      const baseDuration = this.getMoveDuration();
      const duration = Math.min(baseDuration + dist * 0.12, baseDuration * 1.55);
      const startTime = performance.now();

      await new Promise((resolve) => {
        const step = (now) => {
          if (typeof epoch === "number" && epoch !== stopEpoch) {
            resolve();
            return;
          }
          const rawT = Math.min(1, (now - startTime) / duration);
          // Smooth cubic ease-out
          const t = 1 - Math.pow(1 - rawT, 3);
          const inv = 1 - t;
          const x = inv * inv * startX + 2 * inv * t * ctrlX + t * t * targetX;
          const y = inv * inv * startY + 2 * inv * t * ctrlY + t * t * targetY;
          this.cursorEl.style.transform = `translate3d(${x.toFixed(1)}px, ${y.toFixed(1)}px, 0)`;
          if (rawT < 1) {
            requestAnimationFrame(step);
          } else {
            this.cursorX = targetX;
            this.cursorY = targetY;
            resolve();
          }
        };
        requestAnimationFrame(step);
      });
      assertNotStopped(epoch);
    }

    highlightElement(el, durationMs = 550) {
      if (!el || !this.highlightEl || this.settings.speed === "minimal") return;
      const rect = el.getBoundingClientRect();
      if (rect.width === 0 || rect.height === 0) return;
      const pad = 3;
      this.highlightEl.style.left = `${rect.left - pad}px`;
      this.highlightEl.style.top = `${rect.top - pad}px`;
      this.highlightEl.style.width = `${rect.width + pad * 2}px`;
      this.highlightEl.style.height = `${rect.height + pad * 2}px`;
      this.highlightEl.classList.add("visible");
      setTimeout(() => this.highlightEl?.classList.remove("visible"), durationMs);
    }

    async animateClick(x, y) {
      if (!this.settings.showCursor || this.settings.speed === "minimal") return;
      this.cursorEl.classList.add("clicking");
      const r1 = document.createElement("div");
      r1.className = "ag-ripple";
      r1.style.left = `${x}px`;
      r1.style.top = `${y}px`;
      const r2 = document.createElement("div");
      r2.className = "ag-ripple outer";
      r2.style.left = `${x}px`;
      r2.style.top = `${y}px`;
      this.rippleLayer.appendChild(r1);
      this.rippleLayer.appendChild(r2);
      setTimeout(() => {
        r1.remove();
        r2.remove();
      }, 650);
      await new Promise((r) => setTimeout(r, this.settings.speed === "turbo" ? 55 : 110));
      this.cursorEl.classList.remove("clicking");
    }
  }

  const ui = new AntigravityVisualUI();

  // ==========================================================================
  // Compact DOM Reader & Element Reference Registry
  // ==========================================================================
  let refMap = new Map();

  const INTERACTIVE_SELECTOR = [
    "a[href]",
    "button",
    "input:not([type='hidden'])",
    "textarea",
    "select",
    "summary",
    "[role='button']",
    "[role='link']",
    "[role='tab']",
    "[role='menuitem']",
    "[role='option']",
    "[role='checkbox']",
    "[role='radio']",
    "[role='switch']",
    "[role='combobox']",
    "[role='textbox']",
    "[role='searchbox']",
    "[contenteditable='true']",
    "[contenteditable='']",
    "[onclick]",
  ].join(",");

  function isElementVisible(el, includeOffscreen = false) {
    if (!el || !el.isConnected) return false;
    const style = window.getComputedStyle(el);
    if (style.display === "none" || style.visibility === "hidden" || parseFloat(style.opacity) === 0) {
      return false;
    }
    const rect = el.getBoundingClientRect();
    if (rect.width < 2 || rect.height < 2) return false;
    if (!includeOffscreen) {
      const margin = 120;
      if (
        rect.bottom < -margin ||
        rect.top > window.innerHeight + margin ||
        rect.right < -margin ||
        rect.left > window.innerWidth + margin
      ) {
        return false;
      }
    }
    return true;
  }

  function cleanText(str, maxLen = 80) {
    if (!str) return "";
    const cleaned = String(str).replace(/\s+/g, " ").trim();
    return cleaned.length > maxLen ? cleaned.slice(0, maxLen - 1) + "…" : cleaned;
  }

  // Deep DOM helpers (pierces open Shadow DOM roots while skipping our own overlay host)
  function querySelectorAllDeep(selector, root = document, maxResults = Infinity) {
    const results = [];
    const seen = new Set();

    function walk(node) {
      if (!node || results.length >= maxResults) return;
      try {
        const matched = node.querySelectorAll(selector);
        for (const el of matched) {
          if (el.id === "antigravity-browser-ui-host" || el.closest?.("#antigravity-browser-ui-host")) {
            continue;
          }
          if (!seen.has(el)) {
            seen.add(el);
            results.push(el);
            if (results.length >= maxResults) return;
          }
        }
      } catch {}

      // Recurse into any open shadow roots
      try {
        const all = node.querySelectorAll("*");
        for (const el of all) {
          if (results.length >= maxResults) return;
          if (el.id === "antigravity-browser-ui-host") continue;
          if (el.shadowRoot) {
            walk(el.shadowRoot);
          }
        }
      } catch {}
    }

    walk(root);
    return results;
  }

  function querySelectorDeep(selector, root = document) {
    const found = querySelectorAllDeep(selector, root, 1);
    return found[0] || null;
  }

  function getAccessibleLabel(el) {
    const aria = el.getAttribute("aria-label");
    if (aria) return cleanText(aria);

    const rootNode = el.getRootNode?.() || document;
    const labelledBy = el.getAttribute("aria-labelledby");
    if (labelledBy) {
      const text = labelledBy
        .split(/\s+/)
        .map((id) => rootNode.getElementById?.(id)?.innerText || document.getElementById(id)?.innerText || "")
        .join(" ");
      if (text.trim()) return cleanText(text);
    }

    if (el.id) {
      const escaped = CSS.escape(el.id);
      const labelEl =
        rootNode.querySelector?.(`label[for="${escaped}"]`) ||
        document.querySelector(`label[for="${escaped}"]`);
      if (labelEl?.innerText) return cleanText(labelEl.innerText);
    }

    const placeholder = el.getAttribute("placeholder");
    const title = el.getAttribute("title");
    const inner = cleanText(el.innerText || el.textContent || "");
    if (inner) return inner;
    if (placeholder) return cleanText(placeholder);
    if (title) return cleanText(title);
    if (el.getAttribute("alt")) return cleanText(el.getAttribute("alt"));
    if (el.getAttribute("name")) return cleanText(el.getAttribute("name"));
    return "";
  }

  function describeElement(el, refId) {
    const tag = el.tagName.toLowerCase();
    const role = el.getAttribute("role");
    const type = el.getAttribute("type");
    let kind = tag;
    if (tag === "input" && type) kind = `input[${type}]`;
    else if (role && tag !== "button" && tag !== "a") kind = `${tag}[${role}]`;

    const label = getAccessibleLabel(el);
    const parts = [`[${refId}]`, kind];
    if (label) parts.push(`"${label}"`);

    if (tag === "input" || tag === "textarea") {
      if (type === "checkbox" || type === "radio") {
        parts.push(el.checked ? "(checked)" : "(unchecked)");
      } else if (type !== "password" && el.value) {
        parts.push(`val="${cleanText(el.value, 50)}"`);
      } else if (el.placeholder && label !== cleanText(el.placeholder)) {
        parts.push(`ph="${cleanText(el.placeholder, 40)}"`);
      }
    } else if (tag === "select") {
      const selected = el.options[el.selectedIndex]?.text || "";
      if (selected) parts.push(`selected="${cleanText(selected, 40)}"`);
    } else if (tag === "a" && el.getAttribute("href")) {
      const href = el.getAttribute("href");
      if (href && !href.startsWith("javascript:")) {
        parts.push(`-> ${cleanText(href, 60)}`);
      }
    }

    if (el.disabled || el.getAttribute("aria-disabled") === "true") {
      parts.push("(disabled)");
    }

    return parts.join(" ");
  }

  function extractReadableText(maxChars = 6500) {
    const bodyText = (document.body?.innerText || "").replace(/\n{3,}/g, "\n\n").trim();
    const candidates = Array.from(document.querySelectorAll("main, [role='main'], article"));
    let bestText = "";
    for (const el of candidates) {
      if (el.closest?.("#antigravity-browser-ui-host")) continue;
      const t = (el.innerText || "").replace(/\n{3,}/g, "\n\n").trim();
      if (t.length > bestText.length) bestText = t;
    }
    const useBest = bestText.length >= 200 || (bodyText.length > 0 && bestText.length >= bodyText.length * 0.35);
    const text = useBest ? bestText : bodyText;
    return text.length > maxChars ? text.slice(0, maxChars) + "\n...[truncated]" : text;
  }

  function readPage(params = {}) {
    const mode = params.mode || "interactive";
    const filter = (params.filter || "").trim().toLowerCase();
    const includeOffscreen = Boolean(params.includeOffscreen);

    refMap = new Map();
    const lines = [];

    if (mode === "interactive" || mode === "full") {
      const candidates = querySelectorAllDeep(INTERACTIVE_SELECTOR, document);
      let idx = 0;
      const maxElements = filter ? 250 : 140;

      for (const el of candidates) {
        if (el.closest?.("#antigravity-browser-ui-host")) continue;
        if (!isElementVisible(el, includeOffscreen)) continue;

        const refId = `e${idx + 1}`;
        const desc = describeElement(el, refId);
        if (filter && !desc.toLowerCase().includes(filter)) continue;

        idx++;
        refMap.set(refId, el);
        lines.push(desc);
        if (idx >= maxElements) {
          lines.push("... (more elements below — scroll or use filter)");
          break;
        }
      }
    }

    const scrollY = Math.round(window.scrollY);
    const maxScroll = Math.max(0, document.documentElement.scrollHeight - window.innerHeight);
    const scrollPct = maxScroll > 0 ? Math.round((scrollY / maxScroll) * 100) : 100;

    const header = [
      `Page: ${document.title}`,
      `URL: ${location.href}`,
      `Viewport: ${window.innerWidth}x${window.innerHeight} | Scroll: ${scrollPct}% (${scrollY}/${maxScroll}px)`,
    ];

    let output = header.join("\n");
    if (mode === "interactive" || mode === "full") {
      output += `\n\nInteractive Elements (${refMap.size}):\n` + (lines.join("\n") || "(none visible)");
    }
    if (mode === "text" || mode === "full") {
      output += `\n\nPage Text:\n` + extractReadableText();
    }
    return output;
  }

  function getElementByRef(ref) {
    if (!ref) return null;
    const el = refMap.get(ref);
    if (!el || !el.isConnected) {
      throw new Error(`Element ref '${ref}' not found or stale. Call read_page first to refresh refs.`);
    }
    return el;
  }

  async function ensureInView(el, epoch) {
    assertNotStopped(epoch);
    const rect = el.getBoundingClientRect();
    const inView =
      rect.top >= 8 &&
      rect.bottom <= window.innerHeight - 8 &&
      rect.left >= 0 &&
      rect.right <= window.innerWidth;
    if (inView) return;

    const useSmooth = ui.settings.speed === "smooth";
    el.scrollIntoView({ behavior: useSmooth ? "smooth" : "instant", block: "center", inline: "center" });

    if (!useSmooth) {
      await new Promise((r) => requestAnimationFrame(r));
      assertNotStopped(epoch);
      return;
    }

    // Wait until the element's viewport position stabilizes (smooth scroll finished) or max 480ms
    const deadline = performance.now() + 480;
    let lastTop = rect.top;
    let lastLeft = rect.left;
    let stableFrames = 0;

    while (performance.now() < deadline) {
      await new Promise((r) => requestAnimationFrame(r));
      assertNotStopped(epoch);
      const cur = el.getBoundingClientRect();
      if (Math.abs(cur.top - lastTop) < 0.75 && Math.abs(cur.left - lastLeft) < 0.75) {
        stableFrames++;
        if (stableFrames >= 2) break;
      } else {
        stableFrames = 0;
        lastTop = cur.top;
        lastLeft = cur.left;
      }
    }
  }

  // ==========================================================================
  // Actions Implementation (with Smooth Visuals)
  // ==========================================================================
  async function performClick(params, epoch) {
    assertNotStopped(epoch);
    let el = null;
    let x = params.x;
    let y = params.y;

    if (params.ref) {
      el = getElementByRef(params.ref);
      await ensureInView(el, epoch);
      const rect = el.getBoundingClientRect();
      x = Math.round(rect.left + rect.width / 2);
      y = Math.round(rect.top + rect.height / 2);
    } else if (typeof x === "number" && typeof y === "number") {
      el = document.elementFromPoint(x, y);
    } else {
      throw new Error("click requires either 'ref' or ('x' and 'y')");
    }

    const label = params.status || (el ? `Clicking ${cleanText(getAccessibleLabel(el) || el.tagName, 32)}` : `Clicking (${x}, ${y})`);
    ui.show(label);

    await ui.moveCursorTo(x, y, epoch);
    if (el) ui.highlightElement(el, 480);
    await ui.animateClick(x, y);
    assertNotStopped(epoch);

    const target = el || document.elementFromPoint(x, y);
    if (!target) throw new Error(`No element found at (${x}, ${y})`);

    const commonOpts = {
      bubbles: true,
      cancelable: true,
      view: window,
      clientX: x,
      clientY: y,
      button: params.rightClick ? 2 : 0,
    };

    target.dispatchEvent(new PointerEvent("pointerover", commonOpts));
    target.dispatchEvent(new MouseEvent("mouseover", commonOpts));
    target.dispatchEvent(new PointerEvent("pointerdown", commonOpts));
    target.dispatchEvent(new MouseEvent("mousedown", commonOpts));

    if (typeof target.focus === "function") {
      try { target.focus({ preventScroll: true }); } catch {}
    }

    target.dispatchEvent(new PointerEvent("pointerup", commonOpts));
    target.dispatchEvent(new MouseEvent("mouseup", commonOpts));

    if (params.rightClick) {
      target.dispatchEvent(new MouseEvent("contextmenu", commonOpts));
    } else {
      if (typeof target.click === "function") {
        target.click();
      } else {
        target.dispatchEvent(new MouseEvent("click", commonOpts));
      }
      if (params.doubleClick) {
        target.dispatchEvent(new MouseEvent("dblclick", commonOpts));
      }
    }

    return { ok: true, clicked: params.ref || `${x},${y}` };
  }

  function setNativeValue(el, value) {
    const proto =
      el instanceof HTMLTextAreaElement
        ? HTMLTextAreaElement.prototype
        : el instanceof HTMLInputElement
        ? HTMLInputElement.prototype
        : null;
    const setter = proto && Object.getOwnPropertyDescriptor(proto, "value")?.set;
    if (setter) {
      setter.call(el, value);
    } else if (el.isContentEditable) {
      el.textContent = value;
    } else {
      el.value = value;
    }
  }

  async function performType(params, epoch) {
    assertNotStopped(epoch);
    const el = getElementByRef(params.ref);
    await ensureInView(el, epoch);

    const rect = el.getBoundingClientRect();
    const x = Math.round(rect.left + Math.min(rect.width / 2, 80));
    const y = Math.round(rect.top + rect.height / 2);

    const preview = cleanText(params.text || "", 26);
    ui.show(params.status || `Typing "${preview}"`);
    await ui.moveCursorTo(x, y, epoch);
    ui.highlightElement(el, 700);
    assertNotStopped(epoch);

    el.focus();
    const text = String(params.text ?? "");
    const nextValue = params.clear === false ? (el.isContentEditable ? (el.textContent || "") + text : (el.value || "") + text) : text;

    if (el.isContentEditable) {
      el.focus();
      if (params.clear !== false) {
        document.execCommand("selectAll", false, null);
        document.execCommand("delete", false, null);
      }
      document.execCommand("insertText", false, text);
    } else {
      setNativeValue(el, nextValue);
      el.dispatchEvent(new InputEvent("input", { bubbles: true, inputType: "insertText", data: text }));
      el.dispatchEvent(new Event("change", { bubbles: true }));
    }

    if (params.pressEnter) {
      const keyRes = await performPressKey({ key: "Enter" }, el, epoch);
      // Only trigger native HTML form submission if the Enter keydown was NOT already handled (preventDefault)
      // and the input is still connected (didn't already submit/unmount)
      if (!keyRes.defaultPrevented && el.isConnected && !el.isContentEditable && el.tagName !== "TEXTAREA") {
        const form = el.closest("form");
        if (form) {
          if (typeof form.requestSubmit === "function") {
            try {
              form.requestSubmit();
            } catch {
              const submitBtn = form.querySelector("button[type='submit'], input[type='submit']");
              if (submitBtn) submitBtn.click();
            }
          } else {
            const submitBtn = form.querySelector("button[type='submit'], input[type='submit']");
            if (submitBtn) submitBtn.click();
          }
        }
      }
    }

    return { ok: true, ref: params.ref, typedLength: text.length };
  }

  const SPECIAL_KEY_MAP = {
    enter: { key: "Enter", code: "Enter", keyCode: 13, printable: true },
    escape: { key: "Escape", code: "Escape", keyCode: 27 },
    esc: { key: "Escape", code: "Escape", keyCode: 27 },
    tab: { key: "Tab", code: "Tab", keyCode: 9 },
    backspace: { key: "Backspace", code: "Backspace", keyCode: 8 },
    delete: { key: "Delete", code: "Delete", keyCode: 46 },
    space: { key: " ", code: "Space", keyCode: 32, printable: true },
    " ": { key: " ", code: "Space", keyCode: 32, printable: true },
    arrowup: { key: "ArrowUp", code: "ArrowUp", keyCode: 38 },
    arrowdown: { key: "ArrowDown", code: "ArrowDown", keyCode: 40 },
    arrowleft: { key: "ArrowLeft", code: "ArrowLeft", keyCode: 37 },
    arrowright: { key: "ArrowRight", code: "ArrowRight", keyCode: 39 },
    home: { key: "Home", code: "Home", keyCode: 36 },
    end: { key: "End", code: "End", keyCode: 35 },
    pageup: { key: "PageUp", code: "PageUp", keyCode: 33 },
    pagedown: { key: "PageDown", code: "PageDown", keyCode: 34 },
  };

  const PUNCT_CODE_MAP = {
    "-": ["Minus", 189],
    "=": ["Equal", 187],
    "[": ["BracketLeft", 219],
    "]": ["BracketRight", 221],
    "\\": ["Backslash", 220],
    ";": ["Semicolon", 186],
    "'": ["Quote", 222],
    ",": ["Comma", 188],
    ".": ["Period", 190],
    "/": ["Slash", 191],
    "`": ["Backquote", 192],
  };

  function resolveKeySpec(raw) {
    const lower = raw.toLowerCase();
    if (SPECIAL_KEY_MAP[lower]) return SPECIAL_KEY_MAP[lower];
    if (raw.length === 1) {
      if (/[a-z]/i.test(raw)) {
        const up = raw.toUpperCase();
        return { key: raw, code: `Key${up}`, keyCode: up.charCodeAt(0), printable: true };
      }
      if (/[0-9]/.test(raw)) {
        return { key: raw, code: `Digit${raw}`, keyCode: raw.charCodeAt(0), printable: true };
      }
      if (PUNCT_CODE_MAP[raw]) {
        const [code, keyCode] = PUNCT_CODE_MAP[raw];
        return { key: raw, code, keyCode, printable: true };
      }
      return { key: raw, code: "", keyCode: raw.charCodeAt(0), printable: true };
    }
    return { key: raw, code: raw, keyCode: 0, printable: false };
  }

  async function performPressKey(params, explicitTarget = null, epoch) {
    assertNotStopped(epoch);
    const rawKey = String(params.key || "Enter");
    const parts = rawKey.split("+");
    const rawLeaf = parts.pop();
    const mods = {
      ctrlKey: parts.some((p) => /^(ctrl|control)$/i.test(p)),
      altKey: parts.some((p) => /^alt$/i.test(p)),
      shiftKey: parts.some((p) => /^shift$/i.test(p)),
      metaKey: parts.some((p) => /^(meta|cmd|command)$/i.test(p)),
    };

    const spec = resolveKeySpec(rawLeaf);
    const target = explicitTarget || document.activeElement || document.body;
    ui.show(`Pressing ${rawKey}`);

    const opts = {
      key: spec.key,
      code: spec.code,
      keyCode: spec.keyCode,
      which: spec.keyCode,
      bubbles: true,
      cancelable: true,
      composed: true,
      ...mods,
    };
    const kdEvent = new KeyboardEvent("keydown", opts);
    target.dispatchEvent(kdEvent);
    if (spec.printable) {
      target.dispatchEvent(new KeyboardEvent("keypress", opts));
    }
    target.dispatchEvent(new KeyboardEvent("keyup", opts));

    return { ok: true, key: rawKey, defaultPrevented: kdEvent.defaultPrevented };
  }

  async function performScroll(params, epoch) {
    assertNotStopped(epoch);
    if (params.ref) {
      const el = getElementByRef(params.ref);
      ui.show(`Scrolling to ${params.ref}`);
      await ensureInView(el, epoch);
      ui.highlightElement(el, 500);
      return { ok: true, scrolledTo: params.ref };
    }

    const dir = params.direction || "down";
    const amount = Number(params.amount || 650);
    const behavior = ui.settings.speed === "smooth" ? "smooth" : "instant";
    ui.show(`Scrolling ${dir}`);

    if (dir === "top") {
      window.scrollTo({ top: 0, behavior });
    } else if (dir === "bottom") {
      window.scrollTo({ top: document.documentElement.scrollHeight, behavior });
    } else if (dir === "up") {
      window.scrollBy({ top: -amount, behavior });
    } else {
      window.scrollBy({ top: amount, behavior });
    }

    await sleepInterruptible(behavior === "smooth" ? 260 : 40, epoch);
    return { ok: true, scrollY: Math.round(window.scrollY) };
  }

  async function performSelectOption(params, epoch) {
    assertNotStopped(epoch);
    const el = getElementByRef(params.ref);
    if (el.tagName.toLowerCase() !== "select") {
      throw new Error(`Element ${params.ref} is not a <select> dropdown`);
    }
    await ensureInView(el, epoch);
    const rect = el.getBoundingClientRect();
    ui.show(`Selecting "${params.value}"`);
    await ui.moveCursorTo(Math.round(rect.left + rect.width / 2), Math.round(rect.top + rect.height / 2), epoch);
    ui.highlightElement(el, 500);
    assertNotStopped(epoch);

    const targetVal = String(params.value);
    const match = Array.from(el.options).find(
      (opt) => opt.value === targetVal || opt.text.trim().toLowerCase() === targetVal.trim().toLowerCase()
    );
    if (!match) {
      throw new Error(`Option '${targetVal}' not found in ${params.ref}`);
    }
    el.value = match.value;
    el.dispatchEvent(new Event("input", { bubbles: true }));
    el.dispatchEvent(new Event("change", { bubbles: true }));
    return { ok: true, selected: match.text };
  }

  async function performHover(params, epoch) {
    assertNotStopped(epoch);
    const el = getElementByRef(params.ref);
    await ensureInView(el, epoch);
    const rect = el.getBoundingClientRect();
    const x = Math.round(rect.left + rect.width / 2);
    const y = Math.round(rect.top + rect.height / 2);

    ui.show(`Hovering ${cleanText(getAccessibleLabel(el) || params.ref, 30)}`);
    await ui.moveCursorTo(x, y, epoch);
    ui.highlightElement(el, 550);
    assertNotStopped(epoch);

    const opts = { bubbles: true, cancelable: true, view: window, clientX: x, clientY: y };
    el.dispatchEvent(new PointerEvent("pointerenter", opts));
    el.dispatchEvent(new PointerEvent("pointerover", opts));
    el.dispatchEvent(new MouseEvent("mouseenter", opts));
    el.dispatchEvent(new MouseEvent("mouseover", opts));
    return { ok: true, hovered: params.ref };
  }

  async function performWait(params, epoch) {
    assertNotStopped(epoch);
    if (params.text || params.selector) {
      const timeoutMs = Math.min(20000, Number(params.timeoutMs || 10000));
      const start = Date.now();
      ui.show(`Waiting for ${params.text || params.selector}`);
      while (Date.now() - start < timeoutMs) {
        assertNotStopped(epoch);
        if (params.selector && querySelectorDeep(params.selector)) {
          return { ok: true, found: params.selector };
        }
        if (params.text && (document.body?.innerText || "").includes(params.text)) {
          return { ok: true, found: params.text };
        }
        await sleepInterruptible(120, epoch);
      }
      throw new Error(`Timed out waiting for ${params.text || params.selector}`);
    }
    const ms = Math.min(15000, Math.max(50, Number(params.ms || 1000)));
    await sleepInterruptible(ms, epoch);
    return { ok: true, waitedMs: ms };
  }

  async function performUploadFile(params, epoch) {
    assertNotStopped(epoch);
    const filesData = Array.isArray(params.files) ? params.files : [];
    if (filesData.length === 0) {
      throw new Error("No files provided to upload_file");
    }

    // Build File objects & DataTransfer
    const dt = new DataTransfer();
    for (const f of filesData) {
      const binary = atob(f.base64);
      const bytes = new Uint8Array(binary.length);
      for (let i = 0; i < binary.length; i++) {
        bytes[i] = binary.charCodeAt(i);
      }
      const fileObj = new File([bytes], f.name, {
        type: f.mimeType || "application/octet-stream",
        lastModified: Date.now(),
      });
      dt.items.add(fileObj);
    }

    const fileNames = filesData.map((f) => f.name).join(", ");
    ui.show(params.status || `Uploading ${cleanText(fileNames, 34)}...`);

    // Resolve target element (ref -> selector -> auto-discover <input type="file"> including Shadow DOM)
    let targetEl = null;
    if (params.ref) {
      targetEl = getElementByRef(params.ref);
    } else if (params.selector) {
      targetEl = querySelectorDeep(params.selector);
      if (!targetEl) {
        throw new Error(`No element matched selector: ${params.selector}`);
      }
    }

    // Helper: check if an element is or wraps/links to an <input type="file">
    let fileInput = null;
    if (targetEl) {
      if (targetEl.tagName === "INPUT" && targetEl.type === "file") {
        fileInput = targetEl;
      } else if (targetEl.tagName === "LABEL" && targetEl.control?.type === "file") {
        fileInput = targetEl.control;
      } else {
        fileInput =
          querySelectorDeep("input[type='file']", targetEl) ||
          targetEl.parentElement?.querySelector?.("input[type='file']") ||
          null;
      }
    } else {
      const inputs = querySelectorAllDeep("input[type='file']").filter((el) => !el.disabled);
      if (inputs.length === 0) {
        throw new Error(
          "No <input type='file'> found on this page. Pass a 'ref' or 'selector' for a dropzone or click the attach button first."
        );
      }
      fileInput = inputs[0];
    }

    // Animate cursor to visible target (either targetEl or fileInput)
    const visualTarget = (targetEl && isElementVisible(targetEl, true) ? targetEl : null) ||
      (fileInput && isElementVisible(fileInput, true) ? fileInput : null);
    if (visualTarget) {
      await ensureInView(visualTarget, epoch);
      const rect = visualTarget.getBoundingClientRect();
      await ui.moveCursorTo(
        Math.round(rect.left + rect.width / 2),
        Math.round(rect.top + rect.height / 2),
        epoch
      );
      ui.highlightElement(visualTarget, 700);
      assertNotStopped(epoch);
    }

    if (fileInput) {
      fileInput.files = dt.files;
      fileInput.dispatchEvent(new Event("input", { bubbles: true }));
      fileInput.dispatchEvent(new Event("change", { bubbles: true }));
      return {
        ok: true,
        method: "file_input",
        uploaded: filesData.map((f) => f.name),
      };
    }

    // Otherwise dispatch Drag & Drop onto targetEl (dropzone)
    const dropOpts = { bubbles: true, cancelable: true, dataTransfer: dt };
    targetEl.dispatchEvent(new DragEvent("dragenter", dropOpts));
    targetEl.dispatchEvent(new DragEvent("dragover", dropOpts));
    targetEl.dispatchEvent(new DragEvent("drop", dropOpts));
    return {
      ok: true,
      method: "drag_and_drop",
      uploaded: filesData.map((f) => f.name),
    };
  }

  async function performBatch(params, epoch) {
    const steps = Array.isArray(params.steps) ? params.steps : [];
    const results = [];
    for (let i = 0; i < steps.length; i++) {
      assertNotStopped(epoch);
      const step = steps[i];
      const stepLabel = step.status || `Step ${i + 1}/${steps.length}: ${step.action}`;
      ui.show(stepLabel);
      let r;
      switch (step.action) {
        case "click": r = await performClick({ ...step, status: stepLabel }, epoch); break;
        case "type": r = await performType({ ...step, status: stepLabel }, epoch); break;
        case "press_key": r = await performPressKey(step, null, epoch); break;
        case "scroll": r = await performScroll(step, epoch); break;
        case "select_option": r = await performSelectOption(step, epoch); break;
        case "hover": r = await performHover(step, epoch); break;
        case "wait": r = await performWait(step, epoch); break;
        default: throw new Error(`Unsupported batch action: ${step.action}`);
      }
      results.push({ step: i + 1, action: step.action, ...r });
    }

    assertNotStopped(epoch);
    if (params.returnSnapshot !== false) {
      await sleepInterruptible(180, epoch);
      const snapshot = readPage({ mode: "interactive" });
      return `Batch completed (${results.length} steps).\n\n${snapshot}`;
    }
    return { ok: true, completed: results.length, results };
  }

  // ==========================================================================
  // Message Listener from Background Service Worker
  // ==========================================================================
  chrome.runtime.onMessage.addListener((msg, sender, sendResponse) => {
    if (msg.type === "AG_PING") {
      sendResponse({ ok: true });
      return false;
    }

    if (msg.type === "AG_SETTINGS_UPDATE") {
      ui.updateSettings(msg.settings);
      sendResponse({ ok: true });
      return false;
    }

    if (msg.type === "AG_TEMP_HIDE_OVERLAY") {
      ui.setTempHidden(Boolean(msg.hidden));
      sendResponse({ ok: true });
      return false;
    }

    if (msg.type === "AG_STOP_CONTROL") {
      stopEpoch++;
      ui.hide();
      sendResponse({ ok: true });
      return false;
    }

    if (msg.type === "AG_COMMAND") {
      if (msg.settings) ui.updateSettings(msg.settings);
      const epoch = stopEpoch;

      (async () => {
        try {
          let result;
          switch (msg.action) {
            case "read_page":
              ui.show("Reading page...");
              result = readPage(msg.params);
              break;
            case "click":
              result = await performClick(msg.params, epoch);
              break;
            case "type":
              result = await performType(msg.params, epoch);
              break;
            case "press_key":
              result = await performPressKey(msg.params, null, epoch);
              break;
            case "scroll":
              result = await performScroll(msg.params, epoch);
              break;
            case "select_option":
              result = await performSelectOption(msg.params, epoch);
              break;
            case "hover":
              result = await performHover(msg.params, epoch);
              break;
            case "wait":
              result = await performWait(msg.params, epoch);
              break;
            case "upload_file":
              result = await performUploadFile(msg.params, epoch);
              break;
            case "batch":
              result = await performBatch(msg.params, epoch);
              break;
            default:
              throw new Error(`Unknown content command: ${msg.action}`);
          }
          sendResponse(result);
        } catch (err) {
          sendResponse({ error: err?.message || String(err) });
        }
      })();
      return true; // keep channel open for async response
    }
  });
})();
