using System.Diagnostics;

using SolventiusHarness.Core;
using SolventiusHarness.Web;

namespace SolventiusHarness.Tests;

public sealed class SessionRegistryTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "solv-sessions-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, true);
        }
    }

    private static WebSession Current(string id, DateTime? started = null)
    {
        return new WebSession(id, Environment.ProcessId, started ?? SessionRegistry.CurrentStart(), "D:/work/app", "http://localhost:8787/app/", true);
    }

    [Fact]
    public void A_written_session_of_a_live_process_is_read_back()
    {
        var session = Current("abcde");

        SessionRegistry.Write(_dir, session);

        var read = Assert.Single(SessionRegistry.ReadLive(_dir));
        Assert.Equal(session.Id, read.Id);
        Assert.Equal(session.Pid, read.Pid);
        Assert.Equal(session.Workspace, read.Workspace);
        Assert.Equal(session.Url, read.Url);
        Assert.True(read.Hidden);
        Assert.True((read.Started - session.Started).Duration() < TimeSpan.FromMilliseconds(1));
        Assert.False(File.Exists(SessionRegistry.FilePath(_dir, "abcde") + ".tmp"));
    }

    [Fact]
    public void A_missing_folder_reads_as_empty_and_is_not_created()
    {
        Assert.Empty(SessionRegistry.ReadLive(_dir));
        Assert.False(Directory.Exists(_dir));
    }

    [Fact]
    public void A_half_written_tmp_file_is_ignored()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(SessionRegistry.FilePath(_dir, "abcde") + ".tmp", SessionRegistry.ToJson(Current("abcde")));

        Assert.Empty(SessionRegistry.ReadLive(_dir));
    }

    [Fact]
    public void A_garbage_file_is_deleted()
    {
        Directory.CreateDirectory(_dir);
        var path = SessionRegistry.FilePath(_dir, "bad00");
        File.WriteAllText(path, "{ not json");

        Assert.Empty(SessionRegistry.ReadLive(_dir));
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void A_session_of_a_process_that_is_gone_is_deleted()
    {
        SessionRegistry.Write(_dir, Current("gone2") with { Pid = int.MaxValue });

        Assert.Empty(SessionRegistry.ReadLive(_dir));
        Assert.False(File.Exists(SessionRegistry.FilePath(_dir, "gone2")));
    }

    [Fact]
    public void A_reused_pid_with_another_start_time_counts_as_gone()
    {
        SessionRegistry.Write(_dir, Current("reuse", SessionRegistry.CurrentStart().AddMinutes(-5)));

        Assert.Empty(SessionRegistry.ReadLive(_dir));
    }

    [Fact]
    public void A_file_that_cannot_be_read_now_is_skipped_and_kept()
    {
        SessionRegistry.Write(_dir, Current("lockd"));
        var path = SessionRegistry.FilePath(_dir, "lockd");

        using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            if (OperatingSystem.IsWindows())
            {
                Assert.Empty(SessionRegistry.ReadLive(_dir));
            }
        }

        Assert.True(File.Exists(path));
        Assert.Single(SessionRegistry.ReadLive(_dir));
    }

    [Fact]
    public void Boot_ticks_are_saved_and_read_back()
    {
        SessionRegistry.Write(_dir, Current("ticks") with { BootTicks = 12345 });

        Assert.Equal(12345, SessionRegistry.Parse(SessionRegistry.FilePath(_dir, "ticks"))!.BootTicks);
        Assert.Null(SessionRegistry.FromJson(SessionRegistry.ToJson(Current("none1")))!.BootTicks);
    }

    [Fact]
    public void On_linux_matching_boot_ticks_keep_a_session_whose_clock_start_moved()
    {
        if (SessionRegistry.BootTicks(Environment.ProcessId) is not { } ticks)
        {
            Assert.False(OperatingSystem.IsLinux());
            return;
        }

        var moved = Current("moved", SessionRegistry.CurrentStart().AddMinutes(-5)) with { BootTicks = ticks };
        var reused = Current("reuse", SessionRegistry.CurrentStart()) with { BootTicks = ticks + 1 };

        Assert.True(SessionRegistry.IsAlive(moved));
        Assert.False(SessionRegistry.IsAlive(reused));
    }

    [Fact]
    public void Sessions_are_sorted_by_start_time()
    {
        var start = SessionRegistry.CurrentStart();
        SessionRegistry.Write(_dir, Current("later", start.AddSeconds(1)));
        SessionRegistry.Write(_dir, Current("first", start));

        Assert.Equal(["first", "later"], SessionRegistry.ReadLive(_dir).Select(s => s.Id));
    }

    [Fact]
    public void Delete_removes_the_file_and_ignores_a_missing_one()
    {
        SessionRegistry.Write(_dir, Current("abcde"));

        SessionRegistry.Delete(_dir, "abcde");
        SessionRegistry.Delete(_dir, "abcde");

        Assert.False(File.Exists(SessionRegistry.FilePath(_dir, "abcde")));
    }

    [Fact]
    public void New_ids_have_five_easy_characters_and_skip_taken_ones()
    {
        var ids = Enumerable.Range(0, 200).Select(_ => SessionRegistry.NewId(_dir)).ToList();

        Assert.All(ids, id =>
        {
            Assert.Equal(SessionRegistry.IdLength, id.Length);
            Assert.All(id, c => Assert.Contains(c, SessionRegistry.IdCharacters));
        });
        Assert.DoesNotContain('0', SessionRegistry.IdCharacters);
        Assert.DoesNotContain('o', SessionRegistry.IdCharacters);
        Assert.DoesNotContain('l', SessionRegistry.IdCharacters);
        Assert.DoesNotContain('1', SessionRegistry.IdCharacters);
        Assert.DoesNotContain('i', SessionRegistry.IdCharacters);
    }
}

