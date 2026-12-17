namespace SolventiusHarness.Core;

public sealed class WorkspaceIgnores
{
    public const string BlockFile = ".ignore";
    private const string BlockAll = "*";

    private enum Syntax { Git, Tf, Mercurial, Bazaar, Fossil }

    private static readonly (string Path, Syntax Syntax)[] ProjectFiles =
    [
        (".gitignore", Syntax.Git),
        ("ignore.conf", Syntax.Git),
        (".p4ignore", Syntax.Git),
        (".tfignore", Syntax.Tf),
        (".hgignore", Syntax.Mercurial),
        (".bzrignore", Syntax.Bazaar),
        (".fossil-settings/ignore-glob", Syntax.Fossil),
        (".ignore", Syntax.Git),
        (".rgignore", Syntax.Git)
    ];

    private static readonly string[] FolderFiles = [".gitignore", ".ignore", ".rgignore"];

    private static readonly Lock CacheLock = new();
    private static readonly Dictionary<string, (string Stamp, IgnoreRules? Rules)> FolderCache = [];
    private static readonly Dictionary<string, (string Stamp, WorkspaceIgnores Ignores)> Cache = [];

    public IgnoreRules Skipped { get; } = new();
    public BlockRules Blocked { get; } = new();
    public bool UsesFallback { get; private set; }
    public string Root { get; private set; } = "";

    public static WorkspaceIgnores For(string workspaceRoot, string appFolder)
    {
        string key = $"{Path.GetFullPath(workspaceRoot)}|{Path.GetFullPath(appFolder)}";
        var files = Candidates(workspaceRoot, appFolder);
        string stamp = string.Join("|", files.Select(f => File.Exists(f) ? File.GetLastWriteTimeUtc(f).Ticks : 0));
        lock (CacheLock)
        {
            if (Cache.TryGetValue(key, out var cached) && cached.Stamp == stamp)
            {
                return cached.Ignores;
            }
        }

        var ignores = Load(workspaceRoot, appFolder, out bool complete);
        if (complete)
        {
            lock (CacheLock)
            {
                Cache[key] = (stamp, ignores);
            }
        }
        return ignores;
    }

    public static IgnoreRules? ForFolder(string folder)
    {
        var files = FolderFiles.Select(f => Path.Combine(folder, f)).Where(File.Exists).ToList();
        if (files.Count == 0)
        {
            return null;
        }
        string stamp = string.Join("|", files.Select(f => $"{f}:{File.GetLastWriteTimeUtc(f).Ticks}"));
        lock (CacheLock)
        {
            if (FolderCache.TryGetValue(folder, out var cached) && cached.Stamp == stamp)
            {
                return cached.Rules;
            }
        }

        IgnoreRules? rules = null;
        foreach (string file in files)
        {
            if (Read(file) is { } text)
            {
                rules ??= new IgnoreRules();
                rules.AddGitStyle(text.Split('\n'));
            }
        }
        lock (CacheLock)
        {
            FolderCache[folder] = (stamp, rules);
        }
        return rules;
    }

    public static string WorkspaceBlockFile(string workspaceRoot)
    {
        return Path.Combine(workspaceRoot, AppFolder.ConfigFolder, BlockFile);
    }

    public static bool IsControlFile(string workspaceRoot, string full)
    {
        var comparison = Tools.ToolContext.PathComparison;
        return full.Equals(Path.GetFullPath(WorkspaceBlockFile(workspaceRoot)), comparison)
            || full.Equals(Path.GetFullPath(DisabledTools.PathIn(workspaceRoot)), comparison);
    }

    public bool IsSkipped(string relPath, bool isDir)
    {
        string[] parts = relPath.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
        for (int i = 1; i < parts.Length; i++)
        {
            if (IsSkippedItself(string.Join('/', parts[..i]), true))
            {
                return true;
            }
        }
        return IsSkippedItself(relPath, isDir);
    }

    private bool IsSkippedItself(string relPath, bool isDir)
    {
        if (isDir && Filters.AlwaysIgnored.Contains(Path.GetFileName(relPath)))
        {
            return true;
        }
        string full = Path.GetFullPath(Path.Combine(Root, relPath));
        return SkippedBy(Skipped.Matches(relPath, isDir), FolderRules(Root, Path.GetDirectoryName(full)), full, isDir);
    }

    public static List<(string Folder, IgnoreRules Rules)> FolderRules(string root, string? dir)
    {
        var rules = new List<(string Folder, IgnoreRules Rules)>();
        string boundary = Boundary(Path.TrimEndingDirectorySeparator(root));
        for (; dir != null && dir.StartsWith(boundary, StringComparison.OrdinalIgnoreCase); dir = Path.GetDirectoryName(dir))
        {
            if (ForFolder(dir) is { } own)
            {
                rules.Insert(0, (dir, own));
            }
        }
        return rules;
    }

