using System.Windows;

namespace VisionInspector.App;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var window = new MainWindow(LaunchOptions.Parse(e.Args));
        window.Show();
    }
}
