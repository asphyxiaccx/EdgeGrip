using System.Diagnostics;
using System.Runtime.InteropServices;
using EdgeGrip.App.Native;
using EdgeGrip.Core;

namespace EdgeGrip.App.Services;

internal interface IInputHookSink
{
    BrakeResult OnHookMouseMove(PointI rawCursor, long timestampMs);
    bool OnHookMouseButtonDown(ModifierButton button, PointI cursor, long timestampMs);
    bool OnHookMouseButtonUp(ModifierButton button, PointI cursor, long timestampMs);
    void OnHookMiddleButtonDown(PointI cursor, long timestampMs);
    void OnHookMouseWheel(PointI cursor, long timestampMs);
    bool OnHookEscapePressed(long timestampMs);
    bool OnHookPauseHotkeyPressed();
}

internal sealed class InputHookService : IDisposable
{
    private readonly IInputHookSink _sink;
    private readonly Win32Native.HookProc _mouseProc;
    private readonly Win32Native.HookProc _keyboardProc;

    private nint _mouseHook;
    private nint _keyboardHook;
    private bool _pauseChordDown;
    private int _disposed;

    public InputHookService(IInputHookSink sink)
    {
        _sink = sink ?? throw new ArgumentNullException(nameof(sink));
        _mouseProc = MouseHookCallback;
        _keyboardProc = KeyboardHookCallback;
    }

    public static long GetMonotonicMs() =>
        (Stopwatch.GetTimestamp() * 1000L) / Stopwatch.Frequency;

    public void Install()
    {
        if (Volatile.Read(ref _disposed) != 0)
            throw new ObjectDisposedException(nameof(InputHookService));

        nint hMod = Win32Native.GetModuleHandle(null);
        if (_mouseHook == nint.Zero)
        {
            _mouseHook = Win32Native.SetWindowsHookEx(Win32Native.WH_MOUSE_LL, _mouseProc, hMod, 0);
        }

        if (_keyboardHook == nint.Zero)
        {
            _keyboardHook = Win32Native.SetWindowsHookEx(Win32Native.WH_KEYBOARD_LL, _keyboardProc, hMod, 0);
        }
    }

    public static bool IsKeyboardModifierActive(ModifierTrigger trigger)
    {
        bool ctrl = Win32Native.IsKeyDown(Win32Native.VK_CONTROL);
        bool alt = Win32Native.IsKeyDown(Win32Native.VK_MENU);
        bool win = Win32Native.IsKeyDown(Win32Native.VK_LWIN) || Win32Native.IsKeyDown(Win32Native.VK_RWIN);

        return trigger switch
        {
            ModifierTrigger.Alt => alt && !ctrl && !win,
            ModifierTrigger.Win => win && !ctrl && !alt,
            ModifierTrigger.CtrlAlt => ctrl && alt && !win,
            _ => false
        };
    }

    public static void ApplyEdgeBrakeCursor(PointI adjustedCursor)
    {
        Win32Native.SetCursorPos(adjustedCursor.X, adjustedCursor.Y);
    }

    public static void SendMenuSuppressionDummyKey()
    {
        var inputs = new Win32Native.INPUT[2];
        inputs[0] = new Win32Native.INPUT
        {
            type = Win32Native.INPUT_KEYBOARD,
            u = new Win32Native.INPUTUNION
            {
                ki = new Win32Native.KEYBDINPUT
                {
                    wVk = (ushort)Win32Native.VK_MENU_MASK_DUMMY,
                    wScan = 0,
                    dwFlags = 0,
                    time = 0,
                    dwExtraInfo = Win32Native.EDGEGRIP_MAGIC
                }
            }
        };
        inputs[1] = new Win32Native.INPUT
        {
            type = Win32Native.INPUT_KEYBOARD,
            u = new Win32Native.INPUTUNION
            {
                ki = new Win32Native.KEYBDINPUT
                {
                    wVk = (ushort)Win32Native.VK_MENU_MASK_DUMMY,
                    wScan = 0,
                    dwFlags = Win32Native.KEYEVENTF_KEYUP,
                    time = 0,
                    dwExtraInfo = Win32Native.EDGEGRIP_MAGIC
                }
            }
        };

        _ = Win32Native.SendInput(2, inputs, Marshal.SizeOf<Win32Native.INPUT>());
    }

