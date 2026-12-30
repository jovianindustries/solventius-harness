using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

using SolventiusHarness.Core;

namespace SolventiusHarness.Tools;

public class CreateFile : ITool
{
    public Risk Risk { get; } = Risk.Write;
    public string Name => CreateFileDefinition.Function!.Name!;
    public Tool Definition => CreateFileDefinition;

    private static readonly Tool CreateFileDefinition = new()
    {
        Type = "function",
        Function = new FunctionDefinition
        {
            Name = "create_file",
            Description = "Create a file with the given content, or replace the whole content of an existing file. To change part of a file, use edit_file.",
            Parameters = JsonNode
        .Parse(
            """
                    {
                    "type": "object",
                    "properties": {
                        "path":       {"type": "string", "description": "Path relative to the workspace root"},
                        "content":    {"type": "string", "description": "Full content of the file. \"\" creates an empty file"}
                        },
                    "required": ["path", "content"]
                    }
                    """
        )!
        .AsObject(),
        },
    };

    public async Task<string> RunTool(Dictionary<string, JsonElement> args, ToolContext context, CancellationToken ct)
    {
        var toolArgs = new ToolArgs(args);
        var relPath = toolArgs.String("path");
        var content = toolArgs.String("content").Replace("\r\n", "\n");
        if (toolArgs.Error is { } error)
        {
            return error;
        }

        if (context.ResolveInWorkspace(relPath) is not { } path)
        {
            return context.RefusalError;
        }
        if (context.RefuseGitWrite(path) is { } gitError)
        {
            return gitError;
        }
        using var fileLock = await context.SessionData.FileLocks.AcquireAsync(path, ct);

        try
        {
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }

            if (Directory.Exists(path))
            {
                return $"error: {relPath} is a folder";
            }
            int? oldLines = File.Exists(path) ? ToolContext.GetLines(await File.ReadAllTextAsync(path, ct)).Count : null;
            int newLines = ToolContext.GetLines(content).Count;

            await File.WriteAllTextAsync(path, content, new UTF8Encoding(false), ct);
            string done = oldLines is { } was ? $"ok: replaced {relPath} ({was} -> {newLines} lines)" : $"ok: created {relPath} ({newLines} lines)";
            return context.WithSkillNote(done, path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return $"error: {e.Message}";
        }
    }

    public string? Describe(Dictionary<string, JsonElement> args, ToolContext context)
    {
        var toolArgs = new ToolArgs(args);
        var path = toolArgs.String("path");
        var content = toolArgs.String("content");
        if (toolArgs.Error != null)
        {
            return null;
        }
        int lines = ToolContext.GetLines(content).Count;
        return context.ResolveInWorkspace(path) is { } full && File.Exists(full) ? $"replace {path} ({lines} lines)" : $"create {path} ({lines} lines)";
    }
}
