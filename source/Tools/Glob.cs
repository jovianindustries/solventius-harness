using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

using SolventiusHarness.Core;

namespace SolventiusHarness.Tools;

public class Glob : ITool
{
    private const int MaxResults = 100;
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan SearchTimeout = TimeSpan.FromSeconds(10);

    public Risk Risk { get; } = Risk.ReadOnly;
    public string Name => GlobDefinition.Function!.Name!;
    public Tool Definition => GlobDefinition;

    private static readonly Tool GlobDefinition = new()
    {
        Type = "function",
        Function = new()
        {
            Name = "glob",
            Description = "Find files by name pattern. Returns paths, newest first. * matches inside one folder, ** matches any number of folders, ? matches one character, {a,b} matches either. Example: **/*.cs. Skips folders the project ignores (.gitignore and similar files; without one: bin, obj, node_modules, ...) and names them; give one as path to search it. To search inside files, use grep.",
            Parameters = JsonNode
        .Parse(
            """
                    {
                    "type": "object",
                    "properties": {
                        "pattern": {"type": "string", "description": "Glob pattern, relative to path"},
                        "path":    {"type": "string", "description": "Folder to search, relative to the workspace root. Default \".\""}
                        },
                    "required": ["pattern"]
                    }
                    """
        )!
        .AsObject(),
        },
    };

    public async Task<string> RunTool(Dictionary<string, JsonElement> args, ToolContext context, CancellationToken ct)
    {
        await Task.Yield();
        var toolArgs = new ToolArgs(args);
        var pattern = toolArgs.String("pattern");
        var relPath = toolArgs.OptionalString("path", ".");
        if (toolArgs.Error is { } error)
        {
            return error;
        }

        if (pattern.Length == 0)
        {
            return "error: pattern must not be empty";
        }
        if (relPath.Length == 0)
        {
            relPath = ".";
        }

        if (context.ResolveInWorkspace(relPath) is not { } path)
        {
            return context.LastPathBlocked ? ToolContext.BlockedError : $"{ToolContext.OutsideWorkspaceError} Use \".\" for the whole workspace.";
        }
        if (File.Exists(path))
        {
            return $"error: path {relPath} is a file. Give a folder.";
        }
        if (!Directory.Exists(path))
        {
            return $"error: path {relPath} does not exist";
        }

        pattern = pattern.Replace('\\', '/');
        if (pattern.StartsWith("./"))
        {
            pattern = pattern[2..];
        }
        if (ToRegex(pattern) is not { } expression)
        {
            return "error: pattern has unbalanced { }";
        }

        var options = RegexOptions.CultureInvariant;
        if (ToolContext.PathComparison == StringComparison.OrdinalIgnoreCase)
        {
            options |= RegexOptions.IgnoreCase;
        }
        var regex = new Regex(expression, options, RegexTimeout);

        string start = path;
        if (LiteralFolder(pattern) is { } folder && context.IsInsideWorkspace(Path.Combine(relPath, folder)) && Directory.Exists(Path.Combine(path, folder)))
        {
            start = Path.Combine(path, folder);
        }

        var found = new List<(string Path, DateTime Written)>();
        var skippedFolders = new List<string>();
        bool timedOut = false;
        var clock = Stopwatch.StartNew();
        foreach (var file in Grep.EnumerateFiles(start, context, skippedFolders))
        {
            ct.ThrowIfCancellationRequested();
            if (clock.Elapsed > SearchTimeout)
            {
                timedOut = true;
                break;
            }

            var rel = Path.GetRelativePath(path, file).Replace('\\', '/');
            try
            {
                if (regex.IsMatch(rel))
                {
                    found.Add((Path.GetRelativePath(context.SessionData.WorkspaceRoot!, file).Replace('\\', '/'), File.GetLastWriteTimeUtc(file)));
                }
            }
            catch (RegexMatchTimeoutException)
            {
                return "error: pattern took too long to match. Use a simpler pattern.";
            }
        }

        int max = context.SmallContext ? MaxResults / 2 : MaxResults;
        var lines = found
            .OrderByDescending(f => f.Written)
            .ThenBy(f => f.Path, StringComparer.Ordinal)
            .Take(max)
            .Select(f => f.Path)
            .ToList();

        var result = lines.Count == 0 ? "no matches" : string.Join("\n", lines);
        if (found.Count > lines.Count)
        {
            result += $"\n… {lines.Count} of {found.Count} files shown. Narrow the pattern or the path.";
        }
        if (timedOut)
        {
            result += $"\n… search stopped after {SearchTimeout.TotalSeconds:0} s. Narrow the path.";
        }
        if (Grep.SkippedNote(skippedFolders) is { } skippedNote)
        {
            result += $"\n{skippedNote}";
        }
        return result;
    }

    private static string? LiteralFolder(string pattern)
    {
        int lastSlash = pattern.LastIndexOf('/');
        if (lastSlash <= 0)
        {
            return null;
        }
        var parts = new List<string>();
        foreach (string part in pattern[..lastSlash].Split('/'))
        {
            if (part.Length == 0 || part is "." or ".." || Filters.AlwaysIgnored.Contains(part) || part.IndexOfAny(['*', '?', '[', '{']) >= 0)
            {
                break;
            }
            parts.Add(part);
        }
        return parts.Count > 0 ? string.Join('/', parts) : null;
    }

    private static string? ToRegex(string pattern)
    {
        var regex = new StringBuilder("^");
        int depth = 0;
        for (int i = 0; i < pattern.Length; i++)
        {
            char c = pattern[i];
            switch (c)
            {
                case '*' when i + 1 < pattern.Length && pattern[i + 1] == '*':
                    if (i + 2 < pattern.Length && pattern[i + 2] == '/')
                    {
                        regex.Append("(?:.*/)?");
                        i += 2;
                    }
                    else
                    {
                        regex.Append(".*");
                        i++;
                    }
                    break;
                case '*':
                    regex.Append("[^/]*");
                    break;
                case '?':
                    regex.Append("[^/]");
                    break;
                case '{':
                    depth++;
                    regex.Append("(?:");
                    break;
                case '}':
                    if (depth == 0)
                    {
                        return null;
                    }
                    depth--;
                    regex.Append(')');
                    break;
                case ',' when depth > 0:
                    regex.Append('|');
                    break;
                default:
                    regex.Append(Regex.Escape(c.ToString()));
                    break;
            }
        }
        return depth == 0 ? regex.Append('$').ToString() : null;
    }
}
