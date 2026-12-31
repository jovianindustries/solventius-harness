namespace SolventiusHarness.Tools;

public static class ShellAllowList
{
    private static readonly char[] Forbidden = [';', '&', '|', '<', '>', '`', '$', '(', ')', '{', '}', '\n', '\r', '\0', '\u0085', '\u2028', '\u2029', '\u2018', '\u2019', '\u201A', '\u201B', '\u201C', '\u201D', '\u201E', '\u201F'];

    private static readonly char[] ListForbidden = [':', ',', '~', '*', '?', '[', ']'];

    private static readonly HashSet<string> Listers = new(StringComparer.OrdinalIgnoreCase)
    {
        "ls", "dir", "pwd", "Get-ChildItem", "gci", "Get-Location"
    };

    private static readonly HashSet<string> GitReaders = new(StringComparer.OrdinalIgnoreCase)
    {
        "status", "diff", "log", "show"
    };

    private static readonly HashSet<string> GitBranchArguments = new(StringComparer.Ordinal)
    {
        "-a", "-r", "-v", "-vv", "--all", "--remotes", "--list", "--show-current"
    };

    private static readonly string[] GitForbiddenLongOptions = ["--output", "--ext-diff", "--textconv", "--no-index"];

    private static readonly HashSet<string> VersionQueries = new(StringComparer.OrdinalIgnoreCase)
    {
        "git --version", "dotnet --info", "dotnet --version", "dotnet --list-sdks", "dotnet --list-runtimes"
    };

    public static bool IsReadOnly(string command, Func<string, bool>? insideWorkspace = null)
    {
        return IsReadOnly(command, insideWorkspace, OperatingSystem.IsWindows());
    }

    public static bool IsReadOnly(string command, Func<string, bool>? insideWorkspace, bool isWindows)
    {
        if (string.IsNullOrWhiteSpace(command) || command.IndexOfAny(Forbidden) >= 0)
        {
            return false;
        }
        if (!isWindows && command.Contains('\\'))
        {
            return false;
        }

        if (SplitWords(command) is not { Length: > 0 } words)
        {
            return false;
        }
        if (VersionQueries.Contains(string.Join(' ', words)))
        {
            return true;
        }
        if (Listers.Contains(words[0]))
        {
            return words[1..].All(w => IsListArgument(w, insideWorkspace));
        }
        if (!words[0].Equals("git", StringComparison.OrdinalIgnoreCase) || words.Length < 2)
        {
            return false;
        }

        string[] rest = words[2..];
        if (words[1].Equals("branch", StringComparison.OrdinalIgnoreCase))
        {
            return rest.All(GitBranchArguments.Contains);
        }
        return GitReaders.Contains(words[1]) && rest.All(w => IsGitArgument(w, insideWorkspace));
    }

    private static string[]? SplitWords(string command)
    {
        var words = new List<string>();
        int i = 0;
        while (i < command.Length)
        {
            while (i < command.Length && command[i] is ' ' or '\t')
            {
                i++;
            }
            if (i >= command.Length)
            {
                break;
            }
            if (command[i] is '"' or '\'')
            {
                char quote = command[i++];
                int start = i;
                while (i < command.Length && command[i] != quote)
                {
                    if (command[i] is '"' or '\'')
                    {
                        return null;
                    }
                    i++;
                }
                if (i >= command.Length || i == start)
                {
                    return null;
                }
                words.Add(command[start..i]);
                i++;
                if (i < command.Length && command[i] is not (' ' or '\t'))
                {
                    return null;
                }
            }
            else
            {
                int start = i;
                while (i < command.Length && command[i] is not (' ' or '\t'))
                {
                    if (command[i] is '"' or '\'')
                    {
                        return null;
                    }
                    i++;
                }
                words.Add(command[start..i]);
            }
        }
        return [.. words];
    }

    private static bool IsListArgument(string word, Func<string, bool>? insideWorkspace)
    {
        if (word.IndexOfAny(ListForbidden) >= 0)
        {
            return false;
        }
        return word.StartsWith('-') || IsWorkspacePath(word, insideWorkspace);
    }

