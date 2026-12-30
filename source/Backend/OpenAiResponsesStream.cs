using System.Text.Json;
using System.Text.Json.Nodes;

using SolventiusHarness.Core;

namespace SolventiusHarness.Backend;

internal sealed class OpenAiResponsesStream(IChatStream? sink) : IStreamAssembler
{
    private readonly Dictionary<string, (string Name, int Chars)> _calls = [];
    private string? _response;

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

        string? kind = string.IsNullOrEmpty(item.Name) ? Text(data["type"]) : item.Name;
        switch (kind)
        {
            case "response.output_text.delta":
                if (Text(data["delta"]) is { Length: > 0 } text)
                {
                    sink?.Text(text);
                }
                break;
            case "response.reasoning_summary_text.delta":
                if (Text(data["delta"]) is { Length: > 0 } reasoning)
                {
                    sink?.Reasoning(reasoning);
                }
                break;
            case "response.output_item.added":
                if (data["item"] is JsonObject added && Text(added["type"]) == "function_call" && Text(added["id"]) is { } addedId)
                {
                    _calls[addedId] = (Text(added["name"]) ?? "", 0);
                    sink?.ToolCall(_calls[addedId].Name, 0);
                }
                break;
            case "response.function_call_arguments.delta":
                if (Text(data["item_id"]) is { } id && _calls.TryGetValue(id, out var call))
                {
                    call.Chars += Text(data["delta"])?.Length ?? 0;
                    _calls[id] = call;
                    sink?.ToolCall(call.Name, call.Chars);
                }
                break;
            case "response.completed":
            case "response.incomplete":
                _response = data["response"]?.ToJsonString();
                return false;
            case "response.failed":
                string failed = data["response"] is JsonObject failedResponse && failedResponse["error"] is { } err
                    ? err.ToJsonString()
                    : data.ToJsonString();
                Error = $"The server reported an error while streaming: {failed}";
                return false;
            case "error":
                Error = $"The server reported an error while streaming: {data.ToJsonString()}";
                return false;
        }
        return true;
    }

    public ChatResponse? Finish()
    {
        return _response is null ? null : OpenAi.ParseResponse(_response);
    }

    private static string? Text(JsonNode? node)
    {
        return node is JsonValue value && value.TryGetValue(out string? text) ? text : null;
    }
}
