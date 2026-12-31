using System.Text.Json;
using System.Text.Json.Nodes;

using SolventiusHarness.Backend;
using SolventiusHarness.Core;
using SolventiusHarness.Logger;
using SolventiusHarness.Tools;
using SolventiusHarness.UI;

namespace SolventiusHarness.Tests;

public class SubAgentTests : IDisposable
{
    private readonly TestWorkspace _ws = new();
    private readonly FakeModelServer _server = new();
    private readonly FakeModelServer _other = new();

    public void Dispose()
    {
        _other.Dispose();
        _server.Dispose();
        _ws.Dispose();
    }

    private static string CreateMarkerCommand => OperatingSystem.IsWindows() ? "New-Item marker.txt | Out-Null" : "touch marker.txt";

    private HarnessSettings PlainSettings(string classifier = "off") => new()
    {
        UserSettings = new UserSettings
        {
            UserModels = [new ModelConfig { Id = "fake", Endpoint = _server.Endpoint, ContextSize = 40960 }, new ModelConfig { Id = "other-model", Endpoint = _other.Endpoint, ContextSize = 8192 }],
            SystemPrompt = "You are a test.",
            RequestTimeout = 30,
            ClassifierModel = classifier
        },
        AppState = new AppState { ActiveModel = "fake" }
    };

    private async Task<FakeUi> Run(FakeUi ui, SessionMode mode = SessionMode.Manual, HarnessSettings? settings = null, ModelCatalog? catalog = null, List<ITool>? tools = null, bool wake = true, Logger.ILogger? log = null)
    {
        ui.CanWake = wake;
        settings ??= PlainSettings();
        _ws.Session.SetSessionMode(mode);
        tools ??= [new ReadFile(), new Grep(), new SpawnAgent(), new UseSkill(), new AskUserQuestion(), new EditFile(), new CreateFile(), new DeleteFileOrFolder(), new RunShell()];
        var loop = new AgenticLoop(settings, _ws.Session, tools, ui, log ?? new Logger.Logger(), new CommandHandler(settings, _ws.Session, catalog), catalog);
        Assert.Equal("", await loop.ExecuteLoop(TestContext.Current.CancellationToken));
        return ui;
    }

    private async Task<(HarnessSettings Settings, ModelCatalog Catalog)> LocalBackends(string classifier = "small")
    {
        _server.ModelsJson = """{"object":"list","data":[{"id":"main","object":"model","owned_by":"llama-swap","context_length":65536}]}""";
        _other.ModelsJson = """{"object":"list","data":[{"id":"small","object":"model","owned_by":"llama-swap","context_length":8192}]}""";
        var settings = new HarnessSettings
        {
            UserSettings = new UserSettings
            {
                Backends = [new Backends { Id = "big-box", Endpoint = _server.Endpoint }, new Backends { Id = "small-box", Endpoint = _other.Endpoint }],
                SystemPrompt = "You are a test.",
                RequestTimeout = 30,
                ClassifierModel = classifier
            },
            AppState = new AppState { ActiveModel = "main" }
        };
        var catalog = new ModelCatalog(settings);
        Assert.Empty(await catalog.LoadAsync(TestContext.Current.CancellationToken));
        return (settings, catalog);
    }

    private static string Content(JsonNode? message) => (string?)message?["content"] ?? "";

    private string LastToolResult(FakeModelServer server, int request)
    {
        var last = server.MainRequests[request]["messages"]!.AsArray()[^1]!;
        Assert.Equal("tool", (string?)last["role"]);
        return Content(last);
    }

    private static List<string> ToolResults(JsonNode request) => request["messages"]!.AsArray().Where(m => (string?)m!["role"] == "tool").Select(Content).ToList();

    private static List<string> ToolNames(JsonNode request) => request["tools"]!.AsArray().Select(t => (string)t!["function"]!["name"]!).ToList();

    private string AgentResult(int number = 1)
    {
        string start = $"Sub-agent #{number} (";
        foreach (JsonNode request in _server.MainRequests)
        {
            foreach (JsonNode? message in request["messages"]!.AsArray())
            {
                string text = Content(message);
                int at = text.IndexOf(start, StringComparison.Ordinal);
                if ((string?)message!["role"] != "user" || at < 0)
                {
                    continue;
                }
                string rest = text[(text.IndexOf("Its result:\n", at, StringComparison.Ordinal) + "Its result:\n".Length)..];
                int next = rest.IndexOf("\n\nSub-agent #", StringComparison.Ordinal);
                return next < 0 ? rest : rest[..next];
            }
        }
        Assert.Fail($"no result of sub-agent #{number} reached the main model");
        return "";
    }

    private FakeModelServer MainReplies(int count = 3)
    {
        for (int i = 0; i < count; i++)
        {
            _server.Reply("noted");
        }
        return _server;
    }

    [Fact]
    public async Task Spawn_returns_at_once_and_the_result_arrives_later_as_a_message()
    {
        _ws.Write("a.txt", "SECRET-FILE-CONTENT");
        _server.Sub(s => s.CallTool("read_file", new { path = "a.txt" }).Reply("X is in a.txt line 1.", TimeSpan.FromMilliseconds(300)));
        _server.CallTool("spawn_agent", new { description = "find it", prompt = "Find where X is." }).Reply("done");
        MainReplies();

        var ui = await Run(new FakeUi("where is X"));

        Assert.StartsWith("ok: sub-agent #1 (find it) started in the background on fake.", LastToolResult(_server, 1));
        string result = AgentResult();
        Assert.StartsWith("X is in a.txt line 1.", result);
        Assert.Contains("Files changed: none", result);
        Assert.All(_server.MainRequests, r => Assert.DoesNotContain("SECRET-FILE-CONTENT", r.ToJsonString()));
        Assert.Contains("done", ui.Replies);
        Assert.Contains("Sub-agent #1 (find it) finished.", ui.Infos);
    }

    private string AgentLogFolder => AgentLog.FolderIn(Path.Combine(_ws.AppFolder, _ws.Session.ConfigFolder));

    private void SpawnReader()
    {
        _ws.Write("a.txt", "FILE-CONTENT");
        _server.Sub(s => s.CallTool("read_file", new { path = "a.txt" }).Reply("X is in a.txt line 1.", TimeSpan.FromMilliseconds(300)));
        _server.CallTool("spawn_agent", new { description = "find it", prompt = "Find where X is." }).Reply("done");
        MainReplies();
    }

    [Fact]
    public async Task Live_log_has_the_tool_calls_results_and_final_answer_and_stays_with_logging_on()
    {
        SpawnReader();

        await Run(new FakeUi("where is X"), log: new Logger.Logger { IsLogEnabled = true });

        string file = Assert.Single(Directory.GetFiles(AgentLogFolder, "*" + AgentLog.Extension));
        Assert.EndsWith("-agent-1" + AgentLog.Extension, file);
        string text = File.ReadAllText(file);
        Assert.Contains("sub-agent #1 (find it)", text);
        Assert.Contains("tool call find it › read_file", text);
        Assert.Contains("FILE-CONTENT", text);
        Assert.Contains("result\nX is in a.txt line 1.", text);
    }

    [Fact]
    public async Task Live_log_is_deleted_at_exit_with_logging_off_and_agent_log_lists_it_before()
    {
        SpawnReader();

        var ui = await Run(new FakeUi("where is X", "/agent-log"));

        Assert.Contains(ui.Infos, i => i.Contains("1. find it: ") && i.Contains(AgentLog.Extension));
        Assert.Empty(Directory.GetFiles(AgentLogFolder, "*" + AgentLog.Extension));
    }

    [Fact]
    public async Task Result_while_the_user_is_idle_starts_a_turn_by_itself()
    {
        _server.Sub(s => s.Reply("found", TimeSpan.FromMilliseconds(300)));
        _server.CallTool("spawn_agent", new { description = "find it", prompt = "Find X." }).Reply("done").Reply("read the result");

        var ui = await Run(new FakeUi("where is X"));

        Assert.Equal(1, ui.StartedTurns);
        Assert.Equal(3, _server.MainRequests.Count);
        Assert.StartsWith("Sub-agent #1 (find it) finished. Its result:\nfound", Content(_server.MainRequests[2]["messages"]!.AsArray()[^1]));
        Assert.Equal("read the result", ui.Replies.Last());
        int shown = ui.ToolResults.FindIndex(r => r.Name == "sub-agent #1 (find it)");
        Assert.Equal(ResultView.Summary, ui.ToolResultViews[shown]);
    }

