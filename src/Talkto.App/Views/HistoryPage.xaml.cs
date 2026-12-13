using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Talkto.App.Services;
using Talkto.Core.Engine;
using Talkto.Core.Export;
using Talkto.Core.Storage;
using Talkto.Core.Text;
using Talkto.App.Views.Notes;
using Windows.ApplicationModel.DataTransfer;

namespace Talkto.App.Views;

internal sealed class HistoryItem(DictationRecord record)
{
    public DictationRecord Record => record;
    public long Id => record.Id;

    public string Preview => record.Status switch
    {
        "ok" => record.Text,
        "empty" => "No speech detected",
        _ => "Failed: " + (record.Error ?? "unknown error"),
    };

    public string Subtitle
    {
        get
        {
            var local = record.CreatedUtc.ToLocalTime();
            var day = local.Date == DateTime.Today ? "Today" : local.Date == DateTime.Today.AddDays(-1) ? "Yesterday"
                : local.ToString("d MMM", CultureInfo.CurrentCulture);
            return $"{day} {local:t} · {record.DurationMs / 1000.0:0.#} s";
        }
    }
}

internal sealed partial class HistoryPage : UserControl
{
    private readonly AppHost _host;
    private readonly MainWindow _window;
    private readonly DispatcherQueueTimer _debounce;
    private string? _lastExport;

    public ObservableCollection<HistoryItem> Items { get; } = [];

    public HistoryPage(AppHost host, MainWindow window)
    {
        (_host, _window) = (host, window);
        InitializeComponent();
        _debounce = DispatcherQueue.GetForCurrentThread().CreateTimer();
        _debounce.Interval = TimeSpan.FromMilliseconds(200); _debounce.IsRepeating = false;
        _debounce.Tick += (_, _) => Reload();
        Loaded += (_, _) => { _host.Controller.HistoryChanged += OnHistoryChanged; Reload(); };
        Unloaded += (_, _) => _host.Controller.HistoryChanged -= OnHistoryChanged;
        ShowDetail(null);
    }

    private void OnHistoryChanged() => DispatcherQueue.TryEnqueue(Reload);

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e) { _debounce.Stop(); _debounce.Start(); }

    private void Reload()
    {
        var selectedId = (List.SelectedItem as HistoryItem)?.Id;
        var query = SearchBox.Text;
        Items.Clear();
        foreach (var r in _host.Store.Search(query, 300)) Items.Add(new HistoryItem(r));

        EmptyText.Visibility = Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyText.Text = string.IsNullOrWhiteSpace(query)
            ? $"Nothing yet. Hold {_host.Settings.Hotkey} and speak."
            : "No dictations match your search.";

        List.SelectedItem = Items.FirstOrDefault(i => i.Id == selectedId) ?? Items.FirstOrDefault();
    }

    private void List_SelectionChanged(object sender, SelectionChangedEventArgs e) => ShowDetail(List.SelectedItem as HistoryItem);

    private void ShowDetail(HistoryItem? item)
    {
        bool has = item != null;
        CopyButton.IsEnabled = ExportButton.IsEnabled = NoteButton.IsEnabled = has && item!.Record.Status == "ok";
        DeleteButton.IsEnabled = has;
        if (item == null) { Meta.Text = ""; Body.Text = "Select a dictation to see it here."; TagsText.Text = ""; Sound.Visibility = Visibility.Collapsed; SoundChips.Children.Clear(); AccentText.Text = ""; return; }

        var r = item.Record;
        Meta.Text = $"{item.Subtitle} · {EngineModels.DisplayName(r.Model)} model · {r.LatencyMs / 1000.0:0.0} s to finish";
        Body.Text = r.Status == "ok" ? r.Text : item.Preview;
        var tags = r.Tags.Where(t => !t.StartsWith("emphasis:", StringComparison.Ordinal)).ToList();
        // How it sounded: the stored annotated text, drawn with tone, emphasis, pauses and sounds.
        var parsed = AnnotatedTranscript.Parse(r.Status == "ok" ? r.RawText : null);
        Sound.Visibility = parsed.HasAnnotations ? Visibility.Visible : Visibility.Collapsed;
        if (parsed.HasAnnotations) ToneRender.Fill(SoundPara, SoundChips, AccentText, parsed, ActualTheme == ElementTheme.Dark);
        else { SoundChips.Children.Clear(); AccentText.Text = ""; }
        TagsText.Text = !parsed.HasAnnotations && r.Status == "ok" && r.Model != "kitten-asr-small-enhanced" && r.Model != "kitten-asr-medium-enhanced" ? "This model does not sense tone." : "";
    }

    private void SaveNote_Click(object sender, RoutedEventArgs e)
    {
        if (List.SelectedItem is not HistoryItem item) return;
        var r = item.Record;
        _host.CreateVoiceNote(new DictationResult(r.Text, r.RawText, AnnotatedTranscript.Parse(r.RawText).DominantTone, r.AudioPath, r.DurationMs, r.Id));
        Tell(InfoBarSeverity.Success, "Saved as a note. Find it on the Notes page.");
    }

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        if (List.SelectedItem is not HistoryItem item) return;
        try
        {
            var data = new DataPackage();
            data.SetText(item.Record.Text);
            Clipboard.SetContent(data);
            Tell(InfoBarSeverity.Success, "Copied to the clipboard.");
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or UnauthorizedAccessException)
        {
            Tell(InfoBarSeverity.Error, "Couldn't copy: another app is using the clipboard. Try again.");
        }
    }

    private async void Export_Click(object sender, RoutedEventArgs e)
    {
        if (List.SelectedItem is not HistoryItem item) return;
        try
        {
            var folder = _host.Settings.ExportFolder;
            if (string.IsNullOrWhiteSpace(folder))
            {
                folder = await Pickers.PickFolderAsync(_window.Hwnd);
                if (folder == null) return;
                _host.Settings.ExportFolder = folder; _host.SaveSettings();
            }
            var path = MarkdownExporter.Export(item.Record, folder);
            Tell(InfoBarSeverity.Success, "Saved " + Path.GetFileName(path), path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Tell(InfoBarSeverity.Error, "Couldn't export: " + ex.Message + " Choose another folder in Settings.", null);
        }
    }

    private async void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (List.SelectedItem is not HistoryItem item) return;
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot, Title = "Delete this dictation?",
            Content = "The text and its audio recording will be removed. This can't be undone.",
            PrimaryButtonText = "Delete", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Close,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

        _host.Store.Delete(item.Id);
        bool audioLeft = false;
        if (item.Record.AudioPath is { } audio)
            try { File.Delete(audio); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { audioLeft = true; Log.Info("history: could not delete " + audio + ": " + ex.Message); }
        Reload();
        if (audioLeft) Tell(InfoBarSeverity.Warning, "Deleted, but the audio file couldn't be removed. It is in the audio folder under Open data folder.");
        else Tell(InfoBarSeverity.Informational, "Deleted.");
    }

    private void Tell(InfoBarSeverity severity, string message, string? exportedPath = null)
    {
        _lastExport = exportedPath;
        Notice.Severity = severity; Notice.Message = message; Notice.IsOpen = true;
        ShowInFolder.Visibility = exportedPath == null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void ShowInFolder_Click(object sender, RoutedEventArgs e)
    {
        if (_lastExport != null) Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{_lastExport}\"") { UseShellExecute = true });
    }
}
