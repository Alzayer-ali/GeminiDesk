using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;

namespace GeminiDesk.Services;

/// <summary>
/// Manages global shortcuts for opening/toggling the GeminiDesk Quick Ask Pill:
/// 1. Primary (customizable, default Alt+Space): Win32 RegisterHotKey.
/// 2. Optional hardware Copilot key (Left Win + Left Shift + F23) via low-level Win32 keyboard hook.
/// </summary>
public sealed class HotkeyService : IDisposable
{
    public const string DefaultQuickAskShortcut = "Alt+Space";
    private static readonly IntPtr SuppressionExtraInfo = new(0x47444B48); // "GDKH"

    private const int HoldThresholdMs = 320;

    private readonly Dispatcher _dispatcher;
    private readonly NativeMethods.LowLevelKeyboardProc _keyboardHookProc;
    private readonly DispatcherTimer _holdTimer;

    private HwndSource? _hwndSource;
    private IntPtr _hwnd = IntPtr.Zero;
    private IntPtr _keyboardHookHandle = IntPtr.Zero;

    private volatile bool _copilotKeyEnabled;
    private volatile bool _customShortcutEnabled;
    private bool _customShortcutRegistered;
    private string _activeShortcutDisplay = DefaultQuickAskShortcut;

    private bool _lWinDown;
    private bool _rWinDown;
    private bool _lShiftDown;
    private bool _rShiftDown;
    private volatile bool _copilotKeyDown;
    private bool _copilotHoldActive;
    private bool _suppressNextF23KeyUp;
    private long _lastTriggerTicks;
    private volatile bool _disposed;

    public bool IsCopilotKeyActive => _keyboardHookHandle != IntPtr.Zero;
    public bool IsCustomShortcutRegistered => _customShortcutRegistered;
    public string ActiveShortcutDisplay => _activeShortcutDisplay;
    public string? LastCustomShortcutWarning { get; private set; }

    /// <summary>
    /// Raised on the WPF UI thread on a quick tap of the Copilot key or Alt+Shift+Space.
    /// </summary>
    public event Action? QuickAskTriggered;

    /// <summary>
    /// Raised on the WPF UI thread when the Copilot key is held down (>= 320ms) for Push-to-Talk voice input.
    /// </summary>
    public event Action? VoiceHoldStarted;

    /// <summary>
    /// Raised on the WPF UI thread when the Copilot key is released after a Push-to-Talk hold.
    /// </summary>
    public event Action? VoiceHoldReleased;

    public HotkeyService(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _keyboardHookProc = KeyboardHookCallback;
        _holdTimer = new DispatcherTimer(DispatcherPriority.Normal, _dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(HoldThresholdMs)
        };
        _holdTimer.Tick += HoldTimer_Tick;
    }

    private void HoldTimer_Tick(object? sender, EventArgs e)
    {
        _holdTimer.Stop();
        if (_disposed || !_copilotKeyDown)
            return;

        _copilotHoldActive = true;
        AppLogger.Info("Copilot key Push-to-Talk hold started.");
        VoiceHoldStarted?.Invoke();
    }

    /// <summary>
    /// Attaches to the WPF window's HWND and activates enabled shortcuts.
    /// Must be called on the WPF UI thread after the window handle is created (e.g., SourceInitialized).
    /// </summary>
    public void Attach(IntPtr hwnd, bool enableCopilotKey, bool enableCustomShortcut, string? customShortcut)
    {
        if (hwnd == IntPtr.Zero)
            throw new ArgumentException("Window handle must be non-zero.", nameof(hwnd));

        _hwnd = hwnd;
        _hwndSource = HwndSource.FromHwnd(hwnd);
        _hwndSource?.AddHook(WndProcHook);

        SetCopilotKeyEnabled(enableCopilotKey);
        SetCustomShortcut(enableCustomShortcut, customShortcut);
    }

    public void SetCopilotKeyEnabled(bool enabled)
    {
        _copilotKeyEnabled = enabled;

        if (enabled)
        {
            InstallKeyboardHook();
        }
        else
        {
            UninstallKeyboardHook();
        }
    }

    public (bool Success, string? Warning) SetCustomShortcut(bool enabled, string? shortcut)
    {
        _customShortcutEnabled = enabled;
        LastCustomShortcutWarning = null;

        if (_hwnd == IntPtr.Zero)
            return (false, "Window handle not yet attached.");

        if (_customShortcutRegistered)
        {
            NativeMethods.UnregisterGlobalHotkey(_hwnd);
            _customShortcutRegistered = false;
        }

        string effective = string.IsNullOrWhiteSpace(shortcut) ? DefaultQuickAskShortcut : shortcut.Trim();
        if (!TryParseShortcut(effective, out uint mods, out uint vk, out string normalized))
        {
            effective = DefaultQuickAskShortcut;
            TryParseShortcut(effective, out mods, out vk, out normalized);
        }

        _activeShortcutDisplay = normalized;

        if (!enabled)
        {
            AppLogger.Info($"Unregistered custom Quick Ask shortcut ({normalized}).");
            return (true, null);
        }

        var (success, _, errorMessage) = NativeMethods.RegisterGlobalHotkey(_hwnd, mods, vk, normalized);
        _customShortcutRegistered = success;

        if (success)
        {
            AppLogger.Info($"Registered Quick Ask shortcut: {normalized}.");
            return (true, null);
        }

        LastCustomShortcutWarning = errorMessage;
        AppLogger.Warn($"Quick Ask shortcut '{normalized}' not registered: {errorMessage}");
        return (false, errorMessage);
    }

