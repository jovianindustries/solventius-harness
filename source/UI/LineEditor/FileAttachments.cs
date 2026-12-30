using System.Text;
using System.Text.RegularExpressions;

using SolventiusHarness.Documents;

namespace SolventiusHarness.UI.LineEditor;

public sealed class FileAttachments
{
    public const int MaxBytes = 256 * 1024;
    public const int PreviewLines = 12;

    private static readonly Regex PathToken = new("\"([^\"]+)\"|'((?:''|[^'])+)'|((?:\\\\ |\\S)+)");
    private static readonly Regex FenceLine = new(@"^(`{3,}|~{3,})\s*[^\s`]*\s*$");
    private static readonly HashSet<string> DocumentExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".docx", ".xlsx", ".odt", ".ods", ".odp", ".pdf"
    };

    private readonly Dictionary<string, (string Name, string Block)> _files = [];

    public int Count => _files.Count;

    public Func<string, bool>? IsBlocked { get; set; }

    public (string? Token, string? Error) Add(string path)
    {
        var (text, error) = ReadIfAllowed(path);
        if (text is null)
        {
            return (null, error);
        }
        return (Register(path, text), null);
    }

    public (string? Text, string? Error) ReadIfAllowed(string path)
    {
        if (IsBlocked?.Invoke(path) == true)
        {
            return (null, $"{Path.GetFileName(path)} is blocked by .solv/.ignore and was not attached");
        }
        return Read(path);
    }

    public string Register(string path, string text)
    {
        var name = Path.GetFileName(path);
        var lines = text.Split('\n').Length;
        var token = $"[{name} · {lines} {(lines == 1 ? "line" : "lines")}]";
        var block = Block(name, text);
        for (int n = 2; _files.TryGetValue(token, out var existing) && existing.Block != block; n++)
        {
            token = $"[{name} · {lines} {(lines == 1 ? "line" : "lines")} #{n}]";
        }
        _files[token] = (name, block);
        return token;
    }

    public void Prune(IEnumerable<string> activeTexts)
    {
        if (_files.Count == 0)
        {
            return;
        }
        var texts = activeTexts.Where(t => !string.IsNullOrEmpty(t)).ToList();
        var unused = _files.Keys.Where(key => !texts.Any(t => t.Contains(key, StringComparison.Ordinal))).ToList();
        foreach (var key in unused)
        {
            _files.Remove(key);
        }
    }

    public string Expand(string text)
    {
        var used = _files.Where(f => text.Contains(f.Key)).ToList();
        if (used.Count == 0)
        {
            return text;
        }

        var rest = used.Aggregate(text, (t, f) => t.Replace(f.Key, ""));
        var message = string.IsNullOrWhiteSpace(rest) ? "" : used.Aggregate(text, (t, f) => t.Replace(f.Key, f.Value.Name)).Trim();
        return string.Join("\n\n", new[] { message }.Where(m => m.Length > 0).Concat(used.Select(f => f.Value.Block)));
    }

    public static (string? Text, string? Error) Read(string path)
    {
        try
        {
            if (!DocumentExtensions.Contains(Path.GetExtension(path)) && File.Exists(path) && new FileInfo(path).Length > MaxBytes * 4L)
            {
                return (null, $"{Path.GetFileName(path)} is larger than {MaxBytes / 1024} KB");
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
        var (text, error) = DocumentReaders.Read(path);
        if (text is not null && Encoding.UTF8.GetByteCount(text) > MaxBytes)
        {
            return (null, $"{Path.GetFileName(path)} is larger than {MaxBytes / 1024} KB");
        }
        return (text, error);
    }

    public static string Block(string name, string text)
    {
        var fence = "```";
        while (text.Contains(fence))
        {
            fence += "`";
        }
        var extension = Path.GetExtension(name).TrimStart('.').ToLowerInvariant();
        return $"{name}:\n{fence}{(extension.Length > 0 ? extension : "text")}\n{text}\n{fence}";
    }

    public static IReadOnlyList<string>? PathsIn(string pasted)
    {
        var text = pasted.Trim();
        if (text.StartsWith("& "))
        {
            text = text[2..].TrimStart();
        }
        if (text.Length == 0)
        {
            return null;
        }

        var paths = new List<string>();
        foreach (Match m in PathToken.Matches(text))
        {
            string path;
            if (m.Groups[1].Success)
            {
                path = m.Groups[1].Value;
            }
            else if (m.Groups[2].Success)
            {
                path = m.Groups[2].Value.Replace("''", "'");
            }
            else
            {
                path = m.Groups[3].Value.Replace("\\ ", " ");
            }
            if (path.StartsWith("file://", StringComparison.OrdinalIgnoreCase) && Uri.TryCreate(path, UriKind.Absolute, out var uri))
            {
                path = uri.LocalPath;
            }
            if (!Path.IsPathFullyQualified(path) || !File.Exists(path) || ClipboardImage.IsImagePath(path))
            {
                return null;
            }
            paths.Add(path);
        }
        return paths.Count > 0 ? paths : null;
    }

    public static string Shorten(string message)
    {
        var lines = message.Split('\n');
        var output = new List<string>(lines.Length);
        for (int i = 0; i < lines.Length; i++)
        {
            var open = FenceLine.Match(lines[i]);
            var close = open.Success ? Array.FindIndex(lines, i + 1, l => IsClosing(l, open.Groups[1].Value)) : -1;
            if (close < 0)
            {
                output.Add(lines[i]);
                continue;
            }

            var hidden = close - i - 1 - PreviewLines;
            output.Add(lines[i]);
            output.AddRange(lines[(i + 1)..(hidden > 0 ? i + 1 + PreviewLines : close)]);
            if (hidden > 0)
            {
                output.Add($"… {hidden} more {(hidden == 1 ? "line" : "lines")}");
            }
            output.Add(lines[close]);
            i = close;
        }
        return string.Join("\n", output);
    }

    private static bool IsClosing(string line, string fence)
    {
        var trimmed = line.Trim();
        return trimmed.StartsWith(fence) && trimmed.All(c => c == fence[0]);
    }
}
