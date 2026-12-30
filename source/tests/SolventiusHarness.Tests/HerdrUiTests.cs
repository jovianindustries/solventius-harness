using SolventiusHarness.Core;
using SolventiusHarness.Herdr;
using SolventiusHarness.Tools;
using SolventiusHarness.UI;

namespace SolventiusHarness.Tests;

public class HerdrUiTests
{
    private readonly List<IReadOnlyList<string>> _calls = [];

    private HerdrUi Create(FakeUi inner)
    {
        return new HerdrUi(inner, "w1:p2", args =>
        {
            _calls.Add(args);
            return Task.CompletedTask;
        });
    }

    private static string? Value(IReadOnlyList<string> args, string option)
    {
        var i = args.ToList().IndexOf(option);
        return i >= 0 && i + 1 < args.Count ? args[i + 1] : null;
    }

    [Fact]
    public async Task Reading_input_reports_idle_then_working()
    {
        var ui = Create(new FakeUi("hello"));

        var input = await ui.ReadInputAsync(SessionMode.Edit, TestContext.Current.CancellationToken);

        Assert.Equal("hello", input);
        Assert.Equal(["idle", "working"], _calls.Select(c => Value(c, "--state")));
    }

    [Fact]
    public async Task Ask_reports_blocked_then_working_and_passes_the_answer()
    {
        var inner = new FakeUi { AskAnswer = "2" };
        var ui = Create(inner);

        var answer = await ui.AskAsync("which?", TestContext.Current.CancellationToken);

        Assert.Equal("2", answer);
        Assert.Equal(["which?"], inner.Asks);
        Assert.Equal(["blocked", "working"], _calls.Select(c => Value(c, "--state")));
        Assert.Equal("Waiting for an answer", Value(_calls[0], "--message"));
    }

    [Fact]
    public async Task Confirm_reports_blocked_then_working_and_passes_the_answer()
    {
        var inner = new FakeUi { ConfirmAnswer = true };
        var ui = Create(inner);

        var answer = await ui.ConfirmAsync("delete x", Risk.Destructive, TestContext.Current.CancellationToken);

        Assert.Equal(ConfirmAnswer.Yes, answer);
        Assert.Single(inner.Confirms);
        Assert.Equal(["blocked", "working"], _calls.Select(c => Value(c, "--state")));
        Assert.Equal("Waiting for approval", Value(_calls[0], "--message"));
    }

    [Fact]
    public async Task Reports_name_the_pane_source_agent_and_increase_seq()
    {
        var ui = Create(new FakeUi("a", "b"));

        await ui.ReadInputAsync(SessionMode.Edit, TestContext.Current.CancellationToken);
        await ui.ReadInputAsync(SessionMode.Edit, TestContext.Current.CancellationToken);

        Assert.All(_calls, c =>
        {
            Assert.Equal(["pane", "report-agent"], c.Take(2));
            Assert.Equal("w1:p2", c[^1]);
            Assert.Equal(HerdrUi.Source, Value(c, "--source"));
            Assert.Equal(HerdrUi.Agent, Value(c, "--agent"));
        });
        var seqs = _calls.Select(c => long.Parse(Value(c, "--seq")!)).ToList();
        Assert.Equal(Enumerable.Range(0, 4).Select(i => seqs[0] + i), seqs);
    }

    [Fact]
    public async Task A_restarted_harness_starts_above_the_previous_run_seq()
    {
        var first = Create(new FakeUi("a"));
        await first.ReadInputAsync(SessionMode.Edit, TestContext.Current.CancellationToken);
        var lastOfFirstRun = long.Parse(Value(_calls[^1], "--seq")!);
        await Task.Delay(5, TestContext.Current.CancellationToken);

        var second = Create(new FakeUi("b"));
        await second.ReadInputAsync(SessionMode.Edit, TestContext.Current.CancellationToken);

        Assert.True(long.Parse(Value(_calls[^2], "--seq")!) > lastOfFirstRun);
    }