    public static bool TryParseShortcut(string? raw, out uint modifiers, out uint virtualKey, out string normalized)
    {
        modifiers = 0;
        virtualKey = 0;
        normalized = DefaultQuickAskShortcut;

        if (string.IsNullOrWhiteSpace(raw))
            return false;

        var parts = raw.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length < 2)
            return false;

        Key mainKey = Key.None;
        foreach (string part in parts)
        {
            switch (part.ToUpperInvariant())
            {
                case "CTRL":
                case "CONTROL":
                    modifiers |= NativeMethods.MOD_CONTROL;
                    break;
                case "ALT":
                    modifiers |= NativeMethods.MOD_ALT;
                    break;
                case "SHIFT":
                    modifiers |= NativeMethods.MOD_SHIFT;
                    break;
                case "WIN":
                case "WINDOWS":
                    modifiers |= NativeMethods.MOD_WIN;
                    break;
                default:
                    if (!TryParseKeyToken(part, out mainKey))
                        return false;
                    break;
            }
        }

        if (modifiers == 0 || mainKey == Key.None)
            return false;

        int vk = KeyInterop.VirtualKeyFromKey(mainKey);
        if (vk <= 0)
            return false;

        virtualKey = (uint)vk;
        normalized = FormatShortcut(modifiers, mainKey);
        return true;
    }

    public static string FormatShortcut(uint modifiers, Key key)
    {
        var tokens = new List<string>(5);
        if ((modifiers & NativeMethods.MOD_CONTROL) != 0) tokens.Add("Ctrl");
        if ((modifiers & NativeMethods.MOD_ALT) != 0) tokens.Add("Alt");
        if ((modifiers & NativeMethods.MOD_SHIFT) != 0) tokens.Add("Shift");
        if ((modifiers & NativeMethods.MOD_WIN) != 0) tokens.Add("Win");
        tokens.Add(FormatKeyToken(key));
        return string.Join("+", tokens);
    }

    public static bool IsModifierKey(Key key) =>
        key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt
            or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin or Key.System;

    private static bool TryParseKeyToken(string token, out Key key)
    {
        if (token.Length == 1 && char.IsDigit(token[0]))
        {
            return Enum.TryParse("D" + token, ignoreCase: true, out key);
        }

        return Enum.TryParse(token, ignoreCase: true, out key) && !IsModifierKey(key);
    }

    private static string FormatKeyToken(Key key)
    {
        string name = key.ToString();
        if (name.Length == 2 && name[0] == 'D' && char.IsDigit(name[1]))
            return name[1].ToString();
        return name;
    }

    private void InstallKeyboardHook()
    {
        if (_keyboardHookHandle != IntPtr.Zero) return;

        IntPtr hMod = NativeMethods.GetModuleHandle(null);
        _keyboardHookHandle = NativeMethods.SetWindowsHookEx(
            NativeMethods.WH_KEYBOARD_LL,
            _keyboardHookProc,
            hMod,
            0);

        if (_keyboardHookHandle == IntPtr.Zero)
        {
            int err = Marshal.GetLastWin32Error();
            AppLogger.Error($"Failed to install WH_KEYBOARD_LL hook for Copilot key (Win32 error {err}).");
        }
        else
        {
            AppLogger.Info("Installed WH_KEYBOARD_LL hook for hardware Copilot key (Win+Shift+F23).");
        }
    }

    private void UninstallKeyboardHook()
    {
        if (_keyboardHookHandle == IntPtr.Zero) return;

        NativeMethods.UnhookWindowsHookEx(_keyboardHookHandle);
        _keyboardHookHandle = IntPtr.Zero;
        _lWinDown = false;
        _rWinDown = false;
        _lShiftDown = false;
        _rShiftDown = false;
        _copilotKeyDown = false;
        _copilotHoldActive = false;
        _suppressNextF23KeyUp = false;
        _holdTimer.Stop();
        AppLogger.Info("Uninstalled WH_KEYBOARD_LL hook for Copilot key.");
    }

    private IntPtr KeyboardHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && _copilotKeyEnabled)
        {
            int msg = wParam.ToInt32();
            bool isKeyDown = msg == NativeMethods.WM_KEYDOWN || msg == NativeMethods.WM_SYSKEYDOWN;
            bool isKeyUp = msg == NativeMethods.WM_KEYUP || msg == NativeMethods.WM_SYSKEYUP;

            if (isKeyDown || isKeyUp)
            {
                var info = Marshal.PtrToStructure<NativeMethods.KBDLLHOOKSTRUCT>(lParam);

                // Ignore our own synthetic Start-menu suppression keystrokes.
                if (info.dwExtraInfo == (UIntPtr)(ulong)SuppressionExtraInfo.ToInt64())
                {
                    return NativeMethods.CallNextHookEx(_keyboardHookHandle, nCode, wParam, lParam);
                }

                // Track Win/Shift modifier transitions directly in the hook stream so
                // single-packet HID firmware reports (LWin+LShift+F23) are never missed.
                switch (info.vkCode)
                {
                    case NativeMethods.VK_LWIN:
                        _lWinDown = isKeyDown;
                        break;
                    case NativeMethods.VK_RWIN:
                        _rWinDown = isKeyDown;
                        break;
                    case NativeMethods.VK_LSHIFT:
                        _lShiftDown = isKeyDown;
                        break;
                    case NativeMethods.VK_RSHIFT:
                        _rShiftDown = isKeyDown;
                        break;
                }

                if (info.vkCode == NativeMethods.VK_F23)
                {
                    if (isKeyDown)
                    {
                        bool winDown =
                            _lWinDown || _rWinDown ||
                            (NativeMethods.GetAsyncKeyState(NativeMethods.VK_LWIN) & 0x8000) != 0 ||
                            (NativeMethods.GetAsyncKeyState(NativeMethods.VK_RWIN) & 0x8000) != 0;
                        bool shiftDown =
                            _lShiftDown || _rShiftDown ||
                            (NativeMethods.GetAsyncKeyState(NativeMethods.VK_LSHIFT) & 0x8000) != 0 ||
                            (NativeMethods.GetAsyncKeyState(NativeMethods.VK_RSHIFT) & 0x8000) != 0;

                        if (winDown && shiftDown)
                        {
                            if (!_copilotKeyDown)
                            {
                                _copilotKeyDown = true;
                                _copilotHoldActive = false;
                                _suppressNextF23KeyUp = true;

                                // Prevent Windows Explorer from opening the Start Menu when LWin is released.
                                NativeMethods.SendStartMenuSuppressionKey(SuppressionExtraInfo);

                                _dispatcher.BeginInvoke(DispatcherPriority.Normal, () =>
                                {
                                    if (_disposed || !_copilotKeyDown) return;
                                    _holdTimer.Stop();
                                    _holdTimer.Start();
                                });
                            }

                            // Swallow VK_F23 keydown (including key-repeat while held) so Windows Copilot does not launch.
                            return (IntPtr)1;
                        }
                    }
                    else if (isKeyUp && (_copilotKeyDown || _suppressNextF23KeyUp))
                    {
                        _copilotKeyDown = false;
                        _suppressNextF23KeyUp = false;

                        _dispatcher.BeginInvoke(DispatcherPriority.Normal, () =>
                        {
                            if (_disposed) return;
                            _holdTimer.Stop();
                            if (_copilotHoldActive)
                            {
                                _copilotHoldActive = false;
                                AppLogger.Info("Copilot key Push-to-Talk hold released.");
                                VoiceHoldReleased?.Invoke();
                            }
                            else
                            {
                                RaiseTriggeredOnUi("Copilot key tap (Win+Shift+F23)");
                            }
                        });

                        // Swallow VK_F23 keyup too.
                        return (IntPtr)1;
                    }
                }
            }
        }

        return NativeMethods.CallNextHookEx(_keyboardHookHandle, nCode, wParam, lParam);
    }

    private IntPtr WndProcHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == NativeMethods.WM_HOTKEY &&
            wParam.ToInt32() == NativeMethods.HOTKEY_ID_ALT_SHIFT_SPACE &&
            _customShortcutEnabled)
        {
            handled = true;
            RaiseTriggeredAsync(_activeShortcutDisplay);
        }

        return IntPtr.Zero;
    }

    private void RaiseTriggeredAsync(string source)
    {
        // Dispatch asynchronously so WH_KEYBOARD_LL / WndProc always returns immediately (<1ms).
        _dispatcher.BeginInvoke(DispatcherPriority.Normal, () =>
        {
            if (_disposed) return;
            RaiseTriggeredOnUi(source);
        });
    }

    private void RaiseTriggeredOnUi(string source)
    {
        // Debounce rapid double-triggers within 180ms.
        long now = Environment.TickCount64;
        long previous = Interlocked.Exchange(ref _lastTriggerTicks, now);
        if (now - previous < 180)
            return;

        AppLogger.Info($"Quick Ask triggered via {source}.");
        QuickAskTriggered?.Invoke();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        UninstallKeyboardHook();

        if (_hwnd != IntPtr.Zero && _customShortcutRegistered)
        {
            NativeMethods.UnregisterGlobalHotkey(_hwnd);
            _customShortcutRegistered = false;
        }

        if (_hwndSource is not null)
        {
            _hwndSource.RemoveHook(WndProcHook);
            _hwndSource = null;
        }
    }
}
