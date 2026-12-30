namespace SolventiusHarness.Tools;

public static class ShellAllowList
{
    private static readonly char[] Forbidden = [';', '&', '|', '<', '>', '`', '$', '(', ')', '{', '}', '\n', '\r', '\0', '\u0085', '\u2028', '\u2029', '\u2018', '\u2019', '\u201A', '\u201B', '\u201C', '\u201D', '\u201E', '\u201F'];

    private static readonly char[] ListForbidden = [':', ',', '~'];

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

    private static bool IsDrive(string word)
    {
        return word.Length >= 2 && char.IsAsciiLetter(word[0]) && word[1] == ':';
    }
}
