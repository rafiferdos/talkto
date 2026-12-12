using System.Collections.ObjectModel;
using System.ComponentModel;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Talkto.App.Services;
using Talkto.Core.Export;
using Talkto.Core.Notes;
using Talkto.Core.Orb;
using Talkto.Core.Text;
using Windows.ApplicationModel.DataTransfer;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage;
using Windows.System;
using Windows.UI;

using DispatcherQueueTimer = Microsoft.UI.Dispatching.DispatcherQueueTimer;

namespace Talkto.App.Views.Notes;

/// <summary>A checklist row while editing. INotifyPropertyChanged by hand so x:Bind works without reflection (Native AOT).</summary>
internal sealed class EditItem(string text, bool done) : INotifyPropertyChanged
{
    private string _text = text; private bool _checked = done;
    public event PropertyChangedEventHandler? PropertyChanged;
    public string Text { get => _text; set { if (_text == value) return; _text = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Text))); } }
    public bool Checked { get => _checked; set { if (_checked == value) return; _checked = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Checked))); } }
}

internal sealed class ImageVm(string path)
{
    public string Path => path;
    public BitmapImage? Source { get; } = File.Exists(path) ? new BitmapImage(new Uri(path)) { DecodePixelWidth = 1200 } : null;
}

/// <summary>Saves pictures into the app's data folder (a note owns its copies, so deleting the original never breaks a note).</summary>
internal static class ImageStore
{
    private static string NewPath(string ext)
    {
        var now = DateTime.Now;
        var dir = Path.Combine(Paths.ImagesDir, now.ToString("yyyy"), now.ToString("MM"));
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, now.ToString("yyyyMMdd-HHmmss-") + Guid.NewGuid().ToString("N")[..6] + ext);
    }

    public static string Copy(string source)
    {
        var ext = Path.GetExtension(source).ToLowerInvariant();
        var dest = NewPath(ext.Length is > 1 and <= 6 ? ext : ".png");
        File.Copy(source, dest);
        return dest;
    }

    /// <summary>A picture from the clipboard or a drop, saved as PNG.</summary>
    public static async Task<string> SaveBitmapAsync(Windows.Storage.Streams.RandomAccessStreamReference reference)
    {
        using var stream = await reference.OpenReadAsync();
        var decoder = await Windows.Graphics.Imaging.BitmapDecoder.CreateAsync(stream);
        using var bitmap = await decoder.GetSoftwareBitmapAsync();
        var dest = NewPath(".png");
        using var file = new FileStream(dest, FileMode.CreateNew, FileAccess.Write);
        using var outStream = file.AsRandomAccessStream();
        var encoder = await Windows.Graphics.Imaging.BitmapEncoder.CreateAsync(Windows.Graphics.Imaging.BitmapEncoder.PngEncoderId, outStream);
        encoder.SetSoftwareBitmap(bitmap);
        await encoder.FlushAsync();
        return dest;
    }
}

/// <summary>
/// The note editor: one sheet for new and existing notes. Text or checklist, colour, labels, pictures, a voice note's recording and
/// how it sounded. Saves by itself a moment after you stop typing and when it closes; an empty note is never kept.
/// </summary>
internal sealed partial class NoteEditor : UserControl
{
    private AppHost? _host;
    private Note _note = Note.Blank();
    private readonly ObservableCollection<EditItem> _open = [], _done = [];
    private readonly ObservableCollection<ImageVm> _images = [];
    private List<string> _labels = [];
    private string _color = NoteColors.Default;
    private bool _pinned, _loading, _dirty;
    private readonly DispatcherQueueTimer _autosave;
    private MediaPlayer? _player;
    private readonly DispatcherQueueTimer _playTimer;
    private bool _seeking;

    public event Action? Closed;
    /// <summary>The dictate button was pressed (the page decides whether that starts or stops a recording).</summary>
    public event Action? MicPressed;
    /// <summary>A short message for the page's bar ("Saved ...", "Copied").</summary>
    public event Action<string>? Notice;
    public nint Hwnd { get; set; }

    public bool IsOpen => Visibility == Visibility.Visible;
    private bool Dark => ActualTheme == ElementTheme.Dark;
    private bool Trashed => _note.TrashedUtc != null;

