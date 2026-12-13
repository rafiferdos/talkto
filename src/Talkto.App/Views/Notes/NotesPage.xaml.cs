using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Talkto.App.Services;
using Talkto.Core.Export;
using Talkto.Core.Notes;
using Talkto.Core.Orb;
using Talkto.Core.Settings;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;
using Windows.UI.Core;

using DispatcherQueueTimer = Microsoft.UI.Dispatching.DispatcherQueueTimer;

namespace Talkto.App.Views.Notes;

internal static class NoteActions
{
    /// <summary>An unsaved copy of a note (own copies of its pictures; no recording, not pinned).</summary>
    public static Note Duplicate(Note n) => n with
    {
        Id = 0, Title = n.Title.Trim().Length > 0 ? n.Title.Trim() + " (copy)" : "", Pinned = false, Archived = false, TrashedUtc = null,
        AudioPath = null, SourceDictationId = null,
        Images = n.Images.Select(p => { try { return ImageStore.Copy(p); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return ""; } }).Where(p => p.Length > 0).ToList(),
    };
}

/// <summary>Notes, Archive, Trash and a label: Keep's card grid with search, selection, an editor sheet and an undo bar.</summary>
internal sealed partial class NotesPage : UserControl
{
    private readonly AppHost _host;
    private readonly MainWindow _window;
    private readonly NoteView _view;
    private readonly string? _label;
    private readonly HashSet<long> _selected = [];
    private readonly DispatcherQueueTimer _debounce, _snackTimer, _elapsed;
    private OrbMode _mode;
    private DictationTarget _target;
    private DateTime _listenStart;
    private List<NoteVm> _vms = [];
    private Action? _undo;
    private readonly HashSet<long> _seen = [];
    private bool _loadedOnce;

    private bool Dark => ActualTheme == ElementTheme.Dark;
    private AppSettings S => _host.Settings;

    public NotesPage(AppHost host, MainWindow window, NoteView view, string? label = null)
    {
        (_host, _window, _view, _label) = (host, window, view, label);
        InitializeComponent();
        var q = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
        _debounce = q.CreateTimer(); _debounce.Interval = TimeSpan.FromMilliseconds(200); _debounce.IsRepeating = false; _debounce.Tick += (_, _) => Reload();
        _snackTimer = q.CreateTimer(); _snackTimer.Interval = TimeSpan.FromSeconds(6); _snackTimer.IsRepeating = false; _snackTimer.Tick += (_, _) => HideSnack();

        Editor.Attach(host); Editor.Hwnd = window.Hwnd;
        Editor.Closed += () => { EditorOverlay.Visibility = Visibility.Collapsed; Reload(); };
        Editor.Notice += s => ShowSnack(s, null);

        Editor.MicPressed += () => { if (_host.Controller.IsListening) _host.Controller.StopManual(); else _host.Controller.StartManual(DictationTarget.EditorAppend); };
        _elapsed = q.CreateTimer(); _elapsed.Interval = TimeSpan.FromMilliseconds(500); _elapsed.Tick += (_, _) => UpdateDock();
        bool voice = view is NoteView.Notes;
        Dock.Visibility = voice ? Visibility.Visible : Visibility.Collapsed;
        bool canCompose = view == NoteView.Notes;
        Composer.Visibility = canCompose ? Visibility.Visible : Visibility.Collapsed;
        MasonryPanel.SingleColumn = S.NotesListView;
        ViewIcon.Glyph = S.NotesListView ? "" : "";   // list / grid

        var ctrlN = new KeyboardAccelerator { Key = VirtualKey.N, Modifiers = VirtualKeyModifiers.Control };
        ctrlN.Invoked += (_, e) => { e.Handled = true; OpenNew(NoteKind.Text); };
        var ctrlShiftN = new KeyboardAccelerator { Key = VirtualKey.N, Modifiers = VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift };
        ctrlShiftN.Invoked += (_, e) => { e.Handled = true; OpenNew(NoteKind.List); };
        var ctrlF = new KeyboardAccelerator { Key = VirtualKey.F, Modifiers = VirtualKeyModifiers.Control };
        ctrlF.Invoked += (_, e) => { e.Handled = true; SearchBox.Focus(FocusState.Programmatic); };
        Root.KeyboardAcceleratorPlacementMode = KeyboardAcceleratorPlacementMode.Hidden;   // no "Ctrl+N" tooltip popping up over the cards
        Root.KeyboardAccelerators.Add(ctrlN); Root.KeyboardAccelerators.Add(ctrlShiftN); Root.KeyboardAccelerators.Add(ctrlF);
        Root.KeyDown += (_, e) =>
        {
            if (e.Key != VirtualKey.Escape) return;
            if (Editor.IsOpen) { e.Handled = true; Editor.Close(); }          // also when focus is still on the card you opened it from
            else if (_selected.Count > 0) { e.Handled = true; ClearSelection(); }
        };

        Loaded += (_, _) =>
        {
            _host.NotesChanged += OnNotesChanged; ActualThemeChanged += OnThemeChanged;
            _host.VoiceModeChanged += OnVoiceMode; _host.LevelChanged += Orb.PushLevel; _host.ToneHeard += OnToneHeard; _host.VoiceNoteSaved += OnVoiceNoteSaved;
            Reload();
            _mode = _host.Controller.IsListening ? OrbMode.Listening : OrbMode.Idle; _target = _host.Controller.CurrentTarget; ApplyMode();
        };
        Unloaded += (_, _) =>
        {
            _host.NotesChanged -= OnNotesChanged; ActualThemeChanged -= OnThemeChanged;
            _host.VoiceModeChanged -= OnVoiceMode; _host.LevelChanged -= Orb.PushLevel; _host.ToneHeard -= OnToneHeard; _host.VoiceNoteSaved -= OnVoiceNoteSaved;
            _elapsed.Stop();
            Editor.Close();   // saves what was typed and drops a note left empty, even if you navigated away mid-edit
        };
    }

