using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Talkto.Core.Hotkeys;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.Input.KeyboardAndMouse;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Talkto.App.Services;

/// <summary>
/// Global low-level keyboard hook (WH_KEYBOARD_LL) on its own message-loop thread. RegisterHotKey cannot do
/// modifier-only chords like Ctrl+Win or hold/release, so the hook feeds a pure state machine instead.
/// The callback only runs the state machine and raises events; subscribers must not block
/// (Windows silently drops a hook that takes too long).
/// </summary>
internal sealed unsafe class HotkeyHook : IDisposable
{
    /// <summary>Tags the keys we inject ourselves so the hook ignores them ("talk").</summary>
    public const nuint Marker = 0x74616C6B;

    private static HotkeyHook? s_current;

    private readonly HotkeyStateMachine _machine;
    private readonly object _gate = new();
    private Thread? _thread;
    private uint _threadId;
    private HHOOK _hook;
    private bool _winUsed;

    /// <summary>Start/Stop/Cancel for the configured chord. Raised on the hook thread.</summary>
    public event Action<HotkeyAction>? Action;
    /// <summary>Every real key event (virtual key, isDown). Used by the shortcut recorder. Hook thread.</summary>
    public event Action<int, bool>? RawKey;

    /// <summary>While true the chord is not matched (the recorder is capturing a new shortcut).</summary>
    public volatile bool Recording;

    public HotkeyHook(Chord chord) => _machine = new HotkeyStateMachine(chord);

    /// <summary>Double-tap hands-free on or off.</summary>
    public bool HandsFree { set { lock (_gate) _machine.HandsFree = value; } }

    /// <summary>The recording ended by another route (capsule click, limit, lost mic): leave latched mode so the next press starts normally.</summary>
    public void EndHandsFree() { lock (_gate) _machine.EndLatched(); }

    public Chord Chord
    {
        get { lock (_gate) return _machine.Chord; }
        set { lock (_gate) _machine.Chord = value; }
    }

    public void Start()
    {
        using var ready = new ManualResetEventSlim();
        _thread = new Thread(() => Run(ready)) { IsBackground = true, Name = "talkto keyboard hook" };
        _thread.Start();
        if (!ready.Wait(5000) || _hook.IsNull) throw new InvalidOperationException("Could not install the keyboard hook.");
    }

    private void Run(ManualResetEventSlim ready)
    {
        s_current = this;
        _threadId = PInvoke.GetCurrentThreadId();
        _hook = PInvoke.SetWindowsHookEx(WINDOWS_HOOK_ID.WH_KEYBOARD_LL, &HookProc, HINSTANCE.Null, 0);
        ready.Set();
        if (_hook.IsNull) return;

        MSG msg;
        while (PInvoke.GetMessage(&msg, HWND.Null, 0, 0) > 0) { /* the hook is serviced by this loop */ }
        PInvoke.UnhookWindowsHookEx(_hook);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static LRESULT HookProc(int code, WPARAM wParam, LPARAM lParam)
    {
        try
        {
            if (code >= 0 && s_current is { } self) self.OnKey((KBDLLHOOKSTRUCT*)lParam.Value, (uint)wParam.Value);
        }
        catch (Exception e)
        {   // an exception must never cross into native code; log it so a stuck hotkey is diagnosable
            try { Log.Info("hook: " + e); } catch (Exception) { }
        }
        return PInvoke.CallNextHookEx(HHOOK.Null, code, wParam, lParam);
    }

    private void OnKey(KBDLLHOOKSTRUCT* k, uint message)
    {
        bool injectedByUs = ((uint)k->flags & 0x10) != 0 && k->dwExtraInfo == Marker; // LLKHF_INJECTED
        if (injectedByUs) return;

        int vk = (int)k->vkCode;
        bool down = message is 0x100 or 0x104; // WM_KEYDOWN, WM_SYSKEYDOWN

        HotkeyAction action; bool usesWin;
        lock (_gate)
        {
            action = Recording ? HotkeyAction.None : _machine.OnKey(vk, down);
            usesWin = _machine.Chord.UsesWin;
        }
        RawKey?.Invoke(vk, down);

        if (usesWin && !Recording)
        {
            if (action is HotkeyAction.Start or HotkeyAction.StartHandsFree || action == HotkeyAction.Stop && down) _winUsed = true; // a Stop on a key press is the hands-free stop
            // Releasing Win after using it in a chord would open the Start menu. A throwaway key press
            // while Win is still held makes Windows treat the Win press as part of a combination.
            if (Chord.Normalize(vk) == Chord.VkWin && !down && _winUsed) { _winUsed = false; SuppressStartMenu(); }
        }
        if (action != HotkeyAction.None) Action?.Invoke(action);
    }

    private static void SuppressStartMenu()
    {
        INPUT* inputs = stackalloc INPUT[2];
        Paster.Key(&inputs[0], 0xE8 /* unassigned virtual key */, false);
        Paster.Key(&inputs[1], 0xE8, true);
        PInvoke.SendInput(2, inputs, sizeof(INPUT));
    }

    public void Dispose()
    {
        if (_thread is { IsAlive: true }) PInvoke.PostThreadMessage(_threadId, 0x12 /* WM_QUIT */, 0, 0);
        _thread?.Join(1000);
        s_current = null;
    }
}
