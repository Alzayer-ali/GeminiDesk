import { AG_CONFIG } from "./config.js";

const DEFAULT_SETTINGS = {
  enabled: true,
  speed: "smooth", // 'smooth' | 'turbo' | 'minimal'
  blockedDomains: [],
  showBorder: true,
  showCursor: true,
  showBottomBar: true,
};

let ws = null;
let reconnectTimer = null;
let pingTimer = null;
let reconnectDelay = 1000;
let isConnected = false;
let lastLatencyMs = null;
let lastPingSentAt = 0;
let settings = { ...DEFAULT_SETTINGS };
let activityLog = [];
const controlledTabs = new Set();

// ============================================================================
// Settings & State Persistence (MV3 Service Worker cold-start safe)
// ============================================================================
function persistControlledTabs() {
  chrome.storage.session?.set({ agControlledTabs: Array.from(controlledTabs) }).catch(() => {});
}

async function loadSettings() {
  const stored = await chrome.storage.local.get(["agSettings", "agLog"]);
  if (stored.agSettings) {
    settings = { ...DEFAULT_SETTINGS, ...stored.agSettings };
  } else {
    await chrome.storage.local.set({ agSettings: settings });
  }
  if (Array.isArray(stored.agLog)) {
    activityLog = stored.agLog.slice(0, 20);
  }
  try {
    const sess = await chrome.storage.session?.get("agControlledTabs");
    if (Array.isArray(sess?.agControlledTabs)) {
      for (const tid of sess.agControlledTabs) {
        if (typeof tid === "number") controlledTabs.add(tid);
      }
    }
  } catch {}
  updateBadge();
}

const settingsReady = loadSettings();

async function saveSettings(patch) {
  settings = { ...settings, ...patch };
  await chrome.storage.local.set({ agSettings: settings });
  updateBadge();
  // Broadcast updated settings to controlled tabs
  for (const tabId of controlledTabs) {
    chrome.tabs.sendMessage(tabId, { type: "AG_SETTINGS_UPDATE", settings }).catch(() => {});
  }
}

function logActivity(action, detail = "") {
  const entry = {
    time: new Date().toLocaleTimeString([], { hour: "2-digit", minute: "2-digit", second: "2-digit" }),
    action,
    detail: String(detail).slice(0, 90),
  };
  activityLog.unshift(entry);
  if (activityLog.length > 20) activityLog.length = 20;
  chrome.storage.local.set({ agLog: activityLog }).catch(() => {});
}

function updateBadge() {
  if (!settings.enabled) {
    chrome.action.setBadgeText({ text: "OFF" });
    chrome.action.setBadgeBackgroundColor({ color: "#ef4444" });
  } else {
    chrome.action.setBadgeText({ text: "" });
  }
}

// ============================================================================
// WebSocket Bridge to Local Antigravity MCP Server
// ============================================================================
let isConnecting = false;

async function connect() {
  if (isConnecting) return;
  if (ws && (ws.readyState === WebSocket.OPEN || ws.readyState === WebSocket.CONNECTING)) {
    return;
  }

  isConnecting = true;
  try {
    // Silent HTTP health probe before opening WebSocket so Chrome never logs
    // a noisy WebSocket ERR_CONNECTION_REFUSED error when Antigravity is closed
    const healthUrl = AG_CONFIG.WS_URL.replace(/^ws/, "http") + "/health";
    const res = await fetch(healthUrl, { cache: "no-store" });
    if (!res.ok && res.status !== 426) {
      isConnecting = false;
      scheduleReconnect();
      return;
    }
  } catch {
    isConnecting = false;
    scheduleReconnect();
    return;
  }

  const url = `${AG_CONFIG.WS_URL}/?token=${encodeURIComponent(AG_CONFIG.TOKEN)}&role=extension`;
  try {
    ws = new WebSocket(url);
  } catch {
    isConnecting = false;
    scheduleReconnect();
    return;
  }

  ws.onopen = () => {
    isConnecting = false;
    isConnected = true;
    reconnectDelay = 1000;
    updateBadge();
    startPing();
  };

  ws.onmessage = async (event) => {
    let msg;
    try {
      msg = JSON.parse(event.data);
    } catch {
      return;
    }

    if (msg.type === "pong") {
      if (lastPingSentAt) {
        lastLatencyMs = Math.max(1, Date.now() - lastPingSentAt);
      }
      return;
    }

    if (msg.type === "command" && msg.id) {
      try {
        const result = await handleCommand(msg.action, msg.params || {});
        safeSend({ type: "response", id: msg.id, ok: true, result });
      } catch (err) {
        safeSend({
          type: "response",
          id: msg.id,
          ok: false,
          error: err?.message || String(err),
        });
      }
    }
  };

  ws.onclose = () => {
    isConnecting = false;
    isConnected = false;
    lastLatencyMs = null;
    stopPing();
    updateBadge();
    scheduleReconnect();
  };

  ws.onerror = () => {
    isConnecting = false;
    // onclose will handle reconnect
  };
}

