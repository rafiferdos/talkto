using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Talkto.App.Services;
using Talkto.Core.Engine;
using Talkto.Core.Hotkeys;
using Talkto.Core.Settings;

namespace Talkto.App.Views;

internal sealed partial class SettingsPage : UserControl
{
    private readonly AppHost _host;
    private readonly MainWindow _window;
    private bool _loading = true;
    private bool _keyUnreadable;

    // shortcut recorder
    private bool _recording;
    private readonly HashSet<int> _down = [], _peak = [];

    private AppSettings S => _host.Settings;

    public SettingsPage(AppHost host, MainWindow window)
    {
        (_host, _window) = (host, window);
        InitializeComponent();

        HotkeyButton.Content = S.Hotkey;
        ModelTitle.Text = "Speech model: " + EngineModels.DisplayName(EngineModels.FromChoice(S.Model));
        HandsFreeToggle.IsOn = S.HandsFree;
        ThemeBox.SelectedItem = ThemeBox.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == S.Theme) ?? ThemeBox.Items[0];
        LanguageBox.SelectedItem = LanguageBox.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == S.Language) ?? LanguageBox.Items[0];
        ExportPath.Text = string.IsNullOrWhiteSpace(S.ExportFolder) ? "Not set. You'll be asked the first time you export." : S.ExportFolder;

        MicBox.Items.Add(new ComboBoxItem { Content = "System default", Tag = "" });
        foreach (var (id, name) in AudioCapture.ListMics()) MicBox.Items.Add(new ComboBoxItem { Content = name, Tag = id });
        MicBox.SelectedItem = MicBox.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == (S.MicDeviceId ?? "")) ?? MicBox.Items[0];

        StartupToggle.IsOn = StartupRegistration.IsEnabled();

        AiToggle.IsOn = S.AiCleanup.Enabled;
        AiFields.Visibility = S.AiCleanup.Enabled ? Visibility.Visible : Visibility.Collapsed;
        AiUrl.Text = S.AiCleanup.BaseUrl; AiModel.Text = S.AiCleanup.Model;
        AiKey.Password = SecretStore.Unprotect(S.AiCleanup.ApiKeyProtected);
        _keyUnreadable = S.AiCleanup.ApiKeyProtected.Length > 0 && AiKey.Password.Length == 0;
        AiPrompt.Text = S.AiCleanup.Prompt;

        Unloaded += (_, _) => StopRecording();
        _loading = false;
    }

    // ---- shortcut ----
    private void Hotkey_Click(object sender, RoutedEventArgs e)
    {
        if (_recording) { StopRecording(); HotkeyButton.Content = S.Hotkey; return; }
        _recording = true; _down.Clear(); _peak.Clear();
        _host.Hook.Recording = true;
        _host.Hook.RawKey += OnRawKey;
        HotkeyButton.Content = "Press the shortcut…";
        HotkeyHelp.Text = "Press and release the keys you want. Esc cancels.";
    }

    private void OnRawKey(int vk, bool down) => DispatcherQueue.TryEnqueue(() => HandleKey(vk, down)); // hook thread -> UI

    private void HandleKey(int vk, bool down)
    {
        if (!_recording) return;
        var k = Chord.Normalize(vk);
        if (down)
        {
            if (k == Chord.VkEsc && _down.Count == 0) { StopRecording(); HotkeyButton.Content = S.Hotkey; return; } // Esc
            _down.Add(k); _peak.Add(k);
            HotkeyButton.Content = Describe();
            return;
        }
        _down.Remove(k);
        if (_down.Count == 0 && _peak.Count > 0) Finish();
    }

    private string Describe() => Chord.FromKeys(_peak) + " …";

    private void Finish()
    {
        var accepted = _host.ApplyHotkey(Chord.FromKeys(_peak).ToString());
        StopRecording();
        HotkeyButton.Content = S.Hotkey;
        HotkeyHelp.Text = accepted ? "Saved. Hold it to talk, release to paste."
            : "That shortcut won't work. Use two modifier keys (like Ctrl+Win), or a modifier plus a key.";
    }

    private void StopRecording()
    {
        if (!_recording) return;
        _recording = false;
        _host.Hook.RawKey -= OnRawKey;
        _host.Hook.Recording = false;
    }

    // ---- dictation ----
    private void OpenModels_Click(object sender, RoutedEventArgs e) => _window.NavigateTo(MainPage.Models);

    private void HandsFree_Toggled(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        S.HandsFree = HandsFreeToggle.IsOn; _host.Hook.HandsFree = S.HandsFree; _host.SaveSettings();
    }

    private void Theme_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || ThemeBox.SelectedItem is not ComboBoxItem item) return;
        S.Theme = (string)item.Tag; _host.SaveSettings(); _window.ApplyTheme();
    }

    private void Language_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || LanguageBox.SelectedItem is not ComboBoxItem item) return;
        S.Language = (string)item.Tag; _host.SaveSettings();
    }

    private void Mic_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || MicBox.SelectedItem is not ComboBoxItem item) return;
        S.MicDeviceId = (string)item.Tag is { Length: > 0 } id ? id : null; _host.SaveSettings();
    }

    // ---- output / system ----
    private async void ExportFolder_Click(object sender, RoutedEventArgs e)
    {
        var folder = await Pickers.PickFolderAsync(_window.Hwnd);
        if (folder == null) return;
        S.ExportFolder = folder; ExportPath.Text = folder; _host.SaveSettings();
    }

    private void Startup_Toggled(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        try { StartupRegistration.Set(StartupToggle.IsOn); S.StartWithWindows = StartupToggle.IsOn; _host.SaveSettings(); }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException)
        { Log.Info("startup: " + ex.Message); _loading = true; StartupToggle.IsOn = !StartupToggle.IsOn; _loading = false; }
    }

    // ---- AI cleanup ----
    private void Ai_Toggled(object sender, RoutedEventArgs e)
    {
        AiFields.Visibility = AiToggle.IsOn ? Visibility.Visible : Visibility.Collapsed;
        if (_loading) return;
        S.AiCleanup.Enabled = AiToggle.IsOn; _host.SaveSettings();
    }

    private void Ai_LostFocus(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        S.AiCleanup.BaseUrl = AiUrl.Text.Trim(); S.AiCleanup.Model = AiModel.Text.Trim();
        if (!(_keyUnreadable && AiKey.Password.Length == 0)) { S.AiCleanup.ApiKeyProtected = SecretStore.Protect(AiKey.Password); _keyUnreadable = false; }
        S.AiCleanup.Prompt = string.IsNullOrWhiteSpace(AiPrompt.Text) ? AiCleanupSettings.DefaultPrompt : AiPrompt.Text;
        _host.SaveSettings();
    }

    private void ResetPrompt_Click(object sender, RoutedEventArgs e)
    {
        AiPrompt.Text = AiCleanupSettings.DefaultPrompt; S.AiCleanup.Prompt = AiCleanupSettings.DefaultPrompt; _host.SaveSettings();
    }

    // ---- about ----
    private static void Open(string folder)
    {
        Directory.CreateDirectory(folder);
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true });
    }
    private void OpenLogs_Click(object sender, RoutedEventArgs e) => Open(Path.GetDirectoryName(Paths.LogFile)!);
    private void OpenData_Click(object sender, RoutedEventArgs e) => Open(Paths.Root);
}
