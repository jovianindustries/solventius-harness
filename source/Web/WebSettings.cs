using System.Buffers;
using System.Text;
using System.Text.Json;

using SolventiusHarness.Backend;
using SolventiusHarness.Core;

namespace SolventiusHarness.Web;

public enum WebFieldKind
{
    Bool,
    Int,
    Text,
    Choice
}

public sealed record WebField(string Key, string Tab, string Label, string Help, WebFieldKind Kind, Func<UserSettings, object?> Get, Action<UserSettings, object?> Set,
    object? Default, int Min = 0, int Max = 0, bool Multiline = false, string? Command = null);

public sealed record WebSettingsContext(HarnessSettings Settings, IReadOnlyList<(string Value, string Label)> Modes, IReadOnlyList<string> ModelIds);

public static class WebSettings
{
    public const int MaxTextChars = 20000;

    public static readonly IReadOnlyList<string> FileOnly =
    [
        "key_command", "web_bind", "web_port", "shell_judge_model", "request_timeout", "batch_tool_calls", "stream", "cleanup_period_days", "save_sessions", "context_use_note", "defer_tools_above",
        "notify_after_seconds", "compact_at", "image_model", "backends: type, compact_at, defer_tools_above, concurrent_models", "user_models: max_tokens, parallel_tool_calls, stream, compact_at, defer_tools_above"
    ];

    private static readonly UserSettings Defaults = new();

    public static readonly IReadOnlyList<WebField> Fields =
    [
        new("show_reasoning", "Behaviour", "Show the model's thinking", "Open the thinking box of each answer.", WebFieldKind.Bool,
            s => s.ShowReasoning, (s, v) => s.ShowReasoning = (bool)v!, Defaults.ShowReasoning),
        new("show_tool_response", "Behaviour", "Show full tool output", "Open the result box of each tool call.", WebFieldKind.Bool,
            s => s.ShowToolResponse, (s, v) => s.ShowToolResponse = (bool)v!, Defaults.ShowToolResponse),
        new("auto_compact", "Behaviour", "Shorten the conversation by itself", "Summarize the conversation when it gets near the model's limit.", WebFieldKind.Bool,
            s => s.AutoCompact, (s, v) => s.AutoCompact = (bool)v!, Defaults.AutoCompact),
        new("sub_agents", "Behaviour", "Let the model start sub-agents", "Helpers that do a task in the background. Changes at once.", WebFieldKind.Bool,
            s => s.SubAgents, (s, v) => s.SubAgents = (bool)v!, Defaults.SubAgents, Command: Commands.SubAgents),
        new("memory", "Behaviour", "Let the model keep memories", "The model saves facts you ask it to remember, in .solv/memory (global or this workspace), and sees their titles at start.", WebFieldKind.Bool,
            s => s.Memory, (s, v) => s.Memory = (bool)v!, Defaults.Memory),
        new("memory_file_tokens", "Behaviour", "Memory file size (tokens)", "Memories are kept in files of at most this size, so the model reads only a small file when it needs one.", WebFieldKind.Int,
            s => s.MemoryFileTokens, (s, v) => s.MemoryFileTokens = (int)v!, Defaults.MemoryFileTokens, 100, 20000),
        new("web_idle_minutes", "Behaviour", "Quit when nobody watches (minutes)", "A hidden session quits after this many minutes with no browser open while it waits for you. 0 = never.", WebFieldKind.Int,
            s => s.WebIdleMinutes, (s, v) => s.WebIdleMinutes = (int)v!, Defaults.WebIdleMinutes, 0, 1440),
        new("system_prompt", "Behaviour", "Extra instructions", "Added to what the model is told at the start of every conversation.", WebFieldKind.Text,
            s => s.SystemPrompt, (s, v) => s.SystemPrompt = (string)v!, Defaults.SystemPrompt, Multiline: true),
        new("default_session_mode", "Safety", "Mode at start", "How much solv may do without asking, when a session starts.", WebFieldKind.Choice,
            s => s.DefaultSessionMode, (s, v) => s.DefaultSessionMode = (string)v!, Defaults.DefaultSessionMode),
        new("private", "Safety", "Private (for files under NDA)", "Web and MCP tools ask first in every mode, conversations are not saved and no logs are written. Logs change after a restart.", WebFieldKind.Bool,
            s => s.Private, (s, v) => s.Private = (bool)v!, Defaults.Private),
        new("classifier_model", "Models", "Safety-check model", "Checks shell commands in Auto mode, writes session titles and runs simple sub-agents.", WebFieldKind.Choice,
            s => s.ClassifierModel, (s, v) => s.ClassifierModel = (string)v!, Defaults.ClassifierModel),
        new("active_search_provider", "Web search", "Search server", "The server the model's web_search tool uses.", WebFieldKind.Choice,
            s => s.ActiveSearchProvider ?? "", (s, v) => s.ActiveSearchProvider = (string)v!, Defaults.ActiveSearchProvider ?? ""),
        new("check_for_updates", "Help & updates", "Check for updates", "Look for a new solv version at start.", WebFieldKind.Bool,
            s => s.CheckForUpdates, (s, v) => s.CheckForUpdates = (bool)v!, Defaults.CheckForUpdates),
        new("enable_logging", "Help & updates", "Save logs for troubleshooting", "Write each session to files in .solv/logs.", WebFieldKind.Bool,
            s => s.EnableLogging, (s, v) => s.EnableLogging = (bool)v!, Defaults.EnableLogging),
    ];