    private static bool IsGitArgument(string word, Func<string, bool>? insideWorkspace)
    {
        if (word.StartsWith("--", StringComparison.Ordinal))
        {
            string name = word.Split('=')[0];
            return name == "--" || !GitForbiddenLongOptions.Any(o => o.StartsWith(name, StringComparison.OrdinalIgnoreCase) || name.StartsWith(o, StringComparison.OrdinalIgnoreCase));
        }
        if (word.StartsWith('-'))
        {
            return !word.StartsWith("-o", StringComparison.OrdinalIgnoreCase);
        }
        if (word.StartsWith('~') || IsDrive(word))
        {
            return false;
        }
        if (word.StartsWith(':'))
        {
            string rest = word[1..];
            if (rest.Length >= 2 && rest[0] is >= '0' and <= '3' && rest[1] == ':')
            {
                rest = rest[2..];
            }
            return rest.Length > 0 && IsWorkspacePath(rest, insideWorkspace);
        }
        int colon = word.IndexOf(':');
        return colon > 0 ? word[(colon + 1)..] is { Length: > 0 } after && IsWorkspacePath(after, insideWorkspace) : IsWorkspacePath(word, insideWorkspace);
    }

    private static bool IsWorkspacePath(string word, Func<string, bool>? insideWorkspace)
    {
        return !IsRootedOrClimbing(word) && (insideWorkspace == null || insideWorkspace(word));
    }

    private static bool IsRootedOrClimbing(string word)
    {
        return word.StartsWith('/') || word.StartsWith('\\') || IsDrive(word) || word.Split('/', '\\').Contains("..");
    }

    private static readonly HashSet<string> SafeGitConfigKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "repositoryformatversion", "filemode", "bare", "logallrefupdates", "symlinks", "ignorecase",
        "autocrlf", "eol", "safecrlf", "longpaths", "precomposeunicode", "quotepath",
        "url", "fetch", "pushurl", "remote", "merge", "rebase", "prune", "autosetupremote",
        "defaultbranch", "pushdefault", "autosetupmerge", "autosetuprebase", "ff",
        "name", "email", "description", "renames", "algorithm", "colormoved", "mnemonicprefix",
        "vscode-merge-base", "gk-last-accessed", "gk-last-modified", "gh-resolved"
    };

    public static bool IsGitReadCommand(string command)
    {
        return SplitWords(command) is { Length: >= 2 } words
            && words[0].Equals("git", StringComparison.OrdinalIgnoreCase)
            && (words[1].Equals("branch", StringComparison.OrdinalIgnoreCase) || GitReaders.Contains(words[1]));
    }

    public static bool IsGitContentCommand(string command)
    {
        return SplitWords(command) is { Length: >= 2 } words
            && words[0].Equals("git", StringComparison.OrdinalIgnoreCase)
            && GitReaders.Contains(words[1]);
    }

    public static bool HasSafeGitConfig(string? workspaceRoot)
    {
        if (string.IsNullOrWhiteSpace(workspaceRoot))
        {
            return true;
        }
        try
        {
            string? dir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(workspaceRoot));
            while (!string.IsNullOrEmpty(dir))
            {
                string gitPath = Path.Combine(dir, ".git");
                if (File.Exists(gitPath))
                {
                    return false;
                }
                if (Directory.Exists(gitPath))
                {
                    if (ToolContext.IsLink(gitPath))
                    {
                        return false;
                    }
                    string configPath = Path.Combine(gitPath, "config");
                    if (!File.Exists(configPath) || ToolContext.IsLink(configPath))
                    {
                        return false;
                    }
                    return IsSafeGitConfigText(File.ReadAllText(configPath));
                }
                dir = Path.GetDirectoryName(dir);
            }
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    public static bool IsSafeGitConfigText(string text)
    {
        string section = "";
        foreach (string raw in text.Replace("\r\n", "\n").Split('\n'))
        {
            string line = raw.Trim();
            if (line.Length == 0 || line[0] is '#' or ';')
            {
                continue;
            }
            if (line[0] == '[')
            {
                int close = line.IndexOf(']');
                if (close < 0)
                {
                    return false;
                }
                section = line[1..close].Trim();
                string sectionName = section.Split([' ', '\t', '"'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
                if (sectionName.Equals("include", StringComparison.OrdinalIgnoreCase)
                    || sectionName.Equals("includeif", StringComparison.OrdinalIgnoreCase)
                    || sectionName.Equals("alias", StringComparison.OrdinalIgnoreCase)
                    || sectionName.Equals("filter", StringComparison.OrdinalIgnoreCase)
                    || sectionName.Equals("credential", StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
                continue;
            }
            int eq = line.IndexOf('=');
            string key = (eq >= 0 ? line[..eq] : line).Trim();
            if (key.Length == 0 || !SafeGitConfigKeys.Contains(key))
            {
                return false;
            }
        }
        return true;
    }

    private static bool IsDrive(string word)
    {
        return word.Length >= 2 && char.IsAsciiLetter(word[0]) && word[1] == ':';
    }
}