    public static Visibility Vis(bool v) => v ? Visibility.Visible : Visibility.Collapsed;

    private void OnNotesChanged() { if (!Editor.IsOpen) Reload(); }
    private void OnThemeChanged(FrameworkElement s, object e) { foreach (var v in _vms) v.ApplyTheme(Dark); }

    // ---- voice -----------------------------------------------------------------------------------------------------

    /// <summary>The window went to the background (or came back): the orb stops drawing and costs nothing.</summary>
    public void SetActive(bool active) => Orb.Active = active;

    public bool TryAppendToEditor(string text)
    {
        if (!Editor.IsOpen) return false;
        Editor.AppendDictation(text);
        return true;
    }

    private void Record_Click(object sender, RoutedEventArgs e)
    {
        if (_host.Controller.IsListening) _host.Controller.StopManual();
        else if (_mode == OrbMode.Idle) _host.Controller.StartManual(DictationTarget.NewNote);
    }

    private void NewVoice_Click(object sender, RoutedEventArgs e) => Record_Click(sender, e);

    private void OnVoiceMode(OrbMode mode, DictationTarget target)
    {
        _mode = mode; _target = target;
        if (mode == OrbMode.Listening) { _listenStart = DateTime.UtcNow; Orb.SetTone(null); }
        Orb.Mode = mode;
        ApplyMode();
    }

    private void OnToneHeard(string? tone) { Orb.SetTone(tone); Orb.Pulse(); }

    private void OnVoiceNoteSaved(Note n)
    {
        ShowSnack(n.Tone != null ? $"Voice note saved. It sounded {n.Tone.ToLowerInvariant()}." : "Voice note saved", null);
        Orb.Pulse(1f);
    }

    private void ApplyMode()
    {
        Orb.Mode = _mode;
        bool toEditor = _target == DictationTarget.EditorAppend;
        switch (_mode)
        {
            case OrbMode.Listening:
                DockTitle.Text = "Listening"; DockHint.Text = _target == DictationTarget.Paste ? $"Release {_host.Settings.Hotkey} to paste it" : "Press stop when you are done";
                RecordIcon.Glyph = "\uE71A"; RecordBtn.IsEnabled = _target != DictationTarget.Paste;
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(RecordBtn, "Stop recording");
                _elapsed.Start();
                break;
            case OrbMode.Thinking:
                DockTitle.Text = "Thinking"; DockHint.Text = toEditor ? "Adding it to your note" : "Turning it into text"; RecordIcon.Glyph = ""; RecordBtn.IsEnabled = false; _elapsed.Stop();
                break;
            default:
                DockTitle.Text = "Voice note";
                DockHint.Text = $"Press record, or hold {_host.Settings.Hotkey} anywhere. Press it twice for hands-free.";
                RecordIcon.Glyph = "\uE720"; RecordBtn.IsEnabled = true;
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(RecordBtn, "Record a voice note");
                _elapsed.Stop();
                break;
        }
        Editor.SetMicActive(_mode == OrbMode.Listening && toEditor);
    }

