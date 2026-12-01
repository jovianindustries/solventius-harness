using System.Net;
using System.Text;
using System.Text.Json;

using SolventiusHarness.UI;
using SolventiusHarness.Web;

namespace SolventiusHarness.Tests;

public sealed class AgentLogFeedTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("solv-agentlog-").FullName;

    public void Dispose()
    {
        Directory.Delete(_folder, true);
    }

    private string Log(string text)
    {
        var path = Path.Combine(_folder, "a.agent.log");
        File.WriteAllText(path, text, new UTF8Encoding(false));
        return path;
    }

    [Fact]
    public void Reads_from_the_start_then_only_what_is_new()
    {
        var path = Log("one\n");

        var first = AgentLogFeed.Read(path, 0)!.Value;
        Assert.Equal("one\n", first.Text);
        Assert.Equal(4, first.Next);

        File.AppendAllText(path, "two\n");
        var second = AgentLogFeed.Read(path, first.Next)!.Value;
        Assert.Equal("two\n", second.Text);
        Assert.Equal(8, second.Next);

        var none = AgentLogFeed.Read(path, second.Next)!.Value;
        Assert.Equal("", none.Text);
        Assert.Equal(8, none.Next);
    }

    [Fact]
    public void Reads_a_log_the_agent_still_writes()
    {
        var path = Path.Combine(_folder, "live.agent.log");
        var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write, Share = FileShare.ReadWrite | FileShare.Delete };
        using var writer = new StreamWriter(path, new UTF8Encoding(false), options) { AutoFlush = true };
        writer.Write("running\n");

        Assert.Equal("running\n", AgentLogFeed.Read(path, 0)!.Value.Text);
    }

    [Fact]
    public void A_missing_file_gives_null()
    {
        Assert.Null(AgentLogFeed.Read(Path.Combine(_folder, "gone.agent.log"), 0));
    }

    [Fact]
    public void An_offset_past_the_end_starts_again_from_the_beginning()
    {
        var path = Log("short");

        var chunk = AgentLogFeed.Read(path, 999)!.Value;

        Assert.Equal("short", chunk.Text);
        Assert.Equal(5, chunk.Next);
    }

    [Fact]
    public void A_chunk_never_cuts_a_character_in_half()
    {
        var path = Log("aș");

        var first = AgentLogFeed.Read(path, 0, maxBytes: 2)!.Value;
        Assert.Equal("a", first.Text);
        Assert.Equal(1, first.Next);

        var rest = AgentLogFeed.Read(path, first.Next)!.Value;
        Assert.Equal("ș", rest.Text);
    }

    [Theory]
    [InlineData(new byte[] { 0x61 }, 1)]
    [InlineData(new byte[] { 0x61, 0xC8 }, 1)]
    [InlineData(new byte[] { 0x61, 0xC8, 0x99 }, 3)]
    [InlineData(new byte[] { 0xE2, 0x9C }, 0)]
    [InlineData(new byte[] { 0xE2, 0x9C, 0x93 }, 3)]
    [InlineData(new byte[] { 0xF0, 0x9F, 0x98 }, 0)]
    [InlineData(new byte[] { 0xF0, 0x9F, 0x98, 0x80 }, 4)]
    [InlineData(new byte[0], 0)]
    public void Complete_length_drops_only_an_unfinished_last_character(byte[] bytes, int expected)
    {
        Assert.Equal(expected, AgentLogFeed.CompleteLength(bytes));
    }

    [Fact]
    public void The_list_marks_running_agents_and_their_tool()
    {
        var json = AgentLogFeed.ListJson(
            [new AgentLogEntry(1, "fix tests", "x"), new AgentLogEntry(2, "read docs", "y")],
            [new AgentStatus(2, "read docs", AgentState.Running, "grep", DateTime.Now)]);

        var logs = JsonDocument.Parse(json).RootElement.GetProperty("logs");
        Assert.Equal(2, logs.GetArrayLength());
        Assert.False(logs[0].GetProperty("running").GetBoolean());
        Assert.Equal("fix tests", logs[0].GetProperty("task").GetString());
        Assert.True(logs[1].GetProperty("running").GetBoolean());
        Assert.Equal("grep", logs[1].GetProperty("tool").GetString());
        Assert.DoesNotContain("\"x\"", json);
    }
}

