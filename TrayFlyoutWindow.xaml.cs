using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using ScreenSelector.Models;
using ScreenSelector.Services;
using Windows.Graphics;
using Windows.UI;
using WinRT.Interop;

namespace ScreenSelector;

/// <summary>
/// 仿 Windows 11 投影（Win+P）菜单样式的系统托盘右键弹出面板。
/// </summary>
public sealed partial class TrayFlyoutWindow : Window
{
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWCP_ROUND = 2;
    private const int FlyoutWidth = 316;

    private readonly AppWindow _appWindow;
    private readonly IntPtr _hwnd;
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
    private List<DisplayMonitor> _lastMonitors = [];
    private List<DisplayProfile> _lastProfiles = [];
    private int _highlightedIndex = -1;
    private Action<int>? _onSwitcherItemClicked;

    // 弹出/关闭滑入滑出动画状态（仿 Win+P 投影菜单从下往上滑入、从上往下滑出）
    private bool _isAnimating;
    private bool _isClosingAnimation;
    private long _animationStartTimestamp;
    private double _animationDurationMs;
    private int _animationTargetX;
    private int _animationRestY;
    private int _animationStartY;
    private int _animationEndY;
    private int _animationCurrentY;
    private double _animationStartOpacity;
    private double _animationEndOpacity;
    private double _animationSlidePx;
    private Action? _onCloseAnimationCompleted;
    private const double OpenAnimationDurationMs = 220.0;
    private const double CloseAnimationDurationMs = 170.0;
    private const double AnimationSlideDistanceLogical = 48.0;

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
            presenter.SetBorderAndTitleBar(false, false);
            presenter.IsResizable = false;
            presenter.IsMinimizable = false;
            presenter.IsMaximizable = false;
            presenter.IsAlwaysOnTop = true;
        }

        // 启用 Win11 原生圆角
        int cornerPref = DWMWCP_ROUND;
        DwmSetWindowAttribute(_hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref cornerPref, sizeof(int));

        _appWindow.Closing += (_, args) =>
        {
            if (!_allowClose)
            {
                args.Cancel = true;
                HideFlyout();
            }
        };

        Activated += TrayFlyoutWindow_Activated;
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

        BuildMenuItems(monitors, profiles);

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
        StopSlideAnimation();

        int slidePx = (int)Math.Round(AnimationSlideDistanceLogical * dpiScale);
        _animationSlidePx = slidePx;
        _animationTargetX = targetX;
        _animationRestY = targetY;
        _animationStartY = targetY + slidePx;
        _animationEndY = targetY;
        _animationCurrentY = _animationStartY;
        _animationStartOpacity = 0.0;
        _animationEndOpacity = 1.0;
        _animationDurationMs = OpenAnimationDurationMs;
        _isClosingAnimation = false;
        _onCloseAnimationCompleted = null;

        OuterBorder.Opacity = 0.0;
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
        double currentOpacity = OuterBorder.Opacity;

        double slidePx = _animationSlidePx > 0
            ? _animationSlidePx
            : Math.Round(AnimationSlideDistanceLogical * GetDpiScale());

        StopSlideAnimation(resetOpacity: false);

        _animationTargetX = currentX;
        _animationStartY = currentY;
        _animationEndY = (_animationRestY != 0 ? _animationRestY : currentY) + (int)Math.Round(slidePx);
        _animationCurrentY = currentY;
        _animationStartOpacity = currentOpacity;
        _animationEndOpacity = 0.0;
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
        double opacityProgress;
        if (_isClosingAnimation)
        {
            // Cubic Ease-In：起步轻快、向下收起顺滑
            eased = progress * progress * progress;
            opacityProgress = Math.Clamp(elapsedMs / (_animationDurationMs * 0.85), 0.0, 1.0);
        }
        else
        {
            // Quartic Ease-Out：起步迅速、落位柔和（仿 Windows 11 原生 Win+P 投影菜单）
            double inv = 1.0 - progress;
            eased = 1.0 - inv * inv * inv * inv;
            opacityProgress = Math.Clamp(elapsedMs / (_animationDurationMs * 0.65), 0.0, 1.0);
        }

        int currentY = _animationStartY + (int)Math.Round((_animationEndY - _animationStartY) * eased);
        _animationCurrentY = currentY;
        SetWindowPos(_hwnd, IntPtr.Zero, _animationTargetX, currentY, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
        OuterBorder.Opacity = _animationStartOpacity + (_animationEndOpacity - _animationStartOpacity) * opacityProgress;

        if (progress >= 1.0)
        {
            bool wasClosing = _isClosingAnimation;
            var completedCallback = _onCloseAnimationCompleted;
            int finalY = _animationEndY;

            StopSlideAnimation(resetOpacity: !wasClosing);

            if (wasClosing)
            {
                completedCallback?.Invoke();
            }
            else
            {
                SetWindowPos(_hwnd, IntPtr.Zero, _animationTargetX, finalY, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
                OuterBorder.Opacity = 1.0;
            }
        }
    }

    private void StopSlideAnimation(bool resetOpacity = true)
    {
        if (_isAnimating)
        {
            _isAnimating = false;
            CompositionTarget.Rendering -= OnAnimationFrame;
        }

        _isClosingAnimation = false;
        _onCloseAnimationCompleted = null;

        if (resetOpacity)
        {
            OuterBorder.Opacity = 1.0;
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
        var available = new Windows.Foundation.Size(FlyoutWidth - 2, double.PositiveInfinity);
        HeaderBorder.Measure(available);
        MonitorsSection.Measure(available);
        ModesContainer.Measure(available);
        FooterBorder.Measure(available);

        double monitorListHeight = MonitorsSection.DesiredSize.Height;
        if (needScroll)
        {
            double avgRowHeight = monitors.Count > 0 ? monitorListHeight / monitors.Count : 58;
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
            6; // OuterBorder 边框 + DPI 取整余量，避免末行下边框被分割线裁切

        return ((int)Math.Round(FlyoutWidth * dpiScale), (int)Math.Ceiling(logicalHeight * dpiScale));
    }

    public void HideFlyout()
    {
        StartSlideDownAnimation(() =>
        {
            _appWindow.Hide();
            OuterBorder.Opacity = 1.0;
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
                Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"]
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

    private static FrameworkElement CreateProjectionPairIcon(
        bool leftActive,
        bool rightActive,
        bool isSelected,
        bool isEnabled)
    {
        var accentBrush = (Brush)Application.Current.Resources["AccentFillColorDefaultBrush"];
        var primaryText = (Brush)Application.Current.Resources["TextFillColorPrimaryBrush"];
        var secondaryText = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"];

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

    private static FrameworkElement CreateFlyoutItem(
        string glyph,
        string title,
        string? subtitle,
        bool isSelected,
        bool isEnabled,
        Action onClick)
    {
        var accentBrush = (Brush)Application.Current.Resources["AccentFillColorDefaultBrush"];
        var primaryText = (Brush)Application.Current.Resources["TextFillColorPrimaryBrush"];
        var secondaryText = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"];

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

    private static FrameworkElement CreateFlyoutItem(
        FrameworkElement iconElement,
        string title,
        string? subtitle,
        bool isSelected,
        bool isEnabled,
        Action onClick)
    {
        bool isDark = Application.Current.RequestedTheme == ApplicationTheme.Dark;
        var accentBrush = (Brush)Application.Current.Resources["AccentFillColorDefaultBrush"];
        var primaryText = (Brush)Application.Current.Resources["TextFillColorPrimaryBrush"];
        var secondaryText = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"];

        // 使用不透明 Fluent 色值（避免 WinUI 3 半透明图形叠加 DesktopAcrylicBackdrop 时在部分 GPU/DPI 下产生对角线双倍透明接缝）
        var transparentBrush = new SolidColorBrush(Colors.Transparent);
        var hoverBorderBrush = new SolidColorBrush(isDark
            ? Color.FromArgb(255, 74, 78, 85)
            : Color.FromArgb(255, 208, 212, 218));

        var unselectedHoverBg = new SolidColorBrush(isDark
            ? Color.FromArgb(255, 56, 59, 64)
            : Color.FromArgb(255, 232, 235, 239));
        var unselectedPressedBg = new SolidColorBrush(isDark
            ? Color.FromArgb(255, 66, 70, 76)
            : Color.FromArgb(255, 220, 224, 230));

        var selectedNormalBg = new SolidColorBrush(isDark
            ? Color.FromArgb(255, 30, 58, 82)
            : Color.FromArgb(255, 216, 235, 250));
        var selectedHoverBg = new SolidColorBrush(isDark
            ? Color.FromArgb(255, 36, 69, 98)
            : Color.FromArgb(255, 203, 228, 248));
        var selectedPressedBg = new SolidColorBrush(isDark
            ? Color.FromArgb(255, 43, 81, 114)
            : Color.FromArgb(255, 188, 218, 244));
        var selectedBorder = new SolidColorBrush(isDark
            ? Color.FromArgb(255, 76, 155, 216)
            : Color.FromArgb(255, 107, 174, 229));

        var rowGrid = new Grid { ColumnSpacing = 12, IsHitTestVisible = false };
        rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(42) });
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
            FontSize = 13,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(4, 0, 4, 0),
            Foreground = accentBrush,
            Opacity = isSelected ? 1.0 : 0.0
        };
        Grid.SetColumn(checkIcon, 2);
        rowGrid.Children.Add(checkIcon);

        // 使用原生 D2D Rectangle 渲染圆角背景与描边（避免 WinUI 3 Border 在半透明背景+圆角+DPI 缩放下出现斜线伪影）
        var itemBackdrop = new Microsoft.UI.Xaml.Shapes.Rectangle
        {
            Fill = isSelected ? selectedNormalBg : transparentBrush,
            Stroke = isSelected ? selectedBorder : transparentBrush,
            StrokeThickness = 1,
            RadiusX = 7,
            RadiusY = 7,
            UseLayoutRounding = true,
            IsHitTestVisible = false
        };

        // 左侧蓝色竖条选中指示器（使用 Rectangle，避免负边距与 Border 圆角裁剪伪影；始终占位仅切 Opacity 防抖动）
        var indicator = new Microsoft.UI.Xaml.Shapes.Rectangle
        {
            Width = 3,
            Height = subtitle != null ? 24 : 20,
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
            Height = subtitle != null ? 56 : 42,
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
                itemBackdrop.Fill = isSelected ? selectedHoverBg : unselectedHoverBg;
                itemBackdrop.Stroke = isSelected ? selectedBorder : hoverBorderBrush;
            };
            container.PointerExited += (_, _) =>
            {
                isHovered = false;
                itemBackdrop.Fill = isSelected ? selectedNormalBg : transparentBrush;
                itemBackdrop.Stroke = isSelected ? selectedBorder : transparentBrush;
            };
            container.PointerPressed += (_, e) =>
            {
                itemBackdrop.Fill = isSelected ? selectedPressedBg : unselectedPressedBg;
                itemBackdrop.Stroke = isSelected ? selectedBorder : hoverBorderBrush;
                e.Handled = true;
            };
            container.PointerReleased += (_, e) =>
            {
                itemBackdrop.Fill = isSelected
                    ? (isHovered ? selectedHoverBg : selectedNormalBg)
                    : (isHovered ? unselectedHoverBg : transparentBrush);
                itemBackdrop.Stroke = isSelected
                    ? selectedBorder
                    : (isHovered ? hoverBorderBrush : transparentBrush);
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

        bool isDark = Application.Current.RequestedTheme == ApplicationTheme.Dark;
        b.Background = new SolidColorBrush(isDark
            ? Color.FromArgb(255, 56, 59, 64)
            : Color.FromArgb(255, 232, 235, 239));
        b.BorderBrush = new SolidColorBrush(isDark
            ? Color.FromArgb(255, 74, 78, 85)
            : Color.FromArgb(255, 208, 212, 218));
    }

    private void FooterBtn_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (sender is not Border b)
            return;

        b.Background = new SolidColorBrush(Colors.Transparent);
        b.BorderBrush = new SolidColorBrush(Colors.Transparent);
    }

    private void FooterBtn_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (sender is not Border b)
            return;

        bool isDark = Application.Current.RequestedTheme == ApplicationTheme.Dark;
        b.Background = new SolidColorBrush(isDark
            ? Color.FromArgb(255, 66, 70, 76)
            : Color.FromArgb(255, 220, 224, 230));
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
