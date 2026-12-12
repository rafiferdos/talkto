using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32;

namespace Talkto.App.Services;

internal static class Paths
{
    /// <summary>The data folder. TALKTO_DATA (a full path) replaces it: a test hook so a test run never touches real notes or history.</summary>
    public static readonly string Root = Environment.GetEnvironmentVariable("TALKTO_DATA") is { Length: > 0 } d && Path.IsPathFullyQualified(d)
        ? d : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "talkto");
    public static string Db => Path.Combine(Root, "talkto.db");
    public static string SettingsFile => Path.Combine(Root, "settings.json");
    public static string LogFile => Path.Combine(Root, "logs", "talkto.log");
    public static string AudioDir => Path.Combine(Root, "audio");
    public static string ImagesDir => Path.Combine(Root, "images");

    /// <summary>True if the file lives under the app's own data folder. Stored paths are only ever deleted when this holds.</summary>
    public static bool IsInsideData(string path)
    {
        try { return Path.GetFullPath(path).StartsWith(Path.GetFullPath(Root) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase); }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { return false; }
    }

    /// <summary>Folder holding multimodal.exe: installed copy first, then the repo build for development.</summary>
    public static string? EngineBin()
    {
        // Release builds only ever run the engine shipped next to the exe: never search parent folders or the
        // environment, or a planted multimodal.exe could be executed.
        var installed = Path.Combine(AppContext.BaseDirectory, "engine", "bin", "Release");
        if (File.Exists(Path.Combine(installed, "multimodal.exe"))) return installed;

#if DEBUG
        var env = Environment.GetEnvironmentVariable("TALKTO_ENGINE_DIR");
        if (!string.IsNullOrEmpty(env) && File.Exists(Path.Combine(env, "multimodal.exe"))) return env;

        // Dev: walk up from the build output to the repo's engine build.
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (int i = 0; i < 9 && dir != null; i++, dir = dir.Parent)
        {
            var dev = Path.Combine(dir.FullName, "engine", "build-engine", "bin", "Release");
            if (File.Exists(Path.Combine(dev, "multimodal.exe"))) return dev;
        }
#endif
        return null;
    }
}

internal static class Log
{
    private static readonly object Gate = new();

    public static void Info(string message)
    {
        var line = $"{DateTime.Now:HH:mm:ss.fff} {message}";
        System.Diagnostics.Debug.WriteLine(line);
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Paths.LogFile)!);
                var fi = new FileInfo(Paths.LogFile);
                if (fi.Exists && fi.Length > 2_000_000) File.Move(Paths.LogFile, Paths.LogFile + ".old", overwrite: true);
                File.AppendAllText(Paths.LogFile, line + Environment.NewLine);
            }
        }
        catch (IOException) { /* logging must never break dictation */ }
        catch (UnauthorizedAccessException) { }
    }
}

/// <summary>DPAPI: the AI-cleanup API key is only readable by this Windows user.</summary>
internal static class SecretStore
{
    public static string Protect(string plain) => plain.Length == 0 ? "" :
        Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(plain), null, DataProtectionScope.CurrentUser));

    public static string Unprotect(string protectedBase64)
    {
        if (protectedBase64.Length == 0) return "";
        try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(protectedBase64), null, DataProtectionScope.CurrentUser)); }
        catch (Exception e) when (e is CryptographicException or FormatException)
        {
            Log.Info("secret: stored API key can't be decrypted (different Windows account?): " + e.Message);
            return "";
        }
    }
}

internal static class StartupRegistration
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    public static void Set(bool enabled)
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true) ?? Registry.CurrentUser.CreateSubKey(RunKey);
        if (enabled && Environment.ProcessPath is { } exe) key.SetValue("talkto", $"\"{exe}\" --autostart");
        else key.DeleteValue("talkto", throwOnMissingValue: false);
    }

    /// <summary>
    /// Older installs registered the app without --autostart. Add it, but only to an entry that already points at THIS exe,
    /// so a dev build or a second copy never rewrites the installed app's login entry.
    /// </summary>
    public static void AddAutostartArgument()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
        if (key?.GetValue("talkto") is string v && Environment.ProcessPath is { } exe && v == $"\"{exe}\"") key.SetValue("talkto", v + " --autostart");
    }

    public static bool IsEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue("talkto") is string;
    }
}