    public NoteEditor()
    {
        InitializeComponent();
        OpenItems.ItemsSource = _open; DoneItems.ItemsSource = _done; ImageStrip.ItemsSource = _images;
        var q = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
        _autosave = q.CreateTimer(); _autosave.Interval = TimeSpan.FromMilliseconds(600); _autosave.IsRepeating = false; _autosave.Tick += (_, _) => Save();
        _playTimer = q.CreateTimer(); _playTimer.Interval = TimeSpan.FromMilliseconds(250); _playTimer.Tick += (_, _) => UpdatePlayback();
        BodyBox.Paste += async (_, e) => await OnPasteAsync(e);
        TitleBox.Paste += async (_, e) => await OnPasteAsync(e);
        ActualThemeChanged += (_, _) => { if (IsOpen) ApplyColor(); };
    }

    public void Attach(AppHost host) => _host = host;

    // ---- open / close ---------------------------------------------------------------------------------

    public void Open(Note note)
    {
        _loading = true; _dirty = false;
        _note = note; _color = note.Color; _pinned = note.Pinned; _labels = [.. note.Labels];
        TitleBox.Text = note.Title; BodyBox.Text = note.Body;
        _open.Clear(); _done.Clear();
        foreach (var i in note.Items) (i.Checked ? _done : _open).Add(new EditItem(i.Text, i.Checked));
        _images.Clear(); foreach (var p in note.Images) _images.Add(new ImageVm(p));
        ShowKind(note.Kind);
        ShowVoice();
        bool trashed = note.TrashedUtc != null;
        TrashBanner.Visibility = trashed ? Visibility.Visible : Visibility.Collapsed;
        Tools.Visibility = trashed ? Visibility.Collapsed : Visibility.Visible;
        TitleBox.IsReadOnly = BodyBox.IsReadOnly = trashed;
        AddItemBtn.Visibility = trashed ? Visibility.Collapsed : Visibility.Visible;
        PinBtn.Visibility = trashed ? Visibility.Collapsed : Visibility.Visible;
        RefreshChrome();
        Visibility = Visibility.Visible;
        _loading = false;
        DispatcherQueue.TryEnqueue(() =>
        {
            if (trashed) return;
            if (note.Kind == NoteKind.List && _open.Count == 0 && _done.Count == 0) { AddItemFocus(); }
            else if (note.Id == 0) (note.Kind == NoteKind.List ? (Control)TitleBox : BodyBox).Focus(FocusState.Programmatic);
        });
    }

    public void OpenNew(NoteKind kind, string? label = null)
    {
        var n = Note.Blank(kind);
        if (label != null) n = n with { Labels = [label] };
        Open(n);
    }

    /// <summary>Saves, drops the note if it ended up empty, stops playback and hides the sheet.</summary>
    public void Close()
    {
        if (!IsOpen) return;
        _autosave.Stop();
        if (!Trashed)
        {
            var n = Compose();
            if (n.IsEmpty)
            {
                if (_note.Id != 0 && _host != null) { AppHost.DeleteFiles(_host.Notes.DeletePermanently(_note.Id)); _host.RaiseNotesChanged(); }
            }
            else if (_dirty || _note.Id == 0) Save();
        }
        StopAudio();
        Visibility = Visibility.Collapsed;
        Closed?.Invoke();
    }

    private void ShowKind(NoteKind kind)
    {
        BodyBox.Visibility = kind == NoteKind.Text ? Visibility.Visible : Visibility.Collapsed;
        ListPanel.Visibility = kind == NoteKind.List ? Visibility.Visible : Visibility.Collapsed;
        RefreshDone();
    }

    private bool IsList => ListPanel.Visibility == Visibility.Visible;

    // ---- compose and save -------------------------------------------------------------------------------

    private Note Compose()
    {
        var items = _open.Concat(_done).Where(i => i.Text.Trim().Length > 0).Select(i => new NoteItem(0, i.Text.Trim(), i.Checked)).ToList();
        return _note with
        {
            Title = TitleBox.Text, Body = IsList ? "" : BodyBox.Text, Kind = IsList ? NoteKind.List : NoteKind.Text,
            Color = _color, Pinned = _pinned, Items = IsList ? items : [], Labels = _labels, Images = _images.Select(i => i.Path).ToList(),
        };
    }

