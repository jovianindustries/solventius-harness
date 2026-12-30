using System.Text.Json.Nodes;

using SolventiusHarness.Backend;
using SolventiusHarness.Core;
using SolventiusHarness.Mcp;
using SolventiusHarness.Tools;

namespace SolventiusHarness.Tests;

public class McpLoopTests : IDisposable
{
    private readonly TestWorkspace _ws = new();
    private readonly FakeModelServer _server = new();
    private readonly FakeMcpServer _unity = new();

    public void Dispose()
    {
        _server.Dispose();
        _ws.Dispose();
    }

    private async Task<FakeUi> Run(FakeUi ui, SessionMode mode, bool? vision = null, int deferAbove = 10, int? modelDeferAbove = null, int? backendDeferAbove = null)
    {
        var settings = new HarnessSettings
        {
            UserSettings = new UserSettings
            {
                UserModels = [new ModelConfig { Id = "fake", Endpoint = _server.Endpoint, ContextSize = 40960, Vision = vision, DeferToolsAbove = modelDeferAbove }],
                RequestTimeout = 30,
                DeferToolsAbove = deferAbove,
                McpServers = { ["unity"] = new McpServerConfig { Url = "http://localhost:8090/mcp" } }
            },
            AppState = new AppState { ActiveModel = "fake" }
        };
        ModelCatalog? catalog = null;
        if (backendDeferAbove is not null)
        {
            settings.UserSettings.UserModels[0].Endpoint = null;
            settings.UserSettings.Backends = [new Backends { Id = "b", Endpoint = _server.Endpoint, DeferToolsAbove = backendDeferAbove }];
            catalog = new ModelCatalog(settings);
            await catalog.LoadAsync(TestContext.Current.CancellationToken);
        }
        _ws.Session.SetSessionMode(mode);
        await using var mcp = new McpManager(settings.UserSettings) { TransportFactory = _unity.Connect };
        var loop = new AgenticLoop(settings, _ws.Session, [new ReadFile()], ui, new Logger.Logger(), new CommandHandler(settings, _ws.Session, catalog), catalog, mcp);
        await mcp.StartAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        Assert.Equal("", await loop.ExecuteLoop(TestContext.Current.CancellationToken));
        return ui;
    }

    private List<string> ToolNames(int request) => [.. _server.Requests[request]["tools"]!.AsArray().Select(t => (string)t!["function"]!["name"]!)];

    [Fact]
    public async Task Mcp_tools_reach_the_model_after_the_built_in_tools_and_run_after_a_confirm()
    {
        _server.CallTool("unity__make_cube", new { x = "big" }).Reply("made it");
        var ui = new FakeUi("make a cube") { ConfirmAnswer = true };

        await Run(ui, SessionMode.Manual);

        Assert.Equal(["read_file", "unity__read_scene", "unity__make_cube"], ToolNames(0));
        var last = _server.MessagesOf(1)[^1]!;
        Assert.Equal("ran make_cube", UntrustedInput.Unwrap((string?)last["content"] ?? ""));
        Assert.Contains(ui.Confirms, c => c.Contains("not limited to the workspace"));
    }

    private void ManyTools()
    {
        _unity.Tools = [.. Enumerable.Range(1, new UserSettings().DeferToolsAbove + 2).Select(i => FakeMcpServer.Tool($"tool{i}", readOnly: true, description: i == 7 ? "Paint the terrain. Uses brushes." : null))];
    }

    [Fact]
    public async Task Restricted_mode_sends_no_mcp_tools()
    {
        _server.Reply("ok");

        await Run(new FakeUi("hi"), SessionMode.Restricted);

        Assert.Equal(["read_file"], ToolNames(0));
    }

    [Fact]
    public async Task Restricted_mode_does_not_offer_deferred_mcp_tools_in_tool_search()
    {
        ManyTools();
        _server.CallTool("tool_search", new { query = "select:unity__tool3" }).Reply("done");

        var ui = await Run(new FakeUi("use tool3"), SessionMode.Restricted);

        Assert.Equal(["read_file"], ToolNames(0));
        Assert.StartsWith("error", Assert.Single(ui.ToolResults).Result);
        Assert.DoesNotContain("unity__tool3", ToolNames(1));
    }

    [Fact]
    public async Task Leaving_restricted_mode_mid_session_defers_many_mcp_tools_behind_tool_search()
    {
        ManyTools();
        _server.Reply("one").Reply("two");

        await Run(new FakeUi("first", "/session-mode auto", "second"), SessionMode.Restricted);

        Assert.Equal(["read_file"], ToolNames(0));
        Assert.Equal(["read_file", "tool_search"], ToolNames(1));
    }

    [Fact]
    public async Task Many_mcp_tools_are_deferred_behind_tool_search_and_load_on_select()
    {
        ManyTools();
        _server.CallTool("tool_search", new { query = "select:unity__tool3" }).CallTool("unity__tool3", new { x = "a" }).Reply("done");

        await Run(new FakeUi("use tool3"), SessionMode.Auto);

        Assert.Equal(["read_file", "tool_search"], ToolNames(0));
        var search0 = _server.Requests[0]["tools"]!.AsArray()[1]!["function"]!["description"]!.GetValue<string>();
        Assert.Contains("- unity__tool7: [MCP server unity] Paint the terrain.", search0);
        Assert.Equal(["read_file", "tool_search", "unity__tool3"], ToolNames(1));
        var search1 = _server.Requests[1]["tools"]!.AsArray()[1]!["function"]!["description"]!.GetValue<string>();
        Assert.Equal(search0, search1);
        Assert.Equal("ran tool3", UntrustedInput.Unwrap((string?)_server.MessagesOf(2)[^1]!["content"] ?? ""));
    }

