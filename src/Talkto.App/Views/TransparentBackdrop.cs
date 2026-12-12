using System.Runtime.InteropServices;
using Microsoft.UI.Composition;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace Talkto.App.Views;

/// <summary>
/// A fully transparent window background, so a window can have any shape (the pill is a capsule floating in an
/// invisible canvas). A WinUI 3 window is opaque unless its SystemBackdrop is a composition brush that is itself transparent.
/// </summary>
internal sealed partial class TransparentBackdrop : SystemBackdrop
{
    private static Windows.UI.Composition.Compositor? s_compositor;

    protected override void OnTargetConnected(ICompositionSupportsSystemBackdrop target, XamlRoot xamlRoot)
    {
        base.OnTargetConnected(target, xamlRoot);
        s_compositor ??= CreateCompositor();
        target.SystemBackdrop = s_compositor.CreateColorBrush(Windows.UI.Color.FromArgb(0, 0, 0, 0));
    }

    protected override void OnTargetDisconnected(ICompositionSupportsSystemBackdrop target)
    {
        target.SystemBackdrop?.Dispose();
        target.SystemBackdrop = null;
        base.OnTargetDisconnected(target);
    }

    // Windows.UI.Composition needs a Windows.System.DispatcherQueue on the thread, which a WinUI 3 app does not have by default.
    private static Windows.UI.Composition.Compositor CreateCompositor()
    {
        var options = new DispatcherQueueOptions { dwSize = Marshal.SizeOf<DispatcherQueueOptions>(), threadType = 2 /* current thread */, apartmentType = 0 };
        _ = CreateDispatcherQueueController(options, out _); // fails harmlessly (access denied) if the thread already has one
        return new Windows.UI.Composition.Compositor();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DispatcherQueueOptions { public int dwSize; public int threadType; public int apartmentType; }

    [DllImport("CoreMessaging.dll")]
    private static extern int CreateDispatcherQueueController(DispatcherQueueOptions options, out nint controller);
}