    private void Dirty()
    {
        if (_loading) return;
        _dirty = true; _autosave.Stop(); _autosave.Start();
    }

    private void Save()
    {
        _autosave.Stop();
        if (_loading || _host == null || Trashed) return;
        var n = Compose();
        if (n.IsEmpty && _note.Id == 0) return;     // a new note stays unsaved until it has something in it
        _note = _host.Notes.Upsert(n);
        _dirty = false;
        EditedText.Text = EditedLabel(_note.UpdatedUtc);
        _host.RaiseNotesChanged();
    }

    private static string EditedLabel(DateTime utc)
    {
        var l = utc.ToLocalTime();
        return l.Date == DateTime.Today ? $"Edited {l:t}" : $"Edited {l:d MMM}";
    }

    private void Edited(object sender, object e) => Dirty();

    // ---- chrome: colour, pin, archive ----------------------------------------------------------------------

    private void ApplyColor()
    {
        Sheet.Background = Hex.Brush(NoteColors.Hex(_color, Dark));
        Sheet.BorderBrush = _color == NoteColors.Default ? Hex.Brush(Dark ? "#5F6368" : "#E0E0E0") : new SolidColorBrush(Color.FromArgb(0, 0, 0, 0));
    }

    private void RefreshChrome()
    {
        ApplyColor();
        PinIcon.Glyph = _pinned ? "" : "";
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(PinBtn, _pinned ? "Unpin note" : "Pin note");
        ArchiveIcon.Glyph = _note.Archived ? "" : "";
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(ArchiveBtn, _note.Archived ? "Unarchive" : "Archive");
        EditedText.Text = _note.Id == 0 ? "" : EditedLabel(_note.UpdatedUtc);
        LabelChips.ItemsSource = _labels.ToList();
        LabelChips.Visibility = _labels.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        ImageStrip.Visibility = _images.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Pin_Click(object sender, RoutedEventArgs e) { _pinned = !_pinned; if (_pinned) _note = _note with { Archived = false }; RefreshChrome(); Dirty(); }

    private void Palette_Click(object sender, RoutedEventArgs e) =>
        NoteMenus.ShowColors((FrameworkElement)sender, Dark, _color, c => { _color = c; RefreshChrome(); Dirty(); });

    private void Label_Click(object sender, RoutedEventArgs e) =>
        NoteMenus.ShowLabels((FrameworkElement)sender, _host?.Notes.GetLabels() ?? [], _labels, l => { _labels = [.. l]; RefreshChrome(); Dirty(); });

    private void Archive_Click(object sender, RoutedEventArgs e)
    {
        if (_host == null) return;
        Save();
        if (_note.Id == 0) return;
        bool archive = !_note.Archived;
        _host.Notes.SetArchived(_note.Id, archive);
        _host.RaiseNotesChanged();
        Notice?.Invoke(archive ? "Note archived" : "Note unarchived");
        _dirty = false; Visibility = Visibility.Collapsed; StopAudio(); Closed?.Invoke();
    }

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (_host == null) return;
        if (_note.Id == 0) { _loading = true; TitleBox.Text = ""; BodyBox.Text = ""; _open.Clear(); _done.Clear(); _images.Clear(); _loading = false; Close(); return; }
        Save();
        _host.Notes.Trash(_note.Id);
        _host.RaiseNotesChanged();
        Notice?.Invoke("Note moved to the trash");
        _dirty = false; Visibility = Visibility.Collapsed; StopAudio(); Closed?.Invoke();
    }

    private void Restore_Click(object sender, RoutedEventArgs e)
    {
        if (_host == null) return;
        _host.Notes.Restore(_note.Id); _host.RaiseNotesChanged(); Notice?.Invoke("Note restored");
        _dirty = false; Visibility = Visibility.Collapsed; StopAudio(); Closed?.Invoke();
    }

