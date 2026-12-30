using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

using SolventiusHarness.Core;

namespace SolventiusHarness.Backend;

internal sealed class OpenAiStream(IChatStream? sink) : IStreamAssembler
{
    private static readonly HashSet<string> KnownDeltaFields = ["role", "content", "reasoning_content", "reasoning", "tool_calls"];
    private static readonly HashSet<string> KnownCallFields = ["index", "id", "type", "function"];

    private readonly StringBuilder _content = new();
    private readonly StringBuilder _reasoning = new();
    private readonly SortedDictionary<int, CallBuild> _calls = [];
    private readonly Dictionary<int, int> _activeSlot = [];
    private readonly Dictionary<string, JsonElement> _extra = [];
    private bool _sawChoice;
    private bool _sawContent;
    private string? _finishReason;
    private Usage? _usage;
    private Timings? _timings;
    private string? _id;
    private string? _model;
    private long? _created;
    private string? _fingerprint;
    private int _lastIndex = -1;

    public string? Error { get; private set; }

    private sealed class CallBuild
    {
        public string? Id { get; set; }
        public string? Type { get; set; }
        public string? Name { get; set; }
        public StringBuilder Arguments { get; } = new();
        public Dictionary<string, JsonElement>? Extra { get; set; }
    }

    public bool Add(SseEvent item)
    {
        string data = item.Data.Trim();
        if (data == "[DONE]")
        {
            return false;
        }
        JsonNode? root;
        try
        {
            root = JsonNode.Parse(data);
        }
        catch (JsonException)
        {
            return true;
        }
        if (root is not JsonObject chunk)
        {
            return true;
        }
        if (chunk["error"] is { } error)
        {
            Error = $"The server reported an error while streaming: {error.ToJsonString()}";
            return false;
        }

        _id ??= Text(chunk["id"]);
        _model ??= Text(chunk["model"]);
        _created ??= Number(chunk["created"]);
        _fingerprint ??= Text(chunk["system_fingerprint"]);
        if (chunk["usage"] is JsonObject usage)
        {
            try
            {
                _usage = usage.Deserialize(Json.Api.Usage);
            }
            catch (JsonException)
            {
            }
        }
        if (chunk["timings"] is JsonObject timings)
        {
            try
            {
                _timings = timings.Deserialize(Json.Api.Timings);
            }
            catch (JsonException)
            {
            }
        }

        foreach (var choice in chunk["choices"] as JsonArray ?? [])
        {
            if (choice is null)
            {
                continue;
            }
            _sawChoice = true;
            if (Text(choice["finish_reason"]) is { } finish)
            {
                _finishReason = finish;
            }
            if (choice["delta"] is JsonObject delta)
            {
                AddDelta(delta);
            }
            else if (choice["message"] is JsonObject message)
            {
                AddDelta(message);
            }
        }
        return true;
    }

    private void AddDelta(JsonObject delta)
    {
        string? reasoning = NonEmpty(Text(delta["reasoning_content"])) ?? NonEmpty(Text(delta["reasoning"]));
        if (!string.IsNullOrEmpty(reasoning))
        {
            _reasoning.Append(reasoning);
            sink?.Reasoning(reasoning);
        }
        if (delta.ContainsKey("content"))
        {
            _sawContent = true;
        }
        if (Text(delta["content"]) is { Length: > 0 } text)
        {
            _content.Append(text);
            sink?.Text(text);
        }
        foreach (var call in delta["tool_calls"] as JsonArray ?? [])
        {
            if (call is JsonObject part)
            {
                AddCall(part);
            }
        }
        foreach (var (key, value) in delta)
        {
            if (!KnownDeltaFields.Contains(key) && value is not null)
            {
                _extra[key] = Element(value);
            }
        }
    }