    private void UpdateDock()
    {
        if (_mode != OrbMode.Listening) return;
        var s = (int)(DateTime.UtcNow - _listenStart).TotalSeconds;
        DockTitle.Text = $"Listening  {s / 60}:{s % 60:00}";
    }

    // ---- loading --------------------------------------------------------------------------------------------------

    private void Reload()
    {
        var filter = new NoteFilter(_view, SearchBox.Text, _label,
            HasImages: FilterImages.IsChecked == true ? true : null, HasAudio: FilterVoice.IsChecked == true ? true : null,
            Kind: FilterLists.IsChecked == true ? NoteKind.List : null);
        List<Note> notes;
        try { notes = _host.Notes.Query(filter).ToList(); }
        catch (Exception e) when (e is Microsoft.Data.Sqlite.SqliteException) { ShowSnack("Couldn't read your notes: " + e.Message, null); return; }

        bool dark = Dark;
        _vms = notes.Select(n => new NoteVm(n, dark) { IsSelected = _selected.Contains(n.Id) }).ToList();
        for (int i = 0; i < _vms.Count; i++)
        {
            _vms[i].Index = i;
            _vms[i].Entrance = !_loadedOnce ? NoteVm.Arrival.Stagger : _seen.Contains(_vms[i].Id) ? NoteVm.Arrival.None : NoteVm.Arrival.Pop;
            _seen.Add(_vms[i].Id);
        }
        _loadedOnce = true;
        _selected.IntersectWith(_vms.Select(v => v.Id));

        var pinned = _view == NoteView.Notes ? _vms.Where(v => v.Pinned).ToList() : [];
        var others = _view == NoteView.Notes ? _vms.Where(v => !v.Pinned).ToList() : _vms;
        PinnedGrid.ItemsSource = pinned; OthersGrid.ItemsSource = others;
        PinnedHeader.Visibility = PinnedGrid.Visibility = pinned.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        OthersHeader.Visibility = pinned.Count > 0 && others.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        OthersGrid.Visibility = others.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateSelectionBar();
        ShowEmptyState(_vms.Count == 0);
    }

    private void ShowEmptyState(bool empty)
    {
        EmptyState.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        EmptyTrashButton.Visibility = Visibility.Collapsed;
        if (!empty) return;
        bool filtering = SearchBox.Text.Trim().Length > 0 || FilterImages.IsChecked == true || FilterLists.IsChecked == true || FilterVoice.IsChecked == true;
        if (filtering) { EmptyIcon.Glyph = ""; EmptyTitle.Text = "No matching notes"; EmptyHint.Text = "Try other words, or turn off a filter."; return; }
        switch (_view)
        {
            case NoteView.Archive: EmptyIcon.Glyph = ""; EmptyTitle.Text = "Your archived notes appear here"; EmptyHint.Text = "Archive notes you want out of the way but not deleted."; break;
            case NoteView.Trash: EmptyIcon.Glyph = ""; EmptyTitle.Text = "No notes in the trash"; EmptyHint.Text = "Notes you delete stay here for 7 days."; break;
            default:
                EmptyIcon.Glyph = "";
                EmptyTitle.Text = _label != null ? $"No notes with the label \"{_label}\" yet" : "Notes you add appear here";
                EmptyHint.Text = $"Hold {S.Hotkey} and talk, or press Ctrl+N to write one.";
                break;
        }
    }

    // ---- search and filters ------------------------------------------------------------------------------------------

    private void Search_TextChanged(object sender, TextChangedEventArgs e) { _debounce.Stop(); _debounce.Start(); }
    private void Filter_Click(object sender, RoutedEventArgs e) => Reload();

    private void ViewToggle_Click(object sender, RoutedEventArgs e)
    {
        S.NotesListView = !S.NotesListView; _host.SaveSettings();
        MasonryPanel.SingleColumn = S.NotesListView;
        ViewIcon.Glyph = S.NotesListView ? "" : "";
        PinnedGrid.ItemsPanelRoot?.InvalidateMeasure(); OthersGrid.ItemsPanelRoot?.InvalidateMeasure();
    }