    private async void DeleteForever_Click(object sender, RoutedEventArgs e)
    {
        if (_host == null) return;
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot, Title = "Delete this note forever?", Content = "The note, its pictures and its recording are removed. This can't be undone.",
            PrimaryButtonText = "Delete forever", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Close,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        AppHost.DeleteFiles(_host.Notes.DeletePermanently(_note.Id)); _host.RaiseNotesChanged();
        _dirty = false; Visibility = Visibility.Collapsed; StopAudio(); Closed?.Invoke();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void Sheet_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Escape) { e.Handled = true; Close(); }
    }

    // ---- more menu --------------------------------------------------------------------------------------------

    private void More_Click(object sender, RoutedEventArgs e)
    {
        var menu = new MenuFlyout();
        MenuFlyoutItem Item(string text, string glyph, Action act)
        {
            var i = new MenuFlyoutItem { Text = text, Icon = new FontIcon { Glyph = glyph } };
            i.Click += (_, _) => act();
            return i;
        }
        if (!Trashed)
        {
            menu.Items.Add(Item(IsList ? "Hide checkboxes" : "Show checkboxes", "", ToggleKind));
            menu.Items.Add(Item("Make a copy", "", MakeCopy));
        }
        menu.Items.Add(Item("Copy text", "", CopyText));
        menu.Items.Add(Item("Export to Markdown", "", () => _ = ExportAsync()));
        menu.ShowAt((FrameworkElement)sender);
    }

    private void ToggleKind()
    {
        _loading = true;
        if (IsList)
        {
            BodyBox.Text = string.Join("\n", _open.Concat(_done).Select(i => i.Text));
            _open.Clear(); _done.Clear();
            ShowKind(NoteKind.Text);
        }
        else
        {
            _open.Clear(); _done.Clear();
            foreach (var line in BodyBox.Text.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Trim().Length > 0)) _open.Add(new EditItem(line, false));
            BodyBox.Text = "";
            ShowKind(NoteKind.List);
        }
        _loading = false;
        Dirty();
    }

    private string PlainText()
    {
        var title = TitleBox.Text.Trim();
        var body = IsList ? string.Join("\n", _open.Select(i => "☐ " + i.Text).Concat(_done.Select(i => "☑ " + i.Text))) : BodyBox.Text;
        return title.Length > 0 && body.Trim().Length > 0 ? title + "\n\n" + body : title + body;
    }

    private void CopyText()
    {
        try
        {
            var data = new DataPackage(); data.SetText(PlainText());
            Clipboard.SetContent(data);
            Notice?.Invoke("Copied to the clipboard");
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or UnauthorizedAccessException)
        { Notice?.Invoke("Couldn't copy: another app is using the clipboard. Try again."); }
    }

    private void MakeCopy()
    {
        if (_host == null) return;
        Save();
        var c = Compose() with
        {
            Id = 0, Title = TitleBox.Text.Trim().Length > 0 ? TitleBox.Text.Trim() + " (copy)" : "", Pinned = false, Archived = false, TrashedUtc = null,
            AudioPath = null, SourceDictationId = null,
            Images = _images.Select(i => { try { return ImageStore.Copy(i.Path); } catch (IOException) { return ""; } }).Where(p => p.Length > 0).ToList(),
        };
        _host.Notes.Upsert(c); _host.RaiseNotesChanged();
        Notice?.Invoke("Copy made");
    }

    private async Task ExportAsync()
    {
        if (_host == null) return;
        try
        {
            Save();
            var folder = _host.Settings.ExportFolder;
            if (string.IsNullOrWhiteSpace(folder))
            {
                folder = await Pickers.PickFolderAsync(Hwnd);
                if (folder == null) return;
                _host.Settings.ExportFolder = folder; _host.SaveSettings();
            }
            var path = NoteMarkdown.Export(Compose(), folder);
            Notice?.Invoke("Saved " + Path.GetFileName(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { Notice?.Invoke("Couldn't export: " + ex.Message + " Choose another folder in Settings."); }
    }

    // ---- checklist ----------------------------------------------------------------------------------------------

    private void RefreshDone()
    {
        DoneExpander.Visibility = _done.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        DoneExpander.Header = $"{_done.Count} completed item{(_done.Count == 1 ? "" : "s")}";
    }

    private void AddItem_Click(object sender, RoutedEventArgs e) => AddItemFocus();

    private void AddItemFocus(int? index = null)
    {
        var item = new EditItem("", false);
        if (index is { } at && at <= _open.Count) _open.Insert(at, item); else _open.Add(item);
        FocusItem(item);
    }

    private void FocusItem(EditItem item) => DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
    {
        if (OpenItems.ContainerFromItem(item) is DependencyObject c && FindChild<TextBox>(c) is { } tb) { tb.Focus(FocusState.Programmatic); tb.Select(tb.Text.Length, 0); }
    });

    private static T? FindChild<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var c = VisualTreeHelper.GetChild(root, i);
            if (c is T t) return t;
            if (FindChild<T>(c) is { } deeper) return deeper;
        }
        return null;
    }

    private void ItemBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not EditItem item) return;
        int at = _open.IndexOf(item);
        if (e.Key == VirtualKey.Enter) { e.Handled = true; AddItemFocus(at + 1); Dirty(); }
        else if (e.Key == VirtualKey.Back && item.Text.Length == 0 && at >= 0)
        {
            e.Handled = true;
            _open.RemoveAt(at);
            if (_open.Count > 0) FocusItem(_open[Math.Max(0, at - 1)]);
            Dirty();
        }
    }

    private void ItemCheck_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not EditItem item) return;
        // the checkbox already changed item.Checked through the binding; move it between the lists, as Keep does
        if (item.Checked) { _open.Remove(item); _done.Add(item); } else { _done.Remove(item); _open.Add(item); }
        RefreshDone(); Dirty();
    }

    private void RemoveItem_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not EditItem item) return;
        _open.Remove(item); _done.Remove(item); RefreshDone(); Dirty();
    }

    private void TitleBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Enter) return;
        e.Handled = true;
        if (IsList) AddItemFocus(0); else BodyBox.Focus(FocusState.Programmatic);
    }

    // ---- pictures -------------------------------------------------------------------------------------------------

    private async void Image_Click(object sender, RoutedEventArgs e)
    {
        try { AddImages(await Pickers.PickImagesAsync(Hwnd)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Notice?.Invoke("Couldn't add the picture: " + ex.Message); }
    }

    private void AddImages(IEnumerable<string> sources)
    {
        foreach (var s in sources)
        {
            try { _images.Add(new ImageVm(ImageStore.Copy(s))); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Notice?.Invoke("Couldn't add " + Path.GetFileName(s) + ": " + ex.Message); }
        }
        RefreshChrome(); Dirty();
    }

    private async Task OnPasteAsync(TextControlPasteEventArgs e)
    {
        var c = Clipboard.GetContent();
        if (!c.Contains(StandardDataFormats.Bitmap) || c.Contains(StandardDataFormats.Text)) return;   // text pastes normally
        e.Handled = true;
        try { _images.Add(new ImageVm(await ImageStore.SaveBitmapAsync(await c.GetBitmapAsync()))); RefreshChrome(); Dirty(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException) { Notice?.Invoke("Couldn't paste the picture: " + ex.Message); }
    }

    private void Sheet_DragOver(object sender, DragEventArgs e)
    {
        if (Trashed) return;
        if (e.DataView.Contains(StandardDataFormats.StorageItems) || e.DataView.Contains(StandardDataFormats.Bitmap))
        { e.AcceptedOperation = DataPackageOperation.Copy; e.DragUIOverride.Caption = "Add picture"; }
    }

    private async void Sheet_Drop(object sender, DragEventArgs e)
    {
        if (Trashed) return;
        try
        {
            if (e.DataView.Contains(StandardDataFormats.StorageItems))
            {
                var images = (await e.DataView.GetStorageItemsAsync()).OfType<StorageFile>().Where(f => f.ContentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase)).Select(f => f.Path);
                AddImages(images);
            }
            else if (e.DataView.Contains(StandardDataFormats.Bitmap))
            {
                _images.Add(new ImageVm(await ImageStore.SaveBitmapAsync(await e.DataView.GetBitmapAsync()))); RefreshChrome(); Dirty();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException) { Notice?.Invoke("Couldn't add the picture: " + ex.Message); }
    }

    private async void Image_Tapped(object sender, TappedRoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is ImageVm img && File.Exists(img.Path)) await Launcher.LaunchUriAsync(new Uri(img.Path));
    }

    private void RemoveImage_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not ImageVm img) return;
        _images.Remove(img); RefreshChrome(); Dirty();
        // the file is deleted when the note is saved without it... but only if no other note uses it (copies get their own files), so it is safe to leave for the trash purge
    }

    // ---- voice note -------------------------------------------------------------------------------------------------

    private void Mic_Click(object sender, RoutedEventArgs e) => MicPressed?.Invoke();

    /// <summary>The page tells the editor whether a dictation into this note is running (the button shows a stop square).</summary>
    public void SetMicActive(bool active)
    {
        MicIcon.Glyph = active ? "" : "";
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(MicBtn, active ? "Stop dictating" : "Dictate into this note");
    }

    /// <summary>Adds dictated text at the end of the note (a new line for text notes, a new item for checklists).</summary>
    public void AppendDictation(string text)
    {
        if (!IsOpen || text.Trim().Length == 0) return;
        if (IsList) { _open.Add(new EditItem(text.Trim(), false)); }
        else BodyBox.Text = BodyBox.Text.Length == 0 ? text.Trim() : BodyBox.Text.TrimEnd() + "\n" + text.Trim();
        Dirty();
    }

    private void ShowVoice()
    {
        StopAudio();
        bool audio = _note.AudioPath != null && File.Exists(_note.AudioPath);
        var parsed = AnnotatedTranscript.Parse(_note.EnrichText);
        bool sound = _note.EnrichText != null && parsed.HasAnnotations;
        VoicePanel.Visibility = audio || sound ? Visibility.Visible : Visibility.Collapsed;
        AudioRow.Visibility = audio ? Visibility.Visible : Visibility.Collapsed;
        SoundExpander.Visibility = sound ? Visibility.Visible : Visibility.Collapsed;
        NoToneText.Visibility = Visibility.Collapsed;
        if (audio) { Seek.Value = 0; TimeText.Text = "0:00"; PlayIcon.Glyph = ""; }
        if (sound) RenderAnnotated(parsed);
        else if (audio && _note.EnrichText != null)
        {
            NoToneText.Text = "No tone information for this recording: the model that heard it does not sense tone.";
            NoToneText.Visibility = Visibility.Visible;
        }
    }

    private void RenderAnnotated(AnnotatedTranscript t)
    {
        AnnotatedPara.Inlines.Clear(); ToneChips.Children.Clear();
        foreach (var tok in t.Tokens)
        {
            switch (tok.Kind)
            {
                case ToneKind.Pause:
                    AnnotatedPara.Inlines.Add(new InlineUIContainer { Child = new FontIcon { Glyph = tok.Text == "long" ? "" : "", FontSize = tok.Text == "long" ? 14 : 11, Opacity = 0.65, Margin = new Thickness(3, 0, 3, 0) } });
                    break;
                case ToneKind.Event:
                    AnnotatedPara.Inlines.Add(new InlineUIContainer
                    {
                        Child = new Border
                        {
                            CornerRadius = new CornerRadius(9), Padding = new Thickness(7, 0, 7, 1), Margin = new Thickness(3, 0, 3, 0),
                            BorderThickness = new Thickness(1), BorderBrush = Hex.Brush(Dark ? "#9AA0A6" : "#5F6368"),
                            Child = new TextBlock { Text = tok.Text.Replace('_', ' ').ToLowerInvariant(), FontSize = 12, FontStyle = Windows.UI.Text.FontStyle.Italic },
                        },
                    });
                    break;
                default:
                    AddText(tok);
                    break;
            }
        }
        foreach (var tone in t.Tokens.Where(x => x.Kind == ToneKind.Text).SelectMany(x => new[] { x.Emotion, x.Delivery }).Where(x => x != null).Distinct())
        {
            var tint = OrbTone.Tint(tone);
            ToneChips.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(11), Padding = new Thickness(8, 2, 10, 3), BorderThickness = new Thickness(1), BorderBrush = Hex.Brush(Dark ? "#9AA0A6" : "#5F6368"),
                Child = new StackPanel
                {
                    Orientation = Orientation.Horizontal, Spacing = 6,
                    Children =
                    {
                        new Microsoft.UI.Xaml.Shapes.Ellipse { Width = 8, Height = 8, VerticalAlignment = VerticalAlignment.Center, Fill = new SolidColorBrush(Color.FromArgb(0xFF, (byte)(tint.R * 255), (byte)(tint.G * 255), (byte)(tint.B * 255))) },
                        new TextBlock { Text = tone, FontSize = 12 },
                    },
                },
            });
        }
        AccentText.Text = t.Accent is { Length: > 0 } a ? "Accent: " + a.Replace('-', ' ') : "";
        AccentText.Visibility = AccentText.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Plain words as runs; words inside an emotion or delivery span get a tinted marker behind them; emphasis is weight.</summary>
    private void AddText(ToneToken tok)
    {
        var weight = tok.Emphasis switch { 1 => FontWeights.SemiBold, 2 => FontWeights.Bold, >= 3 => FontWeights.ExtraBold, _ => FontWeights.Normal };
        var tone = tok.Emotion ?? tok.Delivery;
        if (tone == null)
        {
            AnnotatedPara.Inlines.Add(new Run { Text = tok.Text, FontWeight = weight });
            return;
        }
        var tint = OrbTone.Tint(tone);
        var fill = new SolidColorBrush(Color.FromArgb(0x55, (byte)(tint.R * 255), (byte)(tint.G * 255), (byte)(tint.B * 255)));
        foreach (var word in SplitKeepingSpaces(tok.Text))
        {
            if (word.Trim().Length == 0) { AnnotatedPara.Inlines.Add(new Run { Text = word }); continue; }
            AnnotatedPara.Inlines.Add(new InlineUIContainer
            {
                Child = new Border { Background = fill, CornerRadius = new CornerRadius(4), Padding = new Thickness(3, 0, 3, 0), Child = new TextBlock { Text = word, FontWeight = weight, FontSize = 14 } },
            });
        }
    }

    private static IEnumerable<string> SplitKeepingSpaces(string s)
    {
        int start = 0;
        for (int i = 1; i <= s.Length; i++)
        {
            if (i == s.Length || char.IsWhiteSpace(s[i]) != char.IsWhiteSpace(s[i - 1])) { yield return s[start..i]; start = i; }
        }
    }

    // ---- audio -------------------------------------------------------------------------------------------------------

    private void Play_Click(object sender, RoutedEventArgs e)
    {
        if (_note.AudioPath is not { } path || !File.Exists(path)) return;
        if (_player == null)
        {
            _player = new MediaPlayer { Source = MediaSource.CreateFromUri(new Uri(path)), AutoPlay = false };
            _player.MediaEnded += (_, _) => DispatcherQueue.TryEnqueue(() => { PlayIcon.Glyph = ""; _playTimer.Stop(); Seek.Value = 0; });
        }
        if (_player.PlaybackSession.PlaybackState == MediaPlaybackState.Playing) { _player.Pause(); PlayIcon.Glyph = ""; _playTimer.Stop(); }
        else { _player.Play(); PlayIcon.Glyph = ""; _playTimer.Start(); }
    }

    private void UpdatePlayback()
    {
        if (_player == null) return;
        var s = _player.PlaybackSession;
        double total = s.NaturalDuration.TotalSeconds, pos = s.Position.TotalSeconds;
        _seeking = true; Seek.Value = total > 0 ? pos / total : 0; _seeking = false;
        TimeText.Text = $"{(int)pos / 60}:{(int)pos % 60:00} / {(int)total / 60}:{(int)total % 60:00}";
    }

    private void Seek_ValueChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (_seeking || _player == null) return;
        var total = _player.PlaybackSession.NaturalDuration;
        if (total.TotalSeconds > 0) _player.PlaybackSession.Position = TimeSpan.FromSeconds(total.TotalSeconds * e.NewValue);
    }

    private void StopAudio()
    {
        _playTimer.Stop();
        if (_player == null) return;
        _player.Pause(); _player.Dispose(); _player = null;
    }
}
