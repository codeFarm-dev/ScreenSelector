using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.UI;
using Microsoft.UI.Composition;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.Win32;
using ScreenSelector.Models;
using ScreenSelector.Services;
using Windows.Graphics;
using Windows.UI;
using Windows.UI.ViewManagement;
using WinRT;
using WinRT.Interop;

namespace ScreenSelector;

/// <summary>
/// 仿 Windows 11 投影（Win+P）菜单样式的系统托盘右键弹出面板。
/// </summary>
public sealed partial class TrayFlyoutWindow : Window
{
    private const int DWMWA_TRANSITIONS_FORCEDISABLED = 3;
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWCP_ROUND = 2;
    private const uint WM_NCACTIVATE = 0x0086;
    private static readonly UIntPtr SubclassId = new(0x5353_464C); // "SSFL"
    private const int FlyoutWidth = 316;

    private readonly AppWindow _appWindow;
    private readonly IntPtr _hwnd;
    private readonly SubclassProc _subclassProc;
    private bool _subclassRemoved;
    private DesktopAcrylicController? _acrylicController;
    private MicaController? _micaFallbackController;
    private SystemBackdropConfiguration? _backdropConfig;
    private readonly Func<List<DisplayMonitor>> _getMonitors;
    private readonly Func<List<DisplayProfile>> _getProfiles;
    private readonly Action<string> _onSelectOnlyMonitor;
    private readonly Action _onExtend;
    private readonly Action _onSecondOnly;
    private readonly Action _onPrimaryOnly;
    private readonly Action<DisplayProfile> _onApplyProfile;
    private readonly Action _onShowMainWindow;
    private readonly Action _onScreenOff;
    private readonly Action _onExit;

    private bool _allowClose;
    private bool _isShowing;
    private bool _isSwitcherMode;
    private bool _isSystemDark = true;
    private List<DisplayMonitor> _lastMonitors = [];
    private List<DisplayProfile> _lastProfiles = [];
    private int _highlightedIndex = -1;
    private Action<int>? _onSwitcherItemClicked;

    // 弹出/关闭非线性动画状态（仿 Windows 11 控制中心 / 快速设置 Fluent Cubic-Bezier 曲线）
    private bool _isAnimating;
    private bool _isClosingAnimation;
    private long _animationStartTimestamp;
    private double _animationDurationMs;
    private int _animationTargetX;
    private int _animationRestY;
    private int _animationStartY;
    private int _animationEndY;
    private int _animationCurrentY;
    private Action? _onCloseAnimationCompleted;
    private readonly TranslateTransform _contentSlideTransform = new();
    private const double OpenAnimationDurationMs = 240.0;
    private const double CloseAnimationDurationMs = 150.0;
    private const double OpenSlideDistanceLogical = 60.0;
    private const double CloseSlideDistanceLogical = 68.0;
    private const double ContentParallaxLogical = 8.0;

    // 失焦自动隐藏防抖时间戳，避免点击托盘图标时“先失焦隐藏、再立刻重新弹出”
    private long _lastDeactivatedHideTimestamp;
    private const double DeactivationSuppressMs = 250.0;

    public TrayFlyoutWindow(
        Func<List<DisplayMonitor>> getMonitors,
        Func<List<DisplayProfile>> getProfiles,
        Action<string> onSelectOnlyMonitor,
        Action onExtend,
        Action onSecondOnly,
        Action onPrimaryOnly,
        Action<DisplayProfile> onApplyProfile,
        Action onShowMainWindow,
        Action onScreenOff,
        Action onExit)
    {
        InitializeComponent();

        _getMonitors = getMonitors;
        _getProfiles = getProfiles;
        _onSelectOnlyMonitor = onSelectOnlyMonitor;
        _onExtend = onExtend;
        _onSecondOnly = onSecondOnly;
        _onPrimaryOnly = onPrimaryOnly;
        _onApplyProfile = onApplyProfile;
        _onShowMainWindow = onShowMainWindow;
        _onScreenOff = onScreenOff;
        _onExit = onExit;

        _hwnd = WindowNative.GetWindowHandle(this);
        var windowId = Win32Interop.GetWindowIdFromWindow(_hwnd);
        _appWindow = AppWindow.GetFromWindowId(windowId);
        _appWindow.IsShownInSwitchers = false;

        if (_appWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsResizable = false;
            presenter.IsMinimizable = false;
            presenter.IsMaximizable = false;
            presenter.IsAlwaysOnTop = true;
            // 保留 Win11 原生 1px 抗锯齿 DWM 边框与柔和阴影，仅移除标题栏（避免 XAML 边框与 DWM 圆角裁剪冲突产生毛刺）
            presenter.SetBorderAndTitleBar(true, false);
        }

        // 启用 Win11 原生 8px 圆角，并关闭 DWM 默认开关窗过渡动画（避免自定义下滑收起结束后被 DWM 额外定格淡出 ~150ms）
        int cornerPref = DWMWCP_ROUND;
        DwmSetWindowAttribute(_hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref cornerPref, sizeof(int));
        int disableTransitions = 1;
        DwmSetWindowAttribute(_hwnd, DWMWA_TRANSITIONS_FORCEDISABLED, ref disableTransitions, sizeof(int));

        // 挂载原生 Windows 11 亚克力毛玻璃（Thin Acrylic）材质（与 Win11 任务栏/快速设置/Win+P 投影菜单一致的实时半透明效果），
        // 并保持 IsInputActive=true 确保非激活状态（如 Win+O）也始终保持半透明
        OuterBorder.RenderTransform = _contentSlideTransform;
        _subclassProc = WindowSubclassProc;
        SetWindowSubclass(_hwnd, _subclassProc, SubclassId, UIntPtr.Zero);
        SetupAcrylicBackdrop();
        RefreshSystemTheme();

        _appWindow.Closing += (_, args) =>
        {
            if (!_allowClose)
            {
                args.Cancel = true;
                HideFlyout();
            }
        };

        Closed += (_, _) =>
        {
            RemoveSubclass();
            DisposeBackdrop();
        };
        Activated += TrayFlyoutWindow_Activated;
    }

