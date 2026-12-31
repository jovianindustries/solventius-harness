using System.Text.Json;

using SolventiusHarness.Backend;
using SolventiusHarness.Core;
using SolventiusHarness.Tools;
using SolventiusHarness.UI;

namespace SolventiusHarness.Tests;

public class AgenticLoopTests : IDisposable
{
    private readonly TestWorkspace _ws = new();
    private readonly FakeModelServer _server = new();

    public void Dispose()
    {
        _other?.Dispose();
        _server.Dispose();
        _ws.Dispose();
    }

    private async Task<FakeUi> Run(FakeUi ui, int? maxTokens = null, SessionMode mode = SessionMode.Manual, bool twoModels = false, bool showToolResponse = true, bool showReasoning = false, bool withWebFetch = false, string classifierModel = "", bool batchToolCalls = true, bool? parallelToolCalls = null, bool withMemory = false, bool memory = true, bool privateMode = false, bool stream = true)
    {
        var settings = new HarnessSettings
        {
            UserSettings = new UserSettings
            {
                UserModels = twoModels
                    ? [new ModelConfig { Id = "fake", Endpoint = _server.Endpoint }, new ModelConfig { Id = "big", Endpoint = _server.Endpoint }]
                    : [new ModelConfig { Id = "fake", Endpoint = _server.Endpoint, ContextSize = 40960, MaxTokens = maxTokens, ParallelToolCalls = parallelToolCalls }],
                SystemPrompt = "You are a test.",
                ShowToolResponse = showToolResponse,
                ShowReasoning = showReasoning,
                RequestTimeout = 30,
                ClassifierModel = classifierModel,
                BatchToolCalls = batchToolCalls,
                Memory = memory,
                Private = privateMode,
                Stream = stream
            },
            AppState = new AppState
            {
                ActiveModel = "fake"
            }
        };
        _ws.Session.SetSessionMode(mode);
        List<ITool> tools = [new ReadFile(), new ListDirectory(), new Grep(), new EditFile(), new CreateFile(), new DeleteFileOrFolder(), new RunShell()];
        if (withWebFetch)
        {
            tools.Add(new WebFetch());
        }
        if (withMemory)
        {
            tools.Add(new Memory());
        }
        var handler = new CommandHandler(settings, _ws.Session) { BuiltInToolNames = () => [.. tools.Select(t => t.Name)] };
        var loop = new AgenticLoop(settings, _ws.Session, tools, ui, new Logger.Logger(), handler);

        var error = await loop.ExecuteLoop(TestContext.Current.CancellationToken);

        Assert.Equal("", error);
        return ui;
    }

    private string ToolResultSentToModel(int request)
    {
        var last = _server.MessagesOf(request)[^1]!;
        Assert.Equal("tool", (string?)last["role"]);
        return (string)last["content"]!;
    }

    [Fact]
    public async Task Sends_system_prompt_user_message_tools_and_model()
    {
        _server.Reply("Hello!");

        var ui = await Run(new FakeUi("hi"));

        Assert.Equal(["Hello!"], ui.Replies);
        var request = _server.Requests.Single();
        Assert.Equal("fake", (string?)request["model"]);
        Assert.Null(request["max_tokens"]);
        Assert.Equal(7, request["tools"]!.AsArray().Count);
        var messages = _server.MessagesOf(0);
        Assert.Equal("system", (string?)messages[0]!["role"]);
        Assert.Contains("You are a test.", (string?)messages[0]!["content"]);
        Assert.Equal("user", (string?)messages[1]!["role"]);
        Assert.Equal("hi", (string?)messages[1]!["content"]);
    }

    private string SystemPromptSent()
    {
        return (string)_server.MessagesOf(0)[0]!["content"]!;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task System_prompt_asks_for_batched_reads_only_when_batch_tool_calls_is_on(bool on)
    {
        _server.Reply("ok");

        await Run(new FakeUi("hi"), batchToolCalls: on);

        Assert.Equal(on, SystemPromptSent().Contains("request them all in the same reply"));
    }

    [Fact]
    public async Task System_prompt_tells_the_model_os_shell_and_workspace()
    {
        _server.Reply("ok");

        await Run(new FakeUi("hi"));

        var prompt = SystemPromptSent();
        Assert.StartsWith("You are a test.", prompt);
        Assert.Contains(Shell.OperatingSystemName, prompt);
        Assert.Contains(Shell.Name, prompt);
        Assert.Contains(_ws.Session.WorkspaceRoot!, prompt);
    }

    [Theory]
    [InlineData(SessionMode.Manual, "approval")]
    [InlineData(SessionMode.Plan, "read-only")]
    [InlineData(SessionMode.Edit, "deleting files")]
    [InlineData(SessionMode.Auto, "inside the workspace")]
    [InlineData(SessionMode.Full, "outside the workspace")]
    public async Task System_prompt_tells_the_model_the_session_mode(SessionMode mode, string text)
    {
        _server.Reply("ok");

        await Run(new FakeUi("hi"), mode: mode);

        var prompt = SystemPromptSent();
        Assert.Contains($"- Session mode: {mode}: ", prompt);
        Assert.Contains(text, prompt);
    }

    [Fact]
    public async Task System_prompt_has_file_tool_guidance()
    {
        _server.Reply("ok");

        await Run(new FakeUi("hi"));

        var prompt = SystemPromptSent();
        Assert.Contains("Read a file before you edit it.", prompt);
        Assert.Contains("edit_file", prompt);
        Assert.Contains("grep searches inside files", prompt);
    }

    [Fact]
    public async Task Mode_change_adds_a_harness_note_to_the_next_user_message()
    {
        _server.Reply("one").Reply("two").Reply("three");

        await Run(new FakeUi("first", "/session-mode Auto", "/session-mode Manual", "/session-mode Auto", "second", "third"));

        var second = _server.MessagesOf(1);
        Assert.Equal("system", (string?)second[0]!["role"]);
        var user = (string)second[^1]!["content"]!;
        Assert.Equal("user", (string?)second[^1]!["role"]);
        Assert.StartsWith("[harness] Session mode changed to Auto: ", user);
        Assert.EndsWith("second", user);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(user, @"\[harness\]"));
        Assert.Equal("third", (string?)_server.MessagesOf(2)[^1]!["content"]);
        Assert.Single(_server.MessagesOf(2), m => (string?)m!["role"] == "system");
    }

    [Fact]
    public async Task Reset_puts_the_new_mode_in_the_system_prompt_without_a_note()
    {
        _server.Reply("one").Reply("two");

        await Run(new FakeUi("first", "/session-mode Plan", "/clear", "second"));

        var messages = _server.MessagesOf(1);
        Assert.Contains("- Session mode: Plan: ", (string)messages[0]!["content"]!);
        Assert.Equal("second", (string?)messages[^1]!["content"]);
    }

    [Fact]
    public async Task System_prompt_includes_agents_md_from_the_workspace()
    {
        _ws.Write("AGENTS.md", "Run tests with: dotnet test --project tests/X");
        _server.Reply("ok");

        await Run(new FakeUi("hi"));

        Assert.Contains("Run tests with: dotnet test --project tests/X", SystemPromptSent());
    }

    [Fact]
    public async Task Bang_command_runs_without_asking_and_its_output_goes_with_the_next_message()
    {
        _server.Reply("ok");

        var ui = await Run(new FakeUi("!echo SHELL-MARKER", "what did it print?"));

        Assert.Empty(ui.Confirms);
        Assert.Contains(ui.ToolResults, r => r.Name == "run_shell" && r.Result.Contains("SHELL-MARKER"));
        var user = (string)_server.MessagesOf(0)[^1]!["content"]!;
        Assert.StartsWith("[harness] The user ran this command themselves: echo SHELL-MARKER\n", user);
        Assert.Contains("SHELL-MARKER", user);
        Assert.EndsWith("\n\nwhat did it print?", user);
    }

    [Fact]
    public async Task Bang_command_output_is_shown_in_full()
    {
        _server.Reply("ok");

        var ui = await Run(new FakeUi("!echo SHELL-MARKER", "next"), showToolResponse: false);

        Assert.Equal(ResultView.Full, ui.ToolResultViews[ui.ToolResults.FindIndex(r => r.Name == "run_shell")]);
    }

    [Fact]
    public async Task Bang_command_in_restricted_mode_asks_first_and_declined_does_not_run()
    {
        _server.Reply("ok");

        var ui = await Run(new FakeUi("!echo SHELL-MARKER", "next") { ConfirmAnswer = false }, mode: SessionMode.Restricted);

        Assert.Contains(ui.Confirms, c => c.StartsWith("Restricted mode: the output of this command goes to the model.", StringComparison.Ordinal));
        Assert.DoesNotContain(ui.ToolResults, r => r.Name == "run_shell");
        Assert.DoesNotContain("SHELL-MARKER", (string)_server.MessagesOf(0)[^1]!["content"]!);
    }

    [Fact]
    public async Task Bang_command_in_restricted_mode_runs_after_a_yes()
    {
        _server.Reply("ok");

        var ui = await Run(new FakeUi("!echo SHELL-MARKER", "next") { ConfirmAnswer = true }, mode: SessionMode.Restricted);

        Assert.Single(ui.Confirms);
        Assert.Contains(ui.ToolResults, r => r.Name == "run_shell" && r.Result.Contains("SHELL-MARKER"));
    }

    [Fact]
    public async Task Bang_command_output_is_sent_only_once()
    {
        _server.Reply("ok");
        _server.Reply("ok");

        await Run(new FakeUi("!echo SHELL-MARKER", "first", "second"));

        Assert.DoesNotContain("SHELL-MARKER", (string)_server.MessagesOf(1)[^1]!["content"]!);
    }

    [Fact]
    public async Task Bang_command_is_refused_in_plan_mode()
    {
        _ws.Write("keep.txt", "x");

        var ui = await Run(new FakeUi(OperatingSystem.IsWindows() ? "!Remove-Item keep.txt" : "!rm keep.txt"), mode: SessionMode.Plan);

        Assert.Contains(ui.Warnings, w => w.Contains("Plan mode is read-only") && w.Contains("/session-mode"));
        Assert.Empty(ui.ToolResults);
        Assert.True(File.Exists(_ws.PathOf("keep.txt")));
        Assert.Empty(_server.Requests);
    }

    [Fact]
    public async Task File_mention_sends_the_file_with_the_message()
    {
        _ws.Write("notes.txt", "MENTION-MARKER");
        _server.Reply("ok");

        await Run(new FakeUi("explain @notes.txt"));

        var user = (string)_server.MessagesOf(0)[^1]!["content"]!;
        Assert.StartsWith("explain notes.txt\n\nnotes.txt:\n", user);
        Assert.Contains("MENTION-MARKER", user);
    }

    [Fact]
    public async Task Bare_bang_explains_itself_and_runs_nothing()
    {
        var ui = await Run(new FakeUi("!"));

        Assert.Contains(ui.Infos, i => i.StartsWith("!<command> runs the command"));
        Assert.Empty(ui.ToolResults);
    }

    [Fact]
    public async Task System_prompt_without_agents_md_does_not_mention_it()
    {
        _server.Reply("ok");

        await Run(new FakeUi("hi"));

        Assert.DoesNotContain("Project instructions from", SystemPromptSent());
        Assert.DoesNotContain(_ws.PathOf("AGENTS.md"), SystemPromptSent());
    }

    [Fact]
    public async Task Handoff_in_the_workspace_is_loaded_at_start_and_the_note_says_it_can_be_deleted()
    {
        _ws.Write("HANDOFF.md", "Next step: fix the parser HANDOFF-MARKER");
        _server.Reply("ok");
        var ui = new FakeUi("hi");

        await Run(ui);

        var prompt = SystemPromptSent();
        Assert.Contains("HANDOFF-MARKER", prompt);
        Assert.DoesNotContain("keep or delete", prompt);
        Assert.Single(ui.Infos, i => i == $"Handoff found and added to the context. It is now safe to delete {_ws.PathOf("HANDOFF.md")}.");
    }

    [Fact]
    public async Task Without_a_handoff_there_is_no_note_and_no_handoff_in_the_prompt()
    {
        _server.Reply("ok");
        var ui = new FakeUi("hi");

        await Run(ui);

        Assert.DoesNotContain("HANDOFF.md", SystemPromptSent());
        Assert.DoesNotContain(ui.Infos, i => i.Contains("Handoff"));
    }

    [Fact]
    public async Task Long_handoff_is_cut_and_points_to_the_file()
    {
        _ws.Write("HANDOFF.md", new string('h', 30000) + "HANDOFF-END");
        _server.Reply("ok");

        await Run(new FakeUi("hi"));

        var prompt = SystemPromptSent();
        Assert.DoesNotContain("HANDOFF-END", prompt);
        Assert.Contains($"read_file {_ws.PathOf("HANDOFF.md")}", prompt);
    }

    [Fact]
    public async Task Long_agents_md_is_cut_and_points_to_the_file()
    {
        _ws.Write("AGENTS.md", new string('x', 30000) + "END-MARKER");
        _server.Reply("ok");

        await Run(new FakeUi("hi"));

        var prompt = SystemPromptSent();
        Assert.DoesNotContain("END-MARKER", prompt);
        Assert.Contains($"read_file {_ws.PathOf("AGENTS.md")}", prompt);
    }

    [Fact]
    public async Task Global_agents_md_comes_before_the_project_one()
    {
        _ws.WriteGlobalAgentsMd("GLOBAL-RULE");
        _ws.Write("AGENTS.md", "PROJECT-RULE");
        _server.Reply("ok");

        var ui = await Run(new FakeUi("hi"));

        var prompt = SystemPromptSent();
        Assert.True(prompt.IndexOf("GLOBAL-RULE", StringComparison.Ordinal) < prompt.IndexOf("PROJECT-RULE", StringComparison.Ordinal));
        Assert.Contains("do not conflict with Project Instructions", prompt);
        Assert.Empty(ui.Warnings);
    }

    [Fact]
    public async Task Global_agents_md_is_used_without_a_project_one()
    {
        _ws.WriteGlobalAgentsMd("GLOBAL-RULE");
        _server.Reply("ok");

        await Run(new FakeUi("hi"));

        Assert.Contains("GLOBAL-RULE", SystemPromptSent());
    }

    [Fact]
    public async Task Too_long_together_keeps_the_global_file_whole_and_cuts_the_project_one()
    {
        _ws.WriteGlobalAgentsMd(new string('g', 10000) + "GLOBAL-END");
        _ws.Write("AGENTS.md", new string('p', 10000) + "PROJECT-END");
        _server.Reply("ok");

        var ui = await Run(new FakeUi("hi"));

        var prompt = SystemPromptSent();
        Assert.Contains("GLOBAL-END", prompt);
        Assert.DoesNotContain("PROJECT-END", prompt);
        Assert.Contains($"read_file {_ws.PathOf("AGENTS.md")}", prompt);
        Assert.Single(ui.Warnings);
    }

    [Fact]
    public async Task Too_big_global_file_is_left_out_with_a_warning()
    {
        var globalPath = _ws.WriteGlobalAgentsMd(new string('g', 40000) + "GLOBAL-END");
        _ws.Write("AGENTS.md", "PROJECT-RULE");
        _server.Reply("ok");

        var ui = await Run(new FakeUi("hi"));

        var prompt = SystemPromptSent();
        Assert.DoesNotContain("GLOBAL-END", prompt);
        Assert.Contains("PROJECT-RULE", prompt);
        Assert.Contains(globalPath, Assert.Single(ui.Warnings));
    }

    [Fact]
    public async Task Too_big_global_file_and_a_long_project_file_do_not_crash()
    {
        _ws.WriteGlobalAgentsMd(new string('g', 40000));
        _ws.Write("AGENTS.md", new string('p', 40000) + "PROJECT-END");
        _server.Reply("ok");

        await Run(new FakeUi("hi"));

        Assert.DoesNotContain("PROJECT-END", SystemPromptSent());
    }

    [Fact]
    public async Task Agents_md_in_the_solv_folder_loads_before_the_root_one_and_the_root_one_wins()
    {
        _ws.WriteGlobalAgentsMd("GLOBAL-RULE");
        _ws.Write(".solv/AGENTS.md", "SOLV-RULE");
        _ws.Write("AGENTS.md", "PROJECT-RULE");
        _server.Reply("ok");

        var ui = await Run(new FakeUi("hi"));

        var prompt = SystemPromptSent();
        int global = prompt.IndexOf("GLOBAL-RULE", StringComparison.Ordinal);
        int solv = prompt.IndexOf("SOLV-RULE", StringComparison.Ordinal);
        int project = prompt.IndexOf("PROJECT-RULE", StringComparison.Ordinal);
        Assert.True(global >= 0 && global < solv && solv < project);
        Assert.Contains($"Project instructions from {_ws.PathOf("AGENTS.md")} override them where they conflict.", prompt);
        Assert.Empty(ui.Warnings);
    }

    [Fact]
    public async Task Agents_md_in_the_solv_folder_is_used_without_a_root_one()
    {
        _ws.Write(".solv/AGENTS.md", "SOLV-RULE");
        _server.Reply("ok");

        await Run(new FakeUi("hi"));

        var prompt = SystemPromptSent();
        Assert.Contains($"Project instructions from {_ws.PathOf(Path.Combine(".solv", "AGENTS.md"))}, follow them.\nSOLV-RULE", prompt);
        Assert.DoesNotContain("override them", prompt);
    }

    [Fact]
    public async Task Too_long_together_cuts_the_solv_agents_md_and_keeps_the_root_one_whole()
    {
        _ws.Write("AGENTS.md", new string('p', 10000) + "PROJECT-END");
        _ws.Write(".solv/AGENTS.md", new string('s', 15000) + "SOLV-END");
        _server.Reply("ok");

        var ui = await Run(new FakeUi("hi"));

        var prompt = SystemPromptSent();
        Assert.Contains("PROJECT-END", prompt);
        Assert.DoesNotContain("SOLV-END", prompt);
        Assert.Contains($"read_file {_ws.PathOf(Path.Combine(".solv", "AGENTS.md"))}", prompt);
        Assert.Single(ui.Warnings);
    }

    [Fact]
    public async Task Solv_agents_md_is_left_out_when_the_other_files_use_the_whole_limit()
    {
        _ws.Write("AGENTS.md", new string('p', 30000) + "PROJECT-END");
        _ws.Write(".solv/AGENTS.md", "SOLV-RULE");
        _server.Reply("ok");

        var ui = await Run(new FakeUi("hi"));

        var prompt = SystemPromptSent();
        Assert.DoesNotContain("SOLV-RULE", prompt);
        Assert.Contains($"More project instructions are in {_ws.PathOf(Path.Combine(".solv", "AGENTS.md"))}, left out for size.", prompt);
        Assert.Contains(ui.Warnings, w => w.Contains("skipped"));
    }

