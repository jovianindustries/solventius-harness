using SolventiusHarness.Core;
using SolventiusHarness.Tools;

namespace SolventiusHarness.Tests;

public sealed class SessionResumeTests : IDisposable
{
    private readonly TestWorkspace _ws = new();
    private readonly FakeModelServer _server = new();
    private readonly SessionStore _store;
    private HarnessSettings _settings = null!;
    private CommandHandler _commands = null!;

    public SessionResumeTests()
    {
        _store = new SessionStore(Path.Combine(_ws.AppFolder, ".solv", SessionStore.FolderName));
        _ws.Session.History = _store;
    }

    public void Dispose()
    {
        _server.Dispose();
        _ws.Dispose();
    }

    private AgenticLoop Loop(FakeUi ui, string model = "fake")
    {
        _settings = new HarnessSettings
        {
            UserSettings = new UserSettings
            {
                UserModels = [new ModelConfig { Id = "fake", Endpoint = _server.Endpoint, ContextSize = 40960 }, new ModelConfig { Id = "other", Endpoint = _server.Endpoint, ContextSize = 40960 }],
                SystemPrompt = "You are a test.",
                RequestTimeout = 30
            },
            AppState = new AppState { ActiveModel = model }
        };
        _commands = new CommandHandler(_settings, _ws.Session);
        return new AgenticLoop(_settings, _ws.Session, [new ReadFile()], ui, new Logger.Logger(), _commands);
    }

    private async Task<AgenticLoop> Run(FakeUi ui, string model = "fake")
    {
        var loop = Loop(ui, model);
        Assert.Equal("", await loop.ExecuteLoop(TestContext.Current.CancellationToken));
        if (loop.TitleTask != null)
        {
            await loop.TitleTask;
        }
        return loop;
    }

    private SessionRecord Saved(string id, string workspace, params Message[] messages)
    {
        var record = new SessionRecord { Id = id, Title = "Earlier work", Created = DateTimeOffset.UtcNow, Updated = DateTimeOffset.UtcNow, Model = "fake", Workspace = workspace, Messages = [.. messages] };
        _store.Save(record);
        return record;
    }

    [Fact]
    public async Task A_completed_turn_is_saved_without_the_system_prompt()
    {
        _server.Reply("Hello!").Reply("Greeting the model");

        var ui = new FakeUi("hi");
        await Run(ui);

        var record = _store.Find(_ws.Session.SessionId!)!;
        Assert.Equal([Role.User, Role.Assistant], record.Messages.Select(m => m.Role));
        Assert.Equal(["hi", "Hello!"], record.Messages.Select(m => m.Content));
        Assert.Equal("fake", record.Model);
        Assert.Equal(_ws.Root, record.Workspace);
        Assert.Contains(ui.Infos, i => i.StartsWith($"Conversation {_ws.Session.SessionId} ") && i.Contains($"solv --resume {_ws.Session.SessionId}"));
        Assert.Contains($"Session saved. Resume it with: solv --resume {_ws.Session.SessionId}", ui.Infos);
    }

    [Fact]
    public async Task A_known_key_in_a_message_is_hidden_in_the_saved_session()
    {
        string key = "key-" + Guid.NewGuid().ToString("N");
        Secrets.Add(key);
        _server.Reply("Noted.").Reply("Key note");

        await Run(new FakeUi($"my key is {key}"));

        string file = File.ReadAllText(Path.Combine(_ws.AppFolder, ".solv", SessionStore.FolderName, $"{_ws.Session.SessionId}.json"));
        Assert.DoesNotContain(key, file);
    }

    [Fact]
    public async Task Private_saves_nothing_and_says_so()
    {
        _server.Reply("Hello!");
        var ui = new FakeUi("hi");
        var loop = Loop(ui);
        _settings.UserSettings.Private = true;

        Assert.Equal("", await loop.ExecuteLoop(TestContext.Current.CancellationToken));

        Assert.Empty(_store.List());
        Assert.Contains(ui.Infos, i => i.StartsWith("Private: this conversation is not saved"));
        Assert.DoesNotContain(ui.Infos, i => i.StartsWith("Session saved."));
    }

