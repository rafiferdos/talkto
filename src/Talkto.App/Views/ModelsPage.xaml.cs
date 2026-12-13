using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Talkto.App.Services;
using Talkto.Core.Engine;

namespace Talkto.App.Views;

internal enum ModelState { Unavailable, NotDownloaded, Downloading, Ready }

/// <summary>One model card. Plain INotifyPropertyChanged so x:Bind needs no reflection (Native AOT).</summary>
internal sealed class ModelItem(ModelInfo info) : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    private void Changed(params string[] names) { foreach (var n in names) PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n)); }

    public ModelInfo Info => info;
    public string Name => info.Name;
    public string Blurb => info.Blurb;
    public bool Tones => info.Tones;
    public string Facts => $"{info.Languages}  ·  Licence: {info.License}" + (info.Memory.Length > 0 ? $"  ·  About {info.Memory} of memory while loaded" : "");

    private ModelState _state; private bool _active; private double _fraction; private bool _fractionKnown; private long _bytes; private string _error = "";
    public ModelState State { get => _state; set { _state = value; Refresh(); } }
    public bool IsActive { get => _active; set { _active = value; Refresh(); } }
    public string Error { get => _error; set { _error = value; Refresh(); } }
    public void Report(DownloadProgress p) { _bytes = p.Bytes; _fractionKnown = p.Fraction.HasValue; _fraction = p.Fraction ?? 0; Refresh(); }
    public void ResetProgress() { _bytes = 0; _fraction = 0; _fractionKnown = info.DownloadMb > 0; Refresh(); }

    public string SizeText => info.DownloadMb > 0 ? Mb(info.DownloadMb * 1048576L) : "Size shown when downloaded";
    public bool ShowProgress => _state == ModelState.Downloading;
    public double ProgressValue => _fraction * 100;
    public bool ProgressIndeterminate => _state == ModelState.Downloading && !_fractionKnown;
    public string ProgressText => _fractionKnown ? $"{Mb(_bytes)} of {Mb(info.DownloadMb * 1048576L)}" : $"{Mb(_bytes)} downloaded";
    public bool ShowRemove => _state == ModelState.Ready;
    public bool IsDefaultButton => !IsAccent;
    public bool IsAccent => _state == ModelState.NotDownloaded || (_state == ModelState.Ready && !_active);
    public bool PrimaryEnabled => _state is ModelState.NotDownloaded or ModelState.Downloading || (_state == ModelState.Ready && !_active);
    public string PrimaryLabel => _state switch
    {
        ModelState.Unavailable => "Not available",
        ModelState.NotDownloaded => info.DownloadMb > 0 ? $"Download ({Mb(info.DownloadMb * 1048576L)})" : "Download",
        ModelState.Downloading => "Cancel",
        _ => _active ? "In use" : "Use this model",
    };
    public string Note => _error.Length > 0 ? _error : ModelCatalog.UnavailableReason(info) ?? "";
    public bool HasNote => Note.Length > 0;

    private void Refresh() => Changed(nameof(IsActive), nameof(Note), nameof(HasNote), nameof(ShowProgress), nameof(ProgressValue), nameof(ProgressIndeterminate),
        nameof(ProgressText), nameof(ShowRemove), nameof(IsAccent), nameof(IsDefaultButton), nameof(PrimaryEnabled), nameof(PrimaryLabel));

    private static string Mb(long bytes) => bytes >= 1L << 30 ? $"{bytes / (double)(1L << 30):0.0} GB" : $"{bytes / 1048576.0:0} MB";
}

internal sealed partial class ModelsPage : UserControl
{
    private readonly AppHost _host;
    public ObservableCollection<ModelItem> Items { get; } = [];

    public ModelsPage(AppHost host)
    {
        _host = host;
        InitializeComponent();
        foreach (var m in ModelCatalog.All) Items.Add(new ModelItem(m) { State = ModelCatalog.IsSupported(m) ? ModelState.NotDownloaded : ModelState.Unavailable });
        Loaded += async (_, _) =>
        {
            _host.Models.Changed += OnModelsChanged; _host.Models.DownloadProgressed += OnProgress; _host.Models.DownloadEnded += OnEnded;
            foreach (var i in Items.Where(i => _host.Models.IsDownloading(i.Info.Id)))   // a download that went on while you were elsewhere
            { i.State = ModelState.Downloading; if (_host.Models.ProgressOf(i.Info.Id) is { } p) i.Report(p); }
            await _host.Models.RefreshAsync(); Sync();
        };
        Unloaded += (_, _) => { _host.Models.Changed -= OnModelsChanged; _host.Models.DownloadProgressed -= OnProgress; _host.Models.DownloadEnded -= OnEnded; };
        Sync();
    }

    public static Visibility Vis(bool v) => v ? Visibility.Visible : Visibility.Collapsed;

    private void OnModelsChanged() => DispatcherQueue.TryEnqueue(Sync);

    /// <summary>Brings every card in line with what the engine has and which model is in use.</summary>
    private void Sync()
    {
        var active = EngineModels.FromChoice(_host.Settings.Model);
        foreach (var i in Items)
        {
            if (i.State == ModelState.Downloading) { i.IsActive = false; continue; }
            if (ModelCatalog.UnavailableReason(i.Info) != null) { i.State = ModelState.Unavailable; continue; }
            i.State = _host.Models.IsInstalled(i.Info.Id) ? ModelState.Ready : ModelState.NotDownloaded;
            i.IsActive = i.State == ModelState.Ready && i.Info.Id == active;
        }
        DiskText.Text = ModelManager.DiskUsage() is > 0 and var used ? $"Downloaded models use {used / (double)(1L << 30):0.0} GB on this PC." : "No models downloaded yet.";
    }

    private void Primary_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not ModelItem item) return;
        switch (item.State)
        {
            case ModelState.Downloading: _host.Models.Cancel(item.Info.Id); break;
            case ModelState.Ready: _host.Settings.Model = item.Info.Id; _host.SaveSettings(); Sync(); break;
            case ModelState.NotDownloaded:
                item.Error = ""; item.ResetProgress(); item.State = ModelState.Downloading;
                _host.Models.StartDownload(item.Info.Id);
                break;
        }
    }

    private void OnProgress(string id, DownloadProgress p) => DispatcherQueue.TryEnqueue(() => { if (Items.FirstOrDefault(i => i.Info.Id == id) is { } item) { item.State = ModelState.Downloading; item.Report(p); } });

    private void OnEnded(string id, string? error) => DispatcherQueue.TryEnqueue(() =>
    {
        if (Items.FirstOrDefault(i => i.Info.Id == id) is not { } item) return;
        item.State = ModelState.NotDownloaded; item.Error = error ?? "";
        // The first model you get becomes the one in use, so dictation works straight away.
        if (error == null && !_host.Models.IsInstalled(EngineModels.FromChoice(_host.Settings.Model))) { _host.Settings.Model = id; _host.SaveSettings(); }
        Sync();
    });

    private async void Remove_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not ModelItem item) return;
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot, Title = $"Remove {item.Name}?",
            Content = "The downloaded files are deleted from this PC. You can download it again later.",
            PrimaryButtonText = "Remove", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Close,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        try { await _host.Models.RemoveAsync(item.Info.Id); item.Error = ""; }
        catch (EngineException ex) { item.Error = ex.Message; }
        Sync();
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(ModelManager.ModelsDir);
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{ModelManager.ModelsDir}\"") { UseShellExecute = true });
    }
}
