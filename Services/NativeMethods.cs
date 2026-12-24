using System.Runtime.InteropServices;

namespace GeminiDesk.Services;

public static class NativeMethods
{
    public const int WM_HOTKEY = 0x0312;
    public const int WM_SIZE = 0x0005;
    public const int WM_GETMINMAXINFO = 0x0024;
    public const int WM_KEYDOWN = 0x0100;

    public const int SIZE_RESTORED = 0;
    public const int SIZE_MINIMIZED = 1;
    public const int SIZE_MAXIMIZED = 2;
    public const int WM_KEYUP = 0x0101;
    public const int WM_SYSKEYDOWN = 0x0104;
    public const int WM_SYSKEYUP = 0x0105;

    public const int WH_KEYBOARD_LL = 13;

    public const uint MOD_ALT = 0x0001;
    public const uint MOD_CONTROL = 0x0002;
    public const uint MOD_SHIFT = 0x0004;
    public const uint MOD_WIN = 0x0008;
    public const uint MOD_NOREPEAT = 0x4000;

    public const uint VK_SPACE = 0x20;
    public const int VK_LWIN = 0x5B;
    public const int VK_RWIN = 0x5C;
    public const int VK_LSHIFT = 0xA0;
    public const int VK_RSHIFT = 0xA1;
    public const int VK_F23 = 0x86;
    public const ushort VK_NONAME = 0xFC;
    private const ushort VK_H = 0x48;

    public const int HOTKEY_ID_ALT_SHIFT_SPACE = 0x4744; // "GD"
    public const int ERROR_HOTKEY_ALREADY_REGISTERED = 1409;

    public const int DWMWA_TRANSITIONS_FORCEDISABLED = 3;
    public const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    public const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    public const int DWMWA_BORDER_COLOR = 34;

    public const int DWMWCP_DEFAULT = 0;
    public const int DWMWCP_DONOTROUND = 1;
    public const int DWMWCP_ROUND = 2;
    public const int DWMWCP_ROUNDSMALL = 3;

    private const int SW_SHOWMAXIMIZED = 3;
    private const int SW_RESTORE = 9;
    private const int SW_SHOW = 5;
    private const uint MONITOR_DEFAULTTONEAREST = 2;
    private const int MDT_EFFECTIVE_DPI = 0;

    private const uint INPUT_KEYBOARD = 1;
    private const uint KEYEVENTF_KEYUP = 0x0002;

    private static readonly IntPtr HWND_TOPMOST = new(-1);
    private static readonly IntPtr HWND_NOTOPMOST = new(-2);
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_SHOWWINDOW = 0x0040;

    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TOPMOST = 0x00000008;
    private const int WS_EX_TRANSPARENT = 0x00000020;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WS_EX_NOACTIVATE = 0x08000000;

