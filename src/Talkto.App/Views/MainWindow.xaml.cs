using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Talkto.App.Services;
using Windows.Graphics;
using Windows.Win32;
using WinRT.Interop;

namespace Talkto.App.Views;

/// <summary>History, word list and settings. Created when opened and destroyed when closed.</summary>
internal sealed partial class MainWindow : Window
{
    private readonly AppHost _host;

    public nint Hwnd => WindowNative.GetWindowHandle(this);

    public MainWindow(AppHost host)
    {
        _host = host;
        InitializeComponent();
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);

        double scale = PInvoke.GetDpiForWindow(new Windows.Win32.Foundation.HWND(Hwnd)) / 96.0;
        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        int w = Math.Min((int)(1040 * scale), area.Width), h = Math.Min((int)(720 * scale), area.Height);
        AppWindow.MoveAndResize(new RectInt32(area.X + (area.Width - w) / 2, area.Y + (area.Height - h) / 2, w, h));
    }

    public void NavigateTo(MainPage page)
    {
        var tag = page.ToString();
        foreach (var item in Nav.MenuItems.Concat(Nav.FooterMenuItems).OfType<NavigationViewItem>())
            if ((string)item.Tag == tag) { Nav.SelectedItem = item; return; }
    }

    private void Nav_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        PageHost.Content = (args.SelectedItemContainer?.Tag as string) switch
        {
            "WordList" => new WordListPage(_host),
            "Models" => new ModelsPage(_host),
            "Settings" => new SettingsPage(_host, this),
            _ => new HistoryPage(_host, this),
        };
    }
}
