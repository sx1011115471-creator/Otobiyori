// BY @YUZUCREATION
using System.Windows;
using System.Windows.Threading;

namespace Otobiyori;

public partial class App : Application
{
    private SingleInstanceActivation? _instance;
    private PlaybackTray? _tray;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        _instance = SingleInstanceActivation.Start(() => Dispatcher.BeginInvoke(DispatcherPriority.Normal, () =>
        {
            if (MainWindow is MainWindow window) window.RevealFromDesktop();
        }));
        if (_instance is null)
        {
            Shutdown();
            return;
        }

        var window = new MainWindow();
        MainWindow = window;
        _tray = new PlaybackTray(window);
        window.Open();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _tray?.Dispose();
        _instance?.Dispose();
        base.OnExit(e);
    }
}
