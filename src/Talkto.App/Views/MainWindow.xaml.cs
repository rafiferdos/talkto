using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Talkto.App.Services;
using Talkto.App.Views.Notes;
using Talkto.Core.Notes;
using Windows.Graphics;
using Windows.Win32;
using WinRT.Interop;

namespace Talkto.App.Views;

/// <summary>Notes, history, word list, models and settings. Created when opened and destroyed when closed.</summary>
internal sealed partial class MainWindow : Window
{
    private readonly AppHost _host;

    public nint Hwnd => WindowNative.GetWindowHandle(this);

    public MainWindow(AppHost host)
    {
        _host = host;
        InitializeComponent();
        ExtendsContentIntoTitleBar = true;
        ApplyTheme();
        Activated += (_, e) => (PageHost.Content as NotesPage)?.SetActive(e.WindowActivationState != WindowActivationState.Deactivated);
        Closed += (_, _) => _host.NotesChanged -= RefreshLabels;
        _host.NotesChanged += RefreshLabels;
        Nav.Loaded += (_, _) => RefreshLabels();
        SetTitleBar(AppTitleBar);

        double scale = PInvoke.GetDpiForWindow(new Windows.Win32.Foundation.HWND(Hwnd)) / 96.0;
        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        int w = Math.Min((int)(1240 * scale), area.Width), h = Math.Min((int)(820 * scale), area.Height);
        AppWindow.MoveAndResize(new RectInt32(area.X + (area.Width - w) / 2, area.Y + (area.Height - h) / 2, w, h));
    }

    /// <summary>Applies the Theme setting (System, Light or Dark) to the whole window.</summary>
    public void ApplyTheme()
    {
        if (Content is FrameworkElement root)
            root.RequestedTheme = _host.Settings.Theme switch { "light" => ElementTheme.Light, "dark" => ElementTheme.Dark, _ => ElementTheme.Default };
    }

    public void NavigateTo(MainPage page)
    {
        var tag = page.ToString();
        foreach (var item in Nav.MenuItems.Concat(Nav.FooterMenuItems).OfType<NavigationViewItem>())
            if ((string)item.Tag == tag) { Nav.SelectedItem = item; return; }
    }

    public bool IsNotesPageShown => PageHost.Content is NotesPage;

    /// <summary>True if no text box other than the notes editor has the keyboard (so dictating should not type into it).</summary>
    public bool NoTextFieldFocused => !(FocusManager.GetFocusedElement(Content.XamlRoot) is TextBox);

    /// <summary>Gives dictated text to the editor if one is open. True if it took it.</summary>
    public bool TryAcceptDictation(string text) => PageHost.Content is NotesPage p && p.TryAppendToEditor(text);

    private string[] _shownLabels = [];

    /// <summary>One nav item per label under Notes (Keep's rail), plus "Edit labels". Rebuilt only when the set of labels changes.</summary>
    private void RefreshLabels()
    {
        var labels = _host.Notes.GetLabels().ToArray();
        if (labels.SequenceEqual(_shownLabels, StringComparer.Ordinal)) return;
        _shownLabels = labels;
        var selected = Nav.SelectedItem as NavigationViewItem;
        var items = Nav.MenuItems;
        for (int i = items.Count - 1; i >= 0; i--)
            if (items[i] is NavigationViewItem n && ((string)n.Tag).StartsWith("Label:", StringComparison.Ordinal) || items[i] is NavigationViewItem e && (string)e.Tag == "EditLabels") items.RemoveAt(i);
        int at = 1; // right after Notes
        foreach (var l in labels) items.Insert(at++, new NavigationViewItem { Content = l, Tag = "Label:" + l, Icon = new FontIcon { Glyph = "" } });
        items.Insert(at, new NavigationViewItem { Content = "Edit labels", Tag = "EditLabels", Icon = new FontIcon { Glyph = "" }, SelectsOnInvoked = false });
        if (selected != null && ((string)selected.Tag).StartsWith("Label:", StringComparison.Ordinal) && !labels.Contains(((string)selected.Tag)[6..]))
            NavigateTo(MainPage.Notes);   // the label you were looking at was deleted
    }

    private async void Nav_ItemInvoked(NavigationView sender, NavigationViewItemInvokedEventArgs args)
    {
        if (args.InvokedItemContainer?.Tag as string != "EditLabels") return;
        await LabelsDialog.ShowAsync(Content.XamlRoot, _host.Notes);
        _shownLabels = ["\0"]; RefreshLabels();   // names may have changed
    }

    private void Nav_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        var tag = args.SelectedItemContainer?.Tag as string;
        if (tag != null && tag.StartsWith("Label:", StringComparison.Ordinal)) { PageHost.Content = new NotesPage(_host, this, NoteView.Notes, tag[6..]); return; }
        PageHost.Content = tag switch
        {
            "Archive" => new NotesPage(_host, this, NoteView.Archive),
            "Trash" => new NotesPage(_host, this, NoteView.Trash),
            "History" => new HistoryPage(_host, this),
            "WordList" => new WordListPage(_host),
            "Models" => new ModelsPage(_host),
            "Settings" => new SettingsPage(_host, this),
            _ => new NotesPage(_host, this, NoteView.Notes),
        };
    }
}
