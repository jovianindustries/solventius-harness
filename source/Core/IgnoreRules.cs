using System.Text;
using System.Text.RegularExpressions;

namespace SolventiusHarness.Core;

public sealed class IgnoreRules
{
    private static readonly TimeSpan MatchTimeout = TimeSpan.FromMilliseconds(200);
    private readonly List<Rule> _rules = [];

    private sealed record Rule(Regex Pattern, bool Negate, bool DirOnly);

    public int Count => _rules.Count;

    public bool FailClosed { get; set; }

    public List<string> Unusable { get; } = [];

    private bool _lastAddFailed;

    public void AddGitStyle(IEnumerable<string> lines, bool backslashIsSeparator = false)
    {
        foreach (string raw in lines)
        {
            string line = raw.TrimEnd('\r', ' ', '\t');
            if (line.Length == 0 || line.StartsWith('#'))
            {
                continue;
            }
            if (backslashIsSeparator)
            {
                line = line.Replace('\\', '/');
            }
            _lastAddFailed = false;
            AddGitPattern(line, !backslashIsSeparator);
            if (_lastAddFailed)
            {
                Unusable.Add(line);
            }
        }
    }

    public void AddBazaar(IEnumerable<string> lines)
    {
        foreach (string raw in lines)
        {
            string line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#'))
            {
                continue;
            }

            bool negate = false;
            if (line.StartsWith("!!", StringComparison.Ordinal))
            {
                line = line[2..];
            }
            else if (line.StartsWith('!'))
            {
                negate = true;
                line = line[1..];
            }

            if (line.StartsWith("RE:", StringComparison.Ordinal))
            {
                Add($"^(?:{line[3..]})$", negate, false);
                continue;
            }
            if (line.StartsWith("./", StringComparison.Ordinal))
            {
                line = "/" + line[2..];
            }
            AddGitPattern(negate ? "!" + line : line, true);
        }
    }

    public void AddMercurial(IEnumerable<string> lines)
    {
        string syntax = "regexp";
        foreach (string raw in lines)
        {
            string line = StripMercurialComment(raw).Trim();
            if (line.Length == 0)
            {
                continue;
            }

            if (line.StartsWith("syntax:", StringComparison.Ordinal))
            {
                syntax = MercurialKind(line[7..].Trim()) ?? syntax;
                continue;
            }

            string kind = syntax;
            int colon = line.IndexOf(':');
            if (colon > 0 && MercurialKind(line[..colon]) is { } prefixKind)
            {
                kind = prefixKind;
                line = line[(colon + 1)..];
            }

            switch (kind)
            {
                case "regexp":
                    Add(line, false, false);
                    break;
                case "glob":
                    Add($"^(?:.*/)?{GlobBody(line, true)}$", false, false);
                    break;
                case "rootglob":
                    Add($"^{GlobBody(line, true)}$", false, false);
                    break;
                case "path":
                    Add($"^{Regex.Escape(line.Trim('/'))}$", false, false);
                    break;
            }
        }
    }

    public void AddFossil(string text)
    {
        foreach (string part in text.Split([',', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string glob = part.Trim('"', '\'');
            if (glob.Length == 0)
            {
                continue;
            }
            var regex = new StringBuilder("^");
            foreach (char c in glob)
            {
                regex.Append(c switch
                {
                    '*' => ".*",
                    '?' => ".",
                    _ => Regex.Escape(c.ToString())
                });
            }
            Add(regex.Append('$').ToString(), false, false);
        }
    }

    public bool Matches(string relPath, bool isDir)
    {
        return Matches(relPath, isDir, false);
    }

    public bool Matches(string relPath, bool isDir, bool ignored)
    {
        foreach (Rule rule in _rules)
        {
            if (ignored == !rule.Negate || (rule.DirOnly && !isDir))
            {
                continue;
            }
            try
            {
                if (rule.Pattern.IsMatch(relPath))
                {
                    ignored = !rule.Negate;
                }
            }
            catch (RegexMatchTimeoutException)
            {
                if (FailClosed)
                {
                    return true;
                }
            }
        }
        return ignored;
    }

    public bool IsIgnored(string relPath, bool isDir)
    {
        string[] parts = relPath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        for (int i = 1; i < parts.Length; i++)
        {
            if (Matches(string.Join('/', parts[..i]), true))
            {
                return true;
            }
        }
        return parts.Length > 0 && Matches(string.Join('/', parts), isDir);
    }

    private void AddGitPattern(string line, bool backslashEscapes)
    {
        bool negate = false;
        if (line.StartsWith('!'))
        {
            negate = true;
            line = line[1..];
        }
        bool dirOnly = line.EndsWith('/');
        line = line.TrimEnd('/');
        if (line.Length == 0)
        {
            return;
        }

        bool anchored = line.Contains('/');
        line = line.TrimStart('/');
        if (line.Length == 0)
        {
            return;
        }
        Add($"{(anchored ? "^" : "^(?:.*/)?")}{GlobBody(line, backslashEscapes)}$", negate, dirOnly);
    }

    private static string GlobBody(string glob, bool backslashEscapes)
    {
        var regex = new StringBuilder();
        for (int i = 0; i < glob.Length; i++)
        {
            char c = glob[i];
            switch (c)
            {
                case '*' when i + 1 < glob.Length && glob[i + 1] == '*':
                    bool atSegmentStart = i == 0 || glob[i - 1] == '/';
                    i++;
                    if (atSegmentStart && i + 1 < glob.Length && glob[i + 1] == '/')
                    {
                        regex.Append("(?:.*/)?");
                        i++;
                    }
                    else
                    {
                        regex.Append(".*");
                    }
                    break;
                case '*':
                    regex.Append("[^/]*");
                    break;
                case '?':
                    regex.Append("[^/]");
                    break;
                case '[' when i + 2 < glob.Length && glob.IndexOf(']', i + 2) is var end and > 0:
                    regex.Append('[');
                    int start = i + 1;
                    if (glob[start] is '!' or '^')
                    {
                        regex.Append('^');
                        start++;
                    }
                    foreach (char inner in glob[start..end])
                    {
                        regex.Append(inner is '\\' or '[' ? $"\\{inner}" : inner.ToString());
                    }
                    regex.Append(']');
                    i = end;
                    break;
                case '\\' when backslashEscapes && i + 1 < glob.Length:
                    i++;
                    regex.Append(Regex.Escape(glob[i].ToString()));
                    break;
                default:
                    regex.Append(Regex.Escape(c.ToString()));
                    break;
            }
        }
        return regex.ToString();
    }

    private static string StripMercurialComment(string line)
    {
        for (int i = 0; i < line.Length; i++)
        {
            if (line[i] == '#' && (i == 0 || line[i - 1] != '\\'))
            {
                return line[..i].Replace("\\#", "#");
            }
        }
        return line.Replace("\\#", "#");
    }

    private static string? MercurialKind(string name)
    {
        return name switch
        {
            "re" or "regexp" or "relre" => "regexp",
            "glob" or "relglob" => "glob",
            "rootglob" => "rootglob",
            "path" => "path",
            _ => null
        };
    }

    private void Add(string pattern, bool negate, bool dirOnly)
    {
        var options = RegexOptions.CultureInvariant;
        if (!OperatingSystem.IsLinux())
        {
            options |= RegexOptions.IgnoreCase;
        }
        try
        {
            _rules.Add(new Rule(new Regex(pattern, options, MatchTimeout), negate, dirOnly));
        }
        catch (ArgumentException)
        {
            _lastAddFailed = true;
        }
    }
}
