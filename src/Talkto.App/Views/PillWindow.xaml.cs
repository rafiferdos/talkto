using System.Diagnostics;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Talkto.App.Services;
using Talkto.Core.Audio;
using Windows.Foundation;
using Windows.Graphics;
using Windows.UI;
using Windows.UI.ViewManagement;
using Windows.Win32;
using Windows.Win32.Foundation;
using WinRT.Interop;

namespace Talkto.App.Views;

/// <summary>
/// The floating "ink capsule". The window is a fixed transparent, click-through canvas; the capsule inside it exists only while
/// the user dictates (or has paused dictation). It morphs between states with springs, driven by one render loop that runs only
/// while something is moving. It never takes focus (so it can't steal the paste) and never blocks clicks outside itself.
/// </summary>
internal sealed partial class PillWindow : Window
{
    // Geometry in DIP. The capsule sits at the bottom centre of the canvas; the canvas is bigger than any capsule so it can grow without resizing the window.
    private const int CanvasW = 380, CanvasH = 88, BottomMargin = 18, FullH = 40, PausedH = 28, BorderPx = 2;
    private const double ListenW = 232, HandsFreeW = 296, BusyW = 168, MinW = 112, MaxW = 340, LineW = 140, LineH = 24, TextMaxW = 276;
    private const double DoneHoldS = 1.6, ErrorHoldS = 3.2, HintHoldS = 2.5, LiftDip = 6;

    private enum Face { Hidden, Listening, Busy, Message, Paused }

    /// <summary>A critically damped-ish spring (about 4 % overshoot, settles in ~200 ms).</summary>
    private struct Spring
    {
        public double X, V, Target;
        public void Snap(double t) { X = Target = t; V = 0; }
        public void Step(double dt)
        {
            const double k = 650, c = 40;
            for (int i = 0; i < 2; i++) { V += (k * (Target - X) - c * V) * (dt / 2); X += V * (dt / 2); }
        }
        public readonly bool Settled => Math.Abs(Target - X) < 0.05 && Math.Abs(V) < 0.5;
    }

