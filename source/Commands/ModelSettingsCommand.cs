namespace SolventiusHarness;

public static class ModelSettingsCommand
{
    public const string SetCommand = "set";
    public const string UnsetCommand = "unset";
    public const string ContextSize = "context_size";
    public const string MaxTokens = "max_tokens";
    public const string CompactAt = "compact_at";
    public const string Vision = "vision";
    public const string ParallelToolCalls = "parallel_tool_calls";
    public const string Stream = "stream";
    public const string Endpoint = "endpoint";
    public const string DeferToolsAbove = "defer_tools_above";

    public static readonly string[] Fields = [ContextSize, MaxTokens, CompactAt, Vision, ParallelToolCalls, Stream, Endpoint, DeferToolsAbove];

    public const string Usage = "/model set [id] field=value ... - Change a model's user_models settings. /model unset [id] [field ...] - Remove them. No id = the current model. Fields: context_size, max_tokens, compact_at, vision, parallel_tool_calls, stream, endpoint, defer_tools_above";

    public static (bool Changed, string Message) Set(List<ModelConfig> userModels, string? activeModel, Func<string, bool> onServer, string text)
    {
        var (id, rest) = SplitId(text, activeModel);
        if (id is null)
        {
            return (false, $"No model selected. Name it: /model set <id> field=value\n{Usage}");
        }

        var entry = userModels.Find(m => m.Id == id);
        if (rest.Count == 0)
        {
            return (false, $"{id}: {Describe(entry)}\n{Usage}");
        }

        var values = new List<(string Field, string Value)>();
        foreach (var pair in rest)
        {
            int equals = pair.IndexOf('=');
            if (equals <= 0)
            {
                return (false, $"'{pair}' is not field=value.\n{Usage}");
            }
            string field = pair[..equals].ToLowerInvariant();
            string value = pair[(equals + 1)..];
            if (!Fields.Contains(field))
            {
                return (false, $"Unknown field '{field}'. Fields: {string.Join(", ", Fields)}");
            }
            if (Check(field, value) is { } problem)
            {
                return (false, problem);
            }
            values.Add((field, value));
        }

        if (entry is null && !onServer(id) && !values.Exists(v => v.Field == Endpoint))
        {
            return (false, $"{id} is on no connected server. Add endpoint=<url> to add it as a model of its own.");
        }

        bool existed = entry is not null;
        if (entry is null)
        {
            entry = new ModelConfig { Id = id };
            userModels.Add(entry);
        }
        foreach (var (field, value) in values)
        {
            Apply(entry, field, value);
        }
        if (IsEmpty(entry))
        {
            userModels.Remove(entry);
            return existed
                ? (true, $"Removed the user_models settings of {id}. Applies from your next message.")
                : (false, $"{id}: no user_models settings.");
        }
        return (true, $"Saved for {id}: {Describe(entry)}. Applies from your next message.");
    }

    public static (bool Changed, string Message) Unset(List<ModelConfig> userModels, string? activeModel, Func<string, bool> onServer, string text)
    {
        var (id, rest) = SplitId(text, activeModel);
        if (id is null)
        {
            return (false, $"No model selected. Name it: /model unset <id> [field ...]\n{Usage}");
        }

        var entry = userModels.Find(m => m.Id == id);
        if (entry is null)
        {
            return (false, $"{id} has no user_models settings.");
        }

        var fields = rest.Select(f => f.TrimEnd('=').ToLowerInvariant()).ToList();
        if (fields.Find(f => !Fields.Contains(f)) is { } unknown)
        {
            return (false, $"Unknown field '{unknown}'. Fields: {string.Join(", ", Fields)}");
        }

        if (fields.Count > 0 && fields.Contains(Endpoint) && !onServer(id))
        {
            bool otherRemains = Fields.Any(f => !fields.Contains(f) && ValueOf(entry, f) is not null);
            if (otherRemains)
            {
                return (false, $"{id} is on no connected server, so endpoint cannot be unset while other settings remain. Use /model unset {id} to remove it.");
            }
        }

        foreach (var field in fields)
        {
            Apply(entry, field, null);
        }
        if (fields.Count > 0 && !IsEmpty(entry))
        {
            return (true, $"Saved for {id}: {Describe(entry)}. Applies from your next message.");
        }

        userModels.Remove(entry);
        string gone = onServer(id) ? "" : " It is on no connected server, so it leaves the model list.";
        return (true, $"Removed the user_models settings of {id}.{gone} Applies from your next message.");
    }

