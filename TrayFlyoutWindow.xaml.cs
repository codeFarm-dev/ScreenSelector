using System.Runtime.InteropServices;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using ScreenSelector.Models;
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
    private readonly Action<string> _onSelectOnlyMonitor;
    private readonly Action _onExtend;
    private readonly Action _onSecondOnly;
    private readonly Action _onPrimaryOnly;
    private readonly Action _onShowMainWindow;
    private readonly Action _onExit;

    private bool _allowClose;
    private bool _isShowing;
    private bool _isSwitcherMode;
    private List<DisplayMonitor> _lastMonitors = [];
    private int _highlightedIndex = -1;
    private Action<int>? _onSwitcherItemClicked;

    public TrayFlyoutWindow(
        Func<List<DisplayMonitor>> getMonitors,
        Action<string> onSelectOnlyMonitor,
        Action onExtend,
        Action onSecondOnly,
        Action onPrimaryOnly,
        Action onShowMainWindow,
        Action onExit)
    {
        InitializeComponent();

        _getMonitors = getMonitors;
        _onSelectOnlyMonitor = onSelectOnlyMonitor;
        _onExtend = onExtend;
        _onSecondOnly = onSecondOnly;
        _onPrimaryOnly = onPrimaryOnly;
        _onShowMainWindow = onShowMainWindow;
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

    public void ShowAtTray()
    {
        _isSwitcherMode = false;
        _highlightedIndex = -1;
        _onSwitcherItemClicked = null;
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

        _lastMonitors = monitors;
        BuildMenuItems(monitors);

        var (physicalW, physicalH) = MeasureFlyoutPhysicalSize(monitors, GetDpiScale());

        GetCursorPos(out var pt);
        var workArea = GetWorkAreaAtPoint(pt);

        double dpiScale = GetDpiScale();
        int margin = (int)Math.Round(10 * dpiScale);
        int x = Math.Clamp(pt.X - physicalW / 2, workArea.Left + margin, Math.Max(workArea.Left + margin, workArea.Right - physicalW - margin));
        int y = Math.Clamp(pt.Y - physicalH - margin, workArea.Top + margin, Math.Max(workArea.Top + margin, workArea.Bottom - physicalH - margin));

        _isShowing = true;
        _appWindow.MoveAndResize(new RectInt32(x, y, physicalW, physicalH));
        _appWindow.Show();
        Activate();
        SetForegroundWindow(_hwnd);
        _isShowing = false;
    }

    /// <summary>
    /// Win+O 快捷切换模式：在指定显示器的工作区居中显示面板，并高亮指定索引项。
    /// </summary>
    public void ShowCenteredOnMonitor(
        int workLeft,
        int workTop,
        int workRight,
        int workBottom,
        uint monitorDpi,
        List<DisplayMonitor> monitors,
        int highlightedIndex,
        string hotkeyLetter = "O",
        Action<int>? onItemClicked = null)
    {
        _isSwitcherMode = true;
        _highlightedIndex = highlightedIndex;
        _onSwitcherItemClicked = onItemClicked;
        _lastMonitors = monitors;

        FooterButtonsGrid.Visibility = Visibility.Collapsed;
        SwitcherHintText.Text = $"按住 Win，按 {hotkeyLetter} 切换 · 松开 Win 执行 · Esc 取消";
        SwitcherHintText.Visibility = Visibility.Visible;

        BuildMenuItems(monitors);

        double dpiScale = monitorDpi > 0 ? monitorDpi / 96.0 : GetDpiScale();
        var (physicalW, physicalH) = MeasureFlyoutPhysicalSize(monitors, dpiScale);

        int margin = (int)Math.Round(12 * dpiScale);
        int x = Math.Max(workLeft + margin, workRight - physicalW - margin);
        int y = Math.Max(workTop + margin, workBottom - physicalH - margin);

        _isShowing = true;
        _appWindow.MoveAndResize(new RectInt32(x, y, physicalW, physicalH));
        _appWindow.Show();
        _isShowing = false;
    }

    public void UpdateHighlightedIndex(int highlightedIndex)
    {
        if (!_isSwitcherMode || _highlightedIndex == highlightedIndex)
            return;

        _highlightedIndex = highlightedIndex;
        BuildMenuItems(_lastMonitors);
    }

    private (int PhysicalW, int PhysicalH) MeasureFlyoutPhysicalSize(List<DisplayMonitor> monitors, double dpiScale)
    {
        const int maxVisibleMonitors = 5;
        bool needScroll = monitors.Count > maxVisibleMonitors;
        MonitorsScrollViewer.VerticalScrollBarVisibility = needScroll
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

        double logicalHeight =
            HeaderBorder.DesiredSize.Height +
            monitorListHeight +
            ModesContainer.DesiredSize.Height +
            FooterBorder.DesiredSize.Height +
            6; // OuterBorder 边框 + DPI 取整余量，避免末行下边框被分割线裁切

        return ((int)Math.Round(FlyoutWidth * dpiScale), (int)Math.Ceiling(logicalHeight * dpiScale));
    }

    public void HideFlyout()
    {
        _appWindow.Hide();
    }

    public void ForceClose()
    {
        _allowClose = true;
        Close();
    }

    private void TrayFlyoutWindow_Activated(object sender, WindowActivatedEventArgs args)
    {
        if (!_isSwitcherMode && !_isShowing && args.WindowActivationState == WindowActivationState.Deactivated)
        {
            HideFlyout();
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

    private void BuildMenuItems(List<DisplayMonitor> monitors)
    {
        MonitorsSection.Children.Clear();
        ModesSection.Children.Clear();

        int enabledCount = monitors.Count(m => m.IsEnabled);
        var primaryMon = monitors.FirstOrDefault(m => m.IsEnabled && m.IsPrimary) ?? monitors.FirstOrDefault();
        var secondMon = monitors.FirstOrDefault(m => m.DisplayNumber == 2)
                        ?? (monitors.Count > 1 ? monitors[1] : null);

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

        // 下侧：扩展、仅第二屏幕、仅主屏幕（使用 Segoe Fluent Icons 仿 Win11 系统投影菜单双屏图标）
        bool isExtend = enabledCount >= 2;
        bool isOnlySecond = enabledCount == 1 && secondMon != null && secondMon.IsEnabled;
        bool isOnlyPrimary = enabledCount == 1 && primaryMon != null && primaryMon.IsEnabled;

        int extendIndex = monitors.Count;
        int secondIndex = monitors.Count + 1;
        int primaryIndex = monitors.Count + 2;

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

        // Win+O 模式下如果选中的是超出 5 行的显示器，自动滚动到可视范围内
        if (_isSwitcherMode && _highlightedIndex >= 0 && _highlightedIndex < MonitorsSection.Children.Count)
        {
            var child = MonitorsSection.Children[_highlightedIndex];
            if (child is FrameworkElement fe)
            {
                fe.StartBringIntoView();
            }
        }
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

        // 明确区分未选中 / 选中 / 悬浮 / 按下 四种状态，避免系统 Button 模板覆盖选中样式
        var transparentBrush = new SolidColorBrush(Colors.Transparent);
        var hoverBorderBrush = new SolidColorBrush(isDark
            ? Color.FromArgb(40, 255, 255, 255)
            : Color.FromArgb(24, 0, 0, 0));

        var unselectedHoverBg = new SolidColorBrush(isDark
            ? Color.FromArgb(28, 255, 255, 255)
            : Color.FromArgb(18, 0, 0, 0));
        var unselectedPressedBg = new SolidColorBrush(isDark
            ? Color.FromArgb(44, 255, 255, 255)
            : Color.FromArgb(28, 0, 0, 0));

        var selectedNormalBg = new SolidColorBrush(isDark
            ? Color.FromArgb(48, 0, 120, 212)
            : Color.FromArgb(26, 0, 120, 212));
        var selectedHoverBg = new SolidColorBrush(isDark
            ? Color.FromArgb(68, 0, 120, 212)
            : Color.FromArgb(40, 0, 120, 212));
        var selectedPressedBg = new SolidColorBrush(isDark
            ? Color.FromArgb(84, 0, 120, 212)
            : Color.FromArgb(54, 0, 120, 212));
        var selectedBorder = new SolidColorBrush(isDark
            ? Color.FromArgb(120, 96, 205, 255)
            : Color.FromArgb(95, 0, 120, 212));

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

        // 外层容器带 Win11 左侧蓝色竖条选中指示器（始终占位，仅切换 Opacity）
        var innerContainer = new Grid { IsHitTestVisible = false };
        innerContainer.Children.Add(rowGrid);

        innerContainer.Children.Add(new Border
        {
            Width = 3.5,
            Height = subtitle != null ? 24 : 20,
            CornerRadius = new CornerRadius(2),
            Background = accentBrush,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(-8, 0, 0, 0),
            Opacity = isSelected ? 1.0 : 0.0
        });

        var border = new Border
        {
            Height = subtitle != null ? 56 : 42,
            Background = isSelected ? selectedNormalBg : transparentBrush,
            BorderBrush = isSelected ? selectedBorder : transparentBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(7),
            Padding = new Thickness(10, 0, 10, 0),
            Opacity = isEnabled ? 1.0 : 0.45,
            Child = innerContainer
        };

        if (isEnabled)
        {
            bool isHovered = false;
            border.PointerEntered += (_, _) =>
            {
                isHovered = true;
                border.Background = isSelected ? selectedHoverBg : unselectedHoverBg;
                border.BorderBrush = isSelected ? selectedBorder : hoverBorderBrush;
            };
            border.PointerExited += (_, _) =>
            {
                isHovered = false;
                border.Background = isSelected ? selectedNormalBg : transparentBrush;
                border.BorderBrush = isSelected ? selectedBorder : transparentBrush;
            };
            border.PointerPressed += (_, e) =>
            {
                border.Background = isSelected ? selectedPressedBg : unselectedPressedBg;
                border.BorderBrush = isSelected ? selectedBorder : hoverBorderBrush;
                e.Handled = true;
            };
            border.PointerReleased += (_, e) =>
            {
                border.Background = isSelected
                    ? (isHovered ? selectedHoverBg : selectedNormalBg)
                    : (isHovered ? unselectedHoverBg : transparentBrush);
                border.BorderBrush = isSelected
                    ? selectedBorder
                    : (isHovered ? hoverBorderBrush : transparentBrush);
                e.Handled = true;
                onClick();
            };
        }

        return border;
    }

    private void FooterBtn_PointerEntered(object sender, PointerRoutedEventArgs e)
    {
        if (sender is not Border b)
            return;

        bool isDark = Application.Current.RequestedTheme == ApplicationTheme.Dark;
        b.Background = new SolidColorBrush(isDark
            ? Color.FromArgb(28, 255, 255, 255)
            : Color.FromArgb(18, 0, 0, 0));
        b.BorderBrush = new SolidColorBrush(isDark
            ? Color.FromArgb(36, 255, 255, 255)
            : Color.FromArgb(22, 0, 0, 0));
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
            ? Color.FromArgb(46, 255, 255, 255)
            : Color.FromArgb(30, 0, 0, 0));
        e.Handled = true;
    }

    private void ShowMainWindowBtn_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        FooterBtn_PointerExited(sender, e);
        e.Handled = true;
        HideFlyout();
        _onShowMainWindow();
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
