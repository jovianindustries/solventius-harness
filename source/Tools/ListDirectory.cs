using System.Text.Json;
using System.Text.Json.Nodes;

using SolventiusHarness.Core;

namespace SolventiusHarness.Tools;

public class ListDirectory : ITool
{
    public Risk Risk { get; } = Risk.ReadOnly;
    public string Name => ListDirectoryDefinition.Function!.Name!;
    public Tool Definition => ListDirectoryDefinition;

    private static readonly Tool ListDirectoryDefinition = new()
    {
        Type = "function",
        Function = new()
        {
            Name = "list_dir",
            Description = "list a specified folder from disk",
            Parameters = JsonNode
        .Parse(
            """
                    {
                    "type": "object",
                    "properties": {
                        "path": {
                            "type": "string",
                            "description": "Path relative to the workspace root"
                            }
                        },
                    "required": ["path"]
                    }
                    """
        )!
        .AsObject(),
        },
    };

    public async Task<string> RunTool(Dictionary<string, JsonElement> args, ToolContext context, CancellationToken ct)
    {
        await Task.Yield();
        const int maxEntries = 200;
        var toolArgs = new ToolArgs(args);
        var relPath = toolArgs.String("path");
        if (toolArgs.Error is { } error)
        {
            return error;
        }

        if (context.ResolveInWorkspace(relPath) is not { } path)
        {
            return context.RefusalError;
        }

        if (!Directory.Exists(path))
        {
            return $"error: folder is missing at {relPath}";
        }

        string[] rawEntries;
        try
        {
            rawEntries = Directory.GetFileSystemEntries(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return $"error: {e.Message}";
        }

        WorkspaceIgnores? ignores = context.Ignores;
        string Rel(string e) => Path.GetRelativePath(context.SessionData.WorkspaceRoot!, e).Replace('\\', '/');
        var entries = rawEntries
            .Where(e => ignores == null || !ignores.Blocked.Matches(Rel(e), Directory.Exists(e)))
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var lines = entries.Take(maxEntries).Select(e =>
        {
            var rel = Rel(e);
            try
            {
                bool skipped = ignores?.IsSkipped(rel, true) ?? Filters.Ignored.Contains(Path.GetFileName(e));
                return !Directory.Exists(e) ? rel : skipped ? $"{rel}/ (skipped)" : $"{rel}/";
            }
            catch
            {
                return rel;
            }
        });

        var result = entries.Count == 0 ? "(empty directory)" : string.Join("\n", lines);
        if (entries.Count > maxEntries)
        {
            result += $"\n… {entries.Count - maxEntries} more entries not shown. List a subdirectory to narrow down.";
        }

        return result;
    }
}