function safeSend(obj) {
  if (ws && ws.readyState === WebSocket.OPEN) {
    ws.send(JSON.stringify(obj));
  }
}

function startPing() {
  stopPing();
  pingTimer = setInterval(() => {
    if (ws && ws.readyState === WebSocket.OPEN) {
      lastPingSentAt = Date.now();
      safeSend({ type: "ping", ts: lastPingSentAt });
    }
  }, 20000);
}

function stopPing() {
  if (pingTimer) {
    clearInterval(pingTimer);
    pingTimer = null;
  }
}

function scheduleReconnect() {
  if (reconnectTimer) return;
  reconnectTimer = setTimeout(() => {
    reconnectTimer = null;
    connect();
  }, reconnectDelay);
  reconnectDelay = Math.min(reconnectDelay * 1.5, 5000);
}

// Keep MV3 service worker alive & auto-reconnecting
chrome.alarms.create("ag-keepalive", { periodInMinutes: 1 });
chrome.alarms.onAlarm.addListener((alarm) => {
  if (alarm.name === "ag-keepalive") {
    connect();
  }
});

// ============================================================================
// Domain Safety Check & Tab Helpers
// ============================================================================
function isDomainBlocked(urlStr) {
  if (!urlStr) return false;
  try {
    const hostname = new URL(urlStr).hostname.toLowerCase();
    return (settings.blockedDomains || []).some((d) => {
      const clean = d.trim().toLowerCase().replace(/^https?:\/\//, "").replace(/\/.*$/, "");
      if (!clean) return false;
      return hostname === clean || hostname.endsWith("." + clean);
    });
  } catch {
    return false;
  }
}

async function resolveTab(tabId) {
  if (typeof tabId === "number") {
    const tab = await chrome.tabs.get(tabId);
    if (!tab) throw new Error(`Tab ${tabId} not found`);
    return tab;
  }
  const [activeTab] = await chrome.tabs.query({ active: true, lastFocusedWindow: true });
  if (!activeTab) {
    const [anyTab] = await chrome.tabs.query({ active: true });
    if (!anyTab) throw new Error("No active tab found in Chrome");
    return anyTab;
  }
  return activeTab;
}

function normalizeNavigationUrl(rawUrl) {
  const trimmed = String(rawUrl || "").trim();
  if (!trimmed) throw new Error("Missing URL");
  if (/^(javascript|data|vbscript|file|chrome|chrome-extension|edge|about|devtools|view-source):/i.test(trimmed)) {
    throw new Error(`Navigation to restricted URL scheme is not allowed: ${trimmed}`);
  }
  if (/^https?:\/\//i.test(trimmed)) return trimmed;
  if (/^(localhost|127\.0\.0\.1)(:\d+)?(\/|$)/i.test(trimmed)) {
    return `http://${trimmed}`;
  }
  return `https://${trimmed}`;
}

function assertTabAllowed(tab) {
  if (!tab.url) return;
  const lower = tab.url.toLowerCase();
  const restrictedPrefixes = [
    "chrome://",
    "chrome-extension://",
    "edge://",
    "about:",
    "devtools://",
    "view-source:",
    "https://chromewebstore.google.com",
    "https://chrome.google.com/webstore",
  ];
  if (restrictedPrefixes.some((p) => lower.startsWith(p))) {
    throw new Error(`Cannot automate restricted browser page: ${tab.url}`);
  }
  if (isDomainBlocked(tab.url)) {
    throw new Error(`Access blocked by user's Blocklist for: ${new URL(tab.url).hostname}`);
  }
}

async function ensureContentScript(tabId) {
  try {
    const ping = await chrome.tabs.sendMessage(tabId, { type: "AG_PING" });
    if (ping?.ok) return;
  } catch {
    // Not injected yet (e.g. tab existed before extension load)
  }
  await chrome.scripting.executeScript({
    target: { tabId },
    files: ["content.js"],
  });
}

function prepareTabNavigation(tabId, { expectLoading = true, timeoutMs = 20000 } = {}) {
  let done = false;
  let sawLoading = false;
  let resolveFn;
  let timer = null;
  let spaFallbackTimer = null;

  const finish = () => {
    if (done) return;
    done = true;
    chrome.tabs.onUpdated.removeListener(listener);
    if (timer) clearTimeout(timer);
    if (spaFallbackTimer) clearTimeout(spaFallbackTimer);
    resolveFn();
  };

  const listener = (updatedTabId, info) => {
    if (updatedTabId !== tabId) return;
    if (info.status === "loading") {
      sawLoading = true;
      if (spaFallbackTimer) {
        clearTimeout(spaFallbackTimer);
        spaFallbackTimer = null;
      }
    } else if (info.status === "complete") {
      setTimeout(finish, 180);
    }
  };

  const promise = new Promise((resolve) => {
    resolveFn = resolve;
  });

  chrome.tabs.onUpdated.addListener(listener);
  timer = setTimeout(finish, timeoutMs);

  return {
    wait: () => {
      if (expectLoading) {
        // If Chrome never transitions to 'loading' within 650ms (e.g. same-document hash/SPA navigation),
        // check tab status and settle gracefully instead of hanging until timeoutMs.
        spaFallbackTimer = setTimeout(() => {
          if (done || sawLoading) return;
          chrome.tabs
            .get(tabId)
            .then((t) => {
              if (!done && !sawLoading && t && t.status === "complete") {
                finish();
              }
            })
            .catch(finish);
        }, 650);
      } else {
        chrome.tabs
          .get(tabId)
          .then((t) => {
            if (!done && t && t.status === "complete" && t.url && t.url !== "about:blank") {
              setTimeout(finish, 150);
            }
          })
          .catch(finish);
      }
      return promise;
    },
    cancel: finish,
  };
}

async function sendToContent(tab, action, params) {
  assertTabAllowed(tab);
  await ensureContentScript(tab.id);
  controlledTabs.add(tab.id);
  persistControlledTabs();
  return await chrome.tabs.sendMessage(tab.id, {
    type: "AG_COMMAND",
    action,
    params,
    settings,
  });
}

// ============================================================================
// Command Dispatcher (18 Tools)
// ============================================================================
async function handleCommand(action, params) {
  await settingsReady;
  if (!settings.enabled && action !== "stop_control") {
    throw new Error(
      "Antigravity Browser is currently PAUSED by the user. Click 'Resume' in the Antigravity Browser extension popup to allow control."
    );
  }

  switch (action) {
    case "list_tabs": {
      const tabs = await chrome.tabs.query({});
      logActivity("list_tabs", `${tabs.length} tabs`);
      return tabs.map((t) => ({
        tabId: t.id,
        windowId: t.windowId,
        active: t.active,
        title: t.title || "",
        url: t.url || "",
        blocked: isDomainBlocked(t.url),
      }));
    }

    case "open_tab": {
      const url = normalizeNavigationUrl(params.url);
      if (isDomainBlocked(url)) {
        throw new Error(`Navigation blocked by user's Blocklist: ${url}`);
      }
      const tab = await chrome.tabs.create({ url, active: params.active !== false });
      const nav = prepareTabNavigation(tab.id, { expectLoading: false });
      await nav.wait();
      const updated = await chrome.tabs.get(tab.id);
      logActivity("open_tab", updated.url || url);
      return { tabId: updated.id, title: updated.title, url: updated.url };
    }

    case "switch_tab": {
      const tab = await chrome.tabs.update(params.tabId, { active: true });
      await chrome.windows.update(tab.windowId, { focused: true });
      logActivity("switch_tab", tab.title || `Tab ${tab.id}`);
      return { tabId: tab.id, title: tab.title, url: tab.url };
    }

    case "close_tab": {
      controlledTabs.delete(params.tabId);
      persistControlledTabs();
      await chrome.tabs.remove(params.tabId);
      logActivity("close_tab", `Tab ${params.tabId}`);
      return { closed: params.tabId };
    }

    case "navigate": {
      const tab = await resolveTab(params.tabId);
      const navAction = params.action || "goto";
      const nav = prepareTabNavigation(tab.id, { expectLoading: true });
      try {
        if (navAction === "goto") {
          if (!params.url) throw new Error("Missing 'url' for navigate goto");
          const url = normalizeNavigationUrl(params.url);
          if (isDomainBlocked(url)) {
            throw new Error(`Navigation blocked by user's Blocklist: ${url}`);
          }
          await chrome.tabs.update(tab.id, { url });
          logActivity("navigate", url);
        } else if (navAction === "back") {
          await chrome.tabs.goBack(tab.id);
          logActivity("navigate", "Back");
        } else if (navAction === "forward") {
          await chrome.tabs.goForward(tab.id);
          logActivity("navigate", "Forward");
        } else if (navAction === "reload") {
          await chrome.tabs.reload(tab.id);
          logActivity("navigate", "Reload");
        }
      } catch (err) {
        nav.cancel();
        throw err;
      }
      await nav.wait();
      const updated = await chrome.tabs.get(tab.id);
      return { tabId: updated.id, title: updated.title, url: updated.url };
    }

    case "screenshot": {
      const tab = await resolveTab(params.tabId);
      assertTabAllowed(tab);
      if (!tab.active) {
        await chrome.tabs.update(tab.id, { active: true });
        await chrome.windows.update(tab.windowId, { focused: true });
        await new Promise((r) => setTimeout(r, 120));
      }
      const shouldHideOverlay = params.hideOverlay !== false;
      if (shouldHideOverlay) {
        await chrome.tabs
          .sendMessage(tab.id, { type: "AG_TEMP_HIDE_OVERLAY", hidden: true })
          .catch(() => {});
        await new Promise((r) => setTimeout(r, 60));
      }
      let dataUrl;
      try {
        const quality = Math.min(100, Math.max(20, Number(params.quality || 75)));
        dataUrl = await chrome.tabs.captureVisibleTab(tab.windowId, {
          format: "jpeg",
          quality,
        });
      } finally {
        if (shouldHideOverlay) {
          chrome.tabs
            .sendMessage(tab.id, { type: "AG_TEMP_HIDE_OVERLAY", hidden: false })
            .catch(() => {});
        }
      }
      const base64 = dataUrl.replace(/^data:image\/\w+;base64,/, "");
      logActivity("screenshot", tab.title || tab.url);
      return { mimeType: "image/jpeg", data: base64 };
    }

    case "execute_js": {
      const tab = await resolveTab(params.tabId);
      assertTabAllowed(tab);
      const code = String(params.code || "");
      logActivity("execute_js", code.slice(0, 60));

      // Prefer chrome.userScripts.execute (Chrome 135+) which bypasses page CSP unsafe-eval
      let userScriptsApi = null;
      try {
        if (chrome.userScripts && typeof chrome.userScripts.execute === "function") {
          userScriptsApi = chrome.userScripts;
        }
      } catch {
        userScriptsApi = null;
      }

      if (userScriptsApi) {
        try {
          const wrapped = `(async () => {
            try {
              const __agVal = await (async () => {\n${code}\n})();
              return { __agOk: true, value: __agVal === undefined ? null : __agVal };
            } catch (e) {
              return { __agOk: false, error: e && e.message ? e.message : String(e) };
            }
          })();`;
          const results = await userScriptsApi.execute({
            target: { tabId: tab.id },
            world: "MAIN",
            js: [{ code: wrapped }],
          });
          const frameRes = results?.[0];
          if (frameRes?.error) {
            throw new Error(frameRes.error);
          }
          const payload = frameRes?.result;
          if (payload && payload.__agOk === false) {
            throw new Error(payload.error || "JavaScript execution error");
          }
          return { result: payload ? payload.value : null };
        } catch (userScriptErr) {
          // If userScripts API isn't toggled on in chrome://extensions, fall back to scripting.executeScript
          const msg = String(userScriptErr?.message || userScriptErr);
          const isApiUnavailable =
            /userScripts|allow user scripts|developer mode|not available/i.test(msg);
          if (!isApiUnavailable) {
            throw userScriptErr;
          }
        }
      }

      // Fallback: chrome.scripting.executeScript with AsyncFunction in MAIN world
      const results = await chrome.scripting.executeScript({
        target: { tabId: tab.id },
        world: "MAIN",
        func: async (codeStr) => {
          try {
            const AsyncFunction = Object.getPrototypeOf(async function () {}).constructor;
            const fn = new AsyncFunction(codeStr);
            const val = await fn();
            return { __agOk: true, value: val === undefined ? null : val };
          } catch (e) {
            const name = e && e.name ? e.name : "Error";
            const msg = e && e.message ? e.message : String(e);
            return { __agOk: false, name, error: msg };
          }
        },
        args: [code],
      });
      const payload = results?.[0]?.result;
      if (payload && payload.__agOk === false) {
        if (payload.name === "EvalError" || /unsafe-eval|Content Security Policy/i.test(payload.error || "")) {
          throw new Error(
            `Blocked by page Content Security Policy (unsafe-eval). To run execute_js on strict-CSP sites, enable "Allow User Scripts" for Antigravity Browser in chrome://extensions (Details).`
          );
        }
        throw new Error(payload.error || "JavaScript execution error");
      }
      return { result: payload ? payload.value : null };
    }

    case "stop_control": {
      if (typeof params.tabId === "number") {
        controlledTabs.delete(params.tabId);
        persistControlledTabs();
        await chrome.tabs.sendMessage(params.tabId, { type: "AG_STOP_CONTROL" }).catch(() => {});
      } else {
        for (const tid of [...controlledTabs]) {
          await chrome.tabs.sendMessage(tid, { type: "AG_STOP_CONTROL" }).catch(() => {});
        }
        controlledTabs.clear();
        persistControlledTabs();
      }
      logActivity("stop_control", "Overlay dismissed");
      return { ok: true };
    }

    default: {
      // Content script actions: read_page, click, type, press_key, scroll, select_option, hover, wait, batch
      const tab = await resolveTab(params.tabId);
      const detail =
        params.status ||
        (action === "upload_file" && Array.isArray(params.files)
          ? params.files.map((f) => f.name).join(", ")
          : null) ||
        params.ref ||
        params.text ||
        params.key ||
        (action === "batch" ? `${params.steps?.length || 0} steps` : tab.title);
      logActivity(action, detail);
      const res = await sendToContent(tab, action, params);
      if (res && res.error) throw new Error(res.error);
      return res;
    }
  }
}

// ============================================================================
// Internal Messages (Popup & Content Script Stop Button)
// ============================================================================
chrome.runtime.onMessage.addListener((msg, sender, sendResponse) => {
  if (msg.type === "AG_GET_STATE") {
    settingsReady.then(() => {
      sendResponse({
        connected: isConnected,
        latencyMs: lastLatencyMs,
        settings,
        activityLog,
        controlledCount: controlledTabs.size,
        version: AG_CONFIG.VERSION,
      });
    });
    return true;
  }

  if (msg.type === "AG_UPDATE_SETTINGS") {
    settingsReady
      .then(() => saveSettings(msg.patch || {}))
      .then(() => sendResponse({ ok: true, settings }));
    return true;
  }

  if (msg.type === "AG_CLEAR_LOG") {
    settingsReady.then(() => {
      activityLog = [];
      chrome.storage.local.set({ agLog: [] });
      sendResponse({ ok: true });
    });
    return true;
  }

  if (msg.type === "AG_RECONNECT") {
    if (ws) {
      try { ws.close(); } catch {}
    }
    reconnectDelay = 500;
    connect();
    sendResponse({ ok: true });
    return true;
  }

  if (msg.type === "USER_STOP_CONTROL") {
    // Triggered by the red Stop button on the floating bottom bar
    settingsReady
      .then(() => saveSettings({ enabled: false }))
      .then(async () => {
        const tabsToStop = new Set(controlledTabs);
        if (sender?.tab?.id) tabsToStop.add(sender.tab.id);
        for (const tid of tabsToStop) {
          await chrome.tabs.sendMessage(tid, { type: "AG_STOP_CONTROL" }).catch(() => {});
        }
        controlledTabs.clear();
        persistControlledTabs();
        logActivity("USER_STOP", "Control stopped by user");
        sendResponse({ ok: true });
      });
    return true;
  }
});

chrome.tabs.onRemoved.addListener((tabId) => {
  if (controlledTabs.delete(tabId)) {
    persistControlledTabs();
  }
});

// Boot
settingsReady.then(() => connect());
