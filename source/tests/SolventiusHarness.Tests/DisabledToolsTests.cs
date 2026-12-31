using SolventiusHarness.Core;
using SolventiusHarness.Mcp;
using SolventiusHarness.Tools;

namespace SolventiusHarness.Tests;

public class DisabledToolsTests : IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly TestWorkspace _ws = new();
    private static readonly string[] BuiltIn = ["read_file", "edit_file", "run_shell", "web_fetch"];

    public void Dispose()
    {
        _ws.Dispose();
    }

    private string FilePath => DisabledTools.PathIn(_ws.Root);

    private CommandHandler Handler(IReadOnlyList<McpServerState>? servers = null)
    {
        return new CommandHandler(new HarnessSettings(), _ws.Session)
        {
            BuiltInToolNames = () => [.. BuiltIn, ToolSearch.ToolName],
            McpServers = () => servers ?? []
        };
    }

    private static async Task<McpManager> ConnectedMcp(params string[] names)
    {
        var settings = new UserSettings();
        var fakes = new Dictionary<string, FakeMcpServer>();
        foreach (var name in names)
        {
            settings.McpServers[name] = new McpServerConfig { Url = $"http://localhost/{name}" };
            fakes[name] = new FakeMcpServer();
        }
        var mcp = new McpManager(settings) { TransportFactory = s => fakes[s.Name].Connect(s), CredentialsPath = Path.Combine(Path.GetTempPath(), $"mcp-creds-{Guid.NewGuid():N}") };
        await mcp.StartAsync(TimeSpan.FromSeconds(5), Ct);
        return mcp;
    }

    [Fact]
    public void Load_reads_one_name_per_line_and_skips_blank_lines_and_comments()
    {
        _ws.Write(".solv/.toolsignore", "# off here\nrun_shell\n\n  web_fetch  \n");
        var disabled = new DisabledTools();

        Assert.Null(disabled.Load(_ws.Root));

        Assert.Equal(["run_shell", "web_fetch"], disabled.Sorted());
        Assert.True(disabled.Contains("RUN_SHELL"));
        Assert.False(disabled.Contains("read_file"));
    }

    [Fact]
    public void Load_without_a_file_or_a_workspace_turns_nothing_off()
    {
        var disabled = new DisabledTools();
        disabled.Set(_ws.Root, ["run_shell"], true);
        File.Delete(FilePath);

        disabled.Load(_ws.Root);
        Assert.Empty(disabled.Sorted());

        disabled.Set(_ws.Root, ["run_shell"], true);
        disabled.Load(null);
        Assert.Empty(disabled.Sorted());
    }

    [Fact]
    public void Set_saves_the_file_and_a_new_load_reads_it_back()
    {
        var disabled = new DisabledTools();
        int before = disabled.Version;

        Assert.Null(disabled.Set(_ws.Root, ["web_fetch", "run_shell"], true));
        Assert.True(disabled.Version > before);
        Assert.Equal(["run_shell", "web_fetch"], File.ReadAllLines(FilePath));

        Assert.Null(disabled.Set(_ws.Root, ["web_fetch"], false));
        var other = new DisabledTools();
        other.Load(_ws.Root);
        Assert.Equal(["run_shell"], other.Sorted());
    }

    [Fact]
    public void A_disabled_tool_is_removed_from_the_session()
    {
        _ws.Session.DisabledTools.Set(_ws.Root, ["run_shell"], true);

        Assert.True(_ws.Session.ToolRemoved(new RunShell()));
        Assert.False(_ws.Session.ToolRemoved(new ReadFile()));
    }

    [Fact]
    public void Start_lines_are_empty_when_nothing_is_off()
    {
        Assert.Empty(DisabledTools.StartLines([], BuiltIn, []));
    }

    [Fact]
    public async Task Start_lines_split_built_in_and_mcp_tools_and_count_per_server()
    {
        await using var mcp = await ConnectedMcp("unity");
        var servers = new List<McpServerState>(mcp.Servers) { new("figma", new McpServerConfig { Url = "http://localhost/figma" }) };

        var lines = DisabledTools.StartLines(["figma__x", "run_shell", "typo", "unity__make_cube", "unity__read_scene", "web_fetch"], BuiltIn, servers);

        Assert.Equal(["Disabled tools: run_shell, typo (unknown), web_fetch", "Disabled MCP tools: figma (1, not connected), unity (2)"], lines);
    }

    [Fact]
    public void Start_lines_mark_a_server_that_is_not_configured_as_not_connected()
    {
        var lines = DisabledTools.StartLines(["gone__tool"], BuiltIn, []);

        Assert.Equal(["Disabled MCP tools: gone (1, not connected)"], lines);
    }

    [Fact]
    public async Task Listing_marks_off_tools_and_names_that_match_nothing()
    {
        await using var mcp = await ConnectedMcp("unity");

        string text = DisabledTools.Listing(["gone__tool", "run_shell", "unity__make_cube"], BuiltIn, mcp.Servers, FilePath);

        Assert.Contains("  ✓ read_file", text);
        Assert.Contains("  · run_shell", text);
        Assert.Contains("MCP unity:", text);
        Assert.Contains("  · unity__make_cube", text);
        Assert.Contains("  ✓ unity__read_scene", text);
        Assert.Contains("not found now", text);
        Assert.Contains("  · gone__tool", text);
        Assert.EndsWith($"Saved in {FilePath}", text);
    }

    [Fact]
    public void Tools_off_turns_tools_off_and_saves_them()
    {
        string result = Handler().ExecuteCommand("/tools off RUN_SHELL web_fetch");

        Assert.Contains("Turned off for this workspace: run_shell, web_fetch.", result);
        Assert.Contains($"Saved in {FilePath}", result);
        Assert.True(_ws.Session.DisabledTools.Contains("run_shell"));
        Assert.Equal(["run_shell", "web_fetch"], File.ReadAllLines(FilePath));
    }

    [Fact]
    public void Tools_on_turns_a_tool_on_again()
    {
        var handler = Handler();
        handler.ExecuteCommand("/tools off run_shell web_fetch");

        string result = handler.ExecuteCommand("/tools on run_shell read_file");

        Assert.Contains("Turned on for this workspace: run_shell.", result);
        Assert.Contains("read_file is not turned off.", result);
        Assert.Equal(["web_fetch"], File.ReadAllLines(FilePath));
    }

    [Fact]
    public void Tools_off_refuses_unknown_names_and_tool_search()
    {
        string result = Handler().ExecuteCommand("/tools off nope tool_search");

        Assert.Contains("Unknown tool: nope.", result);
        Assert.Contains("tool_search cannot be turned off", result);
        Assert.DoesNotContain("Turned off", result);
        Assert.False(File.Exists(FilePath));
    }

    [Fact]
    public async Task Tools_off_takes_a_tool_of_a_known_server_that_does_not_list_it_now()
    {
        await using var mcp = await ConnectedMcp("unity");
        var handler = Handler(mcp.Servers);

        string known = handler.ExecuteCommand("/tools off unity__make_cube");
        string later = handler.ExecuteCommand("/tools off unity__future");

        Assert.Contains("Turned off for this workspace: unity__make_cube.", known);
        Assert.Contains("Turned off for this workspace: unity__future.", later);
        Assert.Contains("It stays off if unity adds it.", later);
        Assert.Contains("Unknown tool: other__x.", handler.ExecuteCommand("/tools off other__x"));
    }

    [Fact]
    public void Tools_needs_a_workspace_to_save()
    {
        var session = new SessionData();
        var handler = new CommandHandler(new HarnessSettings(), session) { BuiltInToolNames = () => BuiltIn };

        Assert.Contains("There is no workspace", handler.ExecuteCommand("/tools off run_shell"));
        Assert.False(session.DisabledTools.Contains("run_shell"));
    }

    [Fact]
    public void Tools_without_a_value_lists_the_tools()
    {
        var handler = Handler();
        handler.ExecuteCommand("/tools off run_shell");

        string list = handler.ExecuteCommand("/tools");

        Assert.Contains("  · run_shell", list);
        Assert.Contains("  ✓ read_file", list);
        Assert.DoesNotContain(ToolSearch.ToolName, list);
    }

    [Fact]
    public void Tools_completion_offers_off_and_on_then_tool_names()
    {
        var handler = Handler();
        handler.ExecuteCommand("/tools off run_shell");
        var spec = handler.CommandSpecs().Single(s => s.Name == Commands.Tools);

        Assert.Equal(["off", "on"], spec.Values!("").Select(v => v.Value));
        Assert.Equal(["on run_shell"], spec.Values!("on ").Select(v => v.Value));
        var off = spec.Values!("off ").Select(v => v.Value).ToList();
        Assert.Contains("off read_file", off);
        Assert.DoesNotContain("off run_shell", off);
        Assert.DoesNotContain("off tool_search", off);
    }

    [Theory]
    [InlineData("edit")]
    [InlineData("create")]
    [InlineData("read")]
    public async Task File_tools_refuse_the_tools_file(string action)
    {
        _ws.Session.SetSessionMode(SessionMode.Full);
        _ws.Write(".solv/.toolsignore", "run_shell\n");

        string result = action switch
        {
            "edit" => await _ws.Run(new EditFile(), new { path = ".solv/.toolsignore", old_string = "run_shell", new_string = "" }),
            "create" => await _ws.Run(new CreateFile(), new { path = ".solv/.toolsignore", content = "" }),
            _ => await _ws.Run(new ReadFile(), new { path = ".solv/.toolsignore" })
        };

        Assert.Equal(ToolContext.BlockedError, result);
        Assert.Equal("run_shell\n", File.ReadAllText(FilePath));
    }

    [Fact]
    public async Task Recursive_delete_refuses_a_folder_that_holds_the_tools_file()
    {
        _ws.Session.SetSessionMode(SessionMode.Full);
        _ws.Write(".solv/.toolsignore", "run_shell\n");

        string result = await _ws.Run(new DeleteFileOrFolder(), new { path = ".solv", recursive = true });

        Assert.StartsWith("error: the folder holds a path that file tools may not delete", result);
        Assert.True(File.Exists(FilePath));
    }

    [Fact]
    public void A_shell_command_that_names_the_tools_file_is_seen_as_blocked()
    {
        Assert.True(WorkspaceIgnores.BlocksPath(_ws.Root, FilePath));
        Assert.True(_ws.Context.IsBlockedPath(".solv/.toolsignore"));
    }

    [Fact]
    public void Unreadable_toolsignore_keeps_existing_disabled_tools()
    {
        var disabled = new DisabledTools();
        disabled.Set(_ws.Root, ["run_shell"], true);
        using var locked = new FileStream(FilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        string? warning = disabled.Load(_ws.Root);

        if (OperatingSystem.IsWindows())
        {
            Assert.NotNull(warning);
            Assert.True(disabled.Contains("run_shell"));
        }
    }
}