    private readonly HWND _hwnd;
    private readonly UISettings _uiSettings = new();
    private readonly PointCollection _points = new();
    private readonly float[] _history = new float[Waveform.PointCount];
    private readonly float[] _y = new float[Waveform.PointCount];
    private readonly GradientStop[] _stops;
    private Spring _w, _h, _lift;
    private double _opacity, _opacityTarget, _liveOpacity, _liveTarget, _msgOpacity, _msgTarget, _listenOnly, _listenOnlyTarget;
    private double _amp, _ampTarget, _phase, _sampleAcc, _sweep, _checkT, _holdUntilS;
    private float _latest, _envelope;
    private long _lastTicks, _clockStart, _listenStartTicks;
    private int _shownSecond = -1;
    private bool _looping, _visible, _dismissing, _animate = true, _showsCheck, _highContrast;
    private Face _face = Face.Hidden;
    private PillState _state;
    private string _hotkeyText;
    private double _scale = 1;
    private (int X, int Y)? _anchor;
    private double _regionW, _regionH;
    private Color _lineColor = Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF);

    // drag
    private bool _dragging, _moved;
    private PointInt32 _dragWindow, _dragCursor;

    /// <summary>Where the pill settles after a message: Idle (hidden), or Paused if dictation is paused.</summary>
    public Func<PillState>? RestingState { get; set; }
    /// <summary>The logical state last set (the error capsule uses it to open History on click).</summary>
    public PillState State => _state;
    /// <summary>Raised after the user dragged the capsule (its bottom-centre point, in screen pixels).</summary>
    public event Action<int, int>? Moved;
    /// <summary>Raised when the capsule is clicked without being dragged.</summary>
    public event Action? Clicked;

    public PillWindow(int? anchorX, int? anchorY, string hotkeyText)
    {
        InitializeComponent();
        SystemBackdrop = new TransparentBackdrop();
        _hotkeyText = hotkeyText;
        _hwnd = new HWND(WindowNative.GetWindowHandle(this));
        if (anchorX is { } ax && anchorY is { } ay) _anchor = (ax, ay);
        ConfigureWindow();

        _stops = [G0, G1, G2, G3, G4, G5, G6];
        for (int i = 0; i < Waveform.PointCount; i++) _points.Add(new Point(i * LineW / (Waveform.PointCount - 1), LineH / 2));
        Voice.Points = _points;
        _clockStart = Stopwatch.GetTimestamp();
    }

    private unsafe void ConfigureWindow()
    {
        var p = OverlappedPresenter.Create();
        p.IsAlwaysOnTop = true; p.IsResizable = false; p.IsMaximizable = false; p.IsMinimizable = false;
        p.SetBorderAndTitleBar(false, false);
        AppWindow.SetPresenter(p);
        AppWindow.IsShownInSwitchers = false;

        // No-activate + tool window: clicks and Show never take focus, and no taskbar / Alt+Tab entry.
        const int GWL_EXSTYLE = -20; const nint WS_EX_NOACTIVATE = 0x08000000, WS_EX_TOOLWINDOW = 0x80, WS_EX_TOPMOST = 0x8;
        var ex = PInvoke.GetWindowLongPtr(_hwnd, (Windows.Win32.UI.WindowsAndMessaging.WINDOW_LONG_PTR_INDEX)GWL_EXSTYLE);
        PInvoke.SetWindowLongPtr(_hwnd, (Windows.Win32.UI.WindowsAndMessaging.WINDOW_LONG_PTR_INDEX)GWL_EXSTYLE, ex | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW | WS_EX_TOPMOST);

        // The window is an invisible canvas: no DWM rounding, border or non-client shadow of its own.
        int noRound = 1, noBorder = unchecked((int)0xFFFFFFFE), ncOff = 1;  // DWMWCP_DONOTROUND, DWMWA_COLOR_NONE, DWMNCRP_DISABLED
        PInvoke.DwmSetWindowAttribute(_hwnd, (Windows.Win32.Graphics.Dwm.DWMWINDOWATTRIBUTE)33, &noRound, sizeof(int));
        PInvoke.DwmSetWindowAttribute(_hwnd, (Windows.Win32.Graphics.Dwm.DWMWINDOWATTRIBUTE)34, &noBorder, sizeof(int));
        PInvoke.DwmSetWindowAttribute(_hwnd, (Windows.Win32.Graphics.Dwm.DWMWINDOWATTRIBUTE)2, &ncOff, sizeof(int));
        // The transparent backdrop alone still renders black: an empty blur-behind region is what switches DWM to per-pixel alpha.
        var blur = new Windows.Win32.Graphics.Dwm.DWM_BLURBEHIND { dwFlags = 0x1 | 0x2, fEnable = true, hRgnBlur = PInvoke.CreateRectRgn(0, 0, -1, -1) };
        PInvoke.DwmEnableBlurBehindWindow(_hwnd, in blur);
    }

    // ------------------------------------------------------------------ public API

    public void SetHotkeyText(string text) => _hotkeyText = text;

    /// <summary>Renders the window once, invisibly, so the first real show after login is instant (layout and composition are built on first show).</summary>
    public void Prewarm()
    {
        Capsule.Opacity = 0;
        ShowWindow();
        var t = DispatcherQueue.CreateTimer();
        t.Interval = TimeSpan.FromMilliseconds(250); t.IsRepeating = false;
        t.Tick += (_, _) => { if (_face == Face.Hidden) HideWindow(); };
        t.Start();
    }

    /// <summary>Briefly tells the user which keys to hold (shown on a manual launch, not at login).</summary>
    public void ShowHint() => ShowMessage(Icon.None, $"Hold {_hotkeyText} to dictate", HintHoldS);

    /// <summary>0..1 microphone level; called from the capture thread.</summary>
    public void PushLevel(float level) => _latest = level;

    public void SetState(PillState state, string? message)
    {
        _state = state;
        Announce(state, message);
        switch (state)
        {
            case PillState.Listening: BeginLive(Face.Listening, ListenW); break;
            case PillState.HandsFree: BeginLive(Face.Listening, HandsFreeW, handsFree: true); break;
            case PillState.Transcribing: BeginLive(Face.Busy, BusyW); break;
            case PillState.Done: ShowMessage(Icon.Check, message ?? "Pasted", DoneHoldS); break;
            case PillState.Error: ShowMessage(Icon.Warn, message ?? "Something went wrong", ErrorHoldS); break;
            case PillState.NoModel: ShowMessage(Icon.Warn, message ?? "No speech model yet", ErrorHoldS + 1); break;
            case PillState.Paused: ShowPaused(); break;
            default: Dismiss(); break;
        }
    }

    // ------------------------------------------------------------------ states

    private enum Icon { None, Check, Warn, Pause }

    private void BeginLive(Face face, double width, bool handsFree = false)
    {
        bool listening = face == Face.Listening;
        HandsFreeLabel.Visibility = handsFree ? Visibility.Visible : Visibility.Collapsed;
        Voice.HorizontalAlignment = handsFree ? HorizontalAlignment.Left : HorizontalAlignment.Center;
        Voice.Margin = handsFree ? new Thickness(104, 0, 0, 0) : new Thickness(0);
        Appear(width, FullH);
        _face = face;
        _holdUntilS = 0;
        _liveTarget = 1; _msgTarget = 0; _listenOnlyTarget = listening ? 1 : 0;
        _ampTarget = listening ? 1 : 0;
        BusyLabel.Visibility = !listening && !_animate ? Visibility.Visible : Visibility.Collapsed;
        Voice.Visibility = !listening && !_animate ? Visibility.Collapsed : Visibility.Visible;
        if (listening)
        {
            _envelope = 0; Array.Clear(_history); _sampleAcc = 0; _shownSecond = -1;
            _listenStartTicks = Stopwatch.GetTimestamp();
            Elapsed.Text = "0:00"; ElapsedBrush.Color = _highContrast ? _lineColor : Color.FromArgb(0xB3, 0xFF, 0xFF, 0xFF); // high contrast: the system text colour, never white-on-white
            SetStops(listening: true);
        }
        else { _sweep = -0.3; SetStops(listening: false); }
        StartLoop();
    }

    private void ShowMessage(Icon icon, string text, double holdS)
    {
        OkCheck.Visibility = icon == Icon.Check ? Visibility.Visible : Visibility.Collapsed;
        ErrDot.Visibility = icon == Icon.Warn ? Visibility.Visible : Visibility.Collapsed;
        PauseIcon.Visibility = icon == Icon.Pause ? Visibility.Visible : Visibility.Collapsed;
        Msg.Text = text;
        Msg.Opacity = icon == Icon.Pause ? 0.7 : 1;
        Msg.Measure(new Size(TextMaxW, double.PositiveInfinity));
        double iconW = icon switch { Icon.Check => 14 + 8, Icon.Warn => 8 + 8, Icon.Pause => 7 + 8, _ => 0 };
        double padding = icon == Icon.Pause ? 14 : 20;
        double width = Math.Clamp(BorderPx + 2 * padding + iconW + Msg.DesiredSize.Width, MinW * (icon == Icon.Pause ? 0.7 : 1), MaxW);
        _showsCheck = icon == Icon.Check;
        _checkT = _animate ? 0 : 1;
        OkCheck.StrokeDashOffset = _animate && _showsCheck ? 9.4 : 0;

        Appear(width, icon == Icon.Pause ? PausedH : FullH);
        _face = icon == Icon.Pause ? Face.Paused : Face.Message;
        _liveTarget = 0; _msgTarget = 1; _listenOnlyTarget = 0; _ampTarget = 0;
        _holdUntilS = holdS > 0 ? NowS() + holdS : 0;
        StartLoop();
    }

    private void ShowPaused() => ShowMessage(Icon.Pause, "Paused", 0);

    /// <summary>Sinks away: down a little, narrower, fading out. The window hides when the fade finishes.</summary>
    private void Dismiss()
    {
        if (!_visible || _face == Face.Hidden) return;
        _dismissing = true; _face = Face.Hidden;
        _opacityTarget = 0; _liveTarget = 0; _msgTarget = 0; _listenOnlyTarget = 0; _ampTarget = 0; _holdUntilS = 0;
        if (_animate) { _lift.Target = 8; _w.Target = Math.Max(MinW * 0.6, _w.X * 0.8); }
        SetRegionFor(_w.X, _h.X);
        StartLoop();
    }

    /// <summary>Makes the capsule visible with the given target size: rises in from nothing when it was hidden, morphs when it was already showing.</summary>
    private void Appear(double width, double height)
    {
        bool wasShowing = _visible && _opacity > 0.05; // also true while sinking away: it then turns around smoothly instead of jumping
        _animate = _uiSettings.AnimationsEnabled;
        if (!wasShowing)
        {
            _highContrast = new AccessibilitySettings().HighContrast;
            _lineColor = _highContrast ? _uiSettings.GetColorValue(UIColorType.Foreground) : Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF);
            ShowWindow();
            _w.Snap(_animate ? 40 : width); _h.Snap(height);
            _lift.Snap(_animate ? LiftDip : 0);
            _opacity = 0;
        }
        _dismissing = false;
        _w.Target = width; _h.Target = height; _lift.Target = 0; _opacityTarget = 1;
        if (!_animate) { _w.Snap(width); _h.Snap(height); _lift.Snap(0); }
        SetRegionFor(Math.Max(_w.X, width), Math.Max(_h.X, height));
    }

    // ------------------------------------------------------------------ window, placement, click-through

    private void ShowWindow()
    {
        if (!_visible) { Place(); SetRegionFor(1, 1); } // nothing may swallow clicks while the capsule is invisible (pre-warm, login)
        AppWindow.Show(false);
        // Above everything, including full-screen windows: HWND_TOPMOST; SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE | SWP_SHOWWINDOW
        PInvoke.SetWindowPos(_hwnd, new HWND(-1), 0, 0, 0, 0, (Windows.Win32.UI.WindowsAndMessaging.SET_WINDOW_POS_FLAGS)(0x0001 | 0x0002 | 0x0010 | 0x0040));
        _visible = true;
    }

    private void HideWindow()
    {
        AppWindow.Hide();
        _visible = false; _dismissing = false;
        Capsule.Opacity = 0; _opacity = 0;
    }

    /// <summary>Bottom centre of the monitor the user is working on, or where they dragged it.</summary>
    private void Place()
    {
        var primary = DisplayArea.Primary;
        DisplayArea area = primary;
        bool useAnchor = false;
        if (_anchor is { } a && DisplayArea.GetFromPoint(new PointInt32(a.X, a.Y), DisplayAreaFallback.None) is { } anchored) { area = anchored; useAnchor = true; }
        else
        {
            var fg = PInvoke.GetForegroundWindow();
            if (!fg.IsNull) area = DisplayArea.GetFromWindowId(Win32Interop.GetWindowIdFromWindow(fg), DisplayAreaFallback.Primary);
        }

        uint dpi = 96;
        try { PInvoke.GetDpiForMonitor(new Windows.Win32.Graphics.Gdi.HMONITOR(Win32Interop.GetMonitorFromDisplayId(area.DisplayId)), Windows.Win32.UI.HiDpi.MONITOR_DPI_TYPE.MDT_EFFECTIVE_DPI, out dpi, out _); }
        catch (Exception e) { Log.Info("pill: could not read monitor DPI: " + e.Message); }
        _scale = dpi / 96.0;

        int w = (int)(CanvasW * _scale), h = (int)(CanvasH * _scale), margin = (int)(BottomMargin * _scale);
        var work = area.WorkArea;
        int px, py;
        if (useAnchor) { px = _anchor!.Value.X - w / 2; py = _anchor.Value.Y - (h - margin); }
        else { px = work.X + (work.Width - w) / 2; py = work.Y + work.Height - h - (int)((56 - BottomMargin) * _scale); }
        AppWindow.MoveAndResize(new RectInt32(px, py, w, h));
        _regionW = _regionH = 0;
    }

    /// <summary>
    /// Everything outside the capsule is click-through: the window is clipped to a rectangle around the capsule (its rounded
    /// ends are painted by XAML; a small margin keeps the anti-aliased edge). While it is moving the rectangle covers both
    /// the current and the target size, so growth is never cut off.
    /// </summary>
    private void SetRegionFor(double widthDip, double heightDip)
    {
        if (Math.Abs(widthDip - _regionW) < 0.5 && Math.Abs(heightDip - _regionH) < 0.5) return;
        _regionW = widthDip; _regionH = heightDip;
        int w = (int)(CanvasW * _scale), h = (int)(CanvasH * _scale), m = (int)(4 * _scale);
        int cw = (int)(widthDip * _scale), ch = (int)(heightDip * _scale);
        int left = (w - cw) / 2 - m, right = (w + cw) / 2 + m;
        int bottom = h - (int)(BottomMargin * _scale) + m + (int)(LiftDip * _scale), top = h - (int)(BottomMargin * _scale) - ch - m;
        PInvoke.SetWindowRgn(_hwnd, PInvoke.CreateRectRgn(Math.Max(0, left), Math.Max(0, top), Math.Min(w, right), Math.Min(h, bottom)), true); // BottomMargin keeps this rectangle several pixels clear of the window's bottom edge, where DWM draws a faint line
    }

    // ------------------------------------------------------------------ render loop

    private double NowS() => (Stopwatch.GetTimestamp() - _clockStart) / (double)Stopwatch.Frequency;

    private void StartLoop()
    {
        if (_looping) return;
        _looping = true;
        _lastTicks = Stopwatch.GetTimestamp();
        CompositionTarget.Rendering += OnRendering;
    }

    private void StopLoop()
    {
        if (!_looping) return;
        _looping = false;
        CompositionTarget.Rendering -= OnRendering;
    }

    private void OnRendering(object? sender, object e)
    {
        long now = Stopwatch.GetTimestamp();
        double dt = (now - _lastTicks) / (double)Stopwatch.Frequency;
        if (dt < 0.0135) return; // Rendering fires at the panel's refresh rate; ~70 Hz is plenty for this and cheaper on 144 Hz screens
        _lastTicks = now;
        Step(Math.Min(dt, 0.05));
    }

    private void Step(double dt)
    {
        _w.Step(dt); _h.Step(dt); _lift.Step(dt);
        double fade = _animate ? 1 - Math.Exp(-dt / 0.05) : 1;
        _opacity += (_opacityTarget - _opacity) * fade;
        _liveOpacity += (_liveTarget - _liveOpacity) * fade;
        _msgOpacity += (_msgTarget - _msgOpacity) * fade;
        _listenOnly += (_listenOnlyTarget - _listenOnly) * fade;
        _amp += (_ampTarget - _amp) * (_animate ? 1 - Math.Exp(-dt / 0.08) : 1);

        double width = Math.Max(_w.X, 24), height = Math.Max(_h.X, 20);
        Capsule.Width = width; Capsule.Height = height; Capsule.CornerRadius = new CornerRadius(height / 2);
        ContentClip.Rect = new Rect(0, 0, Math.Max(0, width - BorderPx), Math.Max(0, height - BorderPx));
        CapsuleShift.Y = _lift.X;
        Capsule.Opacity = _opacity;
        LiveGroup.Opacity = _liveOpacity;
        MessageGroup.Opacity = _msgOpacity;

        if (_liveOpacity > 0.01) StepLive(dt);
        if (_showsCheck && _checkT < 1)
        {
            _checkT = Math.Min(1, _checkT + dt / 0.22);
            OkCheck.StrokeDashOffset = 9.4 * (1 - (1 - Math.Pow(1 - _checkT, 3))); // ease-out cubic
        }

        if (_holdUntilS > 0 && NowS() >= _holdUntilS)
        {
            _holdUntilS = 0;
            _state = RestingState?.Invoke() ?? PillState.Idle; // so a click on the capsule that replaced an error is not taken for a click on the error
            if (_state == PillState.Paused) ShowPaused(); else Dismiss();
        }

        bool settled = _w.Settled && _h.Settled && _lift.Settled;
        if (_dismissing && _opacity < 0.02) { HideWindow(); StopLoop(); return; }
        if (settled && !_dismissing) SetRegionFor(_w.Target, _h.Target);
        // Nothing is moving and nothing is timed: stop the loop, so a paused capsule costs no CPU.
        if (_face == Face.Paused && settled && Math.Abs(_opacity - 1) < 0.01 && Math.Abs(_msgOpacity - 1) < 0.01) { Snap(); StopLoop(); }
    }

    private void Snap()
    {
        _opacity = _opacityTarget; _msgOpacity = _msgTarget; _liveOpacity = _liveTarget;
        Capsule.Opacity = _opacity; MessageGroup.Opacity = _msgOpacity; LiveGroup.Opacity = _liveOpacity;
    }

    /// <summary>The voice line, the recording dot and the timer.</summary>
    private void StepLive(double dt)
    {
        bool listening = _face == Face.Listening;
        // New level sample 30 times a second: fast attack, slow release, so speech looks alive without flickering.
        _sampleAcc += dt;
        while (_sampleAcc >= 1.0 / 30)
        {
            _sampleAcc -= 1.0 / 30;
            float target = listening ? MathF.Sqrt(Math.Clamp(_latest * 3f, 0, 1)) : 0;
            _envelope += (target - _envelope) * (target > _envelope ? 0.6f : 0.12f);
            Array.Copy(_history, 1, _history, 0, _history.Length - 1);
            _history[^1] = _envelope;
        }
        if (_animate) _phase += dt * 4;
        Waveform.Fill(_history, _phase, (float)_amp, _y);
        for (int i = 0; i < _y.Length; i++) _points[i] = new Point(i * LineW / (_y.Length - 1), LineH / 2 + _y[i] * (LineH / 2 - 1.5));

        if (!listening && _animate)
        {   // transcribing: a bright segment travels along the flat line
            _sweep += dt * 0.9; if (_sweep > 1.3) _sweep = -0.3;
            double b = Math.Clamp(_sweep, 0.12, 0.88), a = Math.Clamp(_sweep - 0.2, 0.12, 0.88), c = Math.Clamp(_sweep + 0.2, 0.12, 0.88);
            _stops[2].Offset = a; _stops[3].Offset = b; _stops[4].Offset = c;
        }

        double t = (Stopwatch.GetTimestamp() - _listenStartTicks) / (double)Stopwatch.Frequency;
        RecDot.Opacity = _listenOnly * (0.55 + 0.45 * (0.5 + 0.5 * Math.Sin(t * 2.4)));
        if (listening)
        {   // the timer appears after two seconds and turns amber in the last 30 s before the 10-minute limit
            int sec = (int)t;
            if (sec != _shownSecond)
            {
                _shownSecond = sec;
                Elapsed.Text = $"{sec / 60}:{sec % 60:00}";
                if (sec >= 570 && !_highContrast) ElapsedBrush.Color = Color.FromArgb(0xFF, 0xFF, 0xB8, 0x4D);
            }
        }
        Elapsed.Opacity = _listenOnly * Math.Clamp((t - 1.6) / 0.4, 0, 1);
    }

    /// <summary>Listening: the whole line is solid with soft ends. Transcribing: a dim line with a bright segment (set per frame).</summary>
    private void SetStops(bool listening)
    {
        var solid = Color.FromArgb(0xFF, _lineColor.R, _lineColor.G, _lineColor.B);
        var dim = Color.FromArgb(0x59, _lineColor.R, _lineColor.G, _lineColor.B);
        var clear = Color.FromArgb(0, _lineColor.R, _lineColor.G, _lineColor.B);
        _stops[0].Color = clear; _stops[6].Color = clear;
        _stops[1].Color = _stops[5].Color = listening || !_animate ? solid : dim;
        _stops[2].Color = _stops[4].Color = listening || !_animate ? solid : dim;
        _stops[3].Color = solid;
        if (listening || !_animate) { _stops[2].Offset = 0.3; _stops[3].Offset = 0.5; _stops[4].Offset = 0.7; }
    }

    private void Announce(PillState state, string? message)
    {
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(Root, state switch
        {
            PillState.Listening => "Listening", PillState.HandsFree => "Hands-free recording. Click the capsule or press the shortcut to stop.", PillState.Transcribing => "Transcribing", PillState.Paused => "Paused",
            PillState.Error or PillState.NoModel => message ?? "Error", PillState.Done => "Pasted", _ => "Ready" });
        // A name on a window that never takes focus is not read out by itself: raise a notification so Narrator speaks the change.
        if (state is PillState.Idle) return;
        try
        {
            var peer = Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.FromElement(Root)
                       ?? Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.CreatePeerForElement(Root);
            peer.RaiseNotificationEvent(Microsoft.UI.Xaml.Automation.Peers.AutomationNotificationKind.ActionCompleted,
                Microsoft.UI.Xaml.Automation.Peers.AutomationNotificationProcessing.ImportantMostRecent,
                state == PillState.Done ? "Pasted" : message ?? state.ToString(), "talkto-pill");
        }
        catch (Exception e) { Log.Info("pill: could not announce the state: " + e.Message); }
    }

    // ------------------------------------------------------------------ drag (the window never activates, so there is no title bar to grab)

    private void Root_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        PInvoke.GetCursorPos(out var pt);
        _dragCursor = new PointInt32(pt.X, pt.Y); _dragWindow = AppWindow.Position; _dragging = true; _moved = false;
        Root.CapturePointer(e.Pointer);
    }

    private void Root_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_dragging) return;
        PInvoke.GetCursorPos(out var pt);
        int dx = pt.X - _dragCursor.X, dy = pt.Y - _dragCursor.Y;
        if (!_moved && Math.Abs(dx) + Math.Abs(dy) < 4) return;
        _moved = true;
        AppWindow.Move(new PointInt32(_dragWindow.X + dx, _dragWindow.Y + dy));
    }

    private void Root_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_dragging) return;
        _dragging = false; Root.ReleasePointerCaptures();
        if (!_moved) { Clicked?.Invoke(); return; }
        _scale = PInvoke.GetDpiForWindow(_hwnd) / 96.0; // the drop may be on a monitor with another scale than the one Place() measured
        int ax = AppWindow.Position.X + (int)(CanvasW * _scale / 2), ay = AppWindow.Position.Y + (int)((CanvasH - BottomMargin) * _scale);
        _regionW = _regionH = 0; SetRegionFor(_w.Target, _h.Target);
        _anchor = (ax, ay);
        Moved?.Invoke(ax, ay);
    }
}
