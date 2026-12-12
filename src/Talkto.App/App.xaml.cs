using Microsoft.UI.Xaml;
using Talkto.App.Services;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.WindowsAndMessaging;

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
        if (!first)
        {   // already running (maybe only in the tray, with nothing on screen): ask it to open its window so this launch visibly does something
            try { EventWaitHandle.OpenExisting(ShowEventName).Set(); } catch (Exception e) when (e is WaitHandleCannotBeOpenedException or UnauthorizedAccessException) { }
            Exit(); return;
        }

        try
        {
            _host = new AppHost();
            _host.Start();
            WatchForSecondLaunch();
        }
        catch (Exception e)
        {   // a failed start must be visible, and must not leave a zombie process holding the single-instance mutex
            Log.Info("startup failed: " + e);
            ShowFatal("talkto couldn't start.\n\n" + e.Message + "\n\nDetails are in " + Paths.LogFile);
            _host?.Dispose();
            _singleInstance?.ReleaseMutex();
            Exit();
        }
    }

    private const string ShowEventName = @"Local\talkto-show";
    private EventWaitHandle? _showEvent;

    private void WatchForSecondLaunch()
    {
        _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
        var thread = new Thread(() => { while (_showEvent.WaitOne()) _host?.ShowMain(MainPage.History); }) { IsBackground = true, Name = "show-main-signal" };
        thread.Start();
    }

    private static void ShowFatal(string text) =>
        PInvoke.MessageBox(HWND.Null, text, "talkto", MESSAGEBOX_STYLE.MB_OK | MESSAGEBOX_STYLE.MB_ICONERROR);
}
