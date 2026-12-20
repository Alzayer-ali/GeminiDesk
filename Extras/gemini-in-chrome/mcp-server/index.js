import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { StdioServerTransport } from "@modelcontextprotocol/sdk/server/stdio.js";
import { WebSocketServer, WebSocket } from "ws";
import { z } from "zod";
import http from "node:http";
import fs from "node:fs";
import path from "node:path";
import crypto from "node:crypto";
import { fileURLToPath } from "node:url";

const __dirname = path.dirname(fileURLToPath(import.meta.url));
const PORT = Number(process.env.AG_BROWSER_PORT || 18792);
const HOST = "127.0.0.1";
const TOKEN_PATH = path.join(__dirname, ".token");

function loadToken() {
  if (!fs.existsSync(TOKEN_PATH)) {
    const generated = crypto.randomBytes(32).toString("hex");
    fs.writeFileSync(TOKEN_PATH, generated, "utf8");
    const extConfigPath = path.join(__dirname, "..", "extension", "config.js");
    try {
      const configJs = `// Auto-generated local pairing config (unique to this machine)\nexport const AG_CONFIG = {\n  WS_URL: 'ws://127.0.0.1:${PORT}',\n  TOKEN: '${generated}',\n  VERSION: '1.0.0'\n};\n`;
      fs.writeFileSync(extConfigPath, configJs, "utf8");
    } catch {}
    return generated;
  }
  return fs.readFileSync(TOKEN_PATH, "utf8").trim();
}

const AUTH_TOKEN = loadToken();

function safeEqual(a, b) {
  if (typeof a !== "string" || typeof b !== "string") return false;
  const bufA = Buffer.from(a);
  const bufB = Buffer.from(b);
  if (bufA.length !== bufB.length) return false;
  return crypto.timingSafeEqual(bufA, bufB);
}

// ============================================================================
// Bridge: Local WebSocket Hub + Automatic Relay Client (Multi-session safe)
// ============================================================================
class ExtensionBridge {
  constructor() {
    this.mode = "init"; // 'hub' | 'relay'
    this.wss = null;
    this.extensionWs = null;
    this.relayClients = new Set();
    this.hubWs = null;
    this.pending = new Map(); // id -> { resolve, reject, timer }
    this.hubPending = new Map(); // id -> relayWs (for forwarding responses)
    this.seq = 0;
    this.relayReconnectDelay = 1000;
    this.reconnectTimer = null;
  }

  _rejectPending(reason) {
    for (const [id, entry] of this.pending.entries()) {
      clearTimeout(entry.timer);
      entry.reject(new Error(reason));
      this.pending.delete(id);
    }
    for (const [id, client] of this.hubPending.entries()) {
      if (client.readyState === WebSocket.OPEN) {
        try {
          client.send(JSON.stringify({ type: "response", id, ok: false, error: reason }));
        } catch {}
      }
      this.hubPending.delete(id);
    }
  }

  start() {
    this._tryStartHub();
  }

