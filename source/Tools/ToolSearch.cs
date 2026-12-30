using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

using SolventiusHarness.Core;

namespace SolventiusHarness.Tools;

public sealed class DeferredTools
{
    private readonly Lock _lock = new();
    private readonly HashSet<string> _loaded = new(StringComparer.Ordinal);
    private readonly List<string> _order = [];
    private IReadOnlyList<ITool> _candidates = [];
    private bool _changed;

    public IReadOnlyList<string> LoadedOrder
    {
        get
        {
            lock (_lock)
            {
                return [.. _order];
            }
        }
    }

    public IReadOnlyList<ITool> Candidates
    {
        get
        {
            lock (_lock)
            {
                return _candidates;
            }
        }
        set
        {
            lock (_lock)
            {
                _candidates = value;
            }
        }
    }

    public bool IsLoaded(string name)
    {
        lock (_lock)
        {
            return _loaded.Contains(name);
        }
    }

    public List<string> Load(IEnumerable<string> names)
    {
        var added = new List<string>();
        lock (_lock)
        {
            foreach (var name in names)
            {
                if (_loaded.Add(name))
                {
                    _order.Add(name);
                    added.Add(name);
                    _changed = true;
                }
            }
        }
        return added;
    }

    public void Clear()
    {
        lock (_lock)
        {
            _changed |= _loaded.Count > 0;
            _loaded.Clear();
            _order.Clear();
        }
    }

    public bool TakeChanged()
    {
        lock (_lock)
        {
            bool changed = _changed;
            _changed = false;
            return changed;
        }
    }
}

public class ToolSearch : ITool
{
    private const int DefaultResults = 5;
    private const int MaxResults = 20;
    private const int MaxListed = 200;
    private const int LineChars = 120;

    public Risk Risk { get; } = Risk.ReadOnly;
    public const string ToolName = "tool_search";

    public string Name => ToolName;
    public Tool Definition => DefinitionFor([]);

    public static IReadOnlyList<ITool> Deferred(IReadOnlyList<ITool> builtIn, IReadOnlyList<ITool> mcp, int deferAbove)
    {
        if (deferAbove <= 0)
        {
            return [];
        }
        return [.. builtIn.Where(t => t is Cron or ReportFindings), .. mcp.Count > deferAbove ? mcp : []];
    }

    public static Tool DefinitionFor(IReadOnlyList<ITool> deferred)
    {
        var text = new StringBuilder("Load tools that are listed here by name only, so you can call them. Use \"select:name1,name2\" for exact names, or keywords. Loaded tools stay available until the conversation is cleared.");
        if (deferred.Count > 0)
        {
            text.Append("\nTools you can load:");
            foreach (var tool in deferred.Take(MaxListed))
            {
                text.Append($"\n- {tool.Name}: {FirstSentence(tool.Definition.Function?.Description ?? "")}");
            }
            if (deferred.Count > MaxListed)
            {
                text.Append($"\n… and {deferred.Count - MaxListed} more: search with keywords.");
            }
        }
        return new Tool
        {
            Type = "function",
            Function = new()
            {
                Name = "tool_search",
                Description = text.ToString(),
                Parameters = JsonNode
        .Parse(
            """
                    {
                    "type": "object",
                    "properties": {
                        "query":       {"type": "string",  "description": "\"select:name1,name2\" for exact names, or keywords"},
                        "max_results": {"type": "integer", "description": "Most tools to load for a keyword search. Default 5"}
                        },
                    "required": ["query"]
                    }
                    """
        )!
        .AsObject(),
            },
        };
    }

    public async Task<string> RunTool(Dictionary<string, JsonElement> args, ToolContext context, CancellationToken ct)
    {
        await Task.Yield();
        var toolArgs = new ToolArgs(args);
        var query = toolArgs.String("query").Trim();
        var maxResults = toolArgs.Int("max_results", DefaultResults);
        if (toolArgs.Error is { } error)
        {
            return error;
        }
        if (query.Length == 0)
        {
            return "error: query must not be empty";
        }

        var state = context.SessionData.DeferredTools;
        var candidates = state.Candidates.Where(t => !context.SessionData.ToolRemoved(t)).ToList();
        if (candidates.Count == 0)
        {
            return "error: there are no tools to load; every tool is already available";
        }

        List<ITool> found;
        var missing = new List<string>();
        if (query.StartsWith("select:", StringComparison.OrdinalIgnoreCase))
        {
            found = [];
            foreach (var name in query["select:".Length..].Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            {
                if (candidates.FirstOrDefault(t => t.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } tool)
                {
                    if (found.All(existing => existing.Name != tool.Name))
                    {
                        found.Add(tool);
                    }
                }
                else
                {
                    missing.Add(name);
                }
            }
        }
        else
        {
            found = Rank(candidates, query).Take(Math.Clamp(maxResults, 1, MaxResults)).ToList();
        }

        if (found.Count == 0)
        {
            return missing.Count > 0
                ? $"error: no loadable tool named {string.Join(", ", missing)}. The tool_search description lists them."
                : $"no tools match \"{query}\". Try other keywords, or select: with a name from the tool_search description.";
        }

        var added = state.Load(found.Select(t => t.Name));
        var addedSet = added.ToHashSet(StringComparer.Ordinal);
        var already = found.Select(t => t.Name).Where(name => !addedSet.Contains(name)).ToList();
        var result = new StringBuilder();
        if (added.Count > 0)
        {
            result.Append($"ok: loaded {added.Count} tool(s): {string.Join(", ", added)}");
            if (already.Count > 0)
            {
                result.Append($"; already loaded: {string.Join(", ", already)}");
            }
            result.Append("; call them from your next step");
        }
        else
        {
            result.Append($"ok: already loaded: {string.Join(", ", already)}; call them from your next step");
        }
        if (missing.Count > 0)
        {
            result.Append($"\nnot found: {string.Join(", ", missing)}");
        }
        return result.ToString();
    }

    private static IEnumerable<ITool> Rank(IReadOnlyList<ITool> candidates, string query)
    {
        var words = query.ToLowerInvariant().Split([' ', ',', '_', '-', '.'], StringSplitOptions.RemoveEmptyEntries);
        return candidates
            .Select(tool => (Tool: tool, Score: Score(tool, words)))
            .Where(t => t.Score > 0)
            .OrderByDescending(t => t.Score)
            .ThenBy(t => t.Tool.Name, StringComparer.Ordinal)
            .Select(t => t.Tool);
    }

    private static int Score(ITool tool, string[] words)
    {
        string name = tool.Name.ToLowerInvariant();
        string description = (tool.Definition.Function?.Description ?? "").ToLowerInvariant();
        int score = 0;
        foreach (var word in words)
        {
            if (name.Contains(word, StringComparison.Ordinal))
            {
                score += 10;
            }
            if (description.Contains(word, StringComparison.Ordinal))
            {
                score += 1;
            }
        }
        return score;
    }

    private static string FirstSentence(string text)
    {
        var line = text.Split('\n')[0].Trim();
        int end = line.IndexOf(". ", StringComparison.Ordinal);
        if (end > 0)
        {
            line = line[..(end + 1)];
        }
        return line.Length > LineChars ? line[..LineChars] + "…" : line;
    }
}
