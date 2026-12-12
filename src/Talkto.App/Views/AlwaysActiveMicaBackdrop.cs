using Microsoft.UI.Composition;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace Talkto.App.Views;

/// <summary>
/// Mica that never falls back to the flat "inactive window" colour. The pill is never activated (it must not
/// steal focus from the app being dictated into), so the stock MicaBackdrop would always look inactive.
/// </summary>
internal sealed partial class AlwaysActiveMicaBackdrop : SystemBackdrop
{
    private MicaController? _controller;
    private SystemBackdropConfiguration? _config;

    protected override void OnTargetConnected(ICompositionSupportsSystemBackdrop target, XamlRoot xamlRoot)
    {
        _config = new SystemBackdropConfiguration { IsInputActive = true, Theme = ThemeOf(xamlRoot) };
        _controller = new MicaController { Kind = MicaKind.BaseAlt };
        _controller.AddSystemBackdropTarget(target);
        _controller.SetSystemBackdropConfiguration(_config);
    }

    protected override void OnTargetDisconnected(ICompositionSupportsSystemBackdrop target)
    {
        _controller?.RemoveSystemBackdropTarget(target);
        _controller?.Dispose();
        _controller = null; _config = null;
    }

    protected override void OnDefaultSystemBackdropConfigurationChanged(ICompositionSupportsSystemBackdrop target, XamlRoot xamlRoot)
    {
        if (_config != null) _config.Theme = ThemeOf(xamlRoot);
    }

    private static SystemBackdropTheme ThemeOf(XamlRoot root) =>
        root.Content is FrameworkElement fe ? (SystemBackdropTheme)fe.ActualTheme : SystemBackdropTheme.Default;
}
