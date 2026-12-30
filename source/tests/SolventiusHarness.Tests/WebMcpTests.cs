using System.Text.Json;
using System.Text.Json.Nodes;

using SolventiusHarness.Core;
using SolventiusHarness.Mcp;
using SolventiusHarness.Web;

namespace SolventiusHarness.Tests;

public class WebMcpTests : IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly UserSettings _settings = new();
    private readonly Dictionary<string, FakeMcpServer> _fakes = [];
    private readonly string _credentials = Path.Combine(Path.GetTempPath(), $"solv-webmcp-{Guid.NewGuid():N}");
    private readonly McpManager _mcp;
    private int _saves;

    public WebMcpTests()
    {
        _mcp = new McpManager(_settings) { TransportFactory = s => (_fakes.TryGetValue(s.Name, out var fake) ? fake : _fakes[s.Name] = new FakeMcpServer()).Connect(s), CredentialsPath = _credentials };
    }

    public void Dispose()
    {
        File.Delete(_credentials);
    }

    private (int Status, JsonNode Body) Post(object body)
    {
        var (status, json) = WebMcp.Post(_mcp, JsonSerializer.SerializeToElement(body), () => { _saves++; return null; }, _credentials);
        return (status, JsonNode.Parse(json)!);
    }

    [Fact]
    public async Task State_lists_servers_with_status_tools_and_the_token_variable_but_never_a_value()
    {
        _settings.McpServers["unity"] = new McpServerConfig { Url = "http://localhost:8090/mcp", Headers = new() { ["Authorization"] = "Bearer ${UNITY_TOKEN}" }, EnabledTools = ["make_cube"] };
        Credentials.Save(_credentials, "UNITY_TOKEN", "very-secret-token");
        Environment.SetEnvironmentVariable("UNITY_TOKEN", "very-secret-token");
        try
        {
            await _mcp.StartAsync(TimeSpan.FromSeconds(5), Ct);
        }
        finally
        {
            Environment.SetEnvironmentVariable("UNITY_TOKEN", null);
        }

        var json = WebMcp.AddState("""{"fields":[]}""", _mcp);

        Assert.DoesNotContain("very-secret-token", json);
        var server = JsonNode.Parse(json)!["mcp"]!["servers"]![0]!;
        Assert.Equal("unity", (string?)server["name"]);
        Assert.Equal("connected", (string?)server["status"]);
        Assert.Equal(1, (int)server["tools"]!);
        Assert.Equal(2, server["tool_names"]!.AsArray().Count);
        Assert.Equal("UNITY_TOKEN", (string?)server["token_var"]);
        Assert.Equal("Authorization", (string?)server["token_header"]);
        Assert.NotNull(JsonNode.Parse(json)!["fields"]);
    }

    [Fact]
    public void Test_lists_tools_without_saving()
    {
        var (status, body) = Post(new { action = "test", name = "probe", kind = "url", url = "localhost:3845/mcp" });

        Assert.Equal(200, status);
        Assert.True((bool)body["ok"]!);
        Assert.Equal(2, body["tools"]!.AsArray().Count);
        Assert.Empty(_settings.McpServers);
        Assert.Equal(0, _saves);
    }

    [Fact]
    public void Save_adds_a_server_with_a_token_in_the_credentials_and_connects_it()
    {
        var (status, _) = Post(new { action = "save", name = "pw", kind = "command", command = "npx -y @playwright/mcp@latest", token_var = "PW_KEY", token_value = "pw-secret-value-1", enabled_tools = new[] { "make_cube" }, read_only = true });

        Assert.Equal(200, status);
        var config = _settings.McpServers["pw"];
        Assert.Equal("npx", config.Command);
        Assert.Equal("${PW_KEY}", config.Env!["PW_KEY"]);
        Assert.Equal(["make_cube"], config.EnabledTools);
        Assert.True(config.ReadOnly);
        Assert.Equal("pw-secret-value-1", Credentials.Read(_credentials, "PW_KEY"));
        Assert.Equal(1, _saves);
        Assert.Equal(["pw__make_cube"], _mcp.Tools.Select(t => t.Name));
    }

    [Fact]
    public void Save_can_rename_and_refuses_a_taken_name()
    {
        _settings.McpServers["a"] = new McpServerConfig { Url = "http://localhost/a" };
        _settings.McpServers["b"] = new McpServerConfig { Url = "http://localhost/b" };

        var (taken, body) = Post(new { action = "save", original = "a", name = "B", kind = "url", url = "http://localhost/a" });
        var (renamed, _) = Post(new { action = "save", original = "a", name = "c", kind = "url", url = "http://localhost/a2" });

        Assert.Equal(400, taken);
        Assert.Contains("exists", (string?)body["error"]);
        Assert.Equal(200, renamed);
        Assert.Equal(["c", "b"], _settings.McpServers.Keys);
        Assert.Equal("http://localhost/a2", _settings.McpServers["c"].Url);
    }

    [Fact]
    public void Clearing_the_token_variable_removes_the_header()
    {
        _settings.McpServers["a"] = new McpServerConfig { Url = "http://localhost/a", Headers = new() { ["Authorization"] = "Bearer ${A_KEY}" } };

        Post(new { action = "save", original = "a", name = "a", kind = "url", url = "http://localhost/a", token_var = "" });

        Assert.Null(_settings.McpServers["a"].Headers);
    }

    [Theory]
    [InlineData("bad name", "url", "http://x/", "Use only letters")]
    [InlineData("ok", "url", "ftp://x", "Type the address")]
    [InlineData("ok", "command", "  ", "Type the command")]
    public void Bad_input_is_refused_with_a_message(string name, string kind, string target, string message)
    {
        var (status, body) = Post(new { action = "save", name, kind, url = target, command = target });

        Assert.Equal(400, status);
        Assert.Contains(message, (string?)body["error"]);
        Assert.Empty(_settings.McpServers);
    }

    [Fact]
    public void Remove_and_retry_work_by_name()
    {
        _settings.McpServers["a"] = new McpServerConfig { Url = "http://localhost/a" };

        var (retry, retryBody) = Post(new { action = "retry", name = "a" });
        var (removed, _) = Post(new { action = "remove", name = "A" });
        var (missing, _) = Post(new { action = "remove", name = "a" });

        Assert.Equal(200, retry);
        Assert.Contains("connected", (string?)retryBody["message"]);
        Assert.Equal(200, removed);
        Assert.Empty(_settings.McpServers);
        Assert.Equal(400, missing);
    }

    [Fact]
    public void Without_a_manager_the_post_is_refused()
    {
        var (status, _) = WebMcp.Post(null, JsonSerializer.SerializeToElement(new { action = "test" }), () => null, _credentials);

        Assert.Equal(400, status);
    }

    [Fact]
    public void Renaming_token_var_strips_old_env_and_editing_url_keeps_custom_headers()
    {
        _settings.McpServers["cmd"] = new McpServerConfig { Command = "node", Env = new() { ["OLD_TOK"] = "${OLD_TOK}", ["PLAIN"] = "1" } };
        _settings.McpServers["web"] = new McpServerConfig { Url = "http://localhost/a", Headers = new() { ["Authorization"] = "Bearer ${A_TOK}", ["X-Custom"] = "keep" } };

        var (s1, _) = Post(new { action = "save", original = "cmd", name = "cmd", kind = "command", command = "node", token_var = "NEW_TOK" });
        var (s2, _) = Post(new { action = "save", original = "web", name = "web", kind = "url", url = "http://localhost/a", token_var = "B_TOK" });
        var (badHeader, badBody) = Post(new { action = "save", name = "bad", kind = "url", url = "http://localhost/a", token_var = "TOK", token_header = "Bad Header:1" });

        Assert.Equal(200, s1);
        Assert.DoesNotContain("OLD_TOK", _settings.McpServers["cmd"].Env!.Keys);
        Assert.Equal("${NEW_TOK}", _settings.McpServers["cmd"].Env!["NEW_TOK"]);
        Assert.Equal("1", _settings.McpServers["cmd"].Env!["PLAIN"]);
        Assert.Equal(200, s2);
        Assert.Equal("keep", _settings.McpServers["web"].Headers!["X-Custom"]);
        Assert.Equal("Bearer ${B_TOK}", _settings.McpServers["web"].Headers!["Authorization"]);
        Assert.Equal(400, badHeader);
        Assert.Contains("header", (string?)badBody["error"]);
    }

    [Fact]
    public async Task Failed_save_rolls_back_mcp_server_changes()
    {
        _settings.McpServers["a"] = new McpServerConfig { Url = "http://localhost/a" };

        var (status, _) = await WebMcp.PostAsync(_mcp, JsonSerializer.SerializeToElement(new { action = "remove", name = "a" }), () => "disk full", _credentials, Ct);

        Assert.Equal(500, status);
        Assert.Contains("a", _settings.McpServers.Keys);
    }

    [Fact]
    public async Task Test_does_not_double_expand_dollar_braces_in_secret()
    {
        string? seen = null;
        var mcp = new McpManager(_settings)
        {
            CredentialsPath = _credentials,
            TransportFactory = s =>
            {
                var expanded = _mcp.Expand(s.Config.Headers!["Authorization"], secret: true, new Dictionary<string, string> { ["TOK"] = "val-${MISSING_VAR}" });
                seen = expanded;
                return new FakeMcpServer().Connect(s);
            }
        };
        var (status, json) = await WebMcp.PostAsync(mcp, JsonSerializer.SerializeToElement(new { action = "test", name = "t", kind = "url", url = "http://localhost/a", token_var = "TOK", token_value = "val-${MISSING_VAR}" }), () => null, _credentials, Ct);

        Assert.Equal(200, status);
        Assert.True((bool)JsonNode.Parse(json)!["ok"]!);
        Assert.Equal("Bearer val-${MISSING_VAR}", seen);
    }
}