    // ---- composer and editor ------------------------------------------------------------------------------------------

    private void OpenNew(NoteKind kind)
    {
        if (_view != NoteView.Notes) return;
        ShowEditor(() => Editor.OpenNew(kind, _label));
    }

    private void OpenNote(NoteVm vm) => ShowEditor(() => Editor.Open(vm.Note));

    /// <summary>Opens the sheet; if anything in it throws, the dim overlay must not be left covering the page.</summary>
    private void ShowEditor(Action open)
    {
        EditorOverlay.Visibility = Visibility.Visible;
        try { open(); Editor.UpdateLayout(); Motion.Pop(Editor); Motion.RiseIn(EditorOverlay, 0, 0, 150); }
        catch (Exception e)
        {
            Log.Info("notes: could not open the editor: " + e);
            EditorOverlay.Visibility = Visibility.Collapsed;
            ShowSnack("Couldn't open this note: " + e.Message, null);
        }
    }

    private void Composer_Tapped(object sender, TappedRoutedEventArgs e) { if (!InsideButton(e.OriginalSource, Composer)) OpenNew(NoteKind.Text); }
    private void Composer_KeyDown(object sender, KeyRoutedEventArgs e) { if (e.Key is VirtualKey.Enter or VirtualKey.Space && ReferenceEquals(e.OriginalSource, Composer)) { e.Handled = true; OpenNew(NoteKind.Text); } }
    private void NewList_Click(object sender, RoutedEventArgs e) => OpenNew(NoteKind.List);