    public static void SendClickReplay(ModifierButton button, PointI replayPoint)
    {
        uint downFlag;
        uint upFlag;
        uint mouseData = 0;

        switch (button)
        {
            case ModifierButton.Left:
                downFlag = Win32Native.MOUSEEVENTF_LEFTDOWN;
                upFlag = Win32Native.MOUSEEVENTF_LEFTUP;
                break;
            case ModifierButton.Right:
                downFlag = Win32Native.MOUSEEVENTF_RIGHTDOWN;
                upFlag = Win32Native.MOUSEEVENTF_RIGHTUP;
                break;
            case ModifierButton.XButton1:
                downFlag = Win32Native.MOUSEEVENTF_XDOWN;
                upFlag = Win32Native.MOUSEEVENTF_XUP;
                mouseData = Win32Native.XBUTTON1;
                break;
            case ModifierButton.XButton2:
                downFlag = Win32Native.MOUSEEVENTF_XDOWN;
                upFlag = Win32Native.MOUSEEVENTF_XUP;
                mouseData = Win32Native.XBUTTON2;
                break;
            default:
                return;
        }

        bool needMove = !Win32Native.GetCursorPos(out Win32Native.POINT cur) ||
                        cur.X != replayPoint.X ||
                        cur.Y != replayPoint.Y;

        int count = needMove ? 3 : 2;
        var inputs = new Win32Native.INPUT[count];
        int idx = 0;

        if (needMove)
        {
            int vLeft = Win32Native.GetSystemMetrics(Win32Native.SM_XVIRTUALSCREEN);
            int vTop = Win32Native.GetSystemMetrics(Win32Native.SM_YVIRTUALSCREEN);
            int vWidth = Math.Max(1, Win32Native.GetSystemMetrics(Win32Native.SM_CXVIRTUALSCREEN));
            int vHeight = Math.Max(1, Win32Native.GetSystemMetrics(Win32Native.SM_CYVIRTUALSCREEN));

            int absX = Math.Clamp(
                (int)Math.Round((replayPoint.X - vLeft) * 65535.0 / Math.Max(1, vWidth - 1)),
                0,
                65535);
            int absY = Math.Clamp(
                (int)Math.Round((replayPoint.Y - vTop) * 65535.0 / Math.Max(1, vHeight - 1)),
                0,
                65535);

            inputs[idx++] = new Win32Native.INPUT
            {
                type = Win32Native.INPUT_MOUSE,
                u = new Win32Native.INPUTUNION
                {
                    mi = new Win32Native.MOUSEINPUT
                    {
                        dx = absX,
                        dy = absY,
                        mouseData = 0,
                        dwFlags = Win32Native.MOUSEEVENTF_MOVE | Win32Native.MOUSEEVENTF_ABSOLUTE | Win32Native.MOUSEEVENTF_VIRTUALDESK,
                        time = 0,
                        dwExtraInfo = Win32Native.EDGEGRIP_MAGIC
                    }
                }
            };
        }

        inputs[idx++] = new Win32Native.INPUT
        {
            type = Win32Native.INPUT_MOUSE,
            u = new Win32Native.INPUTUNION
            {
                mi = new Win32Native.MOUSEINPUT
                {
                    dx = 0,
                    dy = 0,
                    mouseData = mouseData,
                    dwFlags = downFlag,
                    time = 0,
                    dwExtraInfo = Win32Native.EDGEGRIP_MAGIC
                }
            }
        };

        inputs[idx] = new Win32Native.INPUT
        {
            type = Win32Native.INPUT_MOUSE,
            u = new Win32Native.INPUTUNION
            {
                mi = new Win32Native.MOUSEINPUT
                {
                    dx = 0,
                    dy = 0,
                    mouseData = mouseData,
                    dwFlags = upFlag,
                    time = 0,
                    dwExtraInfo = Win32Native.EDGEGRIP_MAGIC
                }
            }
        };

        _ = Win32Native.SendInput((uint)count, inputs, Marshal.SizeOf<Win32Native.INPUT>());
    }

    private nint MouseHookCallback(int nCode, nint wParam, nint lParam)
    {
        if (nCode < 0 || Volatile.Read(ref _disposed) != 0)
            return Win32Native.CallNextHookEx(_mouseHook, nCode, wParam, lParam);

        try
        {
            Win32Native.MSLLHOOKSTRUCT ms = Marshal.PtrToStructure<Win32Native.MSLLHOOKSTRUCT>(lParam);

            // Never intercept EdgeGrip's own injected SendInput events
            if (ms.dwExtraInfo == Win32Native.EDGEGRIP_MAGIC)
                return Win32Native.CallNextHookEx(_mouseHook, nCode, wParam, lParam);

            int msg = unchecked((int)wParam.ToInt64());
            var cursor = new PointI(ms.pt.X, ms.pt.Y);
            long nowMs = GetMonotonicMs();

            switch (msg)
            {
                case Win32Native.WM_MOUSEMOVE:
                {
                    // Ignore SetCursorPos / injected moves to prevent re-entrancy in edge braking
                    if ((ms.flags & Win32Native.LLMHF_INJECTED) != 0)
                        return Win32Native.CallNextHookEx(_mouseHook, nCode, wParam, lParam);

                    BrakeResult brake = _sink.OnHookMouseMove(cursor, nowMs);
                    if (brake.Applied)
                    {
                        ApplyEdgeBrakeCursor(brake.AdjustedCursor);
                        return (nint)1;
                    }
                    break;
                }

                case Win32Native.WM_LBUTTONDOWN:
                    if (_sink.OnHookMouseButtonDown(ModifierButton.Left, cursor, nowMs))
                        return (nint)1;
                    break;

                case Win32Native.WM_LBUTTONUP:
                    if (_sink.OnHookMouseButtonUp(ModifierButton.Left, cursor, nowMs))
                        return (nint)1;
                    break;

                case Win32Native.WM_RBUTTONDOWN:
                    if (_sink.OnHookMouseButtonDown(ModifierButton.Right, cursor, nowMs))
                        return (nint)1;
                    break;

                case Win32Native.WM_RBUTTONUP:
                    if (_sink.OnHookMouseButtonUp(ModifierButton.Right, cursor, nowMs))
                        return (nint)1;
                    break;

                case Win32Native.WM_XBUTTONDOWN:
                {
                    ModifierButton? xBtn = ExtractXButton(ms.mouseData);
                    if (xBtn.HasValue && _sink.OnHookMouseButtonDown(xBtn.Value, cursor, nowMs))
                        return (nint)1;
                    break;
                }

                case Win32Native.WM_XBUTTONUP:
                {
                    ModifierButton? xBtn = ExtractXButton(ms.mouseData);
                    if (xBtn.HasValue && _sink.OnHookMouseButtonUp(xBtn.Value, cursor, nowMs))
                        return (nint)1;
                    break;
                }

                case Win32Native.WM_MBUTTONDOWN:
                    _sink.OnHookMiddleButtonDown(cursor, nowMs);
                    break;

                case Win32Native.WM_MOUSEWHEEL:
                case Win32Native.WM_MOUSEHWHEEL:
                    _sink.OnHookMouseWheel(cursor, nowMs);
                    break;
            }
        }
        catch
        {
            // Never allow exceptions to escape a Win32 low-level hook callback
        }

        return Win32Native.CallNextHookEx(_mouseHook, nCode, wParam, lParam);
    }

