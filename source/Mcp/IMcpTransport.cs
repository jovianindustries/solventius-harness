using System.Text.Json.Nodes;

namespace SolventiusHarness.Mcp;

public interface IMcpTransport : IAsyncDisposable
{
    bool IsOpen { get; }
    string? ProtocolVersion { get; set; }
    Task<JsonObject> RequestAsync(JsonObject message, CancellationToken ct);
    Task NotifyAsync(JsonObject message, CancellationToken ct);
}

public sealed class McpTransportException(string message, bool delivered, Exception? inner = null) : Exception(message, inner)
{
    public bool Delivered { get; } = delivered;
}

public sealed class McpException(string message) : Exception(message);

public static class JsonRpc
{
    public static JsonObject Request(long id, string method, JsonObject? parameters)
    {
        var message = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method };
        if (parameters != null)
        {
            message["params"] = parameters;
        }
        return message;
    }

    public static JsonObject Notification(string method, JsonObject? parameters = null)
    {
        var message = new JsonObject { ["jsonrpc"] = "2.0", ["method"] = method };
        if (parameters != null)
        {
            message["params"] = parameters;
        }
        return message;
    }

    public static string? IdKey(JsonObject message)
    {
        return message.TryGetPropertyValue("id", out var id) && id != null ? id.ToJsonString() : null;
    }

    public static bool IsResponse(JsonObject message)
    {
        return !message.ContainsKey("method") && message.ContainsKey("id") && (message.ContainsKey("result") || message.ContainsKey("error"));
    }

    public static bool IsServerRequest(JsonObject message)
    {
        return message.ContainsKey("method") && message.TryGetPropertyValue("id", out var id) && id != null;
    }

    public static JsonObject AnswerServerRequest(JsonObject request)
    {
        var id = request["id"]?.DeepClone();
        if (Text(request["method"]) == "ping")
        {
            return new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = new JsonObject() };
        }
        return new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = id,
            ["error"] = new JsonObject { ["code"] = -32601, ["message"] = "solv does not support this request" }
        };
    }

    public static string? Text(JsonNode? node)
    {
        return node is JsonValue value && value.TryGetValue(out string? text) ? text : null;
    }

    public static bool? Bool(JsonNode? node)
    {
        return node is JsonValue value && value.TryGetValue(out bool flag) ? flag : null;
    }

    public static JsonObject? ParseObject(string text)
    {
        try
        {
            return System.Text.Json.Nodes.JsonNode.Parse(text) as JsonObject;
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
    }
}