public sealed class WebSessionsTests : IDisposable
{
    private const string Token = "0123456789abcdef0123456789abcdef";
    private readonly string _config = Path.Combine(Path.GetTempPath(), "solv-websessions-" + Guid.NewGuid().ToString("N"), ".solv");

    private readonly Func<System.Diagnostics.Process, bool> _isSolv = WebSessions.IsSolvProcess;

    public WebSessionsTests()
    {
        WebSessions.IsSolvProcess = _ => true;
    }

    public void Dispose()
    {
        WebSessions.IsSolvProcess = _isSolv;
        var root = Path.GetDirectoryName(_config)!;
        if (Directory.Exists(root))
        {
            Directory.Delete(root, true);
        }
    }

    private string Registry => WebSessions.RegistryFolder(_config);

    private void WriteToken()
    {
        Directory.CreateDirectory(_config);
        File.WriteAllText(Path.Combine(_config, WebModule.TokenFile), Token);
    }

    [Fact]
    public void List_without_sessions_says_so()
    {
        Assert.Equal("No running web sessions.", WebSessions.List(_config));
    }

    [Fact]
    public void List_shows_id_kind_workspace_and_the_link_with_the_token()
    {
        WriteToken();
        SessionRegistry.Write(Registry, new WebSession("abcde", Environment.ProcessId, SessionRegistry.CurrentStart(), "D:/work/app", "http://localhost:8787/app/", true));

        var text = WebSessions.List(_config);

        Assert.Contains("abcde", text);
        Assert.Contains("hidden", text);
        Assert.Contains("D:/work/app", text);
        Assert.Contains($"http://localhost:8787/app/?t={Token}", text);
        Assert.Contains("--kill <id>", text);
    }

    [Fact]
    public void Without_a_token_file_the_link_has_no_token()
    {
        var session = new WebSession("abcde", 1, DateTime.UtcNow, "", "http://localhost:8787/app/", false);

        Assert.Null(WebSessions.ReadToken(_config));
        Assert.Equal("http://localhost:8787/app/", WebSessions.Link(session, null));
    }

    [Fact]
    public async Task Kill_with_an_unknown_id_fails_with_a_hint()
    {
        var (code, text) = await WebSessions.KillAsync(_config, "zzzzz");

        Assert.Equal(1, code);
        Assert.Contains("--list-sessions", text);
    }

    [Fact]
    public async Task Kill_asks_the_session_to_quit_with_the_token()
    {
        WriteToken();
        using var sleeper = StartSleeper();
        var quits = 0;
        using var server = StartServer(() =>
        {
            Interlocked.Increment(ref quits);
            sleeper.Kill();
        });
        SessionRegistry.Write(Registry, new WebSession("quit1", sleeper.Id, sleeper.StartTime.ToUniversalTime(), "D:/work/app", $"http://localhost:{server.Port}{server.Path}", true));

        var (code, text) = await WebSessions.KillAsync(_config, "QUIT1");

        Assert.Equal(0, code);
        Assert.StartsWith("Stopped quit1", text);
        Assert.Equal(1, quits);
        Assert.False(File.Exists(SessionRegistry.FilePath(Registry, "quit1")));
    }

    [Fact]
    public async Task Kill_does_not_touch_a_process_that_is_not_solv()
    {
        using var sleeper = StartSleeper();
        WebSessions.IsSolvProcess = _ => false;
        SessionRegistry.Write(Registry, new WebSession("fake1", sleeper.Id, sleeper.StartTime.ToUniversalTime(), "D:/work/app", "http://localhost:1/none/", true));

        var (code, text) = await WebSessions.KillAsync(_config, "fake1");

        Assert.Equal(1, code);
        Assert.Contains("is not solv", text);
        Assert.False(sleeper.HasExited);
        sleeper.Kill();
    }

    [Theory]
    [InlineData("http://localhost:8787/app/", true)]
    [InlineData("http://127.0.0.1:8787/app/", true)]
    [InlineData("http://[::1]:8787/app/", true)]
    [InlineData("http://attacker.example/", false)]
    [InlineData("http://203.0.113.9:8787/", false)]
    [InlineData("file:///etc/passwd", false)]
    [InlineData("not a url", false)]
    public void The_token_is_only_sent_to_this_machine(string url, bool expected)
    {
        Assert.Equal(expected, WebSessions.IsThisMachine(url));
    }

