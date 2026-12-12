using System.Globalization;
using System.Text;
using Talkto.Core.Storage;

namespace Talkto.Core.Export;

/// <summary>Writes one dictation as an Obsidian-friendly Markdown note.</summary>
public static class MarkdownExporter
{
    public static string Export(DictationRecord r, string folder)
    {
        Directory.CreateDirectory(folder);
        var local = r.CreatedUtc.ToLocalTime();
        var baseName = $"{local.ToString("yyyy-MM-dd HHmm", CultureInfo.InvariantCulture)} - {Slug(r.Text)}";

        var tags = new List<string> { "talkto" };
        foreach (var t in r.Tags)
        {
            var clean = t.Replace(':', '-').Replace(' ', '-');
            if (!tags.Contains(clean)) tags.Add(clean);
        }

        var md = new StringBuilder()
            .Append("---\n")
            .Append("created: ").Append(local.ToString("yyyy-MM-ddTHH:mm:sszzz", CultureInfo.InvariantCulture)).Append('\n')
            .Append("duration: ").Append((r.DurationMs / 1000.0).ToString("0.###", CultureInfo.InvariantCulture)).Append('\n')
            .Append("model: ").Append(r.Model).Append('\n')
            .Append("tags: [").Append(string.Join(", ", tags)).Append("]\n")
            .Append("---\n\n")
            .Append(r.Text.Trim()).Append('\n')
            .ToString();

        // CreateNew is atomic, so two exports can never overwrite each other.
        for (int n = 1; ; n++)
        {
            var path = Path.Combine(folder, baseName + (n == 1 ? "" : $" ({n})") + ".md");
            try
            {
                using var fs = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
                fs.Write(new UTF8Encoding(false).GetBytes(md));
                return path;
            }
            catch (IOException) when (File.Exists(path)) { }
        }
    }

    internal static string Slug(string text, string fallback = "dictation")
    {
        var invalid = new HashSet<char>(Path.GetInvalidFileNameChars()) { '<', '>', ':', '"', '/', '\\', '|', '?', '*' };
        var words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Take(7)
            .Select(w => new string(w.Where(c => !invalid.Contains(c) && !char.IsControl(c)).ToArray()))
            .Where(w => w.Length > 0);
        var s = string.Join(' ', words);
        if (s.Length > 60) s = s[..60];
        s = s.TrimEnd(' ', '.');
        return s.Length == 0 ? fallback : s;
    }
}
