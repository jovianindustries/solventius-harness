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

        switch (item.Name ?? (string?)data["type"])
        {
            case "response.output_text.delta":
                if ((string?)data["delta"] is { Length: > 0 } text)
                {
                    sink?.Text(text);
                }
                break;
            case "response.reasoning_summary_text.delta":
                if ((string?)data["delta"] is { Length: > 0 } reasoning)
                {
                    sink?.Reasoning(reasoning);
                }
                break;
            case "response.output_item.added":
                if (data["item"] is JsonObject added && (string?)added["type"] == "function_call" && (string?)added["id"] is { } addedId)
                {
                    _calls[addedId] = ((string?)added["name"] ?? "", 0);
                    sink?.ToolCall(_calls[addedId].Name, 0);
                }
                break;
            case "response.function_call_arguments.delta":
                if ((string?)data["item_id"] is { } id && _calls.TryGetValue(id, out var call))
                {
                    call.Chars += ((string?)data["delta"])?.Length ?? 0;
                    _calls[id] = call;
                    sink?.ToolCall(call.Name, call.Chars);
                }
                break;
            case "response.completed":
            case "response.incomplete":
                _response = data["response"]?.ToJsonString();
                return false;
            case "response.failed":
                Error = $"The server reported an error while streaming: {data["response"]?["error"]?.ToJsonString() ?? data.ToJsonString()}";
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
}