  _tryStartHub() {
    const httpServer = http.createServer((req, res) => {
      if (req.url === "/health") {
        res.writeHead(200, {
          "Content-Type": "application/json",
          "Access-Control-Allow-Origin": "*",
        });
        res.end(JSON.stringify({ ok: true, connected: Boolean(this.extensionWs) }));
        return;
      }
      res.writeHead(404);
      res.end();
    });

    const wss = new WebSocketServer({
      noServer: true,
      maxPayload: 64 * 1024 * 1024,
    });

    httpServer.on("upgrade", (req, socket, head) => {
      const origin = req.headers.origin;
      // Block any webpage (http/https) from connecting (anti-CSWSH)
      if (origin && !origin.startsWith("chrome-extension://")) {
        console.error(`[AG-Bridge] Rejected untrusted origin: ${origin}`);
        socket.write("HTTP/1.1 403 Forbidden\r\n\r\n");
        socket.destroy();
        return;
      }
      try {
        const url = new URL(req.url || "/", `http://${HOST}:${PORT}`);
        const token = url.searchParams.get("token") || "";
        if (!safeEqual(token, AUTH_TOKEN)) {
          console.error("[AG-Bridge] Rejected invalid auth token");
          socket.write("HTTP/1.1 401 Unauthorized\r\n\r\n");
          socket.destroy();
          return;
        }
      } catch {
        socket.write("HTTP/1.1 400 Bad Request\r\n\r\n");
        socket.destroy();
        return;
      }
      wss.handleUpgrade(req, socket, head, (ws) => {
        wss.emit("connection", ws, req);
      });
    });

    httpServer.on("listening", () => {
      this.mode = "hub";
      this.wss = wss;
      this.httpServer = httpServer;
      this.relayReconnectDelay = 1000;
      console.error(`[AG-Bridge] Hub listening on ws://${HOST}:${PORT}`);
    });

    httpServer.on("error", (err) => {
      if (err.code === "EADDRINUSE") {
        console.error(`[AG-Bridge] Port ${PORT} active; connecting as relay client`);
        this._connectAsRelay();
      } else {
        console.error(`[AG-Bridge] Hub error:`, err.message);
      }
    });

    httpServer.listen(PORT, HOST);

    wss.on("connection", (ws, req) => {
      const url = new URL(req.url || "/", `http://${HOST}:${PORT}`);
      const role = url.searchParams.get("role") || "extension";

      if (role === "extension") {
        if (this.extensionWs && this.extensionWs.readyState === WebSocket.OPEN) {
          try {
            this.extensionWs.close(1000, "Replaced by newer extension connection");
          } catch {}
        }
        this.extensionWs = ws;
        console.error("[AG-Bridge] Chrome extension connected");

        ws.on("message", (raw) => {
          let msg;
          try {
            msg = JSON.parse(raw.toString());
          } catch {
            return;
          }
          if (msg.type === "ping") {
            ws.send(JSON.stringify({ type: "pong", ts: Date.now() }));
            return;
          }
          if (msg.type === "response" && msg.id) {
            // Check if this belongs to a local hub call or a relay client
            if (this.pending.has(msg.id)) {
              const entry = this.pending.get(msg.id);
              this.pending.delete(msg.id);
              clearTimeout(entry.timer);
              if (msg.ok) entry.resolve(msg.result);
              else entry.reject(new Error(msg.error || "Extension command failed"));
            } else if (this.hubPending.has(msg.id)) {
              const client = this.hubPending.get(msg.id);
              this.hubPending.delete(msg.id);
              if (client.readyState === WebSocket.OPEN) {
                client.send(JSON.stringify(msg));
              }
            }
          }
        });

        ws.on("close", () => {
          if (this.extensionWs === ws) {
            this.extensionWs = null;
            this._rejectPending("Chrome extension disconnected while executing command.");
            console.error("[AG-Bridge] Chrome extension disconnected");
          }
        });
      } else if (role === "client") {
        this.relayClients.add(ws);
        ws.on("message", (raw) => {
          let msg;
          try {
            msg = JSON.parse(raw.toString());
          } catch {
            return;
          }
          if (msg.type === "command" && msg.id) {
            if (!this.extensionWs || this.extensionWs.readyState !== WebSocket.OPEN) {
              ws.send(
                JSON.stringify({
                  type: "response",
                  id: msg.id,
                  ok: false,
                  error:
                    "Antigravity Browser Chrome extension is not connected. Open Chrome and ensure the Antigravity Browser extension is enabled.",
                })
              );
              return;
            }
            this.hubPending.set(msg.id, ws);
            this.extensionWs.send(JSON.stringify(msg));
          }
        });
        ws.on("close", () => {
          this.relayClients.delete(ws);
          for (const [id, client] of this.hubPending.entries()) {
            if (client === ws) this.hubPending.delete(id);
          }
        });
      }
    });
  }

