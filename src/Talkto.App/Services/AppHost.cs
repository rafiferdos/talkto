using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Talkto.App.Views;
using Talkto.Core.Hotkeys;
using Talkto.Core.Notes;
using Talkto.Core.Orb;
using Talkto.Core.Text;
using Windows.Win32;
using Windows.Win32.Foundation;
using Talkto.Core.Settings;
using Talkto.Core.Storage;

namespace Talkto.App.Services;

/// <summary>Owns every long-lived service and window. One instance for the life of the process.</summary>
internal sealed class AppHost : IDisposable
{
    private readonly DispatcherQueue _ui = DispatcherQueue.GetForCurrentThread();
    private MainWindow? _main;
    private bool _disposed;

    public AppSettings Settings { get; private set; } = new();
    public DictationStore Store { get; private set; } = null!;
    public NoteStore Notes { get; private set; } = null!;
    public HotkeyHook Hook { get; private set; } = null!;
    public DictationController Controller { get; private set; } = null!;
    private EngineHost Engine { get; } = new();
    public ModelManager Models { get; private set; } = null!;
    private AudioCapture Audio { get; } = new();
    private TrayIcon Tray { get; set; } = null!;
    private PillWindow Pill { get; set; } = null!;

    public void Start()
    {
        Log.Info("talkto: starting");
        Settings = SettingsStore.Load(Paths.SettingsFile);
        Store = new DictationStore(Paths.Db);
        Notes = new NoteStore(Paths.Db);
        PurgeOldTrash();

        var chord = Chord.TryParse(Settings.Hotkey, out var c) ? c : Chord.Default;
        Pill = new PillWindow(Settings.PillAnchorX, Settings.PillAnchorY, chord.ToString());
        Pill.Moved += (x, y) => { Settings.PillAnchorX = x; Settings.PillAnchorY = y; SaveSettings(); };
        Pill.Clicked += () =>
        {
            if (Pill.State == PillState.Error) ShowMain(MainPage.History);       // an error capsule leads to the History
            else if (Pill.State == PillState.NoModel) ShowMain(MainPage.Models);   // no model downloaded: go and get one
            else if (Pill.State == PillState.HandsFree) Controller.StopHandsFree(); // a click is the other way to stop a hands-free recording
        };
        Pill.Prewarm(); // the capsule is hidden until the first dictation; render it once now so that first show is instant
        RefreshStartupRegistration();

        Tray = new TrayIcon();
        Hook = new HotkeyHook(chord) { HandsFree = Settings.HandsFree };
        Models = new ModelManager(Engine);
        Controller = new DictationController(Hook, Audio, Engine, Models, new Paster(Tray.Handle), Store, () => Settings);
        Controller.StateChanged += (s, m) => _ui.TryEnqueue(() =>
        {
            VoiceModeChanged?.Invoke(s switch { PillState.Listening or PillState.HandsFree => OrbMode.Listening, PillState.Transcribing => OrbMode.Thinking, _ => OrbMode.Idle }, Controller.CurrentTarget);
            // A recording made for the notes is shown by the orb, not the capsule (errors still use the capsule).
            bool forNotes = Controller.CurrentTarget != DictationTarget.Paste && s is PillState.Listening or PillState.HandsFree or PillState.Transcribing or PillState.Done;
            if (!forNotes) Pill.SetState(s, m);
        });
        Audio.Level += l => { Pill.PushLevel(l); LevelChanged?.Invoke(l); };
        Controller.Transcribed += t => _ui.TryEnqueue(() => ToneHeard?.Invoke(t));
        Controller.Deliver = DeliverAsync;
        Pill.RestingState = () => Controller.Paused ? PillState.Paused : PillState.Idle;

        Tray.OpenRequested += () => ShowMain(MainPage.Notes);
        Tray.SettingsRequested += () => ShowMain(MainPage.Settings);
        Tray.PauseToggled += paused => Controller.SetPaused(paused);
        Tray.QuitRequested += Quit;

        Hook.Start();
        Log.Info($"talkto: ready, hotkey {chord}");
        // Nothing is on screen at idle, so a manual launch says which keys to hold. At login it stays quiet.
        if (Environment.GetCommandLineArgs().Contains("--orb-bench")) new Talkto.App.Views.Orb.OrbSpikeWindow().Activate();
        bool atLogin = Environment.GetCommandLineArgs().Contains("--autostart");
        // A fresh install has no model (the app ships none): on a manual launch, take the user straight to where they get one.
        _ = Task.Run(async () =>
        {
            await Models.RefreshAsync();
            if (!atLogin && !Models.AnyInstalled) ShowMain(MainPage.Models);
        });
        if (!atLogin) Pill.ShowHint();

        // Start the engine router now (cheap: the model itself loads on first use) so the first dictation is fast.
        _ = Task.Run(async () =>
        {
            try { await Engine.EnsureStartedAsync(); }
            catch (Exception e) { Log.Info("engine: " + e.Message); _ui.TryEnqueue(() => Pill.SetState(PillState.Error, e.Message)); }
        });
    }