    private async void NewImage_Click(object sender, RoutedEventArgs e)
    {
        var picked = await Pickers.PickImagesAsync(_window.Hwnd);
        if (picked.Count == 0) return;
        var images = new List<string>();
        foreach (var p in picked)
        {
            try { images.Add(ImageStore.Copy(p)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { ShowSnack("Couldn't add " + Path.GetFileName(p) + ": " + ex.Message, null); }
        }
        if (images.Count == 0) return;
        _host.Notes.Upsert(Note.Blank() with { Images = images, Labels = _label != null ? [_label] : [] });
        Reload();
    }


    private void Scrim_Tapped(object sender, TappedRoutedEventArgs e) => Editor.Close();
    private void Editor_Tapped(object sender, TappedRoutedEventArgs e) => e.Handled = true;

    // ---- cards ----------------------------------------------------------------------------------------------------------

    private static bool InsideButton(object? source, DependencyObject root)
    {
        var d = source as DependencyObject;
        while (d != null && d != root) { if (d is ButtonBase) return true; d = VisualTreeHelper.GetParent(d); }
        return false;
    }

    private static NoteVm? Vm(object sender) => (sender as FrameworkElement)?.Tag as NoteVm;

    private void SetToolbarVisible(object sender, bool on)
    {
        if (sender is not FrameworkElement root) return;
        if (root.FindName("Toolbar") is UIElement tb) tb.Opacity = on ? 1 : 0;
        if (root.Tag is NoteVm vm)
        {
            if (root.FindName("PinButton") is UIElement pin) pin.Opacity = on || vm.Pinned ? 1 : 0;
            if (root.FindName("SelectButton") is UIElement sel) sel.Opacity = on || vm.IsSelected ? 1 : 0;
        }
    }

    private void Card_PointerEntered(object sender, RoutedEventArgs e) { SetToolbarVisible(sender, true); if (sender is UIElement el) Motion.Lift(el, true); }
    private void Card_PointerExited(object sender, RoutedEventArgs e) { SetToolbarVisible(sender, false); if (sender is UIElement el) Motion.Lift(el, false); }

    private void Card_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement el || Vm(sender) is not { } vm) return;
        if (vm.Entrance == NoteVm.Arrival.Stagger) Motion.RiseIn(el, Math.Min(vm.Index, 14) * 28);
        else if (vm.Entrance == NoteVm.Arrival.Pop) Motion.Pop(el);
        vm.Entrance = NoteVm.Arrival.None;
        // only after the first arrangement, or every card would fly in from the corner
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => Motion.GlideWhenMoved(el));
    }

    private void Card_Tapped(object sender, TappedRoutedEventArgs e)
    {
        if (Vm(sender) is not { } vm || InsideButton(e.OriginalSource, (DependencyObject)sender)) return;
        bool ctrl = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control).HasFlag(CoreVirtualKeyStates.Down);
        if (ctrl || _selected.Count > 0) ToggleSelect(vm); else OpenNote(vm);
    }

    private void Card_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.OriginalSource != sender || Vm(sender) is not { } vm) return;
        if (e.Key is VirtualKey.Enter) { e.Handled = true; OpenNote(vm); }
        else if (e.Key == VirtualKey.Space) { e.Handled = true; ToggleSelect(vm); }
        else if (e.Key == VirtualKey.Delete && vm.CanEdit) { e.Handled = true; TrashWithUndo([vm.Note]); }
    }

    private void Select_Click(object sender, RoutedEventArgs e) { if (Vm(sender) is { } vm) ToggleSelect(vm); }

    private void Pin_Click(object sender, RoutedEventArgs e)
    {
        if (Vm(sender) is not { } vm) return;
        _host.Notes.SetPinned(vm.Id, !vm.Pinned); Reload();
    }

    private void Palette_Click(object sender, RoutedEventArgs e)
    {
        if (Vm(sender) is not { } vm) return;
        NoteMenus.ShowColors((FrameworkElement)sender, Dark, vm.Note.Color, c => { _host.Notes.SetColor(vm.Id, c); Reload(); });
    }

    private void Archive_Click(object sender, RoutedEventArgs e)
    {
        if (Vm(sender) is not { } vm) return;
        bool archive = !vm.IsArchived;
        _host.Notes.SetArchived(vm.Id, archive); Reload();
        ShowSnack(archive ? "Note archived" : "Note unarchived", () => { _host.Notes.SetArchived(vm.Id, !archive); Reload(); });
    }

    private void Delete_Click(object sender, RoutedEventArgs e) { if (Vm(sender) is { } vm) TrashWithUndo([vm.Note]); }

    private void TrashWithUndo(IReadOnlyList<Note> notes)
    {
        foreach (var n in notes) _host.Notes.Trash(n.Id);
        _selected.Clear(); Reload();
        ShowSnack(notes.Count == 1 ? "Note moved to the trash" : $"{notes.Count} notes moved to the trash", () =>
        {
            foreach (var n in notes) { _host.Notes.Restore(n.Id); if (n.Pinned) _host.Notes.SetPinned(n.Id, true); else if (n.Archived) _host.Notes.SetArchived(n.Id, true); }
            Reload();
        });
    }

    private void More_Click(object sender, RoutedEventArgs e)
    {
        if (Vm(sender) is not { } vm) return;
        var menu = new MenuFlyout();
        MenuFlyoutItem Item(string text, string glyph, Action act) { var i = new MenuFlyoutItem { Text = text, Icon = new FontIcon { Glyph = glyph } }; i.Click += (_, _) => act(); return i; }
        if (vm.IsTrashed)
        {
            menu.Items.Add(Item("Restore", "", () => { _host.Notes.Restore(vm.Id); Reload(); }));
            menu.Items.Add(Item("Delete forever", "", () => _ = DeleteForeverAsync([vm.Note])));
        }
        else
        {
            menu.Items.Add(Item("Make a copy", "", () => { _host.Notes.Upsert(NoteActions.Duplicate(vm.Note)); Reload(); }));
            menu.Items.Add(Item("Label", "", () => OpenNote(vm)));
        }
        menu.Items.Add(Item("Copy text", "", () => CopyText(vm.Note)));
        menu.Items.Add(Item("Export to Markdown", "", () => _ = ExportAsync(vm.Note)));
        menu.ShowAt((FrameworkElement)sender);
    }

    private void CopyText(Note n)
    {
        var body = n.Kind == NoteKind.List ? string.Join("\n", n.Items.Select(i => (i.Checked ? "☑ " : "☐ ") + i.Text)) : n.Body;
        var text = n.Title.Trim().Length > 0 && body.Trim().Length > 0 ? n.Title + "\n\n" + body : n.Title + body;
        try { var d = new DataPackage(); d.SetText(text); Clipboard.SetContent(d); ShowSnack("Copied to the clipboard", null); }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or UnauthorizedAccessException) { ShowSnack("Couldn't copy: another app is using the clipboard. Try again.", null); }
    }

    private async Task ExportAsync(Note n)
    {
        try
        {
            var folder = S.ExportFolder;
            if (string.IsNullOrWhiteSpace(folder)) { folder = await Pickers.PickFolderAsync(_window.Hwnd); if (folder == null) return; S.ExportFolder = folder; _host.SaveSettings(); }
            ShowSnack("Saved " + Path.GetFileName(NoteMarkdown.Export(n, folder)), null);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { ShowSnack("Couldn't export: " + e.Message + " Choose another folder in Settings.", null); }
    }

    private async Task DeleteForeverAsync(IReadOnlyList<Note> notes)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot, Title = notes.Count == 1 ? "Delete this note forever?" : $"Delete {notes.Count} notes forever?",
            Content = "The notes, their pictures and recordings are removed. This can't be undone.",
            PrimaryButtonText = "Delete forever", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Close,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        foreach (var n in notes) AppHost.DeleteFiles(_host.Notes.DeletePermanently(n.Id));
        _selected.Clear(); Reload();
    }

    private async void EmptyTrash_Click(object sender, RoutedEventArgs e) => await DeleteForeverAsync(_vms.Select(v => v.Note).ToList());

    // ---- selection ------------------------------------------------------------------------------------------------------

    private void ToggleSelect(NoteVm vm)
    {
        vm.IsSelected = !vm.IsSelected;
        if (vm.IsSelected) _selected.Add(vm.Id); else _selected.Remove(vm.Id);
        UpdateSelectionBar();
    }

    private void ClearSelection() { foreach (var v in _vms) v.IsSelected = false; _selected.Clear(); UpdateSelectionBar(); }
    private void ClearSelection_Click(object sender, RoutedEventArgs e) => ClearSelection();

    private void UpdateSelectionBar()
    {
        bool any = _selected.Count > 0;
        SelectionBar.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
        SearchBar.Visibility = any ? Visibility.Collapsed : Visibility.Visible;
        SelectionCount.Text = $"{_selected.Count} selected";
        EmptyTrashButton.Visibility = _view == NoteView.Trash && _vms.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private List<NoteVm> Picked() => _vms.Where(v => _selected.Contains(v.Id)).ToList();

    private void SelPin_Click(object sender, RoutedEventArgs e)
    {
        var picked = Picked(); bool pin = picked.Any(v => !v.Pinned);
        foreach (var v in picked) _host.Notes.SetPinned(v.Id, pin);
        ClearSelection(); Reload();
    }

    private void SelColor_Click(object sender, RoutedEventArgs e) =>
        NoteMenus.ShowColors((FrameworkElement)sender, Dark, null, c => { foreach (var v in Picked()) _host.Notes.SetColor(v.Id, c); ClearSelection(); Reload(); });

    private void SelArchive_Click(object sender, RoutedEventArgs e)
    {
        var picked = Picked(); bool archive = _view != NoteView.Archive;
        foreach (var v in picked) _host.Notes.SetArchived(v.Id, archive);
        ClearSelection(); Reload();
        ShowSnack(archive ? $"{picked.Count} archived" : $"{picked.Count} unarchived", () => { foreach (var v in picked) _host.Notes.SetArchived(v.Id, !archive); Reload(); });
    }

    private void SelDelete_Click(object sender, RoutedEventArgs e)
    {
        var picked = Picked().Select(v => v.Note).ToList();
        if (_view == NoteView.Trash) _ = DeleteForeverAsync(picked); else TrashWithUndo(picked);
    }

    // ---- undo bar --------------------------------------------------------------------------------------------------------

    private void ShowSnack(string text, Action? undo)
    {
        _undo = undo;
        SnackText.Text = text;
        SnackUndo.Visibility = undo != null ? Visibility.Visible : Visibility.Collapsed;
        bool was = Snack.Visibility == Visibility.Visible;
        Snack.Visibility = Visibility.Visible;
        if (!was) Motion.RiseIn(Snack, 0, 14, 200);
        _snackTimer.Stop(); _snackTimer.Start();
    }

    private void HideSnack() { _snackTimer.Stop(); Snack.Visibility = Visibility.Collapsed; _undo = null; }

    private void SnackUndo_Click(object sender, RoutedEventArgs e)
    {
        var undo = _undo; HideSnack(); undo?.Invoke();
    }
}
