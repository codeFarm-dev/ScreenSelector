using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace ScreenSelector.Services;

/// <summary>
/// 零第三方依赖的 Win32 原生系统托盘图标服务（支持浅色/深色任务栏单色线条图标自适应、左键打开主窗口、右键弹出 Win11 风格飞出面板及 Explorer 重启恢复）。
/// </summary>
public sealed class TrayIconService : IDisposable
{
    private const uint WM_USER = 0x0400;
    private const uint WM_TRAYICON = WM_USER + 201;
    private const uint WM_LBUTTONUP = 0x0202;
    private const uint WM_LBUTTONDBLCLK = 0x0203;
    private const uint WM_RBUTTONUP = 0x0205;
    private const uint WM_CONTEXTMENU = 0x007B;
    private const uint WM_DESTROY = 0x0002;

    private const uint NIM_ADD = 0x00000000;
    private const uint NIM_MODIFY = 0x00000001;
    private const uint NIM_DELETE = 0x00000002;

    private const uint NIF_MESSAGE = 0x00000001;
    private const uint NIF_ICON = 0x00000002;
    private const uint NIF_TIP = 0x00000004;

    private const uint IMAGE_ICON = 1;
    private const uint LR_LOADFROMFILE = 0x00000010;
    private const uint LR_DEFAULTSIZE = 0x00000040;

    private const int SM_CXSMICON = 49;
    private const int SM_CYSMICON = 50;

    private const string WindowClassName = "ScreenSelector_TrayMessageWindow";
    private static readonly IntPtr HWND_MESSAGE = new(-3);

    private readonly Action _onShowFlyout;
    private readonly Action _onShowWindow;
    private readonly string _lightTaskbarIconPath;
    private readonly string _darkTaskbarIconPath;
    private readonly string _fallbackIconPath;
    private bool _isLightTaskbar;

    private readonly WndProcDelegate _wndProcDelegate;
    private IntPtr _hwnd;
    private IntPtr _hIcon;
    private uint _taskbarCreatedMsg;
    private bool _disposed;
    private bool _iconAdded;
    private long _lastClickTimestamp;

    public TrayIconService(
        string darkTaskbarIconPath,
        string lightTaskbarIconPath,
        string fallbackIconPath,
        Action onShowFlyout,
        Action onShowWindow)
    {
        _darkTaskbarIconPath = darkTaskbarIconPath;
        _lightTaskbarIconPath = lightTaskbarIconPath;
        _fallbackIconPath = fallbackIconPath;
        _onShowFlyout = onShowFlyout;
        _onShowWindow = onShowWindow;

        _wndProcDelegate = WndProc;
        CreateMessageWindow();
        LoadTrayIcon();
        AddTrayIcon();
    }

    private int _loadedIconSize;

    public void RefreshThemeIcon(bool forceReload = false)
    {
        if (_disposed || _hwnd == IntPtr.Zero)
            return;

        bool nowLight = IsSystemLightTaskbar();
        int nowSize = GetTaskbarSmallIconSize();
        if (!forceReload && nowLight == _isLightTaskbar && nowSize == _loadedIconSize && _hIcon != IntPtr.Zero)
            return;

        LoadTrayIcon();
        if (_iconAdded)
        {
            var nid = CreateNotifyIconData();
            Shell_NotifyIconW(NIM_MODIFY, ref nid);
        }
    }

    private static int GetTaskbarSmallIconSize()
    {
        try
        {
            IntPtr taskbarHwnd = FindWindowW("Shell_TrayWnd", null);
            uint dpi = taskbarHwnd != IntPtr.Zero ? GetDpiForWindow(taskbarHwnd) : GetDpiForSystem();
            if (dpi > 0)
            {
                int sz = GetSystemMetricsForDpi(SM_CXSMICON, dpi);
                if (sz > 0)
                    return sz;
            }
        }
        catch
        {
            // 回退到默认系统指标
        }
        return GetSystemMetrics(SM_CXSMICON);
    }

