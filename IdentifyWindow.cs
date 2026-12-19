using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using Windows.UI;
using WinRT.Interop;

namespace ScreenSelector;

/// <summary>
/// 在指定显示器左下角临时显示大号数字标识的无边框置顶窗口。
/// </summary>
public sealed class IdentifyWindow : Window
{
    public IdentifyWindow(int displayNumber, string friendlyName, int monitorX, int monitorY, int monitorWidth, int monitorHeight)
    {
        var card = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(230, 32, 32, 32)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(120, 255, 255, 255)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(24, 16, 24, 16),
            Child = new StackPanel
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Spacing = 4,
                Children =
                {
                    new TextBlock
                    {
                        Text = displayNumber.ToString(),
                        FontSize = 68,
                        FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                        Foreground = new SolidColorBrush(Colors.White),
                        HorizontalAlignment = HorizontalAlignment.Center
                    },
                    new TextBlock
                    {
                        Text = friendlyName,
                        FontSize = 13,
                        Foreground = new SolidColorBrush(Color.FromArgb(200, 255, 255, 255)),
                        HorizontalAlignment = HorizontalAlignment.Center,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        MaxWidth = 170
                    }
                }
            }
        };

        Content = card;

        var hwnd = WindowNative.GetWindowHandle(this);
        var windowId = Win32Interop.GetWindowIdFromWindow(hwnd);
        var appWindow = AppWindow.GetFromWindowId(windowId);

        if (appWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.SetBorderAndTitleBar(false, false);
            presenter.IsResizable = false;
            presenter.IsMinimizable = false;
            presenter.IsMaximizable = false;
            presenter.IsAlwaysOnTop = true;
        }

        const int winW = 200;
        const int winH = 150;
        const int margin = 48;

        int posX = monitorX + margin;
        int posY = monitorY + monitorHeight - winH - margin;
        if (posY < monitorY)
        {
            posY = monitorY + margin;
        }

        appWindow.MoveAndResize(new RectInt32(posX, posY, winW, winH));
        appWindow.IsShownInSwitchers = false;
    }
}