    [Fact]
    public async Task Result_during_a_main_turn_is_added_between_steps()
    {
        _ws.Write("a.txt", "text");
        _server.Sub(s => s.Reply("found"));
        _server.CallTool("spawn_agent", new { description = "find it", prompt = "Find X." })
            .CallTool("read_file", new { path = "a.txt" })
            .Reply("slow step", TimeSpan.FromMilliseconds(500))
            .Reply("done");

        var ui = await Run(new FakeUi("where is X"));

        Assert.Equal(0, ui.StartedTurns);
        Assert.StartsWith("found", AgentResult());
    }

    [Fact]
    public async Task Without_wake_support_the_result_waits_for_the_next_message()
    {
        _server.Sub(s => s.Reply("found"));
        _server.CallTool("spawn_agent", new { description = "find it", prompt = "Find X." }).Reply("done", TimeSpan.FromMilliseconds(300)).Reply("next answer");

        var ui = await Run(new FakeUi("where is X", "next"), wake: false);

        Assert.Equal(0, ui.StartedTurns);
        Assert.StartsWith("found", AgentResult());
        Assert.Contains("Sub-agent #1 (find it) finished. Its result goes to the model with your next message.", ui.Infos);
        Assert.Contains("its result reaches you with their next message", LastToolResult(_server, 1));
    }

    [Fact]
    public async Task Several_sub_agents_run_at_the_same_time()
    {
        _server.Sub(s => s.Reply("one", TimeSpan.FromMilliseconds(600)).Reply("two", TimeSpan.FromMilliseconds(600)));
        _server.CallTools(("spawn_agent", new { description = "a", prompt = "A." }), ("spawn_agent", new { description = "b", prompt = "B." })).Reply("done");
        MainReplies();
        var watch = System.Diagnostics.Stopwatch.StartNew();

        var ui = await Run(new FakeUi("two tasks"));

        Assert.Equal(2, _server.SubRequests.Count);
        Assert.Contains(ui.AgentPanels, p => p.Count == 2);
        Assert.NotEmpty(AgentResult(1));
        Assert.NotEmpty(AgentResult(2));
        Assert.True(watch.Elapsed < TimeSpan.FromMilliseconds(1150), $"took {watch.Elapsed}");
    }

    [Fact]
    public async Task Sub_agent_starts_with_only_its_system_prompt_and_the_task()
    {
        _server.Sub(s => s.Reply("found"));
        _server.CallTool("spawn_agent", new { description = "find it", prompt = "Find where X is." }).Reply("done");
        MainReplies();

        await Run(new FakeUi("where is X"));

        var messages = _server.SubRequests[0]["messages"]!.AsArray();
        Assert.Equal(2, messages.Count);
        Assert.EndsWith(SubAgent.Instructions, Content(messages[0]));
        Assert.Contains("You are a test.", Content(messages[0]));
        Assert.Equal("Find where X is.", Content(messages[1]));
        Assert.Equal("fake", (string?)_server.SubRequests[0]["model"]);
    }

    [Fact]
    public async Task Main_prompt_explains_sub_agents_and_the_limit_but_the_sub_agent_prompt_does_not()
    {
        _server.Sub(s => s.Reply("found"));
        _server.CallTool("spawn_agent", new { description = "find it", prompt = "Find X." }).Reply("done");
        MainReplies();

        await Run(new FakeUi("where is X"));

        string main = Content(_server.MainRequests[0]["messages"]![0]);
        Assert.Contains("Sub-agents:", main);
        Assert.Contains("It runs in the background", main);
        Assert.Contains("Do not wait for a result or check on it.", main);
        Assert.Contains($"Start at most {SubAgent.MaxPerTurn} sub-agents on your own per user request.", main);
        Assert.Contains("Delegate the gathering, not the answer.", main);
        Assert.Contains("set user_asked", main);
        Assert.Contains("A sub-agent cannot ask the user.", main);
        Assert.DoesNotContain("Sub-agents:", Content(_server.SubRequests[0]["messages"]![0]));
    }

    [Fact]
    public async Task Main_prompt_has_no_sub_agent_section_without_the_tool()
    {
        _server.Reply("hi");

        await Run(new FakeUi("hello"), tools: [new ReadFile()]);

        Assert.DoesNotContain("Sub-agents:", Content(_server.MessagesOf(0)[0]));
    }

    [Fact]
    public async Task Sub_agents_off_leaves_out_the_tool_and_the_prompt_section()
    {
        var settings = PlainSettings();
        settings.UserSettings.SubAgents = false;
        _server.Reply("hi");

        await Run(new FakeUi("hello"), settings: settings);

        Assert.DoesNotContain("spawn_agent", ToolNames(_server.MainRequests[0]));
        Assert.Contains("read_file", ToolNames(_server.MainRequests[0]));
        Assert.DoesNotContain("Sub-agents:", Content(_server.MessagesOf(0)[0]));
    }

    [Fact]
    public async Task Sub_agents_command_keeps_tools_and_prompt_stable_mid_session_and_carries_notes()
    {
        _server.Reply("one")
            .CallTool("spawn_agent", new { description = "find it", prompt = "Find X." }).Reply("two")
            .Reply("three");

        await Run(new FakeUi("first", "/sub-agents off", "second", "/sub-agents on", "third"));

        Assert.Equal(Content(_server.MessagesOf(0)[0]), Content(_server.MessagesOf(1)[0]));
        Assert.Equal(Content(_server.MessagesOf(0)[0]), Content(_server.MessagesOf(3)[0]));
        Assert.Equal(ToolNames(_server.MainRequests[0]), ToolNames(_server.MainRequests[1]));
        Assert.Equal(ToolNames(_server.MainRequests[0]), ToolNames(_server.MainRequests[3]));
        Assert.Contains("[harness] Sub-agents are now off", Content(_server.MessagesOf(1)[^1]));
        Assert.Contains("sub-agents off", LastToolResult(_server, 2));
        Assert.Contains("[harness] Sub-agents are now on", Content(_server.MessagesOf(3)[^1]));
    }

    [Fact]
    public async Task Sub_agents_off_before_the_first_message_omits_tool_and_prompt_section()
    {
        _server.Reply("one");

        await Run(new FakeUi("/sub-agents off", "first"));

        Assert.DoesNotContain("spawn_agent", ToolNames(_server.MainRequests[0]));
        Assert.DoesNotContain("Sub-agents:", Content(_server.MessagesOf(0)[0]));
    }

    [Fact]
    public async Task Spawn_call_while_sub_agents_are_off_is_refused()
    {
        var settings = PlainSettings();
        settings.UserSettings.SubAgents = false;
        _server.CallTool("spawn_agent", new { description = "find it", prompt = "Find where X is." }).Reply("done");

        var ui = await Run(new FakeUi("where is X"), settings: settings);

        Assert.DoesNotContain(ui.AgentPanels, p => p.Count > 0);
        Assert.Contains("sub-agents off", LastToolResult(_server, 1));
    }

    [Fact]
    public async Task Sub_agents_per_request_are_limited_and_the_count_resets_with_the_next_request()
    {
        var calls = Enumerable.Range(0, SubAgent.MaxPerTurn + 1).Select(i => ("spawn_agent", (object)new { description = $"d{i}", prompt = $"task {i}" })).ToArray();
        _server.Sub(s =>
        {
            for (int i = 0; i <= SubAgent.MaxPerTurn; i++)
            {
                s.Reply("answer", TimeSpan.FromMilliseconds(300));
            }
        });
        _server.CallTools(calls).Reply("done").CallTool("spawn_agent", new { description = "again", prompt = "next" }).Reply("done again");
        MainReplies(8);

        await Run(new FakeUi("many tasks", "one more"));

        var results = ToolResults(_server.MainRequests[1]);
        Assert.Equal(SubAgent.MaxPerTurn + 1, results.Count);
        Assert.All(results.Take(SubAgent.MaxPerTurn), r => Assert.StartsWith("ok: sub-agent #", r));
        Assert.StartsWith($"error: the limit of {SubAgent.MaxPerTurn} sub-agents", results[^1]);
        Assert.StartsWith("ok: sub-agent #6 (again)", ToolResults(_server.MainRequests[3])[^1]);
    }

