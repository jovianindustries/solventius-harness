using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;

using SolventiusHarness.Mcp;

namespace SolventiusHarness.Tests;

public class McpHttpTransportTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class Handler(Func<HttpRequestMessage, string, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<(HttpRequestMessage Request, string Body)> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
            Requests.Add((request, body));
            return respond(request, body);
        }
    }

    private static HttpResponseMessage Json(string body, string? session = null)
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        if (session != null)
        {
            response.Headers.Add(HttpTransport.SessionHeader, session);
        }
        return response;
    }

    private static string Id(string body) => JsonNode.Parse(body)!["id"]?.ToJsonString() ?? "null";

    [Fact]
    public async Task Json_reply_is_matched_and_the_session_id_is_sent_back()
    {
        var handler = new Handler((request, body) => JsonRpc.Text(JsonNode.Parse(body)!["method"]) == "initialize"
            ? Json($$$"""{"jsonrpc":"2.0","id":{{{Id(body)}}},"result":{"protocolVersion":"2025-06-18"}}""", "sess-1")
            : body.Contains("\"id\"")
                ? Json($$$"""{"jsonrpc":"2.0","id":{{{Id(body)}}},"result":{"tools":[]}}""")
                : new HttpResponseMessage(HttpStatusCode.Accepted));
        var transport = new HttpTransport(new HttpClient(handler), new Uri("http://localhost/mcp"), new Dictionary<string, string> { ["X-Key"] = "k" }, null);
        var client = new McpClient(transport, TimeSpan.FromSeconds(5));

        await client.InitializeAsync(Ct);
        await client.ListToolsAsync(Ct);

        Assert.Equal("sess-1", transport.SessionId);
        var last = handler.Requests[^1].Request;
        Assert.Equal("sess-1", last.Headers.GetValues(HttpTransport.SessionHeader).Single());
        Assert.Equal("2025-06-18", last.Headers.GetValues(HttpTransport.VersionHeader).Single());
        Assert.Equal("k", last.Headers.GetValues("X-Key").Single());
        Assert.Contains("text/event-stream", last.Headers.Accept.ToString());
        Assert.False(handler.Requests[0].Request.Headers.Contains(HttpTransport.SessionHeader));
    }

    [Fact]
    public async Task Sse_reply_skips_notifications_and_answers_a_ping()
    {
        var handler = new Handler((request, body) =>
        {
            if (body.Contains("\"result\""))
            {
                return new HttpResponseMessage(HttpStatusCode.Accepted);
            }
            string sse = $"event: message\ndata: {{\"jsonrpc\":\"2.0\",\"method\":\"notifications/progress\",\"params\":{{}}}}\n\n"
                + "data: {\"jsonrpc\":\"2.0\",\"id\":\"srv-1\",\"method\":\"ping\"}\n\n"
                + $"data: {{\"jsonrpc\":\"2.0\",\"id\":{Id(body)},\"result\":{{\"content\":[{{\"type\":\"text\",\"text\":\"done\"}}]}}}}\n\n";
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(sse, Encoding.UTF8, "text/event-stream") };
        });
        var transport = new HttpTransport(new HttpClient(handler), new Uri("http://localhost/mcp"), new Dictionary<string, string>(), null);

        var reply = await transport.RequestAsync(JsonRpc.Request(5, "tools/call", new JsonObject { ["name"] = "x" }), Ct);

        Assert.Equal("done", JsonRpc.Text(reply["result"]!["content"]![0]!["text"]));
        Assert.Contains(handler.Requests, r => r.Body.Contains("\"srv-1\"") && r.Body.Contains("\"result\""));
    }

    [Fact]
    public async Task A_stream_that_breaks_while_reading_is_a_delivered_transport_error()
    {
        var handler = new Handler((_, _) => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new BrokenStream()) { Headers = { ContentType = new("text/event-stream") } } });
        var transport = new HttpTransport(new HttpClient(handler), new Uri("http://localhost/mcp"), new Dictionary<string, string>(), null);

        var error = await Assert.ThrowsAsync<McpTransportException>(() => transport.RequestAsync(JsonRpc.Request(1, "tools/call", null), Ct));

        Assert.True(error.Delivered);
    }

    private sealed class BrokenStream : MemoryStream
    {
        public override int Read(byte[] buffer, int offset, int count) => throw new IOException("connection reset");
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => throw new IOException("connection reset");
    }

    [Fact]
    public async Task A_forgotten_session_is_an_undelivered_error()
    {
        int calls = 0;
        var handler = new Handler((_, body) => ++calls == 1
            ? Json($$$"""{"jsonrpc":"2.0","id":{{{Id(body)}}},"result":{}}""", "old")
            : new HttpResponseMessage(HttpStatusCode.NotFound));
        var transport = new HttpTransport(new HttpClient(handler), new Uri("http://localhost/mcp"), new Dictionary<string, string>(), null);
        await transport.RequestAsync(JsonRpc.Request(1, "initialize", null), Ct);

        var error = await Assert.ThrowsAsync<McpTransportException>(() => transport.RequestAsync(JsonRpc.Request(2, "tools/call", null), Ct));

        Assert.False(error.Delivered);
        Assert.False(transport.IsOpen);
        Assert.Null(transport.SessionId);
    }

    [Fact]
    public async Task Unauthorized_says_a_token_is_needed()
    {
        var handler = new Handler((_, _) => new HttpResponseMessage(HttpStatusCode.Unauthorized));
        var transport = new HttpTransport(new HttpClient(handler), new Uri("http://localhost/mcp"), new Dictionary<string, string>(), null);

        var error = await Assert.ThrowsAsync<McpTransportException>(() => transport.RequestAsync(JsonRpc.Request(1, "initialize", null), Ct));

        Assert.Contains("token", error.Message);
        Assert.False(error.Delivered);
    }

    [Fact]
    public async Task A_closed_port_is_an_undelivered_error()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        var transport = new HttpTransport(new HttpClient(), new Uri($"http://127.0.0.1:{port}/mcp"), new Dictionary<string, string>(), null);

        var error = await Assert.ThrowsAsync<McpTransportException>(() => transport.RequestAsync(JsonRpc.Request(1, "initialize", null), Ct));

        Assert.False(error.Delivered);
    }

    [Fact]
    public async Task Dispose_deletes_the_session()
    {
        var handler = new Handler((request, body) => request.Method == HttpMethod.Delete
            ? new HttpResponseMessage(HttpStatusCode.OK)
            : Json($$$"""{"jsonrpc":"2.0","id":{{{Id(body)}}},"result":{}}""", "s9"));
        var transport = new HttpTransport(new HttpClient(handler), new Uri("http://localhost/mcp"), new Dictionary<string, string>(), null);
        await transport.RequestAsync(JsonRpc.Request(1, "initialize", null), Ct);

        await transport.DisposeAsync();

        var delete = handler.Requests[^1].Request;
        Assert.Equal(HttpMethod.Delete, delete.Method);
        Assert.Equal("s9", delete.Headers.GetValues(HttpTransport.SessionHeader).Single());
    }
}