    [Fact]
    public async Task Save_sessions_off_saves_nothing_and_says_so()
    {
        _server.Reply("Hello!");
        var ui = new FakeUi("hi");
        var loop = Loop(ui);
        _settings.UserSettings.SaveSessions = false;

        Assert.Equal("", await loop.ExecuteLoop(TestContext.Current.CancellationToken));

        Assert.Empty(_store.List());
        Assert.Contains("This conversation is not saved (save_sessions is off).", ui.Infos);
        Assert.DoesNotContain(ui.Infos, i => i.StartsWith("Session saved."));
        Assert.Single(_server.Requests);
    }

    [Fact]
    public async Task Nothing_is_saved_before_the_first_message()
    {
        await Run(new FakeUi("/help"));

        Assert.Empty(_store.List());
    }

    [Fact]
    public async Task Without_a_store_nothing_is_saved_and_no_title_is_asked()
    {
        _ws.Session.History = null;
        _server.Reply("Hello!");

        var ui = new FakeUi("hi");
        var loop = await Run(ui);

        Assert.Null(loop.TitleTask);
        Assert.Single(_server.Requests);
        Assert.DoesNotContain(ui.Infos, i => i.StartsWith("Conversation") || i.StartsWith("Session"));
    }

    [Fact]
    public async Task The_model_writes_the_title_after_the_first_turn()
    {
        _server.Reply("Hello!").Reply("\"Greeting the test model.\"");

        await Run(new FakeUi("hi"));

        var titleRequest = _server.Requests[1];
        Assert.Equal("none", (string?)titleRequest["tool_choice"]);
        var messages = _server.MessagesOf(1);
        Assert.Equal(4, messages.Count);
        Assert.Contains("short title", (string?)messages[^1]!["content"]);
        Assert.Equal("Greeting the test model", _store.Find(_ws.Session.SessionId!)!.Title);
        Assert.Equal("Greeting the test model", _ws.Session.SessionTitle);
    }

    [Fact]
    public async Task A_failed_title_request_uses_the_first_message()
    {
        _server.Reply("Hello!").Fail(500, "down");

        await Run(new FakeUi("please fix the login bug in auth.cs"));

        Assert.Equal("please fix the login bug in auth.cs", _store.Find(_ws.Session.SessionId!)!.Title);
    }

    [Fact]
    public async Task The_title_is_asked_only_once()
    {
        _server.Reply("one").Reply("Title").Reply("two");

        await Run(new FakeUi("a", "b"));

        Assert.Equal(3, _server.Requests.Count);
    }

    [Theory]
    [InlineData("Fix login bug", "Fix login bug")]
    [InlineData("  **Fix login bug.**  \nmore text", "Fix login bug")]
    [InlineData("Title: \"Fix login bug\"", "Fix login bug")]
    [InlineData("<think>hmm</think>\nFix login bug", "Fix login bug")]
    [InlineData("   ", null)]
    [InlineData(null, null)]
    public void Titles_are_cleaned(string? reply, string? expected)
    {
        Assert.Equal(expected, SessionHandler.CleanTitle(reply));
    }

    [Fact]
    public void Long_titles_are_cut_and_harness_notes_skipped()
    {
        var title = SessionHandler.FallbackTitle([new Message { Role = Role.User, Content = $"[harness] Session mode changed.\n\n{new string('x', 200)}" }]);

        Assert.Equal(60, title.Length);
        Assert.EndsWith("…", title);
        Assert.DoesNotContain("harness", title);
        Assert.Equal("Untitled", SessionHandler.FallbackTitle([]));
    }

    [Fact]
    public async Task A_resumed_session_sends_the_earlier_conversation()
    {
        Saved("ab12cd34", _ws.Root, new Message { Role = Role.User, Content = "rename foo" }, new Message { Role = Role.Assistant, Content = "Renamed foo to bar." });
        _ws.Session.PendingResume = _store.Find("ab12cd34");
        _server.Reply("We renamed foo to bar.");

        var ui = new FakeUi("what did we just do?");
        await Run(ui);

        var messages = _server.MessagesOf(0);
        Assert.Equal(["system", "user", "assistant", "user"], messages.Select(m => (string?)m!["role"]));
        Assert.Equal("rename foo", (string?)messages[1]!["content"]);
        Assert.Equal("ab12cd34", _ws.Session.SessionId);
        Assert.Contains(ui.Infos, i => i.StartsWith("Resumed session ab12cd34: Earlier work (2 messages)"));
        Assert.Equal(4, _store.Find("ab12cd34")!.Messages.Count);
        Assert.Single(_server.Requests);
    }

