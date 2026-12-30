using SolventiusHarness.Core;
using SolventiusHarness.Logger;
using SolventiusHarness.Tools;
using SolventiusHarness.UI;

namespace SolventiusHarness.Tests;

public class LoggerTests : IDisposable
{
    private readonly TestWorkspace _ws = new();
    private readonly FakeModelServer _server = new();
    private readonly Logger.Logger _logger = new() { IsLogEnabled = true };

    private string Folder => Path.Combine(_ws.AppFolder, ".solv", "logs");

    public void Dispose()
    {
        _logger.Dispose();
        _server.Dispose();
        if (Directory.Exists(_ws.AppFolder))
        {
            Directory.Delete(_ws.AppFolder, true);
        }
        _ws.Dispose();
    }

    private string Only(string extension)
    {
        return Assert.Single(Directory.GetFiles(Folder, "session-*" + extension));
    }

    private string ReadClosed(string extension)
    {
        _logger.Dispose();
        return File.ReadAllText(Only(extension));
    }

    [Fact]
    public void Logger_that_is_not_opened_writes_nothing_and_does_not_fail()
    {
        _logger.LogError("x");
        _logger.LogTranscript("user", "x");

        Assert.False(Directory.Exists(Folder));
    }

    [Fact]
    public void Open_creates_one_log_and_one_transcript_with_the_version()
    {
        Assert.Null(_logger.Open(Folder, "abcdef123456"));

        Assert.EndsWith("-abcdef12.log", Only(Logger.Logger.LogExtension));
        Assert.Contains(AppVersion.Text, ReadClosed(Logger.Logger.LogExtension));
        Assert.Contains(AppVersion.Text, ReadClosed(Logger.Logger.TranscriptExtension));
    }

    [Fact]
    public void Exception_is_written_with_its_stack_trace()
    {
        _logger.Open(Folder, "id");
        try
        {
            throw new InvalidOperationException("boom");
        }
        catch (Exception e)
        {
            _logger.LogException(e);
        }

        string log = ReadClosed(Logger.Logger.LogExtension);

        Assert.Contains("ERROR System.InvalidOperationException: boom", log);
        Assert.Contains(nameof(Exception_is_written_with_its_stack_trace), log);
    }

    [Fact]
    public void Each_level_reaches_the_log_file()
    {
        _logger.Open(Folder, "id");

        _logger.LogInfo("an info");
        _logger.LogInfo(new Info("info record"));
        _logger.LogWarning("a warning");
        _logger.LogWarning(new Warning("warning record"));
        _logger.LogError("an error");
        _logger.LogError(new Error("error record"));

        string log = ReadClosed(Logger.Logger.LogExtension);
        Assert.Contains("INFO an info", log);
        Assert.Contains("INFO info record", log);
        Assert.Contains("WARN a warning", log);
        Assert.Contains("WARN warning record", log);
        Assert.Contains("ERROR an error", log);
        Assert.Contains("ERROR error record", log);
    }

    [Fact]
    public void Lines_are_on_disk_before_the_logger_closes()
    {
        _logger.Open(Folder, "id");

        _logger.LogError("not buffered");

        using var stream = new FileStream(Only(Logger.Logger.LogExtension), FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(stream);
        Assert.Contains("not buffered", reader.ReadToEnd());
    }

    [Fact]
    public void Disabled_logger_ignores_lines()
    {
        _logger.Open(Folder, "id");
        _logger.IsLogEnabled = false;

        _logger.LogError("hidden");
        _logger.LogTranscript("user", "hidden");

        Assert.DoesNotContain("hidden", ReadClosed(Logger.Logger.LogExtension));
        Assert.DoesNotContain("hidden", ReadClosed(Logger.Logger.TranscriptExtension));
    }

    [Fact]
    public void Folder_that_cannot_be_created_gives_a_message_and_logging_keeps_working()
    {
        string blocker = _ws.Write("not-a-folder", "x");

        string? problem = _logger.Open(Path.Combine(blocker, "logs"), "id");

        Assert.False(string.IsNullOrEmpty(problem));
        _logger.LogError("still fine");
        _logger.LogTranscript("user", "still fine");
    }

    [Fact]
    public void Null_text_is_written_as_empty_and_does_not_fail()
    {
        _logger.Open(Folder, "id");

        _logger.LogTranscript("tool call x", null!);
        _logger.LogError((string)null!);

        Assert.Contains("tool call x", ReadClosed(Logger.Logger.TranscriptExtension));
    }

    [Fact]
    public void Logging_after_dispose_does_not_fail()
    {
        _logger.Open(Folder, "id");
        _logger.Dispose();

        _logger.LogError("late");
        _logger.LogTranscript("user", "late");
    }

    private string OldFile(string name, int daysAgo)
    {
        Directory.CreateDirectory(Folder);
        string path = Path.Combine(Folder, name);
        File.WriteAllText(path, "");
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddDays(-daysAgo));
        return path;
    }

