using System.Text.Json;

using SolventiusHarness.Core;
using SolventiusHarness.Tools;
using SolventiusHarness.UI;

namespace SolventiusHarness.Tests;

public class HeadlessTests : IDisposable
{
    private readonly TestWorkspace _ws = new();
    private readonly FakeModelServer _server = new();

    public void Dispose()
    {
        _server.Dispose();
        _ws.Dispose();
    }

    private static HeadlessOptions Options(params string[] args)
    {
        var (options, error) = HeadlessOptions.Parse(["--prompt", "do it", .. args], () => "");
        Assert.True(options != null, error);
        return options!;
    }

    private static string ParseError(params string[] args)
    {
        var (options, error) = HeadlessOptions.Parse(args, () => "from stdin");
        Assert.Null(options);
        return error!;
    }

    [Fact]
    public void Parse_uses_the_defaults()
    {
        var options = Options("--approval", "auto");

        Assert.Equal("do it", options.Prompt);
        Assert.Equal(SessionMode.Auto, options.Mode);
        Assert.False(options.AllowAll);
        Assert.False(options.Quiet);
        Assert.False(options.NoLog);
        Assert.False(options.SubAgents);
        Assert.Equal(Filters.MaxAgenticTurns, options.MaxSteps);
        Assert.Equal(TimeSpan.FromMinutes(20), options.Timeout);
        Assert.Null(options.WallTimeout);
        Assert.Null(options.JsonPath);
    }

    [Fact]
    public void Parse_reads_every_argument()
    {
        var options = Options("--approval", "Restricted", "--quiet", "--no-log", "--sub-agents", "--max-steps", "40", "--timeout", "1.5", "--wall-timeout", "30", "--json", "out/result.json", "--model", "fake", "--workspace", ".");

        Assert.Equal(SessionMode.Restricted, options.Mode);
        Assert.True(options.Quiet);
        Assert.True(options.NoLog);
        Assert.True(options.SubAgents);
        Assert.Equal(40, options.MaxSteps);
        Assert.Equal(TimeSpan.FromSeconds(90), options.Timeout);
        Assert.Equal(TimeSpan.FromMinutes(30), options.WallTimeout);
        Assert.Equal("out/result.json", options.JsonPath);
    }

    [Fact]
    public void Allow_all_runs_in_full_mode()
    {
        var options = Options("--approval", "allow-all");

        Assert.True(options.AllowAll);
        Assert.Equal(SessionMode.Full, options.Mode);
    }

    [Fact]
    public void Dash_reads_the_prompt_from_stdin()
    {
        var (options, _) = HeadlessOptions.Parse(["--prompt", "-", "--approval", "plan"], () => "task from a pipe");

        Assert.Equal("task from a pipe", options!.Prompt);
        Assert.Equal(SessionMode.Plan, options.Mode);
    }

    [Theory]
    [InlineData("needs --approval", "--prompt", "x")]
    [InlineData("Unknown --approval value: yolo", "--prompt", "x", "--approval", "yolo")]
    [InlineData("Unknown --approval value: 3", "--prompt", "x", "--approval", "3")]
    [InlineData("--resume cannot be used with --prompt", "--prompt", "x", "--approval", "auto", "--resume")]
    [InlineData("--web cannot be used with --prompt", "--prompt", "x", "--approval", "auto", "--web")]
    [InlineData("--max-steps needs a value", "--prompt", "x", "--approval", "auto", "--max-steps")]
    [InlineData("--max-steps needs a whole number", "--prompt", "x", "--approval", "auto", "--max-steps", "0")]
    [InlineData("--timeout needs a number of minutes", "--prompt", "x", "--approval", "auto", "--timeout", "-1")]
    [InlineData("--wall-timeout needs a number of minutes", "--prompt", "x", "--approval", "auto", "--wall-timeout", "soon")]
    [InlineData("--timeout needs a number of minutes", "--prompt", "x", "--approval", "auto", "--timeout", "NaN")]
    [InlineData("--wall-timeout needs a number of minutes", "--prompt", "x", "--approval", "auto", "--wall-timeout", "NaN")]
    [InlineData("--prompt is empty", "--prompt", " ", "--approval", "auto")]
    public void Parse_refuses_bad_arguments(string expected, params string[] args)
    {
        Assert.Contains(expected, ParseError(args));
    }