    [Fact]
    public async Task Release_puts_the_pane_first_because_herdr_rejects_it_last()
    {
        var ui = Create(new FakeUi());

        await ui.Release();

        Assert.Equal(["pane", "release-agent", "w1:p2"], _calls.Single().Take(3));
        Assert.Equal(HerdrUi.Source, Value(_calls.Single(), "--source"));
        Assert.Equal(HerdrUi.Agent, Value(_calls.Single(), "--agent"));
    }

    [Fact]
    public void Show_calls_reach_the_inner_ui()
    {
        var inner = new FakeUi();
        var ui = Create(inner);

        ui.ShowReply("r");
        ui.ShowInfo("i");
        ui.ShowWarning("w");
        ui.ShowError("e");

        Assert.Equal(["r"], inner.Replies);
        Assert.Equal(["i"], inner.Infos);
        Assert.Equal(["w"], inner.Warnings);
        Assert.Equal(["e"], inner.Errors);
        Assert.Empty(_calls);
    }

    [Fact]
    public void A_saved_session_reports_its_resume_command_once()
    {
        var ui = Create(new FakeUi());
        ui.ResumeCommand = "solv";

        ui.ReportSession("ab12cd34");
        ui.ReportSession("ab12cd34");

        var call = _calls.Single();
        Assert.Equal(["pane", "report-agent-session"], call.Take(2));
        Assert.Equal(HerdrUi.Source, Value(call, "--source"));
        Assert.Equal(HerdrUi.Agent, Value(call, "--agent"));
        Assert.Equal("ab12cd34", Value(call, "--agent-session-id"));
        Assert.NotNull(Value(call, "--seq"));
        int dashes = call.ToList().IndexOf("--");
        Assert.Equal("w1:p2", call[dashes - 1]);
        Assert.Equal(["solv", "--resume", "ab12cd34"], call.Skip(dashes + 1));
    }

    [Fact]
    public void A_switch_to_another_session_reports_again()
    {
        var ui = Create(new FakeUi());
        ui.ResumeCommand = "solv";

        ui.ReportSession("aaaa1111");
        ui.ReportSession("bbbb2222");

        Assert.Equal(["aaaa1111", "bbbb2222"], _calls.Select(c => Value(c, "--agent-session-id")));
    }

    [Fact]
    public void Without_solv_on_path_nothing_is_reported_and_one_note_is_shown()
    {
        var inner = new FakeUi();
        var ui = Create(inner);

        ui.ReportSession("aaaa1111");
        ui.ReportSession("bbbb2222");

        Assert.Empty(_calls);
        Assert.Single(inner.Infos, i => i.Contains("PATH"));
    }

    [Fact]
    public void Watching_a_session_reports_after_a_save_and_releases_when_it_ends()
    {
        var dir = Path.Combine(Path.GetTempPath(), "harness-tests", $"herdr-{Guid.NewGuid():N}");
        var session = new SessionData { History = new SessionStore(dir) };
        var ui = Create(new FakeUi());
        ui.ResumeCommand = "solv";
        ui.Watch(session);
        try
        {
            session.History.Save(new SessionRecord { Id = "ab12cd34", Messages = [new Message { Role = Role.User, Content = "q" }] });
            session.End();
        }
        finally
        {
            Directory.Delete(dir, true);
        }

        Assert.Equal(["report-agent-session", "release-agent"], _calls.Select(c => c[1]));
    }

    [Fact]
    public void Watching_a_session_shows_the_workspace_folder_in_the_agent_name()
    {
        var root = Path.Combine(Path.GetTempPath(), "harness-tests", "first");
        var session = new SessionData { WorkspaceRoot = root };
        var ui = Create(new FakeUi());

        ui.Watch(session);

        var call = _calls.Single();
        Assert.Equal(["pane", "report-metadata", "w1:p2"], call.Take(3));
        Assert.Equal($"{HerdrUi.Agent} · first", Value(call, "--display-agent"));
        Assert.Equal(HerdrUi.Source, Value(call, "--source"));
        Assert.Equal(HerdrUi.Agent, Value(call, "--agent"));
    }

