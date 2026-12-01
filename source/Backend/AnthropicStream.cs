using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

using SolventiusHarness.Core;

namespace SolventiusHarness.Backend;

internal sealed class AnthropicStream(IChatStream? sink) : IStreamAssembler
{
    private readonly SortedDictionary<int, JsonObject> _blocks = [];
    private readonly Dictionary<int, StringBuilder> _inputs = [];
    private readonly JsonObject _usage = [];
    private JsonObject? _message;
    private string? _stopReason;

    public string? Error { get; private set; }

    public bool Add(SseEvent item)
    {
        JsonNode? root;
        try
        {
            root = JsonNode.Parse(item.Data);
        }
        catch (JsonException)
        {
            return true;
        }
        if (root is not JsonObject data)
        {
            return true;
        }

        switch (item.Name ?? (string?)data["type"])
        {
            case "message_start":
                _message = data["message"]?.DeepClone() as JsonObject;
                MergeUsage(_message?["usage"]);
                break;
            case "content_block_start":
                if (data["content_block"]?.DeepClone() is JsonObject block && Index(data) is { } start)
                {
                    _blocks[start] = block;
                    if ((string?)block["type"] == "tool_use")
                    {
                        _inputs[start] = new StringBuilder();
                        sink?.ToolCall((string?)block["name"] ?? "", 0);
                    }
                }
                break;
            case "content_block_delta":
                if (Index(data) is { } index && _blocks.TryGetValue(index, out var target) && data["delta"] is JsonObject delta)
                {
                    AddDelta(index, target, delta);
                }
                break;
            case "content_block_stop":
                if (Index(data) is { } stop && _blocks.TryGetValue(stop, out var finished) && _inputs.TryGetValue(stop, out var input))
                {
                    finished["input"] = ParseInput(input.ToString());
                    _inputs.Remove(stop);
                }
                break;
            case "message_delta":
                _stopReason = (string?)data["delta"]?["stop_reason"] ?? _stopReason;
                MergeUsage(data["usage"]);
                break;
            case "message_stop":
                return false;
            case "error":
                Error = $"The server reported an error while streaming: {data["error"]?.ToJsonString() ?? data.ToJsonString()}";
                return false;
        }
        return true;
    }

    private void AddDelta(int index, JsonObject block, JsonObject delta)
    {
        switch ((string?)delta["type"])
        {
            case "text_delta":
                string text = (string?)delta["text"] ?? "";
                block["text"] = ((string?)block["text"] ?? "") + text;
                if (text.Length > 0)
                {
                    sink?.Text(text);
                }
                break;
            case "thinking_delta":
                string thinking = (string?)delta["thinking"] ?? "";
                block["thinking"] = ((string?)block["thinking"] ?? "") + thinking;
                if (thinking.Length > 0)
                {
                    sink?.Reasoning(thinking);
                }
                break;
            case "signature_delta":
                block["signature"] = ((string?)block["signature"] ?? "") + ((string?)delta["signature"] ?? "");
                break;
            case "input_json_delta":
                if (_inputs.TryGetValue(index, out var input))
                {
                    input.Append((string?)delta["partial_json"]);
                    sink?.ToolCall((string?)block["name"] ?? "", input.Length);
                }
                break;
        }
    }

    public ChatResponse? Finish()
    {
        if (_message is null && _blocks.Count == 0)
        {
            return null;
        }
        foreach (var (index, input) in _inputs)
        {
            _blocks[index]["input"] = ParseInput(input.ToString());
        }
        _inputs.Clear();
        var content = new JsonArray();
        foreach (var block in _blocks.Values)
        {
            content.Add((JsonNode)block.DeepClone());
        }
        var root = new JsonObject
        {
            ["id"] = _message?["id"]?.DeepClone(),
            ["model"] = _message?["model"]?.DeepClone(),
            ["content"] = content,
            ["stop_reason"] = _stopReason,
            ["usage"] = _usage.DeepClone(),
        };
        return Anthropic.ParseResponse(root.ToJsonString());
    }

    private void MergeUsage(JsonNode? usage)
    {
        if (usage is not JsonObject values)
        {
            return;
        }
        foreach (var (key, value) in values)
        {
            if (value is not null)
            {
                _usage[key] = value.DeepClone();
            }
        }
    }

    private static int? Index(JsonObject data)
    {
        return data["index"] is JsonValue value && value.TryGetValue(out int index) ? index : null;
    }

    private static JsonNode ParseInput(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return new JsonObject();
        }
        try
        {
            return JsonNode.Parse(json) as JsonObject ?? new JsonObject();
        }
        catch (JsonException)
        {
            return new JsonObject();
        }
    }
}
