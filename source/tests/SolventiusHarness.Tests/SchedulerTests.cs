using System.Text.Json.Nodes;

using SolventiusHarness.Core;
using SolventiusHarness.Tools;

namespace SolventiusHarness.Tests;

public class CronExpressionTests
{
    private static DateTime Next(string expression, string after)
    {
        return CronExpression.Parse(expression, out var error)!.NextAfter(DateTime.Parse(after))!.Value;
    }

    [Theory]
    [InlineData("* * * * *", "2026-11-25 10:00:30", "2026-11-25 10:01")]
    [InlineData("*/15 * * * *", "2026-11-25 10:01", "2026-11-25 10:15")]
    [InlineData("0 9 * * *", "2026-11-25 09:00", "2026-11-26 09:00")]
    [InlineData("0 9 * * 1-5", "2026-11-27 10:00", "2026-11-30 09:00")]
    [InlineData("30 8,17 * * *", "2026-11-25 09:00", "2026-11-25 17:30")]
    [InlineData("0 0 1 * *", "2026-11-25 00:00", "2026-12-01 00:00")]
    [InlineData("0 0 29 2 *", "2026-03-01 00:00", "2028-02-29 00:00")]
    [InlineData("0 12 * * 0", "2026-11-25 00:00", "2026-11-29 12:00")]
    [InlineData("0 12 * * 7", "2026-11-25 00:00", "2026-11-29 12:00")]
    [InlineData("0 12 1 * 1", "2026-11-25 00:00", "2026-11-30 12:00")]
    [InlineData("5/20 * * * *", "2026-11-25 10:06", "2026-11-25 10:25")]
    public void Next_fire_time_follows_cron_rules(string expression, string after, string expected)
    {
        Assert.Equal(DateTime.Parse(expected), Next(expression, after));
    }

    [Theory]
    [InlineData("* * * *")]
    [InlineData("60 * * * *")]
    [InlineData("* 24 * * *")]
    [InlineData("* * 0 * *")]
    [InlineData("* * * 13 *")]
    [InlineData("* * * * 8")]
    [InlineData("5-1 * * * *")]
    [InlineData("*/0 * * * *")]
    [InlineData("a * * * *")]
    public void Bad_expressions_are_refused_with_a_reason(string expression)
    {
        Assert.Null(CronExpression.Parse(expression, out var error));
        Assert.False(string.IsNullOrEmpty(error));
    }

    [Theory]
    [InlineData("0/2147483647 * * * *", "2026-01-01 10:00")]
    [InlineData("5/2147483647 * * * *", "2026-01-01 10:05")]
    public void A_huge_step_matches_only_the_start(string expression, string expected)
    {
        Assert.Equal(DateTime.Parse(expected), Next(expression, "2026-01-01 09:59"));
    }

    [Fact]
    public void A_weekday_step_does_not_wrap_to_sunday()
    {
        var cron = CronExpression.Parse("0 9 * * 1/3", out _)!;

        Assert.Equal(DateTime.Parse("2026-11-26 09:00"), cron.NextAfter(DateTime.Parse("2026-11-23 10:00")));
        Assert.Equal(DateTime.Parse("2026-11-30 09:00"), cron.NextAfter(DateTime.Parse("2026-11-26 10:00")));
    }

    [Fact]
    public void A_date_that_never_comes_has_no_next_time()
    {
        Assert.Null(CronExpression.Parse("0 0 31 2 *", out _)!.NextAfter(DateTime.Parse("2026-01-01")));
    }
}

public class SchedulerTests
{
    private DateTime _now = new(2026, 11, 25, 10, 0, 0);
    private readonly Scheduler _scheduler = new();

    public SchedulerTests()
    {
        _scheduler.Clock = () => _now;
    }

    [Fact]
    public void Wakeup_is_due_only_after_its_delay_and_fires_once()
    {
        _scheduler.SetWakeup(TimeSpan.FromMinutes(5), "check", "why");

        Assert.Null(_scheduler.TakeDue());
        _now = _now.AddMinutes(5);
        Assert.Equal(new Scheduler.Due("check", "why"), _scheduler.TakeDue());
        Assert.Null(_scheduler.TakeDue());
    }

