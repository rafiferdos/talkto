using System.Collections.ObjectModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Talkto.App.Services;

namespace Talkto.App.Views;

internal sealed class WordRow(long id, string find, string replace)
{
    public long Id { get; } = id;
    public string Find { get; set; } = find;
    public string Replace { get; set; } = replace;
}

internal sealed partial class WordListPage : UserControl
{
    private readonly AppHost _host;
    public ObservableCollection<WordRow> Rows { get; } = [];

    public WordListPage(AppHost host)
    {
        _host = host;
        InitializeComponent();
        Reload();
    }

    private void Reload()
    {
        Rows.Clear();
        foreach (var w in _host.Store.GetWords()) Rows.Add(new WordRow(w.Id, w.Find, w.Replace));
        EmptyText.Visibility = Rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Fail(string message) { Notice.Message = message; Notice.IsOpen = true; }

    private void New_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Enter) { Add_Click(sender, e); e.Handled = true; }
    }

    private void Add_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            _host.Store.AddWord(NewFind.Text.Trim(), NewReplace.Text);
            NewFind.Text = NewReplace.Text = "";
            Notice.IsOpen = false;
            Reload();
            NewFind.Focus(FocusState.Programmatic);
        }
        catch (ArgumentException ex) { Fail(ex.Message); }
    }

    private void Row_LostFocus(object sender, RoutedEventArgs e)
    {
        if (sender is not TextBox box || box.DataContext is not WordRow row) return;
        var find = box.Tag as string == "find" ? box.Text.Trim() : row.Find;
        var replace = box.Tag as string == "replace" ? box.Text : row.Replace;
        if (find == row.Find && replace == row.Replace) return;
        try
        {
            _host.Store.UpdateWord(row.Id, find, replace);
            row.Find = find; row.Replace = replace;
            Notice.IsOpen = false;
        }
        catch (ArgumentException ex) { Fail(ex.Message); Reload(); } // reload puts the old value back
    }

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: WordRow row }) { _host.Store.DeleteWord(row.Id); Reload(); }
    }
}
