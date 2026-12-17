using System.Buffers;
using System.Text;
using System.Text.Json;

namespace SolventiusHarness.Web;

public enum WebInput
{
    None,
    Text,
    Pick
}

public sealed record WebCommand(string Command, string Group, string Label, string Hint, WebInput Input = WebInput.None, string? Prompt = null,
    bool Optional = false, bool FreeText = false, string? Confirm = null, bool WhileBusy = false, IReadOnlyList<(string Value, string Label)>? Choices = null);

public static class WebCommands
{
    public static readonly IReadOnlyList<WebCommand> All =
    [
        new(Commands.Clear, "Conversation", "New conversation", "Clear the conversation and start fresh",
            Confirm: "Start a new conversation? The current one stays saved: \"Open a saved conversation\" brings it back."),
        new(Commands.Resume, "Conversation", "Open a saved conversation", "Switch to a conversation you had before", WebInput.Pick, "Pick a conversation"),
        new(Commands.Continue, "Conversation", "Continue the last conversation", "Switch to the most recent saved conversation"),
        new(Commands.DeleteSession, "Conversation", "Delete a saved conversation", "Remove its file for good (not the open one)", WebInput.Pick, "Pick a conversation to delete",
            Confirm: "Delete this saved conversation? This cannot be undone."),
        new(Commands.Compact, "Conversation", "Shorten the conversation", "Summarize it to free space for the model", WebInput.Text,
            "What must the summary keep? Leave empty to let the model decide.", Optional: true),
        new(Commands.Export, "Conversation", "Save as Markdown", "Write the conversation to a file in the workspace", WebInput.Text,
            "File name. Leave empty for solv-<session id>.md.", Optional: true),
        new(Commands.Loop, "Conversation", "Repeat a prompt", "Run a prompt again and again while solv is open", WebInput.Text,
            "Interval and prompt (10m check the build), a prompt only (the model picks the delay), stop, or empty to see the loop.", Optional: true),
        new(Commands.Btw, "Conversation", "Ask a side question", "Not added to the conversation; works while solv works", WebInput.Text,
            "Your question", WhileBusy: true),

        new(Commands.Thinking, "Model", "Thinking", "Let the model think before it answers (saved per model)", WebInput.Pick, "Thinking for this model"),
        new(Commands.AutoCompact, "Model", "Auto-shorten", "Shorten the conversation by itself when it gets full", WebInput.Pick, "Auto-shorten for this model"),
        new(Commands.SubAgents, "Model", "Sub-agents", "Let the model hand tasks to helpers that run in the background", WebInput.Pick, "Sub-agents"),

        new(Commands.Approvals, "Safety", "Allowed actions", "What you allowed with \"Always\" in this session"),
        new(Commands.Revoke, "Safety", "Ask again for an action", "Take back an \"Always\" answer", WebInput.Pick, "Which action must ask again?"),
        new(Commands.Tools, "Safety", "Tools on or off", "Turn tools off for this workspace; the model cannot turn them on", WebInput.Text,
            "off <name>, on <name>, or empty to list the tools.", Optional: true),

        new(Commands.Context, "Info", "Context usage", "How full the model's memory is"),
        new(Commands.Cost, "Info", "Tokens and cost", "Tokens used this session per model"),
        new(Commands.Skills, "Info", "List skills", "Instructions the model can load for special tasks"),
        new(Commands.Changelog, "Info", "What's new", "What changed in this version"),
        new(Commands.Help, "Info", "All commands", "Every command you can type after /"),

        new(Commands.Setup, "Settings", "Connect a model or service", "Add a server or API key, web search, preferences", WebInput.Pick, "What do you want to set up?"),
        new(Commands.Mcp, "Settings", "App tools (MCP)", "Connect apps like Unity or Figma, or programs, so the model can use their tools"),
        new(Commands.SaveDefaults, "Settings", "Keep model and mode", "Start with the current model and session mode next time"),
        new(Commands.SetWorkspace, "Settings", "Change workspace folder", "Work in another folder (clears the conversation)", WebInput.Pick,
            "Type or pick a folder", FreeText: true, Confirm: "Changing the folder clears the conversation."),
        new(Commands.Update, "Settings", "Update solv", "Install the newest version, then /restart", WebInput.Pick, "Which version?",
            Confirm: "Update solv now? Type /restart afterwards.", Choices: [("", "Latest release"), ("nightly", "Newest test build")]),
    ];

    public static readonly IReadOnlyDictionary<string, string> Excluded = new Dictionary<string, string>
    {
        [Commands.Exit] = "the Quit button",
        [Commands.Quit] = "the Quit button",
        [Commands.ModelSelect] = "the model list in the header",
        [Commands.SessionSelect] = "the mode list in the header",
        [Commands.Reset] = "New conversation",
        [Commands.AgentLog] = "the Agents panel",
        [Commands.Restart] = "the Restart button in Settings",
        [WebModule.Command] = "only useful in the terminal",
    };

    public static string Json(IEnumerable<(string Name, string Description)> skills)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteStartArray("commands");
            foreach (var command in All)
            {
                writer.WriteStartObject();
                writer.WriteString("command", command.Command);
                writer.WriteString("group", command.Group);
                writer.WriteString("label", command.Label);
                writer.WriteString("hint", command.Hint);
                writer.WriteString("input", command.Input.ToString().ToLowerInvariant());
                writer.WriteString("prompt", command.Prompt);
                writer.WriteBoolean("optional", command.Optional);
                writer.WriteBoolean("free", command.FreeText);
                writer.WriteString("confirm", command.Confirm);
                writer.WriteBoolean("busy", command.WhileBusy);
                if (command.Choices is { } choices)
                {
                    writer.WriteStartArray("choices");
                    foreach (var (value, label) in choices)
                    {
                        writer.WriteStartObject();
                        writer.WriteString("value", value);
                        writer.WriteString("hint", label);
                        writer.WriteEndObject();
                    }
                    writer.WriteEndArray();
                }
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
            writer.WriteStartArray("skills");
            foreach (var (name, description) in skills)
            {
                writer.WriteStartObject();
                writer.WriteString("name", name);
                writer.WriteString("description", description);
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
            writer.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }
}