    /// <summary>Older installs registered the app at login without --autostart; add it so the launch hint stays quiet at login.</summary>
    private static void RefreshStartupRegistration()
    {
        try { StartupRegistration.AddAutostartArgument(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { Log.Info("startup: could not refresh the login entry: " + e.Message); }
    }

    /// <summary>The orb's mode and where the recording goes (UI thread).</summary>
    public event Action<OrbMode, DictationTarget>? VoiceModeChanged;
    /// <summary>Microphone level 0..1 (audio thread).</summary>
    public event Action<float>? LevelChanged;
    /// <summary>The tone the speech model sensed in the last transcript, or null (UI thread).</summary>
    public event Action<string?>? ToneHeard;
    /// <summary>A voice note was saved (UI thread).</summary>
    public event Action<Note>? VoiceNoteSaved;

    /// <summary>Raised on the UI thread after notes changed anywhere (a voice note arrived, another window edited one).</summary>
    public event Action? NotesChanged;
    public void RaiseNotesChanged() => _ui.TryEnqueue(() => NotesChanged?.Invoke());

    private Task<bool> DeliverAsync(DictationTarget target, DictationResult r)
    {
        var done = new TaskCompletionSource<bool>();
        if (!_ui.TryEnqueue(() =>
        {
            try { done.SetResult(DeliverToApp(target, r)); }
            catch (Exception e) { done.SetException(e); }
        })) done.SetResult(false);
        return done.Task;
    }

    /// <summary>On the UI thread. True if the app took the text (a voice note, or the open editor), false to let it be pasted.</summary>
    private bool DeliverToApp(DictationTarget target, DictationResult r)
    {
        var main = _main;
        bool mainIsFocused = main != null && PInvoke.GetForegroundWindow() == new HWND(main.Hwnd);
        if (target == DictationTarget.Paste && !mainIsFocused) return false;            // the usual case: paste into the other app
        if (target == DictationTarget.NewNote) { CreateVoiceNote(r); return true; }
        if (main != null && main.TryAcceptDictation(r.Text)) return true;               // the editor that is open takes it
        if (target == DictationTarget.EditorAppend || main?.IsNotesPageShown == true && main.NoTextFieldFocused) { CreateVoiceNote(r); return true; }
        return false;                                                                    // History, Settings...: paste into the text box that has focus
    }

    /// <summary>A note from a dictation: its words, the audio (a copy the note owns), how it sounded.</summary>
    public Note CreateVoiceNote(DictationResult r)
    {
        string? audio = null;
        if (r.AudioPath != null && File.Exists(r.AudioPath))
        {
            try
            {
                var dir = Path.Combine(Paths.AudioDir, "notes"); Directory.CreateDirectory(dir);
                audio = Path.Combine(dir, Path.GetFileNameWithoutExtension(r.AudioPath) + "-" + Guid.NewGuid().ToString("N")[..6] + ".wav");   // every note owns its own copy
                File.Copy(r.AudioPath, audio);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Info("notes: could not keep the recording: " + e.Message); audio = null; }
        }
        var note = Notes.Upsert(Note.Blank() with
        {
            Body = r.Text, EnrichText = r.EnrichText, Tone = r.Tone, AudioPath = audio, SourceDictationId = r.HistoryId > 0 ? r.HistoryId : null,
        });
        RaiseNotesChanged();
        _ui.TryEnqueue(() => VoiceNoteSaved?.Invoke(note));
        return note;
    }

    /// <summary>Notes stay in the trash for 7 days, as in Keep; then they and their files go.</summary>
    private void PurgeOldTrash()
    {
        try { DeleteFiles(Notes.PurgeTrash(TimeSpan.FromDays(7))); }
        catch (Exception e) when (e is Microsoft.Data.Sqlite.SqliteException or IOException) { Log.Info("notes: could not empty the old trash: " + e.Message); }
    }

    /// <summary>Deletes audio and image files that belonged to a removed note. Only ever touches files inside the app's data folder.</summary>
    public static void DeleteFiles(IEnumerable<string> paths)
    {
        foreach (var f in paths)
        {
            if (!Paths.IsInsideData(f)) { Log.Info("notes: refusing to delete a file outside the data folder: " + f); continue; }
            try { File.Delete(f); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Info("notes: could not delete " + f + ": " + e.Message); }
        }
    }

    public void SaveSettings()
    {
        try { SettingsStore.Save(Paths.SettingsFile, Settings); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Info("settings: could not save: " + e.Message); }
    }

    /// <summary>Applies a new hotkey immediately; returns false if the text is not a valid shortcut.</summary>
    public bool ApplyHotkey(string text)
    {
        if (!Chord.TryParse(text, out var chord)) return false;
        Hook.Chord = chord;
        Settings.Hotkey = chord.ToString();
        Pill.SetHotkeyText(chord.ToString());
        SaveSettings();
        return true;
    }

    public void ShowMain(MainPage page)
    {
        _ui.TryEnqueue(() =>
        {
            if (_main == null)
            {
                _main = new MainWindow(this);
                // Destroyed on close (not hidden) so an idle app holds no UI memory.
                _main.Closed += (_, _) => { _main = null; ReleaseMemoryLater(); };
            }
            _main.NavigateTo(page);
            _main.Activate();
        });
    }

    /// <summary>
    /// Collecting right inside Closed does little: WinUI still references the window at that moment. A few seconds
    /// later the window and its pages are unreachable, so a full compacting collection can give their memory back.
    /// </summary>
    private void ReleaseMemoryLater()
    {
        var timer = _ui.CreateTimer();
        timer.Interval = TimeSpan.FromSeconds(3);
        timer.IsRepeating = false;
        timer.Tick += (_, _) =>
        {
            if (_main != null) return; // reopened meanwhile
            GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
            GC.WaitForPendingFinalizers();
            GC.Collect();
        };
        timer.Start();
    }

    public void Quit()
    {
        Log.Info("talkto: quitting");
        Dispose();
        Application.Current.Exit();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Hook?.Dispose();
        Controller?.Dispose();
        Tray?.Dispose();
        Engine.Dispose();
        Notes?.Dispose();
        Store?.Dispose();
    }
}

internal enum MainPage { Notes, Archive, Trash, History, WordList, Models, Settings }