    public static bool SkippedBy(bool skippedAtRoot, IEnumerable<(string Folder, IgnoreRules Rules)> nested, string fullPath, bool isDir)
    {
        bool skipped = skippedAtRoot;
        foreach (var (folder, rules) in nested)
        {
            skipped = rules.Matches(Path.GetRelativePath(folder, fullPath).Replace('\\', '/'), isDir, skipped);
        }
        return skipped;
    }

    public bool IsBlocked(string relPath, bool isDir)
    {
        return Blocked.IsIgnored(relPath, isDir);
    }

    public static bool BlocksPath(string workspaceRoot, string path)
    {
        try
        {
            string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(workspaceRoot));
            if (Tools.ToolContext.CanonicalPath(Path.GetFullPath(path)) is not { } full || Tools.ToolContext.RealPath(full) is not { } real)
            {
                return true;
            }
            var ignores = For(root, AppFolder.Current);
            return BlockedIn(root, full, ignores) || BlockedIn(root, real, ignores);
        }
        catch (Exception e) when (e is ArgumentException or PathTooLongException or NotSupportedException)
        {
            return true;
        }
    }

    private static bool BlockedIn(string root, string full, WorkspaceIgnores ignores)
    {
        var comparison = Tools.ToolContext.PathComparison;
        if (IsControlFile(root, full))
        {
            return true;
        }
        string boundary = Boundary(root);
        return full.StartsWith(boundary, comparison) && ignores.IsBlocked(full[boundary.Length..].Replace('\\', '/'), Directory.Exists(full));
    }

    private static string Boundary(string root)
    {
        return Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar;
    }

    private static List<string> Candidates(string workspaceRoot, string appFolder)
    {
        var files = ProjectFiles.Select(f => Path.Combine(workspaceRoot, f.Path)).ToList();
        files.Add(Path.Combine(appFolder, AppFolder.ConfigFolder, BlockFile));
        files.Add(WorkspaceBlockFile(workspaceRoot));
        return files;
    }

    private static WorkspaceIgnores Load(string workspaceRoot, string appFolder, out bool complete)
    {
        var ignores = new WorkspaceIgnores { Root = Path.GetFullPath(workspaceRoot) };
        bool found = false;
        foreach (var (relPath, syntax) in ProjectFiles)
        {
            if (Read(Path.Combine(workspaceRoot, relPath)) is not { } text)
            {
                continue;
            }
            found = true;
            var lines = text.Split('\n');
            switch (syntax)
            {
                case Syntax.Git:
                    ignores.Skipped.AddGitStyle(lines);
                    break;
                case Syntax.Tf:
                    ignores.Skipped.AddGitStyle(lines, backslashIsSeparator: true);
                    break;
                case Syntax.Mercurial:
                    ignores.Skipped.AddMercurial(lines);
                    break;
                case Syntax.Bazaar:
                    ignores.Skipped.AddBazaar(lines);
                    break;
                case Syntax.Fossil:
                    ignores.Skipped.AddFossil(text);
                    break;
            }
        }

        if (!found)
        {
            ignores.UsesFallback = true;
            ignores.Skipped.AddGitStyle(Filters.Ignored.Select(name => name + "/"));
        }

        complete = AddBlockFile(Path.Combine(appFolder, AppFolder.ConfigFolder, BlockFile), ignores.Blocked.Global)
            & AddBlockFile(WorkspaceBlockFile(workspaceRoot), ignores.Blocked.Workspace);
        return ignores;
    }

    private static bool AddBlockFile(string path, IgnoreRules rules)
    {
        try
        {
            if (File.Exists(path))
            {
                rules.AddGitStyle(File.ReadAllText(path).Split('\n'));
            }
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            rules.AddGitStyle([BlockAll]);
            return false;
        }
    }

    public sealed class BlockRules
    {
        public IgnoreRules Global { get; } = new() { FailClosed = true };
        public IgnoreRules Workspace { get; } = new() { FailClosed = true };

        public int Count => Global.Count + Workspace.Count;

        public IEnumerable<string> Unusable => Global.Unusable.Concat(Workspace.Unusable);

        public bool Matches(string relPath, bool isDir)
        {
            return Global.Matches(relPath, isDir) || Workspace.Matches(relPath, isDir);
        }

        public bool IsIgnored(string relPath, bool isDir)
        {
            return Global.IsIgnored(relPath, isDir) || Workspace.IsIgnored(relPath, isDir);
        }
    }

    private static string? Read(string path)
    {
        try
        {
            return File.Exists(path) && new FileInfo(path).LinkTarget is null ? File.ReadAllText(path) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
