using Microsoft.UI.Xaml;
using Talkto.App.Services;

namespace Talkto.App;

public partial class App : Application
{
    private Mutex? _singleInstance;
    private AppHost? _host;

    public App()
    {
        InitializeComponent();
        UnhandledException += (_, e) => { Log.Info("unhandled: " + e.Exception); e.Handled = true; };
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        _singleInstance = new Mutex(true, @"Local\talkto-single-instance", out bool first);
        if (!first) { Exit(); return; }  // already running in the tray

        _host = new AppHost();
        _host.Start();
    }
}
