using Windows.Storage.Pickers;
using WinRT.Interop;

namespace Talkto.App.Views;

internal static class Pickers
{
    /// <summary>Folder picker for an unpackaged WinUI window; returns the chosen path or null if cancelled.</summary>
    public static async Task<string?> PickFolderAsync(nint hwnd)
    {
        var picker = new FolderPicker();
        picker.FileTypeFilter.Add("*");
        InitializeWithWindow.Initialize(picker, hwnd);
        var folder = await picker.PickSingleFolderAsync();
        return folder?.Path;
    }
}