  _connectAsRelay() {
    this.mode = "relay";
    const ws = new WebSocket(
      `ws://${HOST}:${PORT}/?token=${encodeURIComponent(AUTH_TOKEN)}&role=client`,
      { maxPayload: 64 * 1024 * 1024 }
    );
    this.hubWs = ws;

    ws.on("open", () => {
      this.relayReconnectDelay = 1000;
      console.error("[AG-Bridge] Connected to existing local hub");
    });

    ws.on("message", (raw) => {
      let msg;
      try {
        msg = JSON.parse(raw.toString());
      } catch {
        return;
      }
      if (msg.type === "response" && msg.id && this.pending.has(msg.id)) {
        const entry = this.pending.get(msg.id);
        this.pending.delete(msg.id);
        clearTimeout(entry.timer);
        if (msg.ok) entry.resolve(msg.result);
        else entry.reject(new Error(msg.error || "Extension command failed"));
      }
    });

    ws.on("close", () => {
      if (this.hubWs === ws) this.hubWs = null;
      this._rejectPending("Local Antigravity Browser hub disconnected; reconnecting...");
      // Attempt to promote to hub or reconnect with exponential backoff
      if (!this.reconnectTimer) {
        const delay = this.relayReconnectDelay;
        this.relayReconnectDelay = Math.min(Math.round(this.relayReconnectDelay * 1.5), 5000);
        this.reconnectTimer = setTimeout(() => {
          this.reconnectTimer = null;
          this._tryStartHub();
        }, delay);
      }
    });

    ws.on("error", () => {
      // Handled by close event
    });
  }

  sendCommand(action, params = {}, timeoutMs = 30000) {
    const id = `cmd_${process.pid}_${++this.seq}_${Date.now()}`;
    const payload = JSON.stringify({ type: "command", id, action, params });

    return new Promise((resolve, reject) => {
      const target = this.mode === "hub" ? this.extensionWs : this.hubWs;
      if (!target || target.readyState !== WebSocket.OPEN) {
        reject(
          new Error(
            this.mode === "hub"
              ? "Antigravity Browser Chrome extension is not connected. Make sure Chrome is running and the extension is loaded & enabled."
              : "Local Antigravity Browser hub is reconnecting. Please retry in a moment."
          )
        );
        return;
      }

      const timer = setTimeout(() => {
        this.pending.delete(id);
        reject(new Error(`Timed out waiting for Chrome extension response (${action})`));
      }, timeoutMs);

      this.pending.set(id, { resolve, reject, timer });
      try {
        target.send(payload);
      } catch (err) {
        clearTimeout(timer);
        this.pending.delete(id);
        reject(err);
      }
    });
  }
}

const bridge = new ExtensionBridge();
bridge.start();

// ============================================================================
// MCP Server & Tools Definition
// ============================================================================
const server = new McpServer({
  name: "antigravity-browser",
  version: "1.0.0",
});

function formatTextResult(data) {
  const text = typeof data === "string" ? data : JSON.stringify(data, null, 2);
  return { content: [{ type: "text", text }] };
}

function formatError(err) {
  return {
    content: [{ type: "text", text: `Error: ${err?.message || String(err)}` }],
    isError: true,
  };
}

async function runTool(action, params = {}, timeoutMs = 30000) {
  try {
    const res = await bridge.sendCommand(action, params, timeoutMs);
    return formatTextResult(res);
  } catch (err) {
    return formatError(err);
  }
}

// 1. list_tabs
server.tool(
  "list_tabs",
  "List all open tabs in Chrome (tabId, title, url, active, windowId). Call this first to reuse existing tabs.",
  {},
  async () => runTool("list_tabs")
);

// 2. open_tab
server.tool(
  "open_tab",
  "Open a new browser tab and navigate to a URL.",
  {
    url: z.string().describe("URL to open (e.g. https://google.com)"),
    active: z.boolean().optional().default(true).describe("Whether to focus the new tab"),
  },
  async ({ url, active }) => runTool("open_tab", { url, active }, 45000)
);

// 3. switch_tab
server.tool(
  "switch_tab",
  "Focus/activate an existing tab by tabId.",
  {
    tabId: z.number().describe("The Chrome tabId from list_tabs"),
  },
  async ({ tabId }) => runTool("switch_tab", { tabId })
);

