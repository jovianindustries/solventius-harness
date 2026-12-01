using System.Text.Json;

using SolventiusHarness.Core;
using SolventiusHarness.Mcp;

namespace SolventiusHarness.Tests;

public class McpWizardTests : IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly UserSettings _settings = new();
    private readonly Dictionary<string, FakeMcpServer> _fakes = [];
    private readonly string _credentials = Path.Combine(Path.GetTempPath(), $"solv-mcp-creds-{Guid.NewGuid():N}");
    private readonly McpManager _mcp;

    public McpWizardTests()
    {
        _mcp = new McpManager(_settings) { TransportFactory = s => (_fakes.TryGetValue(s.Name, out var fake) ? fake : _fakes[s.Name] = new FakeMcpServer()).Connect(s), CredentialsPath = _credentials };
    }

    public void Dispose()
    {
        File.Delete(_credentials);
    }

    private McpWizard Wizard(FakeUi ui) => new(_mcp, ui) { CredentialsPath = _credentials, ReadEnvironment = _ => null };

    private static FakeUi Ui(params string?[] answers)
    {
        var ui = new FakeUi();
        foreach (var answer in answers)
        {
            ui.Answers.Enqueue(answer);
        }
        return ui;
    }

    [Fact]
    public async Task An_app_address_with_defaults_is_saved_with_all_tools()
    {
        var ui = Ui("1", "localhost:3845/mcp", "", "1", "1", "1", "");

        var name = await Wizard(ui).RunAsync(Ct);

        Assert.Equal("app-3845", name);
        var config = _settings.McpServers["app-3845"];
        Assert.Equal("http://localhost:3845/mcp", config.Url);
        Assert.Null(config.EnabledTools);
        Assert.False(config.ReadOnly);
        Assert.Contains(ui.Infos, i => i.Contains("Connected") && i.Contains("2 tool(s)"));
    }

    [Fact]
    public async Task A_program_with_a_token_keeps_the_token_out_of_the_settings()
    {
        var ui = Ui("2", "npx -y @scope/server-figma@latest", "", "2", "", "tok-secret-123456", "2", "2", "2", "y");

        var name = await Wizard(ui).RunAsync(Ct);

        Assert.Equal("figma", name);
        var config = _settings.McpServers["figma"];
        Assert.Equal("npx", config.Command);
        Assert.Equal(["-y", "@scope/server-figma@latest"], config.Args);
        Assert.Equal("${MCP_FIGMA_TOKEN}", config.Env!["MCP_FIGMA_TOKEN"]);
        Assert.Equal(["make_cube"], config.EnabledTools);
        Assert.True(config.ReadOnly);
        Assert.Equal("tok-secret-123456", Credentials.Read(_credentials, "MCP_FIGMA_TOKEN"));
        Assert.DoesNotContain("tok-secret-123456", JsonSerializer.Serialize(_settings));
        Assert.Single(ui.SecretAsks);
    }

    [Fact]
    public async Task A_token_for_an_app_goes_in_a_bearer_header()
    {
        var ui = Ui("1", "http://127.0.0.1:9000/mcp", "pix", "2", "PIX_KEY", "secret-value-123", "", "1", "1", "");

        await Wizard(ui).RunAsync(Ct);

        Assert.Equal("Bearer ${PIX_KEY}", _settings.McpServers["pix"].Headers!["Authorization"]);
    }

    [Fact]
    public async Task A_failed_test_asks_and_no_saves_nothing()
    {
        _fakes["down"] = new FakeMcpServer { Reachable = false };
        var ui = Ui("1", "localhost:1/mcp", "down", "1", "n");

        var name = await Wizard(ui).RunAsync(Ct);

        Assert.Null(name);
        Assert.Empty(_settings.McpServers);
        Assert.Contains(ui.Warnings, w => w.Contains("Is the app open?"));
        Assert.Contains(ui.Infos, i => i.Contains("Nothing was saved"));
    }

    [Fact]
    public async Task A_failed_test_can_still_be_saved()
    {
        _fakes["down"] = new FakeMcpServer { Reachable = false };
        var ui = Ui("1", "localhost:1/mcp", "down", "1", "y", "1", "");

        Assert.Equal("down", await Wizard(ui).RunAsync(Ct));
        Assert.Null(_settings.McpServers["down"].EnabledTools);
    }

    [Fact]
    public async Task Esc_at_any_step_saves_nothing()
    {
        for (int stop = 0; stop < 6; stop++)
        {
            var answers = new List<string?> { "1", "localhost:3845/mcp", "", "1", "1", "1", "" };
            answers[stop] = null;
            var ui = Ui([.. answers]);

            Assert.Null(await Wizard(ui).RunAsync(Ct));
            Assert.Empty(_settings.McpServers);
        }
    }

    [Fact]
    public async Task A_bad_address_and_a_bad_name_are_asked_again()
    {
        var ui = Ui("1", "ftp://x", "localhost:3845/mcp", "bad name", "good", "1", "1", "1", "");

        Assert.Equal("good", await Wizard(ui).RunAsync(Ct));
        Assert.Contains(ui.Asks, a => a.Contains("is not an address"));
        Assert.Contains(ui.Asks, a => a.Contains("Use only letters"));
    }

    [Fact]
    public async Task An_existing_name_asks_before_it_is_replaced()
    {
        _settings.McpServers["unity"] = new McpServerConfig { Url = "http://old/" };
        var ui = Ui("1", "localhost:8090/mcp", "unity", "y", "1", "1", "1", "");

        Assert.Equal("unity", await Wizard(ui).RunAsync(Ct));
        Assert.Equal("http://localhost:8090/mcp", _settings.McpServers["unity"].Url);
        Assert.Single(_settings.McpServers);
    }

    [Theory]
    [InlineData("npx -y @playwright/mcp@latest", "playwright")]
    [InlineData("uvx mcp-server-git --repository .", "git")]
    [InlineData("C:\\tools\\blender-mcp.exe", "blender-mcp")]
    public async Task Names_are_suggested_from_the_command(string line, string expected)
    {
        var ui = Ui("2", line, "", "1", "1", "1", "");

        var name = await Wizard(ui).RunAsync(Ct);

        Assert.Equal(expected, name);
    }

    [Fact]
    public async Task Remove_asks_first_then_removes_and_saves()
    {
        _settings.McpServers["unity"] = new McpServerConfig { Url = "http://localhost/u" };
        await _mcp.StartAsync(TimeSpan.FromSeconds(5), Ct);
        int saves = 0;

        await McpCommands.RunAsync("remove unity", _mcp, Ui("n"), () => { saves++; return Task.CompletedTask; }, Ct, _credentials);
        Assert.Single(_settings.McpServers);

        await McpCommands.RunAsync("remove UNITY", _mcp, Ui("y"), () => { saves++; return Task.CompletedTask; }, Ct, _credentials);

        Assert.Empty(_settings.McpServers);
        Assert.Equal(1, saves);
        Assert.Empty(_mcp.Tools);
    }

    [Fact]
    public async Task Disable_keeps_the_settings_and_drops_the_tools_then_enable_brings_them_back()
    {
        _settings.McpServers["unity"] = new McpServerConfig { Url = "http://localhost/u" };
        await _mcp.StartAsync(TimeSpan.FromSeconds(5), Ct);
        Assert.Equal(2, _mcp.Tools.Count);
        int saves = 0;
        var ui = Ui();

        await McpCommands.RunAsync("disable UNITY", _mcp, ui, () => { saves++; return Task.CompletedTask; }, Ct, _credentials);

        Assert.True(_settings.McpServers["unity"].Disabled);
        Assert.Equal("http://localhost/u", _settings.McpServers["unity"].Url);
        Assert.Empty(_mcp.Tools);
        Assert.Equal(McpStatus.Off, _mcp.Find("unity")!.Status);
        Assert.Contains(ui.Infos, i => i.Contains("Disabled unity"));

        await McpCommands.RunAsync("enable unity", _mcp, ui, () => { saves++; return Task.CompletedTask; }, Ct, _credentials);

        Assert.False(_settings.McpServers["unity"].Disabled);
        Assert.Equal(2, _mcp.Tools.Count);
        Assert.Equal(2, saves);
        Assert.Contains(ui.Infos, i => i.Contains("Enabled unity: 2 tool(s)"));
    }

    [Fact]
    public async Task Disable_stops_a_server_that_is_still_connecting()
    {
        _fakes["unity"] = new FakeMcpServer { Silent = true };
        _settings.McpServers["unity"] = new McpServerConfig { Command = "relay" };
        var warnings = await _mcp.StartAsync(TimeSpan.FromMilliseconds(50), Ct);
        Assert.Contains(warnings, w => w.Contains("still connecting"));
        var ui = Ui();

        await McpCommands.RunAsync("disable unity", _mcp, ui, () => Task.CompletedTask, Ct, _credentials).WaitAsync(TimeSpan.FromSeconds(5), Ct);

        Assert.Equal(McpStatus.Off, _mcp.Find("unity")!.Status);
        Assert.Contains(ui.Infos, i => i.Contains("Disabled unity"));
        Assert.True(_fakes["unity"].Last.Disposed);
        Assert.DoesNotContain(_mcp.TakeNotices(), n => n.Contains("unity"));
    }

    [Fact]
    public async Task Retry_stops_a_stuck_connect_and_connects_again()
    {
        _fakes["unity"] = new FakeMcpServer { Silent = true };
        _settings.McpServers["unity"] = new McpServerConfig { Command = "relay" };
        await _mcp.StartAsync(TimeSpan.FromMilliseconds(50), Ct);
        var stuck = _fakes["unity"].Last;
        _fakes["unity"].Silent = false;

        string result = await _mcp.RetryAsync("unity", Ct).WaitAsync(TimeSpan.FromSeconds(5), Ct);

        Assert.Contains("unity: connected, 2 tool(s)", result);
        Assert.True(stuck.Disposed);
        Assert.Equal(McpStatus.Connected, _mcp.Find("unity")!.Status);
        Assert.Equal(2, _mcp.Tools.Count);
    }

    [Fact]
    public async Task Enable_of_a_silent_server_returns_after_the_wait_and_disable_stops_it()
    {
        var fake = new FakeMcpServer { Silent = true };
        var mcp = new McpManager(_settings) { TransportFactory = fake.Connect, CredentialsPath = _credentials, CommandWait = TimeSpan.FromMilliseconds(100) };
        _settings.McpServers["unity"] = new McpServerConfig { Command = "relay", Disabled = true };
        var ui = Ui();

        await McpCommands.RunAsync("enable unity", mcp, ui, () => Task.CompletedTask, Ct, _credentials).WaitAsync(TimeSpan.FromSeconds(5), Ct);

        Assert.Contains(ui.Infos, i => i.Contains("Enabled unity") && i.Contains("still connecting"));
        Assert.Equal(McpStatus.Connecting, mcp.Find("unity")!.Status);

        await McpCommands.RunAsync("disable unity", mcp, ui, () => Task.CompletedTask, Ct, _credentials).WaitAsync(TimeSpan.FromSeconds(5), Ct);

        Assert.Equal(McpStatus.Off, mcp.Find("unity")!.Status);
        Assert.True(fake.Last.Disposed);
        Assert.Empty(mcp.Tools);
    }

    [Fact]
    public async Task Enable_that_connects_late_reports_through_a_notice()
    {
        var fake = new FakeMcpServer();
        var mcp = new McpManager(_settings) { TransportFactory = s => { var t = (FakeMcpTransport)fake.Connect(s); t.Delay = TimeSpan.FromMilliseconds(300); return t; }, CredentialsPath = _credentials, CommandWait = TimeSpan.FromMilliseconds(50) };
        _settings.McpServers["unity"] = new McpServerConfig { Command = "relay", Disabled = true };
        var ui = Ui();

        await McpCommands.RunAsync("enable unity", mcp, ui, () => Task.CompletedTask, Ct, _credentials);
        Assert.Contains(ui.Infos, i => i.Contains("still connecting"));

        var deadline = DateTime.UtcNow.AddSeconds(5);
        List<string> notices = [];
        while (notices.Count == 0 && DateTime.UtcNow < deadline)
        {
            await Task.Delay(50, Ct);
            notices.AddRange(mcp.TakeNotices());
        }
        Assert.Contains(notices, n => n.Contains("Enabled unity: 2 tool(s)"));
        Assert.Equal(2, mcp.Tools.Count);
    }

    [Fact]
    public async Task Disable_twice_or_an_unknown_name_saves_nothing()
    {
        _settings.McpServers["unity"] = new McpServerConfig { Url = "http://localhost/u", Disabled = true };
        await _mcp.StartAsync(TimeSpan.FromSeconds(5), Ct);
        int saves = 0;
        var ui = Ui();

        await McpCommands.RunAsync("disable unity", _mcp, ui, () => { saves++; return Task.CompletedTask; }, Ct, _credentials);
        await McpCommands.RunAsync("enable blender", _mcp, ui, () => { saves++; return Task.CompletedTask; }, Ct, _credentials);

        Assert.Equal(0, saves);
        Assert.Contains(ui.Infos, i => i.Contains("already disabled"));
        Assert.Contains(ui.Errors, e => e.Contains("No MCP server is called blender"));
    }

    [Fact]
    public async Task Add_through_the_command_saves_and_connects()
    {
        int saves = 0;
        var ui = Ui("1", "localhost:3845/mcp", "", "1", "1", "1", "");

        await McpCommands.RunAsync("add", _mcp, ui, () => { saves++; return Task.CompletedTask; }, Ct, _credentials);

        Assert.Equal(1, saves);
        Assert.Equal(2, _mcp.Tools.Count);
        Assert.Contains(ui.Infos, i => i.Contains("Saved app-3845"));
    }
}
