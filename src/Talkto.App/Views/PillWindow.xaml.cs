using System.Numerics;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Shapes;
using Talkto.App.Services;
using Windows.Graphics;
using Windows.UI.ViewManagement;
using Windows.Win32;
using Windows.Win32.Foundation;
using WinRT.Interop;

namespace Talkto.App.Views;

/// <summary>
/// The small always-on-top bar. Never activated (so it can't steal focus from the app being dictated into),
/// fixed size (animating window size is janky), state changes crossfade inside it.
/// </summary>
internal sealed partial class PillWindow : Window
{
    // The window is a fixed transparent canvas; the capsule floats in its bottom centre and morphs inside it.
    private const int WidthDip = 380, HeightDip = 88, CapsuleBottomDip = 12, CapsuleHeightDip = 40, CapsuleWidthDip = 232;
    private const int BarCount = 7;
    private static readonly TimeSpan Fade = TimeSpan.FromMilliseconds(160);

    private readonly Rectangle[] _bars;
    private readonly float[] _history = new float[BarCount];
    private readonly DispatcherQueueTimer _frame;
    private DateTime _listenStart;
    private float _latest, _envelope;
    private int _tick;
    private FrameworkElement[] _views;
    private PillState _state;
    private string _hotkeyText;

    /// <summary>Where the pill settles after a message: Idle, or Paused if dictation is paused.</summary>
    public Func<PillState>? RestingState { get; set; }
    private bool _dragging, _moved;
    private PointInt32 _dragWindow, _dragCursor;
    private int _shownSecond = -1;
    private readonly HWND _hwnd;

    /// <summary>Raised after the user dragged the pill somewhere (x, y in screen pixels).</summary>
    public event Action<int, int>? Moved;

    public PillWindow(int? x, int? y, string hotkeyText)
    {
        InitializeComponent();
        SystemBackdrop = new TransparentBackdrop();
        _hotkeyText = IdleText.Text = hotkeyText;

        _hwnd = new HWND(WindowNative.GetWindowHandle(this));
        ConfigureWindow(x, y);

        _views = [IdleView, ListeningView, BusyView, MessageView];
        bool animate = new UISettings().AnimationsEnabled;
        foreach (var v in _views)
        {
            v.OpacityTransition = new ScalarTransition { Duration = animate ? Fade : TimeSpan.Zero };
            v.TranslationTransition = new Vector3Transition { Duration = animate ? Fade : TimeSpan.Zero };
            v.Translation = new Vector3(0, v == IdleView ? 0 : 6, 0);
        }
        IdleView.Opacity = 1;

        _bars = [Bar0, Bar1, Bar2, Bar3, Bar4, Bar5, Bar6];

        _frame = DispatcherQueue.GetForCurrentThread().CreateTimer();
        _frame.Interval = TimeSpan.FromMilliseconds(33);
        _frame.Tick += (_, _) => OnFrame();
    }

    private unsafe void ConfigureWindow(int? x, int? y)
    {
        var p = OverlappedPresenter.Create();
        p.IsAlwaysOnTop = true; p.IsResizable = false; p.IsMaximizable = false; p.IsMinimizable = false;
        p.SetBorderAndTitleBar(false, false);
        AppWindow.SetPresenter(p);
        AppWindow.IsShownInSwitchers = false;

        // No-activate + tool window: clicks and Show never take focus, and no taskbar / Alt+Tab entry.
        const int GWL_EXSTYLE = -20; const nint WS_EX_NOACTIVATE = 0x08000000, WS_EX_TOOLWINDOW = 0x80;
        var ex = PInvoke.GetWindowLongPtr(_hwnd, (Windows.Win32.UI.WindowsAndMessaging.WINDOW_LONG_PTR_INDEX)GWL_EXSTYLE);
        PInvoke.SetWindowLongPtr(_hwnd, (Windows.Win32.UI.WindowsAndMessaging.WINDOW_LONG_PTR_INDEX)GWL_EXSTYLE, ex | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW);

        // The window is an invisible canvas: no DWM rounding, border or non-client shadow of its own.
        int noRound = 1, noBorder = unchecked((int)0xFFFFFFFE), ncOff = 1;  // DWMWCP_DONOTROUND, DWMWA_COLOR_NONE, DWMNCRP_DISABLED
        PInvoke.DwmSetWindowAttribute(_hwnd, (Windows.Win32.Graphics.Dwm.DWMWINDOWATTRIBUTE)33, &noRound, sizeof(int));
        PInvoke.DwmSetWindowAttribute(_hwnd, (Windows.Win32.Graphics.Dwm.DWMWINDOWATTRIBUTE)34, &noBorder, sizeof(int));
        PInvoke.DwmSetWindowAttribute(_hwnd, (Windows.Win32.Graphics.Dwm.DWMWINDOWATTRIBUTE)2, &ncOff, sizeof(int));
        // The transparent backdrop alone still renders black: an empty blur-behind region is what switches DWM to per-pixel alpha.
        var blur = new Windows.Win32.Graphics.Dwm.DWM_BLURBEHIND { dwFlags = 0x1 | 0x2, fEnable = true, hRgnBlur = PInvoke.CreateRectRgn(0, 0, -1, -1) };
        PInvoke.DwmEnableBlurBehindWindow(_hwnd, in blur);

        double scale = PInvoke.GetDpiForWindow(_hwnd) / 96.0;
        int w = (int)(WidthDip * scale), h = (int)(HeightDip * scale);
        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        int px = x ?? area.X + (area.Width - w) / 2;
        int py = y ?? area.Y + area.Height - h - (int)(44 * scale);
        // A remembered position from a monitor that is no longer connected must not strand the pill off-screen.
        if (x != null && DisplayArea.GetFromPoint(new PointInt32(px + w / 2, py + h / 2), DisplayAreaFallback.None) is null)
        { px = area.X + (area.Width - w) / 2; py = area.Y + area.Height - h - (int)(44 * scale); }
        AppWindow.MoveAndResize(new RectInt32(px, py, w, h));
        ClipToCapsule(CapsuleWidthDip);
    }