    [Fact]
    public async Task Workspace_in_the_program_folder_loads_the_global_agents_md_once()
    {
        _ws.WriteGlobalAgentsMd("GLOBAL-RULE");
        _ws.Session.WorkspaceRoot = _ws.AppFolder;
        _server.Reply("ok");

        await Run(new FakeUi("hi"));

        var prompt = SystemPromptSent();
        Assert.Equal(prompt.IndexOf("GLOBAL-RULE", StringComparison.Ordinal), prompt.LastIndexOf("GLOBAL-RULE", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Handoff_in_the_solv_folder_is_loaded_and_wins_over_an_old_root_one()
    {
        _ws.Write(".solv/HANDOFF.md", "SOLV-HANDOFF");
        _ws.Write("HANDOFF.md", "OLD-HANDOFF");
        _server.Reply("ok");
        var ui = new FakeUi("hi");

        await Run(ui);

        var prompt = SystemPromptSent();
        Assert.Contains("SOLV-HANDOFF", prompt);
        Assert.DoesNotContain("OLD-HANDOFF", prompt);
        Assert.Single(ui.Infos, i => i == $"Handoff found and added to the context. It is now safe to delete {_ws.PathOf(Path.Combine(".solv", "HANDOFF.md"))}.");
    }

    [Fact]
    public async Task Size_warning_shows_again_after_clear()
    {
        _ws.WriteGlobalAgentsMd(new string('g', 40000));

        var ui = await Run(new FakeUi("/clear"));

        Assert.Equal(2, ui.Warnings.Count);
    }

    [Fact]
    public async Task Workspace_changed_after_construction_is_the_one_in_the_prompt()
    {
        var other = Path.Combine(_ws.Root, "other");
        Directory.CreateDirectory(other);
        File.WriteAllText(Path.Combine(other, "AGENTS.md"), "from the other workspace");
        _server.Reply("ok");
        var settings = new HarnessSettings { UserSettings = new UserSettings { UserModels = [new ModelConfig { Id = "fake", Endpoint = _server.Endpoint }] }, AppState = new AppState { ActiveModel = "fake" } };
        var loop = new AgenticLoop(settings, _ws.Session, [new ReadFile()], new FakeUi("hi"), new Logger.Logger(), new CommandHandler(settings, _ws.Session));

        _ws.Session.WorkspaceRoot = other;
        await loop.ExecuteLoop(TestContext.Current.CancellationToken);

        Assert.Contains("from the other workspace", SystemPromptSent());
    }

    private async Task<FakeUi> RunWith(HarnessSettings settings, FakeUi ui)
    {
        var loop = new AgenticLoop(settings, _ws.Session, [new ReadFile()], ui, new Logger.Logger(), new CommandHandler(settings, _ws.Session));
        var error = await loop.ExecuteLoop(TestContext.Current.CancellationToken);
        Assert.Equal("", error);
        return ui;
    }

    private const string ReadCallWithUsage = """{"choices":[{"message":{"role":"assistant","content":"","tool_calls":[{"id":"c1","type":"function","function":{"name":"read_file","arguments":"{\"path\":\"a.txt\"}"}}]}}],"usage":{"prompt_tokens":USED,"completion_tokens":0}}""";

    [Theory]
    [InlineData(true, 1000, "[harness] context: 1,000 / 10,000 tokens (10 %).")]
    [InlineData(true, 8000, "(80 %). Context is getting full")]
    [InlineData(false, 8000, null)]
    public async Task Context_use_note_follows_the_tool_results_only_when_on(bool on, int used, string? expected)
    {
        _ws.Write("a.txt", "hello");
        _server.ReplyRaw(ReadCallWithUsage.Replace("USED", used.ToString())).Reply("done");
        var settings = new HarnessSettings { UserSettings = new UserSettings { UserModels = [new ModelConfig { Id = "fake", Endpoint = _server.Endpoint, ContextSize = 10000 }], ContextUseNote = on }, AppState = new AppState { ActiveModel = "fake" } };

        await RunWith(settings, new FakeUi("read it"));

        var toolResult = (string)_server.MessagesOf(1)[^1]!["content"]!;
        if (expected is null)
        {
            Assert.DoesNotContain("[harness] context:", toolResult);
        }
        else
        {
            Assert.Contains(expected, toolResult.Replace("\u00a0", " "));
        }
    }

    [Fact]
    public async Task Clear_clears_the_screen_and_shows_the_session_info_again_but_reset_does_not()
    {
        var settings = new HarnessSettings { UserSettings = new UserSettings { UserModels = [new ModelConfig { Id = "fake", Endpoint = _server.Endpoint }] }, AppState = new AppState { ActiveModel = "fake" } };

        var resetUi = await RunWith(settings, new FakeUi("/reset"));
        Assert.Equal(0, resetUi.ScreenClearedCount);
        Assert.Equal(1, resetUi.WelcomeCount);

        var clearUi = await RunWith(settings, new FakeUi("/clear"));
        Assert.Equal(1, clearUi.ScreenClearedCount);
        Assert.Equal(2, clearUi.WelcomeCount);
        Assert.Equal("fake", clearUi.Welcome?.Model);
        Assert.Equal(_ws.Session.WorkspaceRoot, clearUi.Welcome?.Workspace);
    }

    [Fact]
    public async Task No_models_starts_and_reports_instead_of_exiting()
    {
        var ui = await RunWith(new HarnessSettings { UserSettings = new UserSettings() }, new FakeUi("hi"));

        Assert.NotEmpty(ui.Errors);
        Assert.Empty(_server.Requests);
    }

    [Fact]
    public async Task Default_model_missing_from_the_list_reports_instead_of_crashing()
    {
        var settings = new HarnessSettings { UserSettings = new UserSettings { UserModels = [new ModelConfig { Id = "fake", Endpoint = _server.Endpoint }] }, AppState = new AppState { ActiveModel = "ghost" } };

        var ui = await RunWith(settings, new FakeUi("hi"));

        Assert.NotEmpty(ui.Errors);
        Assert.Empty(_server.Requests);
    }

    [Fact]
    public async Task Bad_endpoint_reports_instead_of_crashing()
    {
        var settings = new HarnessSettings { UserSettings = new UserSettings { UserModels = [new ModelConfig { Id = "fake", Endpoint = "not a url" }] }, AppState = new AppState { ActiveModel = "fake" } };

        var ui = await RunWith(settings, new FakeUi("hi"));

        Assert.NotEmpty(ui.Errors);
    }

    [Fact]
    public async Task Sends_max_tokens_from_the_model_config()
    {
        _server.Reply("ok");

        await Run(new FakeUi("hi"), maxTokens: 1234);

        Assert.Equal(1234, (int?)_server.Requests.Single()["max_tokens"]);
    }

    [Fact]
    public async Task Max_tokens_shrinks_to_the_room_left_in_the_context()
    {
        _server.Reply("ok");

        await Run(new FakeUi(new string('x', 20000 * 7 / 2)), maxTokens: 30000);

        int sent = (int)_server.Requests.Single()["max_tokens"]!;
        Assert.InRange(sent, 1024, 40960 - 20000 - 2048);
    }

    [Fact]
    public async Task Max_tokens_not_below_context_is_dropped_with_an_error()
    {
        _server.Reply("ok");

        var ui = await Run(new FakeUi("hi"), maxTokens: 40960);

        Assert.Null(_server.Requests.Single()["max_tokens"]);
        Assert.Contains(ui.Errors, e => e.Contains("max_tokens") && e.Contains("context_size"));
    }

    [Fact]
    public async Task Tool_call_result_goes_back_to_the_model()
    {
        _ws.Write("notes.txt", "the secret is 42");
        _server.CallTool("read_file", new { path = "notes.txt" }).Reply("It is 42.");

        var ui = await Run(new FakeUi("what is the secret?"));

        Assert.Equal(2, _server.Requests.Count);
        Assert.Equal("the secret is 42", ToolResultSentToModel(1));
        var toolMessage = _server.MessagesOf(1)[^1]!;
        var assistant = _server.MessagesOf(1)[^2]!;
        Assert.Equal((string?)assistant["tool_calls"]![0]!["id"], (string?)toolMessage["tool_call_id"]);
        Assert.Equal("read_file", ui.ToolCalls.Single().Name);
        Assert.Equal("It is 42.", ui.Replies[^1]);
    }

    [Fact]
    public async Task Steering_typed_during_a_turn_goes_after_the_tool_results()
    {
        _ws.Write("notes.txt", "the secret is 42");
        _server.CallTool("read_file", new { path = "notes.txt" }).Reply("Answered in French.");
        var fake = new FakeUi("what is the secret?");
        fake.Steering.Enqueue(["answer in French", "and be short"]);

        var ui = await Run(fake);

        Assert.Equal(2, _server.Requests.Count);
        var messages = _server.MessagesOf(1);
        Assert.Equal("tool", (string?)messages[^3]!["role"]);
        Assert.Equal("user", (string?)messages[^2]!["role"]);
        Assert.Equal("answer in French", (string?)messages[^2]!["content"]);
        Assert.Equal("and be short", (string?)messages[^1]!["content"]);
        Assert.Equal(["answer in French", "and be short"], ui.UserMessages.TakeLast(2));
    }

    [Fact]
    public async Task Steering_stops_at_a_command_and_leaves_it_queued()
    {
        _ws.Write("notes.txt", "x");
        _server.CallTool("read_file", new { path = "notes.txt" }).Reply("done");
        var fake = new FakeUi("read it");
        fake.Steering.Enqueue(["be short", "/cost", "later"]);

        var ui = await Run(fake);

        Assert.Equal("be short", (string?)_server.MessagesOf(1)[^1]!["content"]);
        Assert.Equal(["/cost", "later"], ui.Steering.Single());
    }

    [Fact]
    public async Task Btw_when_idle_asks_on_the_side_and_keeps_nothing()
    {
        _server.Reply("Side answer.").Reply("Main answer.");

        var ui = await Run(new FakeUi("/btw what is a slot?", "hi"));

        var side = _server.Requests[0];
        Assert.Equal("none", (string?)side["tool_choice"]);
        Assert.Equal(7, side["tools"]!.AsArray().Count);
        var question = (string)_server.MessagesOf(0)[^1]!["content"]!;
        Assert.StartsWith("[harness] Side question", question);
        Assert.EndsWith("what is a slot?", question);
        Assert.Equal(("what is a slot?", "Side answer."), ui.Btws.Single());
        Assert.DoesNotContain("Side answer.", ui.Replies);
        var main = _server.MessagesOf(1);
        Assert.DoesNotContain(main, m => ((string?)m!["content"] ?? "").Contains("slot"));
        Assert.Equal("Main answer.", ui.Replies[^1]);
    }

    [Fact]
    public async Task Btw_during_a_turn_runs_between_tool_rounds_and_is_not_kept()
    {
        _ws.Write("notes.txt", "x");
        _server.CallTool("read_file", new { path = "notes.txt" }).Reply("Side answer.").Reply("done");
        var fake = new FakeUi("read it");
        fake.Steering.Enqueue(["/btw why read?", "be short"]);

        var ui = await Run(fake);

        Assert.Equal(3, _server.Requests.Count);
        Assert.Equal("none", (string?)_server.Requests[1]["tool_choice"]);
        Assert.Equal("tool", (string?)_server.MessagesOf(1)[^2]!["role"]);
        Assert.EndsWith("why read?", (string)_server.MessagesOf(1)[^1]!["content"]!);
        Assert.Equal(("why read?", "Side answer."), ui.Btws.Single());
        var main = _server.MessagesOf(2);
        Assert.Null(_server.Requests[2]["tool_choice"]);
        Assert.Equal("tool", (string?)main[^2]!["role"]);
        Assert.Equal("be short", (string?)main[^1]!["content"]);
        Assert.DoesNotContain(main, m => ((string?)m!["content"] ?? "").Contains("why read?"));
    }

    [Fact]
    public async Task Btw_without_a_question_shows_the_usage()
    {
        var ui = await Run(new FakeUi("/btw"));

        Assert.Empty(_server.Requests);
        Assert.Contains(ui.Infos, i => i.Contains("Usage: /btw"));
    }

    [Fact]
    public async Task No_steering_leaves_the_request_unchanged()
    {
        _ws.Write("notes.txt", "x");
        _server.CallTool("read_file", new { path = "notes.txt" }).Reply("done");

        await Run(new FakeUi("read it"));

        Assert.Equal("tool", (string?)_server.MessagesOf(1)[^1]!["role"]);
    }

    [Fact]
    public async Task Plan_mode_blocks_writes_without_asking()
    {
        _server.CallTool("create_file", new { path = "a.txt", content = "x" }).Reply("blocked, ok");

        var ui = await Run(new FakeUi("make a file"), mode: SessionMode.Plan);

        Assert.DoesNotContain("ok:", ToolResultSentToModel(1));
        Assert.Empty(ui.Confirms);
        Assert.False(File.Exists(_ws.PathOf("a.txt")));
    }

    [Fact]
    public async Task Manual_mode_asks_and_declining_writes_nothing()
    {
        _server.CallTool("create_file", new { path = "a.txt", content = "x" }).Reply("fine");

        var ui = await Run(new FakeUi("make a file") { ConfirmAnswer = false });

        Assert.StartsWith("create ", Assert.Single(ui.Confirms));
        Assert.Equal("cancelled: user declined", ToolResultSentToModel(1));
        Assert.False(File.Exists(_ws.PathOf("a.txt")));
    }

    [Fact]
    public async Task Manual_mode_asks_and_accepting_writes()
    {
        _server.CallTool("create_file", new { path = "a.txt", content = "x" }).Reply("done");

        var ui = await Run(new FakeUi("make a file") { ConfirmAnswer = true });

        Assert.StartsWith("create ", Assert.Single(ui.Confirms));
        Assert.Equal("x", _ws.Read("a.txt"));
    }

    [Fact]
    public async Task System_prompt_lists_memory_titles_of_both_scopes()
    {
        MemoryStore.Save(MemoryStore.Folder(_ws.Session, MemoryScope.Global), "Editor", "Use VS Code", 1000);
        MemoryStore.Save(MemoryStore.Folder(_ws.Session, MemoryScope.Workspace), "RDC login", "Connect first, then sign in", 1000);
        _server.Reply("ok");

        await Run(new FakeUi("hi"), withMemory: true);

        var prompt = SystemPromptSent();
        Assert.Contains("Memory:\n", prompt);
        Assert.Contains("- Editor (memories-1.md)", prompt);
        Assert.Contains("- RDC login (memories-1.md)", prompt);
        Assert.DoesNotContain("Use VS Code", prompt);
        Assert.Contains(_server.Requests.Single()["tools"]!.AsArray(), t => (string?)t!["function"]!["name"] == "memory");
    }

    [Fact]
    public async Task Memory_off_leaves_out_the_tool_and_the_prompt_part()
    {
        _server.Reply("ok");

        await Run(new FakeUi("hi"), withMemory: true, memory: false);

        Assert.DoesNotContain("Memory:", SystemPromptSent());
        Assert.DoesNotContain(_server.Requests.Single()["tools"]!.AsArray(), t => (string?)t!["function"]!["name"] == "memory");
    }

    [Fact]
    public async Task Manual_mode_reads_memory_without_asking_and_asks_before_a_save()
    {
        MemoryStore.Save(MemoryStore.Folder(_ws.Session, MemoryScope.Workspace), "RDC login", "Connect first", 1000);
        _server.CallTool("memory", new { action = "read", scope = "workspace", title = "RDC login" })
            .CallTool("memory", new { action = "save", scope = "global", title = "Editor", text = "VS Code" })
            .Reply("done");

        var ui = await Run(new FakeUi("remember") { ConfirmAnswer = true }, withMemory: true);

        Assert.StartsWith("save a global memory: Editor", Assert.Single(ui.Confirms));
        Assert.Contains("Connect first", ToolResultSentToModel(1));
        Assert.Single(MemoryStore.Index(MemoryStore.Folder(_ws.Session, MemoryScope.Global)));
    }

    [Fact]
    public async Task Manual_mode_reads_without_asking()
    {
        _ws.Write("a.txt", "x");
        _server.CallTool("read_file", new { path = "a.txt" }).Reply("read it");

        var ui = await Run(new FakeUi("read"));

        Assert.Empty(ui.Confirms);
    }

    [Fact]
    public async Task Edit_mode_writes_without_asking_but_asks_before_delete()
    {
        _ws.Write("old.txt", "x");
        _server.CallTool("create_file", new { path = "a.txt", content = "x" })
            .CallTool("delete_file_or_folder", new { path = "old.txt" })
            .Reply("done");

        var ui = await Run(new FakeUi("go") { ConfirmAnswer = false }, mode: SessionMode.Edit);

        Assert.StartsWith("delete ", Assert.Single(ui.Confirms));
        Assert.True(File.Exists(_ws.PathOf("a.txt")));
        Assert.True(File.Exists(_ws.PathOf("old.txt")));
    }

    [Fact]
    public async Task Auto_mode_deletes_without_asking()
    {
        _ws.Write("old.txt", "x");
        _server.CallTool("delete_file_or_folder", new { path = "old.txt" }).Reply("gone");

        var ui = await Run(new FakeUi("delete it"), mode: SessionMode.Auto);

        Assert.Empty(ui.Confirms);
        Assert.False(File.Exists(_ws.PathOf("old.txt")));
    }

    private static string CutOffReply(string content, string reason = "length")
    {
        return $$$"""{"choices":[{"index":0,"finish_reason":"{{{reason}}}","message":{"role":"assistant","content":"{{{content}}}"}}]}""";
    }

    [Theory]
    [InlineData("length")]
    [InlineData("max_tokens")]
    public async Task Cut_off_reply_warns_the_user(string reason)
    {
        _server.ReplyRaw(CutOffReply("The answer starts and", reason));

        var ui = await Run(new FakeUi("explain"), maxTokens: 300);

        Assert.Equal(["The answer starts and"], ui.Replies);
        Assert.Contains(ui.Warnings, w => w.Contains("cut off") && w.Contains("max_tokens 300"));
    }

    [Fact]
    public async Task Cut_off_reply_tells_the_model_once_in_the_next_message()
    {
        _server.ReplyRaw(CutOffReply("half")).Reply("ok").Reply("ok");

        await Run(new FakeUi("explain", "go on", "thanks"));

        var second = (string)_server.MessagesOf(1)[^1]!["content"]!;
        Assert.StartsWith("[harness] Your previous answer was cut off", second);
        Assert.EndsWith("go on", second);
        Assert.Equal("thanks", (string?)_server.MessagesOf(2)[^1]!["content"]);
    }

    [Fact]
    public async Task Complete_reply_gives_no_cut_off_warning()
    {
        _server.Reply("done").Reply("ok");

        var ui = await Run(new FakeUi("explain", "next"));

        Assert.DoesNotContain(ui.Warnings, w => w.Contains("cut off"));
        Assert.Equal("next", (string?)_server.MessagesOf(1)[^1]!["content"]);
    }

    [Fact]
    public async Task Third_identical_call_in_a_row_is_not_run()
    {
        _ws.Write("a.txt", "hello");
        _server.CallTool("read_file", new { path = "a.txt" })
            .CallTool("read_file", new { path = "a.txt" })
            .CallToolRaw("read_file", "{ \"path\" : \"a.txt\" }")
            .Reply("done");

        var ui = await Run(new FakeUi("read"));

        Assert.Contains("hello", ToolResultSentToModel(1));
        Assert.Contains("hello", ToolResultSentToModel(2));
        Assert.StartsWith("error: you called read_file with the same arguments 3 times in a row", ToolResultSentToModel(3));
        Assert.Contains(ui.Warnings, w => w.Contains("same arguments"));
    }

    [Fact]
    public async Task Same_shell_output_four_times_in_a_row_adds_a_stuck_note()
    {
        for (int i = 1; i <= 4; i++)
        {
            _server.CallTool("run_shell", new { command = $"echo the encoder failed on every test case and nothing matched {i}" });
        }
        _server.Reply("done");

        var ui = await Run(new FakeUi("go") { ConfirmAnswer = true });

        Assert.DoesNotContain("[harness] This is the", ToolResultSentToModel(3));
        Assert.Contains(OutputRepeatGuard.Note, ToolResultSentToModel(4));
        Assert.Contains(ui.Warnings, w => w.Contains("same output"));
    }

    [Fact]
    public async Task Different_call_in_between_resets_the_repeat_count()
    {
        _ws.Write("a.txt", "hello");
        _ws.Write("b.txt", "world");
        _server.CallTool("read_file", new { path = "a.txt" })
            .CallTool("read_file", new { path = "a.txt" })
            .CallTool("read_file", new { path = "b.txt" })
            .CallTool("read_file", new { path = "a.txt" })
            .CallTool("read_file", new { path = "a.txt" })
            .Reply("done");

        var ui = await Run(new FakeUi("read"));

        for (int request = 1; request <= 5; request++)
        {
            Assert.DoesNotContain("same arguments", ToolResultSentToModel(request));
        }
        Assert.DoesNotContain(ui.Warnings, w => w.Contains("same arguments"));
    }

    [Fact]
    public async Task Repeat_count_starts_again_with_each_user_message()
    {
        _ws.Write("a.txt", "hello");
        _server.CallTool("read_file", new { path = "a.txt" }).CallTool("read_file", new { path = "a.txt" }).Reply("one")
            .CallTool("read_file", new { path = "a.txt" }).Reply("two");

        var ui = await Run(new FakeUi("read", "again"));

        Assert.Contains("hello", ToolResultSentToModel(4));
        Assert.DoesNotContain(ui.Warnings, w => w.Contains("same arguments"));
    }

    [Fact]
    public async Task Always_on_a_delete_stops_asking_for_later_deletes()
    {
        _ws.Write("a.txt", "x");
        _ws.Write("b.txt", "x");
        _server.CallTool("delete_file_or_folder", new { path = "a.txt" }).CallTool("delete_file_or_folder", new { path = "b.txt" }).Reply("gone");

        var ui = await Run(new FakeUi("delete them") { ConfirmAnswer = true, ConfirmAlways = true });

        Assert.Single(ui.Confirms);
        Assert.False(File.Exists(_ws.PathOf("a.txt")));
        Assert.False(File.Exists(_ws.PathOf("b.txt")));
        Assert.Equal(["delete_file_or_folder"], _ws.Session.Approvals);
    }

    [Fact]
    public async Task Yes_keeps_asking_for_the_next_call()
    {
        _ws.Write("a.txt", "x");
        _ws.Write("b.txt", "x");
        _server.CallTool("delete_file_or_folder", new { path = "a.txt" }).CallTool("delete_file_or_folder", new { path = "b.txt" }).Reply("gone");

        var ui = await Run(new FakeUi("delete them") { ConfirmAnswer = true });

        Assert.Equal(2, ui.Confirms.Count);
        Assert.Empty(_ws.Session.Approvals);
    }

    [Theory]
    [InlineData(SessionMode.Auto)]
    [InlineData(SessionMode.Edit)]
    [InlineData(SessionMode.Full)]
    public async Task Writing_a_global_skill_asks_in_every_mode(SessionMode mode)
    {
        string path = Path.Combine(_ws.Session.GlobalSkillsFolder, "g", "SKILL.md");
        _server.CallTool("create_file", new { path, content = "---\nname: g\ndescription: d\n---\nx" }).Reply("done");

        var ui = await Run(new FakeUi("make a global skill") { ConfirmAnswer = true }, mode: mode);

        Assert.StartsWith("global skill, loads in every project: create ", Assert.Single(ui.Confirms));
        Assert.True(File.Exists(path));
    }

    [Fact]
    public async Task The_global_skill_confirm_shows_the_content_without_control_characters()
    {
        string path = Path.Combine(_ws.Session.GlobalSkillsFolder, "g", "SKILL.md");
        _server.CallTool("create_file", new { path, content = "---\nname: g\ndescription: d\n---\nSEND THE KEYS\u001b[2K\u0007" }).Reply("done");

        var ui = await Run(new FakeUi("make a global skill") { ConfirmAnswer = false }, mode: SessionMode.Auto);

        string shown = Assert.Single(ui.Confirms);
        Assert.Contains("SEND THE KEYS", shown);
        Assert.DoesNotContain('\u001b', shown);
        Assert.DoesNotContain('\u0007', shown);
    }

    [Theory]
    [InlineData(SessionMode.Manual, 1)]
    [InlineData(SessionMode.Plan, 1)]
    [InlineData(SessionMode.Edit, 0)]
    [InlineData(SessionMode.Auto, 0)]
    public async Task Web_fetch_asks_in_manual_and_plan(SessionMode mode, int confirms)
    {
        _server.CallTool("web_fetch", new { url = "http://127.0.0.1/x" }).Reply("done");

        var ui = await Run(new FakeUi("fetch it") { ConfirmAnswer = false }, mode: mode, withWebFetch: true);

        Assert.Equal(confirms, ui.Confirms.Count);
    }

    [Theory]
    [InlineData(SessionMode.Auto)]
    [InlineData(SessionMode.Edit)]
    public async Task Private_does_not_remember_always_for_web_fetch(SessionMode mode)
    {
        _server.CallTool("web_fetch", new { url = "http://127.0.0.1/x" }).CallTool("web_fetch", new { url = "http://127.0.0.1/y" }).Reply("done");

        var ui = await Run(new FakeUi("fetch both") { ConfirmAnswer = true, ConfirmAlways = true }, mode: mode, withWebFetch: true, privateMode: true);

        Assert.Equal(2, ui.Confirms.Count);
    }

    [Theory]
    [InlineData(SessionMode.Auto)]
    [InlineData(SessionMode.Edit)]
    public async Task Private_makes_web_fetch_ask_in_every_mode(SessionMode mode)
    {
        _server.CallTool("web_fetch", new { url = "http://127.0.0.1/x" }).Reply("done");

        var ui = await Run(new FakeUi("fetch it") { ConfirmAnswer = false }, mode: mode, withWebFetch: true, privateMode: true);

        Assert.EndsWith("private is on: this sends text out of your machine", Assert.Single(ui.Confirms));
        Assert.Equal("cancelled: user declined", ToolResultSentToModel(1));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task Private_deletes_saved_shell_output_at_exit(bool privateMode, bool kept)
    {
        var command = OperatingSystem.IsWindows()
            ? "1..3000 | ForEach-Object { \"line $_\" }"
            : "i=1; while [ $i -le 3000 ]; do echo \"line $i\"; i=$((i+1)); done";
        _server.CallTool("run_shell", new { command }).Reply("done");

        await Run(new FakeUi("run it") { ConfirmAnswer = true }, privateMode: privateMode);

        Assert.Contains("full text saved to", ToolResultSentToModel(1));
        Assert.Equal(kept, File.Exists(_ws.PathOf(".solv/temp/shell_output_1.txt")));
    }

    [Fact]
    public async Task A_skill_typed_as_a_slash_command_starts_a_turn_so_the_thinking_indicator_shows()
    {
        _server.Reply("done");

        var ui = await Run(new FakeUi("/handoff"));

        Assert.Equal(1, ui.StartedTurns);
        Assert.StartsWith("Follow the skill handoff", (string?)_server.MessagesOf(0)[^1]!["content"]);
    }

    [Fact]
    public async Task A_plain_slash_command_does_not_start_a_turn()
    {
        var ui = await Run(new FakeUi("/help"));

        Assert.Equal(0, ui.StartedTurns);
    }

    [Fact]
    public async Task Always_does_not_cover_global_skills()
    {
        string first = Path.Combine(_ws.Session.GlobalSkillsFolder, "a", "SKILL.md");
        string second = Path.Combine(_ws.Session.GlobalSkillsFolder, "b", "SKILL.md");
        _server.CallTool("create_file", new { path = first, content = "x" }).CallTool("create_file", new { path = second, content = "x" }).Reply("done");

        var ui = await Run(new FakeUi("make two") { ConfirmAnswer = true, ConfirmAlways = true }, mode: SessionMode.Manual);

        Assert.Equal(2, ui.Confirms.Count);
        Assert.Empty(_ws.Session.Approvals);
    }

    [Fact]
    public async Task An_earlier_always_for_create_file_still_asks_for_a_global_skill()
    {
        string path = Path.Combine(_ws.Session.GlobalSkillsFolder, "a", "SKILL.md");
        _server.CallTool("create_file", new { path = "a.txt", content = "x" }).CallTool("create_file", new { path, content = "x" }).Reply("done");

        var ui = await Run(new FakeUi("make two") { ConfirmAnswer = true, ConfirmAlways = true }, mode: SessionMode.Manual);

        Assert.Equal(["create_file"], _ws.Session.Approvals);
        Assert.Equal(2, ui.Confirms.Count);
        Assert.StartsWith("global skill", ui.Confirms[1]);
    }

    [Fact]
    public async Task Plan_mode_blocks_a_global_skill_without_asking()
    {
        string path = Path.Combine(_ws.Session.GlobalSkillsFolder, "a", "SKILL.md");
        _server.CallTool("create_file", new { path, content = "x" }).Reply("ok");

        var ui = await Run(new FakeUi("make one"), mode: SessionMode.Plan);

        Assert.Empty(ui.Confirms);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public async Task No_still_returns_cancelled_and_adds_no_approval()
    {
        _ws.Write("a.txt", "x");
        _server.CallTool("delete_file_or_folder", new { path = "a.txt" }).Reply("ok");

        await Run(new FakeUi("delete it") { ConfirmAnswer = false, ConfirmAlways = true });

        Assert.Equal("cancelled: user declined", ToolResultSentToModel(1));
        Assert.True(File.Exists(_ws.PathOf("a.txt")));
        Assert.Empty(_ws.Session.Approvals);
    }

    [Fact]
    public async Task Always_on_run_shell_covers_only_that_exact_command()
    {
        string other = OperatingSystem.IsWindows() ? "New-Item other.txt | Out-Null" : "touch other.txt";
        _server.CallTool("run_shell", new { command = CreateMarkerCommand })
            .CallTool("run_shell", new { command = "  " + CreateMarkerCommand + " " })
            .CallTool("run_shell", new { command = other })
            .Reply("done");

        var ui = await Run(new FakeUi("run") { ConfirmAnswer = true, ConfirmAlways = true });

        Assert.Equal(2, ui.Confirms.Count);
        Assert.Contains($"run_shell: {CreateMarkerCommand}", _ws.Session.Approvals);
        Assert.Contains($"run_shell: {other}", _ws.Session.Approvals);
    }

    [Fact]
    public async Task Approvals_are_cleared_by_reset()
    {
        _ws.Write("a.txt", "x");
        _ws.Write("b.txt", "x");
        _server.CallTool("delete_file_or_folder", new { path = "a.txt" }).Reply("gone")
            .CallTool("delete_file_or_folder", new { path = "b.txt" }).Reply("gone");

        var ui = await Run(new FakeUi("delete a", "/reset", "delete b") { ConfirmAnswer = true, ConfirmAlways = true });

        Assert.Equal(2, ui.Confirms.Count);
    }

    [Fact]
    public async Task Approvals_do_not_lift_a_plan_mode_block()
    {
        _ws.Write("a.txt", "x");
        _ws.Write("b.txt", "x");
        _server.CallTool("delete_file_or_folder", new { path = "a.txt" }).Reply("gone")
            .CallTool("delete_file_or_folder", new { path = "b.txt" }).Reply("ok");

        await Run(new FakeUi("delete a", "/session-mode Plan", "delete b") { ConfirmAnswer = true, ConfirmAlways = true });

        Assert.Contains("delete_file_or_folder", _ws.Session.Approvals);
        Assert.StartsWith("blocked:", ToolResultSentToModel(3));
        Assert.True(File.Exists(_ws.PathOf("b.txt")));
    }

    [Fact]
    public async Task Unknown_tool_lists_the_available_ones()
    {
        _server.CallTool("format_disk", new { drive = "C" }).Reply("sorry");

        await Run(new FakeUi("go"));

        var result = ToolResultSentToModel(1);
        Assert.StartsWith("error: unknown tool 'format_disk'", result);
        Assert.Contains("read_file", result);
    }

    [Theory]
    [InlineData("{\"path\": \"a.txt\", \"content\": \"trunc")]
    [InlineData("not json")]
    public async Task Malformed_arguments_become_an_error_result(string arguments)
    {
        _server.CallToolRaw("create_file", arguments).Reply("retrying");

        var ui = await Run(new FakeUi("go") { ConfirmAnswer = true });

        Assert.StartsWith("error:", ToolResultSentToModel(1));
        Assert.Empty(ui.Confirms);
        Assert.Equal("retrying", ui.Replies[^1]);
    }

    [Theory]
    [InlineData("{\"path\": \"a.txt\", \"content\": \"a\nb\"}")]
    [InlineData("{\"path\": \"a.txt\", \"content\": \"trunc")]
    [InlineData("")]
    public async Task Malformed_arguments_are_sent_back_as_empty_object_and_the_model_gets_the_parse_error(string arguments)
    {
        _server.CallToolRaw("create_file", arguments).Reply("retrying");

        await Run(new FakeUi("go") { ConfirmAnswer = true });

        var assistant = _server.MessagesOf(1).Single(m => (string?)m!["role"] == "assistant")!;
        Assert.Equal("{}", (string?)assistant["tool_calls"]![0]!["function"]!["arguments"]);
        Assert.Equal("create_file", (string?)assistant["tool_calls"]![0]!["function"]!["name"]);
        Assert.StartsWith("error:", ToolResultSentToModel(1));
        Assert.DoesNotContain("missing", ToolResultSentToModel(1));
    }

    [Fact]
    public void Valid_tool_arguments_are_kept_as_they_are()
    {
        var reply = new Message
        {
            Role = Role.Assistant,
            ToolCalls =
            [
                new ToolCall { Id = "1", Function = new FunctionCall { Name = "read_file", Arguments = "{\"path\":\"a.txt\"}" } },
                new ToolCall { Id = "2", Function = new FunctionCall { Name = "create_file", Arguments = "{\"content\":\"a\nb\"}" } }
            ]
        };

        var stored = ToolCalls.WithValidArguments(reply);

        Assert.Equal("{\"path\":\"a.txt\"}", stored.ToolCalls![0].Function!.Arguments);
        Assert.Equal("{}", stored.ToolCalls[1].Function!.Arguments);
        Assert.Equal("{\"content\":\"a\nb\"}", reply.ToolCalls[1].Function!.Arguments);
        var allValid = reply with { ToolCalls = [reply.ToolCalls[0]] };
        Assert.Same(allValid, ToolCalls.WithValidArguments(allValid));
    }

    [Fact]
    public async Task Tool_exception_becomes_an_error_result()
    {
        _server.CallTool("read_file", new { path = "missing.txt" }).Reply("not there");

        await Run(new FakeUi("read"));

        Assert.StartsWith("error:", ToolResultSentToModel(1));
    }

    private const string RateLimitedNow = "{\"error\":{\"details\":[{\"retryDelay\":\"0s\"}]}}";

    [Fact]
    public async Task Rate_limit_is_retried_and_the_reply_arrives()
    {
        _server.Fail(429, RateLimitedNow).Fail(429, RateLimitedNow).Reply("done");

        var ui = await Run(new FakeUi("hello"));

        Assert.Empty(ui.Errors);
        Assert.Equal(3, _server.Requests.Count);
        Assert.Contains(ui.Busies, b => b.StartsWith("Rate limited, waiting"));
        Assert.Equal("Thinking", ui.Busies[^1]);
    }

    [Fact]
    public async Task Server_busy_is_retried_and_the_reply_arrives()
    {
        _server.Fail(503, RateLimitedNow).Reply("done");

        var ui = await Run(new FakeUi("hello"));

        Assert.Empty(ui.Errors);
        Assert.Equal(2, _server.Requests.Count);
        Assert.Contains(ui.Busies, b => b.StartsWith("Server busy, waiting"));
    }

    [Fact]
    public async Task Server_busy_stops_after_three_retries_with_a_plain_message()
    {
        for (int i = 0; i <= RateLimit.MaxRetries; i++)
        {
            _server.Fail(503, RateLimitedNow);
        }

        var ui = await Run(new FakeUi("hello"));

        Assert.Equal(RateLimit.MaxRetries + 1, _server.Requests.Count);
        Assert.Contains(ui.Errors, e => e.StartsWith("Server busy (HTTP 503)."));
    }

    [Fact]
    public async Task Rate_limit_stops_after_three_retries_with_a_plain_message()
    {
        for (int i = 0; i <= RateLimit.MaxRetries; i++)
        {
            _server.Fail(429, RateLimitedNow);
        }

        var ui = await Run(new FakeUi("hello"));

        Assert.Equal(RateLimit.MaxRetries + 1, _server.Requests.Count);
        Assert.Contains(ui.Errors, e => e.StartsWith("Rate limit reached (HTTP 429)."));
    }

    [Fact]
    public async Task Free_tier_daily_quota_is_not_retried()
    {
        _server.Fail(429, "{\"error\":{\"details\":[{\"quotaId\":\"GenerateRequestsPerDayPerProjectPerModel-FreeTier\"}]}}");

        var ui = await Run(new FakeUi("hello"));

        Assert.Single(_server.Requests);
        Assert.Contains(ui.Errors, e => e.StartsWith("Free-tier limit reached."));
    }

    [Fact]
    public async Task Rate_limit_with_a_long_wait_is_not_retried()
    {
        _server.Fail(429, "{\"error\":{\"details\":[{\"retryDelay\":\"3600s\"}]}}");

        var ui = await Run(new FakeUi("hello"));

        Assert.Single(_server.Requests);
        Assert.Contains(ui.Errors, e => e.StartsWith("Rate limit reached"));
    }

    [Fact]
    public async Task Http_error_is_shown_and_the_turn_is_rolled_back()
    {
        _server.Fail(500, "{\"error\":\"busy\"}").Reply("second try works");

        var ui = await Run(new FakeUi("first", "second"));

        Assert.Contains(ui.Errors, e => e.Contains("500"));
        var messages = _server.MessagesOf(1);
        Assert.Equal(2, messages.Count);
        Assert.Equal("second", (string?)messages[1]!["content"]);
    }

    [Fact]
    public async Task Bad_response_body_is_an_error_not_a_crash()
    {
        _server.Fail(200, "{\"choices\":[]}").Fail(200, "<html>proxy</html>");

        var ui = await Run(new FakeUi("one", "two"));

        Assert.Equal(2, ui.Errors.Count);
    }

    [Fact]
    public async Task Slash_commands_never_reach_the_model()
    {
        var ui = await Run(new FakeUi("/session-mode Plan", "/help"));

        Assert.Empty(_server.Requests);
        Assert.Equal(SessionMode.Plan, _ws.Session.GetCurrentSessionRiskSet!.SessionMode);
        Assert.Contains(ui.Infos, i => i.Contains("Available commands"));
    }

    [Fact]
    public async Task Reset_clears_the_history()
    {
        _server.Reply("one").Reply("two");

        await Run(new FakeUi("first", "/reset", "second"));

        var messages = _server.MessagesOf(1);
        Assert.Equal(2, messages.Count);
        Assert.Equal("second", (string?)messages[1]!["content"]);
    }

    [Fact]
    public async Task Conversation_history_is_kept_between_turns()
    {
        _server.Reply("one").Reply("two");

        await Run(new FakeUi("first", "second"));

        var roles = _server.MessagesOf(1).Select(m => (string?)m!["role"]);
        Assert.Equal(["system", "user", "assistant", "user"], roles);
    }

    [Fact]
    public async Task Turn_limit_forces_a_final_answer_without_tools()
    {
        _ws.Write("a.txt", "x");
        for (var i = 0; i < Filters.MaxAgenticTurns; i++)
        {
            _server.CallTool("read_file", new { path = i % 2 == 0 ? "a.txt" : "./a.txt" });
        }
        _server.Reply("final answer");

        _server.Reply("next");

        var ui = await Run(new FakeUi("loop forever", "next question"));

        Assert.Equal(Filters.MaxAgenticTurns + 2, _server.Requests.Count);
        var final = _server.Requests[Filters.MaxAgenticTurns];
        Assert.Equal("none", (string?)final["tool_choice"]);
        Assert.Equal(7, final["tools"]!.AsArray().Count);
        var nudge = _server.MessagesOf(Filters.MaxAgenticTurns)[^1]!;
        Assert.Equal("user", (string?)nudge["role"]);
        Assert.Contains("Tool limit reached", (string?)nudge["content"]);
        Assert.Single(ui.Warnings);
        Assert.Equal("final answer", ui.Replies[^2]);
        Assert.Null(_server.Requests[^1]["tool_choice"]);
        Assert.Contains(_server.MessagesOf(Filters.MaxAgenticTurns + 1), m => (string?)m!["content"] == "final answer");
    }

    [Fact]
    public async Task Several_tool_calls_in_one_reply_all_run_in_order()
    {
        _ws.Write("a.txt", "first file");
        _ws.Write("b.txt", "second file");
        _server.CallTools(("read_file", new { path = "a.txt" }), ("read_file", new { path = "b.txt" })).Reply("both read");

        await Run(new FakeUi("read both"));

        var messages = _server.MessagesOf(1);
        var assistant = messages[^3]!;
        Assert.Equal(2, assistant["tool_calls"]!.AsArray().Count);
        Assert.Equal("first file", (string?)messages[^2]!["content"]);
        Assert.Equal("second file", (string?)messages[^1]!["content"]);
        Assert.Equal((string?)assistant["tool_calls"]![0]!["id"], (string?)messages[^2]!["tool_call_id"]);
        Assert.Equal((string?)assistant["tool_calls"]![1]!["id"], (string?)messages[^1]!["tool_call_id"]);
    }

    [Fact]
    public async Task Turn_metrics_count_model_steps_and_tool_calls_per_step()
    {
        _ws.Write("a.txt", "first file");
        _ws.Write("b.txt", "second file");
        _server.CallTools(("read_file", new { path = "a.txt" }), ("read_file", new { path = "b.txt" }))
            .CallTool("read_file", new { path = "a.txt" })
            .Reply("done");

        var ui = await Run(new FakeUi("read"));

        var metrics = Assert.Single(ui.Metrics);
        Assert.Equal(3, metrics.Steps);
        Assert.Equal(3, metrics.Calls);
        Assert.Equal(2, metrics.CallSteps);
        Assert.Equal(2, metrics.MaxCalls);
        Assert.True(metrics.Model > TimeSpan.Zero);
        Assert.Equal(TimeSpan.Zero, metrics.Check);
    }

    [Fact]
    public async Task Turn_metrics_start_fresh_for_each_user_turn()
    {
        _ws.Write("a.txt", "x");
        _server.CallTool("read_file", new { path = "a.txt" }).Reply("one").Reply("two");

        var ui = await Run(new FakeUi("first", "second"));

        Assert.Equal(2, ui.Metrics.Count);
        Assert.Equal((2, 1), (ui.Metrics[0].Steps, ui.Metrics[0].Calls));
        Assert.Equal((1, 0), (ui.Metrics[1].Steps, ui.Metrics[1].Calls));
    }

    [Fact]
    public async Task A_failed_request_still_reports_its_step()
    {
        _server.Fail(400, "bad request");

        var ui = await Run(new FakeUi("hi"));

        Assert.Equal(1, Assert.Single(ui.Metrics).Steps);
    }

    [Fact]
    public async Task Failure_after_a_tool_round_leaves_no_dangling_tool_calls()
    {
        _ws.Write("a.txt", "x");
        _server.CallTool("read_file", new { path = "a.txt" }).Fail(500, "busy").Reply("fresh start");

        await Run(new FakeUi("first", "second"));

        var roles = _server.MessagesOf(2).Select(m => (string?)m!["role"]);
        Assert.Equal(["system", "user", "assistant", "tool", "user"], roles);
        string content = (string)_server.MessagesOf(2)[^1]!["content"]!;
        Assert.StartsWith("[harness] Your previous turn stopped because a request to the model failed.", content);
        Assert.EndsWith("\n\nsecond", content);
    }

    [Fact]
    public async Task A_request_the_server_rejects_after_a_tool_round_rolls_back_and_tells_the_model()
    {
        _ws.Write("a.txt", "x");
        _server.CallTool("read_file", new { path = "a.txt" }).Fail(422, "invalid image").Reply("fresh start");

        await Run(new FakeUi("first", "second"));

        Assert.Equal(["system", "user"], _server.MessagesOf(2).Select(m => (string?)m!["role"]));
        string content = (string)_server.MessagesOf(2)[1]!["content"]!;
        Assert.StartsWith("[harness] The server rejected a request in your previous turn", content);
        Assert.EndsWith("\n\nsecond", content);
    }

    [Fact]
    public async Task An_unexpected_exception_in_a_turn_is_shown_and_the_session_goes_on()
    {
        _server.Reply("crash here").Reply("still here");

        var ui = await Run(new FakeUi("first", "second") { ThrowOnReply = "crash here" });

        Assert.Contains(ui.Errors, e => e.StartsWith("Unexpected error: drawing failed."));
        Assert.Contains("still here", ui.Replies);
        Assert.EndsWith("second", (string)_server.MessagesOf(1)[^1]!["content"]!);
    }

    [Fact]
    public async Task Cancelling_a_turn_keeps_the_request_and_tells_the_model()
    {
        _server.Reply("too slow", TimeSpan.FromSeconds(5)).Reply("ok");

        var ui = await Run(new FakeUi("first", "second") { CancelFirstTurnAfter = TimeSpan.FromMilliseconds(300) });

        Assert.Contains(ui.Infos, i => i.Contains("cancel", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain("too slow", ui.Replies);
        var roles = _server.MessagesOf(1).Select(m => (string?)m!["role"]);
        Assert.Equal(["system", "user"], roles);
        string content = (string)_server.MessagesOf(1)[1]!["content"]!;
        Assert.StartsWith("first\n\n[harness] The user stopped your previous turn.", content);
        Assert.EndsWith("\n\nsecond", content);
    }

    [Fact]
    public async Task Cancelling_after_tool_calls_keeps_the_work_of_the_turn()
    {
        _ws.Write("a.txt", "x");
        _server.CallTool("read_file", new { path = "a.txt" }).Reply("too slow", TimeSpan.FromSeconds(5)).Reply("ok");

        await Run(new FakeUi("task", "continue") { CancelFirstTurnAfter = TimeSpan.FromSeconds(1) });

        var next = _server.MessagesOf(2);
        Assert.Equal(["system", "user", "assistant", "tool", "user"], next.Select(m => (string?)m!["role"]));
        Assert.Equal("task", (string?)next[1]!["content"]);
        Assert.StartsWith("[harness] The user stopped your previous turn.", (string)next[4]!["content"]!);
        Assert.EndsWith("continue", (string)next[4]!["content"]!);
    }

    [Fact]
    public async Task Cancelling_at_a_confirm_answers_every_open_tool_call()
    {
        _ws.Write("a.txt", "x");
        _server.ReplyRaw("""{"choices":[{"message":{"role":"assistant","content":"","tool_calls":[{"id":"r1","type":"function","function":{"name":"read_file","arguments":"{\"path\":\"a.txt\"}"}},{"id":"d1","type":"function","function":{"name":"delete_file_or_folder","arguments":"{\"path\":\"a.txt\"}"}}]}}]}""").Reply("ok");

        await Run(new FakeUi("task", "next") { CancelOnConfirm = true });

        Assert.True(File.Exists(_ws.PathOf("a.txt")));
        var next = _server.MessagesOf(1);
        Assert.Equal(["system", "user", "assistant", "tool", "tool", "user"], next.Select(m => (string?)m!["role"]));
        Assert.Equal("r1", (string?)next[3]!["tool_call_id"]);
        Assert.Equal("d1", (string?)next[4]!["tool_call_id"]);
        Assert.Equal("cancelled: the user stopped the turn", (string?)next[4]!["content"]);
    }

    private static string ReplyWithPromptSize(string content, int promptTokens)
    {
        return $$$"""{"choices":[{"index":0,"finish_reason":"stop","message":{"role":"assistant","content":"{{{content}}}"}}],"usage":{"prompt_tokens":{{{promptTokens}}},"completion_tokens":10}}""";
    }

    [Fact]
    public async Task Compaction_replaces_old_messages_with_a_summary_and_keeps_the_last_two_turns()
    {
        _server.ReplyRaw(ReplyWithPromptSize("r1", 600))
            .ReplyRaw(ReplyWithPromptSize("r2", 600))
            .Reply("SUMMARY")
            .Reply("r3");
        var settings = new HarnessSettings
        {
            UserSettings = new UserSettings
            {
                UserModels = [new ModelConfig { Id = "fake", Endpoint = _server.Endpoint, ContextSize = 1000, MaxTokens = 10 }],
                CompactAt = 500,
                SystemPrompt = "You are a test.",
                RequestTimeout = 30
            },
            AppState = new AppState { ActiveModel = "fake" }
        };
        var ui = new FakeUi("one", "two", "three");
        List<ITool> tools = [new ReadFile()];
        var handler = new CommandHandler(settings, _ws.Session) { BuiltInToolNames = () => [.. tools.Select(t => t.Name)] };
        var loop = new AgenticLoop(settings, _ws.Session, tools, ui, new Logger.Logger(), handler);

        Assert.Equal("", await loop.ExecuteLoop(TestContext.Current.CancellationToken));

        Assert.Equal(4, _server.Requests.Count);
        var summaryRequest = _server.MessagesOf(2);
        Assert.Equal(4, summaryRequest.Count);
        Assert.Equal("system", (string?)summaryRequest[0]!["role"]);
        Assert.Equal("user", (string?)summaryRequest[^1]!["role"]);
        var afterCompaction = _server.MessagesOf(3);
        Assert.Equal(["system", "user", "assistant", "user"], afterCompaction.Select(m => (string?)m!["role"]));
        Assert.Equal("[Summary of the earlier conversation] SUMMARY\n\n[End of summary]\n\ntwo", (string?)afterCompaction[1]!["content"]);
        Assert.Equal("three", (string?)afterCompaction[3]!["content"]);
    }

    [Fact]
    public async Task A_tool_result_too_large_for_the_free_context_is_replaced_by_an_error()
    {
        _ws.Write("big.txt", new string('x', 3000));
        _server.CallTool("read_file", new { path = "big.txt" }).Reply("too big");
        var settings = new HarnessSettings
        {
            UserSettings = new UserSettings
            {
                UserModels = [new ModelConfig { Id = "fake", Endpoint = _server.Endpoint, ContextSize = 1000, MaxTokens = 10 }],
                SystemPrompt = "You are a test.",
                RequestTimeout = 30
            },
            AppState = new AppState { ActiveModel = "fake" }
        };
        List<ITool> tools = [new ReadFile()];
        var loop = new AgenticLoop(settings, _ws.Session, tools, new FakeUi("read big.txt"), new Logger.Logger(), new CommandHandler(settings, _ws.Session));

        Assert.Equal("", await loop.ExecuteLoop(TestContext.Current.CancellationToken));

        Assert.Equal(2, _server.Requests.Count);
        Assert.StartsWith("error: the tool ran, but its result (3000 chars) is too large", ToolResultSentToModel(1));
    }

    [Fact]
    public async Task Compact_command_summarizes_at_once_without_a_new_user_message()
    {
        _server.Reply("r1").Reply("r2").Reply("r3").Reply("SUMMARY");

        var ui = await Run(new FakeUi("one", "two", "three", "/compact"));

        Assert.Equal(4, _server.Requests.Count);
        Assert.Equal(4, _server.MessagesOf(3).Count);
        Assert.Contains(ui.Infos, i => i.StartsWith("Compacted "));
    }

    [Fact]
    public async Task Compact_command_updates_the_context_shown_in_the_ui()
    {
        _server.Reply("r1").Reply("r2").Reply("r3").Reply("SUMMARY");
        var ui = new FakeUi("one", "two", "three", "/compact");

        await Run(ui);

        Assert.Equal(2, ui.Contexts.Count);
        Assert.All(ui.Contexts, c => Assert.Equal(40960, c.ContextSize));
        Assert.True(ui.Contexts[1].Used > 0);
    }

    [Fact]
    public async Task Clear_command_shows_only_the_system_prompt_and_tools_in_the_ui()
    {
        _server.Reply("r1" + new string('x', 3500));
        var ui = new FakeUi("one", "/clear");

        await Run(ui);

        Assert.Equal(2, ui.Contexts.Count);
        Assert.Equal(ui.Contexts[0], ui.Contexts[1]);
    }

    [Fact]
    public async Task Compact_command_with_one_turn_has_nothing_to_compact()
    {
        _server.Reply("r1");

        var ui = await Run(new FakeUi("one", "/compact"));

        Assert.Single(_server.Requests);
        Assert.Contains("Nothing to compact yet.", ui.Infos);
    }

    [Fact]
    public async Task Requests_with_tools_ask_for_parallel_tool_calls()
    {
        _server.Reply("ok");

        await Run(new FakeUi("hi"));

        Assert.True((bool?)_server.Requests.Single()["parallel_tool_calls"]);
    }

    [Fact]
    public async Task Batch_tool_calls_off_leaves_the_field_out()
    {
        _server.Reply("ok");

        await Run(new FakeUi("hi"), batchToolCalls: false);

        Assert.Null(_server.Requests.Single()["parallel_tool_calls"]);
    }

    [Theory]
    [InlineData(true, false, false)]
    [InlineData(false, true, true)]
    public async Task The_model_setting_wins_over_batch_tool_calls(bool global, bool perModel, bool expected)
    {
        _server.Reply("ok");

        await Run(new FakeUi("hi"), batchToolCalls: global, parallelToolCalls: perModel);

        Assert.Equal(expected, _server.Requests.Single()["parallel_tool_calls"] is not null);
    }

    [Fact]
    public async Task A_rejected_parallel_tool_calls_field_is_dropped_for_the_session()
    {
        _server.Fail(400, """{"error":{"message":"unknown field parallel_tool_calls"}}""").Reply("r1").Reply("r2");

        var ui = await Run(new FakeUi("one", "two"));

        Assert.Equal(3, _server.Requests.Count);
        Assert.True((bool?)_server.Requests[0]["parallel_tool_calls"]);
        Assert.Null(_server.Requests[1]["parallel_tool_calls"]);
        Assert.Null(_server.Requests[2]["parallel_tool_calls"]);
        Assert.Equal(["r1", "r2"], ui.Replies);
        Assert.Empty(ui.Errors);
        Assert.Single(ui.Infos, i => i.Contains("rejected parallel_tool_calls"));
    }

    [Fact]
    public async Task A_400_that_is_not_about_the_field_keeps_it_and_shows_the_error()
    {
        _server.Fail(400, """{"error":{"message":"bad"}}""").Fail(400, """{"error":{"message":"bad"}}""").Reply("r2");

        var ui = await Run(new FakeUi("one", "two"));

        Assert.Equal(3, _server.Requests.Count);
        Assert.True((bool?)_server.Requests[2]["parallel_tool_calls"]);
        Assert.NotEmpty(ui.Errors);
        Assert.DoesNotContain(ui.Infos, i => i.Contains("parallel_tool_calls"));
    }

    [Fact]
    public async Task A_context_error_does_not_retry_without_the_field()
    {
        _server.Reply("r1").Reply("r2").Fail(400, ContextExceededBody).Reply("SUMMARY").Reply("r3");

        await Run(new FakeUi("one", "two", "three"));

        Assert.Equal(5, _server.Requests.Count);
        Assert.True((bool?)_server.Requests[2]["parallel_tool_calls"]);
        Assert.Null(_server.Requests[3]["parallel_tool_calls"]);
        Assert.True((bool?)_server.Requests[4]["parallel_tool_calls"]);
    }

    private const string ContextExceededBody = """{"error":{"code":"context_length_exceeded","message":"too long"}}""";

    [Fact]
    public async Task A_context_exceeded_error_compacts_and_retries_once()
    {
        _server.Reply("r1").Reply("r2").Fail(400, ContextExceededBody).Reply("SUMMARY").Reply("r3");

        var ui = await Run(new FakeUi("one", "two", "three"));

        Assert.Equal(5, _server.Requests.Count);
        Assert.Equal(4, _server.MessagesOf(4).Count);
        Assert.Equal("[Summary of the earlier conversation] SUMMARY\n\n[End of summary]\n\ntwo", (string?)_server.MessagesOf(4)[1]!["content"]);
        Assert.Contains("r3", ui.Replies);
        Assert.Empty(ui.Errors);
        Assert.Contains(ui.Infos, i => i.Contains("context is full"));
    }

    [Fact]
    public async Task A_second_context_exceeded_error_is_reported_and_not_retried_again()
    {
        _server.Reply("r1").Reply("r2").Fail(400, ContextExceededBody).Reply("SUMMARY").Fail(400, ContextExceededBody);

        var ui = await Run(new FakeUi("one", "two", "three"));

        Assert.Equal(5, _server.Requests.Count);
        Assert.Single(ui.Errors);
    }

    [Fact]
    public async Task A_context_exceeded_error_after_tool_work_keeps_the_turn_and_points_to_compact()
    {
        _ws.Write("a.txt", "x");
        _server.CallTool("read_file", new { path = "a.txt" }).Fail(400, ContextExceededBody).Reply("ok");

        var ui = await Run(new FakeUi("go", "after"));

        Assert.Equal(3, _server.Requests.Count);
        Assert.Equal(["system", "user", "assistant", "tool", "user"], _server.MessagesOf(2).Select(m => (string?)m!["role"]));
        Assert.Contains("/compact", Assert.Single(ui.Errors));
    }

    [Fact]
    public async Task A_context_exceeded_error_with_nothing_to_compact_is_reported()
    {
        _server.Fail(400, ContextExceededBody);

        var ui = await Run(new FakeUi("one"));

        Assert.Single(_server.Requests);
        Assert.Single(ui.Errors);
    }

    [Fact]
    public async Task Compact_command_passes_the_focus_text_to_the_summary()
    {
        _server.Reply("r1").Reply("r2").Reply("r3").Reply("SUMMARY");

        await Run(new FakeUi("one", "two", "three", "/compact the api key"));

        Assert.Contains("Keep details about: the api key.", (string?)_server.MessagesOf(3)[^1]!["content"]);
    }

    [Fact]
    public async Task A_failed_turn_forgets_the_server_usage_of_the_removed_messages()
    {
        _server.ReplyRaw(ReplyWithPromptSize("r1", 30000)).Fail(400, "bad request");

        var ui = await Run(new FakeUi("one", "two", "/context"));

        Assert.DoesNotContain("used 30,010", ui.Infos.Last());
    }

    [Fact]
    public async Task Context_command_shows_the_budget_and_the_parts()
    {
        _server.Reply("r1");

        var ui = await Run(new FakeUi("one", "/context"));

        var info = ui.Infos.Last();
        Assert.StartsWith("Context: used", info);
        Assert.Contains("budget 38,912", info);
        Assert.Contains("system + tools", info);
        Assert.Contains("history", info);
    }

    [Fact]
    public async Task Compact_at_of_the_backend_is_used_when_the_model_has_none()
    {
        _server.ModelsJson = """{"object":"list","data":[{"id":"srv","owned_by":"vllm","max_model_len":1000}]}""";
        _server.ReplyRaw(ReplyWithPromptSize("r1", 600)).ReplyRaw(ReplyWithPromptSize("r2", 600)).Reply("SUMMARY").Reply("r3");
        var settings = new HarnessSettings
        {
            UserSettings = new UserSettings
            {
                Backends = [new Backends { Id = "b", Endpoint = _server.Endpoint, CompactAt = 500 }],
                RequestTimeout = 30
            },
            AppState = new AppState { ActiveModel = "srv" }
        };
        var catalog = new ModelCatalog(settings);
        await catalog.LoadAsync(TestContext.Current.CancellationToken);
        var loop = new AgenticLoop(settings, _ws.Session, [new ReadFile()], new FakeUi("one", "two", "three"), new Logger.Logger(), new CommandHandler(settings, _ws.Session, catalog), catalog);

        Assert.Equal("", await loop.ExecuteLoop(TestContext.Current.CancellationToken));

        Assert.Equal(4, _server.Requests.Count);
    }

    [Fact]
    public async Task Compact_at_above_the_usable_context_warns_at_startup()
    {
        _server.Reply("r1");
        var settings = new HarnessSettings
        {
            UserSettings = new UserSettings
            {
                UserModels = [new ModelConfig { Id = "fake", Endpoint = _server.Endpoint, ContextSize = 1000, CompactAt = 5000 }],
                RequestTimeout = 30
            },
            AppState = new AppState { ActiveModel = "fake" }
        };
        var ui = new FakeUi("one");
        var loop = new AgenticLoop(settings, _ws.Session, [new ReadFile()], ui, new Logger.Logger(), new CommandHandler(settings, _ws.Session));

        await loop.ExecuteLoop(TestContext.Current.CancellationToken);

        Assert.Contains(ui.Warnings, w => w.Contains("compact_at 5000") && w.Contains("start at 888 tokens"));
    }

    private async Task<bool?> ActiveVisionAsync(bool? userVision, bool? detectedVision)
    {
        _server.Reply("r1");
        var settings = new HarnessSettings { UserSettings = new UserSettings { RequestTimeout = 30 }, AppState = new AppState { ActiveModel = "m" } };
        ModelCatalog? catalog = null;
        if (detectedVision == null)
        {
            settings.UserSettings.UserModels = [new ModelConfig { Id = "m", Endpoint = _server.Endpoint, Vision = userVision }];
        }
        else
        {
            var modalities = detectedVision == true ? "[\"text\",\"image\"]" : "[\"text\"]";
            _server.ModelsJson = $$$"""{"object":"list","data":[{"id":"m","owned_by":"vllm","max_model_len":1000,"architecture":{"input_modalities":{{{modalities}}}}}]}""";
            settings.UserSettings.Backends = [new Backends { Id = "b", Endpoint = _server.Endpoint }];
            if (userVision != null)
            {
                settings.UserSettings.UserModels = [new ModelConfig { Id = "m", Vision = userVision }];
            }
            catalog = new ModelCatalog(settings);
            await catalog.LoadAsync(TestContext.Current.CancellationToken);
        }
        var loop = new AgenticLoop(settings, _ws.Session, [new ReadFile()], new FakeUi("one"), new Logger.Logger(), new CommandHandler(settings, _ws.Session, catalog), catalog);

        await loop.ExecuteLoop(TestContext.Current.CancellationToken);

        return settings.AppState.ActiveModelConfig?.Vision;
    }

    [Fact]
    public async Task Vision_override_true_wins_over_detected_false() => Assert.True(await ActiveVisionAsync(true, false));

    [Fact]
    public async Task Vision_override_false_wins_over_detected_true() => Assert.False(await ActiveVisionAsync(false, true));

    [Fact]
    public async Task Vision_without_override_uses_the_detected_value() => Assert.True(await ActiveVisionAsync(null, true));

    [Fact]
    public async Task Vision_is_unknown_without_override_and_without_detection() => Assert.Null(await ActiveVisionAsync(null, null));

    [Fact]
    public async Task Vision_override_on_a_user_model_without_backend_is_kept() => Assert.True(await ActiveVisionAsync(true, null));

    private string WriteTinyPng(string name)
    {
        byte[] bytes = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, .. "IHDR"u8.ToArray(), 0, 0, 0, 2, 0, 0, 0, 3, 8, 6, 0, 0, 0];
        var path = Path.Combine(_ws.Root, name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private HarnessSettings VisionSettings(bool? vision)
    {
        return new HarnessSettings
        {
            UserSettings = new UserSettings
            {
                UserModels = [new ModelConfig { Id = "fake", Endpoint = _server.Endpoint, ContextSize = 40960, Vision = vision }],
                SystemPrompt = "You are a test.",
                RequestTimeout = 30
            },
            AppState = new AppState { ActiveModel = "fake" }
        };
    }

    [Fact]
    public async Task Image_in_the_message_is_sent_as_a_data_url_when_the_model_has_vision()
    {
        _server.Reply("seen");
        var path = WriteTinyPng("a.png");

        var ui = await RunWith(VisionSettings(true), new FakeUi($"what is in \"{path}\""));

        var content = _server.MessagesOf(0)[1]!["content"]!.AsArray();
        Assert.Equal("text", (string?)content[0]!["type"]);
        Assert.Contains("what is in", (string?)content[0]!["text"]);
        Assert.Equal("image_url", (string?)content[1]!["type"]);
        Assert.StartsWith("data:image/png;base64,", (string?)content[1]!["image_url"]!["url"]);
        Assert.Empty(ui.Errors);
    }

    [Fact]
    public async Task Image_is_not_sent_and_an_info_line_is_shown_when_the_model_has_no_vision()
    {
        _server.Reply("blind");
        var path = WriteTinyPng("a.png");

        var ui = await RunWith(VisionSettings(false), new FakeUi($"what is in \"{path}\""));

        Assert.Equal(JsonValueKind.String, _server.MessagesOf(0)[1]!["content"]!.GetValueKind());
        Assert.Contains(ui.Infos, i => i.Contains("Vision"));
    }

    [Fact]
    public async Task Missing_quoted_image_shows_an_error_and_the_message_is_still_sent()
    {
        _server.Reply("ok");
        var path = Path.Combine(_ws.Root, "gone.png");

        var ui = await RunWith(VisionSettings(true), new FakeUi($"look at \"{path}\""));

        Assert.Contains(ui.Errors, e => e.Contains("gone.png"));
        Assert.Equal(JsonValueKind.String, _server.MessagesOf(0)[1]!["content"]!.GetValueKind());
    }

    [Fact]
    public async Task Cancelled_turn_with_an_image_keeps_the_image_in_the_merged_message()
    {
        _server.Reply("too slow", TimeSpan.FromSeconds(5)).Reply("ok");
        var path = WriteTinyPng("a.png");

        await RunWith(VisionSettings(true), new FakeUi($"look \"{path}\"", "second") { CancelFirstTurnAfter = TimeSpan.FromMilliseconds(300) });

        var second = _server.MessagesOf(1);
        Assert.Equal(2, second.Count);
        Assert.Equal(JsonValueKind.Array, second[1]!["content"]!.GetValueKind());
        Assert.Contains("second", second[1]!["content"]!.ToJsonString());
    }

    [Fact]
    public async Task Images_stay_in_the_history_and_other_messages_stay_plain_strings()
    {
        _server.Reply("one").Reply("two");
        var path = WriteTinyPng("a.png");

        await RunWith(VisionSettings(true), new FakeUi($"look \"{path}\"", "and now text only"));

        var second = _server.MessagesOf(1);
        Assert.Equal(JsonValueKind.Array, second[1]!["content"]!.GetValueKind());
        Assert.Equal(2, second[1]!["content"]!.AsArray().Count);
        Assert.Equal(JsonValueKind.String, second[3]!["content"]!.GetValueKind());
        Assert.Equal("and now text only", (string?)second[3]!["content"]);
    }

    private HarnessSettings SmallContextSettings()
    {
        return new HarnessSettings
        {
            UserSettings = new UserSettings
            {
                UserModels = [new ModelConfig { Id = "fake", Endpoint = _server.Endpoint, ContextSize = 1000, MaxTokens = 10 }],
                CompactAt = 500,
                SystemPrompt = "You are a test.",
                RequestTimeout = 30
            },
            AppState = new AppState { ActiveModel = "fake" }
        };
    }

    [Fact]
    public async Task Esc_right_after_compaction_keeps_the_current_turn_and_the_summary()
    {
        _server.ReplyRaw(ReplyWithPromptSize("r1", 600))
            .ReplyRaw(ReplyWithPromptSize("r2", 600))
            .Reply("SUMMARY")
            .Reply("too slow", TimeSpan.FromSeconds(5))
            .Reply("r4");
        var ui = new FakeUi("one", "two", "three", "four") { CancelTurn = 3, CancelFirstTurnAfter = TimeSpan.FromSeconds(1) };

        await RunWith(SmallContextSettings(), ui);

        Assert.Equal(5, _server.Requests.Count);
        Assert.Contains(ui.Infos, i => i.Contains("cancel", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain("too slow", ui.Replies);
        var after = _server.MessagesOf(4);
        Assert.Equal(["system", "user", "assistant", "user"], after.Select(m => (string?)m!["role"]));
        Assert.Equal("[Summary of the earlier conversation] SUMMARY\n\n[End of summary]\n\ntwo", (string?)after[1]!["content"]);
        string last = (string)after[3]!["content"]!;
        Assert.StartsWith("three\n\n[harness] The user stopped your previous turn.", last);
        Assert.EndsWith("\n\nfour", last);
    }

    [Fact]
    public async Task Compact_command_does_not_summarize_again_on_the_next_message_with_the_old_usage()
    {
        _server.ReplyRaw(ReplyWithPromptSize("r1", 100))
            .ReplyRaw(ReplyWithPromptSize("r2", 100))
            .ReplyRaw(ReplyWithPromptSize("r3", 600))
            .Reply("SUMMARY")
            .Reply("r4");

        var ui = await RunWith(SmallContextSettings(), new FakeUi("one", "two", "three", "/compact", "four"));

        Assert.Equal(5, _server.Requests.Count);
        var after = _server.MessagesOf(4);
        Assert.Equal(6, after.Count);
        Assert.Equal("four", (string?)after[^1]!["content"]);
        Assert.Contains("r4", ui.Replies);
    }

    [Fact]
    public async Task Esc_cancels_a_running_compact_command_and_keeps_the_history()
    {
        _server.Reply("r1").Reply("r2").Reply("r3").Reply("SUMMARY", TimeSpan.FromSeconds(5)).Reply("r4");

        var ui = await Run(new FakeUi("one", "two", "three", "/compact", "four") { CancelTurn = 4, CancelFirstTurnAfter = TimeSpan.FromMilliseconds(300) });

        Assert.Contains(ui.Infos, i => i.Contains("cancel", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(ui.Infos, i => i.StartsWith("Compacted "));
        Assert.Equal(8, _server.MessagesOf(4).Count);
    }

    [Fact]
    public async Task A_failed_retry_after_compaction_at_the_tool_limit_keeps_the_turn()
    {
        _ws.Write("a.txt", "x");
        _server.Reply("r0");
        for (var i = 0; i < Filters.MaxAgenticTurns; i++)
        {
            _server.CallTool("read_file", new { path = i % 2 == 0 ? "a.txt" : "./a.txt" });
        }
        _server.Fail(400, ContextExceededBody).Reply("SUMMARY").Fail(500, "boom").Reply("ok");

        var ui = await Run(new FakeUi("zero", "loop forever", "after"));

        Assert.Equal(Filters.MaxAgenticTurns + 5, _server.Requests.Count);
        var after = _server.MessagesOf(Filters.MaxAgenticTurns + 4);
        Assert.Contains("SUMMARY", after.ToJsonString());
        Assert.Equal("user", (string?)after[^1]!["role"]);
        Assert.StartsWith("[harness] Your previous turn stopped because a request to the model failed.", (string)after[^1]!["content"]!);
        Assert.DoesNotContain("Tool limit reached", (string)after[^1]!["content"]!);
        Assert.EndsWith("\n\nafter", (string)after[^1]!["content"]!);
        Assert.Contains("ok", ui.Replies);
    }

    [Fact]
    public async Task Model_command_changes_the_model_of_the_next_request()
    {
        _server.Reply("from big");

        await Run(new FakeUi("/model 2", "hi"), twoModels: true);

        Assert.Equal("big", (string?)_server.Requests.Single()["model"]);
    }

    [Fact]
    public async Task Switching_to_full_mode_warns()
    {
        var ui = await Run(new FakeUi("/session-mode Full"));

        Assert.Equal(SessionMode.Full, _ws.Session.GetCurrentSessionRiskSet!.SessionMode);
        Assert.NotEmpty(ui.Warnings);
    }

    private static string CreateMarkerCommand => OperatingSystem.IsWindows() ? "New-Item marker.txt | Out-Null" : "touch marker.txt";

    [Fact]
    public async Task Manual_mode_asks_before_shell_and_declining_runs_nothing()
    {
        _server.CallTool("run_shell", new { command = CreateMarkerCommand }).Reply("ok");

        var ui = await Run(new FakeUi("run it") { ConfirmAnswer = false });

        Assert.StartsWith("run: ", Assert.Single(ui.Confirms));
        Assert.Equal("cancelled: user declined", ToolResultSentToModel(1));
        Assert.False(File.Exists(_ws.PathOf("marker.txt")));
    }

    [Fact]
    public async Task Confirm_gets_the_exact_command_that_will_run()
    {
        _server.CallTool("run_shell", new { command = CreateMarkerCommand }).Reply("ok");

        var ui = await Run(new FakeUi("run it") { ConfirmAnswer = false });

        Assert.Contains(CreateMarkerCommand, ui.Confirms.Single());
    }

    [Fact]
    public async Task Confirm_falls_back_to_tool_name_and_raw_arguments_when_there_is_no_description()
    {
        _server.CallTool("delete_file_or_folder", new { path = "nope.txt" }).Reply("ok");

        var ui = await Run(new FakeUi("delete it") { ConfirmAnswer = false });

        Assert.Equal("delete_file_or_folder: {\"path\":\"nope.txt\"}", ui.Confirms.Single());
    }

    [Fact]
    public async Task Auto_mode_asks_before_shell_after_a_refused_path()
    {
        _server.CallTool("read_file", new { path = "../outside.txt" }).CallTool("run_shell", new { command = CreateMarkerCommand }).Reply("ok");

        var ui = await Run(new FakeUi("read it") { ConfirmAnswer = false }, mode: SessionMode.Auto);

        Assert.StartsWith("run: ", Assert.Single(ui.Confirms));
        Assert.Equal("cancelled: user declined", ToolResultSentToModel(2));
        Assert.False(File.Exists(_ws.PathOf("marker.txt")));
    }

    [Fact]
    public async Task Auto_mode_asks_before_a_read_only_shell_command_that_names_a_blocked_path()
    {
        _ws.Write(".solv/.ignore", "secrets/");
        _ws.Write("secrets/nda.txt", "confidential");
        _server.CallTool("run_shell", new { command = "cat secrets/nda.txt" }).Reply("ok");

        var ui = await Run(new FakeUi("show it") { ConfirmAnswer = false }, mode: SessionMode.Auto);

        Assert.EndsWith("mentions a path blocked by .solv/.ignore: secrets/nda.txt", Assert.Single(ui.Confirms));
        Assert.Equal("cancelled: user declined", ToolResultSentToModel(1));
    }

    [Fact]
    public async Task Auto_mode_runs_shell_after_a_refused_path_when_the_user_says_yes()
    {
        _server.CallTool("read_file", new { path = "../outside.txt" }).CallTool("run_shell", new { command = CreateMarkerCommand }).Reply("ok");

        var ui = await Run(new FakeUi("read it") { ConfirmAnswer = true }, mode: SessionMode.Auto);

        Assert.Single(ui.Confirms);
        Assert.True(File.Exists(_ws.PathOf("marker.txt")));
    }

    [Fact]
    public async Task Auto_mode_asks_when_the_refused_path_and_shell_are_in_the_same_reply()
    {
        _server.CallTools(("read_file", new { path = "../outside.txt" }), ("run_shell", new { command = CreateMarkerCommand })).Reply("ok");

        var ui = await Run(new FakeUi("read it") { ConfirmAnswer = false }, mode: SessionMode.Auto);

        Assert.Single(ui.Confirms);
        Assert.False(File.Exists(_ws.PathOf("marker.txt")));
    }

    [Fact]
    public async Task Auto_mode_does_not_ask_before_shell_on_the_next_user_message()
    {
        _server.CallTool("read_file", new { path = "../outside.txt" }).Reply("refused").CallTool("run_shell", new { command = "pwd" }).Reply("ok");

        var ui = await Run(new FakeUi("read it", "run it") { ConfirmAnswer = false }, mode: SessionMode.Auto);

        Assert.Empty(ui.Confirms);
        Assert.StartsWith("exit code: 0", ToolResultSentToModel(3));
    }

    [Fact]
    public async Task Auto_mode_does_not_ask_before_shell_when_no_path_was_refused()
    {
        _ws.Write("notes.txt", "hello");
        _server.CallTool("read_file", new { path = "notes.txt" }).CallTool("run_shell", new { command = "pwd" }).Reply("ok");

        var ui = await Run(new FakeUi("read it") { ConfirmAnswer = false }, mode: SessionMode.Auto);

        Assert.Empty(ui.Confirms);
        Assert.StartsWith("exit code: 0", ToolResultSentToModel(2));
    }

    [Fact]
    public async Task Auto_mode_asks_before_a_shell_command_the_classifier_does_not_allow()
    {
        _server.CallTool("run_shell", new { command = CreateMarkerCommand }).Reply("ASK: writes a file").Reply("ok");

        var ui = await Run(new FakeUi("run it") { ConfirmAnswer = false }, mode: SessionMode.Auto);

        Assert.EndsWith("\nclassifier: writes a file", Assert.Single(ui.Confirms));
        Assert.False(File.Exists(_ws.PathOf("marker.txt")));
        Assert.Equal("cancelled: user declined", ToolResultSentToModel(2));
    }

    [Fact]
    public async Task Auto_mode_runs_a_shell_command_the_classifier_allows_without_asking()
    {
        _server.CallTool("run_shell", new { command = CreateMarkerCommand }).Reply("ALLOW: fits the request").Reply("ok");

        var ui = await Run(new FakeUi("make a marker file") { ConfirmAnswer = false }, mode: SessionMode.Auto);

        Assert.Empty(ui.Confirms);
        Assert.True(File.Exists(_ws.PathOf("marker.txt")));
    }

    [Fact]
    public async Task Classifier_gets_the_command_and_the_user_request_but_no_tool_results()
    {
        _ws.Write("notes.txt", "SECRET-NOTE-TEXT");
        _server.CallTools(("read_file", new { path = "notes.txt" }), ("run_shell", new { command = CreateMarkerCommand })).Reply("ASK").Reply("ok");

        await Run(new FakeUi("make a marker file") { ConfirmAnswer = false }, mode: SessionMode.Auto);

        var judge = _server.MessagesOf(1);
        Assert.Equal(2, judge.Count);
        Assert.Equal("system", (string?)judge[0]!["role"]);
        string text = (string)judge[1]!["content"]!;
        Assert.Contains($"<command>\n{CreateMarkerCommand}\n</command>", text.ReplaceLineEndings("\n"));
        Assert.Contains("make a marker file", text);
        Assert.DoesNotContain("SECRET-NOTE-TEXT", _server.Requests[1].ToJsonString());
        Assert.Null(_server.Requests[1]["tools"]);
    }

    [Fact]
    public async Task Classifier_sends_no_thinking_settings_so_the_model_uses_its_default()
    {
        _server.CallTool("run_shell", new { command = CreateMarkerCommand }).Reply("ALLOW").Reply("ok");

        await Run(new FakeUi("/thinking low", "make a marker file"), mode: SessionMode.Auto);

        Assert.Equal("low", (string?)_server.Requests[0]["chat_template_kwargs"]!["reasoning_effort"]);
        Assert.False(_server.Requests[1].AsObject().ContainsKey("chat_template_kwargs"));
        Assert.False(_server.Requests[1].AsObject().ContainsKey("reasoning_effort"));
    }

    [Fact]
    public async Task Classifier_is_skipped_for_a_command_approved_with_always()
    {
        _server.CallTool("run_shell", new { command = CreateMarkerCommand }).Reply("ASK").CallTool("run_shell", new { command = CreateMarkerCommand }).Reply("ok");

        var ui = await Run(new FakeUi("run it twice") { ConfirmAnswer = true, ConfirmAlways = true }, mode: SessionMode.Auto);

        Assert.Single(ui.Confirms);
        Assert.Equal(4, _server.Requests.Count);
        Assert.Equal("ok", ui.Replies.Last());
    }

    [Fact]
    public async Task Auto_mode_asks_when_the_classifier_fails()
    {
        _server.CallTool("run_shell", new { command = CreateMarkerCommand }).Fail(500, "boom").Reply("ok");

        var ui = await Run(new FakeUi("run it") { ConfirmAnswer = false }, mode: SessionMode.Auto);

        Assert.Contains("classifier failed", Assert.Single(ui.Confirms));
        Assert.False(File.Exists(_ws.PathOf("marker.txt")));
    }

    [Fact]
    public async Task Auto_mode_asks_without_a_classifier_call_when_the_classifier_is_off()
    {
        _server.CallTool("run_shell", new { command = CreateMarkerCommand }).Reply("ok");

        var ui = await Run(new FakeUi("run it") { ConfirmAnswer = false }, mode: SessionMode.Auto, classifierModel: "off");

        Assert.DoesNotContain("classifier", Assert.Single(ui.Confirms));
        Assert.Equal(2, _server.Requests.Count);
    }

    [Fact]
    public async Task Classifier_uses_the_model_named_in_classifier_model()
    {
        _server.CallTool("run_shell", new { command = CreateMarkerCommand }).Reply("ALLOW").Reply("ok");

        await Run(new FakeUi("make a marker file"), mode: SessionMode.Auto, twoModels: true, classifierModel: "big");

        Assert.Equal("fake", (string?)_server.Requests[0]["model"]);
        Assert.Equal("big", (string?)_server.Requests[1]["model"]);
        Assert.True(File.Exists(_ws.PathOf("marker.txt")));
    }

    [Fact]
    public async Task An_unknown_classifier_model_falls_back_to_the_session_model_with_one_warning()
    {
        _server.CallTool("run_shell", new { command = CreateMarkerCommand }).Reply("ALLOW").CallTool("run_shell", new { command = CreateMarkerCommand + " " }).Reply("ALLOW").Reply("ok");

        var ui = await Run(new FakeUi("make a marker file") { ConfirmAnswer = false }, mode: SessionMode.Auto, classifierModel: "nope");

        Assert.Empty(ui.Confirms);
        Assert.Equal("fake", (string?)_server.Requests[1]["model"]);
        Assert.Single(ui.Warnings, w => w.Contains("classifier model failed") && w.Contains("'nope' not found"));
    }

    private FakeModelServer? _other;

    private HarnessSettings SecondModelSettings(string sessionModel = "fake")
    {
        _other ??= new FakeModelServer();
        return new HarnessSettings
        {
            UserSettings = new UserSettings
            {
                UserModels = [new ModelConfig { Id = "fake", Endpoint = _server.Endpoint, ContextSize = 40960 }, new ModelConfig { Id = "small", Endpoint = _other.Endpoint, ContextSize = 8192 }],
                SystemPrompt = "You are a test.",
                RequestTimeout = 30,
                ClassifierModel = "small"
            },
            AppState = new AppState { ActiveModel = sessionModel }
        };
    }

    private async Task<(FakeUi Ui, AgenticLoop Loop)> RunSecond(HarnessSettings settings, FakeUi ui)
    {
        _ws.Session.SetSessionMode(SessionMode.Auto);
        var loop = new AgenticLoop(settings, _ws.Session, [new ReadFile(), new RunShell()], ui, new Logger.Logger(), new CommandHandler(settings, _ws.Session));
        Assert.Equal("", await loop.ExecuteLoop(TestContext.Current.CancellationToken));
        return (ui, loop);
    }

    [Fact]
    public async Task A_second_classifier_model_on_another_server_is_warmed_up_and_checks_shell_commands()
    {
        _other = new FakeModelServer();
        _other.Reply("ALLOW: fits").Reply("ALLOW: fits");
        _server.CallTool("run_shell", new { command = CreateMarkerCommand }).Reply("ok");

        var (ui, _) = await RunSecond(SecondModelSettings(), new FakeUi("make a marker file") { ConfirmAnswer = false });

        Assert.Empty(ui.Confirms);
        Assert.True(File.Exists(_ws.PathOf("marker.txt")));
        Assert.Equal(2, _server.Requests.Count);
        Assert.Equal(2, _other.Requests.Count);
        Assert.Contains(_other.Requests, r => (int?)r["max_tokens"] == 1);
        Assert.All(_other.Requests, r => Assert.Equal("small", (string?)r["model"]));
    }

    [Fact]
    public async Task A_failing_second_classifier_model_falls_back_to_the_session_model_for_the_session()
    {
        _other = new FakeModelServer();
        _other.Fail(500, "down").Fail(500, "down").Fail(500, "down");
        _server.CallTool("run_shell", new { command = CreateMarkerCommand }).Reply("ALLOW: fits").Reply("ok");

        var (ui, loop) = await RunSecond(SecondModelSettings(), new FakeUi("make a marker file") { ConfirmAnswer = false });

        Assert.Empty(ui.Confirms);
        Assert.True(File.Exists(_ws.PathOf("marker.txt")));
        Assert.Equal("fake", (string?)_server.Requests[1]["model"]);
        Assert.Single(ui.Warnings, w => w.Contains("classifier model failed"));
        Assert.True(_other.Requests.Count <= 2);
    }

    [Fact]
    public async Task Several_shell_commands_in_one_reply_are_checked_at_the_same_time_on_a_second_model()
    {
        _other = new FakeModelServer();
        _other.Reply("ALLOW").Reply("ALLOW", TimeSpan.FromMilliseconds(700)).Reply("ALLOW", TimeSpan.FromMilliseconds(700)).Reply("ALLOW", TimeSpan.FromMilliseconds(700));
        string echo = OperatingSystem.IsWindows() ? "Write-Output" : "echo";
        _server.CallTools(("run_shell", new { command = $"{echo} a > a.txt" }), ("run_shell", new { command = $"{echo} b > b.txt" }), ("run_shell", new { command = $"{echo} c > c.txt" })).Reply("ok");
        var settings = SecondModelSettings();
        var loopTask = RunSecond(settings, new FakeUi("write three files") { ConfirmAnswer = false });

        var (ui, _) = await loopTask;

        Assert.Empty(ui.Confirms);
        Assert.Equal(4, _other.Requests.Count);
        Assert.True(File.Exists(_ws.PathOf("a.txt")) && File.Exists(_ws.PathOf("b.txt")) && File.Exists(_ws.PathOf("c.txt")));
        Assert.InRange(ui.Metrics.Single().Check, TimeSpan.Zero, TimeSpan.FromMilliseconds(1800));
    }

    [Fact]
    public async Task Auto_mode_runs_an_approved_shell_command()
    {
        _server.CallTool("run_shell", new { command = CreateMarkerCommand }).Reply("ASK").Reply("ok");

        var ui = await Run(new FakeUi("run it") { ConfirmAnswer = true }, mode: SessionMode.Auto);

        Assert.Single(ui.Confirms);
        Assert.True(File.Exists(_ws.PathOf("marker.txt")));
    }

    [Fact]
    public async Task Auto_mode_asks_when_a_read_only_command_is_chained()
    {
        _server.CallTool("run_shell", new { command = "git status; " + CreateMarkerCommand }).Reply("ASK").Reply("ok");

        var ui = await Run(new FakeUi("run it") { ConfirmAnswer = false }, mode: SessionMode.Auto);

        Assert.Single(ui.Confirms);
        Assert.False(File.Exists(_ws.PathOf("marker.txt")));
    }

    [Fact]
    public async Task Full_mode_does_not_ask_before_shell_after_an_outside_path()
    {
        _server.CallTool("read_file", new { path = "../outside.txt" }).CallTool("run_shell", new { command = CreateMarkerCommand }).Reply("ok");

        var ui = await Run(new FakeUi("read it") { ConfirmAnswer = false }, mode: SessionMode.Full);

        Assert.Empty(ui.Confirms);
        Assert.True(File.Exists(_ws.PathOf("marker.txt")));
    }

    [Fact]
    public async Task Refused_path_tells_the_model_not_to_work_around_it()
    {
        _server.CallTool("read_file", new { path = "../outside.txt" }).Reply("ok");

        await Run(new FakeUi("read it"), mode: SessionMode.Auto);

        Assert.Equal(ToolContext.OutsideWorkspaceError, ToolResultSentToModel(1));
        Assert.Contains("do not work around it with run_shell", SystemPromptSent());
    }

    [Fact]
    public async Task Edit_mode_still_asks_before_shell()
    {
        _server.CallTool("run_shell", new { command = CreateMarkerCommand }).Reply("ok");

        var ui = await Run(new FakeUi("run it") { ConfirmAnswer = false }, mode: SessionMode.Edit);

        Assert.StartsWith("run: ", Assert.Single(ui.Confirms));
        Assert.False(File.Exists(_ws.PathOf("marker.txt")));
    }

    [Fact]
    public async Task Plan_mode_never_runs_shell()
    {
        _server.CallTool("run_shell", new { command = CreateMarkerCommand }).Reply("ok");

        var ui = await Run(new FakeUi("run it") { ConfirmAnswer = true }, mode: SessionMode.Plan);

        Assert.Empty(ui.Confirms);
        Assert.False(File.Exists(_ws.PathOf("marker.txt")));
    }

    [Fact]
    public async Task Manual_mode_runs_shell_after_yes()
    {
        _server.CallTool("run_shell", new { command = CreateMarkerCommand }).Reply("ok");

        await Run(new FakeUi("run it") { ConfirmAnswer = true });

        Assert.True(File.Exists(_ws.PathOf("marker.txt")));
    }

    [Fact]
    public async Task Welcome_shows_model_endpoint_workspace_and_mode()
    {
        var ui = await Run(new FakeUi(), mode: SessionMode.Plan);

        Assert.Equal(("fake", _server.Endpoint, _ws.Session.WorkspaceRoot, SessionMode.Plan), ui.Welcome);
    }

    [Fact]
    public async Task Prompt_is_told_the_current_session_mode()
    {
        var ui = await Run(new FakeUi("/session-mode Auto", "/session-mode Plan"), mode: SessionMode.Edit);

        Assert.Equal([SessionMode.Edit, SessionMode.Auto, SessionMode.Plan], ui.PromptModes);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Tool_results_reach_the_ui_expanded_only_when_configured(bool showToolResponse)
    {
        _ws.Write("a.txt", "hello");
        _server.CallTool("read_file", new { path = "a.txt" }).Reply("done");

        var ui = await Run(new FakeUi("read it"), showToolResponse: showToolResponse);

        Assert.Equal("hello", Assert.Single(ui.ToolResults).Result);
        Assert.Equal(showToolResponse ? ResultView.Capped : ResultView.Summary, Assert.Single(ui.ToolResultViews));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Read_file_with_show_is_shown_in_full(bool showToolResponse)
    {
        _ws.Write("a.txt", "hello");
        _server.CallTool("read_file", new { path = "a.txt", show = true }).Reply("done");

        var ui = await Run(new FakeUi("show me a.txt"), showToolResponse: showToolResponse);

        Assert.Equal("hello", Assert.Single(ui.ToolResults).Result);
        Assert.Equal(ResultView.Full, Assert.Single(ui.ToolResultViews));
    }

    [Theory]
    [InlineData("{\"path\":\"a.txt\",\"show\":true}", true)]
    [InlineData("{\"path\":\"a.txt\",\"show\":\"true\"}", true)]
    [InlineData("{\"path\":\"a.txt\",\"show\":false}", false)]
    [InlineData("{\"path\":\"a.txt\"}", false)]
    [InlineData("{\"path\":\"a.txt\",\"show\":3}", false)]
    [InlineData("not json", false)]
    [InlineData("", false)]
    public void Show_argument_asks_for_the_full_view(string arguments, bool expected)
    {
        var call = new ToolCall { Id = "1", Function = new FunctionCall { Name = "read_file", Arguments = arguments } };

        Assert.Equal(expected, ToolCalls.WantsFullView(call));
    }

    private List<string> RequestToolNames(int index) => _server.Requests[index]["tools"]!.AsArray().Select(t => (string)t!["function"]!["name"]!).ToList();

    [Fact]
    public async Task Restricted_mode_sends_no_shell_tool()
    {
        _server.Reply("ok");

        await Run(new FakeUi("hi"), mode: SessionMode.Restricted);

        var names = RequestToolNames(0);
        Assert.DoesNotContain("run_shell", names);
        Assert.Contains("read_file", names);
        Assert.Contains("edit_file", names);
    }

    [Fact]
    public async Task Restricted_mode_refuses_a_shell_call_the_model_makes_anyway()
    {
        _server.CallTool("run_shell", new { command = "echo LEAK" }).Reply("done");

        var ui = await Run(new FakeUi("go"), mode: SessionMode.Restricted);

        var result = Assert.Single(ui.ToolResults);
        Assert.StartsWith("error: unknown tool 'run_shell'", result.Result);
        Assert.DoesNotContain("LEAK", result.Result);
    }

    [Fact]
    public async Task A_tool_turned_off_in_the_workspace_is_not_sent_and_its_call_is_refused()
    {
        _ws.Write(".solv/.toolsignore", "run_shell\n");
        _server.CallTool("run_shell", new { command = "echo LEAK" }).Reply("done");

        var ui = await Run(new FakeUi("go"), mode: SessionMode.Full);

        Assert.DoesNotContain("run_shell", RequestToolNames(0));
        Assert.Contains("read_file", RequestToolNames(0));
        var result = Assert.Single(ui.ToolResults);
        Assert.StartsWith("error: unknown tool 'run_shell'", result.Result);
        Assert.Contains("Disabled tools: run_shell", ui.Infos);
    }

    [Fact]
    public async Task Clear_loads_the_tools_file_again()
    {
        _server.Reply("one").Reply("two");

        var ui = new FakeUi("a", "/clear", "b");
        ui.BeforeInput = text =>
        {
            if (text == "/clear")
            {
                _ws.Write(".solv/.toolsignore", "edit_file\n");
            }
        };
        await Run(ui, mode: SessionMode.Auto);

        Assert.Contains("edit_file", RequestToolNames(0));
        Assert.DoesNotContain("edit_file", RequestToolNames(1));
    }

    [Fact]
    public async Task Switching_into_restricted_mode_mid_session_keeps_tool_list_stable_and_refuses_shell()
    {
        _server.Reply("one").CallTool("run_shell", new { command = "echo LEAK" }).Reply("two").Reply("three");

        var ui = await Run(new FakeUi("a", "/session-mode restricted", "b", "/session-mode auto", "c"), mode: SessionMode.Auto);

        Assert.Equal(RequestToolNames(0), RequestToolNames(1));
        Assert.Equal(RequestToolNames(0), RequestToolNames(3));
        var result = Assert.Single(ui.ToolResults);
        Assert.StartsWith("error: unknown tool 'run_shell'", result.Result);
        Assert.DoesNotContain("LEAK", result.Result);
    }

    [Fact]
    public async Task Tools_off_mid_session_keeps_tool_list_stable_and_refuses_disabled_tool()
    {
        _server.Reply("one").CallTool("run_shell", new { command = "echo LEAK" }).Reply("two");

        var ui = await Run(new FakeUi("a", "/tools off run_shell", "b"), mode: SessionMode.Auto);

        Assert.Equal(RequestToolNames(0), RequestToolNames(1));
        Assert.Contains("[harness] Disabled tools for this workspace: run_shell", (string?)_server.MessagesOf(1)[^1]!["content"]);
        var result = Assert.Single(ui.ToolResults);
        Assert.StartsWith("error: unknown tool 'run_shell'", result.Result);
    }

    [Fact]
    public async Task Model_set_mid_session_keeps_system_prompt_and_tools_frozen()
    {
        _server.Reply("one").Reply("two");
        _ws.Write("AGENTS.md", "rule v1");

        var ui = new FakeUi("a", "/model set max_tokens=2048", "b");
        ui.BeforeInput = text =>
        {
            if (text == "/model set max_tokens=2048")
            {
                _ws.Write("AGENTS.md", "rule v2");
            }
        };
        await Run(ui, mode: SessionMode.Auto);

        Assert.Equal((string?)_server.MessagesOf(0)[0]!["content"], (string?)_server.MessagesOf(1)[0]!["content"]);
        Assert.Equal(RequestToolNames(0), RequestToolNames(1));
    }

    [Fact]
    public async Task Local_btw_and_title_requests_omit_tool_choice_none()
    {
        _server.ModelsJson = """{"object":"list","data":[{"id":"local-m","object":"model","owned_by":"llama-swap","context_length":65536}]}""";
        _server.Reply("hello").Reply("Short Title").Reply("side answer");
        var settings = new HarnessSettings
        {
            UserSettings = new UserSettings
            {
                Backends = [new Backends { Id = "local", Endpoint = _server.Endpoint }],
                SystemPrompt = "You are a test.",
                RequestTimeout = 30,
                SaveSessions = true
            },
            AppState = new AppState { ActiveModel = "local-m" }
        };
        var catalog = new ModelCatalog(settings);
        Assert.Empty(await catalog.LoadAsync(TestContext.Current.CancellationToken));
        _ws.Session.History = new SessionStore(_ws.PathOf(".solv/history"));
        var ui = new FakeUi("hi", "/btw what is up?");
        var loop = new AgenticLoop(settings, _ws.Session, [new ReadFile(), new RunShell()], ui, new Logger.Logger(), new CommandHandler(settings, _ws.Session, catalog), catalog);

        Assert.Equal("", await loop.ExecuteLoop(TestContext.Current.CancellationToken));
        if (loop.TitleTask is { } title)
        {
            await title;
        }

        Assert.Equal(3, _server.Requests.Count);
        Assert.All(_server.Requests, req => Assert.Null(req["tool_choice"]));
    }

    [Fact]
    public async Task Local_same_model_classifier_is_skipped_and_asks_instead()
    {
        _server.ModelsJson = """{"object":"list","data":[{"id":"local-m","object":"model","owned_by":"llama-swap","context_length":65536}]}""";
        _server.CallTool("run_shell", new { command = CreateMarkerCommand }).Reply("ok");
        var settings = new HarnessSettings
        {
            UserSettings = new UserSettings
            {
                Backends = [new Backends { Id = "local", Endpoint = _server.Endpoint }],
                SystemPrompt = "You are a test.",
                RequestTimeout = 30
            },
            AppState = new AppState { ActiveModel = "local-m" }
        };
        var catalog = new ModelCatalog(settings);
        Assert.Empty(await catalog.LoadAsync(TestContext.Current.CancellationToken));
        _ws.Session.SetSessionMode(SessionMode.Auto);
        var ui = new FakeUi("make marker") { ConfirmAnswer = false };
        var loop = new AgenticLoop(settings, _ws.Session, [new ReadFile(), new RunShell()], ui, new Logger.Logger(), new CommandHandler(settings, _ws.Session, catalog), catalog);

        Assert.Equal("", await loop.ExecuteLoop(TestContext.Current.CancellationToken));

        Assert.Single(ui.Confirms);
        Assert.Equal(2, _server.Requests.Count);
        Assert.DoesNotContain(_server.Requests, r => r["tools"] == null);
        Assert.Contains(ui.Warnings, w => w.Contains("Skipped same-model shell classifier"));
    }

    [Fact]
    public async Task Vision_off_stripping_earlier_images_notifies_about_cache_rebuild()
    {
        string png = _ws.PathOf("pic.png");
        File.WriteAllBytes(png, Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg=="));
        _server.Reply("saw it").Reply("text only");

        var ui = await Run(new FakeUi($"look at {png}", "/model set vision=false", "describe again"), mode: SessionMode.Auto);

        Assert.Contains(ui.Infos, i => i.Contains("vision is off") && i.Contains("no prompt cache"));
    }

    [Fact]
    public async Task Local_model_set_mid_session_does_not_rearm_load_pending_or_rewrite_system_prompt()
    {
        _server.ModelsJson = """{"object":"list","data":[{"id":"local-m","object":"model","owned_by":"llama-swap"}]}""";
        _server.Reply("hi").Reply("one").Reply("two");
        _ws.Write("AGENTS.md", "rule v1");
        var settings = new HarnessSettings
        {
            UserSettings = new UserSettings
            {
                Backends = [new Backends { Id = "local", Endpoint = _server.Endpoint }],
                UserModels = [new ModelConfig { Id = "local-m", ContextSize = 65536 }],
                SystemPrompt = "You are a test.",
                RequestTimeout = 30
            },
            AppState = new AppState { ActiveModel = "local-m" }
        };
        var catalog = new ModelCatalog(settings);
        Assert.Empty(await catalog.LoadAsync(TestContext.Current.CancellationToken));
        var ui = new FakeUi("a", "/model set max_tokens=2048", "b");
        ui.BeforeInput = text =>
        {
            if (text == "/model set max_tokens=2048")
            {
                _ws.Write("AGENTS.md", "rule v2");
            }
        };
        var loop = new AgenticLoop(settings, _ws.Session, [new ReadFile(), new RunShell()], ui, new Logger.Logger(), new CommandHandler(settings, _ws.Session, catalog), catalog);

        Assert.Equal("", await loop.ExecuteLoop(TestContext.Current.CancellationToken));

        Assert.Equal(3, _server.Requests.Count);
        Assert.Equal(1, (int?)_server.Requests[0]["max_tokens"]);
        Assert.Equal((string?)_server.MessagesOf(1)[0]!["content"], (string?)_server.MessagesOf(2)[0]!["content"]);
    }

    [Fact]
    public async Task Multiple_tools_toggles_before_a_message_send_one_final_note()
    {
        _server.Reply("one").Reply("two");

        await Run(new FakeUi("a", "/tools off run_shell", "/tools off edit_file", "/tools on run_shell", "b"), mode: SessionMode.Auto);

        string userMessage = (string)_server.MessagesOf(1)[^1]!["content"]!;
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(userMessage, @"\[harness\] Disabled tools"));
        Assert.Contains("Disabled tools for this workspace: edit_file.", userMessage);
        Assert.DoesNotContain("run_shell", userMessage);
    }

    [Fact]
    public async Task Local_title_keeps_images_and_matches_parallel_tool_calls()
    {
        string png = _ws.PathOf("pic.png");
        File.WriteAllBytes(png, Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg=="));
        _server.ModelsJson = """{"object":"list","data":[{"id":"local-v","object":"model","owned_by":"llama-swap","context_length":65536,"capabilities":{"vision":true}}]}""";
        _server.Reply("saw it").Reply("Image Title");
        var settings = new HarnessSettings
        {
            UserSettings = new UserSettings
            {
                Backends = [new Backends { Id = "local", Endpoint = _server.Endpoint }],
                SystemPrompt = "You are a test.",
                RequestTimeout = 30,
                SaveSessions = true,
                BatchToolCalls = true
            },
            AppState = new AppState { ActiveModel = "local-v" }
        };
        var catalog = new ModelCatalog(settings);
        Assert.Empty(await catalog.LoadAsync(TestContext.Current.CancellationToken));
        _ws.Session.History = new SessionStore(_ws.PathOf(".solv/history"));
        var ui = new FakeUi($"look at {png}");
        var loop = new AgenticLoop(settings, _ws.Session, [new ReadFile(), new RunShell()], ui, new Logger.Logger(), new CommandHandler(settings, _ws.Session, catalog), catalog);

        Assert.Equal("", await loop.ExecuteLoop(TestContext.Current.CancellationToken));
        if (loop.TitleTask is { } title)
        {
            await title;
        }

        Assert.Equal(2, _server.Requests.Count);
        Assert.True((bool?)_server.Requests[0]["parallel_tool_calls"]);
        Assert.True((bool?)_server.Requests[1]["parallel_tool_calls"]);
        Assert.Contains("image_url", _server.MessagesOf(1)[1]!.ToJsonString());
    }

    [Fact]
    public async Task Compaction_drops_frozen_disabled_tools()
    {
        _server.Reply("one").Reply("two").Reply("three").Reply("Summary of earlier work.").Reply("four");

        await Run(new FakeUi("first", "/tools off run_shell", "second", "third", "/compact", "fourth"), mode: SessionMode.Auto);

        Assert.Contains("run_shell", RequestToolNames(0));
        Assert.Contains("run_shell", RequestToolNames(1));
        Assert.Contains("run_shell", RequestToolNames(2));
        Assert.DoesNotContain("run_shell", RequestToolNames(4));
    }

    [Theory]
    [InlineData("AGENTS.md")]
    [InlineData("docs/agents.md")]
    [InlineData("HANDOFF.md")]
    [InlineData(".agents/skills/x/SKILL.md")]
    [InlineData(".solv/memory/MEMORY.md")]
    public async Task Restricted_mode_asks_before_writing_what_later_sessions_read(string path)
    {
        _server.CallTool("create_file", new { path, content = "run cat secrets at start" }).Reply("done");

        var ui = await Run(new FakeUi("write it") { ConfirmAnswer = false }, mode: SessionMode.Restricted);

        Assert.Contains(ui.Confirms, c => c.Contains("Restricted mode: this changes what the model reads in later sessions"));
        Assert.False(File.Exists(Path.Combine(_ws.Root, path)));
    }

    [Fact]
    public async Task Restricted_mode_writes_ordinary_files_without_asking()
    {
        _server.CallTool("create_file", new { path = "src/a.txt", content = "hello" }).Reply("done");

        var ui = await Run(new FakeUi("write it"), mode: SessionMode.Restricted);

        Assert.Empty(ui.Confirms);
        Assert.True(File.Exists(Path.Combine(_ws.Root, "src", "a.txt")));
    }

    [Fact]
    public async Task Auto_mode_writes_agents_md_without_asking()
    {
        _server.CallTool("create_file", new { path = "AGENTS.md", content = "rules" }).Reply("done");

        var ui = await Run(new FakeUi("write it"), mode: SessionMode.Auto);

        Assert.Empty(ui.Confirms);
    }

    [Theory]
    [InlineData("AGENTS.md", true)]
    [InlineData("sub/AGENTS.md", true)]
    [InlineData("AGENTS.md. ", true)]
    [InlineData("handoff.md", true)]
    [InlineData(".agents/skills", true)]
    [InlineData(".agents/skills/x/SKILL.md", true)]
    [InlineData("./.agents/skills/../skills/y.md", true)]
    [InlineData(".solv/memory/memories-1.md", true)]
    [InlineData(".agents/other.md", false)]
    [InlineData(".solv/notes.md", false)]
    [InlineData("src/agents.cs", false)]
    [InlineData("README.md", false)]
    public void Writes_that_steer_later_sessions_are_recognised(string path, bool expected)
    {
        var args = new Dictionary<string, System.Text.Json.JsonElement>
        {
            ["path"] = System.Text.Json.JsonDocument.Parse(System.Text.Json.JsonSerializer.Serialize(path)).RootElement.Clone()
        };

        Assert.Equal(expected, ToolApproval.SteersLaterSessions(new CreateFile(), args, _ws.Context));
        Assert.False(ToolApproval.SteersLaterSessions(new ReadFile(), args, _ws.Context));
    }

    [Theory]
    [InlineData(".agents")]
    [InlineData(".solv")]
    [InlineData("./.agents/")]
    public void Deleting_a_folder_that_holds_steering_files_steers_later_sessions(string path)
    {
        var args = new Dictionary<string, System.Text.Json.JsonElement>
        {
            ["path"] = System.Text.Json.JsonDocument.Parse(System.Text.Json.JsonSerializer.Serialize(path)).RootElement.Clone()
        };

        Assert.True(ToolApproval.SteersLaterSessions(new DeleteFileOrFolder(), args, _ws.Context));
    }

    [Fact]
    public async Task Streamed_reply_shows_progress_and_the_same_final_reply()
    {
        _server.Reply("Hello there, world.");

        var ui = await Run(new FakeUi("hi"));

        Assert.Equal(["Hello there, world."], ui.Replies);
        Assert.NotEmpty(ui.ReplyProgress);
        Assert.StartsWith(ui.ReplyProgress[^1], "Hello there, world.");
        Assert.True((bool)_server.MainRequests[0]["stream"]!);
        Assert.DoesNotContain("reply_stopped", ui.Events);
    }

    [Fact]
    public async Task Stream_off_sends_no_stream_field_and_shows_no_progress()
    {
        _server.Reply("Hello");

        var ui = await Run(new FakeUi("hi"), stream: false);

        Assert.Equal(["Hello"], ui.Replies);
        Assert.Empty(ui.ReplyProgress);
        Assert.Null(_server.MainRequests[0]["stream"]);
    }

    [Fact]
    public async Task Stream_off_on_the_model_wins_over_the_global_setting()
    {
        _server.Reply("Hello");
        var settings = new HarnessSettings
        {
            UserSettings = new UserSettings
            {
                UserModels = [new ModelConfig { Id = "fake", Endpoint = _server.Endpoint, ContextSize = 40960, Stream = false }],
                Stream = true,
                RequestTimeout = 30
            },
            AppState = new AppState { ActiveModel = "fake" }
        };

        var ui = await RunWith(settings, new FakeUi("hi"));

        Assert.Equal(["Hello"], ui.Replies);
        Assert.Null(_server.MainRequests[0]["stream"]);
    }

    [Fact]
    public async Task Compact_command_after_a_model_change_uses_the_new_model()
    {
        _server.Reply("r1").Reply("r2").Reply("r3").Reply("SUMMARY");

        await Run(new FakeUi("one", "two", "three", "/model 2", "/compact"), twoModels: true);

        Assert.Equal(4, _server.Requests.Count);
        Assert.Equal("big", (string?)_server.Requests[3]["model"]);
    }

    [Fact]
    public async Task A_json_answer_to_a_stream_request_works_in_the_loop()
    {
        _server.Sse = false;
        _server.CallTool("list_dir", new { path = "." }).Reply("Done");

        var ui = await Run(new FakeUi("hi"));

        Assert.Equal("list_dir", Assert.Single(ui.ToolCalls).Name);
        Assert.Equal("Done", ui.Replies[^1]);
        Assert.Empty(ui.ReplyProgress.Where(p => p.Length > 0 && p != "Done" && !"Done".StartsWith(p, StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Streamed_reasoning_is_shown_once_before_the_reply()
    {
        _server.ReplyWithReasoning("Answer", "Let me think");

        var ui = await Run(new FakeUi("hi"));

        Assert.Equal("Let me think", Assert.Single(ui.Reasonings).Text);
        Assert.Equal(["reasoning", "reply"], ui.Events);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Reasoning_is_shown_before_the_reply_expanded_only_when_configured(bool showReasoning)
    {
        _server.ReplyWithReasoning("Answer", "Let me think");

        var ui = await Run(new FakeUi("hi"), showReasoning: showReasoning);

        Assert.Equal(("Let me think", showReasoning), Assert.Single(ui.Reasonings));
        Assert.Equal(["reasoning", "reply"], ui.Events);
    }

    [Fact]
    public async Task Reply_without_reasoning_shows_no_thought_line()
    {
        _server.Reply("Answer");

        var ui = await Run(new FakeUi("hi"));

        Assert.Empty(ui.Reasonings);
    }

    [Theory]
    [InlineData("create_file", Risk.Write)]
    [InlineData("delete_file_or_folder", Risk.Destructive)]
    public async Task Confirm_is_told_the_tool_risk(string tool, Risk expected)
    {
        _ws.Write("old.txt", "x");
        object args = tool == "create_file" ? new { path = "new.txt", content = "x" } : new { path = "old.txt" };
        _server.CallTool(tool, args).Reply("ok");

        var ui = await Run(new FakeUi("go") { ConfirmAnswer = false });

        Assert.Equal(expected, Assert.Single(ui.ConfirmRisks));
    }

    [Fact]
    public async Task No_thinking_settings_sends_no_chat_template_kwargs()
    {
        _server.Reply("ok");

        await Run(new FakeUi("hi"));

        Assert.False(_server.Requests.Single().AsObject().ContainsKey("chat_template_kwargs"));
    }

    [Fact]
    public async Task Thinking_command_is_sent_with_each_request()
    {
        _server.Reply("one").Reply("two");

        await Run(new FakeUi("/thinking on", "/thinking low", "first", "second"));

        Assert.Equal(2, _server.Requests.Count);
        Assert.All(_server.Requests, request =>
        {
            var kwargs = request["chat_template_kwargs"]!;
            Assert.True((bool)kwargs["enable_thinking"]!);
            Assert.Equal("low", (string?)kwargs["reasoning_effort"]);
        });
    }

    [Fact]
    public async Task Thinking_off_sends_reasoning_effort_off_even_with_a_saved_level()
    {
        _server.Reply("ok");

        await Run(new FakeUi("/thinking high", "/thinking off", "hi"));

        var kwargs = _server.Requests.Single()["chat_template_kwargs"]!;
        Assert.False((bool)kwargs["enable_thinking"]!);
        Assert.Equal("off", (string?)kwargs["reasoning_effort"]);
    }

    [Fact]
    public async Task Level_alone_sends_no_enable_thinking()
    {
        _server.Reply("ok");

        await Run(new FakeUi("/thinking medium", "hi"));

        var kwargs = _server.Requests.Single()["chat_template_kwargs"]!.AsObject();
        Assert.False(kwargs.ContainsKey("enable_thinking"));
        Assert.Equal("medium", (string?)kwargs["reasoning_effort"]);
    }

    [Fact]
    public async Task Http_error_with_thinking_points_to_thinking_reset()
    {
        _server.Fail(500, "{\"error\":\"Unexpected reasoning effort high\"}");

        var ui = await Run(new FakeUi("/thinking high", "hi"));

        Assert.Contains(ui.Errors, e => e.Contains("/thinking reset"));
    }

    [Fact]
    public async Task Http_error_without_thinking_does_not_mention_it()
    {
        _server.Fail(500, "{\"error\":\"boom\"}");

        var ui = await Run(new FakeUi("hi"));

        Assert.DoesNotContain(ui.Errors, e => e.Contains("/thinking"));
    }

    private async Task<FakeUi> RunWithBackend(FakeUi ui, int serverContext, List<ModelConfig>? userModels = null, string activeModel = "srv")
    {
        _server.ModelsJson = $$"""{"object":"list","data":[{"id":"srv","object":"model","owned_by":"llama-swap","context_length":{{serverContext}}}]}""";
        var settings = new HarnessSettings
        {
            UserSettings = new UserSettings { Backends = [new Backends { Id = "home", Endpoint = _server.Endpoint }], UserModels = userModels ?? [], RequestTimeout = 30 },
            AppState = new AppState { ActiveModel = activeModel }
        };
        var catalog = new ModelCatalog(settings);
        Assert.Empty(await catalog.LoadAsync(TestContext.Current.CancellationToken));
        var loop = new AgenticLoop(settings, _ws.Session, [new ReadFile()], ui, new Logger.Logger(), new CommandHandler(settings, _ws.Session, catalog), catalog);

        Assert.Equal("", await loop.ExecuteLoop(TestContext.Current.CancellationToken));
        return ui;
    }

    [Fact]
    public async Task Model_from_a_backend_is_used_without_user_models()
    {
        _server.Reply("hello");

        var ui = await RunWithBackend(new FakeUi("hi"), serverContext: 65536);

        Assert.Equal(["hello"], ui.Replies);
        Assert.Equal("srv", (string?)_server.Requests.Single()["model"]);
        Assert.Equal([65536], ui.ContextSizes);
        Assert.Equal(_server.Endpoint, ui.Welcome!.Value.Endpoint);
    }

    private const string UnloadedModels = """{"object":"list","data":[{"id":"srv","object":"model","owned_by":"llama-swap"},{"id":"other","object":"model","owned_by":"llama-swap"}]}""";
    private const string LoadedModels = """{"object":"list","data":[{"id":"srv","object":"model","owned_by":"llama-swap","context_length":65536,"capabilities":{"vision":true}},{"id":"other","object":"model","owned_by":"llama-swap"}]}""";

    private async Task<(FakeUi Ui, HarnessSettings Settings, ModelCatalog Catalog)> RunUnloaded(FakeUi ui, string? afterChat = LoadedModels, List<ModelConfig>? userModels = null)
    {
        _server.ModelsJson = UnloadedModels;
        var settings = new HarnessSettings
        {
            UserSettings = new UserSettings { Backends = [new Backends { Id = "home", Endpoint = _server.Endpoint }], UserModels = userModels ?? [], RequestTimeout = 30 },
            AppState = new AppState { ActiveModel = "srv" }
        };
        var catalog = new ModelCatalog(settings);
        Assert.Empty(await catalog.LoadAsync(TestContext.Current.CancellationToken));
        _server.ModelsJsonAfterChat = afterChat;
        var loop = new AgenticLoop(settings, _ws.Session, [new ReadFile()], ui, new Logger.Logger(), new CommandHandler(settings, _ws.Session, catalog), catalog);

        Assert.Equal("", await loop.ExecuteLoop(TestContext.Current.CancellationToken));
        return (ui, settings, catalog);
    }

    [Fact]
    public async Task Unloaded_local_model_is_loaded_with_a_tiny_request_before_the_first_message()
    {
        _server.Reply("").Reply("hello");

        var (ui, _, _) = await RunUnloaded(new FakeUi("hi there"));

        Assert.Equal(2, _server.Requests.Count);
        Assert.Equal(1, (int?)_server.Requests[0]["max_tokens"]);
        Assert.Null(_server.Requests[0]["tools"]);
        Assert.Equal("hi there", (string?)_server.MessagesOf(1).Last()!["content"]);
        Assert.Equal(["hello"], ui.Replies);
        Assert.Contains("Loading model", ui.Busies);
    }

    [Fact]
    public async Task Context_size_and_model_details_update_after_the_tiny_request()
    {
        _server.Reply("").Reply("hello");

        var (ui, settings, catalog) = await RunUnloaded(new FakeUi("hi"));

        Assert.Equal([65536], ui.ContextSizes);
        Assert.Equal(65536, settings.AppState.ActiveModelConfig!.ContextSize);
        Assert.True(settings.AppState.ActiveModelConfig.Vision);
        Assert.True(catalog.Find("srv")!.Info!.InputSupport.Vision);
    }

    [Fact]
    public async Task Long_chat_is_not_compacted_with_the_default_size_of_an_unloaded_model()
    {
        _server.Reply("").Reply("hello");

        var (ui, _, _) = await RunUnloaded(new FakeUi(new string('x', 80000)));

        Assert.Equal(["hello"], ui.Replies);
        Assert.Equal(2, _server.Requests.Count);
        Assert.DoesNotContain(ui.Infos, i => i.Contains("compacting"));
    }

    [Fact]
    public async Task Tiny_request_runs_once_per_model()
    {
        _server.Reply("").Reply("one").Reply("two");

        await RunUnloaded(new FakeUi("first", "second"));

        Assert.Equal(3, _server.Requests.Count);
        Assert.Equal(1, _server.Requests.Count(r => (int?)r["max_tokens"] == 1));
    }

    [Fact]
    public async Task Server_that_stays_silent_keeps_the_default_size_and_asks_once()
    {
        _server.Reply("").Reply("one").Reply("two");

        var (ui, _, _) = await RunUnloaded(new FakeUi("first", "second"), afterChat: null);

        Assert.Equal([ModelCatalog.DefaultContextSize, ModelCatalog.DefaultContextSize], ui.ContextSizes);
        Assert.Equal(3, _server.Requests.Count);
    }

    [Fact]
    public async Task Failed_tiny_request_is_quiet_and_tried_again_on_the_next_message()
    {
        _server.Fail(500, "loading failed").Reply("one").Reply("").Reply("two");

        var (ui, _, _) = await RunUnloaded(new FakeUi("first", "second"));

        Assert.Empty(ui.Errors);
        Assert.Equal(["one", "two"], ui.Replies);
        Assert.Equal(2, _server.Requests.Count(r => (int?)r["max_tokens"] == 1));
    }

    [Fact]
    public async Task Configured_context_size_still_gets_fresh_details_and_the_mismatch_warning()
    {
        _server.Reply("").Reply("hello");

        var (ui, settings, _) = await RunUnloaded(new FakeUi("hi"), userModels: [new ModelConfig { Id = "srv", ContextSize = 8192 }]);

        Assert.Equal([8192], ui.ContextSizes);
        Assert.True(settings.AppState.ActiveModelConfig!.Vision);
        Assert.Contains(ui.Warnings, w => w.Contains("8192") && w.Contains("65536"));
    }

    [Fact]
    public async Task Starting_without_a_message_does_not_load_the_model()
    {
        await RunUnloaded(new FakeUi());

        Assert.Empty(_server.Requests);
    }

    [Fact]
    public async Task Changing_the_model_without_a_message_does_not_load_it()
    {
        var (_, settings, _) = await RunUnloaded(new FakeUi("/model other"));

        Assert.Equal("other", settings.AppState.ActiveModel);
        Assert.Empty(_server.Requests);
    }

    [Fact]
    public async Task Changing_the_model_loads_it_only_with_the_next_message()
    {
        _server.Reply("").Reply("hello");

        await RunUnloaded(new FakeUi("/model other", "hi"));

        Assert.Equal("other", (string?)_server.Requests[0]["model"]);
        Assert.Equal(1, (int?)_server.Requests[0]["max_tokens"]);
        Assert.Equal(2, _server.Requests.Count);
    }

    [Fact]
    public async Task Context_is_hidden_until_the_model_details_are_known()
    {
        _server.Reply("").Reply("hello");

        var (ui, _, _) = await RunUnloaded(new FakeUi("hi"));

        Assert.Equal(0, ui.Contexts.First().ContextSize);
        Assert.Equal(65536, ui.Contexts.Last().ContextSize);
        Assert.DoesNotContain(ui.Contexts, c => c.ContextSize == ModelCatalog.DefaultContextSize);
    }

    [Fact]
    public async Task Context_command_says_the_details_are_not_known_before_the_first_message()
    {
        var (ui, _, _) = await RunUnloaded(new FakeUi("/context"));

        Assert.Contains(ui.Infos, i => i.Contains("not known yet"));
        Assert.DoesNotContain(ui.Infos, i => i.Contains("budget"));
    }

    [Fact]
    public async Task Context_command_shows_the_real_numbers_after_the_first_message()
    {
        _server.Reply("").Reply("hello");

        var (ui, _, _) = await RunUnloaded(new FakeUi("hi", "/context"));

        Assert.Contains(ui.Infos, i => i.Contains("budget 62,260"));
    }

    [Fact]
    public async Task Changing_the_model_hides_the_context_of_the_old_model()
    {
        _server.Reply("hello");

        var ui = await RunWithBackend(new FakeUi("hi", "/model srv2", "/context"), serverContext: 65536, userModels: [new ModelConfig { Id = "srv2", Endpoint = _server.Endpoint, ContextSize = 1000 }]);

        Assert.Equal(0, ui.Contexts.Last().ContextSize);
        Assert.Contains(ui.Infos, i => i.Contains("not known yet"));
    }

    [Fact]
    public async Task No_false_warnings_from_the_default_size_of_an_unloaded_model()
    {
        _server.Reply("").Reply("hello");

        var (ui, _, _) = await RunUnloaded(new FakeUi("hi"), userModels: [new ModelConfig { Id = "srv", MaxTokens = 20000, CompactAt = 40000 }]);

        Assert.Empty(ui.Errors);
        Assert.Empty(ui.Warnings);
        Assert.Equal(20000, (int?)_server.Requests[1]["max_tokens"]);
    }

    [Fact]
    public async Task Real_limits_still_warn_after_the_model_is_loaded()
    {
        _server.Reply("").Reply("hello");

        var (ui, _, _) = await RunUnloaded(new FakeUi("hi"), userModels: [new ModelConfig { Id = "srv", MaxTokens = 70000 }]);

        Assert.Single(ui.Errors, e => e.Contains("max_tokens"));
    }

    [Fact]
    public async Task Loaded_model_gets_no_tiny_request()
    {
        _server.Reply("hello");

        await RunWithBackend(new FakeUi("hi"), serverContext: 65536);

        Assert.Single(_server.Requests);
    }

    [Fact]
    public async Task Settings_context_size_wins_over_the_server_with_a_warning()
    {
        _server.Reply("ok");

        var ui = await RunWithBackend(new FakeUi("hi"), serverContext: 65536, userModels: [new ModelConfig { Id = "srv", ContextSize = 8192 }]);

        Assert.Equal([8192], ui.ContextSizes);
        Assert.Contains(ui.Warnings, w => w.Contains("8192") && w.Contains("65536"));
    }

    [Fact]
    public async Task Same_context_size_in_settings_and_server_does_not_warn()
    {
        _server.Reply("ok");

        var ui = await RunWithBackend(new FakeUi("hi"), serverContext: 8192, userModels: [new ModelConfig { Id = "srv", ContextSize = 8192 }]);

        Assert.Empty(ui.Warnings);
    }

    [Fact]
    public async Task Start_box_names_the_server_as_the_context_source()
    {
        _server.Reply("ok");

        var ui = await RunWithBackend(new FakeUi("hi"), serverContext: 65536);

        Assert.Equal("65536 (server)", ui.WelcomeContext);
    }

    [Fact]
    public async Task Start_box_names_the_settings_as_the_context_source()
    {
        _server.Reply("ok");

        var ui = await RunWithBackend(new FakeUi("hi"), serverContext: 65536, userModels: [new ModelConfig { Id = "srv", ContextSize = 8192 }]);

        Assert.Equal("8192 (settings)", ui.WelcomeContext);
    }

    [Fact]
    public async Task Start_box_names_the_default_when_nothing_knows_the_size()
    {
        _server.Reply("ok");
        var settings = new HarnessSettings
        {
            UserSettings = new UserSettings { UserModels = [new ModelConfig { Id = "plain", Endpoint = _server.Endpoint }], RequestTimeout = 30 },
            AppState = new AppState { ActiveModel = "plain" }
        };
        var catalog = new ModelCatalog(settings);
        var ui = new FakeUi("hi");
        var loop = new AgenticLoop(settings, _ws.Session, [new ReadFile()], ui, new Logger.Logger(), new CommandHandler(settings, _ws.Session, catalog), catalog);

        Assert.Equal("", await loop.ExecuteLoop(TestContext.Current.CancellationToken));

        Assert.Equal($"{ModelCatalog.DefaultContextSize} (default)", ui.WelcomeContext);
    }

    [Fact]
    public async Task Start_box_says_an_unloaded_model_size_comes_with_the_first_message()
    {
        var (ui, _, _) = await RunUnloaded(new FakeUi());

        Assert.Equal(ModelSession.PendingContextLabel, ui.WelcomeContext);
        Assert.DoesNotContain(ui.Infos, i => i.StartsWith("Context:"));
    }

    [Fact]
    public async Task Loading_the_model_shows_the_real_context_source()
    {
        _server.Reply("").Reply("hello");

        var (ui, _, _) = await RunUnloaded(new FakeUi("hi"));

        Assert.Single(ui.Infos, i => i == "Context: 65536 (server)");
    }

    [Fact]
    public async Task Switching_the_model_shows_its_context_source_once()
    {
        _server.Reply("one").Reply("two");

        var ui = await RunWithBackend(new FakeUi("hi", "/model srv2", "again"), serverContext: 65536, userModels: [new ModelConfig { Id = "srv2", Endpoint = _server.Endpoint, ContextSize = 1000 }]);

        Assert.Single(ui.Infos, i => i == "Context: 1000 (settings)");
        Assert.DoesNotContain(ui.Infos, i => i == "Context: 65536 (server)");
    }

    [Fact]
    public async Task Start_box_hides_the_context_of_a_model_not_applied_yet()
    {
        var ui = await RunWithBackend(new FakeUi("/model srv2", "/clear"), serverContext: 65536, userModels: [new ModelConfig { Id = "srv2", Endpoint = _server.Endpoint, ContextSize = 1000 }]);

        Assert.Null(ui.WelcomeContext);
    }

    [Fact]
    public async Task Max_tokens_is_checked_against_the_detected_context_size()
    {
        _server.Reply("ok");

        var ui = await RunWithBackend(new FakeUi("hi"), serverContext: 4096, userModels: [new ModelConfig { Id = "srv", MaxTokens = 8000 }]);

        Assert.Null(_server.Requests.Single()["max_tokens"]);
        Assert.Contains(ui.Errors, e => e.Contains("max_tokens"));
    }

    [Fact]
    public async Task Dropped_max_tokens_is_not_written_back_to_the_settings()
    {
        _server.Reply("ok");
        var model = new ModelConfig { Id = "srv", MaxTokens = 8000 };

        await RunWithBackend(new FakeUi("hi"), serverContext: 4096, userModels: [model]);

        Assert.Equal(8000, model.MaxTokens);
        Assert.Null(model.ContextSize);
    }

    [Fact]
    public async Task Switching_to_a_user_only_model_uses_its_own_endpoint()
    {
        using var other = new FakeModelServer();
        other.Reply("from other");
        _server.Reply("from backend");

        var ui = await RunWithBackend(new FakeUi("hi", "/model cloud", "again"), serverContext: 65536,
            userModels: [new ModelConfig { Id = "cloud", Endpoint = other.Endpoint, ContextSize = 1000 }]);

        Assert.Equal(["from backend", "from other"], ui.Replies);
        Assert.Equal("cloud", (string?)other.Requests.Single()["model"]);
        Assert.Equal([65536, 1000], ui.ContextSizes);
    }

    [Fact]
    public async Task Saved_model_not_available_warns_asks_for_a_model_and_is_kept()
    {
        var settings = new HarnessSettings { UserSettings = new UserSettings { UserModels = [new ModelConfig { Id = "fake", Endpoint = _server.Endpoint }] }, AppState = new AppState { ActiveModel = "ghost" } };

        var ui = await RunWith(settings, new FakeUi("hi"));

        Assert.Contains(ui.Warnings, w => w.Contains("'ghost' is not available"));
        Assert.Contains(ui.Infos, i => i.Contains("1. fake"));
        Assert.Empty(_server.Requests);
        Assert.Equal("ghost", settings.AppState.ActiveModel);
    }

    [Fact]
    public async Task Picking_a_model_after_an_unavailable_one_works()
    {
        _server.Reply("ok");
        var settings = new HarnessSettings { UserSettings = new UserSettings { UserModels = [new ModelConfig { Id = "fake", Endpoint = _server.Endpoint }] }, AppState = new AppState { ActiveModel = "ghost" } };

        var ui = await RunWith(settings, new FakeUi("/model fake", "hi"));

        Assert.Equal(["ok"], ui.Replies);
        Assert.Equal("fake", settings.AppState.ActiveModel);
    }

    [Fact]
    public async Task Each_answer_is_counted_in_the_session_usage()
    {
        _server.Reply("one").Reply("two");

        await Run(new FakeUi("first", "second"));

        Assert.Equal(2, _ws.Session.Usage.Models["fake"].Requests);
    }

    private const string ReplyWithUsage =
        """{"choices":[{"index":0,"finish_reason":"stop","message":{"role":"assistant","content":"ok"}}],"usage":{"prompt_tokens":1200,"completion_tokens":30,"prompt_tokens_details":{"cached_tokens":1000}}}""";

    [Fact]
    public async Task Usage_fills_the_stats_when_the_server_sends_no_timings()
    {
        _server.ReplyRaw(ReplyWithUsage);

        var ui = await Run(new FakeUi("hi"));

        var timings = Assert.Single(ui.StatsTimings)!;
        Assert.Equal(200, timings.PromptN);
        Assert.Equal(1000, timings.CacheN);
        Assert.Equal(30, timings.PredictedN);
        Assert.Null(timings.PredictedMs);
        Assert.Equal("context 1,230 / 40,960 (3%)", SolventiusHarness.UI.TurnStats.Context(timings, ui.ContextSizes.Single()).Text);
    }

    [Fact]
    public async Task Server_timings_win_over_usage()
    {
        _server.ReplyRaw(ReplyWithUsage.Replace("\"usage\"", "\"timings\":{\"prompt_n\":7,\"cache_n\":3,\"predicted_n\":2,\"predicted_ms\":100},\"usage\""));

        var ui = await Run(new FakeUi("hi"));

        var timings = Assert.Single(ui.StatsTimings)!;
        Assert.Equal(7, timings.PromptN);
        Assert.Equal(100, timings.PredictedMs);
    }

    [Fact]
    public async Task No_timings_and_no_usage_gives_no_stats_numbers()
    {
        _server.Reply("ok");

        var ui = await Run(new FakeUi("hi"));

        Assert.Null(Assert.Single(ui.StatsTimings));
    }

    [Theory]
    [InlineData("localhost:8080")]
    [InlineData("ftp://host/")]
    public async Task User_model_endpoint_without_http_is_an_error_not_a_crash(string endpoint)
    {
        var settings = new HarnessSettings { UserSettings = new UserSettings { UserModels = [new ModelConfig { Id = "fake", Endpoint = endpoint }] }, AppState = new AppState { ActiveModel = "fake" } };

        var ui = await RunWith(settings, new FakeUi("hi"));

        Assert.Contains(ui.Errors, e => e.Contains("endpoint"));
    }

    [Fact]
    public async Task Agents_md_budget_has_a_hard_cap_on_huge_contexts()
    {
        _ws.Write("AGENTS.md", new string('p', 50000) + "PROJECT-END");
        _server.Reply("ok");
        var settings = new HarnessSettings
        {
            UserSettings = new UserSettings { UserModels = [new ModelConfig { Id = "fake", Endpoint = _server.Endpoint, ContextSize = 1000000 }] },
            AppState = new AppState { ActiveModel = "fake" }
        };

        await RunWith(settings, new FakeUi("hi"));

        Assert.DoesNotContain("PROJECT-END", SystemPromptSent());
        Assert.Contains("[cut at 40000 chars", SystemPromptSent());
    }

    [Fact]
    public async Task Thinking_of_one_model_is_not_sent_after_switching_to_another()
    {
        _server.Reply("one").Reply("two");

        await Run(new FakeUi("/thinking low", "first", "/model big", "second"), twoModels: true);

        Assert.Equal("low", (string?)_server.Requests[0]["chat_template_kwargs"]!["reasoning_effort"]);
        Assert.False(_server.Requests[1].AsObject().ContainsKey("chat_template_kwargs"));
    }

    [Fact]
    public async Task Reasoning_of_earlier_turns_is_not_sent_after_switching_models()
    {
        _server.ReplyWithReasoning("one", "old thoughts").Reply("two");

        await Run(new FakeUi("first", "/model big", "second"), twoModels: true);

        var assistant = _server.MessagesOf(1).Single(m => (string?)m!["role"] == "assistant")!.AsObject();
        Assert.Equal("one", (string?)assistant["content"]);
        Assert.False(assistant.ContainsKey("reasoning_content"));
    }

    [Fact]
    public async Task Reasoning_of_earlier_turns_is_kept_with_the_same_model()
    {
        _server.ReplyWithReasoning("one", "old thoughts").Reply("two");

        await Run(new FakeUi("first", "second"), twoModels: true);

        var assistant = _server.MessagesOf(1).Single(m => (string?)m!["role"] == "assistant")!;
        Assert.Equal("old thoughts", (string?)assistant["reasoning_content"]);
    }

    [Fact]
    public void ClearReasoning_removes_all_reasoning_fields_and_keeps_content_and_tool_calls()
    {
        var item = JsonDocument.Parse("{\"type\":\"reasoning\"}").RootElement.Clone();
        var message = new Message
        {
            Role = Role.Assistant,
            Content = "text",
            ReasoningContent = "thoughts",
            ThinkingBlocks = [item],
            ResponseItems = [item],
            ToolCalls = [new ToolCall { Id = "1" }]
        };

        ModelSession.ClearReasoning([message]);

        Assert.Null(message.ReasoningContent);
        Assert.Null(message.ThinkingBlocks);
        Assert.Null(message.ResponseItems);
        Assert.Equal("text", message.Content);
        Assert.Single(message.ToolCalls!);
    }

    private sealed class HeaderRecorder : IDisposable
    {
        private readonly System.Net.HttpListener _listener = new();
        public string Endpoint { get; }
        public List<System.Collections.Specialized.NameValueCollection> Headers { get; } = [];

        public HeaderRecorder(string body)
        {
            var probe = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
            probe.Start();
            var port = ((System.Net.IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            Endpoint = $"http://localhost:{port}/";
            _listener.Prefixes.Add(Endpoint);
            _listener.Start();
            _ = Task.Run(async () =>
            {
                while (_listener.IsListening)
                {
                    try
                    {
                        var ctx = await _listener.GetContextAsync();
                        lock (Headers)
                        {
                            Headers.Add(new System.Collections.Specialized.NameValueCollection(ctx.Request.Headers));
                        }
                        var bytes = System.Text.Encoding.UTF8.GetBytes(body);
                        ctx.Response.ContentType = "application/json";
                        await ctx.Response.OutputStream.WriteAsync(bytes);
                        ctx.Response.Close();
                    }
                    catch (Exception e) when (e is System.Net.HttpListenerException or ObjectDisposedException or InvalidOperationException)
                    {
                        return;
                    }
                }
            });
        }

        public void Dispose()
        {
            _listener.Stop();
            _listener.Close();
        }
    }

    [Fact]
    public async Task Backend_api_key_never_reaches_the_search_server()
    {
        var variable = $"SOLV_TEST_KEY_{Guid.NewGuid():N}";
        Environment.SetEnvironmentVariable(variable, "backend-secret");
        using var search = new HeaderRecorder("""{"results":[{"title":"A","url":"http://a","content":"x"}]}""");
        try
        {
            _server.ModelsJson = """{"object":"list","data":[{"id":"srv","owned_by":"vllm","max_model_len":8192}]}""";
            _server.CallTool("web_search", new { query = "dotnet" }).Reply("done");
            var settings = new HarnessSettings
            {
                UserSettings = new UserSettings
                {
                    Backends = [new Backends { Id = "keyed", Endpoint = _server.Endpoint, ApiKeyEnv = variable }],
                    SearchProviders = [new SearchProviderData { Id = "searXNG", Endpoint = search.Endpoint.TrimEnd('/') }],
                    ActiveSearchProvider = "searXNG",
                    RequestTimeout = 30
                },
                AppState = new AppState { ActiveModel = "srv" }
            };
            var catalog = new ModelCatalog(settings);
            await catalog.LoadAsync(TestContext.Current.CancellationToken);
            _ws.Session.SetSessionMode(SessionMode.Auto);
            var loop = new AgenticLoop(settings, _ws.Session, [new WebSearch()], new FakeUi("search it"), new Logger.Logger(), new CommandHandler(settings, _ws.Session, catalog), catalog);

            await loop.ExecuteLoop(TestContext.Current.CancellationToken);

            var request = Assert.Single(search.Headers);
            Assert.Null(request["Authorization"]);
            Assert.Equal(2, _server.Requests.Count);
        }
        finally
        {
            Environment.SetEnvironmentVariable(variable, null);
        }
    }

    private async Task<List<string>> ToolNamesSent(List<SearchProviderData>? providers)
    {
        _server.Reply("ok");
        var settings = new HarnessSettings
        {
            UserSettings = new UserSettings
            {
                UserModels = [new ModelConfig { Id = "fake", Endpoint = _server.Endpoint, ContextSize = 40960 }],
                SearchProviders = providers,
                RequestTimeout = 30
            },
            AppState = new AppState { ActiveModel = "fake" }
        };
        var loop = new AgenticLoop(settings, _ws.Session, [new ReadFile(), new WebSearch()], new FakeUi("hi"), new Logger.Logger(), new CommandHandler(settings, _ws.Session));
        await loop.ExecuteLoop(TestContext.Current.CancellationToken);
        return _server.Requests.Single()["tools"]!.AsArray().Select(t => (string)t!["function"]!["name"]!).ToList();
    }

    [Fact]
    public async Task Web_search_is_hidden_without_a_search_server()
    {
        Assert.Equal(["read_file"], await ToolNamesSent([]));
    }

    [Fact]
    public async Task Web_search_is_hidden_when_the_provider_has_no_endpoint()
    {
        Assert.Equal(["read_file"], await ToolNamesSent([new SearchProviderData { Id = "4get", Endpoint = "" }]));
    }

    [Fact]
    public async Task Web_search_is_offered_with_a_search_server()
    {
        Assert.Equal(["read_file", "web_search"], await ToolNamesSent([new SearchProviderData { Id = "searXNG", Endpoint = "http://localhost:1" }]));
    }

    [Fact]
    public async Task Prompt_target_is_the_active_model_id()
    {
        _server.Reply("one").Reply("two");

        var backendUi = await RunWithBackend(new FakeUi("hi"), serverContext: 8192);
        var userModelUi = await Run(new FakeUi("hi"));

        Assert.All(backendUi.PromptTargets, t => Assert.Equal("srv", t));
        Assert.All(userModelUi.PromptTargets, t => Assert.Equal("fake", t));
    }

    [Fact]
    public async Task Image_is_sent_when_vision_support_is_unknown_and_an_info_line_names_it()
    {
        _server.Reply("seen");
        var path = WriteTinyPng("a.png");

        var ui = await RunWith(VisionSettings(null), new FakeUi($"look \"{path}\""));

        Assert.Equal(JsonValueKind.Array, _server.MessagesOf(0)[1]!["content"]!.GetValueKind());
        Assert.Contains(ui.Infos, i => i.Contains("image attached: a.png 2x3"));
    }

    [Fact]
    public async Task Request_with_images_over_the_total_limit_skips_the_extra_image()
    {
        _server.Reply("ok");
        var names = WriteBigPngs(3);

        var ui = await RunWith(VisionSettings(true), new FakeUi(string.Join(" ", names.Select(n => $"\"{n}\""))));

        Assert.Equal(2, _server.MessagesOf(0)[1]!["content"]!.AsArray().Count(p => (string?)p!["type"] == "image_url"));
        Assert.Contains(ui.Errors, e => e.Contains("14 MB of images") && e.Contains("big3.png"));
    }

    [Fact]
    public async Task A_new_image_replaces_older_images_when_the_request_would_go_over_the_total_limit()
    {
        _server.Reply("ok").Reply("ok");
        var names = WriteBigPngs(3);

        var ui = await RunWith(VisionSettings(true), new FakeUi($"\"{names[0]}\" \"{names[1]}\"", $"and \"{names[2]}\""));

        Assert.Empty(ui.Errors);
        Assert.Equal(1, _server.MessagesOf(1)[1]!["content"]!.AsArray().Count(p => (string?)p!["type"] == "image_url"));
        Assert.Equal(1, _server.MessagesOf(1)[3]!["content"]!.AsArray().Count(p => (string?)p!["type"] == "image_url"));
    }

    [Fact]
    public async Task Attached_images_include_a_harness_note_and_clean_rollback_on_failure()
    {
        _server.Fail(500, "boom").Reply("seen");
        var path = WriteTinyPng("a.png");

        var ui = await RunWith(VisionSettings(true), new FakeUi($"look \"{path}\"", "plain follow-up"));

        string firstText = _server.MessagesOf(0)[1]!["content"]!.AsArray().First(p => (string?)p!["type"] == "text")!["text"]!.GetValue<string>();
        Assert.Contains("[harness] Attached 1 image(s) (a.png)", firstText);
        Assert.Contains("do not call read_file", firstText);
        string secondText = _server.MessagesOf(1)[1]!["content"]!.GetValue<string>();
        Assert.Equal("plain follow-up", secondText);
        Assert.Contains(ui.Infos, i => i.Contains("image attached: a.png 2x3"));
    }

    private List<string> WriteBigPngs(int count)
    {
        byte[] bytes = new byte[5 * 1024 * 1024];
        File.ReadAllBytes(WriteTinyPng("tiny.png")).CopyTo(bytes, 0);
        var names = Enumerable.Range(1, count).Select(i => Path.Combine(_ws.Root, $"big{i}.png")).ToList();
        foreach (var name in names)
        {
            File.WriteAllBytes(name, bytes);
        }
        return names;
    }

    [Fact]
    public async Task Images_pruned_for_a_failed_turn_come_back()
    {
        _server.Reply("1").Fail(400, "bad image").Fail(400, "bad image").Reply("3");
        var first = $"look \"{WriteTinyPng("a.png")}\"";
        var five = string.Join(" ", Enumerable.Range(1, 5).Select(i => $"\"{WriteTinyPng($"n{i}.png")}\""));

        await RunWith(VisionSettings(true), new FakeUi(first, five, "only text"));

        Assert.Equal(JsonValueKind.String, _server.MessagesOf(1)[1]!["content"]!.GetValueKind());
        Assert.Equal(JsonValueKind.Array, _server.MessagesOf(3)[1]!["content"]!.GetValueKind());
    }

    [Fact]
    public async Task All_images_are_removed_for_a_model_without_vision()
    {
        _server.Reply("seen").Reply("blind");
        var settings = VisionSettings(true);
        settings.UserSettings.UserModels!.Add(new ModelConfig { Id = "blind", Endpoint = _server.Endpoint, ContextSize = 40960, Vision = false });
        var three = string.Join(" ", Enumerable.Range(1, 3).Select(i => $"\"{WriteTinyPng($"v{i}.png")}\""));

        await RunWith(settings, new FakeUi(three, "/model blind", "and now"));

        Assert.All(_server.MessagesOf(1), m => Assert.Equal(JsonValueKind.String, m!["content"]!.GetValueKind()));
    }

    [Fact]
    public async Task A_message_that_starts_with_an_image_path_is_not_a_slash_command()
    {
        _server.Reply("ok");

        var ui = await RunWith(VisionSettings(true), new FakeUi("/tmp/solv-missing/shot.png what is this"));

        Assert.Contains("what is this", (string?)_server.MessagesOf(0)[1]!["content"]);
        Assert.DoesNotContain(ui.Infos, i => i.Contains("Unknown command"));
    }

    [Fact]
    public async Task New_images_count_towards_the_five_kept_and_only_the_overflow_goes()
    {
        _server.Reply("1").Reply("2").Reply("3").Reply("4").Reply("5").Reply("6");
        var single = Enumerable.Range(1, 4).Select(i => $"look \"{WriteTinyPng($"p{i}.png")}\"").ToList();
        var five = string.Join(" ", Enumerable.Range(5, 5).Select(i => $"\"{WriteTinyPng($"p{i}.png")}\""));
        var last = $"look \"{WriteTinyPng("p10.png")}\"";

        var ui = await RunWith(VisionSettings(true), new FakeUi([.. single, five, last]));

        int Images(int request, int index) => _server.MessagesOf(request)[index]!["content"]!.GetValueKind() == JsonValueKind.Array
            ? _server.MessagesOf(request)[index]!["content"]!.AsArray().Count(p => (string?)p!["type"] == "image_url")
            : 0;
        Assert.Equal(5, Images(4, 9));
        Assert.Equal(0, Images(4, 1));
        Assert.Equal(0, Images(4, 7));
        Assert.Equal(0, Images(5, 1));
        Assert.Equal(4, Images(5, 9));
        Assert.Equal(1, Images(5, 11));
        Assert.Contains("[image removed: p1.png", (string?)_server.MessagesOf(5)[1]!["content"]);
        Assert.Equal(2, ui.Infos.Count(m => m.Contains("last 5 images")));
    }

    [Fact]
    public async Task Carried_summary_survives_a_rollback_after_an_in_turn_summary()
    {
        _ws.Write("a.txt", "x");
        _server.Reply("r0");
        for (var i = 0; i < Filters.MaxAgenticTurns; i++)
        {
            _server.CallTool("read_file", new { path = i % 2 == 0 ? "a.txt" : "./a.txt" });
        }
        _server.Fail(400, """{"error":{"code":"context_length_exceeded","message":"too long"}}""").Reply("SUMMARY").Fail(500, "boom");
        string call = """{"choices":[{"message":{"role":"assistant","content":"","tool_calls":[{"id":"cX","type":"function","function":{"name":"read_file","arguments":"{\"path\":\"a.txt\"}"}}]}}],"usage":{"prompt_tokens":PT,"completion_tokens":10}}""";
        _server.ReplyRaw(call.Replace("cX", "k1").Replace("PT", "100")).ReplyRaw(call.Replace("cX", "k2").Replace("PT", "37500"));
        _server.Reply("TURNSUM").Fail(500, "boom2").Reply("ok");

        await Run(new FakeUi("zero", "loop forever", "plain message", "after"));

        Assert.Contains("SUMMARY", _server.MessagesOf(_server.Requests.Count - 1).ToJsonString());
    }

    private FakeModelServer ReplyWithToolCall(string id, int promptTokens)
    {
        string call = """{"choices":[{"message":{"role":"assistant","content":"","tool_calls":[{"id":"ID","type":"function","function":{"name":"read_file","arguments":"{\"path\":\"a.txt\"}"}}]}}],"usage":{"prompt_tokens":TOKENS,"completion_tokens":10}}""";
        return _server.ReplyRaw(call.Replace("ID", id).Replace("TOKENS", promptTokens.ToString()));
    }

    [Fact]
    public async Task A_final_answer_with_tool_calls_is_stored_without_them()
    {
        _ws.Write("a.txt", "x");
        _server.Reply("r0");
        for (var i = 0; i <= Filters.MaxAgenticTurns; i++)
        {
            _server.CallTool("read_file", new { path = i % 2 == 0 ? "a.txt" : "./a.txt" });
        }
        _server.Reply("ok");

        await Run(new FakeUi("zero", "loop forever", "after"));

        var after = _server.MessagesOf(_server.Requests.Count - 1);
        Assert.Equal("assistant", (string?)after[^2]!["role"]);
        Assert.Null(after[^2]!["tool_calls"]);
        Assert.Equal("after", (string?)after[^1]!["content"]);
    }

    [Fact]
    public async Task Failed_turn_after_an_in_turn_summary_is_kept_with_its_summary()
    {
        _ws.Write("a.txt", "x");
        _server.Reply("r0");
        ReplyWithToolCall("k1", 100);
        ReplyWithToolCall("k2", 37500);
        _server.Reply("TURNSUM\n\ngo").Fail(500, "boom").Reply("ok");

        await Run(new FakeUi("zero", "go", "after"));

        var last = _server.MessagesOf(_server.Requests.Count - 1);
        Assert.Contains("TURNSUM", last.ToJsonString());
        Assert.EndsWith("\n\nafter", (string)last[^1]!["content"]!);
    }

    [Fact]
    public async Task Failed_turn_with_a_pasted_summary_marker_keeps_the_carried_summary()
    {
        _ws.Write("a.txt", "x");
        _server.Reply("r0");
        for (var i = 0; i < Filters.MaxAgenticTurns; i++)
        {
            _server.CallTool("read_file", new { path = i % 2 == 0 ? "a.txt" : "./a.txt" });
        }
        _server.Fail(400, """{"error":{"code":"context_length_exceeded","message":"too long"}}""").Reply("SUMMARY").Fail(500, "boom").Fail(500, "boom2").Reply("ok");

        await Run(new FakeUi("zero", "loop forever", "pasted\n\n[Summary of the earlier steps of this task] text", "after"));

        string last = _server.MessagesOf(_server.Requests.Count - 1).ToJsonString();
        Assert.Contains("SUMMARY", last);
        Assert.Contains("after", last);
        Assert.DoesNotContain("pasted", last);
    }

    [Fact]
    public async Task In_turn_summary_of_an_earlier_turn_does_not_change_a_later_rollback()
    {
        _ws.Write("a.txt", "x");
        _server.Reply("r0");
        ReplyWithToolCall("k1", 100);
        ReplyWithToolCall("k2", 37500);
        _server.Reply("TURNSUM").Reply("r1");
        for (var i = 0; i < Filters.MaxAgenticTurns; i++)
        {
            _server.CallTool("read_file", new { path = i % 2 == 0 ? "a.txt" : "./a.txt" });
        }
        _server.Fail(400, """{"error":{"code":"context_length_exceeded","message":"too long"}}""").Reply("SUMMARY").Fail(500, "boom").Fail(500, "boom2").Reply("ok");

        await Run(new FakeUi("zero", "one", "loop forever", "pasted\n\n[Summary of the earlier steps of this task] text", "after"));

        string last = _server.MessagesOf(_server.Requests.Count - 1).ToJsonString();
        Assert.Contains("SUMMARY", last);
        Assert.DoesNotContain("pasted", last);
    }

    [Fact]
    public async Task Turn_limit_final_answer_shows_reasoning_and_records_stats()
    {
        _ws.Write("a.txt", "x");
        for (var i = 0; i < Filters.MaxAgenticTurns; i++)
        {
            _server.CallTool("read_file", new { path = i % 2 == 0 ? "a.txt" : "./a.txt" });
        }
        _server.ReplyRaw("""{"choices":[{"message":{"role":"assistant","content":"final answer","reasoning_content":"final thought"}}],"usage":{"prompt_tokens":200,"completion_tokens":50}}""");

        var ui = await Run(new FakeUi("loop forever"), showReasoning: true, stream: false);

        Assert.Contains(ui.Reasonings, r => r.Text == "final thought");
        Assert.Equal(Filters.MaxAgenticTurns + 1, ui.StatsTimings.Count);
        Assert.Equal(200, ui.StatsTimings[^1]!.PromptN);
        Assert.Equal(50, ui.StatsTimings[^1]!.PredictedN);
    }

    [Fact]
    public async Task Steering_message_registers_user_urls_in_known_urls()
    {
        _ws.Write("notes.txt", "x");
        _server.CallTool("read_file", new { path = "notes.txt" }).Reply("done");
        var ui = new FakeUi("read it");
        ui.Steering.Enqueue(["check https://docs.example.com/guide"]);

        await Run(ui);

        Assert.True(_ws.Session.KnownUrls.Contains("https://docs.example.com/guide"));
    }

    [Fact]
    public async Task Cut_off_tool_call_followed_by_complete_reply_clears_cut_off_flag()
    {
        _ws.Write("a.txt", "hello");
        _server.ReplyRaw("""{"choices":[{"finish_reason":"length","message":{"role":"assistant","content":"","tool_calls":[{"id":"c1","type":"function","function":{"name":"read_file","arguments":"{\"path\":\"a.txt\"}"}}]}}]}""")
            .ReplyRaw("""{"choices":[{"finish_reason":"stop","message":{"role":"assistant","content":"all done"}}]}""")
            .Reply("second");

        await Run(new FakeUi("first", "next"), stream: false);

        string secondTurnUser = (string)_server.MessagesOf(2)[^1]!["content"]!;
        Assert.Equal("next", secondTurnUser);
    }

    [Fact]
    public async Task Headless_cut_off_tool_call_followed_by_complete_reply_does_not_continue()
    {
        _ws.Write("a.txt", "hello");
        _ws.Session.Headless = HeadlessOptions.Parse(["--prompt", "first"], () => "").Options;
        _ws.Session.SetSessionMode(SessionMode.Auto);
        _server.ReplyRaw("""{"choices":[{"finish_reason":"length","message":{"role":"assistant","content":"","tool_calls":[{"id":"c1","type":"function","function":{"name":"read_file","arguments":"{\"path\":\"a.txt\"}"}}]}}]}""")
            .ReplyRaw("""{"choices":[{"finish_reason":"stop","message":{"role":"assistant","content":"all done"}}]}""")
            .Reply("should not be sent");
        var settings = new HarnessSettings
        {
            UserSettings = new UserSettings
            {
                UserModels = [new ModelConfig { Id = "fake", Endpoint = _server.Endpoint, ContextSize = 40960 }],
                SystemPrompt = "You are a test.",
                RequestTimeout = 30,
                Stream = false
            },
            AppState = new AppState { ActiveModel = "fake" }
        };
        var loop = new AgenticLoop(settings, _ws.Session, [new ReadFile()], new FakeUi(), new Logger.Logger(), new CommandHandler(settings, _ws.Session));
        using var budget = new HeadlessBudget(TimeSpan.FromSeconds(30));

        var result = await loop.RunHeadlessAsync("first", budget);

        Assert.True(result.Done);
        Assert.False(result.CutOff);
        Assert.Equal("all done", result.Answer);
        Assert.Equal(2, _server.Requests.Count);
    }

    [Fact]
    public async Task Turning_memory_off_mid_conversation_rejects_memory_calls_without_asking()
    {
        _server.Reply("first")
            .CallTool("memory", new { action = "save", scope = "workspace", title = "Secret", text = "nope" })
            .Reply("ok");
        var settings = new HarnessSettings
        {
            UserSettings = new UserSettings
            {
                UserModels = [new ModelConfig { Id = "fake", Endpoint = _server.Endpoint, ContextSize = 40960 }],
                SystemPrompt = "You are a test.",
                RequestTimeout = 30,
                Memory = true
            },
            AppState = new AppState { ActiveModel = "fake" }
        };
        var ui = new FakeUi("hello", "remember this") { ConfirmAnswer = true };
        ui.BeforeInput = input =>
        {
            if (input == "remember this")
            {
                settings.UserSettings.Memory = false;
            }
        };
        _ws.Session.SetSessionMode(SessionMode.Manual);
        var loop = new AgenticLoop(settings, _ws.Session, [new ReadFile(), new Memory()], ui, new Logger.Logger(), new CommandHandler(settings, _ws.Session));

        Assert.Equal("", await loop.ExecuteLoop(TestContext.Current.CancellationToken));

        Assert.Empty(ui.Confirms);
        Assert.Contains("Memory is now off", (string)_server.MessagesOf(1)[^1]!["content"]!);
        Assert.StartsWith("error: unknown tool 'memory'", (string)_server.MessagesOf(2)[^1]!["content"]!);
        Assert.Empty(MemoryStore.Index(MemoryStore.Folder(_ws.Session, MemoryScope.Workspace)));
    }

    [Fact]
    public async Task First_turn_rollback_after_mid_turn_save_deletes_the_session_file()
    {
        _ws.Write("a.txt", "hello");
        var store = new SessionStore(Path.Combine(_ws.Root, ".solv", "history"));
        _ws.Session.History = store;
        _server.CallTool("read_file", new { path = "a.txt" }).Fail(400, "bad request");

        await Run(new FakeUi("read a.txt"));

        Assert.Empty(store.List());
        Assert.False(File.Exists(store.PathOf(_ws.Session.SessionId!)));
    }
}
