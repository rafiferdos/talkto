using System.Numerics;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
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
    private const int WidthDip = 220, HeightDip = 44;
    private const int BarCount = 7;
    private static readonly TimeSpan Fade = TimeSpan.FromMilliseconds(160);

    private readonly Rectangle[] _bars = new Rectangle[BarCount];
    private readonly float[] _history = new float[BarCount];
    private readonly DispatcherQueueTimer _frame;
    private DateTime _listenStart;
    private float _latest, _envelope;
    private int _tick;
    private FrameworkElement[] _views = [];
    private PillState _state = PillState.Idle;
    private bool _dragging; private PointInt32 _dragWindow; private Windows.Graphics.PointInt32 _dragCursor; private bool _moved;
    private readonly HWND _hwnd;

    /// <summary>Raised after the user dragged the pill somewhere (x, y in screen pixels).</summary>
    public event Action<int, int>? Moved;

    public PillWindow(int? x, int? y, string hotkeyText)
    {
        InitializeComponent();
        SystemBackdrop = new AlwaysActiveMicaBackdrop();
        IdleText.Text = hotkeyText;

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

        for (int i = 0; i < BarCount; i++)
        {
            _bars[i] = new Rectangle { Width = 3, Height = 4, RadiusX = 1.5, RadiusY = 1.5, VerticalAlignment = VerticalAlignment.Center, Fill = (Brush)Application.Current.Resources["TextFillColorPrimaryBrush"] };
            Bars.Children.Add(_bars[i]);
        }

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

        int corner = 2; // DWMWCP_ROUND
        PInvoke.DwmSetWindowAttribute(_hwnd, (Windows.Win32.Graphics.Dwm.DWMWINDOWATTRIBUTE)33, &corner, sizeof(int));

        double scale = PInvoke.GetDpiForWindow(_hwnd) / 96.0;
        int w = (int)(WidthDip * scale), h = (int)(HeightDip * scale);
        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        int px = x ?? area.X + (area.Width - w) / 2;
        int py = y ?? area.Y + area.Height - h - (int)(56 * scale);
        // A remembered position from a monitor that is no longer connected must not strand the pill off-screen.
        if (x != null && DisplayArea.GetFromPoint(new PointInt32(px + w / 2, py + h / 2), DisplayAreaFallback.None) is null)
        { px = area.X + (area.Width - w) / 2; py = area.Y + area.Height - h - (int)(56 * scale); }
        AppWindow.MoveAndResize(new RectInt32(px, py, w, h));
    }

    /// <summary>Shows the pill without activating it.</summary>
    public void ShowPill() => AppWindow.Show(false);

    public void SetHotkeyText(string text) => IdleText.Text = text;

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
            case PillState.Idle: IdleIcon.Glyph = ""; IdleText.Opacity = 1; break;
            case PillState.Paused: IdleIcon.Glyph = ""; IdleText.Text = "Paused"; break;
            case PillState.Done:
                MsgIcon.Glyph = ""; MsgIcon.Foreground = (Brush)Application.Current.Resources["SystemFillColorSuccessBrush"];
                MsgText.Text = message ?? "Pasted"; break;
            case PillState.Error:
                MsgIcon.Glyph = ""; MsgIcon.Foreground = (Brush)Application.Current.Resources["SystemFillColorCriticalBrush"];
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
            _listenStart = DateTime.UtcNow; _envelope = 0; Array.Clear(_history); _tick = 0;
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
        timer.Tick += (_, _) => { if (_state == shownState) SetState(PillState.Idle, null); };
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
        Elapsed.Text = $"{(int)t.TotalMinutes}:{t.Seconds:00}";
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
