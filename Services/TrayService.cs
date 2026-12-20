using System.IO;
using Drawing = System.Drawing;
using WinForms = System.Windows.Forms;

namespace GeminiDesk.Services;

/// <summary>
/// Manages the Windows System Tray icon and context menu for GeminiDesk.
/// </summary>
public sealed class TrayService : IDisposable
{
    private readonly WinForms.NotifyIcon _notifyIcon;
    private readonly WinForms.ContextMenuStrip _menu;
    private readonly WinForms.ToolStripMenuItem _copilotKeyItem;
    private readonly WinForms.ToolStripMenuItem _altShiftSpaceItem;
    private readonly WinForms.ToolStripMenuItem _autostartItem;
    private readonly Drawing.Font _boldFont;
    private readonly Drawing.Icon? _ownedIcon;
    private bool _disposed;

    public event Action? OpenFullWindowRequested;
    public event Action? OpenAgentModeRequested;
    public event Action? QuickAskPillRequested;
    public event Action<bool>? CopilotKeyToggled;
    public event Action<bool>? AltShiftSpaceToggled;
    public event Action? EditCssRequested;
    public event Action? ReloadCssRequested;
    public event Action? OpenChromeExtensionFolderRequested;
    public event Action<bool>? StartWithWindowsToggled;
    public event Action? CheckForUpdatesRequested;
    public event Action? QuitRequested;

    public TrayService(bool copilotKeyEnabled = true, bool altShiftSpaceEnabled = true)
    {
        _menu = new WinForms.ContextMenuStrip();

        var openFullItem = new WinForms.ToolStripMenuItem("Open Full Window");
        _boldFont = new Drawing.Font(openFullItem.Font, Drawing.FontStyle.Bold);
        openFullItem.Font = _boldFont;
        openFullItem.Click += (_, _) => OpenFullWindowRequested?.Invoke();

        var openAgentItem = new WinForms.ToolStripMenuItem("Open Agent Mode (Ctrl+Shift+A)");
        openAgentItem.Click += (_, _) => OpenAgentModeRequested?.Invoke();

        var quickAskItem = new WinForms.ToolStripMenuItem("Quick Ask Pill (Copilot key)");
        quickAskItem.Click += (_, _) => QuickAskPillRequested?.Invoke();

        _copilotKeyItem = new WinForms.ToolStripMenuItem("Shortcut: Copilot Key")
        {
            CheckOnClick = true,
            Checked = copilotKeyEnabled
        };
        _copilotKeyItem.Click += (_, _) => CopilotKeyToggled?.Invoke(_copilotKeyItem.Checked);

        _altShiftSpaceItem = new WinForms.ToolStripMenuItem("Also allow Alt+Shift+Space")
        {
            CheckOnClick = true,
            Checked = altShiftSpaceEnabled
        };
        _altShiftSpaceItem.Click += (_, _) => AltShiftSpaceToggled?.Invoke(_altShiftSpaceItem.Checked);

        var editCssItem = new WinForms.ToolStripMenuItem("Edit custom.css");
        editCssItem.Click += (_, _) => EditCssRequested?.Invoke();

        var reloadCssItem = new WinForms.ToolStripMenuItem("Reload CSS");
        reloadCssItem.Click += (_, _) => ReloadCssRequested?.Invoke();

        var chromeExtItem = new WinForms.ToolStripMenuItem("Setup Gemini-in-Chrome Extension...");
        chromeExtItem.Click += (_, _) => OpenChromeExtensionFolderRequested?.Invoke();

        _autostartItem = new WinForms.ToolStripMenuItem("Start with Windows")
        {
            CheckOnClick = true,
            Checked = AutostartService.IsEnabled()
        };
        _autostartItem.Click += (_, _) =>
        {
            AutostartService.SetEnabled(_autostartItem.Checked);
            StartWithWindowsToggled?.Invoke(_autostartItem.Checked);
        };

        var checkUpdatesItem = new WinForms.ToolStripMenuItem($"Check for Updates... (v{UpdateService.GetCurrentVersionString()})");
        checkUpdatesItem.Click += (_, _) => CheckForUpdatesRequested?.Invoke();

        var quitItem = new WinForms.ToolStripMenuItem("Quit");
        quitItem.Click += (_, _) => QuitRequested?.Invoke();

        _menu.Items.Add(openFullItem);
        _menu.Items.Add(openAgentItem);
        _menu.Items.Add(quickAskItem);
        _menu.Items.Add(new WinForms.ToolStripSeparator());
        _menu.Items.Add(_copilotKeyItem);
        _menu.Items.Add(_altShiftSpaceItem);
        _menu.Items.Add(new WinForms.ToolStripSeparator());
        _menu.Items.Add(editCssItem);
        _menu.Items.Add(reloadCssItem);
        _menu.Items.Add(chromeExtItem);
        _menu.Items.Add(new WinForms.ToolStripSeparator());
        _menu.Items.Add(_autostartItem);
        _menu.Items.Add(checkUpdatesItem);
        _menu.Items.Add(new WinForms.ToolStripSeparator());
        _menu.Items.Add(quitItem);

        _menu.Opening += (_, _) =>
        {
            _autostartItem.Checked = AutostartService.IsEnabled();
        };

        _ownedIcon = LoadTrayIcon();

        _notifyIcon = new WinForms.NotifyIcon
        {
            Text = "GeminiDesk — Quick Ask (Copilot key)",
            Icon = _ownedIcon ?? Drawing.SystemIcons.Application,
            ContextMenuStrip = _menu,
            Visible = true
        };

        _notifyIcon.MouseClick += (_, e) =>
        {
            if (e.Button == WinForms.MouseButtons.Left)
            {
                OpenFullWindowRequested?.Invoke();
            }
        };
    }

    public void UpdateShortcutCheckStates(bool copilotKeyEnabled, bool altShiftSpaceEnabled)
    {
        if (_disposed) return;
        _copilotKeyItem.Checked = copilotKeyEnabled;
        _altShiftSpaceItem.Checked = altShiftSpaceEnabled;
    }

    public void ShowBalloon(string title, string text, bool isWarning = false)
    {
        if (_disposed) return;
        try
        {
            _notifyIcon.BalloonTipTitle = title;
            _notifyIcon.BalloonTipText = text;
            _notifyIcon.BalloonTipIcon = isWarning
                ? WinForms.ToolTipIcon.Warning
                : WinForms.ToolTipIcon.Info;
            _notifyIcon.ShowBalloonTip(3500);
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"Tray balloon failed: {ex.Message}");
        }
    }

    private static Drawing.Icon? LoadTrayIcon()
    {
        try
        {
            if (File.Exists(AppPaths.IconPath))
            {
                return new Drawing.Icon(AppPaths.IconPath);
            }

            if (!string.IsNullOrEmpty(Environment.ProcessPath) && File.Exists(Environment.ProcessPath))
            {
                return Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath);
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"Failed to load custom tray icon: {ex.Message}");
        }

        return null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        try
        {
            _notifyIcon.Visible = false;
            _notifyIcon.Dispose();
        }
        catch { }

        try { _menu.Dispose(); } catch { }
        try { _boldFont.Dispose(); } catch { }
        try { _ownedIcon?.Dispose(); } catch { }
    }
}