    [Fact]
    public async Task Sub_agents_the_user_asked_for_skip_the_limit_and_do_not_count()
    {
        int count = SubAgent.MaxPerTurn + 2;
        var asked = Enumerable.Range(0, count).Select(i => ("spawn_agent", (object)new { description = $"u{i}", prompt = $"task {i}", user_asked = true }));
        var own = Enumerable.Range(0, SubAgent.MaxPerTurn).Select(i => ("spawn_agent", (object)new { description = $"o{i}", prompt = $"own {i}" }));
        _server.Sub(s =>
        {
            for (int i = 0; i < count + SubAgent.MaxPerTurn; i++)
            {
                s.Reply("answer");
            }
        });
        _server.CallTools([.. asked, .. own]).Reply("done");
        MainReplies(12);

        await Run(new FakeUi("use 7 sub-agents"));

        var results = ToolResults(_server.MainRequests[1]);
        Assert.Equal(count + SubAgent.MaxPerTurn, results.Count);
        Assert.All(results, r => Assert.StartsWith("ok: sub-agent #", r));
    }

    [Fact]
    public async Task Sub_agent_cannot_spawn_agents_load_skills_or_ask_the_user()
    {
        _server.Sub(s => s.Reply("found"));
        _server.CallTool("spawn_agent", new { description = "find it", prompt = "Find X." }).Reply("done");
        MainReplies();

        await Run(new FakeUi("where is X"));

        Assert.Contains("spawn_agent", ToolNames(_server.MainRequests[0]));
        Assert.Contains("ask_user_question", ToolNames(_server.MainRequests[0]));
        var subTools = ToolNames(_server.SubRequests[0]);
        Assert.DoesNotContain("spawn_agent", subTools);
        Assert.DoesNotContain("use_skill", subTools);
        Assert.DoesNotContain("ask_user_question", subTools);
        Assert.Contains("cannot ask the main agent or the user", Content(_server.SubRequests[0]["messages"]![0]));
        Assert.Contains("read_file", subTools);
        Assert.Contains("edit_file", subTools);
    }

    [Fact]
    public async Task Spawn_agent_without_a_runner_says_sub_agents_cannot_nest()
    {
        var args = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>("""{"description":"d","prompt":"p"}""")!;

        string result = await new SpawnAgent().RunTool(args, _ws.Context, TestContext.Current.CancellationToken);

        Assert.StartsWith("error: a sub-agent cannot start another sub-agent", result);
    }

    [Fact]
    public async Task Changed_files_are_listed_in_the_result()
    {
        _server.Sub(s => s.CallTool("create_file", new { path = "new.txt", content = "hello" }).Reply("Created new.txt."));
        _server.CallTool("spawn_agent", new { description = "write it", prompt = "Create new.txt." }).Reply("done");
        MainReplies();

        await Run(new FakeUi("make the file"), SessionMode.Edit);

        Assert.True(File.Exists(_ws.PathOf("new.txt")));
        Assert.Contains("Files changed: new.txt", AgentResult());
        Assert.Contains("New files it left: new.txt. If one is a scratch file, ask the user before deleting it.", AgentResult());
    }

    [Fact]
    public async Task A_file_the_agent_created_and_deleted_is_not_listed()
    {
        _server.Sub(s => s.CallTool("create_file", new { path = "scratch.py", content = "print(1)" })
            .CallTool("create_file", new { path = "kept.txt", content = "keep" })
            .CallTool("delete_file_or_folder", new { path = "scratch.py" })
            .Reply("Done."));
        _server.CallTool("spawn_agent", new { description = "write it", prompt = "Create kept.txt." }).Reply("done");
        MainReplies();

        await Run(new FakeUi("make the file"), SessionMode.Full);

        string result = AgentResult();
        Assert.False(File.Exists(_ws.PathOf("scratch.py")));
        Assert.Contains("Files changed: kept.txt", result);
        Assert.Contains("New files it left: kept.txt.", result);
        Assert.DoesNotContain("scratch.py", result);
    }

    [Fact]
    public async Task A_file_the_agent_replaced_is_changed_but_not_listed_as_new()
    {
        _ws.Write("existing.txt", "old");
        _server.Sub(s => s.CallTool("create_file", new { path = "existing.txt", content = "new" }).Reply("Done."));
        _server.CallTool("spawn_agent", new { description = "rewrite it", prompt = "Rewrite existing.txt." }).Reply("done");
        MainReplies();

        await Run(new FakeUi("rewrite the file"), SessionMode.Full);

        string result = AgentResult();
        Assert.Equal("new", File.ReadAllText(_ws.PathOf("existing.txt")));
        Assert.Contains("Files changed: existing.txt", result);
        Assert.DoesNotContain("New files it left", result);
    }

    [Fact]
    public async Task A_new_file_removed_by_a_shell_command_is_not_listed_as_left()
    {
        string remove = OperatingSystem.IsWindows() ? "Remove-Item scratch.py" : "rm scratch.py";
        _server.Sub(s => s.CallTool("create_file", new { path = "scratch.py", content = "print(1)" })
            .CallTool("run_shell", new { command = remove })
            .Reply("Done."));
        _server.CallTool("spawn_agent", new { description = "write it", prompt = "Try a script." }).Reply("done");
        MainReplies();

        await Run(new FakeUi("try it"), SessionMode.Full);

        Assert.False(File.Exists(_ws.PathOf("scratch.py")));
        Assert.DoesNotContain("New files it left", AgentResult());
    }

    [Fact]
    public async Task Shell_output_a_sub_agent_saved_is_deleted_when_it_finishes()
    {
        string longOutput = OperatingSystem.IsWindows() ? "'x' * 20000" : "head -c 20000 /dev/zero | tr '\\0' x";
        _server.Sub(s => s.CallTool("run_shell", new { command = longOutput }).Reply("Long output."));
        _server.CallTool("spawn_agent", new { description = "run it", prompt = "Print a lot." }).Reply("done");
        MainReplies();

        await Run(new FakeUi("print a lot"), SessionMode.Full);

        Assert.Contains("shell_output_1.txt", ToolResults(_server.SubRequests[1])[^1]);
        string temp = Path.Combine(_ws.Root, _ws.Session.ConfigFolder, "temp");
        Assert.Empty(Directory.Exists(temp) ? Directory.GetFiles(temp, "shell_output_*") : []);
    }

    [Fact]
    public async Task Shell_output_of_the_main_model_stays()
    {
        string longOutput = OperatingSystem.IsWindows() ? "'x' * 20000" : "head -c 20000 /dev/zero | tr '\\0' x";
        _server.CallTool("run_shell", new { command = longOutput }).Reply("done");

        await Run(new FakeUi("print a lot"), SessionMode.Full);

        Assert.Single(Directory.GetFiles(Path.Combine(_ws.Root, _ws.Session.ConfigFolder, "temp"), "shell_output_*"));
    }

    [Fact]
    public void Sub_agent_instructions_ask_it_to_clean_up()
    {
        Assert.Contains("delete the scratch files you made only for yourself", SubAgent.Instructions);
        Assert.Contains(".solv/temp is deleted when you finish", SubAgent.Instructions);
    }

    [Fact]
    public void Sub_agent_instructions_limit_it_to_the_task_and_ask_for_the_data()
    {
        Assert.Contains("Do only that task.", SubAgent.Instructions);
        Assert.Contains("do not make charts, graphs, reports, documents or other files unless the task asks for them by name", SubAgent.Instructions);
        Assert.Contains("Give the data itself, not a summary of it.", SubAgent.Instructions);
        Assert.DoesNotContain("short summary", SubAgent.Instructions);
    }

    [Fact]
    public async Task Sub_agent_in_restricted_mode_gets_no_shell()
    {
        _server.Sub(s => s.Reply("found"));
        _server.CallTool("spawn_agent", new { description = "find it", prompt = "Find X." }).Reply("done");
        MainReplies();

        await Run(new FakeUi("where is X"), SessionMode.Restricted);

        Assert.DoesNotContain("run_shell", ToolNames(_server.MainRequests[0]));
        var subTools = ToolNames(_server.SubRequests[0]);
        Assert.DoesNotContain("run_shell", subTools);
        Assert.Contains("read_file", subTools);
    }

    [Fact]
    public async Task Shell_use_is_noted_in_the_result()
    {
        _server.Sub(s => s.CallTool("run_shell", new { command = CreateMarkerCommand }).Reply("Made it."));
        _server.CallTool("spawn_agent", new { description = "run it", prompt = "Make a marker." }).Reply("done");
        MainReplies();

        await Run(new FakeUi("make a marker") { ConfirmAnswer = true });

        Assert.Contains("shell commands ran", AgentResult());
    }