// 4. close_tab
server.tool(
  "close_tab",
  "Close a tab by tabId.",
  {
    tabId: z.number().describe("The Chrome tabId to close"),
  },
  async ({ tabId }) => runTool("close_tab", { tabId })
);

// 5. navigate
server.tool(
  "navigate",
  "Navigate a tab to a URL, or go back/forward/reload.",
  {
    tabId: z.number().optional().describe("Target tabId (defaults to active tab)"),
    url: z.string().optional().describe("URL to navigate to"),
    action: z
      .enum(["goto", "back", "forward", "reload"])
      .optional()
      .default("goto")
      .describe("Navigation action"),
  },
  async (params) => runTool("navigate", params, 45000)
);

// 6. read_page
server.tool(
  "read_page",
  "Read a compact, ultra-fast representation of the page. Returns numbered interactive element refs ([e1], [e2], ...) and/or clean readable text.",
  {
    tabId: z.number().optional().describe("Target tabId (defaults to active tab)"),
    mode: z
      .enum(["interactive", "text", "full"])
      .optional()
      .default("interactive")
      .describe("interactive: compact clickable/fillable elements; text: readable page text; full: both"),
    filter: z
      .string()
      .optional()
      .describe("Optional case-insensitive keyword to filter elements on very large pages"),
    includeOffscreen: z
      .boolean()
      .optional()
      .default(false)
      .describe("Include interactive elements outside the current viewport"),
  },
  async (params) => runTool("read_page", params)
);

// 7. click
server.tool(
  "click",
  "Move the animated cursor to an element ref (e.g. 'e12') or (x, y) coordinates and click it.",
  {
    tabId: z.number().optional().describe("Target tabId (defaults to active tab)"),
    ref: z.string().optional().describe("Element ref from read_page (e.g. 'e12')"),
    x: z.number().optional().describe("Viewport X coordinate (if not using ref)"),
    y: z.number().optional().describe("Viewport Y coordinate (if not using ref)"),
    doubleClick: z.boolean().optional().default(false),
    rightClick: z.boolean().optional().default(false),
    status: z.string().optional().describe("Short label shown in the bottom control bar"),
  },
  async (params) => runTool("click", params)
);

// 8. type
server.tool(
  "type",
  "Focus an input element by ref and type text into it (works with React, Vue, Angular, contenteditable).",
  {
    tabId: z.number().optional().describe("Target tabId (defaults to active tab)"),
    ref: z.string().describe("Input element ref from read_page (e.g. 'e5')"),
    text: z.string().describe("Text to enter"),
    clear: z.boolean().optional().default(true).describe("Clear existing value first"),
    pressEnter: z.boolean().optional().default(false).describe("Press Enter after typing"),
    status: z.string().optional().describe("Short label shown in the bottom control bar"),
  },
  async (params) => runTool("type", params)
);

// 9. press_key
server.tool(
  "press_key",
  "Press a keyboard key or shortcut (e.g. 'Enter', 'Escape', 'Tab', 'ArrowDown', 'Control+a').",
  {
    tabId: z.number().optional().describe("Target tabId (defaults to active tab)"),
    key: z.string().describe("Key or combo like 'Enter', 'Escape', 'Control+k'"),
  },
  async (params) => runTool("press_key", params)
);

// 10. scroll
server.tool(
  "scroll",
  "Smoothly scroll the page or bring a specific element ref into view.",
  {
    tabId: z.number().optional().describe("Target tabId (defaults to active tab)"),
    direction: z
      .enum(["down", "up", "top", "bottom"])
      .optional()
      .default("down"),
    amount: z.number().optional().default(650).describe("Pixels to scroll for up/down"),
    ref: z.string().optional().describe("Optional element ref to scroll into view"),
  },
  async (params) => runTool("scroll", params)
);

// 11. select_option
server.tool(
  "select_option",
  "Select an option in a <select> dropdown by value or visible label.",
  {
    tabId: z.number().optional().describe("Target tabId (defaults to active tab)"),
    ref: z.string().describe("Select element ref from read_page"),
    value: z.string().describe("Option value or visible text"),
  },
  async (params) => runTool("select_option", params)
);

