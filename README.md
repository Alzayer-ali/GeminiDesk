# GeminiDesk

A fast, native Windows 10/11 desktop client for **Google Gemini** featuring a floating **Quick Ask Pill**, **Mini/Full window modes**, custom CSS theming, and an integrated **Antigravity Agent Mode** — built natively for both **Windows ARM64** and **Windows x64**.

---

## Download & Install

Download the installer for your Windows architecture from the [**Latest Release**](https://github.com/Alzayer-ali/GeminiDesk/releases/latest):

| Architecture | Installer (Recommended) | Portable Archive |
|---|---|---|
| **Windows x64** (Intel / AMD) | `GeminiDesk-Setup-*-win-x64.exe` | `GeminiDesk-*-win-x64-portable.zip` |
| **Windows ARM64** (Snapdragon / Copilot+ PC) | `GeminiDesk-Setup-*-win-arm64.exe` | `GeminiDesk-*-win-arm64-portable.zip` |

### What the installer handles automatically
- **No .NET installation required** — the .NET 8 runtime is bundled (self-contained) and works offline.
- **No Administrator privileges required** — installs cleanly per-user into `%LocalAppData%\Programs\GeminiDesk`.
- **Microsoft Edge WebView2** — automatically checked and installed silently if missing on older Windows 10 machines.
- **Antigravity CLI (`agy`)** — optional checkbox (enabled by default when not installed) to set up Agent Mode automatically. If you are offline, GeminiDesk still installs normally and lets you install it later with one click inside Agent Mode.
- **Bundled `/computer-use` Skill (Desktop Automation + Dynamic Island HUD)** — automatically installs the skill, sets up an isolated Python environment (`PyQt6` + `Pillow`), and works natively on both x64 and ARM64.
- **Bundled `/Gemini-in-chrome` Skill & Chrome Extension** — automatically installs the skill, pre-bundles the local MCP server with a unique per-machine security token, and registers `antigravity-browser` in `~/.gemini/config/mcp_config.json`.

> **Note about Windows SmartScreen:** Because this open-source release is currently unsigned, Windows Defender SmartScreen may display *"Windows protected your PC"* on first run. Click **More info → Run anyway** to proceed, or verify the file hash against `SHA256SUMS.txt` on the release page.

---

## Features

- **Native Windows Performance**: Built with C# / .NET 8 WPF + WebView2 with native `win-arm64` and `win-x64` binaries.
- **Quick Ask Pill**: Summon a floating quick-ask bar from anywhere using **`Alt+Space`** (fully customizable from the tray menu → *Change Quick Ask Shortcut...*) or the hardware **Copilot key**, with instant screenshot capture and file attachments.
- **Antigravity Agent Mode (`Ctrl+Shift+A`)**: Seamless local coding & desktop agent powered by the Google Antigravity CLI (`agy`), with lazy on-demand startup and automatic idle shutdown to save RAM.
- **System Tray & Autostart**: Lives quietly in the Windows system tray, supports optional Start with Windows, and includes built-in update notifications from GitHub Releases.
- **RTL/LTR & Custom CSS**: Built-in Direction Switcher (`Alt+Shift+Left/Right/Down` and right-click **Page Direction** menu) and live-editable `custom.css` stored in `%LocalAppData%\GeminiDesk\custom.css`.

---

## Bundled Agent Skills (`/computer-use` & `/Gemini-in-chrome`)

Both skills are bundled with GeminiDesk and configured automatically during installation:

### 1. `/computer-use` (Fast Desktop Automation + Frosted-Glass HUD)
- Invoke `/computer-use` in Agent Mode to automate Windows desktop apps with a floating Dynamic Island HUD, flowing Aurora border, Arabic/Unicode-safe typing, and instant emergency Stop (`Shift+Esc`).
- The installer automatically sets up an isolated Python virtual environment in `%LocalAppData%\GeminiDesk\computer-use-venv` (installing Python 3.13 automatically via `winget` if missing).

### 2. `/Gemini-in-chrome` (Persistent Chrome Automation)
- The installer automatically registers the local `antigravity-browser` MCP server and generates a unique pairing token for your machine.
- **One-time Chrome Extension step:**
  1. Right-click the GeminiDesk tray icon → **Open Gemini-in-Chrome Extension Folder...**
  2. Open `chrome://extensions` in Google Chrome, enable **Developer mode**, click **Load unpacked**, and select that folder.
  3. Invoke `/Gemini-in-chrome` in Agent Mode to control your Chrome tabs with a live animated cursor and control bar.

---

## Keyboard Shortcuts

| Shortcut | Action |
|---|---|
| `Alt+Space` (customizable) or `Copilot Key` | Open Quick Ask Pill (change via Tray → *Change Quick Ask Shortcut...*) |
| `Ctrl+Shift+A` | Toggle between Gemini Web and Agent Mode |
| `Alt+Shift+Left` / `Right` / `Down` | Switch page direction (RTL / LTR / Reset) |
| `Esc` | Dismiss Pill / Mini window to tray |

---

## Building from Source

### Prerequisites
- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)
- [Inno Setup 6](https://jrsoftware.org/isinfo.php) (only needed to compile `.exe` installers)

### Build local installers & portable archives
```powershell
# Build both win-arm64 and win-x64 installers + portable zips + SHA256SUMS.txt
.\build-release.ps1 -Version "1.0.0"

# Or build a single architecture
.\build-release.ps1 -Version "1.0.0" -Architectures arm64
```

Output artifacts are placed in `dist/`.

---

## User Data & Uninstall

All user data (settings, WebView2 session, `custom.css`, extensions, and logs) is stored in:
```text
%LocalAppData%\GeminiDesk
```
Uninstalling GeminiDesk removes the application and its Windows Startup entry, and asks whether you want to keep or delete your user data folder.

---

## License

Released under the [MIT License](LICENSE).

> **Disclaimer:** GeminiDesk is an independent, unofficial open-source project and is not affiliated with, endorsed by, or sponsored by Google.