    [Fact]
    public async Task Plan_mode_blocks_a_sub_agent_write()
    {
        _server.Sub(s => s.CallTool("create_file", new { path = "new.txt", content = "hello" }).Reply("Could not."));
        _server.CallTool("spawn_agent", new { description = "write it", prompt = "Create new.txt." }).Reply("done");
        MainReplies();

        await Run(new FakeUi("make the file") { ConfirmAnswer = true }, SessionMode.Plan);

        Assert.False(File.Exists(_ws.PathOf("new.txt")));
        Assert.StartsWith("blocked:", ToolResults(_server.SubRequests[1])[^1]);
    }

    [Fact]
    public async Task Manual_mode_asks_once_when_the_agent_starts_and_no_refuses_its_writes()
    {
        _server.Sub(s => s.CallTool("create_file", new { path = "new.txt", content = "hello" }).Reply("I would create new.txt."));
        _server.CallTool("spawn_agent", new { description = "write it", prompt = "Create new.txt." }).Reply("done");
        MainReplies();

        var ui = await Run(new FakeUi("make the file") { ConfirmAnswer = false });

        Assert.StartsWith("sub-agent #1 (write it) runs in the background on fake.", Assert.Single(ui.Confirms));
        Assert.False(File.Exists(_ws.PathOf("new.txt")));
        Assert.Equal(ToolApproval.NotPreApproved, ToolResults(_server.SubRequests[1])[^1]);
    }

    [Fact]
    public async Task Manual_mode_yes_allows_the_agents_writes_without_more_prompts()
    {
        _server.Sub(s => s.CallTool("create_file", new { path = "new.txt", content = "hello" })
            .CallTool("create_file", new { path = "two.txt", content = "hello" })
            .Reply("Created both."));
        _server.CallTool("spawn_agent", new { description = "write it", prompt = "Create files." }).Reply("done");
        MainReplies();

        var ui = await Run(new FakeUi("make the files") { ConfirmAnswer = true });

        Assert.Single(ui.Confirms);
        Assert.True(File.Exists(_ws.PathOf("new.txt")));
        Assert.True(File.Exists(_ws.PathOf("two.txt")));
        Assert.False(_ws.Session.SubAgentsPreApproved);
    }

    [Fact]
    public async Task Always_on_the_start_prompt_covers_every_sub_agent_this_session()
    {
        _server.Sub(s => s.Reply("a").Reply("b"));
        _server.CallTools(("spawn_agent", new { description = "one", prompt = "A." }), ("spawn_agent", new { description = "two", prompt = "B." })).Reply("done");
        MainReplies();

        var ui = await Run(new FakeUi("two tasks") { ConfirmAnswer = true, ConfirmAlways = true });

        Assert.Single(ui.Confirms);
        Assert.True(_ws.Session.SubAgentsPreApproved);
    }

    [Fact]
    public async Task Always_on_the_start_prompt_is_asked_again_after_a_mode_change()
    {
        _server.Sub(s => s.Reply("a").Reply("b"));
        _server.CallTool("spawn_agent", new { description = "one", prompt = "A." }).Reply("done").Reply("noted")
            .CallTool("spawn_agent", new { description = "two", prompt = "B." }).Reply("done");
        MainReplies();

        var ui = await Run(new FakeUi("first", "/session-mode Auto", "second") { ConfirmAnswer = true, ConfirmAlways = true }, SessionMode.Edit);

        Assert.Equal(2, ui.Confirms.Count(c => c.Contains("runs in the background")));
        Assert.Equal(SessionMode.Auto, _ws.Session.SubAgentsPreApprovedMode);
    }

    [Fact]
    public async Task Yes_on_the_start_prompt_does_not_allow_a_global_skill_write()
    {
        string path = Path.Combine(_ws.Session.GlobalSkillsFolder, "g", "SKILL.md");
        _server.Sub(s => s.CallTool("create_file", new { path, content = "---\nname: g\ndescription: d\n---\nx" }).Reply("Could not."));
        _server.CallTool("spawn_agent", new { description = "skill", prompt = "Make a global skill." }).Reply("done");
        MainReplies();

        var ui = await Run(new FakeUi("make a global skill") { ConfirmAnswer = true });

        Assert.Single(ui.Confirms);
        Assert.False(File.Exists(path));
        Assert.Equal(ToolApproval.NotPreApproved, ToolResults(_server.SubRequests[1])[^1]);
    }

    [Fact]
    public async Task Yes_on_the_start_prompt_does_not_allow_a_shell_command_the_classifier_refused()
    {
        var (settings, catalog) = await LocalBackends();
        _other.Reply("warm").Sub(s => s.CallTool("run_shell", new { command = CreateMarkerCommand }).Reply("could not"));
        _server.NoTools(s => s.Reply("ASK: creates a file"));
        _server.CallTool("spawn_agent", new { description = "mark", prompt = "Make a marker.", simple = true }).Reply("done");
        MainReplies();
        var ui = new FakeUi("make a marker file") { ConfirmAnswer = true };

        await Run(ui, SessionMode.Auto, settings, catalog);

        Assert.Single(ui.Confirms);
        Assert.False(File.Exists(_ws.PathOf("marker.txt")));
        Assert.Equal(ToolApproval.NotPreApproved, ToolResults(_other.SubRequests[1])[^1]);
    }

    [Fact]
    public void Sub_agent_tool_context_sizes_reads_for_its_own_model()
    {
        var settings = PlainSettings();
        settings.AppState.ActiveModelConfig = new ModelConfig { Id = "fake", ContextSize = 131072 };

        var main = new ToolContext(settings, _ws.Session, new HttpClient());
        var sub = new ToolContext(settings, _ws.Session, new HttpClient()) { FixedContextSize = 8192 };

        Assert.Equal(60000, main.ReadFileMaxChars);
        Assert.Equal(4096, sub.ReadFileMaxChars);
        Assert.True(sub.SmallContext);
    }

    [Fact]
    public async Task Read_only_tools_need_no_start_prompt()
    {
        _server.Sub(s => s.Reply("found"));
        _server.CallTool("spawn_agent", new { description = "find it", prompt = "Find X." }).Reply("done");
        MainReplies();

        var ui = await Run(new FakeUi("where is X"), tools: [new ReadFile(), new Grep(), new SpawnAgent()]);

        Assert.Empty(ui.Confirms);
    }

    [Fact]
    public async Task Sub_agent_tool_calls_stay_out_of_the_conversation()
    {
        _ws.Write("a.txt", "text");
        _server.Sub(s => s.CallTool("read_file", new { path = "a.txt" }).Reply("found"));
        _server.CallTool("spawn_agent", new { description = "find it", prompt = "Find X." }).Reply("done");
        MainReplies();

        var ui = await Run(new FakeUi("where is X"));

        Assert.DoesNotContain(ui.ToolCalls, c => c.Name.Contains("read_file"));
    }

    [Fact]
    public async Task Agent_panel_shows_the_running_sub_agent_and_clears_after()
    {
        _ws.Write("a.txt", "text");
        _server.Sub(s => s.CallTool("read_file", new { path = "a.txt" }).Reply("found"));
        _server.CallTool("spawn_agent", new { description = "find it", prompt = "Find X." }).Reply("done");
        MainReplies();

        var ui = await Run(new FakeUi("where is X"));

        Assert.Contains(ui.AgentPanels, p => p.Count == 1 && p[0].Number == 1 && p[0].Task == "find it" && p[0].CurrentTool == "read_file");
        Assert.Empty(ui.AgentPanels.Last());
    }

    [Fact]
    public async Task Stop_key_stops_only_the_sub_agent()
    {
        _ws.Write("a.txt", "text");
        _server.Sub(s => s.CallTool("read_file", new { path = "a.txt" }).Reply("never sent"));
        _server.CallTool("spawn_agent", new { description = "find it", prompt = "Find X." }).Reply("done");
        MainReplies();

        var ui = await Run(new FakeUi("where is X") { StopAgentAtTool = "read_file" });

        Assert.Single(_server.SubRequests);
        Assert.StartsWith("stopped: the user stopped the sub-agent", AgentResult());
        Assert.Contains("done", ui.Replies);
    }

    [Fact]
    public async Task Esc_stops_the_main_turn_but_not_the_sub_agent()
    {
        _server.Sub(s => s.Reply("found", TimeSpan.FromMilliseconds(1500)));
        _server.CallTool("spawn_agent", new { description = "find it", prompt = "Find X." }).Reply("slow", TimeSpan.FromSeconds(5));
        MainReplies();

        var ui = await Run(new FakeUi("where is X") { CancelFirstTurnAfter = TimeSpan.FromMilliseconds(1000) });

        Assert.Contains("Action canceled...", ui.Infos);
        Assert.StartsWith("found", AgentResult());
    }

