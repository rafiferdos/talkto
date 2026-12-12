using System.Text.Json;
using System.Text.Json.Serialization;

namespace Talkto.Core.Settings;

public sealed class AiCleanupSettings
{
    public const string DefaultPrompt =
        "Fix punctuation, capitalization and obvious speech-recognition mistakes in the user's dictated text. " +
        "Do not add, remove or rephrase content. Reply with only the corrected text.";

    public bool Enabled { get; set; }
    public string BaseUrl { get; set; } = "";
    public string Model { get; set; } = "";
    /// <summary>API key encrypted for the current Windows user (DPAPI), base64. Never plaintext.</summary>
    public string ApiKeyProtected { get; set; } = "";
    public string Prompt { get; set; } = DefaultPrompt;
}

public sealed class AppSettings
{
    public string Hotkey { get; set; } = "Ctrl+Win";
    /// <summary>An engine model id (older files hold "small" or "medium"; <see cref="Talkto.Core.Engine.EngineModels.FromChoice"/> reads both).</summary>
    public string Model { get; set; } = "kitten-asr-small-enhanced";
    /// <summary>ISO code such as "en", or "auto" to let the model detect the language (only some models can).</summary>
    public string Language { get; set; } = "en";
    public string? MicDeviceId { get; set; }
    public string? ExportFolder { get; set; }
    public bool StartWithWindows { get; set; }
    /// <summary>"system", "light" or "dark".</summary>
    public string Theme { get; set; } = "system";
    /// <summary>Notes shown as a single column list instead of the grid.</summary>
    public bool NotesListView { get; set; }
    /// <summary>Press the hotkey twice quickly to record until the next press.</summary>
    public bool HandsFree { get; set; } = true;
    /// <summary>Where the user dragged the capsule: its bottom-centre point, in screen pixels. Null = bottom centre of the active monitor.</summary>
    public int? PillAnchorX { get; set; }
    public int? PillAnchorY { get; set; }
    public AiCleanupSettings AiCleanup { get; set; } = new();
}

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(AppSettings))]
internal sealed partial class SettingsJson : JsonSerializerContext;

public static class SettingsStore
{
    public static AppSettings Load(string path)
    {
        if (!File.Exists(path)) return new AppSettings();
        try
        {
            return JsonSerializer.Deserialize(File.ReadAllText(path), SettingsJson.Default.AppSettings) ?? new AppSettings();
        }
        catch (JsonException)
        {
            // Keep the unreadable file for the user instead of silently overwriting it on the next save.
            try { File.Copy(path, path + ".bad", overwrite: true); } catch (IOException) { }
            return new AppSettings();
        }
    }

    public static void Save(string path, AppSettings settings)
    {
        if (Path.GetDirectoryName(Path.GetFullPath(path)) is { } dir) Directory.CreateDirectory(dir);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(settings, SettingsJson.Default.AppSettings));
        File.Move(tmp, path, overwrite: true);
    }
}