    private static bool IsSystemLightTaskbar()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", writable: false);
            var val = key?.GetValue("SystemUsesLightTheme");
            return val is int i && i == 1;
        }
        catch
        {
            return false;
        }
    }

    private void CreateMessageWindow()
    {
        _taskbarCreatedMsg = RegisterWindowMessageW("TaskbarCreated");

        var hInstance = GetModuleHandleW(null);
        var wc = new WNDCLASSEXW
        {
            cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProcDelegate),
            hInstance = hInstance,
            lpszClassName = WindowClassName
        };

        RegisterClassExW(ref wc);

        _hwnd = CreateWindowExW(
            0,
            WindowClassName,
            "ScreenSelectorTray",
            0,
            0, 0, 0, 0,
            HWND_MESSAGE,
            IntPtr.Zero,
            hInstance,
            IntPtr.Zero);
    }

    private void LoadTrayIcon()
    {
        if (_hIcon != IntPtr.Zero)
        {
            DestroyIcon(_hIcon);
            _hIcon = IntPtr.Zero;
        }

        _isLightTaskbar = IsSystemLightTaskbar();
        string preferredPath = _isLightTaskbar ? _lightTaskbarIconPath : _darkTaskbarIconPath;
        string pathToLoad = File.Exists(preferredPath) ? preferredPath : _fallbackIconPath;

        if (File.Exists(pathToLoad))
        {
            _loadedIconSize = GetTaskbarSmallIconSize();
            _hIcon = LoadImageW(IntPtr.Zero, pathToLoad, IMAGE_ICON, _loadedIconSize, _loadedIconSize, LR_LOADFROMFILE);
        }

        if (_hIcon == IntPtr.Zero)
        {
            _hIcon = LoadImageW(GetModuleHandleW(null), new IntPtr(32512), IMAGE_ICON, 0, 0, LR_DEFAULTSIZE);
        }
    }

    private void AddTrayIcon()
    {
        if (_hwnd == IntPtr.Zero)
            return;

        var nid = CreateNotifyIconData();
        _iconAdded = Shell_NotifyIconW(NIM_ADD, ref nid);
    }

    private void RemoveTrayIcon()
    {
        if (!_iconAdded || _hwnd == IntPtr.Zero)
            return;

        var nid = CreateNotifyIconData();
        Shell_NotifyIconW(NIM_DELETE, ref nid);
        _iconAdded = false;
    }

    private NOTIFYICONDATAW CreateNotifyIconData() => new()
    {
        cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATAW>(),
        hWnd = _hwnd,
        uID = 1,
        uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP,
        uCallbackMessage = WM_TRAYICON,
        hIcon = _hIcon,
        szTip = "ScreenSelector - 多屏快切"
    };

    private IntPtr WndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg == _taskbarCreatedMsg && _taskbarCreatedMsg != 0)
        {
            AddTrayIcon();
            return IntPtr.Zero;
        }

        if (msg == WM_TRAYICON)
        {
            uint mouseMsg = (uint)(lParam.ToInt64() & 0xFFFF);
            if (mouseMsg is WM_LBUTTONUP or WM_RBUTTONUP or WM_CONTEXTMENU)
            {
                // 抑制同一次右键点击连发 WM_RBUTTONUP + WM_CONTEXTMENU 导致的重复切换
                long now = System.Diagnostics.Stopwatch.GetTimestamp();
                if (_lastClickTimestamp != 0 &&
                    System.Diagnostics.Stopwatch.GetElapsedTime(_lastClickTimestamp).TotalMilliseconds < 120)
                {
                    return IntPtr.Zero;
                }

                _lastClickTimestamp = now;
                _onShowFlyout();
                return IntPtr.Zero;
            }
        }
        else if (msg == WM_DESTROY)
        {
            RemoveTrayIcon();
        }

        return DefWindowProcW(hWnd, msg, wParam, lParam);
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        RemoveTrayIcon();

        if (_hwnd != IntPtr.Zero)
        {
            DestroyWindow(_hwnd);
            _hwnd = IntPtr.Zero;
        }

        if (_hIcon != IntPtr.Zero)
        {
            DestroyIcon(_hIcon);
            _hIcon = IntPtr.Zero;
        }
    }

    private delegate IntPtr WndProcDelegate(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEXW
    {
        public uint cbSize;
        public uint style;
        public IntPtr lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public IntPtr hInstance;
        public IntPtr hIcon;
        public IntPtr hCursor;
        public IntPtr hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
        public IntPtr hIconSm;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATAW
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public IntPtr hIcon;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szTip;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern ushort RegisterClassExW(ref WNDCLASSEXW lpwcx);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateWindowExW(
        uint dwExStyle, string lpClassName, string lpWindowName, uint dwStyle,
        int x, int y, int nWidth, int nHeight,
        IntPtr hWndParent, IntPtr hMenu, IntPtr hInstance, IntPtr lpParam);

    [DllImport("user32.dll")]
    private static extern IntPtr DefWindowProcW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool DestroyWindow(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessageW(string lpString);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr LoadImageW(IntPtr hInst, string lpszName, uint uType, int cxDesired, int cyDesired, uint fuLoad);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr LoadImageW(IntPtr hInst, IntPtr lpszName, uint uType, int cxDesired, int cyDesired, uint fuLoad);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr hIcon);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetricsForDpi(int nIndex, uint dpi);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForSystem();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowW(string? lpClassName, string? lpWindowName);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandleW(string? lpModuleName);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern bool Shell_NotifyIconW(uint dwMessage, ref NOTIFYICONDATAW lpData);
}
