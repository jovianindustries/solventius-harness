using System.Diagnostics;

using SolventiusHarness.UI;

namespace SolventiusHarness.Tests;

public sealed class ProgramTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "harness-tests", $"program-{Guid.NewGuid():N}");
    private readonly FakeModelServer _server = new();

    private string Solv => Path.Combine(_dir, ".solv");
    private string Logs => Path.Combine(Solv, "logs");

    public ProgramTests()
    {
        Directory.CreateDirectory(Solv);
        foreach (string file in Directory.GetFiles(AppContext.BaseDirectory).Where(f => Path.GetFileName(f).StartsWith("solv.") || Path.GetFileName(f).StartsWith("Spectre.")))
        {
            File.Copy(file, Path.Combine(_dir, Path.GetFileName(file)));
        }
    }

    public void Dispose()
    {
        _server.Dispose();
        Directory.Delete(_dir, true);
    }

    private void Settings(bool logging, int webPort = 8787)
    {
        string flag = logging ? "true" : "false";
        File.WriteAllText(Path.Combine(Solv, "settings.json"), $$"""
            {
              "user_settings": {
                "enable_logging": {{flag}},
                "check_for_updates": false,
                "web_port": {{webPort}},
                "request_timeout": 30,
                "user_models": [ { "id": "fake", "endpoint": "{{_server.Endpoint}}", "context_size": 40960 } ]
              },
              "app_state": { "active_model": "fake" }
            }
            """);
    }

    private async Task<(int ExitCode, string Output)> Run(string input, params string[] args)
    {
        var start = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = _dir,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        start.ArgumentList.Add(Path.Combine(_dir, "solv.dll"));
        foreach (string arg in args)
        {
            start.ArgumentList.Add(arg);
        }
        start.Environment["DOTNET_DbgEnableMiniDump"] = "0";
        start.Environment.Remove("HERDR_ENV");
        start.Environment.Remove("HERDR_PANE_ID");

        using var process = Process.Start(start)!;
        await process.StandardInput.WriteAsync(input);
        process.StandardInput.Close();
        var ct = TestContext.Current.CancellationToken;
        var output = process.StandardOutput.ReadToEndAsync(ct);
        var errors = process.StandardError.ReadToEndAsync(ct);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill(true);
            throw;
        }
        return (process.ExitCode, await output + await errors);
    }

    private string[] LogFiles(string pattern)
    {
        return Directory.Exists(Logs) ? Directory.GetFiles(Logs, pattern) : [];
    }

    [Fact]
    public async Task A_session_resumes_in_the_next_run()
    {
        Settings(logging: false);
        _server.Reply("Renamed foo to bar.");

        var (firstExit, firstOutput) = await Run("rename foo\n");

        Assert.True(firstExit == 0, firstOutput);
        var id = System.Text.RegularExpressions.Regex.Match(firstOutput, @"solv --resume ([0-9a-f]{8})").Groups[1].Value;
        Assert.True(id.Length == 8, firstOutput);
        Assert.True(File.Exists(Path.Combine(Solv, "history", id + ".json")));

        var (listExit, list) = await Run("", "--resume");
        Assert.Equal(0, listExit);
        Assert.Contains(id, list);

        _server.Reply("We renamed foo to bar.");
        var (resumeExit, resumeOutput) = await Run("what did we just do?\n", "--resume", id);

        Assert.True(resumeExit == 0, resumeOutput);
        Assert.Contains($"Resumed session {id}", resumeOutput);
        Assert.Contains("We renamed foo to bar.", resumeOutput);
        var request = _server.Requests.Single(r => (string?)r["messages"]!.AsArray()[^1]!["content"] == "what did we just do?");
        var contents = request["messages"]!.AsArray().Select(m => (string?)m!["content"]).ToList();
        Assert.Contains("rename foo", contents);
        Assert.Contains("Renamed foo to bar.", contents);
    }

    [Fact]
    public async Task Exit_ends_the_process_with_code_0()
    {
        Settings(logging: false);

        var (exitCode, output) = await Run("/exit\nnever sent\n");

        Assert.True(exitCode == 0, output);
        Assert.Empty(_server.Requests);
    }

    [Fact]
    public async Task Quit_in_the_browser_ends_the_process_with_code_0()
    {
        var probe = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        probe.Start();
        int port = ((System.Net.IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        Settings(logging: false, webPort: port);
        var ct = TestContext.Current.CancellationToken;
        var start = new ProcessStartInfo("dotnet") { WorkingDirectory = _dir, RedirectStandardInput = true, RedirectStandardOutput = true, UseShellExecute = false };
        start.ArgumentList.Add(Path.Combine(_dir, "solv.dll"));
        start.ArgumentList.Add("--web");
        start.Environment.Remove("HERDR_ENV");
        start.Environment.Remove("HERDR_PANE_ID");

        using var process = Process.Start(start)!;
        try
        {
            string? url = null;
            while (url == null && await process.StandardOutput.ReadLineAsync(ct) is { } line)
            {
                var found = System.Text.RegularExpressions.Regex.Match(line, @"http://localhost:\d+/\S+");
                url = found.Success ? found.Value : null;
            }
            Assert.NotNull(url);

            using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });
            using var signIn = await http.GetAsync(url, ct);
            var cookie = signIn.Headers.GetValues("Set-Cookie").First().Split(';')[0];
            using var quit = new HttpRequestMessage(HttpMethod.Post, url.Split('?')[0] + "api/quit") { Content = new StringContent("{}") };
            quit.Headers.Add("Cookie", cookie);
            using var answer = await http.SendAsync(quit, ct);
            _ = process.StandardOutput.ReadToEndAsync(ct);

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            await process.WaitForExitAsync(timeout.Token);

            Assert.Equal(200, (int)answer.StatusCode);
            Assert.Equal(0, process.ExitCode);
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(true);
            }
        }
    }

    [Fact]
    public async Task Version_prints_and_exits_even_with_broken_settings()
    {
        File.WriteAllText(Path.Combine(Solv, "settings.json"), "{ broken");

        var (exitCode, output) = await Run("", "--version");

        Assert.Equal(0, exitCode);
        Assert.Equal($"Solventius Harness {AppVersion.Text}", output.Trim());
    }

    [Fact]
    public async Task A_session_with_logging_on_writes_both_files()
    {
        Settings(logging: true);
        _server.Reply("Hello from the model.");

        var (exitCode, _) = await Run("hi there\n");

        Assert.Equal(0, exitCode);
        Assert.Single(LogFiles("session-*.log"));
        string transcript = File.ReadAllText(Assert.Single(LogFiles("session-*.transcript.txt")));
        Assert.Contains("hi there", transcript);
        Assert.Contains("Hello from the model.", transcript);
    }

    [Fact]
    public async Task Logging_off_writes_no_files()
    {
        Settings(logging: false);

        await Run("");

        Assert.False(Directory.Exists(Logs));
    }

    [Theory]
    [InlineData("--bogus")]
    [InlineData("--model", "nope")]
    public async Task A_failed_start_makes_no_files_and_removes_no_sessions(params string[] args)
    {
        Settings(logging: true);
        Directory.CreateDirectory(Logs);
        var kept = Enumerable.Range(0, 25).Select(i => Path.Combine(Logs, $"session-20200101-0000{i:00}-old.log")).ToList();
        kept.ForEach(f =>
        {
            File.WriteAllText(f, "");
            File.SetLastWriteTimeUtc(f, DateTime.UtcNow.AddDays(-40));
        });

        var (exitCode, _) = await Run("", args);

        Assert.Equal(1, exitCode);
        Assert.Equal(kept.Order(), LogFiles("*").Order());
    }

    [Theory]
    [InlineData(true, """{"id":"1"}""")]
    [InlineData(false, """{"id":"1"}""")]
    [InlineData(true, """null""")]
    [InlineData(false, """null""")]
    [InlineData(true, """{"id":"1","function":{"name":"read_file"}}""")]
    [InlineData(false, """{"id":"1","function":{"name":"read_file"}}""")]
    [InlineData(true, """{"id":"1","function":{"name":"read_file","arguments":"not json"}}""")]
    [InlineData(false, """{"id":"1","function":{"name":"read_file","arguments":"not json"}}""")]
    public async Task A_broken_tool_call_does_not_stop_the_session(bool logging, string toolCall)
    {
        Settings(logging);
        _server.ReplyRaw($$$"""{"choices":[{"message":{"role":"assistant","content":"x","tool_calls":[{{{toolCall}}}]}}]}""").Reply("Still here.").Reply("Still here.");

        var (exitCode, output) = await Run("one\ntwo\n");

        Assert.True(exitCode == 0, output);
        Assert.Contains("Still here.", output);
    }
}
