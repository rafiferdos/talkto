using System.Globalization;
using System.Text;
using Talkto.Core.Notes;

namespace Talkto.Core.Export;

/// <summary>Writes one note as an Obsidian-friendly Markdown file (checklists become task lists).</summary>
public static class NoteMarkdown
{
    public static string Render(Note n)
    {
        var local = n.UpdatedUtc.ToLocalTime();
        var tags = new List<string> { "talkto" };
        foreach (var t in n.Labels.Concat(n.Tone is { } tone ? [tone] : []))
        {
            var clean = t.Replace(':', '-').Replace(' ', '-');
            if (!tags.Contains(clean, StringComparer.OrdinalIgnoreCase)) tags.Add(clean);
        }

        var md = new StringBuilder()
            .Append("---\n")
            .Append("created: ").Append(n.CreatedUtc.ToLocalTime().ToString("yyyy-MM-ddTHH:mm:sszzz", CultureInfo.InvariantCulture)).Append('\n')
            .Append("updated: ").Append(local.ToString("yyyy-MM-ddTHH:mm:sszzz", CultureInfo.InvariantCulture)).Append('\n')
            .Append("tags: [").Append(string.Join(", ", tags)).Append("]\n")
            .Append("---\n\n");
        if (n.Title.Trim().Length > 0) md.Append("# ").Append(n.Title.Trim()).Append("\n\n");
        if (n.Kind == NoteKind.List)
        {
            foreach (var i in n.Items.Where(i => i.Text.Trim().Length > 0)) md.Append(i.Checked ? "- [x] " : "- [ ] ").Append(i.Text.Trim()).Append('\n');
        }
        else md.Append(n.Body.Trim()).Append('\n');
        return md.ToString();
    }

    /// <summary>Saves the note into a folder and returns the path. Never overwrites an existing file.</summary>
    public static string Export(Note n, string folder)
    {
        Directory.CreateDirectory(folder);
        var lead = n.Title.Trim().Length > 0 ? n.Title : n.Kind == NoteKind.List ? string.Join(' ', n.Items.Select(i => i.Text)) : n.Body;
        var baseName = $"{n.UpdatedUtc.ToLocalTime().ToString("yyyy-MM-dd HHmm", CultureInfo.InvariantCulture)} - {MarkdownExporter.Slug(lead, "note")}";
        var bytes = new UTF8Encoding(false).GetBytes(Render(n));
        for (int k = 1; ; k++)
        {
            var path = Path.Combine(folder, baseName + (k == 1 ? "" : $" ({k})") + ".md");
            try
            {
                using var fs = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
                fs.Write(bytes);
                return path;
            }
            catch (IOException) when (File.Exists(path)) { }
        }
    }
}