    [Fact]
    public async Task A_resumed_session_does_not_load_the_handoff_again()
    {
        _ws.Write("HANDOFF.md", "HANDOFF-MARKER");
        Saved("ab12cd34", _ws.Root, new Message { Role = Role.User, Content = "old question" }, new Message { Role = Role.Assistant, Content = "old answer" });
        _ws.Session.PendingResume = _store.Find("ab12cd34");
        _server.Reply("ok");

        var ui = new FakeUi("next");
        await Run(ui);

        Assert.DoesNotContain("HANDOFF-MARKER", (string?)_server.MessagesOf(0)[0]!["content"]);
        Assert.DoesNotContain(ui.Infos, i => i.Contains("Handoff"));
    }

    [Fact]
    public async Task Resume_command_drops_the_handoff_from_the_new_start()
    {
        _ws.Write("HANDOFF.md", "HANDOFF-MARKER");
        Saved("ab12cd34", _ws.Root, new Message { Role = Role.User, Content = "old question" }, new Message { Role = Role.Assistant, Content = "old answer" });
        _server.Reply("ok");

        var ui = new FakeUi("/resume ab12cd34", "next");
        await Run(ui);

        Assert.DoesNotContain("HANDOFF-MARKER", (string?)_server.MessagesOf(0)[0]!["content"]);
        Assert.Single(ui.Infos, i => i.StartsWith("Handoff found and added to the context."));
    }

    [Fact]
    public async Task A_resumed_session_shows_the_earlier_conversation_on_screen()
    {
        Saved("ab12cd34", _ws.Root,
            new Message { Role = Role.User, Content = "[Summary of the earlier conversation] Goal: x" },
            new Message { Role = Role.User, Content = "[harness] Session mode changed to Plan.\n\nread a.txt" },
            new Message { Role = Role.Assistant, Content = "", ReasoningContent = "need the file", ToolCalls = [new ToolCall { Id = "c1", Type = "function", Function = new FunctionCall { Name = "read_file", Arguments = "{\"path\":\"a.txt\"}" } }] },
            new Message { Role = Role.Tool, ToolCallId = "c1", Content = "hello" },
            new Message { Role = Role.Assistant, Content = "It says hello." },
            new Message { Role = Role.User, Content = "Follow the skill review:\n\nlong skill text\nmore" });
        _ws.Session.PendingResume = _store.Find("ab12cd34");

        var ui = new FakeUi();
        await Run(ui);

        Assert.Equal(["read a.txt", "Follow the skill review"], ui.UserMessages);
        Assert.Equal([("read_file", "{\"path\":\"a.txt\"}")], ui.ToolCalls);
        Assert.Equal([("read_file", "hello")], ui.ToolResults);
        Assert.Equal(["It says hello."], ui.Replies);
        Assert.Equal([("need the file", false)], ui.Reasonings);
        Assert.Contains("The earlier part of this conversation was compacted into a summary.", ui.Infos);
        int lastUser = ui.Events.LastIndexOf("user");
        Assert.True(lastUser > ui.Events.IndexOf("reply"));
        Assert.True(ui.Infos.FindIndex(i => i.StartsWith("Resumed session")) > ui.Infos.FindIndex(i => i.StartsWith("The earlier part")));
        Assert.Empty(_server.Requests);
    }

    [Fact]
    public async Task Resume_command_clears_the_screen_and_shows_the_other_conversation()
    {
        Saved("ab12cd34", _ws.Root, new Message { Role = Role.User, Content = "old question" }, new Message { Role = Role.Assistant, Content = "old answer" });

        var ui = new FakeUi("/resume ab12cd34");
        await Run(ui);

        Assert.Equal(["old question"], ui.UserMessages);
        Assert.Equal(["old answer"], ui.Replies);
        Assert.Contains("clear", ui.Events);
        Assert.True(ui.Events.IndexOf("user") > ui.Events.LastIndexOf("clear"));
    }

