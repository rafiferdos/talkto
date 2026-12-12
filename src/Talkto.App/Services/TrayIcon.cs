using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.Shell;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Talkto.App.Services;

/// <summary>
/// Notification-area icon on a message-only window (created on the UI thread, so its messages arrive through
/// WinUI's own message loop). Left click opens the app; right click shows a native menu.
/// </summary>
internal sealed unsafe class TrayIcon : IDisposable
{
    private const uint WmTray = 0x8000 + 1; // WM_APP + 1
    private const uint IdOpen = 1, IdSettings = 2, IdPause = 3, IdQuit = 4;
    private static TrayIcon? s_current;

    private HWND _hwnd;
    private HICON _icon;
    private readonly uint _taskbarCreated;
    private bool _paused;

    /// <summary>Owner window for clipboard operations; lives as long as the app.</summary>
    public HWND Handle => _hwnd;

    public event Action? OpenRequested, SettingsRequested, QuitRequested;
    public event Action<bool>? PauseToggled;

    public TrayIcon()
    {
        s_current = this;
        _taskbarCreated = PInvoke.RegisterWindowMessage("TaskbarCreated");

        var hInst = new HINSTANCE(PInvoke.GetModuleHandle((PCWSTR)null).Value);
        fixed (char* cls = "talkto.tray")
        {
            var wc = new WNDCLASSEXW { cbSize = (uint)sizeof(WNDCLASSEXW), lpfnWndProc = &WndProc, hInstance = hInst, lpszClassName = cls };
            PInvoke.RegisterClassEx(in wc);
            _hwnd = PInvoke.CreateWindowEx(0, "talkto.tray", "talkto", 0, 0, 0, 0, 0, new HWND((void*)-3 /* HWND_MESSAGE */), HMENU.Null, hInst, null);
        }

        var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico");
        int sz = PInvoke.GetSystemMetrics(SYSTEM_METRICS_INDEX.SM_CXSMICON);
        fixed (char* p = iconPath)
            _icon = new HICON(PInvoke.LoadImage(HINSTANCE.Null, p, GDI_IMAGE_TYPE.IMAGE_ICON, sz, sz, IMAGE_FLAGS.LR_LOADFROMFILE).Value);
        AddIcon();
    }

    private void AddIcon() => Notify(NOTIFY_ICON_MESSAGE.NIM_ADD);

    public void SetPaused(bool paused)
    {
        _paused = paused;
        Notify(NOTIFY_ICON_MESSAGE.NIM_MODIFY);
    }

    private void Notify(NOTIFY_ICON_MESSAGE op)
    {
        NOTIFYICONDATAW nid = default;
        nid.cbSize = (uint)sizeof(NOTIFYICONDATAW);
        nid.hWnd = _hwnd;
        nid.uID = 1;
        nid.uFlags = NOTIFY_ICON_DATA_FLAGS.NIF_MESSAGE | NOTIFY_ICON_DATA_FLAGS.NIF_ICON | NOTIFY_ICON_DATA_FLAGS.NIF_TIP;
        nid.uCallbackMessage = WmTray;
        nid.hIcon = _icon;
        var tip = _paused ? "talkto (paused)" : "talkto";
        var span = nid.szTip.AsSpan();
        tip.AsSpan().CopyTo(span);
        PInvoke.Shell_NotifyIcon(op, in nid);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static LRESULT WndProc(HWND hwnd, uint msg, WPARAM wParam, LPARAM lParam)
    {
        try
        {
            if (s_current is { } t)
            {
                if (msg == WmTray)
                {
                    var mouse = (uint)lParam.Value;
                    if (mouse == 0x202) t.OpenRequested?.Invoke();          // WM_LBUTTONUP
                    else if (mouse == 0x205) t.ShowMenu();                  // WM_RBUTTONUP
                }
                else if (msg == t._taskbarCreated) t.AddIcon();             // explorer restarted
            }
        }
        catch (Exception e) { Log.Info("tray: " + e.Message); }
        return PInvoke.DefWindowProc(hwnd, msg, wParam, lParam);
    }

    private void ShowMenu()
    {
        var menu = PInvoke.CreatePopupMenu();
        Add(menu, MENU_ITEM_FLAGS.MF_STRING, IdOpen, "Open talkto");
        Add(menu, MENU_ITEM_FLAGS.MF_STRING, IdSettings, "Settings");
        Add(menu, MENU_ITEM_FLAGS.MF_STRING | (_paused ? MENU_ITEM_FLAGS.MF_CHECKED : 0), IdPause, "Pause dictation");
        Add(menu, MENU_ITEM_FLAGS.MF_SEPARATOR, 0, "");
        Add(menu, MENU_ITEM_FLAGS.MF_STRING, IdQuit, "Quit");

        PInvoke.GetCursorPos(out var pt);
        PInvoke.SetForegroundWindow(_hwnd); // required, or the menu does not close when clicking elsewhere
        var cmd = (uint)PInvoke.TrackPopupMenuEx(menu, 0x122u /* TPM_RETURNCMD | TPM_RIGHTBUTTON | TPM_BOTTOMALIGN */, pt.X, pt.Y, _hwnd, null).Value;
        PInvoke.PostMessage(_hwnd, 0 /* WM_NULL */, 0, 0);
        PInvoke.DestroyMenu(menu);

        switch (cmd)
        {
            case IdOpen: OpenRequested?.Invoke(); break;
            case IdSettings: SettingsRequested?.Invoke(); break;
            case IdPause: _paused = !_paused; SetPaused(_paused); PauseToggled?.Invoke(_paused); break;
            case IdQuit: QuitRequested?.Invoke(); break;
        }
    }

    private static void Add(HMENU menu, MENU_ITEM_FLAGS flags, uint id, string text)
    {
        fixed (char* p = text) PInvoke.AppendMenu(menu, flags, id, p);
    }

    public void Dispose()
    {
        if (_hwnd.IsNull) return;
        NOTIFYICONDATAW nid = default;
        nid.cbSize = (uint)sizeof(NOTIFYICONDATAW); nid.hWnd = _hwnd; nid.uID = 1;
        PInvoke.Shell_NotifyIcon(NOTIFY_ICON_MESSAGE.NIM_DELETE, in nid);
        PInvoke.DestroyWindow(_hwnd); _hwnd = HWND.Null;
        if (!_icon.IsNull) PInvoke.DestroyIcon(_icon);
        s_current = null;
    }
}
