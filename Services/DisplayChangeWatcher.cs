using System.Runtime.InteropServices;

namespace ScreenSelector.Services;

/// <summary>
/// 通过 SetWindowSubclass 在主窗口上监听 WM_DISPLAYCHANGE / WM_DPICHANGED 系统消息，
/// 实时感知用户在 Windows 设置中修改分辨率、刷新率、缩放比例或屏幕布局。
/// </summary>
public sealed class DisplayChangeWatcher : IDisposable
{
    private const uint WM_DISPLAYCHANGE = 0x007E;
    private const uint WM_DPICHANGED = 0x02E0;
    private const uint WM_SETTINGCHANGE = 0x001A;
    private static readonly UIntPtr SubclassId = new(0x5353_4443); // "SSDC"

    private readonly IntPtr _hwnd;
    private readonly Action _onDisplayChanged;
    private readonly Action? _onThemeChanged;
    private readonly SubclassProc _subclassProc;
    private bool _disposed;

    public DisplayChangeWatcher(IntPtr hwnd, Action onDisplayChanged, Action? onThemeChanged = null)
    {
        _hwnd = hwnd;
        _onDisplayChanged = onDisplayChanged;
        _onThemeChanged = onThemeChanged;
        _subclassProc = WindowSubclassProc;

        SetWindowSubclass(_hwnd, _subclassProc, SubclassId, UIntPtr.Zero);
    }

    private IntPtr WindowSubclassProc(
        IntPtr hWnd,
        uint uMsg,
        IntPtr wParam,
        IntPtr lParam,
        UIntPtr uIdSubclass,
        UIntPtr dwRefData)
    {
        if (uMsg is WM_DISPLAYCHANGE or WM_DPICHANGED)
        {
            _onDisplayChanged();
        }
        else if (uMsg == WM_SETTINGCHANGE && lParam != IntPtr.Zero)
        {
            string? area = Marshal.PtrToStringUni(lParam);
            if (string.Equals(area, "DesktopDPIOverride", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(area, "AppliedDPI", StringComparison.OrdinalIgnoreCase))
            {
                _onDisplayChanged();
            }
            else if (string.Equals(area, "ImmersiveColorSet", StringComparison.OrdinalIgnoreCase))
            {
                _onThemeChanged?.Invoke();
            }
        }

        return DefSubclassProc(hWnd, uMsg, wParam, lParam);
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        if (_hwnd != IntPtr.Zero)
        {
            RemoveWindowSubclass(_hwnd, _subclassProc, SubclassId);
        }
    }

    private delegate IntPtr SubclassProc(
        IntPtr hWnd,
        uint uMsg,
        IntPtr wParam,
        IntPtr lParam,
        UIntPtr uIdSubclass,
        UIntPtr dwRefData);

    [DllImport("comctl32.dll")]
    private static extern bool SetWindowSubclass(
        IntPtr hWnd,
        SubclassProc pfnSubclass,
        UIntPtr uIdSubclass,
        UIntPtr dwRefData);

    [DllImport("comctl32.dll")]
    private static extern bool RemoveWindowSubclass(
        IntPtr hWnd,
        SubclassProc pfnSubclass,
        UIntPtr uIdSubclass);

    [DllImport("comctl32.dll")]
    private static extern IntPtr DefSubclassProc(
        IntPtr hWnd,
        uint uMsg,
        IntPtr wParam,
        IntPtr lParam);
}
