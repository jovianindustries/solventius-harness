using System.Text.Json;
using System.Text.Json.Nodes;

using SolventiusHarness.Core;

namespace SolventiusHarness.Tools;

public class Memory : ITool
{
    public const string NoScopeError = "error: the user did not say where to keep this memory. Ask the user with ask_user_question: global (every workspace on this computer) or workspace (only this workspace). Then call memory again with that scope.";

    public Risk Risk { get; } = Risk.Write;
    public string Name => MemoryDefinition.Function!.Name!;
    public Tool Definition => MemoryDefinition;

    private static readonly Tool MemoryDefinition = new()
    {
        Type = "function",
        Function = new FunctionDefinition
        {
            Name = "memory",
            Description = "Keep facts across sessions. save: store a memory (same title = update it). read: show a memory file named in the memory index. forget: delete a memory. scope global = every workspace on this computer, workspace = only this workspace. Save only when the user asks you to remember something; if the user did not say global or workspace, ask first.",
            Parameters = JsonNode
        .Parse(
            """
                    {
                    "type": "object",
                    "properties": {
                        "action": {"type": "string", "enum": ["save", "read", "forget"]},
                        "scope":  {"type": "string", "enum": ["global", "workspace"], "description": "Where the memory lives. Ask the user before a save when they did not say"},
                        "title":  {"type": "string", "description": "save / forget: short one-line title. read: the title to show"},
                        "text":   {"type": "string", "description": "save: the memory, short and self-contained"},
                        "file":   {"type": "string", "description": "read: a file name from the memory index, like memories-1.md"}
                        },
                    "required": ["action"]
                    }
                    """
        )!
        .AsObject(),
        },
    };

    public static bool IsReadOnly(Dictionary<string, JsonElement> args)
    {
        var toolArgs = new ToolArgs(args);
        var action = toolArgs.String("action");
        return toolArgs.Error == null && action == "read";
    }

    public static MemoryScope? ScopeOf(string scope) => scope.Trim().ToLowerInvariant() switch
    {
        "global" => MemoryScope.Global,
        "workspace" => MemoryScope.Workspace,
        _ => null
    };

    public async Task<string> RunTool(Dictionary<string, JsonElement> args, ToolContext context, CancellationToken ct)
    {
        if (!context.Settings.UserSettings.Memory)
        {
            return "error: memory is turned off in settings (memory: false).";
        }
        var toolArgs = new ToolArgs(args);
        var action = toolArgs.String("action");
        var scopeText = toolArgs.OptionalString("scope", "");
        var title = toolArgs.OptionalString("title", "").Trim();
        var text = toolArgs.OptionalString("text", "");
        var file = toolArgs.OptionalString("file", "").Trim();
        if (toolArgs.Error is { } error)
        {
            return error;
        }
        if (action is not ("save" or "read" or "forget"))
        {
            return "error: action must be save, read or forget";
        }
        if (ScopeOf(scopeText) is not { } scope)
        {
            return action == "save" ? NoScopeError : "error: scope must be global or workspace; the memory index in the system prompt says which";
        }

        var folder = MemoryStore.Folder(context.SessionData, scope);
        using var folderLock = await context.SessionData.FileLocks.AcquireAsync(Path.Combine(folder, MemoryStore.IndexFile), ct);
        try
        {
            switch (action)
            {
                case "save":
                    if (MemoryStore.TitleError(title) is { } titleError)
                    {
                        return titleError;
                    }
                    if (string.IsNullOrWhiteSpace(text))
                    {
                        return "error: text is empty. Put the memory in text.";
                    }
                    return MemoryStore.Save(folder, title, text.Replace("\r\n", "\n"), context.Settings.UserSettings.MemoryFileTokens);
                case "forget":
                    return string.IsNullOrEmpty(title) ? "error: give the title of the memory to forget" : MemoryStore.Forget(folder, title);
                default:
                    return MemoryStore.Read(folder, file, title);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return $"error: could not {action} the memory in {folder}: {e.Message}";
        }
    }

    public string? Describe(Dictionary<string, JsonElement> args, ToolContext context)
    {
        var toolArgs = new ToolArgs(args);
        var action = toolArgs.String("action");
        var scope = toolArgs.OptionalString("scope", "");
        var title = toolArgs.OptionalString("title", "");
        var text = toolArgs.OptionalString("text", "");
        var file = toolArgs.OptionalString("file", "");
        if (toolArgs.Error != null)
        {
            return null;
        }
        return action switch
        {
            "save" => $"save a {scope} memory: {title}\n{text}",
            "forget" => $"forget the {scope} memory: {title}",
            _ => $"read {scope} memory {(string.IsNullOrEmpty(title) ? file : title)}"
        };
    }
}
