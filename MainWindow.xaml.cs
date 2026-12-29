using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using ScreenSelector.Models;
using ScreenSelector.Services;
using Windows.Foundation;
using Windows.Graphics;
using Windows.UI;
using WinRT.Interop;

namespace ScreenSelector;

public sealed partial class MainWindow : Window
{
    private readonly DisplayService _displayService = new();
    private List<DisplayMonitor> _originalMonitors = [];
    private List<DisplayMonitor> _workingMonitors = [];
    private string? _selectedKey;
    private bool _hasChanges;
    private bool _suppressToggleEvents;
    private bool _suppressStartupEvent;
    private bool _suppressHotkeyEvent;
    private bool _isDialogOpen;

    // 布局画布缩放参数（像素坐标 <-> 画布坐标）
    private double _scale = 0.08;
    private double _originOffsetX;
    private double _originOffsetY;

    // 拖拽状态
    private bool _isDragging;
    private string? _draggingKey;
    private Border? _draggingTile;
    private Point _dragStartPointer;
    private double _dragStartLeft;
    private double _dragStartTop;
    private uint _dragPointerId;

    private readonly Dictionary<string, Border> _canvasTiles = [];
    private readonly Dictionary<string, Border> _monitorCards = [];
    private readonly Dictionary<string, TextBlock> _monitorDetailTexts = [];
    private readonly List<Microsoft.UI.Xaml.Shapes.Line> _snapGuideLines = [];
    private readonly List<IdentifyWindow> _identifyWindows = [];
    private DispatcherTimer? _identifyTimer;

    private AppWindow? _appWindow;
    private TrayIconService? _trayService;
    private TrayFlyoutWindow? _trayFlyoutWindow;
    private DisplayChangeWatcher? _displayWatcher;
    private WinOHotkeyService? _winOHotkeyService;
    private DispatcherTimer? _displayRefreshDebounceTimer;
    private readonly List<TrayFlyoutWindow> _extraSwitcherFlyouts = [];
    private readonly List<TrayFlyoutWindow> _activeSwitcherFlyouts = [];
    private List<DisplayMonitor> _switcherMonitors = [];
    private List<DisplayProfile> _switcherProfiles = [];
    private int _switcherIndex;
    private bool _switcherOpen;
    private bool _isExiting;

    public MainWindow(bool startMinimized = false)
    {
        InitializeComponent();
        ConfigureWindow();
        InitializeTrayIcon();
        InitializeHotkeySelector();
        InitializeStartupToggle();
        LoadDisplays();

        if (startMinimized)
        {
            _appWindow?.Hide();
        }
    }

    private void InitializeHotkeySelector()
    {
        string letter = HotkeySettingsService.LoadLetter();
        _winOHotkeyService?.SetTargetLetter(letter);

        _suppressHotkeyEvent = true;
        foreach (var item in HotkeyLetterComboBox.Items)
        {
            if (item is ComboBoxItem cbi && string.Equals(cbi.Tag as string, letter, StringComparison.OrdinalIgnoreCase))
            {
                HotkeyLetterComboBox.SelectedItem = cbi;
                break;
            }
        }
        if (HotkeyLetterComboBox.SelectedItem == null && HotkeyLetterComboBox.Items.Count > 0)
        {
            HotkeyLetterComboBox.SelectedIndex = 0;
        }
        _suppressHotkeyEvent = false;
    }