    [Fact]
    public async Task Resuming_switches_to_the_sessions_workspace()
    {
        var other = Directory.CreateTempSubdirectory("harness-tests-ws-").FullName;
        try
        {
            Saved("ab12cd34", other, new Message { Role = Role.User, Content = "x" });
            _ws.Session.PendingResume = _store.Find("ab12cd34");

            var ui = new FakeUi();
            await Run(ui);

            Assert.Equal(Path.TrimEndingDirectorySeparator(Path.GetFullPath(other)), _ws.Session.WorkspaceRoot);
            Assert.Equal(_ws.Session.WorkspaceRoot, ui.Welcome!.Value.Workspace);
        }
        finally
        {
            Directory.Delete(other, true);
        }
    }

    [Fact]
    public async Task A_missing_workspace_warns_and_keeps_the_current_one()
    {
        Saved("ab12cd34", Path.Combine(_ws.Root, "gone"), new Message { Role = Role.User, Content = "x" });
        _ws.Session.PendingResume = _store.Find("ab12cd34");

        var ui = new FakeUi();
        await Run(ui);

        Assert.Equal(_ws.Root, _ws.Session.WorkspaceRoot);
        Assert.Contains(ui.Warnings, w => w.Contains("does not exist"));
    }

    [Fact]
    public async Task A_different_model_warns_and_does_not_change_the_model()
    {
        Saved("ab12cd34", _ws.Root, new Message { Role = Role.User, Content = "x" });
        _ws.Session.PendingResume = _store.Find("ab12cd34");

        var ui = new FakeUi();
        await Run(ui, model: "other");

        Assert.Equal("other", _settings.AppState.ActiveModel);
        Assert.Contains(ui.Warnings, w => w.Contains("/model fake"));
        Assert.Equal("fake", _store.Find("ab12cd34")!.Model);
    }

    [Fact]
    public async Task Resume_command_switches_sessions_in_a_running_loop()
    {
        Saved("ab12cd34", _ws.Root, new Message { Role = Role.User, Content = "old question" }, new Message { Role = Role.Assistant, Content = "old answer" });
        _server.Reply("new answer");

        var ui = new FakeUi("/resume ab12", "and now?");
        await Run(ui);

        Assert.Equal("ab12cd34", _ws.Session.SessionId);
        Assert.Equal("old question", (string?)_server.MessagesOf(0)[1]!["content"]);
    }

    [Fact]
    public async Task Reset_after_a_saved_turn_starts_a_new_session()
    {
        _server.Reply("one").Reply("Title").Reply("two").Reply("Title two");
        string first = _ws.Session.SessionId!;

        await Run(new FakeUi("a", "/reset", "b"));

        Assert.NotEqual(first, _ws.Session.SessionId);
        Assert.Equal(2, _store.List().Count);
    }

    [Fact]
    public async Task Exit_ends_the_loop_and_raises_ended()
    {
        int ended = 0;
        _ws.Session.Ended += () => ended++;

        var ui = new FakeUi("/exit", "never read");
        await Run(ui);

        Assert.True(_ws.Session.QuitRequested);
        Assert.Equal(1, ended);
        Assert.Empty(_server.Requests);
    }

    [Fact]
    public async Task Images_are_replaced_by_a_note_in_the_saved_session()
    {
        _server.Reply("A cat.").Reply("Cat picture");
        var image = Path.Combine(_ws.Root, "cat.png");
        File.WriteAllBytes(image, Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg=="));

        await Run(new FakeUi($"what is this {image}"));

        var user = _store.Find(_ws.Session.SessionId!)!.Messages[0];
        Assert.Contains("image(s) were attached here", user.Content);
    }

    [Fact]
    public async Task A_save_that_fails_warns_once()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_store.Folder)!);
        File.WriteAllText(_store.Folder, "blocks the folder");
        _server.Reply("one").Reply("two");

        var ui = new FakeUi("a", "b");
        await Run(ui);

        Assert.Single(ui.Warnings, w => w.StartsWith("Could not save the session"));
    }
}