    private nint KeyboardHookCallback(int nCode, nint wParam, nint lParam)
    {
        if (nCode < 0 || Volatile.Read(ref _disposed) != 0)
            return Win32Native.CallNextHookEx(_keyboardHook, nCode, wParam, lParam);

        try
        {
            Win32Native.KBDLLHOOKSTRUCT kb = Marshal.PtrToStructure<Win32Native.KBDLLHOOKSTRUCT>(lParam);

            if (kb.dwExtraInfo == Win32Native.EDGEGRIP_MAGIC)
                return Win32Native.CallNextHookEx(_keyboardHook, nCode, wParam, lParam);

            int msg = unchecked((int)wParam.ToInt64());
            bool isKeyDown = msg == Win32Native.WM_KEYDOWN || msg == Win32Native.WM_SYSKEYDOWN;
            bool isKeyUp = msg == Win32Native.WM_KEYUP || msg == Win32Native.WM_SYSKEYUP;

            if (kb.vkCode == Win32Native.VK_E)
            {
                bool ctrl = Win32Native.IsKeyDown(Win32Native.VK_CONTROL);
                bool alt = Win32Native.IsKeyDown(Win32Native.VK_MENU);
                bool shift = Win32Native.IsKeyDown(Win32Native.VK_SHIFT);
                bool win = Win32Native.IsKeyDown(Win32Native.VK_LWIN) || Win32Native.IsKeyDown(Win32Native.VK_RWIN);

                if (isKeyDown && ctrl && alt && shift && !win)
                {
                    if (!_pauseChordDown)
                    {
                        _pauseChordDown = true;
                        _sink.OnHookPauseHotkeyPressed();
                    }
                    return (nint)1;
                }

                if (isKeyUp && _pauseChordDown)
                {
                    _pauseChordDown = false;
                    return (nint)1;
                }
            }
            else if (_pauseChordDown &&
                     isKeyUp &&
                     kb.vkCode is Win32Native.VK_CONTROL or Win32Native.VK_LCONTROL or Win32Native.VK_RCONTROL
                         or Win32Native.VK_MENU or Win32Native.VK_LMENU or Win32Native.VK_RMENU
                         or Win32Native.VK_SHIFT or Win32Native.VK_LSHIFT or Win32Native.VK_RSHIFT)
            {
                _pauseChordDown = false;
            }

            if (isKeyDown && kb.vkCode == Win32Native.VK_ESCAPE)
            {
                if (_sink.OnHookEscapePressed(GetMonotonicMs()))
                    return (nint)1;
            }
        }
        catch
        {
            // Never allow exceptions to escape a Win32 low-level hook callback
        }

        return Win32Native.CallNextHookEx(_keyboardHook, nCode, wParam, lParam);
    }

    private static ModifierButton? ExtractXButton(uint mouseData)
    {
        ushort xBtn = (ushort)(mouseData >> 16);
        return xBtn switch
        {
            Win32Native.XBUTTON1 => ModifierButton.XButton1,
            Win32Native.XBUTTON2 => ModifierButton.XButton2,
            _ => null
        };
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        if (_mouseHook != nint.Zero)
        {
            Win32Native.UnhookWindowsHookEx(_mouseHook);
            _mouseHook = nint.Zero;
        }

        if (_keyboardHook != nint.Zero)
        {
            Win32Native.UnhookWindowsHookEx(_keyboardHook);
            _keyboardHook = nint.Zero;
        }
    }
}
