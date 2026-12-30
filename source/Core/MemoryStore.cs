using System.Text;
using System.Text.RegularExpressions;

namespace SolventiusHarness.Core;

public enum MemoryScope
{
    Global,
    Workspace
}

public sealed record MemoryEntry(string Title, string File);

public static partial class MemoryStore
{
    public const string FolderName = "memory";
    public const string IndexFile = "MEMORY.md";
    public const int MaxTitleChars = 100;
    public const int MaxIndexChars = 4000;
    public const int CharsPerToken = 4;

    private const string IndexHeader = "# Memories";
    private const string SectionStart = "## ";

    [GeneratedRegex(@"^- \[(?<title>[^\]\r\n]+)\]\((?<file>memories-\d+\.md)\)\s*$")]
    private static partial Regex IndexLine();

    [GeneratedRegex(@"^memories-(?<n>\d+)\.md$")]
    private static partial Regex DetailFile();

    public static string Folder(SessionData sessionData, MemoryScope scope)
    {
        return scope == MemoryScope.Global
            ? Path.Combine(sessionData.AppFolder, sessionData.ConfigFolder, FolderName)
            : Path.Combine(sessionData.WorkspaceRoot ?? Directory.GetCurrentDirectory(), sessionData.ConfigFolder, FolderName);
    }

    public static bool IsDetailFile(string name) => DetailFile().IsMatch(name);

    public static bool HasLink(string folder, string? file = null)
    {
        return Tools.ToolContext.IsLink(Path.GetDirectoryName(Path.GetFullPath(folder))!) || Tools.ToolContext.IsLink(folder)
            || (file != null && Tools.ToolContext.IsLink(Path.Combine(folder, file)));
    }

    private static string LinkError(string folder) => $"error: {folder} or a file in it is a link. solv does not follow links in the memory folder.";

    public static List<MemoryEntry> Index(string folder)
    {
        var path = Path.Combine(folder, IndexFile);
        if (HasLink(folder, IndexFile) || !File.Exists(path))
        {
            return [];
        }
        var entries = new List<MemoryEntry>();
        foreach (var line in File.ReadAllLines(path))
        {
            var match = IndexLine().Match(line);
            if (match.Success)
            {
                entries.Add(new MemoryEntry(match.Groups["title"].Value.Trim(), match.Groups["file"].Value));
            }
        }
        return entries;
    }

    public static string IndexText(string folder)
    {
        var lines = Index(folder).Select(e => $"- {e.Title} ({e.File})").ToList();
        var text = string.Join("\n", lines);
        if (text.Length > MaxIndexChars)
        {
            text = text[..MaxIndexChars] + $"\n[index cut at {MaxIndexChars} chars; memory read with file \"{IndexFile}\" shows all of it]";
        }
        return text;
    }

    public static string? TitleError(string title)
    {
        if (title.Length == 0)
        {
            return "error: title is empty. Give the memory a short title.";
        }
        if (title.Length > MaxTitleChars)
        {
            return $"error: title is longer than {MaxTitleChars} characters. Use a short title and put the details in text.";
        }
        if (title.IndexOfAny(['\n', '\r', '[', ']']) >= 0)
        {
            return "error: title must be one line without [ or ].";
        }
        return null;
    }

    public static string Save(string folder, string title, string text, int maxTokens)
    {
        var body = string.Join("\n", text.Trim().Replace("\r\n", "\n").Split('\n').Select(line => line.StartsWith(SectionStart) ? "\\" + line : line));
        var entry = $"{SectionStart}{title}\n{body}\n";
        var maxChars = Math.Max(maxTokens, 50) * CharsPerToken;
        if (entry.Length > maxChars)
        {
            return $"error: the memory is too long ({entry.Length / CharsPerToken} tokens). Keep one memory under {maxTokens} tokens: shorten it or split it into several memories with their own titles.";
        }

        if (HasLink(folder))
        {
            return LinkError(folder);
        }
        Directory.CreateDirectory(folder);
        var index = Index(folder);
        var existing = index.FirstOrDefault(e => e.Title.Equals(title, StringComparison.OrdinalIgnoreCase));
        if (existing != null)
        {
            var path = Path.Combine(folder, existing.File);
            if (HasLink(folder, existing.File))
            {
                return LinkError(folder);
            }
            var sections = Sections(path);
            var at = sections.FindIndex(s => s.Title.Equals(existing.Title, StringComparison.OrdinalIgnoreCase));
            if (at >= 0)
            {
                sections[at] = (title, entry);
            }
            else
            {
                sections.Add((title, entry));
            }
            if (sections.Count == 1 || string.Join("\n", sections.Select(s => s.Text)).Length <= maxChars)
            {
                WriteSections(path, sections);
                index[index.IndexOf(existing)] = existing with { Title = title };
                WriteIndex(folder, index);
                return $"ok: updated memory \"{title}\" in {path}";
            }
            sections.RemoveAll(s => s.Title.Equals(title, StringComparison.OrdinalIgnoreCase));
            WriteSections(path, sections);
            index.Remove(existing);
        }

        var file = PickFile(folder, entry.Length, maxChars);
        if (HasLink(folder, file))
        {
            return LinkError(folder);
        }
        var filePath = Path.Combine(folder, file);
        var all = Sections(filePath);
        all.Add((title, entry));
        WriteSections(filePath, all);
        index.Add(new MemoryEntry(title, file));
        WriteIndex(folder, index);
        return $"ok: saved memory \"{title}\" in {filePath}";
    }