    [Fact]
    public async Task Kill_ends_a_session_that_does_not_answer()
    {
        using var sleeper = StartSleeper();
        SessionRegistry.Write(Registry, new WebSession("dead1", sleeper.Id, sleeper.StartTime.ToUniversalTime(), "D:/work/app", "http://localhost:1/none/", true));

        var (code, text) = await WebSessions.KillAsync(_config, "dead1");

        Assert.Equal(0, code);
        Assert.StartsWith("Killed dead1", text);
        Assert.True(sleeper.HasExited);
        Assert.False(File.Exists(SessionRegistry.FilePath(Registry, "dead1")));
    }

    [Fact]
    public void Child_arguments_drop_web_only_and_add_web_once()
    {
        Assert.Equal(["--model", "2", "--web"], WebSessions.ChildArguments(["--web-only", "--model", "2"]));
        Assert.Equal(["--web", "--model", "2"], WebSessions.ChildArguments(["--web", "--web-only", "--model", "2"]));
    }

    [Fact]
    public void The_child_is_hidden_marked_detached_and_gets_no_herdr_variables()
    {
        Environment.SetEnvironmentVariable("HERDR_SOLV_TEST", "1");
        try
        {
            var start = WebSessions.ChildStartInfo(["--web-only"]);

            Assert.False(start.UseShellExecute);
            Assert.True(start.CreateNoWindow);
            Assert.True(start.RedirectStandardInput && start.RedirectStandardOutput && start.RedirectStandardError);
            Assert.Equal("1", start.Environment[WebSessions.DetachedVariable]);
            Assert.DoesNotContain(start.Environment.Keys, k => k.StartsWith("HERDR_", StringComparison.OrdinalIgnoreCase));
            Assert.Contains("--web", start.ArgumentList);
            Assert.DoesNotContain("--web-only", start.ArgumentList);
        }
        finally
        {
            Environment.SetEnvironmentVariable("HERDR_SOLV_TEST", null);
        }
    }

    [Fact]
    public void Log_tail_keeps_the_last_lines_and_handles_a_missing_file()
    {
        Directory.CreateDirectory(_config);
        var path = Path.Combine(_config, "web.log");
        File.WriteAllLines(path, Enumerable.Range(1, 30).Select(i => $"line {i}"));

        var tail = WebSessions.LogTail(path).Split('\n');

        Assert.Equal(20, tail.Length);
        Assert.Equal("line 30", tail[^1]);
        Assert.Equal("(no log)", WebSessions.LogTail(Path.Combine(_config, "missing.log")));
    }

    private static Process StartSleeper()
    {
        var start = OperatingSystem.IsWindows()
            ? new ProcessStartInfo("ping", "-n 60 127.0.0.1")
            : new ProcessStartInfo("sleep", "60");
        start.UseShellExecute = false;
        start.CreateNoWindow = true;
        start.RedirectStandardOutput = true;
        return Process.Start(start)!;
    }

    private static WebServer StartServer(Action quit)
    {
        var server = new WebServer(new WebUi(), () => new WebState([], null, [], "", null, "1.0"), Token, null, quit);
        string? error = "not started";
        for (int attempt = 0; attempt < 10 && error != null; attempt++)
        {
            error = server.Start("127.0.0.1", WebServerTests.FreePort(), "kill-test");
        }
        Assert.Null(error);
        return server;
    }
}

public sealed class WebRestartArgumentsTests
{
    [Fact]
    public void Running_web_without_flag_adds_web_argument()
    {
        Assert.Equal(["--model-select", "--web"], WebModule.WithWebArgument(["--model-select"], webRunning: true));
    }

    [Fact]
    public void Web_off_keeps_arguments()
    {
        Assert.Equal(["--model-select"], WebModule.WithWebArgument(["--model-select"], webRunning: false));
    }

    [Fact]
    public void Web_flag_already_present_is_not_added_twice()
    {
        Assert.Equal(["--web"], WebModule.WithWebArgument(["--web"], webRunning: true));
    }

    [Fact]
    public void Added_web_argument_survives_restart_argument_cleanup()
    {
        var args = Restart.Arguments(WebModule.WithWebArgument([], webRunning: true), "abc");
        Assert.Equal(["--web", "--resume", "abc"], args);
    }

    [Fact]
    public void Unsafe_session_ids_with_path_separators_are_rejected()
    {
        var json = """{"id":"../escape","pid":1,"started":"2026-01-01T00:00:00Z","workspace":"D:/w","url":"http://localhost:8787/w/","hidden":true}""";

        Assert.Null(SessionRegistry.FromJson(json));
        Assert.False(SessionRegistry.IsSafeId("../escape"));
        Assert.True(SessionRegistry.IsSafeId("abcde"));
    }

    [Fact]
    public async Task Kill_without_an_id_returns_exit_code_1_early()
    {
        var code = await WebSessions.RunEarlyAsync([WebSessions.KillArgument]);

        Assert.Equal(1, code);
    }
}