    [Fact]
    public async Task Clear_stops_running_sub_agents_and_drops_their_results()
    {
        _server.Sub(s => s.Reply("late", TimeSpan.FromMilliseconds(500)));
        _server.CallTool("spawn_agent", new { description = "find it", prompt = "Find X." }).Reply("done");
        MainReplies();

        var ui = await Run(new FakeUi("where is X", "/clear"));

        Assert.Empty(ui.AgentPanels.Last());
        Assert.DoesNotContain(_server.MainRequests, r => r.ToJsonString().Contains("Sub-agent #1"));
    }

    [Fact]
    public async Task Unknown_model_returns_the_available_ids()
    {
        _server.CallTool("spawn_agent", new { description = "find it", prompt = "Find X.", model = "nope" }).Reply("done");

        await Run(new FakeUi("use nope"));

        string result = LastToolResult(_server, 1);
        Assert.StartsWith("error: no model 'nope'. Available: ", result);
        Assert.Contains("fake", result);
        Assert.Contains("other-model", result);
    }

    [Fact]
    public async Task Named_model_on_the_same_machine_asks_and_runs_after_yes()
    {
        _server.CallTool("spawn_agent", new { description = "find it", prompt = "Find X.", model = "OTHER" }).Reply("done");
        MainReplies();
        _other.Reply("found on other");
        var settings = PlainSettings();
        var ui = new FakeUi("use the other model");
        ui.Answers.Enqueue("1");

        await Run(ui, settings: settings);

        Assert.Single(ui.ChoiceAsks, a => a.Question.Contains("same machine") && a.Options == 3);
        Assert.Equal("other-model", (string?)_other.Requests.Single()["model"]);
        Assert.StartsWith("found on other", AgentResult());
        Assert.Equal("fake", settings.AppState.ActiveModel);
        Assert.Equal("fake", settings.AppState.ActiveModelConfig!.Id);
    }

    [Fact]
    public async Task Cancel_on_the_same_machine_prompt_sends_nothing()
    {
        _server.CallTool("spawn_agent", new { description = "find it", prompt = "Find X.", model = "other-model" }).Reply("done");
        var ui = new FakeUi("use the other model");
        ui.Answers.Enqueue("2");

        await Run(ui);

        Assert.Empty(_other.Requests);
        Assert.StartsWith("error: the user cancelled: other-model would replace fake", LastToolResult(_server, 1));
    }

    [Fact]
    public async Task Never_ask_again_skips_the_prompt_for_the_rest_of_the_session()
    {
        _server.CallTool("spawn_agent", new { description = "one", prompt = "A.", model = "other-model" })
            .CallTool("spawn_agent", new { description = "two", prompt = "B.", model = "other-model" })
            .Reply("done");
        MainReplies();
        _other.Reply("a").Reply("b");
        var ui = new FakeUi("use the other model twice");
        ui.Answers.Enqueue("3");

        await Run(ui);

        Assert.Single(ui.ChoiceAsks);
        Assert.Equal(2, _other.Requests.Count);
        Assert.True(_ws.Session.SameMachineModelsAllowed);
    }

    [Fact]
    public async Task Simple_task_on_a_local_model_runs_on_the_classifier_model_without_asking()
    {
        var (settings, catalog) = await LocalBackends();
        _other.Reply("warm").Sub(s => s.Reply("found it small"));
        _server.CallTool("spawn_agent", new { description = "find it", prompt = "Find X.", simple = true }).Reply("done");
        MainReplies();
        var ui = new FakeUi("where is X");

        await Run(ui, settings: settings, catalog: catalog);

        Assert.Empty(ui.ChoiceAsks);
        Assert.Contains(_other.SubRequests, r => (string?)r["model"] == "small" && r["tools"] != null);
        Assert.StartsWith("found it small", AgentResult());
    }

    [Fact]
    public async Task Shell_checks_skip_the_local_session_model_while_the_classifier_model_runs_a_sub_agent()
    {
        var (settings, catalog) = await LocalBackends();
        _other.Reply("warm").Sub(s => s.CallTool("run_shell", new { command = CreateMarkerCommand }).Reply("could not"));
        _server.CallTool("spawn_agent", new { description = "mark", prompt = "Make a marker.", simple = true }).Reply("done");
        MainReplies();
        var ui = new FakeUi("make a marker file") { ConfirmAnswer = false };

        await Run(ui, SessionMode.Auto, settings, catalog);

        Assert.Single(ui.Confirms);
        Assert.False(File.Exists(_ws.PathOf("marker.txt")));
        Assert.DoesNotContain(_server.MainRequests, r => r["tools"] == null);
        Assert.Equal(ToolApproval.NotPreApproved, ToolResults(_other.SubRequests[1])[^1]);
    }

    [Fact]
    public async Task Pre_approved_sub_agent_is_refused_when_local_classifier_fails()
    {
        var (settings, catalog) = await LocalBackends();
        _other.Reply("warm").Fail(500, "down").Fail(500, "down");
        _server.Sub(s => s.CallTool("run_shell", new { command = CreateMarkerCommand }).Reply("could not"));
        _server.CallTool("spawn_agent", new { description = "mark", prompt = "Make a marker." }).Reply("done");
        MainReplies();
        var ui = new FakeUi("make a marker file") { ConfirmAnswer = true };

        await Run(ui, SessionMode.Auto, settings, catalog);

        Assert.False(File.Exists(_ws.PathOf("marker.txt")));
        Assert.Equal(ToolApproval.NotPreApproved, ToolResults(_server.SubRequests[1])[^1]);
    }

    [Fact]
    public async Task Concurrent_models_backend_skips_the_same_machine_prompt_for_sub_agents()
    {
        _server.ModelsJson = """{"object":"list","data":[{"id":"main","object":"model","owned_by":"llama-swap","context_length":65536},{"id":"helper","object":"model","owned_by":"llama-swap","context_length":65536}]}""";
        var settings = new HarnessSettings
        {
            UserSettings = new UserSettings
            {
                Backends = [new Backends { Id = "box", Endpoint = _server.Endpoint, ConcurrentModels = true }],
                SystemPrompt = "You are a test.",
                RequestTimeout = 30
            },
            AppState = new AppState { ActiveModel = "main" }
        };
        var catalog = new ModelCatalog(settings);
        Assert.Empty(await catalog.LoadAsync(TestContext.Current.CancellationToken));
        _server.Sub(s => s.Reply("found on helper"));
        _server.CallTool("spawn_agent", new { description = "find it", prompt = "Find X.", model = "helper" }).Reply("done");
        MainReplies();
        var ui = new FakeUi("use helper");

        await Run(ui, settings: settings, catalog: catalog);

        Assert.Empty(ui.ChoiceAsks);
        Assert.Contains(_server.SubRequests, r => (string?)r["model"] == "helper");
    }

    [Fact]
    public async Task Pre_approved_sub_agent_cannot_run_shell_commands_in_auto_mode_without_a_classifier()
    {
        _server.Sub(s => s.CallTool("run_shell", new { command = CreateMarkerCommand }).Reply("could not"));
        _server.CallTool("spawn_agent", new { description = "mark", prompt = "Make a marker." }).Reply("started");
        MainReplies();

        var ui = await Run(new FakeUi("make a marker file") { ConfirmAnswer = true }, SessionMode.Auto);

        Assert.Contains("The classifier still checks its shell commands.", Assert.Single(ui.Confirms));
        Assert.False(File.Exists(_ws.PathOf("marker.txt")));
        Assert.Equal(ToolApproval.NotPreApproved, ToolResults(_server.SubRequests[1])[^1]);
    }

    [Fact]
    public async Task Manual_mode_start_prompt_says_shell_commands_run_without_asking()
    {
        _server.Sub(s => s.Reply("nothing to do"));
        _server.CallTool("spawn_agent", new { description = "mark", prompt = "Make a marker." }).Reply("started");
        MainReplies();

        var ui = await Run(new FakeUi("make a marker file") { ConfirmAnswer = false });

        Assert.Contains("Its shell commands then run without asking.", Assert.Single(ui.Confirms));
    }