    [Fact]
    public void Headless_is_requested_by_prompt_but_not_with_help()
    {
        Assert.True(HeadlessOptions.IsRequested(["--prompt", "x"]));
        Assert.False(HeadlessOptions.IsRequested(["--prompt", "x", "--help"]));
        Assert.False(HeadlessOptions.IsRequested(["--model", "x"]));
    }

    [Fact]
    public async Task Budget_does_not_count_paused_time()
    {
        using var budget = new HeadlessBudget(TimeSpan.FromMilliseconds(300));
        budget.Resume();
        await Task.Delay(100, TestContext.Current.CancellationToken);
        budget.Pause();
        await Task.Delay(500, TestContext.Current.CancellationToken);

        Assert.False(budget.IsOver);
        Assert.InRange(budget.ActiveTime, TimeSpan.FromMilliseconds(80), TimeSpan.FromMilliseconds(300));

        budget.Resume();
        await Task.Delay(600, TestContext.Current.CancellationToken);

        Assert.True(budget.IsOver);
        Assert.Equal(BudgetStop.Timeout, budget.Reason);
    }

    [Fact]
    public async Task Budget_wall_limit_counts_paused_time_too()
    {
        using var budget = new HeadlessBudget(TimeSpan.FromMinutes(10), TimeSpan.FromMilliseconds(200));
        await Task.Delay(600, TestContext.Current.CancellationToken);

        Assert.True(budget.Token.IsCancellationRequested);
        Assert.Equal(BudgetStop.WallTimeout, budget.Reason);
    }

    [Fact]
    public void Budget_stop_wins_over_the_timers()
    {
        using var budget = new HeadlessBudget(TimeSpan.FromMinutes(10));
        Assert.Equal(BudgetStop.None, budget.Reason);

        budget.Stop();

        Assert.True(budget.IsOver);
        Assert.Equal(BudgetStop.Stopped, budget.Reason);
    }

    [Fact]
    public async Task Ui_answers_every_question_with_no_and_warns()
    {
        using var budget = new HeadlessBudget(TimeSpan.FromMinutes(1));
        var inner = new FakeUi();
        var ui = new HeadlessUi(inner, budget);
        CancellationToken ct = TestContext.Current.CancellationToken;

        Assert.Equal(ConfirmAnswer.No, await ui.ConfirmAsync("delete x", Risk.Destructive, ct));
        Assert.Null(await ui.AskAsync("name?", ct));
        Assert.Null(await ui.AskChoiceAsync("pick", [("a", "first"), ("b", "second")], false, ct));
        Assert.Null(await ui.AskSecretAsync("key?", ct));
        Assert.Null(await ui.ReadInputAsync(SessionMode.Auto, ct));

        Assert.Empty(inner.Confirms);
        Assert.Empty(inner.Asks);
        Assert.Equal(4, inner.Warnings.Count);
        Assert.Contains(HeadlessUi.Unanswered("approval", "delete x"), inner.Warnings);
        Assert.True(ui.CanWake);
        Assert.Equal(budget.Token, ui.GetTurnToken());
    }

    [Fact]
    public void Quiet_ui_shows_nothing_but_sends_warnings_and_errors_to_stderr()
    {
        using var budget = new HeadlessBudget(TimeSpan.FromMinutes(1));
        var errors = new StringWriter();
        var ui = new HeadlessUi(null, budget, errors);

        ui.ShowReply("answer");
        ui.ShowInfo("info");
        ui.ShowToolCall("read_file", "{}");
        ui.ShowWarning("careful");
        ui.ShowError("broken");

        Assert.Equal($"Warning: careful{Environment.NewLine}Error: broken{Environment.NewLine}", errors.ToString());
    }

