using System.Text.Json;

using SolventiusHarness.Backend;
using SolventiusHarness.Core;
using SolventiusHarness.UI;

namespace SolventiusHarness.Tools;

public class ToolContext(HarnessSettings harnessSettings, SessionData sessionData, HttpClient httpClient, IUserInterface? ui = null)
{
    public SessionData SessionData { get; } = sessionData;
    public HarnessSettings Settings { get; } = harnessSettings;
    public HttpClient HttpClient { get; } = httpClient;
    public IUserInterface? Ui { get; } = ui;
    public List<ImagePart>? ResultImages { get; set; }
    public Func<SubAgentRequest, CancellationToken, Task<string>>? RunSubAgent { get; init; }
    public ModelCatalog? Catalog { get; init; }

    public const int SmallContextTokens = 32768;
    public int? FixedContextSize { get; init; }
    public List<string>? SavedOutputs { get; init; }
    public bool SubAgent { get; init; }
    public int ContextSize => FixedContextSize ?? Settings.AppState.ActiveModelConfig?.ContextSize ?? 16384;
    public bool SmallContext => ContextSize <= SmallContextTokens;
    public int ReadFileMaxChars => Math.Clamp(ContextSize / 2, 4000, 60000);

    public IEnumerable<string> HiddenVariables => (Settings.UserSettings.Backends ?? [])
        .Select(b => b.ApiKeyEnv)
        .OfType<string>()
        .Where(name => !string.IsNullOrWhiteSpace(name))
        .Concat(Secrets.KnownKeyVariables);

    public const string OutsideWorkspaceError = "error: path must be inside the workspace. Do not use run_shell or another tool to reach it. Tell the user and ask how to continue.";

    public const string BlockedError = "error: the user blocked this path for file tools (.solv/.ignore). Do not use run_shell or another tool to reach it. Tell the user if you need it.";

    public bool PathRefused { get; set; }
    public bool LastPathBlocked { get; private set; }
    public string RefusalError => LastPathBlocked ? BlockedError : OutsideWorkspaceError;
    public string CredentialsPath { get; set; } = Credentials.DefaultPath;

    public WorkspaceIgnores? Ignores => SessionData.WorkspaceRoot is { } root ? WorkspaceIgnores.For(root, SessionData.AppFolder) : null;

    public string? SaveShellOutput(string text, string root)
    {
        string config = Path.Combine(root, SessionData.ConfigFolder);
        string dir = Path.Combine(config, "temp");
        if (SessionData.GetCurrentSessionRiskSet?.SessionMode == SessionMode.Plan || IsLink(config) || IsLink(dir))
        {
            return null;
        }

        try
        {
            Directory.CreateDirectory(dir);
            for (int number = 1; ; number++)
            {
                string name = $"shell_output_{number}.txt";
                string path = Path.Combine(dir, name);
                if (File.Exists(path) || IsLink(path))
                {
                    continue;
                }
                FileStream file;
                try
                {
                    file = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
                }
                catch (IOException) when (File.Exists(path))
                {
                    continue;
                }
                using (var writer = new StreamWriter(file))
                {
                    writer.Write(text);
                }
                if (SavedOutputs != null)
                {
                    lock (SavedOutputs)
                    {
                        SavedOutputs.Add(path);
                    }
                }
                return $"{SessionData.ConfigFolder}/temp/{name}";
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public string? ResolveInWorkspace(string relPath)
    {
        LastPathBlocked = false;
        if (SessionData.WorkspaceRoot is not { } workspaceRoot)
        {
            return null;
        }

        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(workspaceRoot));
        string full;
        try
        {
            full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(root, relPath)));
        }
        catch (Exception e) when (e is ArgumentException or PathTooLongException)
        {
            PathRefused = true;
            return null;
        }

        bool fullMode = SessionData.GetCurrentSessionRiskSet?.SessionMode == SessionMode.Full;
        string? canonical = CanonicalPath(full);
        if (canonical is null || HasStreamOrShortName(full) || HasStreamOrShortName(canonical) || IsProtectedConfig(canonical))
        {
            PathRefused = true;
            return null;
        }

        string? real = fullMode ? RealPath(canonical) : canonical;
        if (real is null || (real != canonical && IsProtectedConfig(real)))
        {
            PathRefused = true;
            return null;
        }

        if (IsBlocked(root, canonical) || (real != canonical && IsBlocked(root, real)))
        {
            PathRefused = true;
            LastPathBlocked = true;
            return null;
        }

        if (fullMode || IsInGlobalSkills(full))
        {
            return full;
        }

        string boundary = Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar;
        string relativePath;
        if (full.Equals(root, PathComparison))
        {
            relativePath = string.Empty;
        }
        else if (full.StartsWith(boundary, PathComparison))
        {
            relativePath = full[boundary.Length..];
        }
        else
        {
            PathRefused = true;
            return null;
        }

        string current = root;
        foreach (string part in relativePath.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, part);
            if (IsLink(current))
            {
                PathRefused = true;
                return null;
            }
            if (!Path.Exists(current))
            {
                break;
            }
        }

