using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

using SolventiusHarness.Core;

using NestedRules = System.Collections.Generic.List<(string Folder, SolventiusHarness.Core.IgnoreRules Rules)>;

namespace SolventiusHarness.Tools;

public class Grep : ITool
{
    private const int MaxMatches = 80;
    private const int MaxMatchesPerFile = 30;
    private const int MaxCounted = 1000;
    private const int MaxLineLength = 200;
    private const int ContextBeforeMatch = 80;
    private const long MaxFileBytes = 5 * 1024 * 1024;
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(1);
    private const int FilesPerBatch = 256;
    private static readonly TimeSpan SearchTimeout = TimeSpan.FromSeconds(10);

    private static readonly HashSet<string> BinaryExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".ico", ".tga", ".psd", ".tif", ".tiff", ".webp", ".exr", ".hdr", ".dds", ".ktx",
        ".wav", ".mp3", ".ogg", ".flac", ".aif", ".aiff", ".m4a", ".bank",
        ".mp4", ".mov", ".avi", ".webm", ".mkv",
        ".fbx", ".blend", ".mb", ".3ds", ".glb", ".unitypackage",
        ".zip", ".7z", ".rar", ".gz", ".tgz", ".tar", ".bz2", ".xz", ".nupkg", ".jar",
        ".dll", ".exe", ".pdb", ".so", ".dylib", ".lib", ".a", ".class", ".pyc", ".wasm",
        ".ttf", ".otf", ".woff", ".woff2",
        ".pdf", ".docx", ".xlsx", ".pptx", ".odt", ".ods",
        ".db", ".sqlite", ".bin"
    };

    public Risk Risk { get; } = Risk.ReadOnly;
    public string Name => GrepDefinition.Function!.Name!;
    public Tool Definition => GrepDefinition;

    private static readonly Tool GrepDefinition = new()
    {
        Type = "function",
        Function = new()
        {
            Name = "grep",
            Description = "Search file contents line by line. By default the pattern is plain text, matched exactly and case-sensitive; set regex to true for a regular expression. Returns matching lines as path:line: text. Single-line only. Skips binary files, files over 5 MB and folders the project ignores (.gitignore and similar files; without one: bin, obj, node_modules, ...); give an ignored folder as path to search it.",
            Parameters = JsonNode
        .Parse(
            """
                    {
                    "type": "object",
                    "properties": {
                        "pattern":     {"type": "string",  "description": "Text to search for (plain text unless regex is true)"},
                        "path":        {"type": "string",  "description": "File or folder to search, relative to the workspace root. Default \".\""},
                        "regex":       {"type": "boolean", "description": "Treat pattern as a regular expression. Default false"},
                        "ignore_case": {"type": "boolean", "description": "Case-insensitive search. Default false"}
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
        var useRegex = toolArgs.Bool("regex", false);
        var ignoreCase = toolArgs.Bool("ignore_case", false);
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

        Regex? regex = null;
        if (useRegex)
        {
            try
            {
                regex = new Regex(pattern, ignoreCase ? RegexOptions.IgnoreCase : RegexOptions.None, RegexTimeout);
            }
            catch (ArgumentException e)
            {
                return $"error: invalid regex: {e.Message}. Set regex to false to search plain text.";
            }
        }
        var comparison = ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        if (Directory.Exists(path) && Ripgrep.Path is { } rg
            && await SearchWithRipgrepAsync(rg, path, pattern, regex, comparison, context, ct) is { } fast)
        {
            return fast;
        }

        IEnumerable<string> files;
        var skippedFolders = new List<string>();
        if (File.Exists(path))
        {
            files = [path];
        }
        else if (Directory.Exists(path))
        {
            files = EnumerateFiles(path, context, skippedFolders);
        }
        else
        {
            return $"error: path {relPath} does not exist";
        }

        var matches = new List<string>();
        int total = 0;
        int skipped = 0;
        bool timedOut = false;
        var clock = Stopwatch.StartNew();
        int shownLimit = context.SmallContext ? MaxMatches / 2 : MaxMatches;
        var search = new FileSearch(regex, pattern, comparison, clock, ct);

        foreach (var chunk in files.Chunk(FilesPerBatch))
        {
            ct.ThrowIfCancellationRequested();
            if (clock.Elapsed > SearchTimeout)
            {
                timedOut = true;
                break;
            }

            var results = new FileResult[chunk.Length];
            Parallel.For(0, chunk.Length, new ParallelOptions { CancellationToken = ct }, n => results[n] = search.Run(chunk[n]));

            for (int n = 0; n < chunk.Length && !timedOut && total < MaxCounted; n++)
            {
                var found = results[n];
                if (found.RegexTimedOut)
                {
                    return "error: pattern took too long to match. Use a simpler pattern or set regex to false.";
                }
                if (found.Skipped)
                {
                    skipped++;
                    continue;
                }
                if (found.NotStarted)
                {
                    timedOut = true;
                    break;
                }

                var rel = Path.GetRelativePath(context.SessionData.WorkspaceRoot!, chunk[n]).Replace('\\', '/');
                foreach (var (lineNumber, excerpt) in found.Lines)
                {
                    if (matches.Count < shownLimit)
                    {
                        matches.Add($"{rel}:{lineNumber}: {excerpt}");
                    }
                }
                total = Math.Min(MaxCounted, total + found.Count);
                timedOut = found.StoppedEarly;
            }
            if (timedOut || total >= MaxCounted)
            {
                break;
            }
        }

        var notes = new List<string>();
        if (total > matches.Count)
        {
            var count = total >= MaxCounted ? $"{MaxCounted}+" : total.ToString();
            notes.Add($"… {matches.Count} of {count} matches shown (max {MaxMatchesPerFile} per file). Narrow the pattern or the path.");
        }
        if (timedOut)
        {
            notes.Add($"… INCOMPLETE: the search stopped after {SearchTimeout.TotalSeconds:0} s, so files not searched yet may also match{(total == 0 ? " (\"no matches\" covers only the files searched)" : "")}. Narrow the path and search again.");
        }
        if (skipped > 0)
        {
            notes.Add($"(skipped {skipped} binary, unreadable or >5 MB files)");
        }
        if (SkippedNote(skippedFolders) is { } skippedNote)
        {
            notes.Add(skippedNote);
        }

        var result = total == 0 ? NoMatches(pattern, useRegex) : string.Join("\n", matches);
        if (notes.Count > 0)
        {
            result += "\n" + string.Join("\n", notes);
        }
        return result;
    }

    private static async Task<string?> SearchWithRipgrepAsync(string exe, string start, string pattern, Regex? regex, StringComparison comparison, ToolContext context, CancellationToken ct)
    {
        var skippedFolders = new List<string>();
        using var walkStop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var walk = Task.Run(() =>
        {
            foreach (var _ in EnumerateFiles(start, context, skippedFolders, listFiles: false, stop: walkStop.Token))
            {
            }
        }, CancellationToken.None);
        Ripgrep.Result? found;
        bool walkDone = false;
        try
        {
            IEnumerable<string> excluded = context.Ignores?.UsesFallback == true ? Filters.Ignored : Filters.AlwaysIgnored;
            found = await Ripgrep.SearchAsync(exe, start, pattern, regex != null, comparison == StringComparison.OrdinalIgnoreCase, MaxCounted, MaxFileBytes, SearchTimeout, ct, excluded);
            if (found != null && !walk.IsCompleted)
            {
                await Task.WhenAny(walk, Task.Delay(TimeSpan.FromSeconds(1), ct));
            }
            walkDone = walk.IsCompletedSuccessfully;
        }
        finally
        {
            walkStop.Cancel();
        }
        if (found is null)
        {
            return null;
        }

        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(context.SessionData.WorkspaceRoot ?? start));
        var filter = new SearchFilter(root, Path.TrimEndingDirectorySeparator(Path.GetFullPath(start)), context);
        var byFile = found.Matches
            .Where(m => filter.Allows(m.File))
            .GroupBy(m => m.File, ToolContext.PathComparison == StringComparison.Ordinal ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase)
            .OrderBy(g => g.Key, new WalkOrder(Path.GetFullPath(start)))
            .ToList();

        var matches = new List<string>();
        int total = 0;
        int shownLimit = context.SmallContext ? MaxMatches / 2 : MaxMatches;
        foreach (var file in byFile)
        {
            var rel = Path.GetRelativePath(root, file.Key).Replace('\\', '/');
            int inFile = 0;
            foreach (var m in file.OrderBy(m => m.Line))
            {
                inFile++;
                if (inFile <= MaxMatchesPerFile && matches.Count < shownLimit)
                {
                    var (index, length) = Locate(m, pattern, regex, comparison);
                    matches.Add($"{rel}:{m.Line}: {Excerpt(m.Text, index, length)}");
                }
            }
            total = Math.Min(MaxCounted, total + inFile);
        }

        var notes = new List<string>();
        if (total > matches.Count || found.Capped)
        {
            var count = total >= MaxCounted || found.Capped ? $"{MaxCounted}+" : total.ToString();
            notes.Add($"… {matches.Count} of {count} matches shown (max {MaxMatchesPerFile} per file). Narrow the pattern or the path.");
        }
        if (found.StoppedEarly)
        {
            notes.Add($"… INCOMPLETE: the search stopped after {SearchTimeout.TotalSeconds:0} s, so files not searched yet may also match{(total == 0 ? " (\"no matches\" covers only the files searched)" : "")}. Narrow the path and search again.");
        }
        if (walkDone && SkippedNote(skippedFolders) is { } skippedNote)
        {
            notes.Add(skippedNote);
        }
        var result = total == 0 ? NoMatches(pattern, regex != null) : string.Join("\n", matches);
        return notes.Count > 0 ? result + "\n" + string.Join("\n", notes) : result;
    }

    private static (int Index, int Length) Locate(Ripgrep.Match m, string pattern, Regex? regex, StringComparison comparison)
    {
        try
        {
            if (regex?.Match(m.Text) is { Success: true } match)
            {
                return (match.Index, match.Length);
            }
        }
        catch (RegexMatchTimeoutException)
        {
        }
        if (regex is null && m.Text.IndexOf(pattern, comparison) is var at and >= 0)
        {
            return (at, pattern.Length);
        }
        int start = Ripgrep.CharIndex(m.Text, m.ByteStart);
        return (start, Math.Max(0, Ripgrep.CharIndex(m.Text, m.ByteEnd) - start));
    }

    private sealed class SearchFilter(string root, string start, ToolContext context)
    {
        private static readonly StringComparer PathComparer = ToolContext.PathComparison == StringComparison.Ordinal ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;
        private readonly WorkspaceIgnores? _ignores = context.Ignores;
        private readonly Dictionary<string, bool> _dirs = new(PathComparer);
        private readonly Dictionary<string, NestedRules> _nested = new(PathComparer);

        public bool Allows(string file)
        {
            string? dir = Path.GetDirectoryName(file);
            if (dir is null || !DirAllowed(dir) || BinaryExtensions.Contains(Path.GetExtension(file)) || ToolContext.IsLink(file)
                || WorkspaceIgnores.IsControlFile(root, file) || context.IsProtectedConfig(file))
            {
                return false;
            }
            if (_ignores is null)
            {
                return true;
            }
            string rel = RelativeTo(root, file);
            return !_ignores.Blocked.Matches(rel, false) && !WorkspaceIgnores.SkippedBy(_ignores.Skipped.Matches(rel, false), NestedFor(dir), file, false);
        }

        private bool DirAllowed(string dir)
        {
            if (dir.Equals(start, ToolContext.PathComparison))
            {
                return true;
            }
            if (_dirs.TryGetValue(dir, out bool known))
            {
                return known;
            }
            string? parent = Path.GetDirectoryName(dir);
            bool allowed = parent != null && IsUnder(dir, start) && DirAllowed(parent)
                && !Filters.AlwaysIgnored.Contains(Path.GetFileName(dir)) && !ToolContext.IsLink(dir)
                && !context.IsProtectedConfig(dir);
            if (allowed && _ignores != null)
            {
                string rel = RelativeTo(root, dir);
                allowed = !_ignores.Blocked.Matches(rel, true) && !WorkspaceIgnores.SkippedBy(_ignores.Skipped.Matches(rel, true), NestedFor(parent!), dir, true);
            }
            _dirs[dir] = allowed;
            return allowed;
        }

        private NestedRules NestedFor(string dir)
        {
            if (dir.Equals(root, ToolContext.PathComparison) || !IsUnder(dir, root))
            {
                return [];
            }
            if (_nested.TryGetValue(dir, out var known))
            {
                return known;
            }
            string? parent = Path.GetDirectoryName(dir);
            NestedRules rules = parent is null ? [] : NestedFor(parent);
            if (WorkspaceIgnores.ForFolder(dir) is { } own)
            {
                rules = [.. rules, (dir, own)];
            }
            _nested[dir] = rules;
            return rules;
        }
    }

    private static bool IsUnder(string path, string folder)
    {
        return path.StartsWith(Path.EndsInDirectorySeparator(folder) ? folder : folder + Path.DirectorySeparatorChar, ToolContext.PathComparison);
    }

    private sealed class WalkOrder(string start) : IComparer<string>
    {
        public int Compare(string? a, string? b)
        {
            var left = Path.GetRelativePath(start, a!).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var right = Path.GetRelativePath(start, b!).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            for (int i = 0; i < Math.Min(left.Length, right.Length); i++)
            {
                bool leftIsFile = i == left.Length - 1;
                bool rightIsFile = i == right.Length - 1;
                if (string.Equals(left[i], right[i], StringComparison.Ordinal) && !leftIsFile && !rightIsFile)
                {
                    continue;
                }
                if (leftIsFile != rightIsFile)
                {
                    return leftIsFile ? -1 : 1;
                }
                int byName = StringComparer.OrdinalIgnoreCase.Compare(left[i], right[i]);
                return byName != 0 ? byName : StringComparer.Ordinal.Compare(left[i], right[i]);
            }
            return left.Length.CompareTo(right.Length);
        }
    }

    private sealed record FileResult(List<(int Line, string Excerpt)> Lines, int Count, bool Skipped = false, bool NotStarted = false, bool StoppedEarly = false, bool RegexTimedOut = false)
    {
        public static readonly FileResult Skip = new([], 0, Skipped: true);
        public static readonly FileResult Late = new([], 0, NotStarted: true);
    }

    private sealed class FileSearch(Regex? regex, string pattern, StringComparison comparison, Stopwatch clock, CancellationToken ct)
    {
        public FileResult Run(string file)
        {
            if (clock.Elapsed > SearchTimeout || ct.IsCancellationRequested)
            {
                return FileResult.Late;
            }
            try
            {
                if (IsBinaryOrTooLarge(file))
                {
                    return FileResult.Skip;
                }

                var lines = new List<(int, string)>();
                int count = 0;
                int lineNumber = 0;
                foreach (var line in File.ReadLines(file))
                {
                    lineNumber++;
                    if (lineNumber % 1000 == 0 && (clock.Elapsed > SearchTimeout || ct.IsCancellationRequested))
                    {
                        return new FileResult(lines, count, StoppedEarly: true);
                    }

                    int index;
                    int length;
                    if (regex is not null)
                    {
                        Match match;
                        try
                        {
                            match = regex.Match(line);
                        }
                        catch (RegexMatchTimeoutException)
                        {
                            return new FileResult([], 0, RegexTimedOut: true);
                        }
                        if (!match.Success)
                        {
                            continue;
                        }
                        index = match.Index;
                        length = match.Length;
                    }
                    else
                    {
                        index = line.IndexOf(pattern, comparison);
                        if (index < 0)
                        {
                            continue;
                        }
                        length = pattern.Length;
                    }

                    count++;
                    if (count <= MaxMatchesPerFile)
                    {
                        lines.Add((lineNumber, Excerpt(line, index, length)));
                    }
                    if (count >= MaxCounted)
                    {
                        break;
                    }
                }
                return new FileResult(lines, count);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return FileResult.Skip;
            }
        }
    }

    private static string NoMatches(string pattern, bool useRegex)
    {
        if (useRegex || pattern.IndexOfAny(['\\', '|', '^', '$', '*', '+', '?', '(', ')', '[', ']', '{', '}']) < 0)
        {
            return "no matches";
        }
        return "no matches. The pattern was searched as plain text; it looks like a regular expression, set regex to true to use it as one.";
    }

    private static string Excerpt(string line, int index, int length)
    {
        if (line.Length <= MaxLineLength)
        {
            return line.TrimEnd();
        }

        int start = Math.Max(0, index - ContextBeforeMatch);
        int end = Math.Min(line.Length, Math.Max(start + MaxLineLength, index + length));
        var text = line[start..end].TrimEnd();
        if (start > 0)
        {
            text = "…" + text;
        }
        if (end < line.Length)
        {
            text += "…";
        }
        return text;
    }

    internal static IEnumerable<string> EnumerateFiles(string start, ToolContext context, List<string>? skippedFolders = null, bool listFiles = true, CancellationToken stop = default)
    {
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(context.SessionData.WorkspaceRoot ?? start));
        WorkspaceIgnores? ignores = context.Ignores;
        var dirs = new Stack<(string Dir, NestedRules Nested)>();
        dirs.Push((start, ignores == null ? [] : AncestorRules(root, Path.TrimEndingDirectorySeparator(Path.GetFullPath(start)))));

        while (dirs.Count > 0 && !stop.IsCancellationRequested)
        {
            var (dir, inherited) = dirs.Pop();
            string[] files;
            string[] subDirs;
            try
            {
                files = listFiles ? Directory.GetFiles(dir) : [];
                subDirs = Directory.GetDirectories(dir);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            var nested = inherited;
            string fullDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(dir));
            if (ignores != null && !fullDir.Equals(root, ToolContext.PathComparison) && WorkspaceIgnores.ForFolder(dir) is { } own)
            {
                nested = [.. inherited, (fullDir, own)];
            }

            foreach (var file in files.Order(StringComparer.OrdinalIgnoreCase).ThenBy(f => f, StringComparer.Ordinal))
            {
                if (WorkspaceIgnores.IsControlFile(root, file) || context.IsProtectedConfig(file))
                {
                    continue;
                }
                if (ignores != null)
                {
                    string rel = RelativeTo(root, file);
                    if (ignores.Blocked.Matches(rel, false) || WorkspaceIgnores.SkippedBy(ignores.Skipped.Matches(rel, false), nested, file, false))
                    {
                        continue;
                    }
                }
                if (ToolContext.IsLink(file))
                {
                    continue;
                }
                yield return file;
            }

            var ordered = subDirs.Order(StringComparer.OrdinalIgnoreCase).ThenBy(d => d, StringComparer.Ordinal).Reverse();
            foreach (var subDir in ordered)
            {
                if (Filters.AlwaysIgnored.Contains(Path.GetFileName(subDir)) || context.IsProtectedConfig(subDir))
                {
                    continue;
                }
                if (ignores != null)
                {
                    string rel = RelativeTo(root, subDir);
                    if (ignores.Blocked.Matches(rel, true))
                    {
                        continue;
                    }
                    if (WorkspaceIgnores.SkippedBy(ignores.Skipped.Matches(rel, true), nested, subDir, true))
                    {
                        skippedFolders?.Add(rel);
                        continue;
                    }
                }
                if (ToolContext.IsLink(subDir))
                {
                    continue;
                }
                dirs.Push((subDir, nested));
            }
        }
    }

    private static NestedRules AncestorRules(string root, string start)
    {
        var folders = new List<string>();
        for (string? dir = start; dir != null && !dir.Equals(root, ToolContext.PathComparison) && IsUnder(dir, root); dir = Path.GetDirectoryName(dir))
        {
            folders.Insert(0, dir);
        }
        return [.. folders.Where(f => !f.Equals(start, ToolContext.PathComparison)).Select(f => (f, WorkspaceIgnores.ForFolder(f))).Where(n => n.Item2 != null).Select(n => (n.f, n.Item2!))];
    }

    private static string RelativeTo(string root, string path)
    {
        return Path.GetRelativePath(root, path).Replace('\\', '/');
    }

    internal static string? SkippedNote(List<string> skippedFolders)
    {
        const int maxNamed = 5;
        if (skippedFolders.Count == 0)
        {
            return null;
        }
        string named = string.Join(", ", skippedFolders.Order(StringComparer.OrdinalIgnoreCase).Take(maxNamed));
        string more = skippedFolders.Count > maxNamed ? $" and {skippedFolders.Count - maxNamed} more" : "";
        return $"(skipped ignored folders: {named}{more}. Give one as path to search it)";
    }

    private static bool IsBinaryOrTooLarge(string file)
    {
        if (BinaryExtensions.Contains(Path.GetExtension(file)) || new FileInfo(file).Length > MaxFileBytes)
        {
            return true;
        }

        Span<byte> buffer = stackalloc byte[8192];
        using var stream = File.OpenRead(file);
        int read = stream.Read(buffer);
        var head = buffer[..read];

        bool hasUtf16Bom = read >= 2 && ((head[0] == 0xFF && head[1] == 0xFE) || (head[0] == 0xFE && head[1] == 0xFF));
        if (hasUtf16Bom)
        {
            return false;
        }
        return head.Contains((byte)0);
    }
}