    public delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    public struct KBDLLHOOKSTRUCT
    {
        public uint vkCode;
        public uint scanCode;
        public uint flags;
        public uint time;
        public UIntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;

        public int Width => Right - Left;
        public int Height => Bottom - Top;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MINMAXINFO
    {
        public POINT ptReserved;
        public POINT ptMaxSize;
        public POINT ptMaxPosition;
        public POINT ptMinTrackSize;
        public POINT ptMaxTrackSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint type;
        public InputUnion U;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public MOUSEINPUT mi;
        [FieldOffset(0)] public KEYBDINPUT ki;
        [FieldOffset(0)] public HARDWAREINPUT hi;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx;
        public int dy;
        public uint mouseData;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HARDWAREINPUT
    {
        public uint uMsg;
        public ushort wParamL;
        public ushort wParamH;
    }

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll")]
    public static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    public static extern short GetAsyncKeyState(int vKey);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern IntPtr GetModuleHandle(string? lpModuleName);

    [DllImport("dwmapi.dll")]
    public static extern int DwmSetWindowAttribute(IntPtr hwnd, int dwAttribute, ref int pvAttribute, int cbAttribute);

    [DllImport("user32.dll")]
    public static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool BringWindowToTop(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern IntPtr SetFocus(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool IsZoomed(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern uint GetDpiForWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    public static extern int GetSystemMetricsForDpi(int nIndex, uint dpi);

    [DllImport("user32.dll")]
    public static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

    [DllImport("user32.dll")]
    public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);

    [DllImport("kernel32.dll")]
    public static extern uint GetCurrentThreadId();

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(
        IntPtr hWnd,
        IntPtr hWndInsertAfter,
        int x,
        int y,
        int cx,
        int cy,
        uint uFlags);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    /// <summary>
    /// Configures a layered transition overlay window as click-through, non-activating,
    /// hidden from Alt+Tab, and without Windows DWM show/hide animations.
    /// </summary>
    public static void ConfigureTransitionOverlay(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        try
        {
            long exStyle = GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64();
            exStyle |= WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;
            SetWindowLongPtr(hwnd, GWL_EXSTYLE, new IntPtr(exStyle));

            int disableTransitions = 1;
            _ = DwmSetWindowAttribute(hwnd, DWMWA_TRANSITIONS_FORCEDISABLED, ref disableTransitions, sizeof(int));
        }
        catch { }
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll")]
    public static extern IntPtr MonitorFromPoint(POINT pt, uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);

    [DllImport("user32.dll")]
    public static extern int GetSystemMetrics(int nIndex);

    public const int SM_CXSCREEN = 0;
    public const int SM_CYSCREEN = 1;
    public const int SM_CXSIZEFRAME = 32;
    public const int SM_CXPADDEDBORDER = 92;

    /// <summary>
    /// Computes the exact DIP thickness of Windows 11's off-screen resize border when a
    /// SingleBorderWindow with WindowChrome is maximized, DPI-accurate across all monitor scales.
    /// </summary>
    public static double GetMaximizedFrameInsetDip(IntPtr hwnd)
    {
        try
        {
            uint dpi = hwnd != IntPtr.Zero ? GetDpiForWindow(hwnd) : 96;
            if (dpi == 0) dpi = 96;

            int framePx = GetSystemMetricsForDpi(SM_CXSIZEFRAME, dpi);
            int paddedPx = GetSystemMetricsForDpi(SM_CXPADDEDBORDER, dpi);
            int totalPx = framePx + paddedPx;

            if (totalPx > 0)
            {
                return totalPx * 96.0 / dpi;
            }
        }
        catch
        {
            // Fallback below if API unavailable.
        }

        return 8.0;
    }

    /// <summary>
    /// Enables Windows 11 Immersive Dark/Light Mode and native DWM rounded corners on the given window handle.
    /// </summary>
    public static void ApplyDarkModeAndRoundedCorners(IntPtr hwnd, bool rounded = true, uint? borderColorBgr = null, bool darkMode = true)
    {
        if (hwnd == IntPtr.Zero) return;

        try
        {
            int useDark = darkMode ? 1 : 0;
            DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref useDark, sizeof(int));

            int cornerPreference = rounded ? DWMWCP_ROUND : DWMWCP_DONOTROUND;
            DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref cornerPreference, sizeof(int));

            if (borderColorBgr.HasValue)
            {
                int color = unchecked((int)borderColorBgr.Value);
                DwmSetWindowAttribute(hwnd, DWMWA_BORDER_COLOR, ref color, sizeof(int));
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"DWM attribute setup warning: {ex.Message}");
        }
    }

    /// <summary>
    /// Registers a global hotkey gracefully without throwing on conflicts.
    /// </summary>
    public static (bool Success, int Win32Error, string? ErrorMessage) RegisterGlobalHotkey(
        IntPtr hwnd,
        uint modifiers,
        uint virtualKey,
        string displayName,
        int hotkeyId = HOTKEY_ID_ALT_SHIFT_SPACE)
    {
        if (hwnd == IntPtr.Zero)
            return (false, 0, "Window handle is not initialized.");

        bool ok = RegisterHotKey(hwnd, hotkeyId, modifiers | MOD_NOREPEAT, virtualKey);
        if (ok)
            return (true, 0, null);

        int err = Marshal.GetLastWin32Error();
        string message = err == ERROR_HOTKEY_ALREADY_REGISTERED
            ? $"{displayName} is currently held by another application. You can pick another shortcut from the tray menu."
            : $"Failed to register {displayName} (Win32 error {err}).";

        return (false, err, message);
    }

    public static void UnregisterGlobalHotkey(IntPtr hwnd, int hotkeyId = HOTKEY_ID_ALT_SHIFT_SPACE)
    {
        if (hwnd == IntPtr.Zero) return;
        UnregisterHotKey(hwnd, hotkeyId);
    }

    /// <summary>
    /// Reliably brings a window to the foreground and gives it keyboard focus on Windows 11,
    /// bypassing foreground lock restrictions when triggered from a global hotkey or tray icon.
    /// </summary>
    public static bool ForceForegroundWindow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return false;

        try
        {
            if (IsIconic(hwnd))
            {
                ShowWindow(hwnd, SW_RESTORE);
            }
            else if (!IsWindowVisible(hwnd))
            {
                ShowWindow(hwnd, IsZoomed(hwnd) ? SW_SHOWMAXIMIZED : SW_SHOW);
            }

            IntPtr fgHwnd = GetForegroundWindow();
            if (fgHwnd == hwnd)
            {
                SetFocus(hwnd);
                return true;
            }

            uint currentThread = GetCurrentThreadId();
            uint fgThread = fgHwnd != IntPtr.Zero ? GetWindowThreadProcessId(fgHwnd, out _) : 0;
            bool attached = false;

            if (fgThread != 0 && fgThread != currentThread)
            {
                attached = AttachThreadInput(currentThread, fgThread, true);
            }

            try
            {
                BringWindowToTop(hwnd);
                bool focused = SetForegroundWindow(hwnd);

                if (!focused)
                {
                    bool wasTopmost = ((long)GetWindowLongPtr(hwnd, GWL_EXSTYLE) & WS_EX_TOPMOST) != 0;
                    SetWindowPos(hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_SHOWWINDOW);
                    if (!wasTopmost)
                    {
                        SetWindowPos(hwnd, HWND_NOTOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
                    }
                    BringWindowToTop(hwnd);
                    focused = SetForegroundWindow(hwnd);
                }

                SetFocus(hwnd);
                return focused;
            }
            finally
            {
                if (attached)
                {
                    AttachThreadInput(currentThread, fgThread, false);
                }
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"ForceForegroundWindow warning: {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// Sends a harmless reserved virtual key (VK_NONAME = 0xFC) to suppress Windows Start Menu
    /// activation when intercepting Win-key combinations (such as the hardware Copilot key).
    /// </summary>
    public static void SendStartMenuSuppressionKey(IntPtr extraInfoTag)
    {
        var inputs = new INPUT[2];

        inputs[0].type = INPUT_KEYBOARD;
        inputs[0].U.ki = new KEYBDINPUT
        {
            wVk = VK_NONAME,
            wScan = 0,
            dwFlags = 0,
            time = 0,
            dwExtraInfo = extraInfoTag
        };

        inputs[1].type = INPUT_KEYBOARD;
        inputs[1].U.ki = new KEYBDINPUT
        {
            wVk = VK_NONAME,
            wScan = 0,
            dwFlags = KEYEVENTF_KEYUP,
            time = 0,
            dwExtraInfo = extraInfoTag
        };

        SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
    }

    /// <summary>
    /// Triggers Windows 11 native Voice Typing (Win+H) into the currently focused text input.
    /// </summary>
    public static void SendWinHVoiceTypingShortcut()
    {
        var inputs = new INPUT[4];

        inputs[0].type = INPUT_KEYBOARD;
        inputs[0].U.ki = new KEYBDINPUT { wVk = VK_LWIN, dwFlags = 0 };

        inputs[1].type = INPUT_KEYBOARD;
        inputs[1].U.ki = new KEYBDINPUT { wVk = VK_H, dwFlags = 0 };

        inputs[2].type = INPUT_KEYBOARD;
        inputs[2].U.ki = new KEYBDINPUT { wVk = VK_H, dwFlags = KEYEVENTF_KEYUP };

        inputs[3].type = INPUT_KEYBOARD;
        inputs[3].U.ki = new KEYBDINPUT { wVk = VK_LWIN, dwFlags = KEYEVENTF_KEYUP };

        SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
    }

    /// <summary>
    /// Returns the physical pixel bounds of the monitor currently containing the mouse cursor.
    /// </summary>
    public static RECT GetCursorMonitorPhysicalBounds()
    {
        if (GetCursorPos(out var pt))
        {
            IntPtr hMon = MonitorFromPoint(pt, MONITOR_DEFAULTTONEAREST);
            if (hMon != IntPtr.Zero)
            {
                var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
                if (GetMonitorInfo(hMon, ref info) && info.rcMonitor.Width > 0 && info.rcMonitor.Height > 0)
                {
                    return info.rcMonitor;
                }
            }
        }

        return new RECT
        {
            Left = 0,
            Top = 0,
            Right = Math.Max(1, GetSystemMetrics(SM_CXSCREEN)),
            Bottom = Math.Max(1, GetSystemMetrics(SM_CYSCREEN))
        };
    }

    /// <summary>
    /// Ensures a borderless (WindowStyle=None) WPF window maximizes strictly to the active
    /// monitor's work area (rcWork) without covering the Windows taskbar or painting classic chrome.
    /// </summary>
    public static void HandleGetMinMaxInfo(IntPtr hwnd, IntPtr lParam)
    {
        if (hwnd == IntPtr.Zero || lParam == IntPtr.Zero) return;

        IntPtr monitor = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
        if (monitor == IntPtr.Zero) return;

        var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (!GetMonitorInfo(monitor, ref info)) return;

        var mmi = Marshal.PtrToStructure<MINMAXINFO>(lParam);
        mmi.ptMaxPosition.X = Math.Abs(info.rcWork.Left - info.rcMonitor.Left);
        mmi.ptMaxPosition.Y = Math.Abs(info.rcWork.Top - info.rcMonitor.Top);
        mmi.ptMaxSize.X = Math.Abs(info.rcWork.Right - info.rcWork.Left);
        mmi.ptMaxSize.Y = Math.Abs(info.rcWork.Bottom - info.rcWork.Top);
        Marshal.StructureToPtr(mmi, lParam, true);
    }

    /// <summary>
    /// Returns the work area (excluding taskbar) of the monitor containing the mouse cursor,
    /// converted to WPF device-independent pixels (DIPs) using Per-Monitor DPI.
    /// </summary>
    public static (double Left, double Top, double Width, double Height) GetCursorMonitorWorkAreaDip()
    {
        if (GetCursorPos(out var pt))
        {
            IntPtr hMon = MonitorFromPoint(pt, MONITOR_DEFAULTTONEAREST);
            if (hMon != IntPtr.Zero)
            {
                var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
                if (GetMonitorInfo(hMon, ref info))
                {
                    double scaleX = 1.0;
                    double scaleY = 1.0;
                    try
                    {
                        if (GetDpiForMonitor(hMon, MDT_EFFECTIVE_DPI, out uint dpiX, out uint dpiY) == 0 && dpiX > 0 && dpiY > 0)
                        {
                            scaleX = dpiX / 96.0;
                            scaleY = dpiY / 96.0;
                        }
                    }
                    catch
                    {
                        // Default to 1.0 scale if GetDpiForMonitor is unavailable.
                    }

                    return (
                        info.rcWork.Left / scaleX,
                        info.rcWork.Top / scaleY,
                        info.rcWork.Width / scaleX,
                        info.rcWork.Height / scaleY);
                }
            }
        }

        var wa = System.Windows.SystemParameters.WorkArea;
        return (wa.Left, wa.Top, wa.Width, wa.Height);
    }
}
