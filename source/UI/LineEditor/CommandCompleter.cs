namespace SolventiusHarness.UI.LineEditor;

public record Completion(int ReplaceStart, string Typed, IReadOnlyList<CompletionItem> Items, CommandSpec? Command, bool InsertOnly = false);

public class CommandCompleter(Func<IReadOnlyList<CommandSpec>> commands, Func<string?>? workspace = null)
{
    public const int MaxItems = 200;
    public const int MaxScanned = 1000;

    public CommandSpec? Find(string name)
    {
        return commands().FirstOrDefault(s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
    }

    public Completion? Complete(string textBeforeCursor)
    {
        if (MentionStart(textBeforeCursor) is { } start && workspace?.Invoke() is { } root)
        {
            var typed = textBeforeCursor[start..];
            var files = Files(root, typed[1..]);
            if (files.Count == 0 || (files.Count == 1 && files[0].Value.Equals(typed, StringComparison.OrdinalIgnoreCase)))
            {
                return null;
            }
            return new Completion(start, typed, files, null, true);
        }

        if (textBeforeCursor.Length == 0 || textBeforeCursor[0] != '/' || textBeforeCursor.Contains('\n'))
        {
            return null;
        }

        var specs = commands();
        int space = textBeforeCursor.IndexOf(' ');
        if (space < 0)
        {
            var typed = textBeforeCursor[1..];
            var items = specs.Where(s => s.Name.StartsWith(typed, StringComparison.OrdinalIgnoreCase))
                .Concat(specs.Where(s => typed.Length > 0 && !s.Name.StartsWith(typed, StringComparison.OrdinalIgnoreCase)
                                         && s.Name.Contains(typed, StringComparison.OrdinalIgnoreCase)))
                .Select(s => new CompletionItem("/" + s.Name, s.Description))
                .Take(MaxItems)
                .ToList();
            return items.Count == 0 ? null : new Completion(0, textBeforeCursor, items, null);
        }

        var name = textBeforeCursor[1..space];
        var spec = specs.FirstOrDefault(s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (spec?.Values is null)
        {
            return null;
        }

        var partial = textBeforeCursor[(space + 1)..];
        var values = spec.Values(partial)
            .Where(v => (v.Match ?? v.Value).StartsWith(partial, StringComparison.OrdinalIgnoreCase))
            .Take(MaxItems)
            .ToList();
        if (values.Count == 0 || (values.Count == 1 && values[0].Value.Equals(partial, StringComparison.OrdinalIgnoreCase)))
        {
            return null;
        }
        return new Completion(space + 1, partial, values, spec);
    }

    public static int? MentionStart(string text)
    {
        int start = text.LastIndexOfAny([' ', '\t', '\n']) + 1;
        return start < text.Length && text[start] == '@' ? start : null;
    }

    public static IReadOnlyList<CompletionItem> Files(string root, string partial)
    {
        try
        {
            string folder = partial.Length == 0 || partial.EndsWith('/') || partial.EndsWith(Path.DirectorySeparatorChar)
                ? partial
                : partial[..(partial.Length - Path.GetFileName(partial).Length)];
            string prefix = partial[folder.Length..];
            var comparison = Tools.ToolContext.PathComparison;
            string fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
            string rootBoundary = Path.EndsInDirectorySeparator(fullRoot) ? fullRoot : fullRoot + Path.DirectorySeparatorChar;
            string search = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(fullRoot, folder)));
            bool inside(string candidate, string baseDir, string boundary) =>
                candidate.Equals(baseDir, comparison) || candidate.StartsWith(boundary, comparison);

            if (!Directory.Exists(search) || !inside(search, fullRoot, rootBoundary))
            {
                return [];
            }

            if (Tools.ToolContext.RealPath(fullRoot) is not { } realRoot || Tools.ToolContext.RealPath(search) is not { } realSearch)
            {
                return [];
            }
            string realBoundary = Path.EndsInDirectorySeparator(realRoot) ? realRoot : realRoot + Path.DirectorySeparatorChar;
            if (!inside(realSearch, realRoot, realBoundary))
            {
                return [];
            }

            var ignores = Core.WorkspaceIgnores.For(fullRoot, Core.AppFolder.Current);
            string relSearch = Path.GetRelativePath(fullRoot, search).Replace('\\', '/');
            if (relSearch != "." && ignores.IsBlocked(relSearch, true))
            {
                return [];
            }

            string Rel(FileSystemInfo e) => Path.GetRelativePath(fullRoot, e.FullName).Replace('\\', '/');
            bool AllowedEntry(FileSystemInfo e)
            {
                if (!e.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                    || (!prefix.StartsWith('.') && e.Name.StartsWith('.'))
                    || e.Name.Any(char.IsWhiteSpace))
                {
                    return false;
                }
                if (Core.WorkspaceIgnores.IsControlFile(fullRoot, e.FullName))
                {
                    return false;
                }
                string rel = Rel(e);
                bool isDir = e is DirectoryInfo;
                if ((isDir && ignores.IsSkipped(rel, true)) || ignores.IsBlocked(rel, isDir))
                {
                    return false;
                }
                if (Tools.ToolContext.IsLink(e.FullName))
                {
                    if (Tools.ToolContext.RealPath(e.FullName) is not { } realTarget || !inside(realTarget, realRoot, realBoundary))
                    {
                        return false;
                    }
                }
                return true;
            }

            return new DirectoryInfo(search).EnumerateFileSystemInfos()
                .Where(AllowedEntry)
                .Take(MaxScanned)
                .OrderBy(e => e is FileInfo)
                .ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
                .Take(MaxItems)
                .Select(e => e is DirectoryInfo ? new CompletionItem($"@{folder}{e.Name}/", "folder") : new CompletionItem($"@{folder}{e.Name}", ""))
                .ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return [];
        }
    }

    public static IReadOnlyList<CompletionItem> Directories(string partial)
    {
        try
        {
            string folder;
            string prefix;
            if (partial.Length == 0 || partial.EndsWith('/') || partial.EndsWith(Path.DirectorySeparatorChar))
            {
                folder = partial;
                prefix = "";
            }
            else
            {
                folder = partial[..(partial.Length - Path.GetFileName(partial).Length)];
                prefix = Path.GetFileName(partial);
            }

            var search = folder.Length == 0 ? "." : folder;
            if (!Directory.Exists(search))
            {
                return [];
            }

            return Directory.EnumerateDirectories(search)
                .Select(Path.GetFileName)
                .Where(n => n is not null && n.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && (prefix.StartsWith('.') || !n.StartsWith('.')))
                .Take(MaxScanned)
                .Order(StringComparer.OrdinalIgnoreCase)
                .Take(MaxItems)
                .Select(n => new CompletionItem(folder + n + "/", ""))
                .ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return [];
        }
    }
}
