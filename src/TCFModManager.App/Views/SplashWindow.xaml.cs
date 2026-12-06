using System.Windows;
using System.Windows.Input;

namespace TCFModManager.App.Views;

// OPEN-87 Part C, C-Q4: the splash window - see SplashWindow.xaml and StartupWindows.
public partial class SplashWindow : Window
{
    public SplashWindow()
    {
        InitializeComponent();

        Icon = AppIcons.ForWindow;
        AppIcon.Source = AppIcons.ForTitleBar;
        SourceInitialized += (_, _) => DwmWindow.RoundCorners(this);
        ContentRendered += (_, _) => SizeToContent = SizeToContent.Manual;
    }

    private void Window_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }
}