public class McpStdioTransportTests : IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string Init = """{"jsonrpc":"2.0","id":ID,"result":{"protocolVersion":"2025-06-18","capabilities":{"tools":{}},"serverInfo":{"name":"fake-stdio","version":"1"}}}""";
    private const string List = """{"jsonrpc":"2.0","id":ID,"result":{"tools":[{"name":"echo","description":"Says pong","inputSchema":{"type":"object"}},{"name":"crash","inputSchema":{"type":"object"}}]}}""";
    private const string Call = """{"jsonrpc":"2.0","id":ID,"result":{"content":[{"type":"text","text":"pong"}]}}""";

    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"solv-mcp-{Guid.NewGuid():N}");

    public McpStdioTransportTests()
    {
        Directory.CreateDirectory(_folder);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_folder, true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private McpServerConfig FakeServer()
    {
        if (OperatingSystem.IsWindows())
        {
            string script = Path.Combine(_folder, "fake.ps1");
            File.WriteAllText(script, $$"""
                [Console]::Error.WriteLine("fake server starting")
                [Console]::Out.WriteLine("this line is not json")
                [Console]::Out.Flush()
                while ($null -ne ($line = [Console]::In.ReadLine())) {
                  $id = if ($line -match '"id":(\d+)') { $Matches[1] } else { $null }
                  if ($line -like '*"method":"initialize"*') { [Console]::Out.WriteLine('{{Init}}'.Replace('ID', $id)) }
                  elseif ($line -like '*"method":"tools/list"*') { [Console]::Out.WriteLine('{{List}}'.Replace('ID', $id)) }
                  elseif ($line -like '*"name":"crash"*') { exit 3 }
                  elseif ($line -like '*"method":"tools/call"*') { [Console]::Out.WriteLine('{{Call}}'.Replace('ID', $id)) }
                  [Console]::Out.Flush()
                }
                """);
            return new McpServerConfig { Command = "powershell.exe", Args = ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", script], TimeoutSeconds = 30 };
        }
        string sh = Path.Combine(_folder, "fake.sh");
        File.WriteAllText(sh, $$"""
            echo "fake server starting" >&2
            echo "this line is not json"
            while IFS= read -r line; do
              id=$(printf '%s' "$line" | sed -n 's/.*"id":\([0-9][0-9]*\).*/\1/p')
              case "$line" in
                *'"method":"initialize"'*) printf '%s\n' '{{Init}}' | sed "s/ID/$id/" ;;
                *'"method":"tools/list"'*) printf '%s\n' '{{List}}' | sed "s/ID/$id/" ;;
                *'"name":"crash"'*) exit 3 ;;
                *'"method":"tools/call"'*) printf '%s\n' '{{Call}}' | sed "s/ID/$id/" ;;
              esac
            done
            """.Replace("\r\n", "\n"));
        return new McpServerConfig { Command = "/bin/sh", Args = [sh], TimeoutSeconds = 30 };
    }

    [Fact]
    public async Task A_real_process_connects_lists_tools_and_answers_calls()
    {
        var logs = new List<string>();
        var settings = new UserSettings { McpServers = { ["fake"] = FakeServer() } };
        await using var mcp = new McpManager(settings, new ListLogger(logs), () => _folder);

        var warnings = await mcp.StartAsync(TimeSpan.FromSeconds(30), Ct);

        Assert.Empty(warnings);
        Assert.Equal(["fake__echo", "fake__crash"], mcp.Tools.Select(t => t.Name));
        Assert.Equal("pong", await mcp.CallToolAsync("fake", "echo", new JsonObject(), 1000, Ct));
        Assert.Contains(logs, l => l.Contains("not JSON"));
    }

    [Fact]
    public async Task A_crash_during_a_call_is_not_retried_and_the_next_call_restarts_the_server()
    {
        var settings = new UserSettings { McpServers = { ["fake"] = FakeServer() } };
        await using var mcp = new McpManager(settings, null, () => _folder);
        await mcp.StartAsync(TimeSpan.FromSeconds(30), Ct);

        var crashed = await mcp.CallToolAsync("fake", "crash", new JsonObject(), 1000, Ct);
        var again = await mcp.CallToolAsync("fake", "echo", new JsonObject(), 1000, Ct);

        Assert.StartsWith("error: the MCP server fake failed during the call", crashed);
        Assert.Contains("exit code 3", crashed);
        Assert.Equal("pong", again);
    }

    [Fact]
    public async Task A_missing_program_says_it_could_not_start()
    {
        var settings = new UserSettings { McpServers = { ["nope"] = new McpServerConfig { Command = "solv-surely-missing-program-1234" } } };
        await using var mcp = new McpManager(settings, null, () => _folder);

        var warnings = await mcp.StartAsync(TimeSpan.FromSeconds(10), Ct);

        var warning = Assert.Single(warnings);
        Assert.Contains("did not start", warning);
        Assert.Contains("could not start", warning);
    }

    [Theory]
    [InlineData("npx", true, "npx.cmd")]
    [InlineData("npx.cmd", true, null)]
    [InlineData("npx", false, null)]
    [InlineData("C:\\tools\\x", true, null)]
    public void Windows_finds_cmd_files_on_the_path(string command, bool windows, string? found)
    {
        File.WriteAllText(Path.Combine(_folder, "npx.cmd"), "");

        string resolved = StdioTransport.ResolveCommand(command, _folder, windows);

        Assert.Equal(found is null ? command : Path.Combine(_folder, found), resolved);
    }

    [Fact]
    public async Task A_cmd_file_gets_cmd_metacharacters_as_plain_text()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }
        string script = Path.Combine(_folder, "echo args.cmd");
        File.WriteAllText(script, "@echo off\r\necho %1\r\necho %2\r\n");
        var psi = new System.Diagnostics.ProcessStartInfo("cmd.exe", StdioTransport.BatchArguments(script, ["https://h/mcp?a=1&whoami", "x|y^z<w>"]))
        {
            RedirectStandardOutput = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        using var process = System.Diagnostics.Process.Start(psi)!;
        string output = await process.StandardOutput.ReadToEndAsync(Ct);
        await process.WaitForExitAsync(Ct);

        Assert.Equal(["\"https://h/mcp?a=1&whoami\"", "\"x|y^z<w>\""], output.Split(["\r\n", "\n"], StringSplitOptions.RemoveEmptyEntries));
    }

    [Fact]
    public async Task A_cmd_file_refuses_percent_and_quotes_in_arguments()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }
        File.WriteAllText(Path.Combine(_folder, "srv.cmd"), "@echo off\r\n");
        var settings = new UserSettings { McpServers = { ["x"] = new McpServerConfig { Command = Path.Combine(_folder, "srv.cmd"), Args = ["%PATH%"] } } };
        await using var mcp = new McpManager(settings, null, () => _folder);

        var warnings = await mcp.StartAsync(TimeSpan.FromSeconds(10), Ct);

        Assert.Contains(warnings, w => w.Contains("cannot receive safely"));
    }

    private sealed class ListLogger(List<string> lines) : Logger.ILogger
    {
        public bool IsLogEnabled { get; set; } = true;
        public void LogInfo(Core.Info i) { }
        public void LogInfo(string s) { lock (lines) { lines.Add(s); } }
        public void LogWarning(Core.Warning w) { }
        public void LogError(Core.Error e) { }
        public void LogError(string s) { }
        public void LogException(Exception e) { }
        public void LogTranscript(string kind, string text) { }
    }
}