    [Fact]
    public void Files_older_than_the_cleanup_period_are_removed()
    {
        string oldLog = OldFile("session-20200101-000000-old.log", 31);
        string oldTranscript = OldFile("session-20200101-000000-old.transcript.txt", 31);
        string recentLog = OldFile("session-20200101-000001-recent.log", 29);
        string other = OldFile("keep-me.txt", 400);

        Logger.Logger.RemoveOlderThan(Folder, 30);

        Assert.False(File.Exists(oldLog));
        Assert.False(File.Exists(oldTranscript));
        Assert.True(File.Exists(recentLog));
        Assert.True(File.Exists(other));
    }

    [Fact]
    public void Cleanup_period_zero_keeps_everything()
    {
        string oldLog = OldFile("session-20200101-000000-old.log", 4000);

        Logger.Logger.RemoveOlderThan(Folder, 0);

        Assert.True(File.Exists(oldLog));
    }

    [Fact]
    public void Opening_a_log_removes_nothing()
    {
        string oldLog = OldFile("session-20200101-000000-old.log", 4000);

        _logger.Open(Folder, "new");

        Assert.True(File.Exists(oldLog));
    }

    [Fact]
    public void Two_sessions_in_the_same_second_get_their_own_files()
    {
        var sameSecond = new DateTime(2026, 11, 5, 12, 0, 0);
        _logger.Clock = () => sameSecond;
        using var second = new Logger.Logger { IsLogEnabled = true, Clock = () => sameSecond };

        Assert.Null(_logger.Open(Folder, "first"));
        Assert.Null(second.Open(Folder, "second"));

        var logs = Directory.GetFiles(Folder, "session-*.log");
        Assert.Equal(2, logs.Length);
        Assert.All(logs, l => Assert.Contains("20261105-120000", l));
    }

    [Fact]
    public void Same_second_and_same_id_gives_a_message_and_keeps_the_first_session()
    {
        var sameSecond = new DateTime(2026, 11, 5, 12, 0, 0);
        _logger.Clock = () => sameSecond;
        using var second = new Logger.Logger { IsLogEnabled = true, Clock = () => sameSecond };
        _logger.Open(Folder, "same");
        _logger.LogError("first session");

        Assert.False(string.IsNullOrEmpty(second.Open(Folder, "same")));

        Assert.Contains("first session", ReadClosed(Logger.Logger.LogExtension));
    }

    [Fact]
    public void Transcript_that_cannot_be_opened_leaves_no_log_file_behind()
    {
        var time = new DateTime(2026, 11, 5, 12, 0, 0);
        _logger.Clock = () => time;
        Directory.CreateDirectory(Path.Combine(Folder, "session-20261105-120000-id.transcript.txt"));

        string? problem = _logger.Open(Folder, "id");

        Assert.False(string.IsNullOrEmpty(problem));
        Assert.Empty(Directory.GetFiles(Folder, "session-*.log"));
        _logger.LogError("still fine");
    }

    [Fact]
    public void An_old_session_that_is_still_running_keeps_its_files()
    {
        string live = OldFile("session-20200101-000000-live.log", 40);
        using var running = new FileStream(live, new FileStreamOptions { Mode = FileMode.Open, Access = FileAccess.Write, Share = FileShare.Read });

        Logger.Logger.RemoveOlderThan(Folder, 30);

        Assert.True(File.Exists(live));
    }

