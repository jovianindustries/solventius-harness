namespace SolventiusHarness.Core;

public class GitBranch
{
    private static readonly TimeSpan CheckEvery = TimeSpan.FromSeconds(1);

    private readonly Lock _lock = new();
    private readonly Func<DateTime> _now;
    private string? _workspace;
    private string? _headFile;
    private DateTime _headWrite;
    private DateTime _checkedAt = DateTime.MinValue;
    private string? _branch;

    public GitBranch(Func<DateTime>? now = null)
    {
        _now = now ?? (() => DateTime.UtcNow);
    }

    public string? For(string? workspace)
    {
        if (string.IsNullOrEmpty(workspace))
        {
            return null;
        }

        lock (_lock)
        {
            var now = _now();
            if (workspace == _workspace && now - _checkedAt < CheckEvery)
            {
                return _branch;
            }
            _checkedAt = now;

            try
            {
                if (workspace != _workspace)
                {
                    _workspace = null;
                    _headFile = FindHead(workspace);
                    _workspace = workspace;
                    _headWrite = DateTime.MinValue;
                    _branch = null;
                }
                if (_headFile is null)
                {
                    return null;
                }

                var write = File.GetLastWriteTimeUtc(_headFile);
                if (write != _headWrite)
                {
                    _branch = Read(File.ReadAllText(_headFile));
                    _headWrite = write;
                }
                return _branch;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                _branch = null;
                return null;
            }
        }
    }

    public static string? FindHead(string workspace)
    {
        for (var dir = new DirectoryInfo(workspace); dir is not null; dir = dir.Parent)
        {
            var git = Path.Combine(dir.FullName, ".git");
            if (Directory.Exists(git))
            {
                var head = Path.Combine(git, "HEAD");
                return File.Exists(head) ? head : null;
            }
            if (File.Exists(git))
            {
                var line = File.ReadLines(git).FirstOrDefault()?.Trim() ?? "";
                const string prefix = "gitdir:";
                if (!line.StartsWith(prefix, StringComparison.Ordinal))
                {
                    return null;
                }
                var target = line[prefix.Length..].Trim();
                var gitDir = Path.IsPathRooted(target) ? target : Path.GetFullPath(Path.Combine(dir.FullName, target));
                var head = Path.Combine(gitDir, "HEAD");
                return File.Exists(head) ? head : null;
            }
        }
        return null;
    }

    public static string? Read(string head)
    {
        var line = head.Trim();
        const string prefix = "ref:";
        if (line.StartsWith(prefix, StringComparison.Ordinal))
        {
            var reference = line[prefix.Length..].Trim();
            const string heads = "refs/heads/";
            return reference.StartsWith(heads, StringComparison.Ordinal) ? reference[heads.Length..] : reference;
        }
        return line.Length >= 7 && line.All(Uri.IsHexDigit) ? line[..7] : null;
    }
}