// 12. hover
server.tool(
  "hover",
  "Smoothly move the virtual cursor over an element to trigger hover menus or tooltips.",
  {
    tabId: z.number().optional().describe("Target tabId (defaults to active tab)"),
    ref: z.string().describe("Element ref from read_page"),
  },
  async (params) => runTool("hover", params)
);

// 13. wait
server.tool(
  "wait",
  "Wait for text or a CSS selector to appear on the page, or wait a number of milliseconds.",
  {
    tabId: z.number().optional().describe("Target tabId (defaults to active tab)"),
    text: z.string().optional().describe("Text to wait for"),
    selector: z.string().optional().describe("CSS selector to wait for"),
    ms: z.number().optional().default(1000).describe("Milliseconds to wait (max 15000)"),
    timeoutMs: z.number().optional().default(10000).describe("Max wait timeout when waiting for text/selector"),
  },
  async (params) => runTool("wait", params, (params.timeoutMs || 10000) + 5000)
);

// 14. batch
server.tool(
  "batch",
  "Execute multiple browser steps sequentially in a SINGLE fast call with smooth visual cursor animation. Ideal for filling forms, searching, or multi-click workflows.",
  {
    tabId: z.number().optional().describe("Target tabId (defaults to active tab)"),
    steps: z
      .array(
        z.object({
          action: z.enum(["click", "type", "press_key", "scroll", "select_option", "hover", "wait"]),
          ref: z.string().optional(),
          x: z.number().optional(),
          y: z.number().optional(),
          doubleClick: z.boolean().optional(),
          rightClick: z.boolean().optional(),
          text: z.string().optional(),
          clear: z.boolean().optional(),
          pressEnter: z.boolean().optional(),
          key: z.string().optional(),
          direction: z.enum(["down", "up", "top", "bottom"]).optional(),
          amount: z.number().optional(),
          value: z.string().optional(),
          selector: z.string().optional(),
          ms: z.number().optional(),
          timeoutMs: z.number().optional(),
          status: z.string().optional(),
        })
      )
      .describe("Ordered list of actions to execute in sequence"),
    returnSnapshot: z
      .boolean()
      .optional()
      .default(true)
      .describe("Return a fresh compact interactive read_page snapshot after the batch completes"),
  },
  async (params) => runTool("batch", params, 60000)
);

// 15. screenshot
server.tool(
  "screenshot",
  "Capture a visual screenshot of the visible tab viewport (only use when visual inspection is needed).",
  {
    tabId: z.number().optional().describe("Target tabId (defaults to active tab)"),
    quality: z.number().optional().default(75).describe("JPEG quality 1-100"),
    hideOverlay: z
      .boolean()
      .optional()
      .default(true)
      .describe("Temporarily hide the Antigravity control overlay during capture for a clean screenshot"),
  },
  async (params) => {
    try {
      const res = await bridge.sendCommand("screenshot", params, 20000);
      if (res && res.data) {
        return {
          content: [
            {
              type: "image",
              data: res.data,
              mimeType: res.mimeType || "image/jpeg",
            },
          ],
        };
      }
      return formatTextResult(res);
    } catch (err) {
      return formatError(err);
    }
  }
);

// 16. execute_js
server.tool(
  "execute_js",
  "Execute a JavaScript expression/function body inside the page's MAIN world and return the JSON-serializable result.",
  {
    tabId: z.number().optional().describe("Target tabId (defaults to active tab)"),
    code: z.string().describe("JavaScript code to evaluate (use 'return ...' to return a value)"),
  },
  async (params) => runTool("execute_js", params, 20000)
);