    public static IReadOnlyList<(string Value, string Label)> Options(WebField field, WebSettingsContext context)
    {
        return field.Key switch
        {
            "default_session_mode" => [.. context.Modes.Where(m => !m.Value.Equals(nameof(SessionMode.Full), StringComparison.OrdinalIgnoreCase))],
            "classifier_model" => [("", "The session model"), (Classifier.Off, "Off: every such command asks"), .. context.ModelIds.Select(id => (id, id))],
            "active_search_provider" => [("", "The first in the list"), .. (context.Settings.UserSettings.SearchProviders ?? []).Where(p => !string.IsNullOrEmpty(p.Id)).Select(p => (p.Id!, $"{p.Id} ({p.Endpoint})"))],
            _ => []
        };
    }

    private static bool IsFileOnly(string name)
    {
        return FileOnly.Any(k => k.Split(':')[0].Equals(name, StringComparison.Ordinal));
    }

    public static Dictionary<string, string> Apply(WebSettingsContext context, JsonElement values)
    {
        var errors = new Dictionary<string, string>();
        if (values.ValueKind != JsonValueKind.Object)
        {
            errors[""] = "values missing";
            return errors;
        }
        var changes = new List<(WebField Field, object? Value)>();
        foreach (var property in values.EnumerateObject())
        {
            var field = Fields.FirstOrDefault(f => f.Key == property.Name);
            if (field is null)
            {
                errors[property.Name] = IsFileOnly(property.Name) ? "only in settings.json" : "unknown setting";
                continue;
            }
            if (field.Command != null)
            {
                errors[property.Name] = $"changes at once with /{field.Command}";
                continue;
            }
            var (parsed, error) = Parse(field, property.Value, context);
            if (error != null)
            {
                errors[property.Name] = error;
                continue;
            }
            changes.Add((field, parsed));
        }
        if (errors.Count == 0)
        {
            changes.ForEach(c => c.Field.Set(context.Settings.UserSettings, c.Value));
        }
        return errors;
    }