    [Fact]
    public void A_new_wakeup_replaces_the_old_one()
    {
        _scheduler.SetWakeup(TimeSpan.FromMinutes(1), "old", "r");
        _scheduler.SetWakeup(TimeSpan.FromMinutes(2), "new", "r");
        _now = _now.AddMinutes(3);

        Assert.Equal("new", _scheduler.TakeDue()!.Prompt);
        Assert.Null(_scheduler.TakeDue());
    }

    [Fact]
    public void Interval_loop_repeats_and_stop_ends_it()
    {
        _scheduler.StartLoop(TimeSpan.FromMinutes(10), "build");

        _now = _now.AddMinutes(10);
        Assert.Equal("build", _scheduler.TakeDue()!.Prompt);
        Assert.Null(_scheduler.TakeDue());
        _now = _now.AddMinutes(10);
        Assert.Equal("/loop every 10m", _scheduler.TakeDue()!.Reason);

        Assert.True(_scheduler.StopLoop());
        _now = _now.AddHours(1);
        Assert.Null(_scheduler.TakeDue());
        Assert.False(_scheduler.HasWork);
    }

    [Fact]
    public void Cron_job_fires_on_schedule_and_once_jobs_are_removed()
    {
        var every = _scheduler.AddCron(CronExpression.Parse("*/30 * * * *", out _)!, "poll", recurring: true);
        _scheduler.AddCron(CronExpression.Parse("15 10 * * *", out _)!, "once", recurring: false);

        Assert.Equal(new DateTime(2026, 11, 25, 10, 15, 0), _scheduler.NextDue());
        _now = new DateTime(2026, 11, 25, 10, 15, 0);
        Assert.Equal("once", _scheduler.TakeDue()!.Prompt);
        _now = new DateTime(2026, 11, 25, 10, 30, 0);
        Assert.Equal("poll", _scheduler.TakeDue()!.Prompt);
        Assert.Equal([every.Id], _scheduler.CronJobs.Select(j => j.Id));
        Assert.Equal(new DateTime(2026, 11, 25, 11, 0, 0), _scheduler.CronJobs[0].Next);
    }

    [Fact]
    public void Clear_removes_everything()
    {
        _scheduler.StartLoop(null, "x");
        _scheduler.SetWakeup(TimeSpan.Zero, "x", "r");
        _scheduler.AddCron(CronExpression.Parse("* * * * *", out _)!, "y", true);

        _scheduler.Clear();

        Assert.False(_scheduler.HasWork);
        Assert.Null(_scheduler.Loop);
    }

    [Theory]
    [InlineData(5, 60)]
    [InlineData(600, 600)]
    [InlineData(99999, 3600)]
    public void Delay_is_clamped_to_one_minute_to_one_hour(int seconds, int expected)
    {
        Assert.Equal(TimeSpan.FromSeconds(expected), Scheduler.Clamp(seconds));
    }

    [Theory]
    [InlineData("30s", 30)]
    [InlineData("5m", 300)]
    [InlineData("2H", 7200)]
    [InlineData("1d", 86400)]
    public void Intervals_parse(string text, int seconds)
    {
        Assert.Equal(TimeSpan.FromSeconds(seconds), Scheduler.ParseInterval(text));
    }

    [Theory]
    [InlineData("5")]
    [InlineData("m")]
    [InlineData("0m")]
    [InlineData("check")]
    public void Non_intervals_are_null(string text)
    {
        Assert.Null(Scheduler.ParseInterval(text));
    }

    [Theory]
    [InlineData("2147483647d")]
    [InlineData("2147483647h")]
    [InlineData("400d")]
    public void Huge_intervals_are_capped_at_a_year(string text)
    {
        Assert.Equal(Scheduler.MaxInterval, Scheduler.ParseInterval(text));
    }

