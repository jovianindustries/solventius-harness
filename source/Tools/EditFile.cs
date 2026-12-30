using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

using SolventiusHarness.Core;

namespace SolventiusHarness.Tools;

public class EditFile : ITool
{
    public Risk Risk { get; } = Risk.Write;
    public string Name => EditFileDefinition.Function!.Name!;
    public Tool Definition => EditFileDefinition;

    private static readonly Tool EditFileDefinition = new()
    {
        Type = "function",
        Function = new()
        {
            Name = "edit_file",
            Description = "Replace one exact occurrence of old_string with new_string. old_string must match exactly once, including whitespace and indentation; include surrounding lines to make it unique. Read the file first every time.",
            Parameters = JsonNode
        .Parse(
            """
                    {
                    "type": "object",
                    "properties": {
                        "path":       {"type": "string", "description": "Path relative to the workspace root"},
                        "old_string": {"type": "string", "description": "string to find" },
                        "new_string": {"type": "string", "description": "new string to add or replace. new_string: \"\" deletes" }
                        },
                    "required": ["path", "old_string", "new_string"]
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
        var oldString = toolArgs.String("old_string");
        var newString = toolArgs.String("new_string");
        if (toolArgs.Error is { } error)
        {
            return error;
        }

        if (oldString.Length == 0)
        {
            return "error: old_string must not be empty";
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

        if (!File.Exists(path))
        {
            return $"error: file is missing at {relPath}";
        }

        try
        {
            var bytes = await File.ReadAllBytesAsync(path, ct);

            if (Documents.PlainTextReader.DecodeExact(bytes) is not (string text, byte[] bom, Encoding encoding))
            {
                return $"error: {relPath} is not UTF-8 and has no byte order mark (for example Windows-1252). edit_file would damage its other characters, so nothing was changed. Tell the user.";
            }
            var hasCrlf = text.Contains("\r\n");

            text = text.Replace("\r\n", "\n");
            oldString = oldString.Replace("\r\n", "\n");
            newString = newString.Replace("\r\n", "\n");

            int count = 0;
            int textPos = text.IndexOf(oldString, 0, StringComparison.Ordinal);
            int firstPos = textPos;
            while (textPos != -1)
            {
                count++;
                textPos = text.IndexOf(oldString, textPos + 1, StringComparison.Ordinal);
            }

            if (count == 0)
            {
                return $"error: old_string not found in {relPath}. Re-read the file and copy the text exactly.";
            }

            if (count > 1)
            {
                return $"error: old_string matches {count} times in {relPath}. Include more surrounding lines.";
            }

            text = text[..firstPos] + newString + text[(firstPos + oldString.Length)..];

            if (hasCrlf)
            {
                text = text.Replace("\n", "\r\n");
            }

            await File.WriteAllBytesAsync(path, [.. bom, .. encoding.GetBytes(text)], ct);

            return context.WithSkillNote($"ok: replaced {ToolContext.GetLines(oldString).Count} lines with {ToolContext.GetLines(newString).Count} lines in {relPath}", path);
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
        var oldString = toolArgs.String("old_string");
        var newString = toolArgs.String("new_string");
        if (toolArgs.Error != null)
        {
            return null;
        }
        return $"edit {path} ({ToolContext.GetLines(oldString).Count} -> {ToolContext.GetLines(newString).Count} lines)";
    }
}
