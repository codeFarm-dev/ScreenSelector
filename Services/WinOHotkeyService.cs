using System.Diagnostics;
using System.Runtime.InteropServices;

namespace ScreenSelector.Services;

/// <summary>
/// 全局 Win+O 低级键盘钩子服务：
/// - 按住 Win 并按 O：打开多屏快切菜单
/// - 保持 Win 不放，再次按 O：按顺序向下切换选中项
/// - 松开 Win：提交并执行当前选中项（同时屏蔽单按 Win 弹出的开始菜单）
/// - 按 Esc：取消并关闭菜单
/// </summary>
public sealed class WinOHotkeyService : IDisposable
{
    private const int WH_KEYBOARD_LL = 13;
    private const int WM_KEYDOWN = 0x0100;
    private const int WM_KEYUP = 0x0101;
    private const int WM_SYSKEYDOWN = 0x0104;
    private const int WM_SYSKEYUP = 0x0105;

    private const uint VK_LWIN = 0x5B;
    private const uint VK_RWIN = 0x5C;
    private const uint VK_ESCAPE = 0x1B;
    private const uint VK_UNASSIGNED = 0xE8; // 用于抑制松开 Win 时弹出开始菜单

    private const uint KEYEVENTF_KEYUP = 0x0002;
    private const uint LLKHF_INJECTED = 0x10;

    private readonly Action _onCyclePressed;
    private readonly Action _onCommitRequested;
    private readonly Action _onCancelRequested;

    private readonly LowLevelKeyboardProc _hookProc;
    private IntPtr _hookId;
    private bool _disposed;

    private volatile uint _targetVk = 'O';
    private bool _leftWinDown;
    private bool _rightWinDown;
    private bool _targetKeyDown;
    private bool _sessionActive;

    public bool IsSessionActive => _sessionActive;

    public string CurrentLetter => ((char)_targetVk).ToString();

    public void SetTargetLetter(string letter)
    {
        if (!string.IsNullOrWhiteSpace(letter))
        {
            char ch = char.ToUpperInvariant(letter.Trim()[0]);
            if (ch is >= 'A' and <= 'Z')
            {
                _targetVk = ch;
                _targetKeyDown = false;
            }
        }
    }

    public WinOHotkeyService(
        Action onCyclePressed,
        Action onCommitRequested,
        Action onCancelRequested)
    {
        _onCyclePressed = onCyclePressed;
        _onCommitRequested = onCommitRequested;
        _onCancelRequested = onCancelRequested;

        _hookProc = HookCallback;
        using var curProcess = Process.GetCurrentProcess();
        using var curModule = curProcess.MainModule!;
        _hookId = SetWindowsHookExW(WH_KEYBOARD_LL, _hookProc, GetModuleHandleW(curModule.ModuleName), 0);
    }

    public void EndSessionSilently()
    {
        _sessionActive = false;
    }

    private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && lParam != IntPtr.Zero)
        {
            var kbd = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);

            // 忽略我们自己注入的抑制键
            if ((kbd.flags & LLKHF_INJECTED) != 0 && kbd.vkCode == VK_UNASSIGNED)
            {
                return CallNextHookEx(_hookId, nCode, wParam, lParam);
            }

            int msg = wParam.ToInt32();
            bool isKeyDown = msg is WM_KEYDOWN or WM_SYSKEYDOWN;
            bool isKeyUp = msg is WM_KEYUP or WM_SYSKEYUP;

            if (kbd.vkCode == VK_LWIN)
            {
                if (isKeyDown) _leftWinDown = true;
                else if (isKeyUp)
                {
                    _leftWinDown = false;
                    HandleWinKeyReleased();
                }
            }
            else if (kbd.vkCode == VK_RWIN)
            {
                if (isKeyDown) _rightWinDown = true;
                else if (isKeyUp)
                {
                    _rightWinDown = false;
                    HandleWinKeyReleased();
                }
            }
            else if (kbd.vkCode == _targetVk)
            {
                if (isKeyDown)
                {
                    bool winHeld = _leftWinDown || _rightWinDown;
                    if (winHeld)
                    {
                        if (!_targetKeyDown)
                        {
                            _targetKeyDown = true;
                            _sessionActive = true;
                            _onCyclePressed();
                        }
                        // 拦截 Win+目标键，避免触发系统默认行为
                        return new IntPtr(1);
                    }
                }
                else if (isKeyUp)
                {
                    _targetKeyDown = false;
                    if (_sessionActive)
                    {
                        return new IntPtr(1);
                    }
                }
            }
            else if (kbd.vkCode == VK_ESCAPE && isKeyDown && _sessionActive)
            {
                _sessionActive = false;
                SuppressStartMenu();
                _onCancelRequested();
                return new IntPtr(1);
            }
        }

        return CallNextHookEx(_hookId, nCode, wParam, lParam);
    }

    private void HandleWinKeyReleased()
    {
        if (!_leftWinDown && !_rightWinDown && _sessionActive)
        {
            _sessionActive = false;
            SuppressStartMenu();
            _onCommitRequested();
        }
    }

    private static void SuppressStartMenu()
    {
        // 在 Win 键释放前注入一个未分配的虚拟按键事件，防止松开 Win 误弹出开始菜单
        keybd_event((byte)VK_UNASSIGNED, 0, 0, UIntPtr.Zero);
        keybd_event((byte)VK_UNASSIGNED, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        if (_hookId != IntPtr.Zero)
        {
            UnhookWindowsHookEx(_hookId);
            _hookId = IntPtr.Zero;
        }
    }

    private delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct KBDLLHOOKSTRUCT
    {
        public uint vkCode;
        public uint scanCode;
        public uint flags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookExW(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandleW(string? lpModuleName);

    [DllImport("user32.dll")]
    private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);
}