    [Fact]
    public void A_loop_with_the_longest_interval_starts()
    {
        _scheduler.StartLoop(Scheduler.ParseInterval("2147483647d"), "yearly");

        Assert.Equal(_now + Scheduler.MaxInterval, _scheduler.NextDue());
    }

    [Fact]
    public async Task Wait_does_not_fail_when_the_clock_moves_past_the_due_time()
    {
        var start = new DateTime(2026, 11, 25, 10, 0, 0);
        int calls = 0;
        _scheduler.Clock = () => start.AddSeconds(calls++);
        _scheduler.SetWakeup(TimeSpan.FromSeconds(1.5), "x", "r");

        await _scheduler.WaitForDueAsync(TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Wait_returns_when_a_job_becomes_due()
    {
        _scheduler.Clock = () => DateTime.Now;
        _scheduler.SetWakeup(TimeSpan.FromMilliseconds(50), "x", "r");

        await _scheduler.WaitForDueAsync(TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        Assert.NotNull(_scheduler.TakeDue());
    }

    [Fact]
    public async Task Wait_wakes_when_a_job_is_added()
    {
        _scheduler.Clock = () => DateTime.Now;
        var wait = _scheduler.WaitForDueAsync(TestContext.Current.CancellationToken);
        await Task.Delay(50, TestContext.Current.CancellationToken);
        Assert.False(wait.IsCompleted);

        _scheduler.SetWakeup(TimeSpan.Zero, "x", "r");

        await wait.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
    }
}

public class ScheduleToolTests : IDisposable
{
    private readonly TestWorkspace _ws = new();

    public void Dispose()
    {
        _ws.Dispose();
    }

    [Fact]
    public async Task Schedule_wakeup_sets_a_clamped_wakeup_and_stop_clears_the_loop()
    {
        _ws.Session.Scheduler.StartLoop(null, "check");

        var result = await _ws.Run(new ScheduleWakeup(), new { delay_seconds = 10, prompt = "check", reason = "soon" });

        Assert.Contains("in 1m (clamped from 10 s)", result);
        Assert.Equal("check", _ws.Session.Scheduler.PendingWakeup!.Prompt);
        Assert.Equal("ok: loop stopped; nothing is scheduled", await _ws.Run(new ScheduleWakeup(), new { stop = true }));
        Assert.Null(_ws.Session.Scheduler.Loop);
        Assert.Null(_ws.Session.Scheduler.PendingWakeup);
    }

    [Fact]
    public async Task Schedule_wakeup_needs_a_delay_and_a_prompt()
    {
        Assert.StartsWith("error: give delay_seconds", await _ws.Run(new ScheduleWakeup(), new { prompt = "x" }));
        Assert.StartsWith("error: give delay_seconds", await _ws.Run(new ScheduleWakeup(), new { delay_seconds = 60 }));
    }

    [Fact]
    public async Task Cron_creates_lists_and_deletes_jobs()
    {
        var created = await _ws.Run(new Cron(), new { action = "create", expression = "0 9 * * 1-5", prompt = "standup notes" });
        Assert.StartsWith("ok: job c1 next runs", created);

        var list = await _ws.Run(new Cron(), new { action = "list" });
        Assert.Contains("c1  0 9 * * 1-5  next", list);
        Assert.Contains("standup notes", list);

        Assert.Equal("ok: job c1 deleted", await _ws.Run(new Cron(), new { action = "delete", id = "c1" }));
        Assert.Equal("no cron jobs", await _ws.Run(new Cron(), new { action = "list" }));
    }

    [Fact]
    public async Task Cron_refuses_bad_input()
    {
        Assert.StartsWith("error: a cron expression has 5 fields", await _ws.Run(new Cron(), new { action = "create", expression = "0 9 *", prompt = "x" }));
        Assert.Equal("error: create needs a prompt", await _ws.Run(new Cron(), new { action = "create", expression = "0 9 * * *" }));
        Assert.Equal("error: this expression never fires", await _ws.Run(new Cron(), new { action = "create", expression = "0 0 31 2 *", prompt = "x" }));
        Assert.StartsWith("error: no job c9", await _ws.Run(new Cron(), new { action = "delete", id = "c9" }));
        Assert.Equal("error: action must be create, list or delete", await _ws.Run(new Cron(), new { action = "run" }));
    }

    [Fact]
    public async Task Cron_refuses_a_slash_command()
    {
        var result = await _ws.Run(new Cron(), new { action = "create", expression = "* * * * *", prompt = " /session-mode Full" });

        Assert.StartsWith("error: a scheduled prompt cannot be a /command", result);
        Assert.Empty(_ws.Session.Scheduler.CronJobs);
    }

    [Fact]
    public async Task Cron_jobs_are_marked_as_written_by_a_tool()
    {
        await _ws.Run(new Cron(), new { action = "create", expression = "* * * * *", prompt = "poll" });

        Assert.True(_ws.Session.Scheduler.CronJobs.Single().FromTool);
    }

    [Fact]
    public async Task Schedule_wakeup_refuses_a_slash_command_that_is_not_the_loop_prompt()
    {
        _ws.Session.Scheduler.StartLoop(null, "/context");

        Assert.StartsWith("error: a scheduled prompt cannot be a /command", await _ws.Run(new ScheduleWakeup(), new { delay_seconds = 60, prompt = "/session-mode Full" }));
        Assert.StartsWith("ok: wake-up at", await _ws.Run(new ScheduleWakeup(), new { delay_seconds = 60, prompt = "/context" }));
        Assert.False(_ws.Session.Scheduler.PendingWakeup!.FromTool);
    }

    [Fact]
    public async Task Schedule_wakeup_with_a_new_prompt_is_marked_as_written_by_a_tool()
    {
        _ws.Session.Scheduler.StartLoop(null, "check");

        await _ws.Run(new ScheduleWakeup(), new { delay_seconds = 60, prompt = "something else" });

        Assert.True(_ws.Session.Scheduler.PendingWakeup!.FromTool);
    }

    [Fact]
    public async Task Cron_keeps_at_most_twenty_jobs()
    {
        for (int i = 0; i < Scheduler.MaxCronJobs; i++)
        {
            await _ws.Run(new Cron(), new { action = "create", expression = "* * * * *", prompt = $"p{i}" });
        }

        Assert.StartsWith("error: at most 20 jobs", await _ws.Run(new Cron(), new { action = "create", expression = "* * * * *", prompt = "one more" }));
    }
}

public class SchedulerLoopTests : IDisposable
{
    private readonly TestWorkspace _ws = new();
    private readonly FakeModelServer _server = new();

    public void Dispose()
    {
        _server.Dispose();
        _ws.Dispose();
    }

    private async Task<FakeUi> Run(FakeUi ui, SessionMode mode = SessionMode.Edit, int deferAbove = 10, bool wake = true)
    {
        var settings = new HarnessSettings
        {
            UserSettings = new UserSettings
            {
                UserModels = [new ModelConfig { Id = "fake", Endpoint = _server.Endpoint, ContextSize = 40960 }],
                RequestTimeout = 30,
                DeferToolsAbove = deferAbove
            },
            AppState = new AppState { ActiveModel = "fake" }
        };
        _ws.Session.SetSessionMode(mode);
        ui.CanWake = wake;
        var loop = new AgenticLoop(settings, _ws.Session, [new ReadFile(), new ScheduleWakeup(), new Cron()], ui, new Logger.Logger(), new CommandHandler(settings, _ws.Session));
        Assert.Equal("", await loop.ExecuteLoop(TestContext.Current.CancellationToken));
        return ui;
    }

    private List<string> ToolNames(int request) => [.. _server.Requests[request]["tools"]!.AsArray().Select(t => (string)t!["function"]!["name"]!)];

    [Fact]
    public async Task Cron_is_deferred_behind_tool_search_and_loads_on_select()
    {
        _server.CallTool("tool_search", new { query = "select:cron" }).CallTool("cron", new { action = "list" }).Reply("none");

        await Run(new FakeUi("any jobs?"));

        Assert.Equal(["read_file", "tool_search"], ToolNames(0));
        Assert.Equal(["read_file", "tool_search", "cron"], ToolNames(1));
        Assert.Equal("no cron jobs", (string?)_server.MessagesOf(2)[^1]!["content"]);
    }

    [Fact]
    public async Task Cron_is_sent_in_full_when_deferring_is_off()
    {
        _server.Reply("ok");

        await Run(new FakeUi("hi"), deferAbove: 0);

        Assert.Equal(["read_file", "cron"], ToolNames(0));
    }

    [Fact]
    public async Task Interval_loop_runs_the_prompt_at_once_as_a_scheduled_message()
    {
        _server.Reply("build is green");

        var ui = await Run(new FakeUi("/loop 5m check the build"));

        Assert.Contains(ui.Infos, i => i.StartsWith("Loop started: runs now and then every 5m"));
        Assert.Contains("Scheduled (/loop every 5m): check the build", ui.Infos);
        Assert.Equal("[scheduled: /loop every 5m] check the build", (string?)_server.MessagesOf(0)[^1]!["content"]);
        Assert.DoesNotContain("schedule_wakeup", ToolNames(0));
        Assert.Single(_server.Requests);
    }

    [Fact]
    public async Task Dynamic_loop_offers_schedule_wakeup_and_the_model_can_stop_it()
    {
        _server.CallTool("schedule_wakeup", new { stop = true }).Reply("stopped");

        var ui = await Run(new FakeUi("/loop watch the logs"));

        var message = (string?)_server.MessagesOf(0)[^1]!["content"];
        Assert.StartsWith("[scheduled: /loop] watch the logs", message);
        Assert.Contains("call schedule_wakeup with delay_seconds and prompt \"watch the logs\"", message);
        Assert.Contains("schedule_wakeup", ToolNames(0));
        Assert.Equal("ok: loop stopped; nothing is scheduled", (string?)_server.MessagesOf(1)[^1]!["content"]);
        Assert.Null(_ws.Session.Scheduler.Loop);
    }

    [Fact]
    public async Task Stopping_a_dynamic_loop_keeps_schedule_wakeup_in_the_tool_list_until_clear()
    {
        _server.CallTool("schedule_wakeup", new { stop = true }).Reply("stopped").Reply("after").Reply("fresh");

        await Run(new FakeUi("/loop watch the logs", "next", "/clear", "after clear"));

        Assert.Contains("schedule_wakeup", ToolNames(0));
        Assert.Equal(ToolNames(0), ToolNames(2));
        Assert.DoesNotContain("schedule_wakeup", ToolNames(3));
    }

    [Fact]
    public async Task A_wakeup_that_comes_due_while_waiting_starts_a_turn()
    {
        var start = DateTime.Now;
        var scheduler = _ws.Session.Scheduler;
        scheduler.Clock = () => scheduler.PendingWakeup is { Prompt: "look again" } ? start.AddHours(2) : start;
        _server.CallTool("schedule_wakeup", new { delay_seconds = 60, prompt = "look again", reason = "later" }).Reply("set").Reply("looked");

        var ui = await Run(new FakeUi("/loop look"));

        Assert.Contains("Scheduled (later): look again", ui.Infos);
        Assert.StartsWith("[scheduled: later] look again", (string?)_server.MessagesOf(2)[^1]!["content"]);
    }

    [Fact]
    public async Task Slash_prompt_in_a_loop_runs_as_a_command()
    {
        var ui = await Run(new FakeUi("/loop 10m /context"));

        Assert.Empty(_server.Requests);
        Assert.Contains("Scheduled (/loop every 10m): /context", ui.Infos);
    }

    private void JumpClockOnceAWakeupIsSet()
    {
        var start = DateTime.Now;
        var scheduler = _ws.Session.Scheduler;
        scheduler.Clock = () => scheduler.PendingWakeup is null ? start : start.AddHours(2);
    }

    [Fact]
    public async Task A_prompt_written_by_a_tool_attaches_no_images()
    {
        string image = Path.GetFullPath(_ws.PathOf("pic.png"));
        File.WriteAllBytes(image, Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg=="));
        JumpClockOnceAWakeupIsSet();
        _server.CallTool("schedule_wakeup", new { delay_seconds = 60, prompt = $"look at {image}", reason = "r" }).Reply("set").Reply("ok").Reply("ok");

        await Run(new FakeUi("go", $"look at {image}"));

        Assert.StartsWith("[scheduled: r] look at", (string?)_server.MessagesOf(2)[^1]!["content"]);
        Assert.DoesNotContain("image", _server.MessagesOf(2)[^1]!.ToJsonString());
        Assert.Contains("image", _server.MessagesOf(3)[^1]!.ToJsonString());
    }

    [Fact]
    public async Task Without_wake_support_a_due_job_runs_before_the_next_input()
    {
        JumpClockOnceAWakeupIsSet();
        _server.CallTool("schedule_wakeup", new { delay_seconds = 60, prompt = "check", reason = "r" }).Reply("set").Reply("checked").Reply("hello");

        await Run(new FakeUi("hi", "second"), wake: false);

        Assert.Equal("[scheduled: r] check", (string?)_server.MessagesOf(2)[^1]!["content"]);
        Assert.Equal("second", (string?)_server.MessagesOf(3)[^1]!["content"]);
    }

    [Fact]
    public async Task Loop_status_stop_and_warnings()
    {
        var ui = await Run(new FakeUi("/loop", "/loop stop", "/loop 1m /loop 2m x"), SessionMode.Auto);

        Assert.Contains("No loop runs. /loop [interval] <prompt> starts one.", ui.Infos);
        Assert.Contains("No loop runs.", ui.Infos);
        Assert.Contains("A loop cannot start another loop.", ui.Infos);
    }

    [Fact]
    public async Task Auto_mode_loop_warns_and_clear_ends_it()
    {
        _server.Reply("ok");

        var ui = await Run(new FakeUi("/loop 30m check", "/clear"), SessionMode.Auto);

        Assert.Contains(ui.Infos, i => i.Contains("Careful: in Auto mode each run acts without asking."));
        Assert.False(_ws.Session.Scheduler.HasWork);
    }

    [Fact]
    public async Task Cron_during_dynamic_loop_does_not_get_loop_note_and_reworded_wakeup_keeps_it()
    {
        var now = new DateTime(2026, 6, 1, 10, 0, 0);
        var scheduler = _ws.Session.Scheduler;
        scheduler.Clock = () => _server.Requests.Count switch
        {
            < 2 => now,
            2 => now.AddMinutes(1),
            _ => now.AddHours(2)
        };

        _server.CallTool("schedule_wakeup", new { delay_seconds = 3600, prompt = "check logs again", reason = "next check" })
            .Reply("scheduled")
            .Reply("cron done")
            .Reply("loop done");

        var ui = new FakeUi("/loop watch the logs")
        {
            BeforeInput = _ => scheduler.AddCron(CronExpression.Parse("1 10 * * *", out _)!, "daily cron task", recurring: false, fromTool: true)
        };
        await Run(ui);

        string cronPrompt = (string)_server.MessagesOf(2)[^1]!["content"]!;
        Assert.Contains("daily cron task", cronPrompt);
        Assert.DoesNotContain("This runs in a /loop", cronPrompt);

        string wakeupPrompt = (string)_server.MessagesOf(3)[^1]!["content"]!;
        Assert.Contains("check logs again", wakeupPrompt);
        Assert.Contains("This runs in a /loop", wakeupPrompt);
        Assert.Contains("prompt \"watch the logs\"", wakeupPrompt);
    }
}