    private void SetupAcrylicBackdrop()
    {
        _backdropConfig = new SystemBackdropConfiguration
        {
            IsInputActive = true
        };

        if (DesktopAcrylicController.IsSupported())
        {
            _acrylicController = new DesktopAcrylicController
            {
                Kind = DesktopAcrylicKind.Thin
            };
            _acrylicController.AddSystemBackdropTarget(this.As<ICompositionSupportsSystemBackdrop>());
            _acrylicController.SetSystemBackdropConfiguration(_backdropConfig);
        }
        else if (MicaController.IsSupported())
        {
            _micaFallbackController = new MicaController
            {
                Kind = MicaKind.Base
            };
            _micaFallbackController.AddSystemBackdropTarget(this.As<ICompositionSupportsSystemBackdrop>());
            _micaFallbackController.SetSystemBackdropConfiguration(_backdropConfig);
        }
    }

    /// <summary>
    /// 与 Windows 状态栏/任务栏（SystemUsesLightTheme）保持一致的亮暗色规则，实时同步 XAML、DWM 边框与毛玻璃材质主题。
    /// </summary>
    public void RefreshSystemTheme()
    {
        bool isDark = IsSystemDarkTaskbar();
        bool changed = isDark != _isSystemDark;
        _isSystemDark = isDark;

        OuterBorder.RequestedTheme = isDark ? ElementTheme.Dark : ElementTheme.Light;

        int useDark = isDark ? 1 : 0;
        DwmSetWindowAttribute(_hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref useDark, sizeof(int));

        if (_backdropConfig != null)
        {
            _backdropConfig.Theme = isDark ? SystemBackdropTheme.Dark : SystemBackdropTheme.Light;
        }

        if (_acrylicController != null)
        {
            // 调优为贴近 Win11 任务栏 / 快速设置 / Win+P 面板的实时半透明毛玻璃参数
            if (isDark)
            {
                _acrylicController.TintColor = Color.FromArgb(255, 32, 32, 32);
                _acrylicController.TintOpacity = 0.42f;
                _acrylicController.LuminosityOpacity = 0.72f;
                _acrylicController.FallbackColor = Color.FromArgb(255, 32, 32, 32);
            }
            else
            {
                _acrylicController.TintColor = Color.FromArgb(255, 248, 248, 248);
                _acrylicController.TintOpacity = 0.38f;
                _acrylicController.LuminosityOpacity = 0.76f;
                _acrylicController.FallbackColor = Color.FromArgb(255, 243, 243, 243);
            }
        }

        if (changed && _appWindow.IsVisible && (_lastMonitors.Count > 0 || _lastProfiles.Count > 0))
        {
            BuildMenuItems(_lastMonitors, _lastProfiles);
        }
    }