    public static string? ValueOf(ModelConfig? model, string field)
    {
        if (model is null)
        {
            return null;
        }
        return field switch
        {
            ContextSize => model.ContextSize?.ToString(),
            MaxTokens => model.MaxTokens?.ToString(),
            CompactAt => model.CompactAt > 0 ? model.CompactAt.ToString() : null,
            Vision => Bool(model.Vision),
            ParallelToolCalls => Bool(model.ParallelToolCalls),
            Stream => Bool(model.Stream),
            Endpoint => string.IsNullOrEmpty(model.Endpoint) ? null : model.Endpoint,
            DeferToolsAbove => model.DeferToolsAbove?.ToString(),
            _ => null,
        };
    }

    public static string Describe(ModelConfig? model)
    {
        var set = Fields.Select(f => (Field: f, Value: ValueOf(model, f))).Where(p => p.Value != null).Select(p => $"{p.Field}={p.Value}").ToList();
        return set.Count == 0 ? "no user_models settings" : string.Join(" ", set);
    }

    public static (string? Id, List<string> Values) SplitId(string text, string? activeModel)
    {
        var tokens = text.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        if (tokens.Count > 0 && !tokens[0].Contains('=') && !Fields.Contains(tokens[0].ToLowerInvariant()))
        {
            return (tokens[0], tokens[1..]);
        }
        return (string.IsNullOrEmpty(activeModel) ? null : activeModel, tokens);
    }

    private static string? Check(string field, string value)
    {
        switch (field)
        {
            case ContextSize or MaxTokens:
                return int.TryParse(value, out int size) && size > 0 ? null : $"{field} must be a whole number above 0.";
            case CompactAt:
                return int.TryParse(value, out int at) && at >= 0 ? null : $"{field} must be a whole number, 0 or more (0 = use the general compact_at).";
            case DeferToolsAbove:
                return int.TryParse(value, out int above) && above >= 0 ? null : $"{field} must be a whole number, 0 or more (0 = never defer).";
            case Vision or ParallelToolCalls or Stream:
                return ParseBool(value) is null ? $"{field} must be true or false." : null;
            case Endpoint:
                return Uri.TryCreate(value, UriKind.Absolute, out Uri? uri) && uri.Scheme is "http" or "https" ? null : $"{field} must be an http:// or https:// address.";
            default:
                return null;
        }
    }

    private static void Apply(ModelConfig model, string field, string? value)
    {
        switch (field)
        {
            case ContextSize:
                model.ContextSize = value is null ? null : int.Parse(value);
                break;
            case MaxTokens:
                model.MaxTokens = value is null ? null : int.Parse(value);
                break;
            case CompactAt:
                model.CompactAt = value is null ? 0 : int.Parse(value);
                break;
            case Vision:
                model.Vision = value is null ? null : ParseBool(value);
                break;
            case ParallelToolCalls:
                model.ParallelToolCalls = value is null ? null : ParseBool(value);
                break;
            case Stream:
                model.Stream = value is null ? null : ParseBool(value);
                break;
            case Endpoint:
                model.Endpoint = value;
                break;
            case DeferToolsAbove:
                model.DeferToolsAbove = value is null ? null : int.Parse(value);
                break;
        }
    }

    private static bool IsEmpty(ModelConfig model)
    {
        return Fields.All(f => ValueOf(model, f) is null);
    }

    private static bool? ParseBool(string value)
    {
        return value.ToLowerInvariant() switch
        {
            "true" or "on" or "yes" => true,
            "false" or "off" or "no" => false,
            _ => null,
        };
    }

    private static string? Bool(bool? value)
    {
        return value is null ? null : value.Value ? "true" : "false";
    }
}