    [Fact]
    public async Task Keyword_search_loads_the_best_match_and_clear_unloads_it()
    {
        ManyTools();
        _server.CallTool("tool_search", new { query = "terrain brush", max_results = 1 }).Reply("loaded").Reply("after clear");

        await Run(new FakeUi("paint", "/clear", "again"), SessionMode.Auto);

        Assert.Contains("unity__tool7", ToolNames(1));
        Assert.Equal(["read_file", "tool_search"], ToolNames(2));
    }

    [Fact]
    public async Task Few_mcp_tools_are_sent_in_full_without_tool_search()
    {
        _server.Reply("ok");

        await Run(new FakeUi("hi"), SessionMode.Auto);

        Assert.DoesNotContain("tool_search", ToolNames(0));
    }

    [Fact]
    public async Task Defer_tools_above_0_sends_every_mcp_tool_in_full()
    {
        ManyTools();
        _server.Reply("ok");

        await Run(new FakeUi("hi"), SessionMode.Auto, deferAbove: 0);

        Assert.DoesNotContain("tool_search", ToolNames(0));
        Assert.Equal(new UserSettings().DeferToolsAbove + 3, ToolNames(0).Count);
    }

    [Fact]
    public async Task The_model_defer_tools_above_wins_over_the_general_value()
    {
        ManyTools();
        _server.Reply("ok");

        await Run(new FakeUi("hi"), SessionMode.Auto, modelDeferAbove: 0);

        Assert.DoesNotContain("tool_search", ToolNames(0));
        Assert.Equal(new UserSettings().DeferToolsAbove + 3, ToolNames(0).Count);
    }

    [Fact]
    public async Task The_backend_defer_tools_above_applies_when_the_model_has_none()
    {
        ManyTools();
        _server.ModelsJson = """{"object":"list","data":[{"id":"fake","owned_by":"vllm","max_model_len":40960}]}""";
        _server.Reply("ok");

        await Run(new FakeUi("hi"), SessionMode.Auto, backendDeferAbove: 0);

        Assert.DoesNotContain("tool_search", ToolNames(0));
    }

    [Fact]
    public async Task The_model_defer_tools_above_wins_over_the_backend_value()
    {
        ManyTools();
        _server.ModelsJson = """{"object":"list","data":[{"id":"fake","owned_by":"vllm","max_model_len":40960}]}""";
        _server.Reply("ok");

        await Run(new FakeUi("hi"), SessionMode.Auto, deferAbove: 0, modelDeferAbove: 10, backendDeferAbove: 0);

        Assert.Equal(["read_file", "tool_search"], ToolNames(0));
    }

    [Fact]
    public async Task A_higher_defer_tools_above_keeps_many_mcp_tools_in_full()
    {
        ManyTools();
        _server.Reply("ok");

        await Run(new FakeUi("hi"), SessionMode.Auto, deferAbove: 50);

        Assert.DoesNotContain("tool_search", ToolNames(0));
        Assert.Contains("unity__tool12", ToolNames(0));
    }

    private const string Png = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg==";

    private void ScreenshotTool()
    {
        _unity.OnCall = (_, _) => new JsonObject
        {
            ["content"] = new JsonArray(
                (JsonNode)new JsonObject { ["type"] = "text", ["text"] = "the scene" },
                (JsonNode)new JsonObject { ["type"] = "image", ["mimeType"] = "image/png", ["data"] = Png })
        };
    }

    [Fact]
    public async Task An_image_from_an_mcp_tool_reaches_a_vision_model_after_the_tool_results()
    {
        ScreenshotTool();
        _server.CallTools(("unity__read_scene", new { }), ("unity__read_scene", new { a = 1 })).Reply("I see a pixel");
        var ui = new FakeUi("look at the scene") { ConfirmAnswer = true };

        await Run(ui, SessionMode.Auto);

        var messages = _server.MessagesOf(1);
        Assert.Equal(["assistant", "tool", "tool", "user"], messages.TakeLast(4).Select(m => (string?)m!["role"]));
        Assert.Equal("the scene\n[image 1: 1x1 image/png, attached]", UntrustedInput.Unwrap((string?)messages[^2]!["content"] ?? ""));
        var parts = messages[^1]!["content"]!.AsArray();
        Assert.Equal(["text", "image_url", "image_url"], parts.Select(p => (string?)p!["type"]));
        Assert.Equal("data:image/png;base64," + Png, (string?)parts[1]!["image_url"]!["url"]);
        Assert.Contains(ui.Infos, i => i.Contains("image from the tool: unity__read_scene image 1 1x1"));
    }

    [Fact]
    public async Task A_model_without_vision_gets_only_the_image_marker()
    {
        ScreenshotTool();
        _server.CallTool("unity__read_scene", new { }).Reply("ok");

        await Run(new FakeUi("look"), SessionMode.Auto, vision: false);

        var messages = _server.MessagesOf(1);
        Assert.Equal("the scene\n[image omitted: image/png]", UntrustedInput.Unwrap((string?)messages[^1]!["content"] ?? ""));
        Assert.DoesNotContain(messages, m => m!["content"] is JsonArray);
    }

    [Fact]
    public async Task Plan_mode_blocks_an_mcp_tool_that_can_change_things_but_allows_a_read_only_one()
    {
        _server.CallTools(("unity__make_cube", new { }), ("unity__read_scene", new { })).Reply("ok");

        await Run(new FakeUi("look"), SessionMode.Plan);

        var messages = _server.MessagesOf(1);
        Assert.StartsWith("blocked:", (string?)messages[^2]!["content"]);
        Assert.Equal("ran read_scene", UntrustedInput.Unwrap((string?)messages[^1]!["content"] ?? ""));
        Assert.Single(_unity.Last.Sent, m => JsonRpc.Text(m["method"]) == "tools/call");
    }
}