public class WebAgentsEventTests
{
    [Fact]
    public void Show_agents_publishes_the_list()
    {
        var ui = new WebUi();
        var started = new DateTime(2026, 11, 19, 10, 0, 0, DateTimeKind.Utc);

        ui.ShowAgents([new AgentStatus(3, "fix \"tests\"", AgentState.Running, "edit_file", started)]);

        var agent = WebEvents.Last(ui, "agents").GetProperty("agents")[0];
        Assert.Equal(3, agent.GetProperty("number").GetInt32());
        Assert.Equal("fix \"tests\"", agent.GetProperty("task").GetString());
        Assert.Equal("running", agent.GetProperty("state").GetString());
        Assert.Equal("edit_file", agent.GetProperty("tool").GetString());
        Assert.Equal(started, agent.GetProperty("started").GetDateTime().ToUniversalTime());
        Assert.Single(ui.Agents);
    }

    [Fact]
    public void The_backlog_keeps_only_the_latest_agent_list()
    {
        var ui = new WebUi();
        ui.ShowInfo("before");
        ui.ShowAgents([new AgentStatus(1, "a", AgentState.Running, null, DateTime.Now)]);
        ui.ShowAgents([new AgentStatus(1, "a", AgentState.Running, "grep", DateTime.Now)]);
        ui.ShowInfo("after");
        ui.ShowAgents([]);

        Assert.Equal(["info", "info", "agents"], WebEvents.Types(ui));
        Assert.Equal(0, WebEvents.Last(ui, "agents").GetProperty("agents").GetArrayLength());
        Assert.Empty(ui.Agents);
    }

    [Fact]
    public void Post_stop_agent_calls_the_stop_action()
    {
        var ui = new WebUi();
        int stopped = 0;
        ui.StopAgent = n => stopped = n;

        ui.PostStopAgent(4);

        Assert.Equal(4, stopped);
    }

    [Fact]
    public void Mirror_sends_agents_to_both_sides_and_sets_stop_on_both()
    {
        var terminal = new FakeUi();
        var web = new WebUi();
        var mirror = new MirrorUi(terminal, web, () => null, () => true);
        Action<int> stop = _ => { };

        mirror.ShowAgents([new AgentStatus(1, "a", AgentState.Running, null, DateTime.Now)]);
        mirror.StopAgent = stop;

        Assert.Single(terminal.AgentPanels);
        Assert.Single(web.Agents);
        Assert.Same(stop, terminal.StopAgent);
        Assert.Same(stop, web.StopAgent);
    }
}