    private static (object? Value, string? Error) Parse(WebField field, JsonElement value, WebSettingsContext context)
    {
        switch (field.Kind)
        {
            case WebFieldKind.Bool:
                return value.ValueKind is JsonValueKind.True or JsonValueKind.False ? (value.GetBoolean(), null) : (null, "must be on or off");
            case WebFieldKind.Int:
                if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out int number))
                {
                    return (null, "must be a whole number");
                }
                return number < field.Min || number > field.Max ? (null, $"must be from {field.Min} to {field.Max}") : (number, null);
            case WebFieldKind.Text:
                if (value.ValueKind != JsonValueKind.String)
                {
                    return (null, "must be text");
                }
                var text = value.GetString()!.Replace("\r\n", "\n");
                return text.Length > MaxTextChars ? (null, $"at most {MaxTextChars} characters") : (text, null);
            default:
                if (value.ValueKind != JsonValueKind.String)
                {
                    return (null, "pick one from the list");
                }
                var choice = value.GetString()!;
                return Options(field, context).Any(o => o.Value == choice) ? (choice, null) : (null, "pick one from the list");
        }
    }

    public static string? EditUserModel(HarnessSettings settings, JsonElement body)
    {
        if (body.ValueKind != JsonValueKind.Object || !body.TryGetProperty("action", out var actionElement) || actionElement.ValueKind != JsonValueKind.String)
        {
            return "action missing";
        }
        var models = settings.UserSettings.UserModels;
        string action = actionElement.GetString()!;
        int index = body.TryGetProperty("index", out var indexElement) && indexElement.ValueKind == JsonValueKind.Number && indexElement.TryGetInt32(out int i) ? i : -1;
        if (action is "edit" or "remove" && (index < 0 || index >= models.Count))
        {
            return "no such model";
        }
        if (action == "remove")
        {
            models.RemoveAt(index);
            return null;
        }
        if (action is not ("add" or "edit"))
        {
            return "unknown action";
        }
        if (!body.TryGetProperty("model", out var model) || model.ValueKind != JsonValueKind.Object)
        {
            return "model missing";
        }
        string id = model.TryGetProperty("id", out var idElement) && idElement.ValueKind == JsonValueKind.String ? idElement.GetString()!.Trim() : "";
        if (id.Length == 0)
        {
            return "Give the model's name (id), as the server knows it.";
        }
        string endpointText = model.TryGetProperty("endpoint", out var endpointElement) && endpointElement.ValueKind == JsonValueKind.String ? endpointElement.GetString()!.Trim() : "";
        if (!Uri.TryCreate(endpointText, UriKind.Absolute, out var endpoint) || endpoint.Scheme is not ("http" or "https") || endpoint.Host.Length == 0)
        {
            return "The server address must start with http:// or https://, for example http://localhost:8080/";
        }
        string normalized = endpointText.EndsWith('/') ? endpointText : endpointText + "/";
        int? contextSize = null;
        if (model.TryGetProperty("context_size", out var contextElement) && contextElement.ValueKind != JsonValueKind.Null)
        {
            if (contextElement.ValueKind != JsonValueKind.Number || !contextElement.TryGetInt32(out int size) || size < 1024 || size > 10_000_000)
            {
                return "The context size must be empty (ask the server) or from 1024 to 10000000 tokens.";
            }
            contextSize = size;
        }
        bool? vision = model.TryGetProperty("vision", out var visionElement) && visionElement.ValueKind is JsonValueKind.True or JsonValueKind.False ? visionElement.GetBoolean() : null;
        int skipIndex = action == "edit" ? index : -1;
        if (models.Where((m, n) => n != skipIndex).Any(m => m.Id == id && string.Equals(m.Endpoint, normalized, StringComparison.OrdinalIgnoreCase)))
        {
            return "This model is already in the list for that server.";
        }
        var target = action == "edit" ? models[index] : new ModelConfig();
        target.Id = id;
        target.Endpoint = normalized;
        target.ContextSize = contextSize;
        target.Vision = vision;
        if (action == "add")
        {
            models.Add(target);
        }
        return null;
    }

    public static string? RemoveBackend(HarnessSettings settings, JsonElement body)
    {
        var backends = settings.UserSettings.Backends ?? [];
        int index = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("index", out var indexElement) && indexElement.ValueKind == JsonValueKind.Number && indexElement.TryGetInt32(out int i) ? i : -1;
        if (index < 0 || index >= backends.Count)
        {
            return "no such server";
        }
        backends.RemoveAt(index);
        return null;
    }

    public static string KeyStatus(Backends backend, Func<string, string?> environment, Func<string?, string?> savedKey)
    {
        if (!string.IsNullOrWhiteSpace(backend.KeyCommand))
        {
            return "from a command (key_command)";
        }
        if (!string.IsNullOrWhiteSpace(backend.ApiKeyEnv) && !string.IsNullOrEmpty(environment(backend.ApiKeyEnv)))
        {
            return $"from {backend.ApiKeyEnv}";
        }
        if (!string.IsNullOrEmpty(savedKey(backend.Id)))
        {
            return "saved";
        }
        return string.IsNullOrWhiteSpace(backend.ApiKeyEnv) ? "none" : $"missing ({backend.ApiKeyEnv} is not set)";
    }

    public static string Json(WebSettingsContext context, IReadOnlyList<CatalogModel> catalog, string? activeModel, Func<Backends, string> keyStatus, bool canRestart, bool restartNeeded)
    {
        var settings = context.Settings.UserSettings;
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteStartArray("fields");
            foreach (var field in Fields)
            {
                writer.WriteStartObject();
                writer.WriteString("key", field.Key);
                writer.WriteString("tab", field.Tab);
                writer.WriteString("label", field.Label);
                writer.WriteString("help", field.Help);
                writer.WriteString("kind", field.Kind.ToString().ToLowerInvariant());
                WriteValue(writer, "value", field.Get(settings));
                WriteValue(writer, "default", field.Default);
                if (field.Kind == WebFieldKind.Int)
                {
                    writer.WriteNumber("min", field.Min);
                    writer.WriteNumber("max", field.Max);
                }
                writer.WriteBoolean("multiline", field.Multiline);
                writer.WriteString("command", field.Command);
                if (field.Kind == WebFieldKind.Choice)
                {
                    writer.WriteStartArray("options");
                    foreach (var (value, label) in Options(field, context))
                    {
                        writer.WriteStartObject();
                        writer.WriteString("value", value);
                        writer.WriteString("label", label);
                        writer.WriteEndObject();
                    }
                    writer.WriteEndArray();
                }
                writer.WriteEndObject();
            }
            writer.WriteEndArray();

            writer.WriteStartArray("models");
            foreach (var model in catalog)
            {
                writer.WriteStartObject();
                writer.WriteString("id", model.Id);
                writer.WriteString("from", model.Backend?.Label ?? "your models");
                writer.WriteBoolean("active", model.Id == activeModel);
                var vision = model.UserModel?.Vision ?? model.Info?.InputSupport.Vision;
                if (vision is { } sees)
                {
                    writer.WriteBoolean("vision", sees);
                }
                writer.WriteEndObject();
            }
            writer.WriteEndArray();

            writer.WriteStartArray("user_models");
            foreach (var model in settings.UserModels)
            {
                writer.WriteStartObject();
                writer.WriteString("id", model.Id);
                writer.WriteString("endpoint", model.Endpoint);
                if (model.ContextSize is { } size)
                {
                    writer.WriteNumber("context_size", size);
                }
                if (model.Vision is { } sees)
                {
                    writer.WriteBoolean("vision", sees);
                }
                writer.WriteEndObject();
            }
            writer.WriteEndArray();

            writer.WriteStartArray("backends");
            foreach (var backend in settings.Backends ?? [])
            {
                writer.WriteStartObject();
                writer.WriteString("id", backend.Id);
                writer.WriteString("endpoint", backend.Endpoint);
                writer.WriteString("type", backend.Type);
                writer.WriteString("key", keyStatus(backend));
                writer.WriteBoolean("key_command", !string.IsNullOrWhiteSpace(backend.KeyCommand));
                writer.WriteEndObject();
            }
            writer.WriteEndArray();

            writer.WriteStartArray("search_providers");
            foreach (var provider in settings.SearchProviders ?? [])
            {
                writer.WriteStartObject();
                writer.WriteString("id", provider.Id);
                writer.WriteString("endpoint", provider.Endpoint);
                writer.WriteEndObject();
            }
            writer.WriteEndArray();

            writer.WriteStartArray("file_only");
            foreach (var key in FileOnly)
            {
                writer.WriteStringValue(key);
            }
            writer.WriteEndArray();
            writer.WriteString("web_bind", settings.WebBind);
            writer.WriteNumber("web_port", settings.WebPort);
            writer.WriteBoolean("can_restart", canRestart);
            writer.WriteBoolean("restart_needed", restartNeeded);
            writer.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static void WriteValue(Utf8JsonWriter writer, string name, object? value)
    {
        switch (value)
        {
            case bool flag:
                writer.WriteBoolean(name, flag);
                break;
            case int number:
                writer.WriteNumber(name, number);
                break;
            case null:
                writer.WriteNull(name);
                break;
            default:
                writer.WriteString(name, value.ToString());
                break;
        }
    }

    public static List<string> RestartArguments(IReadOnlyList<string> args, string? sessionId, string? workspace = null)
    {
        return Restart.Arguments([.. args.Where(a => a != WebSessions.WebOnlyArgument)], sessionId, workspace);
    }
}
