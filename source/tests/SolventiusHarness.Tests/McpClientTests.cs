using System.Text.Json.Nodes;

using SolventiusHarness.Mcp;

namespace SolventiusHarness.Tests;

public class McpClientTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<(McpClient Client, FakeMcpServer Server)> ConnectedAsync(FakeMcpServer? server = null)
    {
        server ??= new FakeMcpServer();
        var client = new McpClient(server.Connect(new McpServerState("s", new McpServerConfig())), TimeSpan.FromSeconds(5));
        await client.InitializeAsync(Ct);
        return (client, server);
    }

    [Fact]
    public async Task Handshake_sends_initialize_then_the_initialized_notification()
    {
        var (client, server) = await ConnectedAsync();

        Assert.Equal(["initialize", "notifications/initialized"], server.Last.Methods);
        Assert.Equal("2025-06-18", client.ProtocolVersion);
        Assert.Equal("2025-06-18", server.Last.ProtocolVersion);
        Assert.Equal("fake", client.ServerName);
        var init = server.Last.Sent.First();
        Assert.Equal(McpClient.Versions[0], JsonRpc.Text(init["params"]!["protocolVersion"]));
        Assert.Equal("solv", JsonRpc.Text(init["params"]!["clientInfo"]!["name"]));
        Assert.False(server.Last.Sent.Last().ContainsKey("id"));
    }

    [Fact]
    public async Task An_unknown_protocol_version_is_refused()
    {
        var server = new FakeMcpServer { Version = "1999-01-01" };

        var error = await Assert.ThrowsAsync<McpException>(() => ConnectedAsync(server));

        Assert.Contains("1999-01-01", error.Message);
    }

    [Fact]
    public async Task Tool_list_follows_next_cursor_pages()
    {
        int page = 0;
        var transport = new FakeMcpTransport(m => JsonRpc.Text(m["method"]) switch
        {
            "initialize" => new JsonObject { ["result"] = new JsonObject { ["protocolVersion"] = "2025-03-26" } },
            "tools/list" => new JsonObject
            {
                ["result"] = ++page == 1
                    ? new JsonObject { ["tools"] = new JsonArray((JsonNode)FakeMcpServer.Tool("a")), ["nextCursor"] = "p2" }
                    : new JsonObject { ["tools"] = new JsonArray((JsonNode)FakeMcpServer.Tool("b"), (JsonNode)new JsonObject { ["description"] = "no name" }) }
            },
            _ => null
        });
        var client = new McpClient(transport, TimeSpan.FromSeconds(5));
        await client.InitializeAsync(Ct);

        var tools = await client.ListToolsAsync(Ct);

        Assert.Equal(["a", "b"], tools.Select(t => JsonRpc.Text(t["name"])));
        Assert.Equal("p2", JsonRpc.Text(transport.Sent.Last()["params"]!["cursor"]));
    }

    [Fact]
    public async Task An_error_reply_becomes_an_McpException_with_the_message()
    {
        var transport = new FakeMcpTransport(_ => new JsonObject { ["error"] = new JsonObject { ["code"] = -32602, ["message"] = "bad params" } });
        var client = new McpClient(transport, TimeSpan.FromSeconds(5));

        var error = await Assert.ThrowsAsync<McpException>(() => client.CallToolAsync("x", new JsonObject(), Ct));

        Assert.Equal("bad params (code -32602)", error.Message);
    }

    [Fact]
    public async Task A_timeout_is_a_delivered_transport_error_and_sends_cancelled()
    {
        var transport = new FakeMcpTransport(_ => new JsonObject { ["result"] = new JsonObject() }) { Delay = TimeSpan.FromSeconds(30) };
        var client = new McpClient(transport, TimeSpan.FromMilliseconds(100));

        var error = await Assert.ThrowsAsync<McpTransportException>(() => client.CallToolAsync("slow", new JsonObject(), Ct));

        Assert.True(error.Delivered);
        for (int i = 0; i < 50 && !transport.Methods.Contains("notifications/cancelled"); i++)
        {
            await Task.Delay(20, Ct);
        }
        Assert.Contains("notifications/cancelled", transport.Methods);
    }

    [Fact]
    public async Task Cancel_by_the_user_rethrows_and_tells_the_server()
    {
        var transport = new FakeMcpTransport(_ => new JsonObject { ["result"] = new JsonObject() }) { Delay = TimeSpan.FromSeconds(30) };
        var client = new McpClient(transport, TimeSpan.FromSeconds(30));
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.CallToolAsync("slow", new JsonObject(), cts.Token));

        for (int i = 0; i < 50 && !transport.Methods.Contains("notifications/cancelled"); i++)
        {
            await Task.Delay(20, Ct);
        }
        var cancelled = transport.Sent.Last(m => JsonRpc.Text(m["method"]) == "notifications/cancelled");
        Assert.Equal("1", cancelled["params"]!["requestId"]!.ToJsonString());
    }

    [Fact]
    public void Server_ping_gets_an_empty_result_and_other_requests_an_error()
    {
        var ping = JsonRpc.AnswerServerRequest(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 7, ["method"] = "ping" });
        var roots = JsonRpc.AnswerServerRequest(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = "r1", ["method"] = "roots/list" });

        Assert.Equal("""{"jsonrpc":"2.0","id":7,"result":{}}""", ping.ToJsonString());
        Assert.Equal(-32601, (int)roots["error"]!["code"]!);
        Assert.Equal("\"r1\"", roots["id"]!.ToJsonString());
    }

    [Fact]
    public async Task Repeated_next_cursor_stops_pagination()
    {
        int calls = 0;
        var transport = new FakeMcpTransport(m => JsonRpc.Text(m["method"]) switch
        {
            "initialize" => new JsonObject { ["result"] = new JsonObject { ["protocolVersion"] = "2025-03-26" } },
            "tools/list" => new JsonObject
            {
                ["result"] = new JsonObject
                {
                    ["tools"] = new JsonArray((JsonNode)FakeMcpServer.Tool($"t{++calls}")),
                    ["nextCursor"] = "same"
                }
            },
            _ => null
        });
        var client = new McpClient(transport, TimeSpan.FromSeconds(5));
        await client.InitializeAsync(Ct);

        var tools = await client.ListToolsAsync(Ct);

        Assert.Equal(2, calls);
        Assert.Equal(2, tools.Count);
    }
}