    public static string Read(string folder, string? file, string? title)
    {
        if (string.IsNullOrEmpty(file) && !string.IsNullOrEmpty(title))
        {
            file = Index(folder).FirstOrDefault(e => e.Title.Equals(title, StringComparison.OrdinalIgnoreCase))?.File;
            if (file == null)
            {
                return $"error: no memory titled \"{title}\" in {folder}";
            }
        }
        if (string.IsNullOrEmpty(file))
        {
            return "error: give file (a name from the memory index) or title";
        }
        if (file != IndexFile && !IsDetailFile(file))
        {
            return $"error: {file} is not a memory file. Use a file name from the memory index, like memories-1.md, or {IndexFile}";
        }
        var path = Path.Combine(folder, file);
        if (HasLink(folder, file))
        {
            return LinkError(folder);
        }
        if (!File.Exists(path))
        {
            return $"error: {file} does not exist in {folder}";
        }
        return $"ok: {path}\n{File.ReadAllText(path).Replace("\r\n", "\n").TrimEnd()}";
    }

    public static string Forget(string folder, string title)
    {
        var index = Index(folder);
        var existing = index.FirstOrDefault(e => e.Title.Equals(title, StringComparison.OrdinalIgnoreCase));
        if (existing == null)
        {
            return $"error: no memory titled \"{title}\" in {folder}";
        }
        var path = Path.Combine(folder, existing.File);
        if (HasLink(folder, existing.File))
        {
            return LinkError(folder);
        }
        var sections = Sections(path);
        sections.RemoveAll(s => s.Title.Equals(existing.Title, StringComparison.OrdinalIgnoreCase));
        if (sections.Count == 0)
        {
            File.Delete(path);
        }
        else
        {
            WriteSections(path, sections);
        }
        index.Remove(existing);
        WriteIndex(folder, index);
        return $"ok: forgot memory \"{existing.Title}\"";
    }

    private static string PickFile(string folder, int entryChars, int maxChars)
    {
        var numbers = Directory.GetFiles(folder)
            .Select(f => DetailFile().Match(Path.GetFileName(f)))
            .Where(m => m.Success)
            .Select(m => int.Parse(m.Groups["n"].Value))
            .Order()
            .ToList();
        foreach (var n in numbers)
        {
            var name = $"memories-{n}.md";
            if (new FileInfo(Path.Combine(folder, name)).Length + entryChars + 1 <= maxChars)
            {
                return name;
            }
        }
        return $"memories-{(numbers.Count == 0 ? 1 : numbers[^1] + 1)}.md";
    }

    private static List<(string Title, string Text)> Sections(string path)
    {
        var sections = new List<(string Title, string Text)>();
        if (!File.Exists(path))
        {
            return sections;
        }
        string? title = null;
        var text = new StringBuilder();
        foreach (var line in File.ReadAllText(path).Replace("\r\n", "\n").Split('\n'))
        {
            if (line.StartsWith(SectionStart))
            {
                if (title != null)
                {
                    sections.Add((title, text.ToString().TrimEnd() + "\n"));
                }
                title = line[SectionStart.Length..].Trim();
                text.Clear();
            }
            if (title != null)
            {
                text.Append(line).Append('\n');
            }
        }
        if (title != null)
        {
            sections.Add((title, text.ToString().TrimEnd() + "\n"));
        }
        return sections;
    }

    private static void WriteSections(string path, List<(string Title, string Text)> sections)
    {
        WriteAtomic(path, string.Join("\n", sections.Select(s => s.Text)));
    }

    private static void WriteIndex(string folder, List<MemoryEntry> index)
    {
        var text = new StringBuilder(IndexHeader).Append("\n\n");
        foreach (var e in index)
        {
            text.Append($"- [{e.Title}]({e.File})\n");
        }
        WriteAtomic(Path.Combine(folder, IndexFile), text.ToString());
    }

    private static void WriteAtomic(string path, string text)
    {
        var temp = path + ".tmp";
        if (Tools.ToolContext.IsLink(temp) || Tools.ToolContext.IsLink(path))
        {
            throw new IOException("refusing to write through a symbolic link");
        }
        File.WriteAllText(temp, text, new UTF8Encoding(false));
        File.Move(temp, path, true);
    }
}