    [Fact]
    public void Headless_removes_the_tools_that_need_a_person()
    {
        _ws.Session.Headless = Options("--approval", "auto");

        Assert.True(_ws.Session.ToolRemoved(new AskUserQuestion()));
        Assert.True(_ws.Session.ToolRemoved(new EnterPlanMode()));
        Assert.True(_ws.Session.ToolRemoved(new ExitPlanMode()));
        Assert.True(_ws.Session.ToolRemoved(new ScheduleWakeup()));
        Assert.True(_ws.Session.ToolRemoved(new Cron()));
        Assert.False(_ws.Session.ToolRemoved(new ReadFile()));
        Assert.False(_ws.Session.ToolRemoved(new RunShell()));
    }

    [Fact]
    public void Interactive_sessions_keep_those_tools()
    {
        Assert.False(_ws.Session.ToolRemoved(new AskUserQuestion()));
        Assert.False(_ws.Session.ToolRemoved(new ExitPlanMode()));
    }

    [Fact]
    public void Headless_system_prompt_says_nobody_can_answer_after_the_project_instructions()
    {
        File.WriteAllText(Path.Combine(_ws.Session.WorkspaceRoot!, "AGENTS.md"), "Ask before starting a big task.");
        _ws.Session.Headless = Options("--approval", "auto");

        string prompt = new SystemPrompt(_ws.Context.Settings.UserSettings, _ws.Session, new FakeUi()).Build();

        Assert.EndsWith(SystemPrompt.HeadlessNote, prompt);
        Assert.True(prompt.IndexOf("Ask before starting a big task.", StringComparison.Ordinal) < prompt.IndexOf(SystemPrompt.HeadlessNote, StringComparison.Ordinal));
    }

    [Fact]
    public void Interactive_system_prompt_has_no_headless_note()
    {
        string prompt = new SystemPrompt(_ws.Context.Settings.UserSettings, _ws.Session, new FakeUi()).Build();

        Assert.DoesNotContain(SystemPrompt.HeadlessNote, prompt);
    }