        return full;
    }

    internal bool IsProtectedConfig(string path)
    {
        if (CanonicalPath(path) is not { } canonical)
        {
            return true;
        }
        string credentials = Path.GetFullPath(CredentialsPath);
        return IsClosedConfig(canonical) || canonical.Equals(credentials, PathComparison) || canonical.StartsWith(credentials + ".", PathComparison);
    }

    public static string? CanonicalPath(string full)
    {
        if (!OperatingSystem.IsWindows())
        {
            return full;
        }
        string path = full;
        if (path.StartsWith(@"\\?\", StringComparison.Ordinal) || path.StartsWith(@"\\.\", StringComparison.Ordinal))
        {
            string rest = path[4..];
            if (rest.StartsWith(@"UNC\", StringComparison.OrdinalIgnoreCase))
            {
                path = @"\\" + rest[4..];
            }
            else if (rest.Length >= 2 && char.IsAsciiLetter(rest[0]) && rest[1] == ':')
            {
                path = rest;
            }
            else
            {
                return null;
            }
        }
        if (path.StartsWith(@"\\", StringComparison.Ordinal))
        {
            string[] parts = path[2..].Split('\\', 3);
            if (parts.Length >= 2 && IsThisMachine(parts[0]) && parts[1].Length == 2 && char.IsAsciiLetter(parts[1][0]) && parts[1][1] == '$')
            {
                path = $"{parts[1][0]}:\\{(parts.Length == 3 ? parts[2] : "")}";
            }
        }
        try
        {
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        }
        catch (Exception e) when (e is ArgumentException or PathTooLongException or NotSupportedException)
        {
            return null;
        }
    }

    private static bool IsThisMachine(string host)
    {
        return host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || host == "127.0.0.1" || host == "::1" || host == "0:0:0:0:0:0:0:1"
            || host.Equals(Environment.MachineName, StringComparison.OrdinalIgnoreCase);
    }

    public static string? RealPath(string full)
    {
        string root = Path.GetPathRoot(full) ?? "";
        string current = root;
        int links = 0;
        foreach (string part in full[root.Length..].Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, part);
            try
            {
                FileSystemInfo info = Directory.Exists(current) ? new DirectoryInfo(current) : new FileInfo(current);
                if (info.LinkTarget != null)
                {
                    if (++links > 40 || info.ResolveLinkTarget(true) is not { } target)
                    {
                        return null;
                    }
                    current = Path.TrimEndingDirectorySeparator(target.FullName);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }
        return CanonicalPath(current);
    }

    public bool IsBlockedPath(string path)
    {
        if (SessionData.WorkspaceRoot is not { } workspaceRoot)
        {
            return false;
        }
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(workspaceRoot));
        try
        {
            string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(root, path)));
            if (CanonicalPath(full) is not { } canonical)
            {
                return false;
            }
            if (IsBlocked(root, canonical))
            {
                return true;
            }
            return RealPath(canonical) is { } real && real != canonical && IsBlocked(root, real);
        }
        catch (Exception e) when (e is ArgumentException or PathTooLongException or NotSupportedException)
        {
            return false;
        }
    }

    private bool IsBlocked(string root, string full)
    {
        if (WorkspaceIgnores.IsControlFile(root, full))
        {
            return true;
        }
        string boundary = Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar;
        if (!full.StartsWith(boundary, PathComparison) || Ignores is not { } ignores || ignores.Blocked.Count == 0)
        {
            return false;
        }
        return ignores.IsBlocked(full[boundary.Length..].Replace('\\', '/'), Directory.Exists(full));
    }

    private string GlobalSkillsRoot => Path.TrimEndingDirectorySeparator(Path.GetFullPath(SessionData.GlobalSkillsFolder));
    private string UserSkillsRoot => Path.TrimEndingDirectorySeparator(Path.GetFullPath(SessionData.UserSkillsFolder));

    public bool IsUnderGlobalSkills(string fullPath)
    {
        return fullPath.StartsWith(GlobalSkillsRoot + Path.DirectorySeparatorChar, PathComparison);
    }

    public bool IsInGlobalSkills(string fullPath)
    {
        string config = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(SessionData.AppFolder, SessionData.ConfigFolder)));
        string root = GlobalSkillsRoot;
        string boundary = root + Path.DirectorySeparatorChar;
        if (!IsUnderGlobalSkills(fullPath) || IsLink(config) || IsLink(root))
        {
            return false;
        }

        string current = root;
        foreach (string part in fullPath[boundary.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, part);
            if (IsLink(current))
            {
                return false;
            }
            if (!Path.Exists(current))
            {
                break;
            }
        }
        return true;
    }

    public const string GitWriteError = "error: files inside .git are managed by git. Do not change them with file tools; use git commands, and ask the user first.";

    public string? RefuseGitWrite(string fullPath)
    {
        if (SessionData.GetCurrentSessionRiskSet?.SessionMode == SessionMode.Full)
        {
            return null;
        }
        bool isGit = fullPath.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries)
            .Any(part => part.TrimEnd('.', ' ').Equals(".git", PathComparison));
        return isGit ? GitWriteError : null;
    }

    private static bool HasStreamOrShortName(string fullPath)
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }
        string rest = fullPath[(Path.GetPathRoot(fullPath)?.Length ?? 0)..];
        return rest.Contains(':') || rest.Split(Path.DirectorySeparatorChar).Any(IsShortName);
    }

    private static bool IsShortName(string part)
    {
        int tilde = part.IndexOf('~');
        return tilde > 0 && tilde + 1 < part.Length && char.IsAsciiDigit(part[tilde + 1]);
    }

    private bool IsClosedConfig(string fullPath)
    {
        string config = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(SessionData.AppFolder, SessionData.ConfigFolder)));
        if (!fullPath.Equals(config, PathComparison) && !fullPath.StartsWith(config + Path.DirectorySeparatorChar, PathComparison))
        {
            return false;
        }
        string first = fullPath.Length > config.Length ? fullPath[(config.Length + 1)..].Split(Path.DirectorySeparatorChar)[0] : "";
        return !first.Equals("skills", PathComparison) && !first.Equals("temp", PathComparison) && !first.Equals("images", PathComparison);
    }

    public bool IsInsideWorkspace(string relPath)
    {
        bool refused = PathRefused;
        bool blocked = LastPathBlocked;
        bool inside = ResolveInWorkspace(relPath) != null;
        PathRefused = refused;
        LastPathBlocked = blocked;
        return inside;
    }

    public string WithSkillNote(string result, string path)
    {
        return SessionData.Skills.Rescan(SessionData, path) is { } note ? $"{result}\n{note}" : result;
    }

    public bool TargetsGlobalSkills(string relPath, bool orHoldsThem = false)
    {
        if (SessionData.WorkspaceRoot is not { } workspaceRoot)
        {
            return false;
        }
        try
        {
            if (CanonicalPath(Path.GetFullPath(Path.Combine(workspaceRoot, relPath))) is not { } full || RealPath(full) is not { } real)
            {
                return true;
            }
            string[] roots =
            [
                GlobalSkillsRoot, RealPath(GlobalSkillsRoot) ?? GlobalSkillsRoot,
                UserSkillsRoot, RealPath(UserSkillsRoot) ?? UserSkillsRoot
            ];
            return roots.Any(root => new[] { full, real }.Any(path => IsUnder(path, root) || (orHoldsThem && (path.Equals(root, PathComparison) || IsUnder(root, path)))));
        }
        catch (Exception e) when (e is ArgumentException or PathTooLongException)
        {
            return false;
        }
    }

    private static bool IsUnder(string path, string folder)
    {
        return path.StartsWith(Path.EndsInDirectorySeparator(folder) ? folder : folder + Path.DirectorySeparatorChar, PathComparison);
    }

    public static List<string> GetLines(string s)
    {
        var lines = new List<string>();
        if (s.Length == 0)
        {
            return lines;
        }

        s = s.Replace("\r\n", "\n");
        lines.AddRange(s.Split('\n'));
        if (s.EndsWith('\n'))
        {
            lines.RemoveAt(lines.Count - 1);
        }
        return lines;
    }

    public static StringComparison PathComparison => OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;

    public static bool IsLink(string path)
    {
        try
        {
            return new FileInfo(path).LinkTarget is not null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    public bool ContainsWorkspaceRoot(string path)
    {
        if (SessionData.WorkspaceRoot is not { } workspaceRoot)
        {
            return false;
        }

        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(workspaceRoot));
        string? realRoot = RealPath(root);
        if (CanonicalPath(Path.GetFullPath(path)) is not { } canonical)
        {
            return true;
        }
        string? real = RealPath(canonical);
        string[] roots = realRoot != null && realRoot != root ? [root, realRoot] : [root];
        string[] candidates = real != null && real != canonical ? [canonical, real] : [canonical];
        return candidates.Any(candidate => roots.Any(r => r.Equals(candidate, PathComparison) || IsUnder(r, candidate)));
    }
}