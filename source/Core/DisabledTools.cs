using SolventiusHarness.Mcp;

namespace SolventiusHarness.Core;

public sealed class DisabledTools
{
    public const string FileName = ".toolsignore";

    private readonly Lock _lock = new();
    private readonly HashSet<string> _names = new(StringComparer.OrdinalIgnoreCase);
    private int _version;

    public int Version => Volatile.Read(ref _version);

    public static string PathIn(string workspaceRoot)
    {
        return Path.Combine(workspaceRoot, AppFolder.ConfigFolder, FileName);
    }

    public bool Contains(string name)
    {
        lock (_lock)
        {
            return _names.Contains(name);
        }
    }

    public List<string> Sorted()
    {
        lock (_lock)
        {
            return [.. _names.Order(StringComparer.OrdinalIgnoreCase)];
        }
    }

    public string? Load(string? workspaceRoot)
    {
        List<string> names = [];
        string? problem = null;
        if (workspaceRoot != null)
        {
            string path = PathIn(workspaceRoot);
            try
            {
                if (File.Exists(path))
                {
                    names = [.. File.ReadAllLines(path).Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith('#'))];
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                problem = $"Could not read {path}: {e.Message}. No tool is turned off.";
            }
        }
        lock (_lock)
        {
            _names.Clear();
            _names.UnionWith(names);
            _version++;
        }
        return problem;
    }

    public string? Set(string workspaceRoot, IEnumerable<string> names, bool disabled)
    {
        List<string> saved;
        lock (_lock)
        {
            foreach (string name in names)
            {
                if (disabled)
                {
                    _names.Add(name);
                }
                else
                {
                    _names.Remove(name);
                }
            }
            _version++;
            saved = [.. _names.Order(StringComparer.OrdinalIgnoreCase)];
        }
        string path = PathIn(workspaceRoot);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllLines(path, saved);
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return $"Could not save {path}: {e.Message}. The change lasts until solv closes.";
        }
    }

    public static McpServerState? ServerOf(string name, IReadOnlyList<McpServerState> servers)
    {
        return servers.Where(s => name.StartsWith(s.Name + "__", StringComparison.OrdinalIgnoreCase)).MaxBy(s => s.Name.Length);
    }

    public static string? ServerPrefix(string name, IReadOnlyList<McpServerState> servers)
    {
        if (ServerOf(name, servers) is { } server)
        {
            return server.Name;
        }
        int split = name.IndexOf("__", StringComparison.Ordinal);
        return split > 0 ? name[..split] : null;
    }

    public static List<string> StartLines(IReadOnlyList<string> disabled, IReadOnlyCollection<string> builtIn, IReadOnlyList<McpServerState> servers)
    {
        var known = builtIn.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var local = disabled.Where(n => known.Contains(n) || ServerPrefix(n, servers) == null)
            .Select(n => known.Contains(n) ? n : $"{n} (unknown)")
            .ToList();
        var remote = disabled.Where(n => !known.Contains(n) && ServerPrefix(n, servers) != null)
            .GroupBy(n => ServerPrefix(n, servers)!, StringComparer.OrdinalIgnoreCase)
            .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
            .Select(g => servers.FirstOrDefault(s => s.Name.Equals(g.Key, StringComparison.OrdinalIgnoreCase)) is { Status: McpStatus.Connected }
                ? $"{g.Key} ({g.Count()})"
                : $"{g.Key} ({g.Count()}, not connected)")
            .ToList();
        List<string> lines = [];
        if (local.Count > 0)
        {
            lines.Add($"Disabled tools: {string.Join(", ", local)}");
        }
        if (remote.Count > 0)
        {
            lines.Add($"Disabled MCP tools: {string.Join(", ", remote)}");
        }
        return lines;
    }

    public static string Listing(IReadOnlyList<string> disabled, IReadOnlyCollection<string> builtIn, IReadOnlyList<McpServerState> servers, string? path)
    {
        var off = disabled.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var shown = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        List<string> lines = ["Tools (✓ = on, · = off). /tools off <name> or /tools on <name> changes them for this workspace.", "Built-in:"];
        foreach (string name in builtIn)
        {
            lines.Add($"  {(off.Contains(name) ? "·" : "✓")} {name}");
            shown.Add(name);
        }
        foreach (var server in servers.Where(s => s.Tools.Count > 0))
        {
            lines.Add($"MCP {server.Name}{(server.Status == McpStatus.Connected ? "" : " (not connected)")}:");
            foreach (var tool in server.Tools)
            {
                lines.Add($"  {(off.Contains(tool.Name) ? "·" : "✓")} {tool.Name}");
                shown.Add(tool.Name);
            }
        }
        var missing = disabled.Where(n => !shown.Contains(n)).ToList();
        if (missing.Count > 0)
        {
            lines.Add("Off, but not found now (server not connected, or unknown name):");
            lines.AddRange(missing.Select(n => $"  · {n}"));
        }
        if (path != null)
        {
            lines.Add($"Saved in {path}");
        }
        return string.Join("\n", lines);
    }
}
