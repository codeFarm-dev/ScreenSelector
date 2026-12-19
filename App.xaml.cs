using Microsoft.UI.Xaml;

namespace ScreenSelector;

public partial class App : Application
{
    private const string SingleInstanceMutexName = @"Local\ScreenSelector_SingleInstance_Mutex";
    private Mutex? _singleInstanceMutex;
    private Window? _mainWindow;

    public App()
    {
        _singleInstanceMutex = new Mutex(initiallyOwned: true, SingleInstanceMutexName, out bool isNewInstance);
        if (!isNewInstance)
        {
            _singleInstanceMutex.Dispose();
            _singleInstanceMutex = null;
            Environment.Exit(0);
            return;
        }

        InitializeComponent();
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        if (_singleInstanceMutex == null)
            return;

        // 启动时默认静默驻留系统托盘，仅在菜单点击「显示主界面」时打开主窗口
        _mainWindow = new MainWindow(startMinimized: true);
    }
}
