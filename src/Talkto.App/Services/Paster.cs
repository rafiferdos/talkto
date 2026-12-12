using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.System.Memory;
using Windows.Win32.UI.Input.KeyboardAndMouse;

namespace Talkto.App.Services;

/// <summary>
/// Pastes text into whatever app has focus: clipboard snapshot, set text, Ctrl+V, restore the original clipboard.
/// </summary>
internal sealed class Paster(HWND owner)
{
    private const uint CF_UNICODETEXT = 13;
    private const int MaxSnapshotBytes = 256 * 1024 * 1024;
    private const int RestoreDelayMs = 350; // Chrome and Electron read the clipboard asynchronously after Ctrl+V

    private sealed record Item(uint Format, byte[] Data);

    private readonly uint _fmtExclude = PInvoke.RegisterClipboardFormat("ExcludeClipboardContentFromMonitorProcessing");
    private readonly uint _fmtHistory = PInvoke.RegisterClipboardFormat("CanIncludeInClipboardHistory");
    private readonly uint _fmtCloud = PInvoke.RegisterClipboardFormat("CanUploadToCloudClipboard");

    public async Task PasteAsync(string text, Action? onSent = null, CancellationToken ct = default)
    {
        if (text.Length == 0) return;
        await WaitModifiersReleasedAsync(ct).ConfigureAwait(false);

        var saved = Snapshot();
        SetText(text);
        var seq = PInvoke.GetClipboardSequenceNumber();
        SendCtrlV();
        onSent?.Invoke();
        await Task.Delay(RestoreDelayMs, ct).ConfigureAwait(false);

        // If something else changed the clipboard meanwhile (the user copied), don't clobber their newer copy.
        if (PInvoke.GetClipboardSequenceNumber() == seq) Restore(saved);
        else Log.Info("paste: clipboard changed meanwhile, not restoring");
    }

    /// <summary>Win+Ctrl still physically down would turn our Ctrl+V into Win+Ctrl+V; wait for the user to let go.</summary>
    private static async Task WaitModifiersReleasedAsync(CancellationToken ct)
    {
        for (int i = 0; i < 100; i++)
        {
            if (!Down(0x11) && !Down(0x10) && !Down(0x12) && !Down(0x5B) && !Down(0x5C)) return;
            await Task.Delay(20, ct).ConfigureAwait(false);
        }
        Log.Info("paste: modifiers still held after 2 s, pasting anyway");
    }

    private static bool Down(int vk) => (PInvoke.GetAsyncKeyState(vk) & 0x8000) != 0;

    private bool OpenClipboardRetry()
    {
        for (int i = 0; i < 40; i++)
        {
            if (PInvoke.OpenClipboard(owner)) return true;
            Thread.Sleep(25); // another app holds it for a moment
        }
        return false;
    }

    private unsafe List<Item> Snapshot()
    {
        var items = new List<Item>();
        if (!OpenClipboardRetry()) { Log.Info("paste: could not open clipboard to snapshot"); return items; }
        try
        {
            long total = 0;
            for (uint f = PInvoke.EnumClipboardFormats(0); f != 0; f = PInvoke.EnumClipboardFormats(f))
            {
                if (IsGdiHandleFormat(f)) continue; // bitmaps etc. are not memory blocks; CF_DIB covers images
                var h = PInvoke.GetClipboardData(f);
                if (h.IsNull) continue;
                var g = new HGLOBAL((void*)h.Value);
                nuint size = PInvoke.GlobalSize(g);
                if (size == 0 || total + (long)size > MaxSnapshotBytes) continue;
                var p = PInvoke.GlobalLock(g);
                if (p == null) continue;
                try { items.Add(new Item(f, new ReadOnlySpan<byte>(p, (int)size).ToArray())); total += (long)size; }
                finally { PInvoke.GlobalUnlock(g); }
            }
        }
        finally { PInvoke.CloseClipboard(); }
        return items;
    }

    private static bool IsGdiHandleFormat(uint f) =>
        f is 2 or 3 or 9 or 14 or 0x80 || f is >= 0x81 and <= 0x8E || f is >= 0x300 and <= 0x3FF;

    private void SetText(string text)
    {
        if (!OpenClipboardRetry()) throw new IOException("Could not open the clipboard.");
        try
        {
            PInvoke.EmptyClipboard();
            var bytes = new byte[(text.Length + 1) * 2];
            System.Text.Encoding.Unicode.GetBytes(text, bytes);
            Put(CF_UNICODETEXT, bytes);
            ExcludeFromHistory();
        }
        finally { PInvoke.CloseClipboard(); }
    }

    private void ExcludeFromHistory()
    {
        // Keep dictations (and our clipboard restore) out of Win+V history and cloud clipboard.
        Put(_fmtExclude, BitConverter.GetBytes(1));
        Put(_fmtHistory, BitConverter.GetBytes(0));
        Put(_fmtCloud, BitConverter.GetBytes(0));
    }

    private void Restore(List<Item> saved)
    {
        if (!OpenClipboardRetry()) { Log.Info("paste: could not open clipboard to restore"); return; }
        try
        {
            PInvoke.EmptyClipboard();
            foreach (var it in saved) Put(it.Format, it.Data);
            if (saved.Count > 0) ExcludeFromHistory();
        }
        finally { PInvoke.CloseClipboard(); }
    }

    /// <summary>The clipboard takes ownership of the memory block on success.</summary>
    private static unsafe void Put(uint format, byte[] data)
    {
        var g = PInvoke.GlobalAlloc(GLOBAL_ALLOC_FLAGS.GMEM_MOVEABLE, (nuint)data.Length);
        if (g.IsNull) return;
        var p = PInvoke.GlobalLock(g);
        if (p == null) { PInvoke.GlobalFree(g); return; }
        data.CopyTo(new Span<byte>(p, data.Length));
        PInvoke.GlobalUnlock(g);
        if (PInvoke.SetClipboardData(format, new HANDLE(g.Value)).IsNull) PInvoke.GlobalFree(g);
    }

    private static unsafe void SendCtrlV()
    {
        INPUT* inputs = stackalloc INPUT[4];
        Key(&inputs[0], 0x11, false); Key(&inputs[1], 0x56, false);
        Key(&inputs[2], 0x56, true); Key(&inputs[3], 0x11, true);
        PInvoke.SendInput(4, inputs, sizeof(INPUT));
    }

    private static unsafe void Key(INPUT* i, ushort vk, bool up)
    {
        *i = default;
        i->type = INPUT_TYPE.INPUT_KEYBOARD;
        i->Anonymous.ki.wVk = (VIRTUAL_KEY)vk;
        i->Anonymous.ki.dwFlags = up ? KEYBD_EVENT_FLAGS.KEYEVENTF_KEYUP : 0;
        i->Anonymous.ki.dwExtraInfo = HotkeyHook.Marker; // so our keyboard hook ignores these
    }
}
