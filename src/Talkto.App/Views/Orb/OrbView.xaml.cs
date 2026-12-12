using System.Diagnostics;
using ComputeSharp;
using ComputeSharp.WinUI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Talkto.App.Services;
using Talkto.Core.Orb;
using Windows.UI.ViewManagement;

namespace Talkto.App.Views.Orb;

/// <summary>Hands the render thread a frame at most N times a second, and none while stopped. It blocks the render thread (never the UI thread) between frames, so waiting costs no CPU.</summary>
internal sealed class FpsLimiter(Func<double> fps) : IFrameRequestQueue
{
    private long _next;
    private readonly ManualResetEventSlim _running = new(true);

    public void SetRunning(bool run) { if (run) _running.Set(); else _running.Reset(); }

    /// <summary>Blocks until the next frame is due. Cancellation propagates as an OperationCanceledException, which ends the render thread.</summary>
    public void Dequeue(out object? parameter, CancellationToken token)
    {
        parameter = null;
        _running.Wait(token);
        long now = Stopwatch.GetTimestamp();
        if (now < _next && token.WaitHandle.WaitOne(TimeSpan.FromSeconds((_next - now) / (double)Stopwatch.Frequency))) token.ThrowIfCancellationRequested();
        _next = Stopwatch.GetTimestamp() + (long)(Stopwatch.Frequency / fps());
    }
}

/// <summary>
/// The glass orb. State goes in from any thread (mode, microphone level, pulses, tone); the render thread reads it once per frame.
/// It renders only while <see cref="Active"/> (30 fps at rest, 60 while you speak or it is thinking), so a hidden or unfocused orb costs nothing.
/// </summary>
internal sealed partial class OrbView : UserControl
{
    private readonly OrbDynamics _dyn = new();
    private readonly FpsLimiter _limiter;
    private readonly long _start = Stopwatch.GetTimestamp();
    private readonly UISettings _ui = new();
    private long _last = Stopwatch.GetTimestamp();

    // written by other threads, read by the render thread (single values: volatile is enough)
    private volatile int _mode;
    private volatile float _rawLevel, _pulse, _px = 5, _py = 5;
    private volatile string? _tone;
    private volatile bool _toneDirty, _restart, _reduced;
    private float _pointerPower;
    private volatile bool _pointerOver;
    private bool _active = true;
    private bool _failed;

    public static readonly DependencyProperty OrbSizeProperty = DependencyProperty.Register(
        nameof(OrbSize), typeof(double), typeof(OrbView), new PropertyMetadata(280.0, (d, _) => ((OrbView)d).ApplySize()));

    /// <summary>Width and height of the orb's square, in DIP.</summary>
    public double OrbSize { get => (double)GetValue(OrbSizeProperty); set => SetValue(OrbSizeProperty, value); }

    /// <summary>Raised if the GPU path fails and the still fallback is shown instead.</summary>
    public event Action<Exception>? RenderFailed;

    public OrbView()
    {
        InitializeComponent();
        _limiter = new FpsLimiter(() => (OrbMode)_mode == OrbMode.Idle ? 30 : 60);
        ApplySize();

        try
        {
            Panel.FrameRequestQueue = _limiter;
            Panel.ShaderRunner = new ShaderRunner<OrbShader>(_ => NextFrame());
            Panel.RenderingFailed += (_, e) => DispatcherQueue.TryEnqueue(() => ShowFallback(e.Exception));
        }
        catch (Exception e) { ShowFallback(e); }

        Loaded += (_, _) => { _reduced = !_ui.AnimationsEnabled; _limiter.SetRunning(_active); _restart = true; };
        Unloaded += (_, _) => { _limiter.SetRunning(false); };
    }

    private void ApplySize() { Panel.Width = Panel.Height = OrbSize; }

    // ---- input ------------------------------------------------------------------------------

    public OrbMode Mode { get => (OrbMode)_mode; set => _mode = (int)value; }

    /// <summary>0..1 microphone level (any thread).</summary>
    public void PushLevel(float level) => _rawLevel = level;

    /// <summary>A short flash of the rim (a click, a finished transcript).</summary>
    public void Pulse(float amount = 1f) { if (amount > _pulse) _pulse = amount; }

    /// <summary>Shifts the colour to a detected tone ("Sad", "Happy", ...); null goes back to the default.</summary>
    public void SetTone(string? tone) { _tone = tone; _toneDirty = true; }

    /// <summary>Plays the intro again.</summary>
    public void Restart() => _restart = true;

    /// <summary>False while the window is hidden or in the background: the orb stops rendering and costs nothing.</summary>
    public bool Active
    {
        get => _active;
        set { _active = value; if (value) _reduced = !_ui.AnimationsEnabled; _limiter.SetRunning(value && IsLoaded); }
    }

    // ---- frame (render thread) -----------------------------------------------------------------

    private OrbShader NextFrame()
    {
        long now = Stopwatch.GetTimestamp();
        double dt = (now - _last) / (double)Stopwatch.Frequency; _last = now;
        double t = (now - _start) / (double)Stopwatch.Frequency;

        if (_restart) { _restart = false; _dyn.Restart(); }
        if (_toneDirty) { _toneDirty = false; _dyn.SetTone(_tone); }
        float pulse = _pulse; if (pulse > 0) { _pulse = 0; _dyn.Pulse(pulse); }
        _dyn.Step(dt, (OrbMode)_mode, _rawLevel, _reduced);

        // the pointer's push on the dust eases in and out
        _pointerPower += ((_pointerOver && !_reduced ? 1f : 0f) - _pointerPower) * (float)(1 - Math.Exp(-dt / 0.2));

        var tint = _dyn.Tint; var hot = OrbTone.Hot(tint);
        return new OrbShader((float)(_reduced ? t * 0.25 : t), _dyn.Level, _dyn.Surge, _dyn.Intro, _dyn.Swirl,
            new float3(tint.R, tint.G, tint.B), new float3(hot.R, hot.G, hot.B), new float2(_px, _py), _pointerPower);
    }

    private void ShowFallback(Exception e)
    {
        if (_failed) return;
        _failed = true;
        Log.Info("orb: GPU rendering failed, showing the still orb: " + e.Message);
        Panel.Visibility = Visibility.Collapsed; Fallback.Visibility = Visibility.Visible;
        RenderFailed?.Invoke(e);
    }

    // ---- pointer -------------------------------------------------------------------------------

    private void Host_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        var pos = e.GetCurrentPoint(Panel).Position;
        _px = (float)((pos.X / OrbSize - 0.5) * 2); _py = (float)((0.5 - pos.Y / OrbSize) * 2);
        _pointerOver = true;
    }

    private void Host_PointerExited(object sender, PointerRoutedEventArgs e) => _pointerOver = false;

    private void Host_PointerPressed(object sender, PointerRoutedEventArgs e) => Pulse(0.8f);
}