    [Fact]
    public void Changing_the_workspace_reports_once_per_real_change()
    {
        var parent = Path.Combine(Path.GetTempPath(), "harness-tests");
        var session = new SessionData { WorkspaceRoot = Path.Combine(parent, "first") };
        var ui = Create(new FakeUi());
        ui.Watch(session);

        session.WorkspaceRoot = Path.Combine(parent, "second");
        session.WorkspaceRoot = Path.Combine(parent, "second") + Path.DirectorySeparatorChar;

        Assert.Equal([$"{HerdrUi.Agent} · first", $"{HerdrUi.Agent} · second"], _calls.Select(c => Value(c, "--display-agent")));
    }

    [Fact]
    public void A_workspace_change_reports_a_resume_command_for_the_new_folder()
    {
        var root = Path.Combine(Path.GetTempPath(), "harness-tests", "second");
        var ui = Create(new FakeUi());
        ui.ResumeCommand = "solv";

        ui.ReportWorkspace(root);

        var call = _calls.Single(c => c[1] == "report-agent-session");
        Assert.Null(Value(call, "--agent-session-id"));
        Assert.Equal("w1:p2", call[call.ToList().IndexOf("--") - 1]);
        Assert.Equal(["solv", Arguments.Workspace, root], call.SkipWhile(a => a != "--").Skip(1));
    }

    [Fact]
    public void No_resume_command_without_solv_on_path()
    {
        var ui = Create(new FakeUi());

        ui.ReportWorkspace(Path.Combine(Path.GetTempPath(), "first"));

        Assert.DoesNotContain(_calls, c => c[1] == "report-agent-session");
    }

    [Fact]
    public void After_a_workspace_change_the_same_session_is_reported_again()
    {
        var ui = Create(new FakeUi());
        ui.ResumeCommand = "solv";
        ui.ReportSession("ab12cd34");

        ui.ReportWorkspace(Path.Combine(Path.GetTempPath(), "second"));
        ui.ReportSession("ab12cd34");

        var sessions = _calls.Where(c => c[1] == "report-agent-session").ToList();
        Assert.Equal(["ab12cd34", null, "ab12cd34"], sessions.Select(c => Value(c, "--agent-session-id")));
    }

    [Fact]
    public void No_workspace_sends_nothing()
    {
        var ui = Create(new FakeUi());

        ui.Watch(new SessionData());

        Assert.Empty(_calls);
    }

    [Fact]
    public async Task Release_clears_the_agent_name_before_releasing()
    {
        var ui = Create(new FakeUi());
        ui.ReportWorkspace(Path.Combine(Path.GetTempPath(), "first"));

        await ui.Release();

        Assert.Equal(["report-metadata", "report-metadata", "release-agent"], _calls.Select(c => c[1]));
        Assert.Contains("--clear-display-agent", _calls[1]);
        Assert.Equal("w1:p2", _calls[1][2]);
    }

    [Fact]
    public void Workspace_root_change_event_fires_only_on_a_real_change()
    {
        var session = new SessionData();
        var seen = new List<string?>();
        session.WorkspaceChanged += seen.Add;
        var root = Path.Combine(Path.GetTempPath(), "harness-tests", "ws");

        session.WorkspaceRoot = root;
        session.WorkspaceRoot = root;
        session.WorkspaceRoot = null;

        Assert.Equal([Path.GetFullPath(root), null], seen);
    }

    [Fact]
    public async Task Calls_to_herdr_run_one_after_another_in_seq_order()
    {
        var first = new TaskCompletionSource();
        var started = new List<string>();
        var ui = new HerdrUi(new FakeUi(), "w1:p2", args =>
        {
            lock (started)
            {
                started.Add(args[1]);
            }
            return started.Count == 1 ? first.Task : Task.CompletedTask;
        })
        { ResumeCommand = "solv" };

        ui.ReportSession("ab12cd34");
        var release = ui.Release();

        Assert.Equal(["report-agent-session"], started);
        first.SetResult();
        await release.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.Equal(["report-agent-session", "release-agent"], started);
    }

