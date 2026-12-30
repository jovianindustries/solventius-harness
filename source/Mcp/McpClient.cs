using System.Text.Json.Nodes;

namespace SolventiusHarness.Mcp;

public sealed class McpClient(IMcpTransport transport, TimeSpan timeout) : IAsyncDisposable
{
    public static readonly string[] Versions = ["2025-11-25", "2025-06-18", "2025-03-26", "2024-11-05"];
    private const int MaxPages = 50;

    private long _nextId;

    public string? ServerName { get; private set; }
    public string? ServerVersion { get; private set; }
    public string? ProtocolVersion { get; private set; }
    public bool IsOpen => transport.IsOpen;
    public TimeSpan Timeout { get; } = timeout;

    public async Task InitializeAsync(CancellationToken ct)
    {
        var parameters = new JsonObject
        {
            ["protocolVersion"] = Versions[0],
            ["capabilities"] = new JsonObject(),
            ["clientInfo"] = new JsonObject { ["name"] = "solv", ["version"] = Core.Changelog.CurrentVersion }
        };
        var result = await CallAsync("initialize", parameters, Timeout, ct);
        var version = JsonRpc.Text(result["protocolVersion"]);
        if (version is null || !Versions.Contains(version))
        {
            throw new McpException($"the server speaks MCP version {version ?? "(none)"}; solv knows {string.Join(", ", Versions)}");
        }
        ProtocolVersion = version;
        transport.ProtocolVersion = version;
        var info = result["serverInfo"] as JsonObject;
        ServerName = JsonRpc.Text(info?["name"]);
        ServerVersion = JsonRpc.Text(info?["version"]);
        await transport.NotifyAsync(JsonRpc.Notification("notifications/initialized"), ct);
    }

    public async Task<List<JsonObject>> ListToolsAsync(CancellationToken ct)
    {
        var tools = new List<JsonObject>();
        var seenCursors = new HashSet<string>(StringComparer.Ordinal);
        string? cursor = null;
        for (int page = 0; page < MaxPages; page++)
        {
            var parameters = cursor is null ? null : new JsonObject { ["cursor"] = cursor };
            var result = await CallAsync("tools/list", parameters, Timeout, ct);
            if (result["tools"] is JsonArray list)
            {
                tools.AddRange(list.OfType<JsonObject>().Where(t => JsonRpc.Text(t["name"]) is { Length: > 0 }));
            }
            cursor = JsonRpc.Text(result["nextCursor"]);
            if (string.IsNullOrEmpty(cursor) || !seenCursors.Add(cursor))
            {
                break;
            }
        }
        return tools;
    }

    public Task<JsonObject> CallToolAsync(string name, JsonObject arguments, CancellationToken ct)
    {
        return CallAsync("tools/call", new JsonObject { ["name"] = name, ["arguments"] = arguments.DeepClone() }, Timeout, ct);
    }

    private async Task<JsonObject> CallAsync(string method, JsonObject? parameters, TimeSpan limit, CancellationToken ct)
    {
        long id = Interlocked.Increment(ref _nextId);
        using var timer = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timer.CancelAfter(limit);
        JsonObject response;
        try
        {
            response = await transport.RequestAsync(JsonRpc.Request(id, method, parameters), timer.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            SendCancelled(id, "timeout");
            throw new McpTransportException($"no answer to {method} after {limit.TotalSeconds:0} s", delivered: true);
        }
        catch (OperationCanceledException)
        {
            SendCancelled(id, "stopped by the user");
            throw;
        }
        if (response["error"] is JsonObject error)
        {
            throw new McpException($"{JsonRpc.Text(error["message"]) ?? "error"} (code {error["code"]?.ToJsonString() ?? "?"})");
        }
        return response["result"] as JsonObject ?? new JsonObject();
    }

    private void SendCancelled(long id, string reason)
    {
        if (!transport.IsOpen)
        {
            return;
        }
        _ = Task.Run(async () =>
        {
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                await transport.NotifyAsync(JsonRpc.Notification("notifications/cancelled", new JsonObject { ["requestId"] = id, ["reason"] = reason }), cts.Token);
            }
            catch (Exception e) when (e is McpTransportException or OperationCanceledException or ObjectDisposedException or IOException)
            {
            }
        });
    }

    public ValueTask DisposeAsync()
    {
        return transport.DisposeAsync();
    }
}