// 17. upload_file
const MIME_MAP = {
  ".pdf": "application/pdf",
  ".png": "image/png",
  ".jpg": "image/jpeg",
  ".jpeg": "image/jpeg",
  ".gif": "image/gif",
  ".webp": "image/webp",
  ".svg": "image/svg+xml",
  ".txt": "text/plain",
  ".csv": "text/csv",
  ".json": "application/json",
  ".html": "text/html",
  ".md": "text/markdown",
  ".doc": "application/msword",
  ".docx": "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
  ".xls": "application/vnd.ms-excel",
  ".xlsx": "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
  ".ppt": "application/vnd.ms-powerpoint",
  ".pptx": "application/vnd.openxmlformats-officedocument.presentationml.presentation",
  ".zip": "application/zip",
  ".rar": "application/vnd.rar",
  ".7z": "application/x-7z-compressed",
  ".mp3": "audio/mpeg",
  ".wav": "audio/wav",
  ".mp4": "video/mp4",
  ".mov": "video/quicktime",
  ".webm": "video/webm",
};

function guessMimeType(filePath) {
  const ext = path.extname(filePath).toLowerCase();
  return MIME_MAP[ext] || "application/octet-stream";
}

server.tool(
  "upload_file",
  "Attach/upload one or more local files from the user's PC into a webpage file input (<input type='file'>) or drag-and-drop dropzone without opening a native OS file picker.",
  {
    tabId: z.number().optional().describe("Target tabId (defaults to active tab)"),
    filePath: z.string().optional().describe("Absolute path to a single local file to upload"),
    filePaths: z
      .array(z.string())
      .optional()
      .describe("Absolute paths to multiple local files to upload"),
    ref: z
      .string()
      .optional()
      .describe("Optional element ref from read_page (file input, upload button/label, or dropzone)"),
    selector: z
      .string()
      .optional()
      .describe("Optional CSS selector for a hidden <input type='file'> or dropzone"),
    status: z.string().optional().describe("Short label shown in the bottom control bar"),
  },
  async ({ tabId, filePath, filePaths, ref, selector, status }) => {
    try {
      const paths = [];
      if (filePath) paths.push(filePath);
      if (Array.isArray(filePaths)) paths.push(...filePaths);
      if (paths.length === 0) {
        return formatError(new Error("Provide 'filePath' or 'filePaths'"));
      }

      const MAX_FILE_BYTES = 35 * 1024 * 1024; // 35 MB per file
      const MAX_TOTAL_BYTES = 40 * 1024 * 1024; // 40 MB total (~53 MB base64, safely under Chrome 64 MB IPC limit)
      let totalBytes = 0;
      const files = paths.map((fp) => {
        const resolved = path.resolve(fp);
        if (!fs.existsSync(resolved)) {
          throw new Error(`File not found: ${resolved}`);
        }
        const stat = fs.statSync(resolved);
        if (!stat.isFile()) {
          throw new Error(`Not a file: ${resolved}`);
        }
        if (stat.size > MAX_FILE_BYTES) {
          throw new Error(
            `File exceeds 35 MB single-file limit (${Math.round(stat.size / 1048576)} MB): ${resolved}`
          );
        }
        totalBytes += stat.size;
        if (totalBytes > MAX_TOTAL_BYTES) {
          throw new Error(
            `Total upload size exceeds 40 MB Chrome IPC limit (${Math.round(totalBytes / 1048576)} MB total)`
          );
        }
        const buf = fs.readFileSync(resolved);
        return {
          name: path.basename(resolved),
          mimeType: guessMimeType(resolved),
          size: stat.size,
          base64: buf.toString("base64"),
        };
      });

      const res = await bridge.sendCommand(
        "upload_file",
        { tabId, files, ref, selector, status },
        45000
      );
      return formatTextResult(res);
    } catch (err) {
      return formatError(err);
    }
  }
);

// 18. stop_control
server.tool(
  "stop_control",
  "Dismiss the active Antigravity control overlay (glowing border, cursor, bottom bar) when finished with a task.",
  {
    tabId: z.number().optional().describe("Target tabId (if omitted, clears overlays on all controlled tabs)"),
  },
  async (params) => runTool("stop_control", params)
);

// Start MCP over stdio
const transport = new StdioServerTransport();
await server.connect(transport);
console.error("[AG-MCP] Antigravity Browser MCP server started (ARM64 Node)");