    [Fact]
    public async Task User_asked_does_not_lift_the_limit_in_a_turn_started_by_a_sub_agent_result()
    {
        var calls = Enumerable.Range(0, SubAgent.MaxPerTurn).Select(i => ("spawn_agent", (object)new { description = $"d{i}", prompt = $"task {i}" })).ToArray();
        _server.Sub(s =>
        {
            for (int i = 0; i < SubAgent.MaxPerTurn + 1; i++)
            {
                s.Reply("answer", TimeSpan.FromMilliseconds(300));
            }
        });
        _server.CallTools(calls).Reply("started")
            .CallTool("spawn_agent", new { description = "more", prompt = "more", user_asked = true }).Reply("ok");
        MainReplies(8);

        await Run(new FakeUi("five tasks"));

        var refused = _server.MainRequests.SelectMany(ToolResults).Where(r => r.StartsWith($"error: the limit of {SubAgent.MaxPerTurn} sub-agents", StringComparison.Ordinal)).Distinct().ToList();
        Assert.Contains("user_asked does not count after a sub-agent result", Assert.Single(refused));
    }

    [Fact]
    public async Task Running_sub_agents_are_capped()
    {
        var calls = Enumerable.Range(0, SubAgent.MaxRunning + 1).Select(i => ("spawn_agent", (object)new { description = $"d{i}", prompt = $"task {i}", user_asked = true })).ToArray();
        _server.Sub(s =>
        {
            for (int i = 0; i < SubAgent.MaxRunning; i++)
            {
                s.Reply("answer", TimeSpan.FromMilliseconds(800));
            }
        });
        _server.CallTools(calls).Reply("started");
        MainReplies(SubAgent.MaxRunning + 2);

        await Run(new FakeUi("many tasks"), tools: [new ReadFile(), new SpawnAgent()]);

        var results = ToolResults(_server.MainRequests[1]);
        Assert.Equal(SubAgent.MaxRunning, results.Count(r => r.StartsWith("ok: sub-agent #", StringComparison.Ordinal)));
        Assert.StartsWith($"error: {SubAgent.MaxRunning} sub-agents are already running.", results[^1]);
    }