    private static bool IsSystemDarkTaskbar()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", writable: false);
            var val = key?.GetValue("SystemUsesLightTheme");
            return !(val is int i && i == 1);
        }
        catch
        {
            return Application.Current.RequestedTheme == ApplicationTheme.Dark;
        }
    }

    private static Color GetSystemAccentColor(bool isDark)
    {
        try
        {
            var uiSettings = new UISettings();
            return uiSettings.GetColorValue(isDark ? UIColorType.AccentLight2 : UIColorType.AccentDark1);
        }
        catch
        {
            return isDark
                ? Color.FromArgb(255, 96, 205, 255)
                : Color.FromArgb(255, 0, 103, 192);
        }
    }

    private static Brush GetPrimaryTextBrush(bool isDark) => new SolidColorBrush(
        isDark ? Color.FromArgb(255, 255, 255, 255) : Color.FromArgb(228, 0, 0, 0));

    private static Brush GetSecondaryTextBrush(bool isDark) => new SolidColorBrush(
        isDark ? Color.FromArgb(197, 255, 255, 255) : Color.FromArgb(158, 0, 0, 0));

    private static Brush GetSubtleHoverBrush(bool isDark) => new SolidColorBrush(
        isDark ? Color.FromArgb(15, 255, 255, 255) : Color.FromArgb(9, 0, 0, 0));

    private static Brush GetSubtlePressedBrush(bool isDark) => new SolidColorBrush(
        isDark ? Color.FromArgb(10, 255, 255, 255) : Color.FromArgb(6, 0, 0, 0));

    private static Brush GetControlStrokeBrush(bool isDark) => new SolidColorBrush(
        isDark ? Color.FromArgb(18, 255, 255, 255) : Color.FromArgb(15, 0, 0, 0));

    private IntPtr WindowSubclassProc(
        IntPtr hWnd,
        uint uMsg,
        IntPtr wParam,
        IntPtr lParam,
        UIntPtr uIdSubclass,
        UIntPtr dwRefData)
    {
        if (uMsg == WM_NCACTIVATE)
        {
            // 保持 DWM 非客户区阴影与细边框处于“激活”视觉状态，避免点击外部失焦收起时阴影先突然变淡再开始下滑
            return DefSubclassProc(hWnd, uMsg, new IntPtr(1), lParam);
        }

        return DefSubclassProc(hWnd, uMsg, wParam, lParam);
    }

    private void RemoveSubclass()
    {
        if (!_subclassRemoved && _hwnd != IntPtr.Zero)
        {
            _subclassRemoved = true;
            RemoveWindowSubclass(_hwnd, _subclassProc, SubclassId);
        }
    }

    private void DisposeBackdrop()
    {
        _acrylicController?.Dispose();
        _acrylicController = null;
        _micaFallbackController?.Dispose();
        _micaFallbackController = null;
        _backdropConfig = null;
    }

    public void ToggleAtTray()
    {
        if (_appWindow.IsVisible && !_isClosingAnimation)
        {
            HideFlyout();
            return;
        }

        if (_lastDeactivatedHideTimestamp != 0)
        {
            double elapsedMs = Stopwatch.GetElapsedTime(_lastDeactivatedHideTimestamp).TotalMilliseconds;
            _lastDeactivatedHideTimestamp = 0;
            if (elapsedMs < DeactivationSuppressMs)
            {
                return;
            }
        }

        ShowAtTray();
    }

    public void ShowAtTray()
    {
        _isSwitcherMode = false;
        _highlightedIndex = -1;
        _onSwitcherItemClicked = null;
        _lastDeactivatedHideTimestamp = 0;
        FooterButtonsGrid.Visibility = Visibility.Visible;
        SwitcherHintText.Visibility = Visibility.Collapsed;

        List<DisplayMonitor> monitors;
        try
        {
            monitors = _getMonitors();
        }
        catch
        {
            monitors = [];
        }

        List<DisplayProfile> profiles;
        try
        {
            profiles = _getProfiles();
        }
        catch
        {
            profiles = [];
        }

        RefreshSystemTheme();
        _lastMonitors = monitors;
        _lastProfiles = profiles;
        BuildMenuItems(monitors, profiles);

        double dpiScale = GetDpiScale();
        var (physicalW, physicalH) = MeasureFlyoutPhysicalSize(monitors, profiles, dpiScale);

        GetCursorPos(out var pt);
        var workArea = GetWorkAreaAtPoint(pt);

        int margin = (int)Math.Round(10 * dpiScale);
        int x = Math.Clamp(pt.X - physicalW / 2, workArea.Left + margin, Math.Max(workArea.Left + margin, workArea.Right - physicalW - margin));
        int y = Math.Clamp(pt.Y - physicalH - margin, workArea.Top + margin, Math.Max(workArea.Top + margin, workArea.Bottom - physicalH - margin));

        _isShowing = true;
        ShowWithSlideUpAnimation(x, y, physicalW, physicalH, dpiScale, activateWindow: true);
        _isShowing = false;
    }

    /// <summary>
    /// Win+O 快捷切换模式：在指定显示器的工作区右下角显示面板，并高亮指定索引项。
    /// </summary>
    public void ShowCenteredOnMonitor(
        int workLeft,
        int workTop,
        int workRight,
        int workBottom,
        uint monitorDpi,
        List<DisplayMonitor> monitors,
        List<DisplayProfile> profiles,
        int highlightedIndex,
        string hotkeyLetter = "O",
        Action<int>? onItemClicked = null)
    {
        _isSwitcherMode = true;
        _highlightedIndex = highlightedIndex;
        _onSwitcherItemClicked = onItemClicked;
        _lastMonitors = monitors;
        _lastProfiles = profiles;

        FooterButtonsGrid.Visibility = Visibility.Collapsed;
        SwitcherHintText.Text = $"按住 Win，按 {hotkeyLetter} 切换 · 松开 Win 执行 · Esc 取消";
        SwitcherHintText.Visibility = Visibility.Visible;

        RefreshSystemTheme();
        BuildMenuItems(monitors, profiles);
        OuterBorder.UpdateLayout();

        double dpiScale = monitorDpi > 0 ? monitorDpi / 96.0 : GetDpiScale();
        var (physicalW, physicalH) = MeasureFlyoutPhysicalSize(monitors, profiles, dpiScale);

        int margin = (int)Math.Round(12 * dpiScale);
        int x = Math.Max(workLeft + margin, workRight - physicalW - margin);
        int y = Math.Max(workTop + margin, workBottom - physicalH - margin);

        _isShowing = true;
        ShowWithSlideUpAnimation(x, y, physicalW, physicalH, dpiScale, activateWindow: false);
        _isShowing = false;
    }

    private void ShowWithSlideUpAnimation(int targetX, int targetY, int physicalW, int physicalH, double dpiScale, bool activateWindow)
    {
        bool wasVisible = _appWindow.IsVisible;
        int prevY = _isAnimating ? _animationCurrentY : targetY;
        StopSlideAnimation(resetVisuals: false);

        int slidePx = (int)Math.Round(OpenSlideDistanceLogical * dpiScale);
        _animationTargetX = targetX;
        _animationRestY = targetY;
        // 若正在关闭途中被重新唤出，从当前位置平滑折返；否则从下方滑出
        _animationStartY = wasVisible && prevY > targetY ? prevY : targetY + slidePx;
        _animationEndY = targetY;
        _animationCurrentY = _animationStartY;
        _animationDurationMs = OpenAnimationDurationMs;
        _isClosingAnimation = false;
        _onCloseAnimationCompleted = null;

        OuterBorder.Opacity = 1.0;
        _contentSlideTransform.Y = ContentParallaxLogical;
        _appWindow.MoveAndResize(new RectInt32(targetX, _animationStartY, physicalW, physicalH));
        _appWindow.Show();

        if (activateWindow)
        {
            Activate();
            SetForegroundWindow(_hwnd);
        }

        _animationStartTimestamp = Stopwatch.GetTimestamp();
        _isAnimating = true;
        CompositionTarget.Rendering += OnAnimationFrame;
    }

    private void StartSlideDownAnimation(Action onCompleted)
    {
        if (!_appWindow.IsVisible)
        {
            onCompleted();
            return;
        }

        if (_isClosingAnimation)
        {
            _onCloseAnimationCompleted = onCompleted;
            return;
        }

        int currentY = _isAnimating ? _animationCurrentY : _appWindow.Position.Y;
        int currentX = _isAnimating ? _animationTargetX : _appWindow.Position.X;

        double closeSlidePx = Math.Round(CloseSlideDistanceLogical * GetDpiScale());

        StopSlideAnimation(resetVisuals: false);

        _animationTargetX = currentX;
        _animationStartY = currentY;
        _animationEndY = (_animationRestY != 0 ? _animationRestY : currentY) + (int)Math.Round(closeSlidePx);
        _animationCurrentY = currentY;
        _animationDurationMs = CloseAnimationDurationMs;
        _isClosingAnimation = true;
        _onCloseAnimationCompleted = onCompleted;

        _animationStartTimestamp = Stopwatch.GetTimestamp();
        _isAnimating = true;
        CompositionTarget.Rendering += OnAnimationFrame;
    }

    private void OnAnimationFrame(object? sender, object e)
    {
        if (!_isAnimating)
            return;

        double elapsedMs = Stopwatch.GetElapsedTime(_animationStartTimestamp).TotalMilliseconds;
        double progress = Math.Clamp(elapsedMs / _animationDurationMs, 0.0, 1.0);

        double eased;
        if (_isClosingAnimation)
        {
            // Win11 控制中心收起曲线：Fluent Accelerate cubic-bezier(0.4, 0.0, 1.0, 0.4)，全程加速向下收回并在最高速瞬间隐藏，零停顿
            eased = EvaluateCubicBezier(0.4, 0.0, 1.0, 0.4, progress);
            _contentSlideTransform.Y = ContentParallaxLogical * 0.5 * eased;
        }
        else
        {
            // Win11 控制中心唤出曲线：Fluent FastOutSlowIn cubic-bezier(0.1, 0.9, 0.2, 1.0)，起步利落、末段丝滑缓停
            eased = EvaluateCubicBezier(0.1, 0.9, 0.2, 1.0, progress);
            _contentSlideTransform.Y = ContentParallaxLogical * (1.0 - eased);
        }

        int currentY = _animationStartY + (int)Math.Round((_animationEndY - _animationStartY) * eased);
        _animationCurrentY = currentY;
        SetWindowPos(_hwnd, IntPtr.Zero, _animationTargetX, currentY, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_NOSENDCHANGING);

        if (progress >= 1.0)
        {
            bool wasClosing = _isClosingAnimation;
            var completedCallback = _onCloseAnimationCompleted;
            int finalY = _animationEndY;

            StopSlideAnimation(resetVisuals: !wasClosing);

            if (wasClosing)
            {
                completedCallback?.Invoke();
            }
            else
            {
                SetWindowPos(_hwnd, IntPtr.Zero, _animationTargetX, finalY, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_NOSENDCHANGING);
                OuterBorder.Opacity = 1.0;
                _contentSlideTransform.Y = 0;
            }
        }
    }

    private static double EvaluateCubicBezier(double x1, double y1, double x2, double y2, double t)
    {
        if (t <= 0.0) return 0.0;
        if (t >= 1.0) return 1.0;

        // 二分法稳定求解 x(u) = t（对于 x1=0.1, x2=0.2 等大斜率 Fluent 曲线绝对收敛无震荡）
        double lo = 0.0, hi = 1.0, u = t;
        for (int i = 0; i < 12; i++)
        {
            u = 0.5 * (lo + hi);
            double inv = 1.0 - u;
            double x = 3.0 * inv * inv * u * x1 + 3.0 * inv * u * u * x2 + u * u * u;
            if (x < t)
                lo = u;
            else
                hi = u;
        }

        double invU = 1.0 - u;
        return 3.0 * invU * invU * u * y1 + 3.0 * invU * u * u * y2 + u * u * u;
    }

    private void StopSlideAnimation(bool resetVisuals = true)
    {
        if (_isAnimating)
        {
            _isAnimating = false;
            CompositionTarget.Rendering -= OnAnimationFrame;
        }

        _isClosingAnimation = false;
        _onCloseAnimationCompleted = null;

        if (resetVisuals)
        {
            OuterBorder.Opacity = 1.0;
            _contentSlideTransform.Y = 0;
        }
    }

    public void UpdateHighlightedIndex(int highlightedIndex)
    {
        if (!_isSwitcherMode || _highlightedIndex == highlightedIndex)
            return;

        _highlightedIndex = highlightedIndex;
        BuildMenuItems(_lastMonitors, _lastProfiles);
    }

    private (int PhysicalW, int PhysicalH) MeasureFlyoutPhysicalSize(
        List<DisplayMonitor> monitors,
        List<DisplayProfile> profiles,
        double dpiScale)
    {
        const int maxVisibleMonitors = 5;
        bool needScroll = monitors.Count > maxVisibleMonitors;
        MonitorsScrollViewer.VerticalScrollBarVisibility = needScroll
            ? ScrollBarVisibility.Auto
            : ScrollBarVisibility.Disabled;

        const int maxVisibleProfiles = 5;
        bool hasProfiles = profiles.Count > 0;
        bool needProfileScroll = profiles.Count > maxVisibleProfiles;
        ProfilesContainer.Visibility = hasProfiles ? Visibility.Visible : Visibility.Collapsed;
        ProfilesScrollViewer.VerticalScrollBarVisibility = needProfileScroll
            ? ScrollBarVisibility.Auto
            : ScrollBarVisibility.Disabled;

        // 直接测量真实 XAML 元素尺寸，确保 1~5 台显示器绝不出现滚动条，超过 5 台固定高度仅列表滚动
        var available = new Windows.Foundation.Size(FlyoutWidth, double.PositiveInfinity);
        HeaderBorder.Measure(available);
        MonitorsSection.Measure(available);
        ModesContainer.Measure(available);
        FooterBorder.Measure(available);

        double monitorListHeight = MonitorsSection.DesiredSize.Height;
        if (needScroll)
        {
            double avgRowHeight = monitors.Count > 0 ? monitorListHeight / monitors.Count : 56;
            monitorListHeight = avgRowHeight * maxVisibleMonitors + 4;
            MonitorsScrollViewer.MaxHeight = monitorListHeight;
        }
        else
        {
            MonitorsScrollViewer.MaxHeight = double.PositiveInfinity;
        }

        double profilesHeight = 0;
        if (hasProfiles)
        {
            ProfilesSection.Measure(available);
            double rawListH = ProfilesSection.DesiredSize.Height;
            if (needProfileScroll)
            {
                double avgProfileH = profiles.Count > 0 ? rawListH / profiles.Count : 56;
                ProfilesScrollViewer.MaxHeight = avgProfileH * maxVisibleProfiles + 4;
            }
            else
            {
                ProfilesScrollViewer.MaxHeight = double.PositiveInfinity;
            }

            ProfilesContainer.Measure(available);
            profilesHeight = ProfilesContainer.DesiredSize.Height;
        }

        double logicalHeight =
            HeaderBorder.DesiredSize.Height +
            monitorListHeight +
            ModesContainer.DesiredSize.Height +
            profilesHeight +
            FooterBorder.DesiredSize.Height +
            2; // DPI 取整安全余量

        return ((int)Math.Round(FlyoutWidth * dpiScale), (int)Math.Ceiling(logicalHeight * dpiScale));
    }

    public void HideFlyout()
    {
        StartSlideDownAnimation(() =>
        {
            _appWindow.Hide();
            OuterBorder.Opacity = 1.0;
            _contentSlideTransform.Y = 0;
        });
    }

    public void CloseWithAnimation()
    {
        StartSlideDownAnimation(ForceClose);
    }

    public void ForceClose()
    {
        StopSlideAnimation();
        _allowClose = true;
        Close();
    }

    private void TrayFlyoutWindow_Activated(object sender, WindowActivatedEventArgs args)
    {
        if (!_isSwitcherMode && !_isShowing && args.WindowActivationState == WindowActivationState.Deactivated)
        {
            if (_appWindow.IsVisible && !_isClosingAnimation)
            {
                _lastDeactivatedHideTimestamp = Stopwatch.GetTimestamp();
                HideFlyout();
            }
        }
    }

    private void OuterBorder_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Escape)
        {
            HideFlyout();
            e.Handled = true;
        }
    }

    private void BuildMenuItems(List<DisplayMonitor> monitors, List<DisplayProfile> profiles)
    {
        MonitorsSection.Children.Clear();
        ModesSection.Children.Clear();
        ProfilesSection.Children.Clear();

        int enabledCount = monitors.Count(m => m.IsEnabled);
        var primaryMon = DisplayService.ResolvePrimaryMonitor(monitors);
        var secondMon = DisplayService.ResolveSecondMonitor(monitors, primaryMon);

        // 上侧：所有已连接显示器列表
        if (monitors.Count == 0)
        {
            MonitorsSection.Children.Add(new TextBlock
            {
                Text = "未检测到已连接的显示器",
                FontSize = 13,
                Margin = new Thickness(14, 12, 14, 12),
                Foreground = GetSecondaryTextBrush(_isSystemDark)
            });
        }
        else
        {
            for (int i = 0; i < monitors.Count; i++)
            {
                var mon = monitors[i];
                int itemIndex = i;
                bool isOnlyActive = mon.IsEnabled && enabledCount == 1;
                string subtitle = mon.ResolutionText + (isOnlyActive ? " · 当前仅显示" : (mon.IsEnabled ? " · 已启用" : " · 已断开"));
                var key = mon.Key;
                bool isSelected = _isSwitcherMode ? (itemIndex == _highlightedIndex) : isOnlyActive;

                var item = CreateFlyoutItem(
                    glyph: "\uE7F4",
                    title: $"{mon.DisplayNumber}. {mon.FriendlyName}",
                    subtitle: subtitle,
                    isSelected: isSelected,
                    isEnabled: true,
                    onClick: () =>
                    {
                        if (_isSwitcherMode && _onSwitcherItemClicked != null)
                        {
                            _onSwitcherItemClicked(itemIndex);
                            return;
                        }
                        HideFlyout();
                        _onSelectOnlyMonitor(key);
                    });
                MonitorsSection.Children.Add(item);
            }
        }

        // 中间：已保存的自定义配置（位于单屏列表与扩展/仅第二屏/仅主屏之间）
        ProfilesContainer.Visibility = profiles.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        var activeMonitors = monitors.Where(m => m.IsEnabled).ToList();
        var activeKeySet = activeMonitors.Select(m => m.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);

        int profileStartIndex = monitors.Count;
        for (int i = 0; i < profiles.Count; i++)
        {
            var profile = profiles[i];
            int itemIndex = profileStartIndex + i;
            bool isMatch = IsProfileCurrentlyActive(profile, activeMonitors, activeKeySet);
            bool hasConnectedMatch = profile.Entries.Any(entry => monitors.Any(m => m.Key == entry.Key));
            bool isSelected = _isSwitcherMode ? (_highlightedIndex == itemIndex) : isMatch;
            string subtitle = $"{profile.Entries.Count} 台屏幕" + (isMatch ? " · 当前使用" : "");

            var capturedProfile = profile;
            ProfilesSection.Children.Add(CreateFlyoutItem(
                glyph: "\uE74E",
                title: profile.Name,
                subtitle: subtitle,
                isSelected: isSelected,
                isEnabled: hasConnectedMatch,
                onClick: () =>
                {
                    if (_isSwitcherMode && _onSwitcherItemClicked != null)
                    {
                        _onSwitcherItemClicked(itemIndex);
                        return;
                    }
                    HideFlyout();
                    _onApplyProfile(capturedProfile);
                }));
        }

        // 下侧：扩展、仅第二屏幕、仅主屏幕（使用 Segoe Fluent Icons 仿 Win11 系统投影菜单双屏图标）
        bool isExtend = enabledCount >= 2;
        bool isOnlyPrimary = enabledCount == 1 && primaryMon != null && primaryMon.IsEnabled;
        bool isOnlySecond = enabledCount == 1 && !isOnlyPrimary && secondMon != null && secondMon.IsEnabled;

        int extendIndex = monitors.Count + profiles.Count;
        int secondIndex = extendIndex + 1;
        int primaryIndex = extendIndex + 2;

        bool extendSelected = _isSwitcherMode ? (_highlightedIndex == extendIndex) : isExtend;
        bool secondSelected = _isSwitcherMode ? (_highlightedIndex == secondIndex) : isOnlySecond;
        bool primarySelected = _isSwitcherMode ? (_highlightedIndex == primaryIndex) : isOnlyPrimary;

        ModesSection.Children.Add(CreateFlyoutItem(
            iconElement: CreateProjectionPairIcon(leftActive: true, rightActive: true, extendSelected, monitors.Count >= 2),
            title: "扩展",
            subtitle: null,
            isSelected: extendSelected,
            isEnabled: monitors.Count >= 2,
            onClick: () =>
            {
                if (_isSwitcherMode && _onSwitcherItemClicked != null)
                {
                    _onSwitcherItemClicked(extendIndex);
                    return;
                }
                HideFlyout();
                _onExtend();
            }));

        ModesSection.Children.Add(CreateFlyoutItem(
            iconElement: CreateProjectionPairIcon(leftActive: false, rightActive: true, secondSelected, secondMon != null),
            title: "仅第二屏幕",
            subtitle: null,
            isSelected: secondSelected,
            isEnabled: secondMon != null,
            onClick: () =>
            {
                if (_isSwitcherMode && _onSwitcherItemClicked != null)
                {
                    _onSwitcherItemClicked(secondIndex);
                    return;
                }
                HideFlyout();
                _onSecondOnly();
            }));

        ModesSection.Children.Add(CreateFlyoutItem(
            iconElement: CreateProjectionPairIcon(leftActive: true, rightActive: false, primarySelected, primaryMon != null),
            title: "仅主屏幕",
            subtitle: null,
            isSelected: primarySelected,
            isEnabled: primaryMon != null,
            onClick: () =>
            {
                if (_isSwitcherMode && _onSwitcherItemClicked != null)
                {
                    _onSwitcherItemClicked(primaryIndex);
                    return;
                }
                HideFlyout();
                _onPrimaryOnly();
            }));

        // Win+O 模式下如果选中的是超出可视行的显示器或配置，自动滚动到可视范围内
        if (_isSwitcherMode && _highlightedIndex >= 0 && _highlightedIndex < MonitorsSection.Children.Count)
        {
            var child = MonitorsSection.Children[_highlightedIndex];
            if (child is FrameworkElement fe)
            {
                fe.StartBringIntoView();
            }
        }
        else if (_isSwitcherMode && _highlightedIndex >= profileStartIndex && _highlightedIndex < extendIndex)
        {
            int pIdx = _highlightedIndex - profileStartIndex;
            if (pIdx >= 0 && pIdx < ProfilesSection.Children.Count)
            {
                var child = ProfilesSection.Children[pIdx];
                if (child is FrameworkElement fe)
                {
                    fe.StartBringIntoView();
                }
            }
        }
    }

    private static bool IsProfileCurrentlyActive(
        DisplayProfile profile,
        List<DisplayMonitor> activeMonitors,
        HashSet<string> activeKeySet)
    {
        if (profile.Entries.Count == 0 || profile.Entries.Count != activeMonitors.Count)
            return false;

        if (!profile.Entries.All(e => activeKeySet.Contains(e.Key)))
            return false;

        var primaryMon = activeMonitors.FirstOrDefault(m => m.IsPrimary);
        var profilePrimary = profile.Entries.FirstOrDefault(e => e.IsPrimary);
        if (primaryMon != null && profilePrimary != null &&
            !string.Equals(primaryMon.Key, profilePrimary.Key, StringComparison.OrdinalIgnoreCase))
            return false;

        const int posTolerance = 4;
        foreach (var entry in profile.Entries)
        {
            var mon = activeMonitors.FirstOrDefault(m => string.Equals(m.Key, entry.Key, StringComparison.OrdinalIgnoreCase));
            if (mon == null)
                return false;
            if (Math.Abs(mon.X - entry.X) > posTolerance || Math.Abs(mon.Y - entry.Y) > posTolerance)
                return false;
        }

        return true;
    }

    private FrameworkElement CreateProjectionPairIcon(
        bool leftActive,
        bool rightActive,
        bool isSelected,
        bool isEnabled)
    {
        var accentBrush = new SolidColorBrush(GetSystemAccentColor(_isSystemDark));
        var primaryText = GetPrimaryTextBrush(_isSystemDark);
        var secondaryText = GetSecondaryTextBrush(_isSystemDark);

        var activeBrush = isSelected ? accentBrush : (isEnabled ? primaryText : secondaryText);
        var fontFamily = new FontFamily("Segoe Fluent Icons");

        var pair = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 2,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(4, 0, 0, 0)
        };

        // 左侧：主屏幕（DeviceLaptopNoPic E7F8）
        pair.Children.Add(new FontIcon
        {
            FontFamily = fontFamily,
            Glyph = "\uE7F8",
            FontSize = 15,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = activeBrush,
            Opacity = leftActive ? 1.0 : 0.28
        });

        // 右侧：第二屏幕（TVMonitor E7F4）
        pair.Children.Add(new FontIcon
        {
            FontFamily = fontFamily,
            Glyph = "\uE7F4",
            FontSize = 15,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = activeBrush,
            Opacity = rightActive ? 1.0 : 0.28
        });

        return pair;
    }

    private FrameworkElement CreateFlyoutItem(
        string glyph,
        string title,
        string? subtitle,
        bool isSelected,
        bool isEnabled,
        Action onClick)
    {
        var accentBrush = new SolidColorBrush(GetSystemAccentColor(_isSystemDark));
        var primaryText = GetPrimaryTextBrush(_isSystemDark);
        var secondaryText = GetSecondaryTextBrush(_isSystemDark);

        var icon = new FontIcon
        {
            FontFamily = new FontFamily("Segoe Fluent Icons"),
            Glyph = glyph,
            FontSize = 18,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(6, 0, 0, 0),
            Foreground = isSelected ? accentBrush : (isEnabled ? primaryText : secondaryText)
        };

        return CreateFlyoutItem(icon, title, subtitle, isSelected, isEnabled, onClick);
    }

    private FrameworkElement CreateFlyoutItem(
        FrameworkElement iconElement,
        string title,
        string? subtitle,
        bool isSelected,
        bool isEnabled,
        Action onClick)
    {
        bool isDark = _isSystemDark;
        var accentColor = GetSystemAccentColor(isDark);
        var accentBrush = new SolidColorBrush(accentColor);
        var primaryText = GetPrimaryTextBrush(isDark);
        var secondaryText = GetSecondaryTextBrush(isDark);
        var subtleHoverBg = GetSubtleHoverBrush(isDark);
        var subtlePressedBg = GetSubtlePressedBrush(isDark);
        var transparentBrush = new SolidColorBrush(Colors.Transparent);

        // 原生 Windows 11 Mica 菜单项：通透半透明 Fluent 层次，严格跟随任务栏亮暗色与系统主题色
        var selectedNormalBg = new SolidColorBrush(Color.FromArgb(
            (byte)(isDark ? 40 : 24), accentColor.R, accentColor.G, accentColor.B));
        var selectedHoverBg = new SolidColorBrush(Color.FromArgb(
            (byte)(isDark ? 56 : 36), accentColor.R, accentColor.G, accentColor.B));
        var selectedPressedBg = new SolidColorBrush(Color.FromArgb(
            (byte)(isDark ? 30 : 18), accentColor.R, accentColor.G, accentColor.B));
        var selectedSubtleBorder = GetControlStrokeBrush(isDark);

        var rowGrid = new Grid { ColumnSpacing = 12, IsHitTestVisible = false };
        rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(40) });
        rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        // 左侧图标
        iconElement.HorizontalAlignment = HorizontalAlignment.Center;
        iconElement.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(iconElement, 0);
        rowGrid.Children.Add(iconElement);

        // 中间标题与副标题
        var textStack = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Spacing = 1
        };
        textStack.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 13.5,
            FontWeight = Microsoft.UI.Text.FontWeights.Normal,
            Foreground = isEnabled ? primaryText : secondaryText,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        if (!string.IsNullOrEmpty(subtitle))
        {
            textStack.Children.Add(new TextBlock
            {
                Text = subtitle,
                FontSize = 11.5,
                Foreground = secondaryText,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
        }
        Grid.SetColumn(textStack, 1);
        rowGrid.Children.Add(textStack);

        // 右侧选中勾号（始终占位，仅切换 Opacity 避免切换选中项时行高/布局抖动）
        var checkIcon = new FontIcon
        {
            Glyph = "\uE73E",
            FontSize = 12.5,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(4, 0, 4, 0),
            Foreground = accentBrush,
            Opacity = isSelected ? 1.0 : 0.0
        };
        Grid.SetColumn(checkIcon, 2);
        rowGrid.Children.Add(checkIcon);

        // 原生 D2D Rectangle 渲染柔和圆角底色（5px 圆角与 8px 窗口圆角、6px 内边距形成同心圆角）
        var itemBackdrop = new Microsoft.UI.Xaml.Shapes.Rectangle
        {
            Fill = isSelected ? selectedNormalBg : transparentBrush,
            Stroke = isSelected ? selectedSubtleBorder : transparentBrush,
            StrokeThickness = 1,
            RadiusX = 5,
            RadiusY = 5,
            UseLayoutRounding = true,
            IsHitTestVisible = false
        };

        // 左侧 Win11 原生 3px 主题色胶囊选中指示条（始终占位仅切 Opacity 防抖动）
        var indicator = new Microsoft.UI.Xaml.Shapes.Rectangle
        {
            Width = 3,
            Height = subtitle != null ? 22 : 16,
            RadiusX = 1.5,
            RadiusY = 1.5,
            Fill = accentBrush,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(3, 0, 0, 0),
            Opacity = isSelected ? 1.0 : 0.0,
            IsHitTestVisible = false
        };

        rowGrid.Margin = new Thickness(10, 0, 10, 0);

        var container = new Grid
        {
            Height = subtitle != null ? 54 : 40,
            Background = transparentBrush,
            UseLayoutRounding = true,
            Opacity = isEnabled ? 1.0 : 0.45
        };
        container.Children.Add(itemBackdrop);
        container.Children.Add(rowGrid);
        container.Children.Add(indicator);

        if (isEnabled)
        {
            bool isHovered = false;
            container.PointerEntered += (_, _) =>
            {
                isHovered = true;
                itemBackdrop.Fill = isSelected ? selectedHoverBg : subtleHoverBg;
            };
            container.PointerExited += (_, _) =>
            {
                isHovered = false;
                itemBackdrop.Fill = isSelected ? selectedNormalBg : transparentBrush;
            };
            container.PointerPressed += (_, e) =>
            {
                itemBackdrop.Fill = isSelected ? selectedPressedBg : subtlePressedBg;
                e.Handled = true;
            };
            container.PointerReleased += (_, e) =>
            {
                itemBackdrop.Fill = isSelected
                    ? (isHovered ? selectedHoverBg : selectedNormalBg)
                    : (isHovered ? subtleHoverBg : transparentBrush);
                e.Handled = true;
                onClick();
            };
        }

        return container;
    }

    private void FooterBtn_PointerEntered(object sender, PointerRoutedEventArgs e)
    {
        if (sender is not Border b)
            return;

        b.Background = GetSubtleHoverBrush(_isSystemDark);
    }

    private void FooterBtn_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (sender is not Border b)
            return;

        b.Background = new SolidColorBrush(Colors.Transparent);
    }

    private void FooterBtn_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (sender is not Border b)
            return;

        b.Background = GetSubtlePressedBrush(_isSystemDark);
        e.Handled = true;
    }

    private void ShowMainWindowBtn_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        FooterBtn_PointerExited(sender, e);
        e.Handled = true;
        HideFlyout();
        _onShowMainWindow();
    }

    private void ScreenOffBtn_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        FooterBtn_PointerExited(sender, e);
        e.Handled = true;
        HideFlyout();
        _onScreenOff();
    }

    private void ExitBtn_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        FooterBtn_PointerExited(sender, e);
        e.Handled = true;
        HideFlyout();
        _onExit();
    }

    private double GetDpiScale()
    {
        uint dpi = GetDpiForWindow(_hwnd);
        return dpi > 0 ? dpi / 96.0 : 1.0;
    }

    private static RECT GetWorkAreaAtPoint(POINT pt)
    {
        IntPtr hMon = MonitorFromPoint(pt, 2 /* MONITOR_DEFAULTTONEAREST */);
        var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (GetMonitorInfoW(hMon, ref info))
        {
            return info.rcWork;
        }
        return new RECT { Left = 0, Top = 0, Right = 1920, Bottom = 1040 };
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOZORDER = 0x0004;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_NOSENDCHANGING = 0x0400;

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

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(POINT pt, uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfoW(IntPtr hMonitor, ref MONITORINFO lpmi);
}
