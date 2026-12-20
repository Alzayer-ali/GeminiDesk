const connDot = document.getElementById("connDot");
const connText = document.getElementById("connText");
const reconnectBtn = document.getElementById("reconnectBtn");
const enabledToggle = document.getElementById("enabledToggle");
const masterSub = document.getElementById("masterSub");
const speedGroup = document.getElementById("speedGroup");
const showBorder = document.getElementById("showBorder");
const showCursor = document.getElementById("showCursor");
const showBottomBar = document.getElementById("showBottomBar");
const domainInput = document.getElementById("domainInput");
const addDomainBtn = document.getElementById("addDomainBtn");
const domainChips = document.getElementById("domainChips");
const logList = document.getElementById("logList");
const clearLogBtn = document.getElementById("clearLogBtn");

let currentSettings = null;

function render(state) {
  if (!state) return;
  currentSettings = state.settings;

  // Connection status
  if (state.connected) {
    connDot.classList.add("online");
    connText.textContent = state.latencyMs
      ? `Connected to Antigravity (${state.latencyMs}ms)`
      : "Connected to Antigravity";
  } else {
    connDot.classList.remove("online");
    connText.textContent = "Waiting for Antigravity MCP...";
  }

  // Master toggle
  enabledToggle.checked = Boolean(currentSettings.enabled);
  masterSub.textContent = currentSettings.enabled
    ? "Antigravity can automate all tabs"
    : "Paused — agent control is blocked";

  // Speed buttons
  speedGroup.querySelectorAll(".seg-btn").forEach((btn) => {
    btn.classList.toggle("active", btn.dataset.speed === currentSettings.speed);
  });

  // Visual toggles
  showBorder.checked = currentSettings.showBorder !== false;
  showCursor.checked = currentSettings.showCursor !== false;
  showBottomBar.checked = currentSettings.showBottomBar !== false;

  // Blocked domains
  domainChips.innerHTML = "";
  (currentSettings.blockedDomains || []).forEach((domain) => {
    const chip = document.createElement("span");
    chip.className = "chip";
    chip.textContent = domain;
    const x = document.createElement("button");
    x.textContent = "×";
    x.title = `Remove ${domain}`;
    x.addEventListener("click", () => {
      const next = (currentSettings.blockedDomains || []).filter((d) => d !== domain);
      updateSettings({ blockedDomains: next });
    });
    chip.appendChild(x);
    domainChips.appendChild(chip);
  });

  // Activity log
  logList.innerHTML = "";
  const logs = state.activityLog || [];
  if (logs.length === 0) {
    logList.innerHTML = '<div class="empty">No activity yet</div>';
  } else {
    logs.slice(0, 8).forEach((entry) => {
      const row = document.createElement("div");
      row.className = "log-item";
      row.innerHTML = `
        <span class="log-action">${escapeHtml(entry.action)}</span>
        <span class="log-detail">${escapeHtml(entry.detail)}</span>
        <span class="log-time">${escapeHtml(entry.time)}</span>
      `;
      logList.appendChild(row);
    });
  }
}

function escapeHtml(str) {
  return String(str || "")
    .replace(/&/g, "&amp;")
    .replace(/</g, "&lt;")
    .replace(/>/g, "&gt;");
}

function loadState() {
  chrome.runtime.sendMessage({ type: "AG_GET_STATE" }, (res) => {
    if (!chrome.runtime.lastError) render(res);
  });
}

function updateSettings(patch) {
  chrome.runtime.sendMessage({ type: "AG_UPDATE_SETTINGS", patch }, () => loadState());
}

enabledToggle.addEventListener("change", () => {
  updateSettings({ enabled: enabledToggle.checked });
});

speedGroup.addEventListener("click", (e) => {
  const btn = e.target.closest(".seg-btn");
  if (!btn) return;
  updateSettings({ speed: btn.dataset.speed });
});

showBorder.addEventListener("change", () => updateSettings({ showBorder: showBorder.checked }));
showCursor.addEventListener("change", () => updateSettings({ showCursor: showCursor.checked }));
showBottomBar.addEventListener("change", () => updateSettings({ showBottomBar: showBottomBar.checked }));

function addDomain() {
  const val = domainInput.value.trim().toLowerCase().replace(/^https?:\/\//, "").replace(/\/.*$/, "");
  if (!val || !currentSettings) return;
  const set = new Set(currentSettings.blockedDomains || []);
  set.add(val);
  domainInput.value = "";
  updateSettings({ blockedDomains: Array.from(set) });
}

addDomainBtn.addEventListener("click", addDomain);
domainInput.addEventListener("keydown", (e) => {
  if (e.key === "Enter") addDomain();
});

reconnectBtn.addEventListener("click", () => {
  chrome.runtime.sendMessage({ type: "AG_RECONNECT" }, () => {
    setTimeout(loadState, 350);
  });
});

clearLogBtn.addEventListener("click", () => {
  chrome.runtime.sendMessage({ type: "AG_CLEAR_LOG" }, () => loadState());
});

loadState();
setInterval(loadState, 2500);
