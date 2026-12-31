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
            Description = "Replace one exact occurrence of old_string with new_string, or pass an edits array of {old_string, new_string} pairs to apply several non-overlapping edits atomically in one call. Every old_string must match exactly once, including whitespace and indentation; include surrounding lines to make it unique. Read the file first every time.",
            Parameters = JsonNode
        .Parse(
            """
                    {
                    "type": "object",
                    "properties": {
                        "path":       {"type": "string", "description": "Path relative to the workspace root"},
                        "old_string": {"type": "string", "description": "string to find (single edit)" },
                        "new_string": {"type": "string", "description": "new string to add or replace (single edit). new_string: \"\" deletes" },
                        "edits": {
                            "type": "array",
                            "description": "several non-overlapping edits to apply atomically in one call (use instead of old_string/new_string)",
                            "items": {
                                "type": "object",
                                "properties": {
                                    "old_string": {"type": "string", "description": "string to find"},
                                    "new_string": {"type": "string", "description": "new string to add or replace"}
                                },
                                "required": ["old_string", "new_string"]
                            }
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
        var toolArgs = new ToolArgs(args);
        var relPath = toolArgs.String("path");
        var (edits, multi, editError) = ParseEdits(toolArgs);
        if (toolArgs.Error is { } error)
        {
            return error;
        }
        if (editError is not null)
        {
            return editError;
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

            if (Documents.PlainTextReader.DecodeExact(bytes) is not (string rawText, byte[] bom, Encoding encoding))
            {
                return $"error: {relPath} is not UTF-8 and has no byte order mark (for example Windows-1252). edit_file would damage its other characters, so nothing was changed. Tell the user.";
            }
            var (text, map, crlfCount, lfOnlyCount) = NormalizeWithMap(rawText);

            var matches = new List<(int Start, int Length, string NewText)>(edits.Count);
            int totalOldLines = 0;
            int totalNewLines = 0;
            for (int i = 0; i < edits.Count; i++)
            {
                string oldString = edits[i].OldText.Replace("\r\n", "\n");
                string newString = edits[i].NewText.Replace("\r\n", "\n");
                string label = multi ? $"edits[{i}].old_string" : "old_string";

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
                    return $"error: {label} not found in {relPath}. Re-read the file and copy the text exactly.";
                }
                if (count > 1)
                {
                    return $"error: {label} matches {count} times in {relPath}. Include more surrounding lines.";
                }

                matches.Add((firstPos, oldString.Length, newString));
                totalOldLines += ToolContext.GetLines(oldString).Count;
                totalNewLines += ToolContext.GetLines(newString).Count;
            }

            matches.Sort((a, b) => a.Start.CompareTo(b.Start));
            for (int i = 1; i < matches.Count; i++)
            {
                if (matches[i].Start < matches[i - 1].Start + matches[i - 1].Length)
                {
                    return $"error: edits overlap in {relPath}; combine neighboring changes into one edit.";
                }
            }

            string dominantEol = crlfCount > lfOnlyCount ? "\r\n" : "\n";
            var updated = new StringBuilder(rawText.Length);
            int rawCursor = 0;
            foreach (var (start, length, replacement) in matches)
            {
                int rawStart = map[start];
                int rawEnd = map[start + length];
                updated.Append(rawText, rawCursor, rawStart - rawCursor);
                string eol = LineEndingForSpan(rawText, rawStart, rawEnd, dominantEol);
                updated.Append(eol == "\r\n" ? replacement.Replace("\n", "\r\n") : replacement);
                rawCursor = rawEnd;
            }
            updated.Append(rawText, rawCursor, rawText.Length - rawCursor);

            await File.WriteAllBytesAsync(path, [.. bom, .. encoding.GetBytes(updated.ToString())], ct);

            string editWord = edits.Count == 1 ? "edit" : "edits";
            string summary = multi
                ? $"ok: applied {edits.Count} {editWord} (replaced {totalOldLines} lines with {totalNewLines} lines) in {relPath}"
                : $"ok: replaced {totalOldLines} lines with {totalNewLines} lines in {relPath}";
            return context.WithSkillNote(summary, path);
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
        var (edits, multi, editError) = ParseEdits(toolArgs);
        if (toolArgs.Error != null || editError != null)
        {
            return null;
        }
        int oldLines = edits.Sum(e => ToolContext.GetLines(e.OldText).Count);
        int newLines = edits.Sum(e => ToolContext.GetLines(e.NewText).Count);
        string editWord = edits.Count == 1 ? "edit" : "edits";
        return multi
            ? $"edit {path} ({edits.Count} {editWord}, {oldLines} -> {newLines} lines)"
            : $"edit {path} ({oldLines} -> {newLines} lines)";
    }

    private static (List<(string OldText, string NewText)> Edits, bool Multi, string? Error) ParseEdits(ToolArgs toolArgs)
    {
        if (toolArgs.Has("edits"))
        {
            if (toolArgs.Has("old_string") || toolArgs.Has("new_string"))
            {
                return ([], true, "error: pass either old_string/new_string or edits, not both");
            }
            var items = toolArgs.Array("edits");
            if (toolArgs.Error != null)
            {
                return ([], true, toolArgs.Error);
            }
            if (items.Count == 0)
            {
                return ([], true, "error: edits must not be empty");
            }

            var list = new List<(string, string)>(items.Count);
            for (int i = 0; i < items.Count; i++)
            {
                if (items[i].ValueKind != JsonValueKind.Object)
                {
                    return ([], true, $"error: edits[{i}] must be an object with old_string and new_string");
                }
                if (!items[i].TryGetProperty("old_string", out var oldEl) || oldEl.ValueKind != JsonValueKind.String)
                {
                    return ([], true, $"error: edits[{i}].old_string is required and must be a string");
                }
                if (!items[i].TryGetProperty("new_string", out var newEl) || newEl.ValueKind != JsonValueKind.String)
                {
                    return ([], true, $"error: edits[{i}].new_string is required and must be a string");
                }
                var oldText = oldEl.GetString()!;
                if (oldText.Length == 0)
                {
                    return ([], true, $"error: edits[{i}].old_string must not be empty");
                }
                list.Add((oldText, newEl.GetString()!));
            }
            return (list, true, null);
        }

        string oldString;
        string newString;
        if (!toolArgs.Has("old_string") && toolArgs.Has("new_string"))
        {
            newString = toolArgs.String("new_string");
            oldString = toolArgs.String("old_string");
        }
        else
        {
            oldString = toolArgs.String("old_string");
            newString = toolArgs.String("new_string");
        }
        if (toolArgs.Error != null)
        {
            return ([], false, toolArgs.Error);
        }
        if (oldString.Length == 0)
        {
            return ([], false, "error: old_string must not be empty");
        }
        return ([(oldString, newString)], false, null);
    }

    private static (string Normalized, int[] Map, int CrlfCount, int LfOnlyCount) NormalizeWithMap(string raw)
    {
        var sb = new StringBuilder(raw.Length);
        var map = new List<int>(raw.Length + 1);
        int crlf = 0;
        int lfOnly = 0;
        for (int i = 0; i < raw.Length; i++)
        {
            if (raw[i] == '\r' && i + 1 < raw.Length && raw[i + 1] == '\n')
            {
                map.Add(i);
                sb.Append('\n');
                crlf++;
                i++;
            }
            else
            {
                map.Add(i);
                sb.Append(raw[i]);
                if (raw[i] == '\n')
                {
                    lfOnly++;
                }
            }
        }
        map.Add(raw.Length);
        return (sb.ToString(), [.. map], crlf, lfOnly);
    }

    private static string LineEndingForSpan(string raw, int rawStart, int rawEnd, string dominantEol)
    {
        var span = raw.AsSpan(rawStart, rawEnd - rawStart);
        if (span.Contains("\r\n", StringComparison.Ordinal))
        {
            return "\r\n";
        }
        if (span.Contains('\n'))
        {
            return "\n";
        }
        if (rawEnd < raw.Length)
        {
            if (raw[rawEnd] == '\r' && rawEnd + 1 < raw.Length && raw[rawEnd + 1] == '\n')
            {
                return "\r\n";
            }
            if (raw[rawEnd] == '\n')
            {
                return "\n";
            }
        }
        return dominantEol;
    }
}
