using System.Text.RegularExpressions;

using SolventiusHarness.UI.LineEditor;

namespace SolventiusHarness.Core;

public static class FileMentions
{
    private static readonly Regex Mention = new(@"(?<=^|\s)@([^\s@]+)");
    private static readonly char[] TrailingPunctuation = ['.', ',', ';', ':', '!', '?', ')', ']', '"', '\''];

    public static (string Text, List<string> Warnings) Expand(string message, string root, Func<string, string?> resolve, int maxChars)
    {
        var blocks = new List<string>();
        var warnings = new List<string>();
        var attached = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        string text = Mention.Replace(message, match =>
        {
            string raw = match.Groups[1].Value.TrimEnd(TrailingPunctuation);
            string trailing = match.Groups[1].Value[raw.Length..];
            if (raw.Length == 0)
            {
                return match.Value;
            }
            string? full = resolve(raw);
            if (full is null)
            {
                if (File.Exists(Path.Combine(root, raw)))
                {
                    warnings.Add($"@{raw} not attached: it is outside the workspace or a protected file.");
                }
                return match.Value;
            }
            if (!File.Exists(full))
            {
                return match.Value;
            }

            string name = Path.GetRelativePath(root, full).Replace('\\', '/');
            if (!attached.Add(full))
            {
                return name + trailing;
            }
            var (content, error) = FileAttachments.Read(full);
            if (content is null)
            {
                warnings.Add($"@{raw} not attached: {error}");
                attached.Remove(full);
                return match.Value;
            }
            if (content.Length > maxChars)
            {
                content = $"{content[..maxChars]}\n[cut at {maxChars} characters; read_file {name} for the rest]";
            }
            blocks.Add(FileAttachments.Block(name, content));
            return name + trailing;
        });
        return (blocks.Count == 0 ? message : $"{text}\n\n{string.Join("\n\n", blocks)}", warnings);
    }
}