    /// <summary>
    /// Makes everything outside the capsule click-through by clipping the window to a rectangle around it.
    /// (The capsule's own corners are painted by XAML; the 4 px margin keeps its anti-aliased edge.)
    /// </summary>
    private void ClipToCapsule(double widthDip)
    {
        double scale = PInvoke.GetDpiForWindow(_hwnd) / 96.0;
        int w = (int)(WidthDip * scale), h = (int)(HeightDip * scale), m = (int)(4 * scale);
        int cw = (int)(widthDip * scale), ch = (int)(CapsuleHeightDip * scale);
        int left = (w - cw) / 2 - m, right = (w + cw) / 2 + m;
        int bottom = h - (int)(CapsuleBottomDip * scale) + m, top = bottom - ch - 2 * m;
        PInvoke.SetWindowRgn(_hwnd, PInvoke.CreateRectRgn(Math.Max(0, left), Math.Max(0, top), Math.Min(w, right), Math.Min(h, bottom)), true);
    }

    /// <summary>Shows the pill without activating it, above everything including full-screen windows.</summary>
    public void ShowPill()
    {
        AppWindow.Show(false);
        // HWND_TOPMOST = -1; SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE | SWP_SHOWWINDOW
        PInvoke.SetWindowPos(_hwnd, new HWND(-1), 0, 0, 0, 0, (Windows.Win32.UI.WindowsAndMessaging.SET_WINDOW_POS_FLAGS)(0x0001 | 0x0002 | 0x0010 | 0x0040));
    }

    public void SetHotkeyText(string text) { _hotkeyText = text; if (_state == PillState.Idle) IdleText.Text = text; }

    public void SetState(PillState state, string? message)
    {
        _state = state;
        FrameworkElement target = state switch
        {
            PillState.Listening => ListeningView,
            PillState.Transcribing => BusyView,
            PillState.Done or PillState.Error => MessageView,
            _ => IdleView,
        };

        switch (state)
        {
            case PillState.Idle: IdleIcon.Glyph = ""; IdleText.Text = _hotkeyText; break;
            case PillState.Paused: IdleIcon.Glyph = ""; IdleText.Text = "Paused"; break;
            case PillState.Done:
                OkIcon.Visibility = Visibility.Visible; ErrIcon.Visibility = Visibility.Collapsed;
                MsgText.Text = message ?? "Pasted"; break;
            case PillState.Error:
                OkIcon.Visibility = Visibility.Collapsed; ErrIcon.Visibility = Visibility.Visible;
                MsgText.Text = message ?? "Something went wrong"; break;
        }

        foreach (var v in _views)
        {
            bool on = v == target;
            v.Opacity = on ? 1 : 0;
            v.Translation = new Vector3(0, on ? 0 : 6, 0);
            v.IsHitTestVisible = on;
        }

        if (state == PillState.Listening)
        {
            _listenStart = DateTime.UtcNow; _envelope = 0; Array.Clear(_history); _tick = 0; _shownSecond = -1;
            _frame.Start();
        }
        else _frame.Stop();

        if (state is PillState.Done) Reset(TimeSpan.FromMilliseconds(900));
        else if (state is PillState.Error) Reset(TimeSpan.FromMilliseconds(2800));
        Spinner.IsActive = state == PillState.Transcribing;
        AutomationAnnouncement(state, message);
    }

    private void AutomationAnnouncement(PillState state, string? message)
    {
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(Root, state switch
        {
            PillState.Listening => "Listening", PillState.Transcribing => "Transcribing", PillState.Paused => "Paused",
            PillState.Error => message ?? "Error", PillState.Done => "Pasted", _ => "Ready" });
    }

    private void Reset(TimeSpan after)
    {
        var timer = DispatcherQueue.GetForCurrentThread().CreateTimer();
        timer.Interval = after; timer.IsRepeating = false;
        var shownState = _state;
        timer.Tick += (_, _) => { if (_state == shownState) SetState(RestingState?.Invoke() ?? PillState.Idle, null); };
        timer.Start();
    }

    /// <summary>0..1 microphone level; called from the capture thread.</summary>
    public void PushLevel(float level) => _latest = level;

    private void OnFrame()
    {
        // Fast attack, slow release, so speech looks alive without flickering.
        float target = MathF.Sqrt(Math.Clamp(_latest * 3f, 0, 1));
        _envelope = target > _envelope ? _envelope + (target - _envelope) * 0.6f : _envelope + (target - _envelope) * 0.12f;
        if (++_tick % 2 == 0)
        {
            Array.Copy(_history, 1, _history, 0, BarCount - 1);
            _history[BarCount - 1] = _envelope;
            for (int i = 0; i < BarCount; i++) _bars[i].Height = 4 + 22 * _history[i];
        }
        var t = DateTime.UtcNow - _listenStart;
        if ((int)t.TotalSeconds != _shownSecond)
        {
            _shownSecond = (int)t.TotalSeconds;
            Elapsed.Text = $"{(int)t.TotalMinutes}:{t.Seconds:00}";
        }
        RecDot.Opacity = 0.55 + 0.45 * Math.Abs(Math.Sin(t.TotalSeconds * 3));
    }

    // ---- drag (the window never activates, so there is no title bar to grab) ----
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
        if (_moved) Moved?.Invoke(AppWindow.Position.X, AppWindow.Position.Y);
    }
}
