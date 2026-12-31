using System.Text.Json.Nodes;

using SolventiusHarness.Mcp;

namespace SolventiusHarness.Tests;

public class McpManagerTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly Dictionary<string, FakeMcpServer> _fakes = [];

    private McpManager Manager(UserSettings settings)
    {
        return new McpManager(settings) { TransportFactory = s => _fakes[s.Name].Connect(s), CredentialsPath = Path.Combine(Path.GetTempPath(), $"mcp-creds-{Guid.NewGuid():N}") };
    }

    private (UserSettings Settings, McpManager Manager) Setup(params string[] names)
    {
        var settings = new UserSettings();
        foreach (var name in names)
        {
            settings.McpServers[name] = new McpServerConfig { Url = $"http://localhost/{name}" };
            _fakes[name] = new FakeMcpServer();
        }
        return (settings, Manager(settings));
    }

    [Fact]
    public async Task Start_connects_every_server_and_lists_their_tools_in_settings_order()
    {
        var (_, mcp) = Setup("unity", "figma");

        var warnings = await mcp.StartAsync(TimeSpan.FromSeconds(5), Ct);

        Assert.Empty(warnings);
        Assert.Equal(["unity__read_scene", "unity__make_cube", "figma__read_scene", "figma__make_cube"], mcp.Tools.Select(t => t.Name));
        Assert.All(mcp.Servers, s => Assert.Equal(McpStatus.Connected, s.Status));
    }

    [Fact]
    public async Task One_unreachable_server_warns_and_the_others_still_load()
    {
        var (_, mcp) = Setup("unity", "figma");
        _fakes["figma"].Reachable = false;

        var warnings = await mcp.StartAsync(TimeSpan.FromSeconds(5), Ct);

        var warning = Assert.Single(warnings);
        Assert.Contains("figma", warning);
        Assert.Contains("Is the app open?", warning);
        Assert.Equal(2, mcp.Tools.Count);
        Assert.Equal(McpStatus.Failed, mcp.Find("figma")!.Status);
    }

    [Fact]
    public async Task Disabled_servers_do_not_connect()
    {
        var (settings, mcp) = Setup("unity");
        settings.McpServers["unity"].Disabled = true;
        mcp = Manager(settings);

        await mcp.StartAsync(TimeSpan.FromSeconds(5), Ct);

        Assert.Empty(_fakes["unity"].Connections);
        Assert.Empty(mcp.Tools);
        Assert.Equal(McpStatus.Off, mcp.Find("unity")!.Status);
    }

    [Fact]
    public async Task Enabled_tools_filters_what_the_model_sees()
    {
        var (settings, _) = Setup("unity");
        settings.McpServers["unity"].EnabledTools = ["MAKE_CUBE"];
        var mcp = Manager(settings);

        await mcp.StartAsync(TimeSpan.FromSeconds(5), Ct);

        Assert.Equal(["unity__make_cube"], mcp.Tools.Select(t => t.Name));
        Assert.Equal(2, mcp.Find("unity")!.AllToolNames.Count);
        Assert.Contains("1 of 2", mcp.Describe());
    }

    [Fact]
    public async Task Reconnect_with_the_same_tools_keeps_the_tool_list_and_its_version()
    {
        var (_, mcp) = Setup("unity");
        await mcp.StartAsync(TimeSpan.FromSeconds(5), Ct);
        int version = mcp.Version;
        var tools = mcp.Tools;

        await mcp.RetryAsync("unity", Ct);

        Assert.Equal(version, mcp.Version);
        Assert.Same(tools, mcp.Tools);
        Assert.Equal(2, _fakes["unity"].Connections.Count);
    }

    [Fact]
    public async Task A_server_that_drops_out_keeps_its_tools_in_the_list()
    {
        var (_, mcp) = Setup("unity");
        await mcp.StartAsync(TimeSpan.FromSeconds(5), Ct);
        int version = mcp.Version;
        _fakes["unity"].Last.Open = false;
        _fakes["unity"].Reachable = false;

        var result = await mcp.CallToolAsync("unity", "make_cube", new JsonObject(), 1000, Ct);

        Assert.StartsWith("error: MCP server unity not reachable", result);
        Assert.Contains("/mcp retry", result);
        Assert.Equal(version, mcp.Version);
        Assert.Equal(2, mcp.Tools.Count);
    }

    [Fact]
    public async Task Changed_tools_on_reconnect_change_the_list_and_the_version()
    {
        var (_, mcp) = Setup("unity");
        await mcp.StartAsync(TimeSpan.FromSeconds(5), Ct);
        int version = mcp.Version;
        _fakes["unity"].Tools.Add(FakeMcpServer.Tool("delete_all"));

        await mcp.RetryAsync(null, Ct);

        Assert.NotEqual(version, mcp.Version);
        Assert.Contains(mcp.Tools, t => t.Name == "unity__delete_all");
    }

    [Fact]
    public async Task A_call_runs_the_tool_and_formats_the_result()
    {
        var (_, mcp) = Setup("unity");
        await mcp.StartAsync(TimeSpan.FromSeconds(5), Ct);
        _fakes["unity"].OnCall = (name, args) => new JsonObject { ["content"] = new JsonArray((JsonNode)new JsonObject { ["type"] = "text", ["text"] = $"{name} {args["x"]}" }) };

        var result = await mcp.CallToolAsync("unity", "make_cube", new JsonObject { ["x"] = "big" }, 1000, Ct);

        Assert.Equal("make_cube big", result);
    }

    [Fact]
    public async Task A_disconnected_server_reconnects_by_itself_on_a_call()
    {
        var (_, mcp) = Setup("unity");
        await mcp.StartAsync(TimeSpan.FromSeconds(5), Ct);
        _fakes["unity"].Last.Open = false;

        var result = await mcp.CallToolAsync("unity", "make_cube", new JsonObject(), 1000, Ct);

        Assert.Equal("ran make_cube", result);
        Assert.Equal(2, _fakes["unity"].Connections.Count);
        Assert.Equal(McpStatus.Connected, mcp.Find("unity")!.Status);
    }

    [Fact]
    public async Task A_call_that_never_reached_the_server_is_retried_once_after_reconnecting()
    {
        var (_, mcp) = Setup("unity");
        await mcp.StartAsync(TimeSpan.FromSeconds(5), Ct);
        int failures = 0;
        _fakes["unity"].FailCall = _ => failures++ == 0 ? new McpTransportException("session expired", delivered: false) : null;

        var result = await mcp.CallToolAsync("unity", "make_cube", new JsonObject(), 1000, Ct);

        Assert.Equal("ran make_cube", result);
        Assert.Equal(2, failures);
        Assert.Equal(2, _fakes["unity"].Connections.Count);
    }

    [Fact]
    public async Task A_call_that_failed_after_it_was_sent_is_not_retried()
    {
        var (_, mcp) = Setup("unity");
        await mcp.StartAsync(TimeSpan.FromSeconds(5), Ct);
        int calls = 0;
        _fakes["unity"].FailCall = _ =>
        {
            calls++;
            return new McpTransportException("the server process ended", delivered: true);
        };

        var result = await mcp.CallToolAsync("unity", "make_cube", new JsonObject(), 1000, Ct);

        Assert.StartsWith("error: the MCP server unity failed during the call", result);
        Assert.Contains("may or may not have happened", result);
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task A_second_undelivered_failure_gives_up()
    {
        var (_, mcp) = Setup("unity");
        await mcp.StartAsync(TimeSpan.FromSeconds(5), Ct);
        _fakes["unity"].FailCall = _ => new McpTransportException("refused", delivered: false);

        var result = await mcp.CallToolAsync("unity", "make_cube", new JsonObject(), 1000, Ct);

        Assert.StartsWith("error: the MCP server unity is not reachable", result);
        Assert.Equal(2, _fakes["unity"].Connections.Count);
    }

    [Fact]
    public async Task A_timeout_on_an_open_connection_keeps_the_server_connected()
    {
        var (_, mcp) = Setup("unity");
        await mcp.StartAsync(TimeSpan.FromSeconds(5), Ct);
        int calls = 0;
        _fakes["unity"].FailCall = _ => calls++ == 0 ? new McpTransportException("no answer after 120 s", delivered: true) : null;

        var first = await mcp.CallToolAsync("unity", "make_cube", new JsonObject(), 1000, Ct);
        var status = mcp.Find("unity")!.Status;
        var second = await mcp.CallToolAsync("unity", "make_cube", new JsonObject(), 1000, Ct);

        Assert.StartsWith("error:", first);
        Assert.Equal(McpStatus.Connected, status);
        Assert.Equal("ran make_cube", second);
        Assert.Single(_fakes["unity"].Connections);
    }

    [Fact]
    public async Task A_server_with_broken_tool_data_fails_cleanly_instead_of_throwing()
    {
        var (_, mcp) = Setup("odd");
        _fakes["odd"].Tools = [new JsonObject { ["name"] = "t", ["annotations"] = new JsonArray() }];
        var settings = new UserSettings { McpServers = { ["odd"] = new McpServerConfig { Url = "http://localhost/odd" } } };
        var odd = new McpManager(settings) { TransportFactory = s => _fakes["odd"].Connect(s) };

        var warnings = await odd.StartAsync(TimeSpan.FromSeconds(5), Ct);

        Assert.Empty(warnings);
        Assert.Single(odd.Tools);
    }

    [Fact]
    public async Task A_connect_that_ends_after_removal_closes_its_client()
    {
        var settings = new UserSettings { McpServers = { ["slow"] = new McpServerConfig { Url = "http://localhost/slow" } } };
        var fake = new FakeMcpServer();
        var slow = new McpManager(settings)
        {
            TransportFactory = s =>
            {
                var transport = (FakeMcpTransport)fake.Connect(s);
                transport.Delay = TimeSpan.FromMilliseconds(200);
                return transport;
            }
        };
        var start = slow.StartAsync(TimeSpan.FromSeconds(5), Ct);
        await Task.Delay(50, Ct);

        slow.EditSettings(s => s.Clear());
        await slow.ApplySettingsAsync(Ct);
        await start;

        Assert.True(fake.Last.Disposed);
        Assert.Empty(slow.Tools);
    }

    [Fact]
    public void Only_header_and_env_values_become_secrets()
    {
        var (_, mcp) = Setup();
        string name = $"SOLV_TEST_PATHLIKE_{Guid.NewGuid():N}".ToUpperInvariant();
        string value = $"C:/plain/folder/{Guid.NewGuid():N}";
        Environment.SetEnvironmentVariable(name, value);
        try
        {
            mcp.Expand($"${{{name}}}/server.js", secret: false);
            Assert.Equal($"{value}/x", Core.Secrets.Hide($"{value}/x"));

            mcp.Expand($"${{{name}}}", secret: true);
            Assert.Equal("[hidden]/x", Core.Secrets.Hide($"{value}/x"));
        }
        finally
        {
            Environment.SetEnvironmentVariable(name, null);
        }
    }

    [Fact]
    public async Task Calls_to_a_removed_or_turned_off_server_are_refused()
    {
        var (settings, mcp) = Setup("unity", "figma");
        await mcp.StartAsync(TimeSpan.FromSeconds(5), Ct);

        mcp.EditSettings(s => s.Remove("unity"));
        settings.McpServers["figma"] = settings.McpServers["figma"] with { Disabled = true };
        await mcp.ApplySettingsAsync(Ct);

        Assert.StartsWith("error: the MCP server unity was removed", await mcp.CallToolAsync("unity", "make_cube", new JsonObject(), 1000, Ct));
        Assert.StartsWith("error: the user turned the MCP server figma off", await mcp.CallToolAsync("figma", "make_cube", new JsonObject(), 1000, Ct));
        Assert.Empty(mcp.Tools);
        Assert.True(_fakes["unity"].Last.Disposed);
    }

    [Fact]
    public async Task Same_safe_name_from_two_servers_keeps_the_first()
    {
        var (settings, _) = Setup("a", "b");
        _fakes["a"].Tools = [FakeMcpServer.Tool("x__y")];
        _fakes["b"].Tools = [];
        settings.McpServers.Remove("b");
        settings.McpServers["a__x"] = new McpServerConfig { Url = "http://localhost/c" };
        _fakes["a__x"] = new FakeMcpServer { Tools = [FakeMcpServer.Tool("y")] };
        var mcp = Manager(settings);

        await mcp.StartAsync(TimeSpan.FromSeconds(5), Ct);

        var tool = Assert.Single(mcp.Tools);
        Assert.Equal("a", tool.Server);
    }

    [Fact]
    public async Task Many_tools_give_a_warning()
    {
        var (_, _) = Setup("big");
        _fakes["big"].Tools = [.. Enumerable.Range(0, McpManager.ManyTools + 1).Select(i => FakeMcpServer.Tool($"t{i}"))];
        var settings = new UserSettings { McpServers = { ["big"] = new McpServerConfig { Url = "http://localhost/big" } } };
        var mcp = Manager(settings);

        var warnings = await mcp.StartAsync(TimeSpan.FromSeconds(5), Ct);

        Assert.Contains(warnings, w => w.Contains("enabled_tools"));
    }

    [Fact]
    public async Task A_slow_server_is_reported_later_as_a_notice()
    {
        var (_, mcp) = Setup("slow");
        var gate = new TaskCompletionSource();
        var slow = new McpManager(new UserSettings { McpServers = { ["slow"] = new McpServerConfig { Url = "http://localhost/slow" } } })
        {
            TransportFactory = s =>
            {
                var transport = (FakeMcpTransport)_fakes["slow"].Connect(s);
                transport.Delay = TimeSpan.FromMilliseconds(300);
                return transport;
            }
        };

        var warnings = await slow.StartAsync(TimeSpan.FromMilliseconds(50), Ct);

        Assert.Contains(warnings, w => w.Contains("still connecting"));
        for (int i = 0; i < 100 && slow.Find("slow")!.Status != McpStatus.Connected; i++)
        {
            await Task.Delay(20, Ct);
        }
        await Task.Delay(50, Ct);
        Assert.Contains(slow.TakeNotices(), n => n.Contains("connected: 2 tool(s)"));
    }

    [Fact]
    public void Variables_come_from_the_environment_or_the_credentials_file()
    {
        var (_, mcp) = Setup();
        string name = $"SOLV_TEST_MCP_{Guid.NewGuid():N}".ToUpperInvariant();
        Environment.SetEnvironmentVariable(name, "from-env-12345");
        try
        {
            Assert.Equal("Bearer from-env-12345", mcp.Expand($"Bearer ${{{name}}}"));
        }
        finally
        {
            Environment.SetEnvironmentVariable(name, null);
        }
        Core.Credentials.Save(mcp.CredentialsPath, name, "from-file-12345");
        Assert.Equal("from-file-12345", mcp.Expand($"${{{name}}}"));
        var error = Assert.Throws<McpException>(() => mcp.Expand("${SOLV_SURELY_NOT_SET_9876}"));
        Assert.Contains("SOLV_SURELY_NOT_SET_9876", error.Message);
        File.Delete(mcp.CredentialsPath);
    }

    [Fact]
    public async Task A_missing_variable_fails_the_connect_with_its_name()
    {
        var settings = new UserSettings { McpServers = { ["x"] = new McpServerConfig { Url = "http://localhost/mcp", Headers = new() { ["Authorization"] = "Bearer ${SOLV_SURELY_NOT_SET_9876}" } } } };
        var mcp = new McpManager(settings);

        var warnings = await mcp.StartAsync(TimeSpan.FromSeconds(5), Ct);

        Assert.Contains(warnings, w => w.Contains("SOLV_SURELY_NOT_SET_9876"));
    }

    [Theory]
    [InlineData("npx -y @playwright/mcp@latest", new[] { "npx", "-y", "@playwright/mcp@latest" })]
    [InlineData("\"C:\\Program Files\\x.exe\" --dir 'a b'", new[] { "C:\\Program Files\\x.exe", "--dir", "a b" })]
    [InlineData("  a   \"\"  b ", new[] { "a", "", "b" })]
    public void Command_lines_split_like_a_shell(string line, string[] expected)
    {
        Assert.Equal(expected, McpManager.SplitCommandLine(line));
    }

    [Fact]
    public void Command_lines_join_back_with_quotes_where_needed()
    {
        var parts = new List<string> { "--dir", "a b", "" };

        string line = McpManager.JoinCommandLine("C:\\Program Files\\x.exe", parts);

        Assert.Equal(["C:\\Program Files\\x.exe", "--dir", "a b", ""], McpManager.SplitCommandLine(line));
    }

    [Theory]
    [InlineData("unity", null)]
    [InlineData("my-app_2", null)]
    [InlineData("", "The name is empty.")]
    [InlineData("a b", "Use only letters, digits, - and _.")]
    public void Names_are_checked(string name, string? problem)
    {
        Assert.Equal(problem, McpManager.CheckName(name));
    }

    [Fact]
    public async Task Test_connects_once_without_registering_the_server()
    {
        var (_, mcp) = Setup();
        _fakes["probe"] = new FakeMcpServer();

        var (ok, message, tools) = await mcp.TestAsync("probe", new McpServerConfig { Url = "http://localhost/p" }, Ct);

        Assert.True(ok);
        Assert.Contains("2 tool(s)", message);
        Assert.Equal(["read_scene", "make_cube"], tools);
        Assert.Empty(mcp.Servers);
        Assert.True(_fakes["probe"].Last.Disposed);
    }

    [Fact]
    public async Task Dispose_closes_every_connection()
    {
        var (_, mcp) = Setup("unity", "figma");
        await mcp.StartAsync(TimeSpan.FromSeconds(5), Ct);

        await mcp.DisposeAsync();

        Assert.True(_fakes["unity"].Last.Disposed);
        Assert.True(_fakes["figma"].Last.Disposed);
    }

    [Fact]
    public void Command_lines_round_trip_trailing_backslashes_and_single_quotes()
    {
        var args = new List<string> { @"C:\My Folder\", "don't", @"a\" + "\"b" };

        string joined = McpManager.JoinCommandLine(@"C:\Program Files\srv.exe", args);
        var split = McpManager.SplitCommandLine(joined);

        Assert.Equal([@"C:\Program Files\srv.exe", @"C:\My Folder\", "don't", @"a\" + "\"b"], split);
    }

    [Fact]
    public async Task Config_change_clears_stale_tools_on_failed_reconnect_and_disable()
    {
        var (settings, mcp) = Setup("unity");
        settings.McpServers["unity"].ReadOnly = true;
        await mcp.StartAsync(TimeSpan.FromSeconds(5), Ct);
        Assert.Equal(2, mcp.Tools.Count);

        _fakes["unity"].Reachable = false;
        settings.McpServers["unity"] = settings.McpServers["unity"] with { ReadOnly = false };
        await mcp.ApplySettingsAsync(Ct);

        Assert.Empty(mcp.Tools);
        Assert.Empty(mcp.Find("unity")!.Tools);

        _fakes["unity"].Reachable = true;
        await mcp.RetryAsync("unity", Ct);
        Assert.Equal(2, mcp.Tools.Count);

        settings.McpServers["unity"] = settings.McpServers["unity"] with { Disabled = true };
        await mcp.ApplySettingsAsync(Ct);
        Assert.Empty(mcp.Tools);
        Assert.Empty(mcp.Find("unity")!.Tools);
    }

    [Fact]
    public void Expand_uses_secret_override_without_reexpanding_placeholder_syntax()
    {
        var (_, mcp) = Setup();
        var overrides = new Dictionary<string, string> { ["TOK"] = "raw-${OTHER}-value" };

        string expanded = mcp.Expand("Bearer ${TOK}", secret: true, overrides);

        Assert.Equal("Bearer raw-${OTHER}-value", expanded);
    }

    [Fact]
    public async Task StartAsync_throws_when_cancelled()
    {
        var (_, mcp) = Setup("slow");
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => mcp.StartAsync(TimeSpan.FromSeconds(5), cts.Token));
    }

    [Fact]
    public async Task StartAsync_disposes_inflight_transport_when_cancelled_mid_connect()
    {
        var settings = new UserSettings();
        settings.McpServers["slow"] = new McpServerConfig { Url = "http://localhost/slow" };
        var fake = new FakeMcpServer();
        var started = new TaskCompletionSource();
        await using var mcp = new McpManager(settings)
        {
            TransportFactory = s =>
            {
                var transport = (FakeMcpTransport)fake.Connect(s);
                transport.Delay = TimeSpan.FromSeconds(5);
                started.TrySetResult();
                return transport;
            }
        };
        using var cts = new CancellationTokenSource();

        var start = mcp.StartAsync(TimeSpan.FromSeconds(10), cts.Token);
        await started.Task;
        await Task.Delay(30, Ct);
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => start);
        Assert.True(fake.Last.Disposed);
    }
}
