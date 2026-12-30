using System.Text.Json;
using System.Text.Json.Nodes;

using SolventiusHarness.Core;
using SolventiusHarness.Documents;
namespace SolventiusHarness.Tools;

public class ReadFile : ITool
{
    public Risk Risk { get; } = Risk.ReadOnly;
    public string Name => ReadFileDefinition.Function!.Name!;
    public Tool Definition => ReadFileDefinition;

    private static readonly Tool ReadFileDefinition = new()
    {
        Type = "function",
        Function = new()
        {
            Name = "read_file",
            Description = "read a specified file from disk; also returns the text of .pdf, .docx, .xlsx, .odt and .ods files",
            Parameters = JsonNode
        .Parse(
            """
                    {
                    "type": "object",
                    "properties": {
                        "path":       {"type": "string",  "description": "Path relative to the workspace root"},
                        "start_line": {"type": "integer", "description": "First line to return, 1-based. Default 1"},
                        "end_line":   {"type": "integer", "description": "Last line to return. Default: end of file"},
                        "show":       {"type": "boolean", "description": "true when the user asked to see the content; the user then sees the whole result, so do not repeat it in your reply"}
                        },
                    "required": ["path"]
                    }
                    """
        )!
        .AsObject(),
        },
    };

    public Task<string> RunTool(Dictionary<string, JsonElement> args, ToolContext context, CancellationToken ct)
    {
        return Task.Run(() => Run(args, context), ct).WaitAsync(ct);
    }

    private static string Run(Dictionary<string, JsonElement> args, ToolContext context)
    {
        var toolArgs = new ToolArgs(args);
        var relPath = toolArgs.String("path");
        int start = Math.Max(toolArgs.Int("start_line", 1), 1);
        int end = toolArgs.Int("end_line", int.MaxValue);
        toolArgs.Bool("show", false);
        if (toolArgs.Error is { } error)
        {
            return error;
        }

        if (context.ResolveInWorkspace(relPath) is not { } path)
        {
            return context.RefusalError;
        }

        if (!File.Exists(path))
        {
            return $"error: file is missing at {relPath}";
        }

        var (text, readError) = DocumentReaders.Read(path);
        if (text is null)
        {
            return $"error: {readError}";
        }

        if (end < start)
        {
            return $"error: end_line ({end}) must be greater than or equal to start_line ({start})";
        }
        var lines = text.Split('\n');
        end = Math.Min(end, lines.Length);
        if (start > lines.Length)
        {
            return $"ok: {relPath} has {lines.Length} lines; nothing at start_line {start}";
        }
        int maxChars = context.ReadFileMaxChars;
        var shown = new List<string>();
        int chars = 0;
        for (int i = start - 1; i < end; i++)
        {
            if (shown.Count == 0 && lines[i].Length > maxChars)
            {
                string next = i + 1 < lines.Length ? $" Read on with start_line={i + 2}" : "";
                return lines[i][..maxChars] + $"\n[line {i + 1} has {lines[i].Length} chars; showing the first {maxChars}. File has {lines.Length} lines.{next}]";
            }

            if (shown.Count > 0 && chars + lines[i].Length + 1 > maxChars)
            {
                int last = start + shown.Count - 1;
                return string.Join("\n", shown) + $"\n[file has {lines.Length} lines; showing {start}-{last}. Read on with start_line={last + 1}]";
            }
            shown.Add(lines[i]);
            chars += lines[i].Length + 1;
        }
        return string.Join("\n", shown);
    }
}