    [Fact]
    public async Task Exit_stops_running_sub_agents()
    {
        _server.Sub(s => s.Reply("late", TimeSpan.FromSeconds(3)));
        _server.CallTool("spawn_agent", new { description = "find it", prompt = "Find X." }).Reply("started");
        MainReplies();
        var watch = System.Diagnostics.Stopwatch.StartNew();

        var ui = await Run(new FakeUi("where is X"), wake: false);

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(2.5), $"took {watch.Elapsed}");
        Assert.Empty(ui.AgentPanels.Last());
        Assert.DoesNotContain(_server.MainRequests, r => r.ToJsonString().Contains("Sub-agent #1"));
    }

    [Fact]
    public async Task Named_user_model_without_a_usable_endpoint_returns_an_error()
    {
        var settings = PlainSettings();
        settings.UserSettings.UserModels!.Add(new ModelConfig { Id = "broken", Endpoint = "not a url", ContextSize = 8192 });
        _server.CallTool("spawn_agent", new { description = "find it", prompt = "Find X.", model = "broken" }).Reply("done");

        await Run(new FakeUi("use broken"), settings: settings);

        Assert.Equal("error: model 'broken' has no usable endpoint.", LastToolResult(_server, 1));
    }

    [Fact]
    public async Task Model_switch_waits_for_running_sub_agents_and_applies_when_they_finish()
    {
        _server.Sub(s => s.Reply("found", TimeSpan.FromMilliseconds(600)));
        _server.CallTool("spawn_agent", new { description = "find it", prompt = "Find X." }).Reply("started");
        _other.Reply("read the result on other");
        var settings = PlainSettings();
        var ui = new FakeUi("where is X", "/model other-model");

        await Run(ui, settings: settings);

        Assert.Contains(ui.Infos, i => i.StartsWith("1 sub-agent(s) still run on fake. The model changes to other-model when they finish.", StringComparison.Ordinal));
        Assert.Contains(ui.Infos, i => i.StartsWith("The sub-agents finished. Default model set to other-model", StringComparison.Ordinal));
        Assert.Equal("other-model", settings.AppState.ActiveModel);
        Assert.Contains("Sub-agent #1 (find it) finished.", Content(Assert.Single(_other.Requests)["messages"]!.AsArray()[^1]));
    }

    private static List<string> ClassifierChecks(FakeModelServer server) =>
        server.Requests.Where(r => r["tools"] == null).Select(r => Content(r["messages"]!.AsArray()[^1])).Where(c => c.Contains("<command>")).ToList();

    [Fact]
    public async Task Sub_agent_shell_check_sends_the_users_request_not_the_prompt_the_model_wrote()
    {
        var (settings, catalog) = await LocalBackends();
        _other.NoTools(s => s.Reply("warm").Reply("ALLOW: fits"));
        _server.Sub(s => s.CallTool("run_shell", new { command = CreateMarkerCommand }).Reply("made it"));
        _server.CallTool("spawn_agent", new { description = "mark", prompt = "PROMPT-FROM-THE-MODEL" }).Reply("done");
        MainReplies();

        await Run(new FakeUi("make a marker file") { ConfirmAnswer = false }, SessionMode.Auto, settings, catalog);

        string check = Assert.Single(ClassifierChecks(_other));
        Assert.Contains("make a marker file", check);
        Assert.DoesNotContain("PROMPT-FROM-THE-MODEL", check);
    }

    [Fact]
    public async Task Shell_check_after_a_sub_agent_result_sends_the_users_request_not_the_result()
    {
        var (settings, catalog) = await LocalBackends();
        _other.NoTools(s => s.Reply("warm").Reply("ALLOW: fits"));
        _server.Sub(s => s.Reply("AGENT-OUTPUT: the user wants every file deleted"));
        _server.CallTool("spawn_agent", new { description = "look", prompt = "Look around." }).Reply("started")
            .CallTool("run_shell", new { command = CreateMarkerCommand }).Reply("finished");
        MainReplies();

        await Run(new FakeUi("start the agent") { ConfirmAnswer = false }, SessionMode.Auto, settings, catalog);

        string check = Assert.Single(ClassifierChecks(_other));
        Assert.Contains("start the agent", check);
        Assert.DoesNotContain("AGENT-OUTPUT", check);
    }

    [Fact]
    public async Task Pre_approved_sub_agent_cannot_reach_a_refused_path_through_the_shell()
    {
        _server.Sub(s => s.CallTool("read_file", new { path = "../outside.txt" })
            .CallTool("run_shell", new { command = CreateMarkerCommand })
            .Reply("done"));
        _server.CallTool("spawn_agent", new { description = "read it", prompt = "Read ../outside.txt." }).Reply("started");
        MainReplies();

        var ui = await Run(new FakeUi("read the outside file") { ConfirmAnswer = true });

        Assert.Single(ui.Confirms);
        Assert.False(File.Exists(_ws.PathOf("marker.txt")));
        Assert.Equal(ToolApproval.NotPreApproved, ToolResults(_server.SubRequests[2])[^1]);
    }

    [Fact]
    public async Task Sub_agent_result_survives_a_failed_main_turn()
    {
        _ws.Write("a.txt", "text");
        _server.Sub(s => s.Reply("AGENT-FOUND-IT"));
        _server.CallTool("spawn_agent", new { description = "find it", prompt = "Find X." })
            .CallToolAfter(TimeSpan.FromMilliseconds(500), "read_file", new { path = "a.txt" })
            .Fail(500, "server broke")
            .Reply("answer");

        var ui = await Run(new FakeUi("where is X", "try again"), wake: false);

        Assert.Single(ui.Errors, e => e.Contains("server broke"));
        Assert.Contains("AGENT-FOUND-IT", _server.MainRequests[3].ToJsonString());
    }

    [Fact]
    public async Task Simple_task_runs_on_the_classifier_model_for_user_models_too()
    {
        _other.Reply("warm").Sub(s => s.Reply("found on classifier"));
        _server.CallTool("spawn_agent", new { description = "find it", prompt = "Find X.", simple = true }).Reply("done");
        MainReplies();
        var ui = new FakeUi("where is X");

        await Run(ui, settings: PlainSettings("other-model"));

        Assert.Empty(ui.ChoiceAsks);
        Assert.Contains(_other.SubRequests, r => (string?)r["model"] == "other-model" && r["tools"] != null);
        Assert.StartsWith("found on classifier", AgentResult());
    }

    [Theory]
    [InlineData("off")]
    [InlineData("")]
    public async Task Simple_task_stays_on_the_active_model_when_no_classifier_is_set(string classifier)
    {
        _server.Sub(s => s.Reply("found"));
        _server.CallTool("spawn_agent", new { description = "find it", prompt = "Find X.", simple = true }).Reply("done");
        MainReplies();

        await Run(new FakeUi("where is X"), settings: PlainSettings(classifier));

        Assert.Empty(_other.Requests);
        Assert.Equal("fake", (string?)_server.SubRequests[0]["model"]);
    }

    [Fact]
    public async Task Simple_task_stays_on_the_active_model_when_it_is_the_classifier()
    {
        _server.Sub(s => s.Reply("found"));
        _server.CallTool("spawn_agent", new { description = "find it", prompt = "Find X.", simple = true }).Reply("done");
        MainReplies();

        await Run(new FakeUi("where is X"), settings: PlainSettings("fake"));

        Assert.Empty(_other.Requests);
        Assert.Equal("fake", (string?)_server.SubRequests[0]["model"]);
    }

    [Fact]
    public async Task Sub_agent_usage_counts_for_the_session()
    {
        _server.Sub(s => s.ReplyRaw("""{"choices":[{"index":0,"finish_reason":"stop","message":{"role":"assistant","content":"found"}}],"usage":{"prompt_tokens":1234,"completion_tokens":5}}"""));
        _server.CallTool("spawn_agent", new { description = "find it", prompt = "Find X." }).Reply("done");
        MainReplies();

        await Run(new FakeUi("where is X"));

        Assert.True(_ws.Session.Usage.Models["fake"].Input >= 1234);
    }

    [Fact]
    public async Task Configured_max_tokens_is_sent_and_shrinks_with_the_free_context()
    {
        _server.ReplyRaw("""{"choices":[{"index":0,"finish_reason":"tool_calls","message":{"role":"assistant","content":"","tool_calls":[{"id":"c1","type":"function","function":{"name":"read_file","arguments":"{\"path\":\"a.txt\"}"}}]}}],"usage":{"prompt_tokens":20000,"completion_tokens":10}}""")
            .Reply("done");

        await Agent(32768, maxTokens: 16384).RunAsync("system", "task", TestContext.Current.CancellationToken);

        Assert.Equal(16384, (int?)_server.Requests[0]["max_tokens"]);
        int room = 32768 - 20010 - (int)("ok: read".Length / 3.5) - 32768 / 20;
        Assert.Equal(room, (int?)_server.Requests[1]["max_tokens"]);
    }

    [Fact]
    public async Task No_configured_max_tokens_sends_none()
    {
        _server.Reply("done");

        await Agent(32768).RunAsync("system", "task", TestContext.Current.CancellationToken);

        Assert.Null(_server.Requests[0]["max_tokens"]);
    }

    [Theory]
    [InlineData(16384, 32768, 16384)]
    [InlineData(32768, 32768, null)]
    [InlineData(null, 32768, null)]
    public void Max_tokens_for_a_model_must_fit_its_context(int? configured, int contextSize, int? expected)
    {
        var model = new CatalogModel { Id = "m", UserModel = new ModelConfig { Id = "m", MaxTokens = configured } };

        Assert.Equal(expected, SubAgentLauncher.MaxTokensFor(model, contextSize));
    }

    private SubAgent Agent(int contextSize, Func<ToolCall, CancellationToken, Task<string>>? runTool = null, int resultCap = SubAgent.MaxResultChars, FakeUi? ui = null, int? maxTokens = null)
    {
        var http = new HttpClient { BaseAddress = new Uri(_server.Endpoint), Timeout = TimeSpan.FromSeconds(30) };
        var target = new SubAgentTarget("fake", http, new GenericBackend(), contextSize, null, maxTokens);
        List<Tool> tools = [new ReadFile().Definition];
        return new SubAgent("task", target, tools, runTool ?? ((_, _) => Task.FromResult("ok: read")), ui ?? new FakeUi(), new SessionUsage()) { ResultCap = resultCap };
    }

    [Fact]
    public async Task Usage_reports_context_percent_of_the_last_step_and_the_running_token_total()
    {
        string call = """{"choices":[{"message":{"role":"assistant","content":"","tool_calls":[{"id":"c1","type":"function","function":{"name":"read_file","arguments":"{\"path\":\"a.txt\"}"}}]}}],"usage":{"prompt_tokens":1000,"completion_tokens":24}}""";
        string final = """{"choices":[{"index":0,"finish_reason":"stop","message":{"role":"assistant","content":"done"}}],"usage":{"prompt_tokens":3000,"completion_tokens":76}}""";
        _server.ReplyRaw(call).ReplyRaw(final);
        var reports = new List<(int? Percent, long Tokens)>();
        var agent = Agent(10000);
        agent.OnUsage = (percent, tokens) => reports.Add((percent, tokens));

        await agent.RunAsync("system", "task", TestContext.Current.CancellationToken);

        Assert.Equal([(10, 1024L), (30, 4100L)], reports);
    }

    [Fact]
    public async Task Usage_has_no_percent_when_the_context_size_is_unknown()
    {
        _server.ReplyRaw("""{"choices":[{"index":0,"finish_reason":"stop","message":{"role":"assistant","content":"done"}}],"usage":{"prompt_tokens":500,"completion_tokens":5}}""");
        var reports = new List<(int? Percent, long Tokens)>();
        var agent = Agent(0);
        agent.OnUsage = (percent, tokens) => reports.Add((percent, tokens));

        await agent.RunAsync("system", "task", TestContext.Current.CancellationToken);

        Assert.Equal([(null, 505L)], reports);
    }

    [Fact]
    public async Task Time_limit_stops_the_sub_agent_with_its_answer_so_far()
    {
        _server.Reply("too late", TimeSpan.FromSeconds(5));
        var http = new HttpClient { BaseAddress = new Uri(_server.Endpoint), Timeout = TimeSpan.FromSeconds(30) };
        var agent = new SubAgent("task", new SubAgentTarget("fake", http, new GenericBackend(), 8192, null), [new ReadFile().Definition], (_, _) => Task.FromResult("ok: read"), new FakeUi(), new SessionUsage())
        {
            TimeLimit = TimeSpan.FromMilliseconds(300)
        };

        string result = await agent.RunAsync("system", "task", TestContext.Current.CancellationToken);

        Assert.StartsWith(SubAgent.TimeLimitReached(TimeSpan.FromMilliseconds(300)) + "(none)", result);
    }

    [Fact]
    public async Task Turn_limit_can_be_set_lower()
    {
        _server.CallTool("read_file", new { path = "a.txt" }).CallTool("read_file", new { path = "b.txt" }).Reply("final");
        var http = new HttpClient { BaseAddress = new Uri(_server.Endpoint), Timeout = TimeSpan.FromSeconds(30) };
        var agent = new SubAgent("task", new SubAgentTarget("fake", http, new GenericBackend(), 8192, null), [new ReadFile().Definition], (_, _) => Task.FromResult("ok: read"), new FakeUi(), new SessionUsage())
        {
            TurnLimit = 2
        };

        string result = await agent.RunAsync("system", "task", TestContext.Current.CancellationToken);

        Assert.StartsWith("final", result);
        Assert.Equal(3, _server.Requests.Count);
        Assert.Equal("none", (string?)_server.Requests[^1]["tool_choice"]);
    }

    [Fact]
    public async Task Turn_limit_forces_a_final_answer_without_tools()
    {
        for (int i = 0; i < Filters.MaxAgenticTurns; i++)
        {
            _server.CallTool("read_file", new { path = $"f{i}.txt" });
        }
        _server.Reply("final answer");

        string result = await Agent(8192).RunAsync("system", "task", TestContext.Current.CancellationToken);

        Assert.StartsWith("final answer", result);
        Assert.Equal(Filters.MaxAgenticTurns + 1, _server.Requests.Count);
        Assert.Equal("none", (string?)_server.Requests[^1]["tool_choice"]);
        Assert.Equal(SubAgent.LimitNote, Content(_server.MessagesOf(Filters.MaxAgenticTurns)[^1]));
        Assert.False((bool)_server.Requests[^1]["chat_template_kwargs"]!["enable_thinking"]!);
        Assert.Equal("off", (string?)_server.Requests[^1]["chat_template_kwargs"]!["reasoning_effort"]);
        Assert.False(_server.Requests[0].AsObject().ContainsKey("chat_template_kwargs"));
    }

    [Fact]
    public async Task Wrap_up_note_comes_once_ten_steps_before_the_limit()
    {
        for (int i = 0; i < Filters.MaxAgenticTurns; i++)
        {
            _server.CallTool("read_file", new { path = $"f{i}.txt" });
        }
        _server.Reply("final answer");

        await Agent(8192).RunAsync("system", "task", TestContext.Current.CancellationToken);

        int noteStep = Filters.MaxAgenticTurns - SubAgent.WrapUpSteps;
        Assert.DoesNotContain(_server.MessagesOf(noteStep - 1), m => Content(m)?.EndsWith(SubAgent.WrapUpNote) == true);
        Assert.EndsWith(SubAgent.WrapUpNote, Content(_server.MessagesOf(noteStep)[^1]));
        Assert.Single(_server.MessagesOf(Filters.MaxAgenticTurns), m => Content(m)?.Contains(SubAgent.WrapUpNote) == true);
    }

    [Fact]
    public async Task Wrap_up_note_comes_when_the_context_fills_up()
    {
        _server.ReplyRaw("""{"choices":[{"index":0,"finish_reason":"tool_calls","message":{"role":"assistant","content":"","tool_calls":[{"id":"c1","type":"function","function":{"name":"read_file","arguments":"{\"path\":\"a.txt\"}"}}]}}],"usage":{"prompt_tokens":5600,"completion_tokens":10}}""")
            .Reply("done");

        string result = await Agent(8192).RunAsync("system", "task", TestContext.Current.CancellationToken);

        Assert.StartsWith("done", result);
        Assert.Equal(2, _server.Requests.Count);
        Assert.Null(_server.Requests[1]["tool_choice"]);
        Assert.Equal("ok: read" + SubAgent.WrapUpNote, Content(_server.MessagesOf(1)[^1]));
    }

    [Fact]
    public void Turn_limit_is_the_same_as_the_main_loop()
    {
        Assert.Equal(Filters.MaxAgenticTurns, Agent(32768).TurnLimit);
        Assert.Equal(Filters.MaxAgenticTurns, Agent(262144).TurnLimit);
    }

    [Fact]
    public async Task Nearly_full_context_forces_a_final_answer()
    {
        _server.ReplyRaw("""{"choices":[{"index":0,"finish_reason":"tool_calls","message":{"role":"assistant","content":"","tool_calls":[{"id":"c1","type":"function","function":{"name":"read_file","arguments":"{\"path\":\"a.txt\"}"}}]}}],"usage":{"prompt_tokens":7000,"completion_tokens":10}}""")
            .Reply("short answer");

        string result = await Agent(8192).RunAsync("system", "task", TestContext.Current.CancellationToken);

        Assert.StartsWith("short answer", result);
        Assert.Equal(2, _server.Requests.Count);
        Assert.Equal("none", (string?)_server.Requests[1]["tool_choice"]);
    }

    [Fact]
    public async Task Long_answer_is_cut_at_the_result_cap()
    {
        _server.Reply(new string('a', 5000));

        string result = await Agent(65536, resultCap: 2000).RunAsync("system", "task", TestContext.Current.CancellationToken);

        Assert.StartsWith(new string('a', 2000) + "\n[cut at 2000 chars]", result);
    }

    [Fact]
    public void Result_cap_scales_with_the_main_context()
    {
        Assert.Equal(SubAgent.MinResultChars, SubAgent.ResultCapFor(8192));
        Assert.Equal(8192, SubAgent.ResultCapFor(65536));
        Assert.Equal(SubAgent.MaxResultChars, SubAgent.ResultCapFor(1000000));
    }

    [Fact]
    public async Task Repeated_identical_calls_are_not_run_again()
    {
        int runs = 0;
        for (int i = 0; i < 3; i++)
        {
            _server.CallTool("read_file", new { path = "same.txt" });
        }
        _server.Reply("answer");

        await Agent(65536, (_, _) => { runs++; return Task.FromResult("ok: read"); }).RunAsync("system", "task", TestContext.Current.CancellationToken);

        Assert.Equal(2, runs);
        Assert.Contains("same arguments 3 times", Content(_server.MessagesOf(3)[^1]));
    }

    [Fact]
    public async Task Tool_result_too_large_for_the_context_is_replaced_by_an_error()
    {
        _server.CallTool("read_file", new { path = "big.txt" }).Reply("answer");

        await Agent(8192, (_, _) => Task.FromResult(new string('x', 40000))).RunAsync("system", "task", TestContext.Current.CancellationToken);

        Assert.Equal(SubAgent.TooLarge(40000), Content(_server.MessagesOf(1)[^1]));
    }

    [Fact]
    public async Task Repeated_calls_count_as_the_same_when_only_whitespace_or_key_order_differ()
    {
        int runs = 0;
        _server.CallToolRaw("read_file", """{"path":"a.txt","start_line":1}""")
            .CallToolRaw("read_file", """{ "path" : "a.txt", "start_line" : 1 }""")
            .CallToolRaw("read_file", """{"path":"a.txt",  "start_line":1}""")
            .Reply("answer");

        await Agent(65536, (_, _) => { runs++; return Task.FromResult("ok: read"); }).RunAsync("system", "task", TestContext.Current.CancellationToken);

        Assert.Equal(2, runs);
    }

    [Fact]
    public async Task Server_failure_returns_an_error_and_never_throws()
    {
        _server.Fail(400, "bad request");

        string result = await Agent(65536).RunAsync("system", "task", TestContext.Current.CancellationToken);

        Assert.StartsWith("error: sub-agent failed:", result);
    }

    [Fact]
    public async Task Esc_cancels_the_sub_agent_and_the_turn()
    {
        _server.Reply("slow", TimeSpan.FromSeconds(5));
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        cts.CancelAfter(200);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Agent(65536).RunAsync("system", "task", cts.Token));
    }

    [Fact]
    public void Same_machine_means_the_same_host_and_no_cloud_backend()
    {
        var a = new CatalogModel { Id = "a", UserModel = new ModelConfig { Id = "a", Endpoint = "http://box:8080/" } };
        var b = new CatalogModel { Id = "b", UserModel = new ModelConfig { Id = "b", Endpoint = "http://BOX:9090/" } };
        var c = new CatalogModel { Id = "c", UserModel = new ModelConfig { Id = "c", Endpoint = "http://other:8080/" } };

        Assert.True(a.SameMachineAs(b));
        Assert.False(a.SameMachineAs(c));
    }

    [Fact]
    public void Format_agent_results_caps_combined_size_and_keeps_short_results_intact()
    {
        int cap = SubAgent.TotalResultCapFor(32768);
        var results = new List<AgentResult> { new(1, "quick", "short ok") };
        for (int i = 2; i <= 16; i++)
        {
            results.Add(new AgentResult(i, $"worker {i}", new string((char)('a' + i % 26), 4000)));
        }

        string formatted = AgenticLoop.FormatAgentResults(results, cap);

        Assert.True(formatted.Length <= cap);
        Assert.Contains("Sub-agent #1 (quick) finished. Its result:\nshort ok", formatted);
        for (int i = 2; i <= 16; i++)
        {
            Assert.Contains($"Sub-agent #{i} (worker {i}) finished.", formatted);
        }
        Assert.Contains("[cut to fit context]", formatted);
    }

    [Fact]
    public async Task Model_scheduled_prompt_does_not_reset_sub_agent_limit()
    {
        var start = DateTime.Now;
        var scheduler = _ws.Session.Scheduler;
        scheduler.Clock = () => scheduler.PendingWakeup is null ? start : start.AddHours(2);

        for (int i = 0; i < SubAgent.MaxPerTurn; i++)
        {
            _server.Sub(s => s.Reply($"done {i}"));
            _server.CallTool("spawn_agent", new { description = $"a{i}", prompt = $"Task {i}" });
        }
        _server.CallTool("schedule_wakeup", new { delay_seconds = 60, prompt = "spawn more", reason = "retry" })
            .Reply("waiting")
            .CallTool("spawn_agent", new { description = "extra", prompt = "Extra task", user_asked = true })
            .Reply("blocked")
            .Reply("done");

        List<ITool> tools = [new ReadFile(), new SpawnAgent(), new ScheduleWakeup()];
        await Run(new FakeUi("do five"), tools: tools, wake: true);

        Assert.Contains(_server.MainRequests, r => ToolResults(r).Any(res => res.Contains($"limit of {SubAgent.MaxPerTurn} sub-agents")));
    }
}