    private void AddCall(JsonObject part)
    {
        string? id = Text(part["id"]);
        int index = ResolveIndex((int?)Number(part["index"]), id);
        if (!_calls.TryGetValue(index, out var build))
        {
            build = new CallBuild();
            _calls[index] = build;
        }
        _lastIndex = index;
        if (!string.IsNullOrEmpty(id))
        {
            build.Id = id;
        }
        build.Type ??= Text(part["type"]);
        if (part["function"] is JsonObject function)
        {
            if (Text(function["name"]) is { Length: > 0 } name)
            {
                build.Name = build.Name == null || build.Name == name ? name : build.Name + name;
            }
            if (Text(function["arguments"]) is { } arguments)
            {
                build.Arguments.Append(arguments);
            }
            else if (function["arguments"] is JsonObject argumentObject)
            {
                build.Arguments.Append(argumentObject.ToJsonString());
            }
        }
        foreach (var (key, value) in part)
        {
            if (!KnownCallFields.Contains(key) && value is not null)
            {
                build.Extra ??= [];
                build.Extra[key] = Element(value);
            }
        }
        if (build.Name != null)
        {
            sink?.ToolCall(build.Name, build.Arguments.Length);
        }
    }

    private int ResolveIndex(int? rawIndex, string? id)
    {
        if (!string.IsNullOrEmpty(id))
        {
            foreach (var (key, call) in _calls)
            {
                if (call.Id == id)
                {
                    if (rawIndex is { } incoming)
                    {
                        _activeSlot[incoming] = key;
                    }
                    return key;
                }
            }
        }

        if (rawIndex is { } slot)
        {
            if (_activeSlot.TryGetValue(slot, out int mapped) && _calls.TryGetValue(mapped, out var existing))
            {
                if (!string.IsNullOrEmpty(id) && !string.IsNullOrEmpty(existing.Id) && existing.Id != id)
                {
                    int next = _calls.Keys.Max() + 1;
                    _activeSlot[slot] = next;
                    return next;
                }
                return mapped;
            }

            int key = _calls.ContainsKey(slot) ? _calls.Keys.Max() + 1 : slot;
            _activeSlot[slot] = key;
            return key;
        }

        if (_lastIndex < 0)
        {
            return 0;
        }
        if (!string.IsNullOrEmpty(id))
        {
            return _calls.Keys.Max() + 1;
        }
        return _lastIndex;
    }

    private static string? NonEmpty(string? value)
    {
        return string.IsNullOrEmpty(value) ? null : value;
    }

    public ChatResponse? Finish()
    {
        if (!_sawChoice)
        {
            return null;
        }
        var calls = _calls.Values.Select(c => new ToolCall
        {
            Id = c.Id,
            Type = c.Type ?? "function",
            Extra = c.Extra,
            Function = new FunctionCall { Name = c.Name, Arguments = c.Arguments.ToString() },
        }).ToList();
        return new ChatResponse
        {
            Id = _id,
            Model = _model,
            Created = _created,
            SystemFingerprint = _fingerprint,
            Object = "chat.completion",
            Usage = _usage,
            Timings = _timings,
            Choices =
            [
                new Choice
                {
                    Index = 0,
                    FinishReason = _finishReason,
                    Message = new Message
                    {
                        Role = Role.Assistant,
                        Content = _content.Length > 0 || _sawContent ? _content.ToString() : null,
                        ReasoningContent = _reasoning.Length > 0 ? _reasoning.ToString() : null,
                        ToolCalls = calls.Count > 0 ? calls : null,
                        Extra = _extra.Count > 0 ? _extra : null,
                    },
                },
            ],
        };
    }

    private static string? Text(JsonNode? node)
    {
        return node is JsonValue value && value.TryGetValue(out string? text) ? text : null;
    }

    private static long? Number(JsonNode? node)
    {
        return node is JsonValue value && value.TryGetValue(out long number) ? number : null;
    }

    private static JsonElement Element(JsonNode node)
    {
        using var document = JsonDocument.Parse(node.ToJsonString());
        return document.RootElement.Clone();
    }
}