    [Theory]
    [InlineData("http://127.0.0.1:8787/?t=abc123", "http://127.0.0.1:8787/?t=[hidden]")]
    [InlineData("see http://host:1/x?a=1&t=abc123&b=2 now", "see http://host:1/x?a=1&t=[hidden]&b=2 now")]
    [InlineData("(http://host/?t=abc123)", "(http://host/?t=[hidden])")]
    [InlineData("the value t=5 and cat=dog stay", "the value t=5 and cat=dog stay")]
    public void Web_tokens_are_hidden_in_both_files(string text, string written)
    {
        _logger.Open(Folder, "id");

        _logger.LogInfo(text);
        _logger.LogTranscript("info", text);

        Assert.Contains(written, ReadClosed(Logger.Logger.LogExtension));
        Assert.Contains(written, ReadClosed(Logger.Logger.TranscriptExtension));
    }

    [Fact]
    public void Lines_from_many_threads_all_arrive_whole()
    {
        _logger.Open(Folder, "id");

        Parallel.For(0, 500, i => _logger.LogError($"line-{i}-end"));

        var lines = ReadClosed(Logger.Logger.LogExtension).Split('\n');
        Assert.Equal(500, lines.Count(l => l.Contains("ERROR line-") && l.EndsWith("-end")));
    }

    [Fact]
    public void Files_are_readable_only_by_the_user_on_unix()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows has no Unix file modes");

        _logger.Open(Folder, "id");

