using System.Collections.Concurrent;
using System.Text.Json.Nodes;

using SolventiusHarness.Mcp;

namespace SolventiusHarness.Tests;

public sealed class FakeMcpTransport(Func<JsonObject, JsonObject?> answer) : IMcpTransport
{
    public ConcurrentQueue<JsonObject> Sent { get; } = new();
    public bool Open { get; set; } = true;
    public bool Disposed { get; private set; }
    public string? ProtocolVersion { get; set; }
    public bool IsOpen => Open && !Disposed;
    public Func<JsonObject, Exception?>? Fail { get; set; }
    public TimeSpan Delay { get; set; }

    public async Task<JsonObject> RequestAsync(JsonObject message, CancellationToken ct)
    {
        Sent.Enqueue(message);
        if (!IsOpen)
        {
            throw new McpTransportException("closed", delivered: false);
        }
        if (Fail?.Invoke(message) is { } failure)
        {
            throw failure;
        }
        if (Delay > TimeSpan.Zero)
        {
            await Task.Delay(Delay, ct);
        }
        var reply = answer(message) ?? throw new McpTransportException("no reply", delivered: true);
        reply["jsonrpc"] = "2.0";
        reply["id"] = message["id"]!.DeepClone();
        return reply;
    }

    public Task NotifyAsync(JsonObject message, CancellationToken ct)
    {
        Sent.Enqueue(message);
        return IsOpen ? Task.CompletedTask : throw new McpTransportException("closed", delivered: false);
    }

    public ValueTask DisposeAsync()
    {
        Disposed = true;
        return ValueTask.CompletedTask;
    }

    public IEnumerable<string?> Methods => Sent.Select(m => JsonRpc.Text(m["method"]));
}

public sealed class FakeMcpServer
{
    public List<JsonObject> Tools { get; set; } = [Tool("read_scene", readOnly: true), Tool("make_cube")];
    public string Version { get; set; } = "2025-06-18";
    public bool Reachable { get; set; } = true;
    public bool Silent { get; set; }
    public List<FakeMcpTransport> Connections { get; } = [];
    public Func<string, JsonObject, JsonObject>? OnCall { get; set; }
    public Func<JsonObject, Exception?>? FailCall { get; set; }

    public static JsonObject Tool(string name, bool readOnly = false, string? description = null)
    {
        var tool = new JsonObject
        {
            ["name"] = name,
            ["description"] = description ?? $"Does {name}",
            ["inputSchema"] = new JsonObject { ["$schema"] = "http://json-schema.org/draft-07/schema#", ["type"] = "object", ["properties"] = new JsonObject { ["x"] = new JsonObject { ["type"] = "string" } } }
        };
        if (readOnly)
        {
            tool["annotations"] = new JsonObject { ["readOnlyHint"] = true };
        }
        return tool;
    }

    public IMcpTransport Connect(McpServerState state)
    {
        if (!Reachable)
        {
            throw new McpTransportException("connection refused", delivered: false);
        }
        var transport = new FakeMcpTransport(Answer) { Fail = m => JsonRpc.Text(m["method"]) == "tools/call" ? FailCall?.Invoke(m) : null, Delay = Silent ? TimeSpan.FromHours(1) : TimeSpan.Zero };
        Connections.Add(transport);
        return transport;
    }

    public FakeMcpTransport Last => Connections[^1];

    private JsonObject? Answer(JsonObject message)
    {
        return JsonRpc.Text(message["method"]) switch
        {
            "initialize" => new JsonObject
            {
                ["result"] = new JsonObject { ["protocolVersion"] = Version, ["capabilities"] = new JsonObject(), ["serverInfo"] = new JsonObject { ["name"] = "fake", ["version"] = "1.0" } }
            },
            "tools/list" => new JsonObject { ["result"] = new JsonObject { ["tools"] = new JsonArray([.. Tools.Select(t => (JsonNode)t.DeepClone())]) } },
            "tools/call" => new JsonObject
            {
                ["result"] = OnCall?.Invoke(JsonRpc.Text(message["params"]?["name"])!, message["params"]?["arguments"] as JsonObject ?? new JsonObject())
                    ?? new JsonObject { ["content"] = new JsonArray((JsonNode)new JsonObject { ["type"] = "text", ["text"] = $"ran {JsonRpc.Text(message["params"]?["name"])}" }) }
            },
            _ => new JsonObject { ["error"] = new JsonObject { ["code"] = -32601, ["message"] = "unknown method" } }
        };
    }
}