    [Fact]
    public async Task A_failing_call_does_not_stop_the_next_one()
    {
        var calls = new List<string>();
        var ui = new HerdrUi(new FakeUi(), "w1:p2", args =>
        {
            calls.Add(args[1]);
            return calls.Count == 1 ? Task.FromException(new InvalidOperationException("boom")) : Task.CompletedTask;
        })
        { ResumeCommand = "solv" };

        ui.ReportSession("ab12cd34");
        await ui.Release().WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        Assert.Equal(["report-agent-session", "release-agent"], calls);
    }

    [Fact]
    public void Solv_on_path_gives_the_command_name()
    {
        var dir = Directory.CreateTempSubdirectory("harness-tests-path-").FullName;
        try
        {
            var exe = Path.Combine(dir, OperatingSystem.IsWindows() ? "solv.exe" : "solv");
            File.WriteAllText(exe, "");
            string path = string.Join(Path.PathSeparator, Path.Combine(dir, "missing"), dir);

            Assert.Equal("solv", HerdrUi.CommandOnPath(exe, path, ".COM;.EXE", OperatingSystem.IsWindows()));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void A_different_solv_first_on_path_gives_no_command()
    {
        var mine = Directory.CreateTempSubdirectory("harness-tests-mine-").FullName;
        var other = Directory.CreateTempSubdirectory("harness-tests-other-").FullName;
        try
        {
            var name = OperatingSystem.IsWindows() ? "solv.exe" : "solv";
            var exe = Path.Combine(mine, name);
            File.WriteAllText(exe, "");
            File.WriteAllText(Path.Combine(other, name), "");

            Assert.Null(HerdrUi.CommandOnPath(exe, string.Join(Path.PathSeparator, other, mine), ".EXE", OperatingSystem.IsWindows()));
            Assert.Null(HerdrUi.CommandOnPath(exe, other, ".EXE", OperatingSystem.IsWindows()));
            Assert.Null(HerdrUi.CommandOnPath(exe, null, ".EXE", OperatingSystem.IsWindows()));
            Assert.Null(HerdrUi.CommandOnPath(null, mine, ".EXE", OperatingSystem.IsWindows()));
        }
        finally
        {
            Directory.Delete(mine, true);
            Directory.Delete(other, true);
        }
    }

    [Fact]
    public void An_exe_name_with_an_apostrophe_gives_no_command()
    {
        var dir = Directory.CreateTempSubdirectory("harness-tests-q-").FullName;
        try
        {
            var exe = Path.Combine(dir, OperatingSystem.IsWindows() ? "so'lv.exe" : "so'lv");
            File.WriteAllText(exe, "");

            Assert.Null(HerdrUi.CommandOnPath(exe, dir, ".EXE", OperatingSystem.IsWindows()));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void Outside_herdr_the_ui_is_not_wrapped()
    {
        if (Environment.GetEnvironmentVariable("HERDR_ENV") == "1")
        {
            Assert.Skip("Running inside herdr");
        }
        var inner = new FakeUi();

        Assert.Same(inner, HerdrUi.WrapIfInHerdr(inner, new SessionData()));
    }

    [Fact]
    public async Task Reading_eof_does_not_report_working()
    {
        var ui = Create(new FakeUi());

        var input = await ui.ReadInputAsync(SessionMode.Edit, TestContext.Current.CancellationToken);

        Assert.Null(input);
        Assert.Equal(["idle"], _calls.Select(c => Value(c, "--state")));
    }

    [Fact]
    public void Release_on_ended_session_swallows_faulted_runner()
    {
        var session = new SessionData();
        var ui = new HerdrUi(new FakeUi(), "w1:p2", _ => Task.FromException(new InvalidOperationException("boom")));
        ui.Watch(session);

        session.End();
    }

    [Fact]
    public void CommandOnPath_ignores_quoted_empty_entries_and_uses_target_separator()
    {
        var dir = Directory.CreateTempSubdirectory("harness-tests-sep-").FullName;
        try
        {
            var exe = Path.Combine(dir, "solv.exe");
            File.WriteAllText(exe, "");

            Assert.Equal("solv", HerdrUi.CommandOnPath(exe, $"\"\";;{dir}", ".EXE", windows: true));
            Assert.Null(HerdrUi.CommandOnPath(exe, "\"\"", ".EXE", windows: true));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}