        var ownerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite;
#pragma warning disable CA1416
        Assert.Equal(ownerOnly, File.GetUnixFileMode(Only(Logger.Logger.LogExtension)));
        Assert.Equal(ownerOnly, File.GetUnixFileMode(Only(Logger.Logger.TranscriptExtension)));
#pragma warning restore CA1416
    }

    [Fact]
    public async Task Transcript_forwards_the_picker_and_records_question_and_answer()
    {
        _logger.Open(Folder, "id");
        var inner = new FakeUi { AskAnswer = "2" };
        IUserInterface ui = new TranscriptUi(inner, _logger);

        var answer = await ui.AskChoiceAsync("Which one?", [("Alpha", ""), ("Beta", "")], false, TestContext.Current.CancellationToken);

        Assert.Equal("2", answer);
        Assert.Single(inner.ChoiceAsks);
        string transcript = ReadClosed(Logger.Logger.TranscriptExtension);
        Assert.Contains("Which one?", transcript);
        Assert.Contains("2. Beta", transcript);
    }

    [Fact]
    public async Task Transcript_records_a_real_session_with_the_full_tool_result()
    {
        string longTail = new string('x', 5000) + "END-OF-FILE";
        _ws.Write("a.txt", longTail);
        _server.CallToolRaw("read_file", """{"path":"a.txt"}""").Reply("All read.");
        _logger.Open(Folder, "id");
        var inner = new FakeUi("read a.txt");
        var ui = new TranscriptUi(inner, _logger);
        var settings = new HarnessSettings
        {
            UserSettings = new UserSettings
            {
                UserModels = [new ModelConfig { Id = "fake", Endpoint = _server.Endpoint, ContextSize = 40960 }],
                SystemPrompt = "You are a test.",
                RequestTimeout = 30
            },
            AppState = new AppState { ActiveModel = "fake" }
        };
        var loop = new AgenticLoop(settings, _ws.Session, [new ReadFile()], ui, _logger, new CommandHandler(settings, _ws.Session));

        await loop.ExecuteLoop(TestContext.Current.CancellationToken);

        string transcript = ReadClosed(Logger.Logger.TranscriptExtension);
        Assert.Contains("model: fake", transcript);
        Assert.Contains("read a.txt", transcript);
        Assert.Contains("tool call read_file", transcript);
        Assert.Contains("""{"path":"a.txt"}""", transcript);
        Assert.Contains(longTail, transcript);
        Assert.Contains("All read.", transcript);
        Assert.Equal(["All read."], inner.Replies.Where(r => r.Length > 0));
    }

    [Fact]
    public async Task Transcript_records_confirms_questions_and_problems_and_passes_them_on()
    {
        _logger.Open(Folder, "id");
        var inner = new FakeUi { ConfirmAnswer = true, AskAnswer = "blue" };
        var ui = new TranscriptUi(inner, _logger);
        var ct = TestContext.Current.CancellationToken;

        Assert.Equal(ConfirmAnswer.Yes, await ui.ConfirmAsync("delete a.txt", Risk.Destructive, ct));
        Assert.Equal("blue", await ui.AskAsync("which colour?", ct));
        ui.ShowInfo("an info");
        ui.ShowWarning("a warning");
        ui.ShowError("an error");
        ui.ShowReasoning("a thought", false);

        Assert.Equal(["delete a.txt"], inner.Confirms);
        Assert.Equal(["which colour?"], inner.Asks);
        Assert.Contains("an info", inner.Infos);
        Assert.Contains("a warning", inner.Warnings);
        Assert.Contains("an error", inner.Errors);
        Assert.Contains(("a thought", false), inner.Reasonings);
        string transcript = ReadClosed(Logger.Logger.TranscriptExtension);
        Assert.Contains("confirm (Destructive)\ndelete a.txt", transcript);
        Assert.Contains("confirm answer\nyes", transcript);
        Assert.Contains("question\nwhich colour?", transcript);
        Assert.Contains("answer\nblue", transcript);
        Assert.Contains("warning\na warning", transcript);
        Assert.Contains("error\nan error", transcript);
        Assert.Contains("reasoning\na thought", transcript);
    }

    [Fact]
    public async Task Empty_input_and_end_of_input_are_not_recorded()
    {
        _logger.Open(Folder, "id");
        var ui = new TranscriptUi(new FakeUi("   ", null), _logger);
        var ct = TestContext.Current.CancellationToken;

        Assert.Equal("   ", await ui.ReadInputAsync(SessionMode.Manual, ct));
        Assert.Null(await ui.ReadInputAsync(SessionMode.Manual, ct));

        Assert.DoesNotContain("user (", ReadClosed(Logger.Logger.TranscriptExtension));
    }

    [Fact]
    public async Task Tool_crash_reaches_the_log_with_its_stack_trace()
    {
        _server.CallToolRaw("read_file", """{"path":"a.txt"}""").Reply("Done.");
        _logger.Open(Folder, "id");
        var settings = new HarnessSettings
        {
            UserSettings = new UserSettings
            {
                UserModels = [new ModelConfig { Id = "fake", Endpoint = _server.Endpoint, ContextSize = 40960 }],
                SystemPrompt = "You are a test.",
                RequestTimeout = 30
            },
            AppState = new AppState { ActiveModel = "fake" }
        };
        var ui = new FakeUi("go");
        var loop = new AgenticLoop(settings, _ws.Session, [new CrashingTool()], ui, _logger, new CommandHandler(settings, _ws.Session));

        await loop.ExecuteLoop(TestContext.Current.CancellationToken);

        Assert.Equal("error: tool crashed", ui.ToolResults.Single().Result);
        string log = ReadClosed(Logger.Logger.LogExtension);
        Assert.Contains("System.InvalidOperationException: tool crashed", log);
        Assert.Contains(nameof(CrashingTool), log);
    }

    [Fact]
    public void Api_key_value_is_hidden_in_the_log_and_the_transcript()
    {
        string key = "key-" + Guid.NewGuid().ToString("N");
        Secrets.Add(key);
        _logger.Open(Folder, "id");

        _logger.LogTranscript("user", $"my key is {key}");
        _logger.LogError($"server said {key} is invalid");

        string transcript = ReadClosed(Logger.Logger.TranscriptExtension);
        string log = File.ReadAllText(Only(Logger.Logger.LogExtension));
        Assert.DoesNotContain(key, transcript);
        Assert.Contains("my key is [hidden]", transcript);
        Assert.DoesNotContain(key, log);
        Assert.Contains("server said [hidden]", log);
    }

    [Fact]
    public async Task Api_key_in_a_tool_result_never_reaches_the_model_the_ui_or_the_transcript()
    {
        string key = "key-" + Guid.NewGuid().ToString("N");
        Secrets.Add(key);
        _server.CallToolRaw("read_file", """{"path":"a.txt"}""").Reply("Done.");
        _logger.Open(Folder, "id");
        var settings = new HarnessSettings
        {
            UserSettings = new UserSettings
            {
                UserModels = [new ModelConfig { Id = "fake", Endpoint = _server.Endpoint, ContextSize = 40960 }],
                SystemPrompt = "You are a test.",
                RequestTimeout = 30
            },
            AppState = new AppState { ActiveModel = "fake" }
        };
        var ui = new FakeUi("go");
        var transcriptUi = new TranscriptUi(ui, _logger);
        var loop = new AgenticLoop(settings, _ws.Session, [new LeakingTool(key)], transcriptUi, _logger, new CommandHandler(settings, _ws.Session));

        await loop.ExecuteLoop(TestContext.Current.CancellationToken);

        Assert.Equal("ok: export KEY=[hidden]", ui.ToolResults.Single().Result);
        Assert.DoesNotContain(key, _server.Requests.Last().ToJsonString());
        Assert.Contains("[hidden]", _server.Requests.Last().ToJsonString());
        Assert.DoesNotContain(key, ReadClosed(Logger.Logger.TranscriptExtension));
    }

    [Fact]
    public async Task Secret_answer_is_never_written_to_the_transcript()
    {
        string key = "key-" + Guid.NewGuid().ToString("N");
        _logger.Open(Folder, "id");
        var inner = new FakeUi();
        inner.Answers.Enqueue(key);
        var ui = new TranscriptUi(inner, _logger);

        var answer = await ui.AskSecretAsync("Paste your key", TestContext.Current.CancellationToken);
        _logger.LogTranscript("note", $"later mention {key}");

        string transcript = ReadClosed(Logger.Logger.TranscriptExtension);
        Assert.Equal(key, answer);
        Assert.Contains("Paste your key", transcript);
        Assert.Contains("[secret entered]", transcript);
        Assert.DoesNotContain(key, transcript);
    }

    [Fact]
    public void AgentLog_creates_unique_files_and_sanitizes_session_id()
    {
        var now = new DateTime(2026, 6, 1, 12, 0, 0);
        using var first = Logger.AgentLog.Open(Folder, "../bad/id", 1, "first", now);
        using var second = Logger.AgentLog.Open(Folder, "../bad/id", 1, "second", now);

        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.NotEqual(first!.Path, second!.Path);
        Assert.Equal(Path.GetFullPath(Folder), Path.GetDirectoryName(first.Path));
        Assert.Equal(Path.GetFullPath(Folder), Path.GetDirectoryName(second.Path));
    }

    [Fact]
    public void AgentLog_RemoveOlderThan_skips_currently_open_log()
    {
        var old = DateTime.UtcNow.AddDays(-10);
        using var active = Logger.AgentLog.Open(Folder, "abcd1234", 1, "running", old);
        Assert.NotNull(active);
        File.SetLastWriteTimeUtc(active!.Path, old);

        Logger.AgentLog.RemoveOlderThan(Folder, days: 1);

        Assert.True(File.Exists(active.Path));
    }

    private sealed class LeakingTool(string key) : ITool
    {
        public Risk Risk => Risk.ReadOnly;
        public string Name => "read_file";
        public Tool Definition => new ReadFile().Definition;

        public Task<string> RunTool(Dictionary<string, System.Text.Json.JsonElement> args, ToolContext ctx, CancellationToken ct)
        {
            return Task.FromResult($"ok: export KEY={key}");
        }
    }

    private sealed class CrashingTool : ITool
    {
        public Risk Risk => Risk.ReadOnly;
        public string Name => "read_file";
        public Tool Definition => new ReadFile().Definition;

        public Task<string> RunTool(Dictionary<string, System.Text.Json.JsonElement> args, ToolContext ctx, CancellationToken ct)
        {
            throw new InvalidOperationException("tool crashed");
        }
    }
}