public sealed class WebAgentsServerTests : IDisposable
{
    private const string Token = "0123456789abcdef0123456789abcdef";
    private readonly string _folder = Directory.CreateTempSubdirectory("solv-agentweb-").FullName;
    private readonly WebUi _ui = new();
    private readonly WebServer _server;
    private readonly HttpClient _http = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false }) { Timeout = TimeSpan.FromSeconds(10) };
    private readonly string _root;
    private readonly List<AgentLogEntry> _logs = [];
    private readonly List<int> _stopped = [];

    public WebAgentsServerTests()
    {
        _server = new WebServer(_ui, () => new WebState([], null, [], "", null, "1.0"), Token) { AgentLogs = () => _logs, DismissAgentLog = n => _logs.RemoveAll(l => l.Number == n) > 0 };
        string? error = "not started";
        for (int attempt = 0; attempt < 10 && error != null; attempt++)
        {
            error = _server.Start("127.0.0.1", WebServerTests.FreePort(), "agents-ws");
        }
        Assert.Null(error);
        _root = $"http://localhost:{_server.Port}{_server.Path}";
        _ui.StopAgent = _stopped.Add;
    }

    public void Dispose()
    {
        _http.Dispose();
        _server.Dispose();
        Directory.Delete(_folder, true);
    }

    private Task<HttpResponseMessage> Send(HttpMethod method, string route, string? json = null, bool signed = true)
    {
        var request = new HttpRequestMessage(method, _root + route);
        if (signed)
        {
            request.Headers.Add("Cookie", $"{_server.CookieName}={_server.CookieValue}");
        }
        if (json != null)
        {
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        }
        return _http.SendAsync(request, TestContext.Current.CancellationToken);
    }

    private async Task<JsonElement> Json(HttpResponseMessage response)
    {
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).RootElement;
    }

    private void AddLog(int number, string text)
    {
        var path = Path.Combine(_folder, $"{number}.agent.log");
        File.WriteAllText(path, text);
        _logs.Add(new AgentLogEntry(number, $"task {number}", path));
    }

    [Fact]
    public async Task The_new_routes_need_the_token()
    {
        using var list = await Send(HttpMethod.Get, "api/agent-logs", signed: false);
        using var log = await Send(HttpMethod.Get, "api/agent-log?n=1", signed: false);
        using var stop = await Send(HttpMethod.Post, "api/agent-stop", "{\"number\":1}", signed: false);
        using var dismiss = await Send(HttpMethod.Post, "api/agent-dismiss", "{\"number\":1}", signed: false);

        Assert.Equal(HttpStatusCode.Unauthorized, dismiss.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, list.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, log.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, stop.StatusCode);
    }

    [Fact]
    public async Task Lists_the_logs_without_their_paths()
    {
        AddLog(1, "x");
        AddLog(2, "y");
        _ui.ShowAgents([new AgentStatus(2, "task 2", AgentState.Running, "grep", DateTime.Now)]);

        using var response = await Send(HttpMethod.Get, "api/agent-logs");
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var logs = JsonDocument.Parse(body).RootElement.GetProperty("logs");
        Assert.Equal([1, 2], logs.EnumerateArray().Select(l => l.GetProperty("number").GetInt32()));
        Assert.True(logs[1].GetProperty("running").GetBoolean());
        Assert.DoesNotContain(_folder.Replace("\\", "\\\\"), body);
    }

    [Fact]
    public async Task Reads_a_log_by_number_from_an_offset()
    {
        AddLog(1, "hello world");
        _ui.ShowAgents([new AgentStatus(1, "task 1", AgentState.Running, null, DateTime.Now)]);

        using var first = await Send(HttpMethod.Get, "api/agent-log?n=1&from=6");
        var chunk = await Json(first);

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal("world", chunk.GetProperty("text").GetString());
        Assert.Equal(11, chunk.GetProperty("next").GetInt64());
        Assert.True(chunk.GetProperty("running").GetBoolean());
    }

    [Fact]
    public async Task Unknown_number_or_deleted_file_answers_404_and_a_bad_number_400()
    {
        AddLog(1, "x");
        File.Delete(_logs[0].Path);

        using var unknown = await Send(HttpMethod.Get, "api/agent-log?n=7");
        using var deleted = await Send(HttpMethod.Get, "api/agent-log?n=1");
        using var bad = await Send(HttpMethod.Get, "api/agent-log?n=..%2Fsettings.json");

        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, deleted.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
    }

    [Fact]
    public async Task Stop_reaches_a_running_agent_only()
    {
        _ui.ShowAgents([new AgentStatus(2, "task 2", AgentState.Running, null, DateTime.Now)]);

        using var running = await Send(HttpMethod.Post, "api/agent-stop", "{\"number\":2}");
        using var finished = await Send(HttpMethod.Post, "api/agent-stop", "{\"number\":1}");
        using var bad = await Send(HttpMethod.Post, "api/agent-stop", "{\"number\":\"x\"}");

        Assert.Equal(HttpStatusCode.OK, running.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, finished.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        Assert.Equal([2], _stopped);
    }

    [Fact]
    public async Task Dismiss_removes_a_known_log_and_refuses_unknown_or_bad_numbers()
    {
        AddLog(1, "x");
        AddLog(2, "y");

        using var known = await Send(HttpMethod.Post, "api/agent-dismiss", "{\"number\":1}");
        using var again = await Send(HttpMethod.Post, "api/agent-dismiss", "{\"number\":1}");
        using var bad = await Send(HttpMethod.Post, "api/agent-dismiss", "{\"number\":\"x\"}");

        Assert.Equal(HttpStatusCode.OK, known.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        Assert.Equal([2], _logs.Select(l => l.Number));
    }
}