    private async Task<(bool Approved, string Message, FakeUi Ui)> Approve(HeadlessOptions options, ITool tool, object arguments, bool privateMode = false)
    {
        _ws.Session.SetSessionMode(options.Mode);
        _ws.Session.Headless = options;
        _ws.Context.Settings.UserSettings.Private = privateMode;
        var ui = new FakeUi { ConfirmAnswer = true };
        var approval = new ToolApproval(_ws.Session, ui);
        string json = JsonSerializer.Serialize(arguments);
        var args = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json)!;
        var (approved, message) = await approval.ResolveAsync(tool, args, json, _ws.Context, TestContext.Current.CancellationToken);
        return (approved, message, ui);
    }

    [Fact]
    public async Task Ask_becomes_a_refusal_the_model_can_read()
    {
        var (approved, message, ui) = await Approve(Options("--approval", "manual"), new CreateFile(), new { path = "a.txt", content = "x" });

        Assert.False(approved);
        Assert.Equal(ToolApproval.NobodyToAsk, message);
        Assert.Empty(ui.Confirms);
    }

    [Fact]
    public async Task Full_still_refuses_what_it_would_ask_about()
    {
        var (approved, message, _) = await Approve(Options("--approval", "full"), new WebFetch(), new { url = "https://example.com" }, privateMode: true);

        Assert.False(approved);
        Assert.Equal(ToolApproval.NobodyToAsk, message);
    }

    [Fact]
    public async Task Allow_all_allows_what_full_would_ask_about()
    {
        var (approved, _, ui) = await Approve(Options("--approval", "allow-all"), new WebFetch(), new { url = "https://example.com" }, privateMode: true);

        Assert.True(approved);
        Assert.Empty(ui.Confirms);
    }

    [Fact]
    public async Task Plan_mode_still_blocks_writes()
    {
        var (approved, message, _) = await Approve(Options("--approval", "plan"), new CreateFile(), new { path = "a.txt", content = "x" });

        Assert.False(approved);
        Assert.StartsWith("blocked:", message);
    }

    private (AgenticLoop Loop, FakeUi Inner, HeadlessUi Ui) Loop(HeadlessOptions options, HeadlessBudget budget, List<ITool>? tools = null)
    {
        var settings = new HarnessSettings
        {
            UserSettings = new UserSettings
            {
                UserModels = [new ModelConfig { Id = "fake", Endpoint = _server.Endpoint, ContextSize = 40960 }],
                SystemPrompt = "You are a test.",
                RequestTimeout = 30,
                SubAgents = options.SubAgents
            },
            AppState = new AppState { ActiveModel = "fake" }
        };
        _ws.Session.SetSessionMode(options.Mode);
        _ws.Session.Headless = options;
        var inner = new FakeUi();
        var ui = new HeadlessUi(inner, budget);
        tools ??= [new ReadFile(), new CreateFile(), new AskUserQuestion(), new ExitPlanMode(), new Cron()];
        var loop = new AgenticLoop(settings, _ws.Session, tools, ui, new Logger.Logger(), new CommandHandler(settings, _ws.Session));
        return (loop, inner, ui);
    }

    [Fact]
    public async Task Run_sends_the_prompt_and_returns_the_final_answer()
    {
        _server.Reply("All done.");
        using var budget = new HeadlessBudget(TimeSpan.FromMinutes(1));
        var (loop, inner, _) = Loop(Options("--approval", "auto"), budget);

        HeadlessTurns turns = await loop.RunHeadlessAsync("do it", budget);

        Assert.True(turns.Done);
        Assert.False(turns.StepLimitHit);
        Assert.Equal("All done.", turns.Answer);
        Assert.Equal(["All done."], inner.Replies);
        Assert.Equal("do it", (string?)_server.MessagesOf(0)[^1]!["content"]);
        Assert.Equal(1, turns.Turns.Sum(t => t.Steps));
    }

    [Fact]
    public async Task Run_does_not_send_the_tools_that_need_a_person()
    {
        _server.Reply("ok");
        using var budget = new HeadlessBudget(TimeSpan.FromMinutes(1));
        var (loop, _, _) = Loop(Options("--approval", "auto"), budget);

        await loop.RunHeadlessAsync("do it", budget);

        string[] names = [.. _server.Requests[0]["tools"]!.AsArray().Select(t => (string)t!["function"]!["name"]!)];
        Assert.Contains("read_file", names);
        Assert.Contains("create_file", names);
        Assert.DoesNotContain("ask_user_question", names);
        Assert.DoesNotContain("exit_plan_mode", names);
        Assert.DoesNotContain("cron", names);
    }

    [Fact]
    public async Task Run_refuses_a_change_that_needs_approval_and_tells_the_model()
    {
        _server.CallTool("create_file", new { path = "a.txt", content = "x" }).Reply("I could not write it.");
        using var budget = new HeadlessBudget(TimeSpan.FromMinutes(1));
        var (loop, inner, _) = Loop(Options("--approval", "manual"), budget);

        HeadlessTurns turns = await loop.RunHeadlessAsync("write a.txt", budget);

        Assert.True(turns.Done);
        var toolMessage = _server.MessagesOf(1)[^1]!;
        Assert.Equal("tool", (string?)toolMessage["role"]);
        Assert.Contains(ToolApproval.NobodyToAsk, (string)toolMessage["content"]!);
        Assert.False(File.Exists(_ws.PathOf("a.txt")));
        Assert.Empty(inner.Confirms);
    }

    [Fact]
    public async Task Run_stops_at_the_step_limit_with_a_final_answer()
    {
        _ws.Write("a.txt", "x");
        _server.CallTool("read_file", new { path = "a.txt" }).CallTool("read_file", new { path = "a.txt", start_line = 1 }).Reply("final");
        using var budget = new HeadlessBudget(TimeSpan.FromMinutes(1));
        var (loop, _, _) = Loop(Options("--approval", "auto", "--max-steps", "2"), budget);

        HeadlessTurns turns = await loop.RunHeadlessAsync("read", budget);

        Assert.True(turns.StepLimitHit);
        Assert.Equal("final", turns.Answer);
        Assert.Equal(3, _server.Requests.Count);
        Assert.Equal("none", (string?)_server.Requests[^1]["tool_choice"]);
        Assert.Equal("step_limit", HeadlessRun.Status(budget.Reason, turns));
    }

    private static string CutOffReply(string content)
    {
        return $$$"""{"choices":[{"index":0,"finish_reason":"length","message":{"role":"assistant","content":"{{{content}}}"}}]}""";
    }

    [Fact]
    public async Task Run_asks_the_model_to_continue_after_a_cut_off_answer()
    {
        _server.ReplyRaw(CutOffReply("")).Reply("All done.");
        using var budget = new HeadlessBudget(TimeSpan.FromMinutes(1));
        var (loop, _, _) = Loop(Options("--approval", "auto"), budget);

        HeadlessTurns turns = await loop.RunHeadlessAsync("do it", budget);

        Assert.True(turns.Done);
        Assert.False(turns.CutOff);
        Assert.Equal("All done.", turns.Answer);
        Assert.Equal(2, _server.Requests.Count);
        Assert.Equal(AgenticLoop.HeadlessCutOffNote, (string?)_server.MessagesOf(1)[^1]!["content"]);
        Assert.Equal("done", HeadlessRun.Status(budget.Reason, turns));
    }

    [Fact]
    public async Task Run_ends_as_cut_off_when_every_answer_is_cut_off()
    {
        for (int i = 0; i <= AgenticLoop.MaxCutOffContinues; i++)
        {
            _server.ReplyRaw(CutOffReply("half"));
        }
        _server.Reply("never sent");
        using var budget = new HeadlessBudget(TimeSpan.FromMinutes(1));
        var (loop, _, _) = Loop(Options("--approval", "auto"), budget);

        HeadlessTurns turns = await loop.RunHeadlessAsync("do it", budget);

        Assert.False(turns.Done);
        Assert.True(turns.CutOff);
        Assert.Equal(AgenticLoop.MaxCutOffContinues + 1, _server.Requests.Count);
        string status = HeadlessRun.Status(budget.Reason, turns);
        Assert.Equal("cut_off", status);
        Assert.Equal(HeadlessRun.ExitLimit, HeadlessRun.ExitCode(status));
    }

    [Fact]
    public async Task Run_that_ends_cut_off_keeps_the_last_partial_answer()
    {
        for (int i = 0; i <= AgenticLoop.MaxCutOffContinues; i++)
        {
            _server.ReplyRaw(CutOffReply("half"));
        }
        using var budget = new HeadlessBudget(TimeSpan.FromMinutes(1));
        var (loop, _, _) = Loop(Options("--approval", "auto"), budget);

        HeadlessTurns turns = await loop.RunHeadlessAsync("do it", budget);

        Assert.True(turns.CutOff);
        Assert.Equal("half", turns.Answer);
    }

    [Theory]
    [InlineData("/clear the build cache and rebuild")]
    [InlineData("/app/main.py crashes on start, fix it")]
    [InlineData("!important: fix the failing test")]
    public async Task Run_sends_a_prompt_that_starts_with_a_slash_or_bang_to_the_model(string prompt)
    {
        _server.Reply("All done.");
        using var budget = new HeadlessBudget(TimeSpan.FromMinutes(1));
        var (loop, _, _) = Loop(Options("--approval", "auto"), budget);

        HeadlessTurns turns = await loop.RunHeadlessAsync(prompt, budget);

        Assert.Equal(prompt, (string?)Assert.Single(_server.Requests)["messages"]!.AsArray()[^1]!["content"]);
        Assert.Equal("All done.", turns.Answer);
    }

    [Fact]
    public async Task Run_still_loads_a_skill_named_as_a_slash_command()
    {
        _server.Reply("All done.");
        using var budget = new HeadlessBudget(TimeSpan.FromMinutes(1));
        var (loop, _, _) = Loop(Options("--approval", "auto"), budget);

        HeadlessTurns turns = await loop.RunHeadlessAsync("/handoff", budget);

        Assert.StartsWith("Follow the skill handoff", (string?)Assert.Single(_server.Requests)["messages"]!.AsArray()[^1]!["content"]);
        Assert.Equal("All done.", turns.Answer);
    }

    [Fact]
    public async Task Cut_off_count_starts_again_after_a_tool_call()
    {
        _ws.Write("a.txt", "x");
        for (int i = 0; i < AgenticLoop.MaxCutOffContinues; i++)
        {
            _server.ReplyRaw(CutOffReply(""));
        }
        _server.CallTool("read_file", new { path = "a.txt" });
        for (int i = 0; i < AgenticLoop.MaxCutOffContinues; i++)
        {
            _server.ReplyRaw(CutOffReply(""));
        }
        _server.Reply("All done.");
        using var budget = new HeadlessBudget(TimeSpan.FromMinutes(1));
        var (loop, _, _) = Loop(Options("--approval", "auto"), budget);

        HeadlessTurns turns = await loop.RunHeadlessAsync("do it", budget);

        Assert.True(turns.Done);
        Assert.Equal("All done.", turns.Answer);
    }

    [Fact]
    public async Task Run_stops_at_the_time_limit()
    {
        _server.Reply("too late", TimeSpan.FromSeconds(5));
        using var budget = new HeadlessBudget(TimeSpan.FromMilliseconds(300));
        var (loop, _, _) = Loop(Options("--approval", "auto"), budget);

        HeadlessTurns turns = await loop.RunHeadlessAsync("slow", budget);

        Assert.False(turns.Done);
        Assert.Equal(BudgetStop.Timeout, budget.Reason);
        Assert.Equal("timeout", HeadlessRun.Status(budget.Reason, turns));
    }

    [Fact]
    public async Task Run_waits_for_sub_agents_and_hands_their_result_to_the_model()
    {
        _ws.Write("a.txt", "x");
        _server.Sub(s => s.Reply("X is in a.txt.", TimeSpan.FromMilliseconds(300)));
        _server.CallTool("spawn_agent", new { description = "find it", prompt = "Find X." }).Reply("started it").Reply("X is in a.txt, says the sub-agent.");
        using var budget = new HeadlessBudget(TimeSpan.FromMinutes(1));
        var (loop, _, _) = Loop(Options("--approval", "auto", "--sub-agents"), budget, [new ReadFile(), new SpawnAgent()]);

        HeadlessTurns turns = await loop.RunHeadlessAsync("where is X", budget);

        Assert.True(turns.Done);
        Assert.Equal("X is in a.txt, says the sub-agent.", turns.Answer);
        Assert.Contains(_server.MainRequests[^1]["messages"]!.AsArray(), m => ((string?)m!["content"] ?? "").Contains("X is in a.txt."));
        Assert.Equal(2, turns.Turns.Count);
    }

    [Fact]
    public async Task Sub_agents_stay_off_unless_asked()
    {
        _server.CallTool("spawn_agent", new { description = "find it", prompt = "Find X." }).Reply("did it myself");
        using var budget = new HeadlessBudget(TimeSpan.FromMinutes(1));
        var (loop, _, _) = Loop(Options("--approval", "auto"), budget, [new ReadFile(), new SpawnAgent()]);

        await loop.RunHeadlessAsync("where is X", budget);

        string[] names = [.. _server.Requests[0]["tools"]!.AsArray().Select(t => (string)t!["function"]!["name"]!)];
        Assert.DoesNotContain("spawn_agent", names);
        Assert.Empty(_server.SubRequests);
    }

    [Theory]
    [InlineData(BudgetStop.None, true, false, "done", 0)]
    [InlineData(BudgetStop.None, false, false, "error", 1)]
    [InlineData(BudgetStop.None, true, true, "step_limit", 2)]
    [InlineData(BudgetStop.Timeout, false, false, "timeout", 2)]
    [InlineData(BudgetStop.WallTimeout, true, false, "wall_timeout", 2)]
    [InlineData(BudgetStop.Stopped, true, false, "stopped", 1)]
    public void Status_and_exit_code(BudgetStop stop, bool done, bool stepLimit, string status, int exitCode)
    {
        var turns = new HeadlessTurns("a", done, stepLimit, []);

        Assert.Equal(status, HeadlessRun.Status(stop, turns));
        Assert.Equal(exitCode, HeadlessRun.ExitCode(status));
    }

    [Fact]
    public async Task Run_writes_json_and_prints_only_the_answer_when_quiet()
    {
        _server.Reply("The answer.");
        string jsonPath = Path.Combine(_ws.Root, "out", "result.json");
        var options = Options("--approval", "auto", "--quiet", "--json", jsonPath);
        using var budget = new HeadlessBudget(TimeSpan.FromMinutes(1));
        var (loop, _, ui) = Loop(options, budget);
        var stdout = new StringWriter();

        int exitCode = await HeadlessRun.RunAsync(loop, options, budget, _ws.Session, "fake", ui, new Logger.Logger(), stdout);

        Assert.Equal(0, exitCode);
        Assert.Equal($"The answer.{Environment.NewLine}", stdout.ToString());
        using var json = JsonDocument.Parse(File.ReadAllText(jsonPath));
        JsonElement root = json.RootElement;
        Assert.Equal("done", root.GetProperty("status").GetString());
        Assert.Equal(0, root.GetProperty("exit_code").GetInt32());
        Assert.Equal("The answer.", root.GetProperty("answer").GetString());
        Assert.Equal("fake", root.GetProperty("model").GetString());
        Assert.Equal(_ws.Session.SessionId, root.GetProperty("session_id").GetString());
        Assert.Equal(1, root.GetProperty("steps").GetInt32());
        Assert.Equal(0, root.GetProperty("tool_calls").GetInt32());
        Assert.True(root.TryGetProperty("tokens", out _));
        Assert.True(root.TryGetProperty("active_seconds", out _));
    }

    [Fact]
    public void Json_keeps_backticks_and_non_ascii_text_readable()
    {
        using var budget = new HeadlessBudget(TimeSpan.FromMinutes(1));
        var turns = new HeadlessTurns("Changed `ApplyDiscount` → preț <b> & \"quoted\"", true, false, []);

        string json = HeadlessRun.Json("done", 0, turns, budget, _ws.Session, "fake");

        Assert.Contains("Changed `ApplyDiscount` → preț <b> & \\\"quoted\\\"", json);
        using var doc = JsonDocument.Parse(json);
        Assert.Equal(turns.Answer, doc.RootElement.GetProperty("answer").GetString());
    }

    [Fact]
    public async Task Allow_all_warns_at_the_start()
    {
        _server.Reply("ok");
        var options = Options("--approval", "allow-all");
        using var budget = new HeadlessBudget(TimeSpan.FromMinutes(1));
        var (loop, inner, ui) = Loop(options, budget);

        await HeadlessRun.RunAsync(loop, options, budget, _ws.Session, "fake", ui, new Logger.Logger(), new StringWriter());

        Assert.Contains(Warning.HeadlessAllowAll.Message, inner.Warnings);
    }
}
