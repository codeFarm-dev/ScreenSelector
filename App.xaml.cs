using Microsoft.UI.Xaml;

namespace ScreenSelector;

public partial class App : Application
{
    private Window? _mainWindow;

    public App()
    {
        InitializeComponent();
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        bool startMinimized = Environment.GetCommandLineArgs()
            .Any(a => string.Equals(a, Services.StartupService.MinimizedArg, StringComparison.OrdinalIgnoreCase));

        _mainWindow = new MainWindow(startMinimized);
        if (!startMinimized)
        {
            _mainWindow.Activate();
        }
    }
}