    private void HotkeyLetterComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressHotkeyEvent || HotkeyLetterComboBox.SelectedItem is not ComboBoxItem cbi)
            return;

        string? letter = cbi.Tag as string;
        if (string.IsNullOrWhiteSpace(letter))
            return;

        _winOHotkeyService?.SetTargetLetter(letter);
        HotkeySettingsService.SaveLetter(letter);
        ShowInfo("快捷键已更新", $"现在可以使用 Win + {letter} 打开多屏快切菜单。", InfoBarSeverity.Success);
    }

    private void InitializeStartupToggle()
    {
        _suppressStartupEvent = true;
        StartupToggle.IsOn = StartupService.IsEnabled();
        _suppressStartupEvent = false;
    }

    private void StartupToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_suppressStartupEvent)
            return;

        bool enable = StartupToggle.IsOn;
        var (success, message) = StartupService.SetEnabled(enable);
        if (!success)
        {
            _suppressStartupEvent = true;
            StartupToggle.IsOn = !enable;
            _suppressStartupEvent = false;
            ShowInfo("设置开机自启动失败", message, InfoBarSeverity.Error);
        }
        else
        {
            ShowInfo("开机自启动", message, InfoBarSeverity.Success);
        }
    }

    private void ConfigureWindow()
    {
        var hwnd = WindowNative.GetWindowHandle(this);
        var windowId = Win32Interop.GetWindowIdFromWindow(hwnd);
        _appWindow = AppWindow.GetFromWindowId(windowId);
        _appWindow.Title = "ScreenSelector - 多屏快切";
        RestoreOrCenterWindow();

        string iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico");
        if (File.Exists(iconPath))
        {
            _appWindow.SetIcon(iconPath);
        }

        // 关闭窗口时保存位置大小并隐藏到系统托盘，而不是直接退出进程
        _appWindow.Closing += AppWindow_Closing;

        // 监听 Windows 系统级显示变更事件（分辨率、刷新率、缩放比例、插拔屏幕等）
        _displayRefreshDebounceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _displayRefreshDebounceTimer.Tick += (_, _) =>
        {
            _displayRefreshDebounceTimer.Stop();
            if (!_isDialogOpen && !_isDragging && !_hasChanges)
            {
                LoadDisplays(preserveSelection: true);
            }
        };

        _displayWatcher = new DisplayChangeWatcher(
            hwnd,
            onDisplayChanged: () =>
            {
                DispatcherQueue.TryEnqueue(() =>
                {
                    _trayService?.RefreshThemeIcon();
                    _displayRefreshDebounceTimer?.Stop();
                    _displayRefreshDebounceTimer?.Start();
                });
            },
            onThemeChanged: () =>
            {
                DispatcherQueue.TryEnqueue(() =>
                {
                    _trayService?.RefreshThemeIcon();
                    _trayFlyoutWindow?.RefreshSystemTheme();
                    foreach (var overlay in _extraSwitcherFlyouts)
                    {
                        overlay.RefreshSystemTheme();
                    }
                });
            });

        // 窗口从后台切回前台时，如果当前没有未应用的编辑，也顺便同步一次系统最新状态
        Activated += (_, args) =>
        {
            if (args.WindowActivationState != WindowActivationState.Deactivated &&
                !_isDialogOpen && !_isDragging && !_hasChanges)
            {
                LoadDisplays(preserveSelection: true);
            }
        };
    }

    private TrayFlyoutWindow CreateFlyoutWindow() => new(
        getMonitors: () => _displayService.GetMonitors(),
        getProfiles: () => DisplayProfilesService.LoadProfiles(),
        onSelectOnlyMonitor: key => DispatcherQueue.TryEnqueue(() => SwitchToOnlyMonitorFromTray(key)),
        onExtend: () => DispatcherQueue.TryEnqueue(SwitchToExtendFromTray),
        onSecondOnly: () => DispatcherQueue.TryEnqueue(SwitchToSecondOnlyFromTray),
        onPrimaryOnly: () => DispatcherQueue.TryEnqueue(SwitchToPrimaryOnlyFromTray),
        onApplyProfile: profile => DispatcherQueue.TryEnqueue(() => ApplyProfileFromTray(profile)),
        onShowMainWindow: () => DispatcherQueue.TryEnqueue(ShowFromTray),
        onScreenOff: () => DispatcherQueue.TryEnqueue(TurnOffMonitors),
        onExit: () => DispatcherQueue.TryEnqueue(ExitApplication));

    private void InitializeTrayIcon()
    {
        _trayFlyoutWindow = CreateFlyoutWindow();

        // 预热多屏扩展模式下的额外 Win+O 浮窗实例，避免首次按 Win+O 现场新建窗口产生黑框闪烁
        int extraMonitorCount = Math.Max(0, EnumActiveMonitorWorkAreas().Count - 1);
        for (int i = 0; i < extraMonitorCount; i++)
        {
            _extraSwitcherFlyouts.Add(CreateFlyoutWindow());
        }

        string assetsDir = Path.Combine(AppContext.BaseDirectory, "Assets");
        _trayService = new TrayIconService(
            darkTaskbarIconPath: Path.Combine(assetsDir, "TrayIconLight.ico"),
            lightTaskbarIconPath: Path.Combine(assetsDir, "TrayIconDark.ico"),
            fallbackIconPath: Path.Combine(assetsDir, "AppIcon.ico"),
            onShowFlyout: () => DispatcherQueue.TryEnqueue(() =>
            {
                if (_switcherOpen)
                {
                    CloseWinOSwitcher();
                    return;
                }
                _trayFlyoutWindow?.ToggleAtTray();
            }),
            onShowWindow: () => DispatcherQueue.TryEnqueue(ShowFromTray));

        // 注册全局 Win+O 快捷切换器（按住 Win 连按 O 循环选择，松开 Win 自动执行）
        _winOHotkeyService = new WinOHotkeyService(
            onCyclePressed: () => DispatcherQueue.TryEnqueue(HandleWinOCyclePressed),
            onCommitRequested: () => DispatcherQueue.TryEnqueue(HandleWinOCommitRequested),
            onCancelRequested: () => DispatcherQueue.TryEnqueue(CloseWinOSwitcher));
    }

    private void HandleWinOCyclePressed()
    {
        if (!_switcherOpen)
        {
            try
            {
                _switcherMonitors = _displayService.GetMonitors();
            }
            catch
            {
                _switcherMonitors = [];
            }

            _switcherProfiles = DisplayProfilesService.LoadProfiles();

            if (_switcherMonitors.Count == 0)
            {
                _winOHotkeyService?.EndSessionSilently();
                return;
            }

            // 初始选中项：当前正在使用的模式/显示器
            int enabledCount = _switcherMonitors.Count(m => m.IsEnabled);
            if (enabledCount >= 2)
            {
                _switcherIndex = _switcherMonitors.Count + _switcherProfiles.Count; // 扩展
            }
            else
            {
                int activeIdx = _switcherMonitors.FindIndex(m => m.IsEnabled);
                _switcherIndex = activeIdx >= 0 ? activeIdx : 0;
            }

            // 直接复用右键菜单窗口（第 1 块屏）与常驻对象池（多屏额外屏幕），与右键菜单完全一致的 Show/Hide 逻辑，消除新建窗口黑框闪烁
            _activeSwitcherFlyouts.Clear();
            var activeRects = EnumActiveMonitorWorkAreas();
            _trayFlyoutWindow ??= CreateFlyoutWindow();

            for (int i = 0; i < activeRects.Count; i++)
            {
                var rect = activeRects[i];
                TrayFlyoutWindow flyout;
                if (i == 0)
                {
                    flyout = _trayFlyoutWindow;
                }
                else
                {
                    int poolIdx = i - 1;
                    while (_extraSwitcherFlyouts.Count <= poolIdx)
                    {
                        _extraSwitcherFlyouts.Add(CreateFlyoutWindow());
                    }
                    flyout = _extraSwitcherFlyouts[poolIdx];
                }

                flyout.ShowCenteredOnMonitor(
                    rect.Left,
                    rect.Top,
                    rect.Right,
                    rect.Bottom,
                    rect.Dpi,
                    _switcherMonitors,
                    _switcherProfiles,
                    _switcherIndex,
                    hotkeyLetter: _winOHotkeyService?.CurrentLetter ?? "O",
                    onItemClicked: clickedIdx =>
                    {
                        _switcherIndex = clickedIdx;
                        _winOHotkeyService?.EndSessionSilently();
                        HandleWinOCommitRequested();
                    });
                _activeSwitcherFlyouts.Add(flyout);
            }

            // 若之前有更多活跃屏幕对应的池中窗口仍在显示，顺手隐藏
            for (int extraIdx = Math.Max(0, activeRects.Count - 1); extraIdx < _extraSwitcherFlyouts.Count; extraIdx++)
            {
                _extraSwitcherFlyouts[extraIdx].HideFlyout();
            }

            _switcherOpen = true;
            return;
        }

        // 已打开状态下再次按 O：按顺序向下循环选中（自动跳过不可用项）
        int totalItems = _switcherMonitors.Count + 3 + _switcherProfiles.Count;
        if (totalItems <= 0)
            return;

        int next = _switcherIndex;
        for (int i = 0; i < totalItems; i++)
        {
            next = (next + 1) % totalItems;
            if (IsSwitcherItemEnabled(next))
                break;
        }

        _switcherIndex = next;
        foreach (var flyout in _activeSwitcherFlyouts)
        {
            flyout.UpdateHighlightedIndex(_switcherIndex);
        }
    }

    private bool IsSwitcherItemEnabled(int index)
    {
        int count = _switcherMonitors.Count;
        int profileCount = _switcherProfiles.Count;
        int modeStart = count + profileCount;
        if (index < 0 || index >= modeStart + 3)
            return false;
        if (index < count)
            return true;
        if (index < modeStart)
        {
            var profile = _switcherProfiles[index - count];
            return profile.Entries.Any(entry => _switcherMonitors.Any(m => m.Key == entry.Key));
        }
        if (index == modeStart) // 扩展
            return count >= 2;
        if (index == modeStart + 1) // 仅第二屏幕
            return DisplayService.ResolveSecondMonitor(_switcherMonitors) != null;
        return DisplayService.ResolvePrimaryMonitor(_switcherMonitors) != null; // 仅主屏幕
    }

    private void HandleWinOCommitRequested()
    {
        if (!_switcherOpen)
            return;

        int chosenIndex = _switcherIndex;
        var monitorsSnapshot = _switcherMonitors;
        var profilesSnapshot = _switcherProfiles;
        CloseWinOSwitcher();

        if (monitorsSnapshot.Count == 0)
            return;

        int count = monitorsSnapshot.Count;
        int modeStart = count + profilesSnapshot.Count;
        if (chosenIndex >= 0 && chosenIndex < count)
        {
            SwitchToOnlyMonitorFromTray(monitorsSnapshot[chosenIndex].Key);
        }
        else if (chosenIndex >= count && chosenIndex < modeStart)
        {
            ApplyProfileFromTray(profilesSnapshot[chosenIndex - count]);
        }
        else if (chosenIndex == modeStart)
        {
            SwitchToExtendFromTray();
        }
        else if (chosenIndex == modeStart + 1)
        {
            SwitchToSecondOnlyFromTray();
        }
        else if (chosenIndex == modeStart + 2)
        {
            SwitchToPrimaryOnlyFromTray();
        }
    }

    private void CloseWinOSwitcher()
    {
        _switcherOpen = false;
        foreach (var flyout in _activeSwitcherFlyouts)
        {
            try
            {
                flyout.HideFlyout();
            }
            catch { }
        }
        _activeSwitcherFlyouts.Clear();
    }

    private void DestroyExtraSwitcherFlyouts()
    {
        _activeSwitcherFlyouts.Clear();
        foreach (var flyout in _extraSwitcherFlyouts)
        {
            try
            {
                flyout.ForceClose();
            }
            catch { }
        }
        _extraSwitcherFlyouts.Clear();
    }

    private static List<(int Left, int Top, int Right, int Bottom, uint Dpi)> EnumActiveMonitorWorkAreas()
    {
        var list = new List<(int, int, int, int, uint)>();
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (hMonitor, _, _, _) =>
        {
            var info = new NativeMonitorInfo { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<NativeMonitorInfo>() };
            if (GetMonitorInfoW(hMonitor, ref info))
            {
                uint dpi = 96;
                if (GetDpiForMonitorNative(hMonitor, 0, out uint dpiX, out _) == 0 && dpiX > 0)
                {
                    dpi = dpiX;
                }
                list.Add((info.rcWork.Left, info.rcWork.Top, info.rcWork.Right, info.rcWork.Bottom, dpi));
            }
            return true;
        }, IntPtr.Zero);
        return list;
    }

    private delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdcMonitor, IntPtr lprcMonitor, IntPtr dwData);

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct NativeMonitorInfo
    {
        public int cbSize;
        public NativeRect rcMonitor;
        public NativeRect rcWork;
        public uint dwFlags;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr lprcClip, MonitorEnumProc lpfnEnum, IntPtr dwData);

    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern bool GetMonitorInfoW(IntPtr hMonitor, ref NativeMonitorInfo lpmi);

    [System.Runtime.InteropServices.DllImport("shcore.dll", EntryPoint = "GetDpiForMonitor")]
    private static extern int GetDpiForMonitorNative(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    private static void TurnOffMonitors()
    {
        // 延迟 250ms 后发送物理息屏消息，避免当前点击松开事件立刻将屏幕唤醒
        _ = Task.Run(async () =>
        {
            await Task.Delay(250);
            PostMessage(new IntPtr(0xFFFF /* HWND_BROADCAST */), 0x0112 /* WM_SYSCOMMAND */, new IntPtr(0xF170 /* SC_MONITORPOWER */), new IntPtr(2));
        });
    }

    private void RestoreOrCenterWindow()
    {
        if (_appWindow == null)
            return;

        var saved = WindowStateService.Load();
        var activeAreas = EnumActiveMonitorWorkAreas();

        if (saved != null)
        {
            // 检查上次保存的窗口是否仍在当前可见显示器范围内（防止断开副屏后窗口丢失在屏外）
            bool isVisibleOnAnyMonitor = activeAreas.Any(a =>
                saved.X + saved.Width > a.Left + 40 &&
                saved.X < a.Right - 40 &&
                saved.Y + saved.Height > a.Top + 40 &&
                saved.Y < a.Bottom - 40);

            if (isVisibleOnAnyMonitor)
            {
                _appWindow.MoveAndResize(new RectInt32(saved.X, saved.Y, saved.Width, saved.Height));
                return;
            }
        }

        // 无记忆或上次位置已失效时，默认在主屏幕工作区居中显示（700 × 800）
        const int defaultW = 700;
        const int defaultH = 800;
        var primaryArea = DisplayArea.Primary.WorkArea;
        int w = Math.Min(defaultW, Math.Max(480, primaryArea.Width - 40));
        int h = Math.Min(defaultH, Math.Max(420, primaryArea.Height - 40));
        int x = primaryArea.X + (primaryArea.Width - w) / 2;
        int y = primaryArea.Y + (primaryArea.Height - h) / 2;
        _appWindow.MoveAndResize(new RectInt32(x, y, w, h));
    }

    private void SaveCurrentWindowState()
    {
        if (_appWindow == null || !_appWindow.IsVisible)
            return;

        if (_appWindow.Presenter is OverlappedPresenter presenter && presenter.State != OverlappedPresenterState.Restored)
            return;

        var pos = _appWindow.Position;
        var size = _appWindow.Size;
        WindowStateService.Save(pos.X, pos.Y, size.Width, size.Height);
    }

    private void AppWindow_Closing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        SaveCurrentWindowState();
        if (!_isExiting)
        {
            args.Cancel = true;
            sender.Hide();
        }
    }

    private void ShowFromTray()
    {
        if (_appWindow == null)
            return;

        RestoreOrCenterWindow();
        _appWindow.Show();
        if (_appWindow.Presenter is OverlappedPresenter presenter && presenter.State == OverlappedPresenterState.Minimized)
        {
            presenter.Restore();
        }
        Activate();
        LoadDisplays(preserveSelection: true);
    }

    private void SwitchToOnlyMonitorFromTray(string targetKey)
    {
        try
        {
            var monitors = _displayService.GetMonitors();
            var target = monitors.FirstOrDefault(m => m.Key == targetKey);
            if (target == null)
                return;

            // 切换前若当前处于扩展模式（>=2 屏），记住此次扩展使用的屏幕选择与相对位置
            DisplayService.SaveExtendSelectionIfMulti(monitors);

            foreach (var mon in monitors)
            {
                if (mon.Key == targetKey)
                {
                    mon.IsEnabled = true;
                    mon.IsPrimary = true;
                    mon.X = 0;
                    mon.Y = 0;
                }
                else
                {
                    mon.IsEnabled = false;
                    mon.IsPrimary = false;
                }
            }

            var (success, message) = _displayService.ApplyConfiguration(monitors);
            LoadDisplays(preserveSelection: true);

            if (!success)
            {
                ShowFromTray();
                ShowInfo("切换显示器失败", message, InfoBarSeverity.Error);
            }
            else
            {
                ShowInfo("已切换显示器", $"当前仅显示：{target.DisplayNumber}. {target.FriendlyName}", InfoBarSeverity.Success);
            }
        }
        catch (Exception ex)
        {
            ShowFromTray();
            ShowInfo("切换显示器失败", ex.Message, InfoBarSeverity.Error);
        }
    }

    private void SwitchToExtendFromTray()
    {
        try
        {
            var monitors = _displayService.GetMonitors();
            if (monitors.Count == 0)
                return;

            // 优先使用上次扩展模式记住的屏幕选择与相对位置（仅启用已连接的匹配屏幕）
            var savedExtend = DisplayProfilesService.LoadLastExtend();
            var matchedEntries = savedExtend?.Entries
                .Where(e => monitors.Any(m => m.Key == e.Key))
                .ToList() ?? [];

            List<DisplayMonitor> enabled;
            DisplayMonitor primary;

            if (matchedEntries.Count >= 2)
            {
                var entryByKey = matchedEntries.ToDictionary(e => e.Key, StringComparer.OrdinalIgnoreCase);
                foreach (var mon in monitors)
                {
                    if (entryByKey.TryGetValue(mon.Key, out var entry))
                    {
                        mon.IsEnabled = true;
                        mon.X = entry.X;
                        mon.Y = entry.Y;
                        mon.IsPrimary = entry.IsPrimary;
                    }
                    else
                    {
                        mon.IsEnabled = false;
                        mon.IsPrimary = false;
                    }
                }

                enabled = monitors.Where(m => m.IsEnabled).ToList();
                primary = enabled.FirstOrDefault(m => m.IsPrimary)
                          ?? enabled.FirstOrDefault()
                          ?? monitors[0];
                foreach (var mon in enabled)
                {
                    mon.IsPrimary = mon.Key == primary.Key;
                }
            }
            else
            {
                // 无扩展记忆（或匹配不足 2 台）时回退为启用全部已连接显示器
                primary = monitors.FirstOrDefault(m => m.IsEnabled && m.IsPrimary)
                          ?? monitors.FirstOrDefault(m => m.IsEnabled)
                          ?? monitors[0];

                int restoredCount = 0;
                foreach (var mon in monitors)
                {
                    bool wasEnabled = mon.IsEnabled;
                    bool hasSaved = _displayService.TryRestoreSavedPosition(mon);
                    mon.IsEnabled = true;
                    if (wasEnabled || hasSaved)
                    {
                        restoredCount++;
                    }
                    mon.IsPrimary = mon.Key == primary.Key;
                }

                if (restoredCount < monitors.Count)
                {
                    int nextX = monitors
                        .Where(m => _displayService.TryRestoreSavedPosition(m.Clone()))
                        .Select(m => m.X + GetEffectiveWidth(m))
                        .DefaultIfEmpty(0)
                        .Max();
                    foreach (var mon in monitors)
                    {
                        if (mon.X == 0 && mon.Y == 0 && mon.Key != primary.Key)
                        {
                            mon.X = nextX;
                            mon.Y = primary.Y;
                            nextX += GetEffectiveWidth(mon);
                        }
                    }
                }

                enabled = monitors.Where(m => m.IsEnabled).ToList();
            }

            // 仅在不相邻时才自动贴合，已相邻则原样保留相对位置（绝不改动分辨率/刷新率/缩放）
            DisplayService.EnsureAdjacentLayout(enabled);

            // 归一化主显示器到 (0, 0)
            int dx = primary.X;
            int dy = primary.Y;
            foreach (var mon in enabled)
            {
                mon.X -= dx;
                mon.Y -= dy;
            }

            var (success, message) = _displayService.ApplyConfiguration(monitors);
            LoadDisplays(preserveSelection: true);

            if (!success)
            {
                ShowFromTray();
                ShowInfo("切换到扩展模式失败", message, InfoBarSeverity.Error);
            }
            else
            {
                ShowInfo("已切换为扩展模式", $"已启用 {enabled.Count} 台显示器。", InfoBarSeverity.Success);
            }
        }
        catch (Exception ex)
        {
            ShowFromTray();
            ShowInfo("切换到扩展模式失败", ex.Message, InfoBarSeverity.Error);
        }
    }

    private void ApplyProfileFromTray(DisplayProfile profile)
    {
        try
        {
            var monitors = _displayService.GetMonitors();
            if (monitors.Count == 0)
                return;

            // 若当前处于扩展模式且即将切换到单屏配置，先记住当前扩展选择
            DisplayService.SaveExtendSelectionIfMulti(monitors);

            var entryByKey = profile.Entries.ToDictionary(e => e.Key, StringComparer.OrdinalIgnoreCase);
            var matched = monitors.Where(m => entryByKey.ContainsKey(m.Key)).ToList();
            if (matched.Count == 0)
            {
                ShowFromTray();
                ShowInfo("应用配置失败", $"配置「{profile.Name}」中的显示器当前未连接。", InfoBarSeverity.Warning);
                return;
            }

            foreach (var mon in monitors)
            {
                if (entryByKey.TryGetValue(mon.Key, out var entry))
                {
                    mon.IsEnabled = true;
                    mon.X = entry.X;
                    mon.Y = entry.Y;
                    mon.IsPrimary = entry.IsPrimary;
                }
                else
                {
                    mon.IsEnabled = false;
                    mon.IsPrimary = false;
                }
            }

            var primary = matched.FirstOrDefault(m => m.IsPrimary) ?? matched[0];
            foreach (var mon in matched)
            {
                mon.IsPrimary = mon.Key == primary.Key;
            }

            if (matched.Count >= 2)
            {
                DisplayService.EnsureAdjacentLayout(matched);
            }

            int dx = primary.X;
            int dy = primary.Y;
            foreach (var mon in matched)
            {
                mon.X -= dx;
                mon.Y -= dy;
            }

            var (success, message) = _displayService.ApplyConfiguration(monitors);
            LoadDisplays(preserveSelection: true);

            if (!success)
            {
                ShowFromTray();
                ShowInfo("应用配置失败", message, InfoBarSeverity.Error);
            }
            else
            {
                ShowInfo("已应用配置", $"已切换至配置：{profile.Name}", InfoBarSeverity.Success);
            }
        }
        catch (Exception ex)
        {
            ShowFromTray();
            ShowInfo("应用配置失败", ex.Message, InfoBarSeverity.Error);
        }
    }

    private void SwitchToSecondOnlyFromTray()
    {
        var monitors = _displayService.GetMonitors();
        var primary = DisplayService.ResolvePrimaryMonitor(monitors);
        var second = DisplayService.ResolveSecondMonitor(monitors, primary);
        if (second != null)
        {
            SwitchToOnlyMonitorFromTray(second.Key);
        }
    }

    private void SwitchToPrimaryOnlyFromTray()
    {
        var monitors = _displayService.GetMonitors();
        var primary = DisplayService.ResolvePrimaryMonitor(monitors);
        if (primary != null)
        {
            SwitchToOnlyMonitorFromTray(primary.Key);
        }
    }

    private void ExitApplication()
    {
        SaveCurrentWindowState();
        _isExiting = true;
        CloseIdentifyWindows();
        _switcherOpen = false;
        DestroyExtraSwitcherFlyouts();
        _winOHotkeyService?.Dispose();
        _winOHotkeyService = null;
        _displayRefreshDebounceTimer?.Stop();
        _displayRefreshDebounceTimer = null;
        _displayWatcher?.Dispose();
        _displayWatcher = null;
        _trayFlyoutWindow?.ForceClose();
        _trayFlyoutWindow = null;
        _trayService?.Dispose();
        _trayService = null;
        Close();
    }

    private void LoadDisplays(bool preserveSelection = true)
    {
        try
        {
            _originalMonitors = _displayService.GetMonitors();
            _workingMonitors = _originalMonitors.Select(m => m.Clone()).ToList();

            if (!preserveSelection || _selectedKey == null || !_workingMonitors.Any(m => m.Key == _selectedKey))
            {
                _selectedKey = _workingMonitors.FirstOrDefault(m => m.IsPrimary)?.Key
                               ?? _workingMonitors.FirstOrDefault(m => m.IsEnabled)?.Key
                               ?? _workingMonitors.FirstOrDefault()?.Key;
            }

            SetDirty(false);
            RenderAll();
        }
        catch (Exception ex)
        {
            ShowInfo("读取显示器信息失败", ex.Message, InfoBarSeverity.Error);
        }
    }

    private void RenderAll()
    {
        RenderCanvas();
        RenderSavedProfiles();
        RenderMonitorList();
        UpdateActionButtons();
    }

    private void RenderSavedProfiles()
    {
        var profiles = DisplayProfilesService.LoadProfiles();
        SavedProfilesPanel.Children.Clear();
        SavedProfilesContainer.Visibility = profiles.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (profiles.Count == 0)
            return;

        var cardBrush = (Brush)Application.Current.Resources["CardBackgroundFillColorDefaultBrush"];
        var strokeBrush = (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"];
        var secondaryText = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"];

        foreach (var profile in profiles)
        {
            var captured = profile;
            string tooltip = string.Join("、", profile.Entries.Select(e => e.FriendlyName));
            if (string.IsNullOrWhiteSpace(tooltip))
            {
                tooltip = $"{profile.Entries.Count} 台屏幕";
            }

            var chipBorder = new Border
            {
                Background = cardBrush,
                BorderBrush = strokeBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(4, 2, 4, 2)
            };

            var chipContent = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 2,
                VerticalAlignment = VerticalAlignment.Center
            };

            var applyBtn = new Button
            {
                Background = new SolidColorBrush(Colors.Transparent),
                BorderThickness = new Thickness(0),
                Padding = new Thickness(6, 3, 4, 3),
                MinWidth = 0,
                MinHeight = 0,
                Content = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 6,
                    VerticalAlignment = VerticalAlignment.Center,
                    Children =
                    {
                        new FontIcon
                        {
                            FontFamily = new FontFamily("Segoe Fluent Icons"),
                            Glyph = "\uE74E",
                            FontSize = 12,
                            Foreground = secondaryText
                        },
                        new TextBlock
                        {
                            Text = profile.Name,
                            FontSize = 12.5,
                            VerticalAlignment = VerticalAlignment.Center
                        }
                    }
                }
            };
            ToolTipService.SetToolTip(applyBtn, $"点击载入配置（{tooltip}），确认后点击「应用」生效");
            applyBtn.Click += (_, _) => LoadProfileIntoWorking(captured);
            chipContent.Children.Add(applyBtn);

            var deleteBtn = new Button
            {
                Content = new FontIcon
                {
                    FontFamily = new FontFamily("Segoe Fluent Icons"),
                    Glyph = "\uE711",
                    FontSize = 9.5,
                    Foreground = secondaryText
                },
                Background = new SolidColorBrush(Colors.Transparent),
                BorderThickness = new Thickness(0),
                Padding = new Thickness(5, 4, 5, 4),
                MinWidth = 0,
                MinHeight = 0,
                VerticalAlignment = VerticalAlignment.Center
            };
            ToolTipService.SetToolTip(deleteBtn, "删除此配置");
            deleteBtn.Click += (_, _) =>
            {
                DisplayProfilesService.DeleteProfile(captured.Id);
                RenderSavedProfiles();
                ShowInfo("已删除配置", $"已移除配置「{captured.Name}」。", InfoBarSeverity.Informational);
            };
            chipContent.Children.Add(deleteBtn);

            chipBorder.Child = chipContent;
            SavedProfilesPanel.Children.Add(chipBorder);
        }
    }

    private void LoadProfileIntoWorking(DisplayProfile profile)
    {
        var entryByKey = profile.Entries.ToDictionary(e => e.Key, StringComparer.OrdinalIgnoreCase);
        var matched = _workingMonitors.Where(m => entryByKey.ContainsKey(m.Key)).ToList();
        if (matched.Count == 0)
        {
            ShowInfo("无法载入配置", $"配置「{profile.Name}」中的显示器当前未连接。", InfoBarSeverity.Warning);
            return;
        }

        foreach (var mon in _workingMonitors)
        {
            if (entryByKey.TryGetValue(mon.Key, out var entry))
            {
                mon.IsEnabled = true;
                mon.X = entry.X;
                mon.Y = entry.Y;
                mon.IsPrimary = entry.IsPrimary;
            }
            else
            {
                mon.IsEnabled = false;
                mon.IsPrimary = false;
            }
        }

        var primary = matched.FirstOrDefault(m => m.IsPrimary) ?? matched[0];
        foreach (var mon in matched)
        {
            mon.IsPrimary = mon.Key == primary.Key;
        }

        if (matched.Count >= 2)
        {
            DisplayService.EnsureAdjacentLayout(matched);
        }
        NormalizePrimaryOrigin();

        _selectedKey = primary.Key;
        SetDirty(true);
        RenderAll();
        ShowInfo("已载入配置", $"已载入「{profile.Name}」，点击「应用」生效（不修改分辨率、刷新率与缩放）。", InfoBarSeverity.Informational);
    }

    private async void SaveProfileButton_Click(object sender, RoutedEventArgs e)
    {
        var enabled = _workingMonitors.Where(m => m.IsEnabled).ToList();
        if (enabled.Count == 0)
        {
            ShowInfo("无法保存配置", "至少需要启用一台显示器。", InfoBarSeverity.Warning);
            return;
        }

        string defaultName = enabled.Count == 1
            ? $"仅 {enabled[0].DisplayNumber} 号屏"
            : $"{enabled.Count} 屏扩展";

        var nameBox = new TextBox
        {
            PlaceholderText = "例如：办公双屏、游戏单屏",
            Text = defaultName,
            MaxLength = 40
        };
        nameBox.SelectAll();

        var errorText = new TextBlock
        {
            Foreground = new SolidColorBrush(Colors.IndianRed),
            FontSize = 12,
            Visibility = Visibility.Collapsed
        };

        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(new TextBlock
        {
            Text = "将保存当前启用的显示器选择、主屏与相对位置（不保存分辨率、刷新率与缩放）。",
            FontSize = 12.5,
            TextWrapping = TextWrapping.Wrap,
            Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"]
        });
        panel.Children.Add(nameBox);
        panel.Children.Add(errorText);

        var dialog = new ContentDialog
        {
            Title = "保存当前屏幕配置",
            Content = panel,
            PrimaryButtonText = "保存",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = RootGrid.XamlRoot
        };

        dialog.PrimaryButtonClick += (_, args) =>
        {
            if (string.IsNullOrWhiteSpace(nameBox.Text))
            {
                errorText.Text = "请输入配置名称。";
                errorText.Visibility = Visibility.Visible;
                args.Cancel = true;
            }
        };

        _isDialogOpen = true;
        try
        {
            var result = await dialog.ShowAsync();
            if (result != ContentDialogResult.Primary)
                return;

            string profileName = nameBox.Text.Trim();
            var entries = DisplayService.BuildNormalizedEntries(_workingMonitors);
            DisplayProfilesService.AddProfile(profileName, entries);
            RenderSavedProfiles();
            ShowInfo("配置已保存", $"已保存「{profileName}」，现在可在托盘菜单和快捷菜单中直接选择。", InfoBarSeverity.Success);
        }
        finally
        {
            _isDialogOpen = false;
        }
    }

    private void SetDirty(bool dirty)
    {
        _hasChanges = dirty;
        ApplyButton.IsEnabled = dirty;
        ResetButton.IsEnabled = dirty;
    }

    private void LayoutCanvas_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        RenderCanvas();
    }

    private void RenderCanvas()
    {
        LayoutCanvas.Children.Clear();
        _canvasTiles.Clear();
        _snapGuideLines.Clear();

        var active = _workingMonitors.Where(m => m.IsEnabled).ToList();
        EmptyCanvasHint.Visibility = active.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        double canvasW = LayoutCanvas.ActualWidth;
        double canvasH = LayoutCanvas.ActualHeight;
        if (active.Count == 0 || canvasW < 40 || canvasH < 40)
            return;

        // 计算所有启用显示器的虚拟桌面外接矩形，并留出充足的四周拖拽空间，
        // 避免只有一排显示器时高度被撑满导致无法上下拖拽。
        int minX = active.Min(m => m.X);
        int minY = active.Min(m => m.Y);
        int maxX = active.Max(m => m.X + GetEffectiveWidth(m));
        int maxY = active.Max(m => m.Y + GetEffectiveHeight(m));

        double totalW = Math.Max(1, maxX - minX);
        double totalH = Math.Max(1, maxY - minY);
        double maxSingleW = active.Max(m => GetEffectiveWidth(m));
        double maxSingleH = active.Max(m => GetEffectiveHeight(m));

        double virtualW = totalW + Math.Max(totalW * 0.25, maxSingleW * 0.6);
        double virtualH = totalH + Math.Max(totalH * 0.4, maxSingleH * 1.6);

        const double pad = 16;
        double scaleX = (canvasW - pad * 2) / virtualW;
        double scaleY = (canvasH - pad * 2) / virtualH;
        _scale = Math.Min(scaleX, scaleY);
        _scale = Math.Clamp(_scale, 0.015, 0.14);

        double drawnW = totalW * _scale;
        double drawnH = totalH * _scale;
        _originOffsetX = (canvasW - drawnW) / 2.0 - minX * _scale;
        _originOffsetY = (canvasH - drawnH) / 2.0 - minY * _scale;

        foreach (var mon in active)
        {
            double tileW = Math.Max(48, GetEffectiveWidth(mon) * _scale);
            double tileH = Math.Max(34, GetEffectiveHeight(mon) * _scale);
            double left = _originOffsetX + mon.X * _scale;
            double top = _originOffsetY + mon.Y * _scale;

            var tile = CreateMonitorTile(mon, tileW, tileH);
            Canvas.SetLeft(tile, left);
            Canvas.SetTop(tile, top);
            Canvas.SetZIndex(tile, mon.Key == _selectedKey ? 10 : 1);

            LayoutCanvas.Children.Add(tile);
            _canvasTiles[mon.Key] = tile;
        }
    }

    private Border CreateMonitorTile(DisplayMonitor mon, double width, double height)
    {
        bool isSelected = mon.Key == _selectedKey;

        var accentBrush = (Brush)Application.Current.Resources["AccentFillColorDefaultBrush"];
        var cardBrush = (Brush)Application.Current.Resources["LayerFillColorDefaultBrush"];
        var subtleBorder = (Brush)Application.Current.Resources["CardStrokeColorDefaultSolidBrush"];

        var stack = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Spacing = 2,
            IsHitTestVisible = false
        };

        stack.Children.Add(new TextBlock
        {
            Text = mon.DisplayNumber.ToString(),
            FontSize = Math.Clamp(height * 0.34, 18, 38),
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center,
            Foreground = isSelected
                ? new SolidColorBrush(Colors.White)
                : (Brush)Application.Current.Resources["TextFillColorPrimaryBrush"]
        });

        if (height >= 64)
        {
            stack.Children.Add(new TextBlock
            {
                Text = mon.FriendlyName,
                FontSize = 11,
                MaxWidth = Math.Max(40, width - 14),
                TextTrimming = TextTrimming.CharacterEllipsis,
                HorizontalAlignment = HorizontalAlignment.Center,
                Foreground = isSelected
                    ? new SolidColorBrush(Color.FromArgb(220, 255, 255, 255))
                    : (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"]
            });
        }

        var container = new Grid();
        container.Children.Add(stack);

        if (mon.IsPrimary && width >= 72 && height >= 56)
        {
            container.Children.Add(new Border
            {
                Background = isSelected
                    ? new SolidColorBrush(Color.FromArgb(60, 0, 0, 0))
                    : (Brush)Application.Current.Resources["SubtleFillColorSecondaryBrush"],
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(5, 1, 5, 1),
                Margin = new Thickness(6),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
                IsHitTestVisible = false,
                Child = new TextBlock
                {
                    Text = "主",
                    FontSize = 10,
                    Foreground = isSelected
                        ? new SolidColorBrush(Colors.White)
                        : (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"]
                }
            });
        }

        var tile = new Border
        {
            Width = width,
            Height = height,
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(isSelected ? 2 : 1),
            Background = isSelected ? accentBrush : cardBrush,
            BorderBrush = isSelected
                ? new SolidColorBrush(Color.FromArgb(180, 255, 255, 255))
                : subtleBorder,
            Child = container,
            Tag = mon.Key
        };

        tile.PointerPressed += Tile_PointerPressed;
        tile.PointerMoved += Tile_PointerMoved;
        tile.PointerReleased += Tile_PointerReleased;
        tile.PointerCanceled += Tile_PointerReleased;

        return tile;
    }

    private void Tile_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (sender is not Border tile || tile.Tag is not string key)
            return;

        SelectMonitor(key);

        _isDragging = true;
        _draggingKey = key;
        _draggingTile = tile;
        _dragPointerId = e.Pointer.PointerId;
        _dragStartPointer = e.GetCurrentPoint(LayoutCanvas).Position;
        _dragStartLeft = Canvas.GetLeft(tile);
        _dragStartTop = Canvas.GetTop(tile);
        Canvas.SetZIndex(tile, 50);

        tile.CapturePointer(e.Pointer);
        e.Handled = true;
    }

    private void Tile_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_isDragging || _draggingTile == null || _draggingKey == null || e.Pointer.PointerId != _dragPointerId)
            return;

        var current = e.GetCurrentPoint(LayoutCanvas).Position;
        double newLeft = _dragStartLeft + (current.X - _dragStartPointer.X);
        double newTop = _dragStartTop + (current.Y - _dragStartPointer.Y);

        // 限制在画布范围内（留出充足上下左右活动空间）
        double maxLeft = Math.Max(4, LayoutCanvas.ActualWidth - _draggingTile.Width - 4);
        double maxTop = Math.Max(4, LayoutCanvas.ActualHeight - _draggingTile.Height - 4);
        newLeft = Math.Clamp(newLeft, 4, maxLeft);
        newTop = Math.Clamp(newTop, 4, maxTop);

        // 边缘吸附（与其他已启用屏幕对齐）并绘制参考线
        (newLeft, newTop, double? snapLineX, double? snapLineY) =
            SnapTilePosition(_draggingKey, newLeft, newTop, _draggingTile.Width, _draggingTile.Height);

        Canvas.SetLeft(_draggingTile, newLeft);
        Canvas.SetTop(_draggingTile, newTop);
        UpdateSnapGuideLines(snapLineX, snapLineY);
        e.Handled = true;
    }

    private void Tile_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_isDragging || _draggingTile == null || _draggingKey == null)
            return;

        _draggingTile.ReleasePointerCapture(e.Pointer);
        ClearSnapGuideLines();

        var mon = _workingMonitors.FirstOrDefault(m => m.Key == _draggingKey);
        if (mon != null)
        {
            double finalLeft = Canvas.GetLeft(_draggingTile);
            double finalTop = Canvas.GetTop(_draggingTile);
            int newX = (int)Math.Round((finalLeft - _originOffsetX) / _scale);
            int newY = (int)Math.Round((finalTop - _originOffsetY) / _scale);

            if (Math.Abs(newX - mon.X) > 2 || Math.Abs(newY - mon.Y) > 2)
            {
                mon.X = newX;
                mon.Y = newY;
                ResolveOverlapAndSnap(mon.Key);
                NormalizePrimaryOrigin();
                SetDirty(true);
            }
        }

        _isDragging = false;
        _draggingKey = null;
        _draggingTile = null;

        RenderCanvas();
        UpdateMonitorDetailTexts();
        UpdateActionButtons();
        e.Handled = true;
    }

    private (double Left, double Top, double? GuideX, double? GuideY) SnapTilePosition(
        string movingKey, double left, double top, double width, double height)
    {
        const double snapThreshold = 20;
        double bestDx = snapThreshold + 1;
        double bestDy = snapThreshold + 1;
        double snappedLeft = left;
        double snappedTop = top;
        double? guideX = null;
        double? guideY = null;

        double mCenterX = left + width / 2.0;
        double mCenterY = top + height / 2.0;

        foreach (var kv in _canvasTiles)
        {
            if (kv.Key == movingKey)
                continue;

            var other = kv.Value;
            double oLeft = Canvas.GetLeft(other);
            double oTop = Canvas.GetTop(other);
            double oRight = oLeft + other.Width;
            double oBottom = oTop + other.Height;
            double oCenterX = oLeft + other.Width / 2.0;
            double oCenterY = oTop + other.Height / 2.0;

            // X 方向吸附候选：(新 left, 参考线 X)
            (double NewLeft, double LineX)[] xCandidates =
            [
                (oRight, oRight),                    // 贴合到对方右侧
                (oLeft - width, oLeft),              // 贴合到对方左侧
                (oLeft, oLeft),                      // 左边缘对齐
                (oRight - width, oRight),            // 右边缘对齐
                (oCenterX - width / 2.0, oCenterX)   // 水平中心对齐
            ];
            foreach (var cand in xCandidates)
            {
                double dist = Math.Abs(cand.NewLeft - left);
                if (dist < bestDx)
                {
                    bestDx = dist;
                    snappedLeft = cand.NewLeft;
                    guideX = cand.LineX;
                }
            }

            // Y 方向吸附候选：(新 top, 参考线 Y)
            (double NewTop, double LineY)[] yCandidates =
            [
                (oBottom, oBottom),                  // 贴合到对方下侧
                (oTop - height, oTop),               // 贴合到对方上侧
                (oTop, oTop),                        // 顶边缘对齐
                (oBottom - height, oBottom),         // 底边缘对齐
                (oCenterY - height / 2.0, oCenterY)  // 垂直中心对齐
            ];
            foreach (var cand in yCandidates)
            {
                double dist = Math.Abs(cand.NewTop - top);
                if (dist < bestDy)
                {
                    bestDy = dist;
                    snappedTop = cand.NewTop;
                    guideY = cand.LineY;
                }
            }
        }

        // 防止未使用变量警告
        _ = mCenterX;
        _ = mCenterY;

        return (snappedLeft, snappedTop, guideX, guideY);
    }

    private void UpdateSnapGuideLines(double? guideX, double? guideY)
    {
        ClearSnapGuideLines();

        var accentBrush = (Brush)Application.Current.Resources["AccentFillColorDefaultBrush"];

        if (guideX is double gx)
        {
            var line = new Microsoft.UI.Xaml.Shapes.Line
            {
                X1 = gx,
                Y1 = 0,
                X2 = gx,
                Y2 = LayoutCanvas.ActualHeight,
                Stroke = accentBrush,
                StrokeThickness = 1.5,
                StrokeDashArray = [4, 2],
                IsHitTestVisible = false
            };
            Canvas.SetZIndex(line, 40);
            LayoutCanvas.Children.Add(line);
            _snapGuideLines.Add(line);
        }

        if (guideY is double gy)
        {
            var line = new Microsoft.UI.Xaml.Shapes.Line
            {
                X1 = 0,
                Y1 = gy,
                X2 = LayoutCanvas.ActualWidth,
                Y2 = gy,
                Stroke = accentBrush,
                StrokeThickness = 1.5,
                StrokeDashArray = [4, 2],
                IsHitTestVisible = false
            };
            Canvas.SetZIndex(line, 40);
            LayoutCanvas.Children.Add(line);
            _snapGuideLines.Add(line);
        }
    }

    private void ClearSnapGuideLines()
    {
        foreach (var line in _snapGuideLines)
        {
            LayoutCanvas.Children.Remove(line);
        }
        _snapGuideLines.Clear();
    }

    /// <summary>
    /// 拖拽结束后在像素坐标系中精确吸附边缘，并在重叠时自动推到最近的无重叠边缘。
    /// </summary>
    private void ResolveOverlapAndSnap(string movedKey)
    {
        var active = _workingMonitors.Where(m => m.IsEnabled).ToList();
        if (active.Count <= 1)
            return;

        var moved = active.FirstOrDefault(m => m.Key == movedKey);
        if (moved == null)
            return;

        var others = active.Where(m => m.Key != movedKey).ToList();
        int mw = GetEffectiveWidth(moved);
        int mh = GetEffectiveHeight(moved);

        int snapPx = Math.Max(80, (int)(22 / Math.Max(_scale, 0.015)));

        // 第一步：像素级精确边缘吸附
        foreach (var o in others)
        {
            int ow = GetEffectiveWidth(o);
            int oh = GetEffectiveHeight(o);

            if (Math.Abs(moved.X - (o.X + ow)) <= snapPx) moved.X = o.X + ow;
            else if (Math.Abs((moved.X + mw) - o.X) <= snapPx) moved.X = o.X - mw;
            else if (Math.Abs(moved.X - o.X) <= snapPx) moved.X = o.X;
            else if (Math.Abs((moved.X + mw) - (o.X + ow)) <= snapPx) moved.X = o.X + ow - mw;
            else if (Math.Abs((moved.X + mw / 2) - (o.X + ow / 2)) <= snapPx) moved.X = o.X + ow / 2 - mw / 2;

            if (Math.Abs(moved.Y - (o.Y + oh)) <= snapPx) moved.Y = o.Y + oh;
            else if (Math.Abs((moved.Y + mh) - o.Y) <= snapPx) moved.Y = o.Y - mh;
            else if (Math.Abs(moved.Y - o.Y) <= snapPx) moved.Y = o.Y;
            else if (Math.Abs((moved.Y + mh) - (o.Y + oh)) <= snapPx) moved.Y = o.Y + oh - mh;
            else if (Math.Abs((moved.Y + mh / 2) - (o.Y + oh / 2)) <= snapPx) moved.Y = o.Y + oh / 2 - mh / 2;
        }

        // 第二步：若仍然与某台显示器重叠，则沿最小推出距离贴合到该显示器的外边缘
        foreach (var o in others)
        {
            int ow = GetEffectiveWidth(o);
            int oh = GetEffectiveHeight(o);

            int overlapX = Math.Min(moved.X + mw, o.X + ow) - Math.Max(moved.X, o.X);
            int overlapY = Math.Min(moved.Y + mh, o.Y + oh) - Math.Max(moved.Y, o.Y);

            if (overlapX > 0 && overlapY > 0)
            {
                int pushLeft = (moved.X + mw) - o.X;
                int pushRight = (o.X + ow) - moved.X;
                int pushUp = (moved.Y + mh) - o.Y;
                int pushDown = (o.Y + oh) - moved.Y;

                int minPush = Math.Min(Math.Min(pushLeft, pushRight), Math.Min(pushUp, pushDown));
                if (minPush == pushLeft) moved.X = o.X - mw;
                else if (minPush == pushRight) moved.X = o.X + ow;
                else if (minPush == pushUp) moved.Y = o.Y - mh;
                else moved.Y = o.Y + oh;
            }
        }
    }

    private void NormalizePrimaryOrigin()
    {
        var active = _workingMonitors.Where(m => m.IsEnabled).ToList();
        if (active.Count == 0)
            return;

        var primary = active.FirstOrDefault(m => m.IsPrimary) ?? active[0];
        foreach (var m in active)
        {
            m.IsPrimary = m.Key == primary.Key;
        }

        int dx = primary.X;
        int dy = primary.Y;
        if (dx != 0 || dy != 0)
        {
            foreach (var m in active)
            {
                m.X -= dx;
                m.Y -= dy;
            }
        }
    }

    private void RenderMonitorList()
    {
        _suppressToggleEvents = true;
        MonitorListPanel.Children.Clear();
        _monitorCards.Clear();
        _monitorDetailTexts.Clear();

        var cardBrush = (Brush)Application.Current.Resources["CardBackgroundFillColorDefaultBrush"];
        var strokeBrush = (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"];
        var accentBrush = (Brush)Application.Current.Resources["AccentFillColorDefaultBrush"];
        var subtleBrush = (Brush)Application.Current.Resources["SubtleFillColorSecondaryBrush"];

        foreach (var mon in _workingMonitors)
        {
            bool isSelected = mon.Key == _selectedKey;

            var row = new Grid { ColumnSpacing = 14 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            // 序号徽章
            var badge = new Border
            {
                Width = 36,
                Height = 36,
                CornerRadius = new CornerRadius(8),
                Background = mon.IsEnabled ? accentBrush : subtleBrush,
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = mon.DisplayNumber.ToString(),
                    FontSize = 16,
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Foreground = mon.IsEnabled
                        ? new SolidColorBrush(Colors.White)
                        : (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"]
                }
            };
            Grid.SetColumn(badge, 0);
            row.Children.Add(badge);

            // 名称与详情
            var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2 };
            var titleRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            titleRow.Children.Add(new TextBlock
            {
                Text = mon.FriendlyName,
                FontSize = 14,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center
            });

            if (mon.IsPrimary && mon.IsEnabled)
            {
                titleRow.Children.Add(new Border
                {
                    Background = subtleBrush,
                    CornerRadius = new CornerRadius(4),
                    Padding = new Thickness(6, 1, 6, 1),
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = new TextBlock
                    {
                        Text = "主显示器",
                        FontSize = 11,
                        Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"]
                    }
                });
            }

            var detailText = new TextBlock
            {
                Text = BuildMonitorDetailText(mon),
                FontSize = 12,
                Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"]
            };
            _monitorDetailTexts[mon.Key] = detailText;
            info.Children.Add(titleRow);
            info.Children.Add(detailText);
            Grid.SetColumn(info, 1);
            row.Children.Add(info);

            // 快捷“仅用此屏”按钮
            var onlyBtn = new Button
            {
                Content = "仅此屏",
                VerticalAlignment = VerticalAlignment.Center,
                Tag = mon.Key,
                Visibility = _workingMonitors.Count > 1 ? Visibility.Visible : Visibility.Collapsed
            };
            onlyBtn.Click += OnlyThisMonitorRowButton_Click;
            Grid.SetColumn(onlyBtn, 2);
            row.Children.Add(onlyBtn);

            // 启用开关
            var toggle = new ToggleSwitch
            {
                IsOn = mon.IsEnabled,
                OnContent = "启用",
                OffContent = "断开",
                MinWidth = 0,
                VerticalAlignment = VerticalAlignment.Center,
                Tag = mon.Key
            };
            toggle.Toggled += MonitorToggle_Toggled;
            Grid.SetColumn(toggle, 3);
            row.Children.Add(toggle);

            var card = new Border
            {
                Background = cardBrush,
                BorderBrush = isSelected ? accentBrush : strokeBrush,
                BorderThickness = new Thickness(1.5),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(14, 10, 14, 10),
                Tag = mon.Key,
                Child = row
            };
            card.PointerPressed += (_, _) => SelectMonitor(mon.Key);

            _monitorCards[mon.Key] = card;
            MonitorListPanel.Children.Add(card);
        }

        _suppressToggleEvents = false;
    }

    private void UpdateMonitorSelectionStyles()
    {
        var strokeBrush = (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"];
        var accentBrush = (Brush)Application.Current.Resources["AccentFillColorDefaultBrush"];

        foreach (var kv in _monitorCards)
        {
            bool isSelected = kv.Key == _selectedKey;
            kv.Value.BorderBrush = isSelected ? accentBrush : strokeBrush;
        }
    }

    private void SelectMonitor(string key)
    {
        if (_selectedKey == key)
            return;

        _selectedKey = key;
        RenderCanvas();
        UpdateMonitorSelectionStyles();
        UpdateActionButtons();
    }

    private void UpdateActionButtons()
    {
        var selected = _workingMonitors.FirstOrDefault(m => m.Key == _selectedKey);
        if (selected == null)
        {
            OnlySelectedButton.IsEnabled = false;
            SetPrimaryButton.IsEnabled = false;
            return;
        }

        OnlySelectedButton.IsEnabled = _workingMonitors.Count > 1 &&
                                       !(selected.IsEnabled && _workingMonitors.Count(m => m.IsEnabled) == 1);
        SetPrimaryButton.IsEnabled = selected.IsEnabled && !selected.IsPrimary;
    }

    private void MonitorToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_suppressToggleEvents || sender is not ToggleSwitch toggle || toggle.Tag is not string key)
            return;

        var mon = _workingMonitors.FirstOrDefault(m => m.Key == key);
        if (mon == null)
            return;

        if (!toggle.IsOn)
        {
            int activeCount = _workingMonitors.Count(m => m.IsEnabled);
            if (activeCount <= 1)
            {
                _suppressToggleEvents = true;
                toggle.IsOn = true;
                _suppressToggleEvents = false;
                ShowInfo("无法断开", "至少需要保留一个启用的显示器。", InfoBarSeverity.Warning);
                return;
            }

            mon.IsEnabled = false;
            mon.IsPrimary = false;

            var remainingActive = _workingMonitors.Where(m => m.IsEnabled).ToList();
            DisplayService.EnsureAdjacentLayout(remainingActive);
            NormalizePrimaryOrigin();
        }
        else
        {
            mon.IsEnabled = true;
            bool restoredPos = _displayService.TryRestoreSavedLayout(mon);
            if (mon.Width <= 0 || mon.Height <= 0)
            {
                mon.Width = mon.PreferredWidth;
                mon.Height = mon.PreferredHeight;
            }

            var others = _workingMonitors.Where(m => m.IsEnabled && m.Key != mon.Key).ToList();
            if (others.Count > 0 && !restoredPos)
            {
                // 仅在没有保存过相对位置时才放到现有最右侧
                int maxRight = others.Max(m => m.X + GetEffectiveWidth(m));
                var rightMost = others.OrderByDescending(m => m.X + GetEffectiveWidth(m)).First();
                mon.X = maxRight;
                mon.Y = rightMost.Y;
            }
            else if (others.Count == 0)
            {
                mon.X = 0;
                mon.Y = 0;
                mon.IsPrimary = true;
            }

            var activeNow = _workingMonitors.Where(m => m.IsEnabled).ToList();
            DisplayService.EnsureAdjacentLayout(activeNow);
            NormalizePrimaryOrigin();
        }

        _selectedKey = mon.Key;
        StatusInfoBar.IsOpen = false;
        SetDirty(true);
        RenderAll();
    }

    private void OnlyThisMonitorRowButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string key)
        {
            SetOnlyMonitor(key);
        }
    }

    private void OnlySelectedButton_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedKey != null)
        {
            SetOnlyMonitor(_selectedKey);
        }
    }

    private void SetOnlyMonitor(string targetKey)
    {
        var target = _workingMonitors.FirstOrDefault(m => m.Key == targetKey);
        if (target == null)
            return;

        foreach (var mon in _workingMonitors)
        {
            if (mon.Key == targetKey)
            {
                mon.IsEnabled = true;
                mon.IsPrimary = true;
                mon.X = 0;
                mon.Y = 0;
                if (mon.Width <= 0 || mon.Height <= 0)
                {
                    mon.Width = mon.PreferredWidth;
                    mon.Height = mon.PreferredHeight;
                }
            }
            else
            {
                mon.IsEnabled = false;
                mon.IsPrimary = false;
            }
        }

        _selectedKey = targetKey;
        StatusInfoBar.IsOpen = false;
        SetDirty(true);
        RenderAll();
    }

    private void SetPrimaryButton_Click(object sender, RoutedEventArgs e)
    {
        var target = _workingMonitors.FirstOrDefault(m => m.Key == _selectedKey);
        if (target == null || !target.IsEnabled)
            return;

        foreach (var m in _workingMonitors)
        {
            m.IsPrimary = m.Key == target.Key;
        }
        NormalizePrimaryOrigin();
        SetDirty(true);
        RenderAll();
    }

    private void ResetButton_Click(object sender, RoutedEventArgs e)
    {
        _workingMonitors = _originalMonitors.Select(m => m.Clone()).ToList();
        StatusInfoBar.IsOpen = false;
        SetDirty(false);
        RenderAll();
    }

    private void RefreshButton_Click(object sender, RoutedEventArgs e)
    {
        StatusInfoBar.IsOpen = false;
        LoadDisplays();
    }

    private async void AboutButton_Click(object sender, RoutedEventArgs e)
    {
        var secondaryBrush = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"];
        var accentBrush = (Brush)Application.Current.Resources["AccentFillColorDefaultBrush"];
        var dividerBrush = (Brush)Application.Current.Resources["DividerStrokeColorDefaultBrush"];

        var content = new StackPanel { Spacing = 12, MaxWidth = 440 };

        // 顶部信息：标题、版本、作者
        var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, VerticalAlignment = VerticalAlignment.Center };
        header.Children.Add(new Border
        {
            Width = 42,
            Height = 42,
            CornerRadius = new CornerRadius(10),
            Background = accentBrush,
            Child = new FontIcon
            {
                FontFamily = new FontFamily("Segoe Fluent Icons"),
                Glyph = "\uEBC6",
                FontSize = 20,
                Foreground = new SolidColorBrush(Colors.White),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        });

        var meta = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        meta.Children.Add(new TextBlock
        {
            Text = "ScreenSelector · 多屏快切",
            FontSize = 18,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
        });
        meta.Children.Add(new TextBlock
        {
            Text = "版本：V1.3.7   ·   作者：代码农场",
            FontSize = 12.5,
            Foreground = secondaryBrush
        });
        header.Children.Add(meta);
        content.Children.Add(header);

        content.Children.Add(new Microsoft.UI.Xaml.Shapes.Rectangle
        {
            Height = 1,
            Fill = dividerBrush
        });

        // 使用方法
        content.Children.Add(new TextBlock
        {
            Text = "使用方法",
            FontSize = 14,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
        });

        string[] tips =
        [
            "• 开关屏幕：在下方列表中启用或断开任意显示器（至少保留 1 台），也可点击「仅此屏」快速切换。",
            "• 自由排列：在上方画布中拖动显示器并自动边缘吸附，避免重叠。",
            "• 方向键微调：选中已启用显示器后，方向键每次移动 10px（Shift+方向键 1px，Ctrl+方向键 50px）。",
            "• 识别与主屏：点击「识别」在各屏显示编号；点击「设为主显示器」切换主屏。",
            "• 安全回滚：点击「应用」后有 15 秒确认倒计时，未确认将自动恢复原设置。",
            "• 系统托盘：关闭窗口隐藏至托盘；右键托盘图标可弹出 Win11 投影风格快捷菜单，一键切换单屏或扩展模式。",
            "• Win+O 快捷切换：在任意屏幕按住 Win 并按 O，在所有屏幕上同时弹出切换面板；按住 Win 不放连按 O 循环选择，松开 Win 自动执行（Esc 取消）。",
            "• 偏好记忆：自动记住每台显示器的刷新率、分辨率与多屏相对位置；切换不相邻屏幕时自动贴合。"
        ];

        var tipsPanel = new StackPanel { Spacing = 6 };
        foreach (var tip in tips)
        {
            tipsPanel.Children.Add(new TextBlock
            {
                Text = tip,
                FontSize = 12.5,
                TextWrapping = TextWrapping.Wrap,
                Foreground = secondaryBrush
            });
        }
        content.Children.Add(tipsPanel);

        var dialog = new ContentDialog
        {
            Title = "关于",
            Content = content,
            CloseButtonText = "关闭",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = RootGrid.XamlRoot
        };

        _isDialogOpen = true;
        try
        {
            await dialog.ShowAsync();
        }
        finally
        {
            _isDialogOpen = false;
        }
    }

    private void IdentifyButton_Click(object sender, RoutedEventArgs e)
    {
        CloseIdentifyWindows();

        var active = _workingMonitors.Where(m => m.IsEnabled).ToList();
        foreach (var mon in active)
        {
            var win = new IdentifyWindow(
                mon.DisplayNumber,
                mon.FriendlyName,
                mon.X,
                mon.Y,
                GetEffectiveWidth(mon),
                GetEffectiveHeight(mon));
            _identifyWindows.Add(win);
            win.Activate();
        }

        _identifyTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.5) };
        _identifyTimer.Tick += (_, _) => CloseIdentifyWindows();
        _identifyTimer.Start();
    }

    private void CloseIdentifyWindows()
    {
        _identifyTimer?.Stop();
        _identifyTimer = null;

        foreach (var win in _identifyWindows)
        {
            try { win.Close(); } catch { }
        }
        _identifyWindows.Clear();
    }

    private async void ApplyButton_Click(object sender, RoutedEventArgs e)
    {
        var enabled = _workingMonitors.Where(m => m.IsEnabled).ToList();
        if (enabled.Count == 0)
        {
            ShowInfo("无法应用", "至少需要保留一个启用的显示器。", InfoBarSeverity.Warning);
            return;
        }

        DisplaySnapshot? snapshot = null;
        try
        {
            snapshot = _displayService.CaptureSnapshot();
        }
        catch (Exception ex)
        {
            ShowInfo("无法保存当前配置快照", ex.Message, InfoBarSeverity.Error);
            return;
        }

        var (success, message) = _displayService.ApplyConfiguration(_workingMonitors, saveModeMemory: false);
        if (!success)
        {
            ShowInfo("应用失败", message, InfoBarSeverity.Error);
            return;
        }

        // 15 秒安全回滚确认对话框
        bool keep = await ShowRollbackConfirmationAsync();
        if (!keep)
        {
            var (restored, restoreMsg) = _displayService.RestoreSnapshot(snapshot);
            ShowInfo(restored ? "已恢复原设置" : "恢复失败", restoreMsg,
                restored ? InfoBarSeverity.Informational : InfoBarSeverity.Error);
        }
        else
        {
            DisplayService.SaveExtendSelectionIfMulti(_workingMonitors);
            DisplayService.SaveSecondOnlySelectionIfSingleExternal(_workingMonitors);
            ShowInfo("已保留新设置", "显示器配置已更新并保存。", InfoBarSeverity.Success);
        }

        LoadDisplays(preserveSelection: true);
    }

    private static string BuildMonitorDetailText(DisplayMonitor mon)
    {
        string scalePart = mon.IsEnabled && mon.ScalePercent > 0 ? $" · {mon.ScalePercent}%" : "";
        string statePart = mon.IsEnabled ? $" · 位置 {mon.PositionText}" : " · 未启用";
        return $"{mon.ConnectionType} · {mon.ResolutionText}{scalePart}{statePart}";
    }

    private void UpdateMonitorDetailTexts()
    {
        foreach (var mon in _workingMonitors)
        {
            if (_monitorDetailTexts.TryGetValue(mon.Key, out var tb))
            {
                tb.Text = BuildMonitorDetailText(mon);
            }
        }
    }

    private void RootGrid_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (_isDialogOpen || _isDragging)
            return;

        if (e.OriginalSource is TextBox)
            return;

        int dx = 0;
        int dy = 0;

        switch (e.Key)
        {
            case Windows.System.VirtualKey.Left: dx = -1; break;
            case Windows.System.VirtualKey.Right: dx = 1; break;
            case Windows.System.VirtualKey.Up: dy = -1; break;
            case Windows.System.VirtualKey.Down: dy = 1; break;
            default: return;
        }

        var mon = _workingMonitors.FirstOrDefault(m => m.Key == _selectedKey && m.IsEnabled);
        if (mon == null)
            return;

        // 默认 10px；按住 Shift 精细微调 1px；按住 Ctrl 快速移动 50px
        bool shiftDown = InputKeyboardSource.GetKeyStateForCurrentThread(Windows.System.VirtualKey.Shift)
            .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
        bool ctrlDown = InputKeyboardSource.GetKeyStateForCurrentThread(Windows.System.VirtualKey.Control)
            .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);

        int step = shiftDown ? 1 : (ctrlDown ? 50 : 10);

        mon.X += dx * step;
        mon.Y += dy * step;

        NormalizePrimaryOrigin();
        SetDirty(true);

        // 只刷新画布位置与详情文字，不重建 ToggleSwitch 列表，避免开关闪烁
        RenderCanvas();
        UpdateMonitorDetailTexts();
        UpdateActionButtons();

        e.Handled = true;
    }

    private async Task<bool> ShowRollbackConfirmationAsync()
    {
        int remaining = 15;
        var text = new TextBlock
        {
            Text = $"将在 {remaining} 秒后自动恢复之前的显示设置。",
            TextWrapping = TextWrapping.Wrap
        };

        var dialog = new ContentDialog
        {
            Title = "是否保留这些显示设置？",
            Content = text,
            PrimaryButtonText = "保留更改",
            CloseButtonText = "恢复",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = RootGrid.XamlRoot
        };

        bool kept = false;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        timer.Tick += (_, _) =>
        {
            remaining--;
            if (remaining <= 0)
            {
                timer.Stop();
                dialog.Hide();
            }
            else
            {
                text.Text = $"将在 {remaining} 秒后自动恢复之前的显示设置。";
            }
        };
        timer.Start();

        _isDialogOpen = true;
        try
        {
            var result = await dialog.ShowAsync();
            kept = result == ContentDialogResult.Primary;
        }
        finally
        {
            _isDialogOpen = false;
            timer.Stop();
        }
        return kept;
    }

    private void ShowInfo(string title, string message, InfoBarSeverity severity)
    {
        StatusInfoBar.Title = title;
        StatusInfoBar.Message = message;
        StatusInfoBar.Severity = severity;
        StatusInfoBar.IsOpen = true;
    }

    private static int GetEffectiveWidth(DisplayMonitor mon) =>
        mon.Width > 0 ? mon.Width : Math.Max(640, mon.PreferredWidth);

    private static int GetEffectiveHeight(DisplayMonitor mon) =>
        mon.Height > 0 ? mon.Height : Math.Max(480, mon.PreferredHeight);
}
