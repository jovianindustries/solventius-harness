using SolventiusHarness.Core;
using SolventiusHarness.Tools;

namespace SolventiusHarness.Tests;

public class ExportTests : IDisposable
{
    private readonly TestWorkspace _ws = new();
    private readonly FakeModelServer _server = new();

    public void Dispose()
    {
        _server.Dispose();
        _ws.Dispose();
    }

    private static readonly DateTimeOffset When = new(2026, 11, 16, 14, 30, 0, TimeSpan.Zero);

    private static string Markdown(params Message[] messages)
    {
        return SessionHandler.ToMarkdown(messages, "Fix the parser", "abc123", "fake", "D:/ws", When);
    }

    private async Task<FakeUi> Run(params string[] inputs)
    {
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
        var ui = new FakeUi(inputs);
        var loop = new AgenticLoop(settings, _ws.Session, [new ReadFile()], ui, new Logger.Logger(), new CommandHandler(settings, _ws.Session));
        Assert.Equal("", await loop.ExecuteLoop(TestContext.Current.CancellationToken));
        return ui;
    }

    [Fact]
    public void Header_has_the_title_session_model_and_workspace()
    {
        string text = Markdown();

        Assert.StartsWith("# Fix the parser\n\nSession `abc123` · model `fake` · workspace `D:/ws` · exported 2026-11-16", text);
    }

    [Fact]
    public void User_and_assistant_messages_get_their_own_headings()
    {
        string text = Markdown(
            new Message { Role = Role.User, Content = "why does it crash?" },
            new Message { Role = Role.Assistant, Content = "A null check is missing." });

        Assert.Contains("\n## You\n\nwhy does it crash?\n", text);
        Assert.Contains("\n## Assistant\n\nA null check is missing.\n", text);
    }

    [Fact]
    public void Harness_notes_are_left_out_of_user_messages()
    {
        string text = Markdown(new Message { Role = Role.User, Content = "[harness] You were stopped.\n\ngo on" });

        Assert.DoesNotContain("[harness]", text);
        Assert.Contains("## You\n\ngo on", text);
    }

    [Fact]
    public void Tool_calls_are_one_line_and_long_results_are_cut()
    {
        string text = Markdown(
            new Message
            {
                Role = Role.Assistant,
                ToolCalls = [new ToolCall { Id = "c1", Type = "function", Function = new FunctionCall { Name = "read_file", Arguments = "{\n \"path\": \"a.txt\"\n}" } }]
            },
            new Message { Role = Role.Tool, ToolCallId = "c1", Content = new string('x', 5000) });

        Assert.Contains("**Tool call** `read_file` `{ \"path\": \"a.txt\" }`", text);
        Assert.Contains($"… ({3500:N0} more characters)", text);
        Assert.DoesNotContain(new string('x', 1501), text);
    }

    [Fact]
    public void Reasoning_is_folded()
    {
        string text = Markdown(new Message { Role = Role.Assistant, ReasoningContent = "think think", Content = "done" });

        Assert.Contains("<details><summary>Reasoning</summary>\n\nthink think\n\n</details>", text);
    }

    [Fact]
    public void Compaction_summary_keeps_its_text()
    {
        string text = Markdown(new Message { Role = Role.User, Content = "[Summary of the conversation so far] parser fixed" });

        Assert.Contains("## Summary of the earlier conversation\n\n[Summary of the conversation so far] parser fixed", text);
    }

    [Fact]
    public async Task Export_writes_the_default_file_in_the_workspace()
    {
        _server.Reply("Hello there!");

        var ui = await Run("hi", "/export");

        string path = _ws.PathOf($"solv-{_ws.Session.SessionId}.md");
        Assert.Contains(ui.Infos, i => i == $"Conversation exported to {path}");
        string text = await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken);
        Assert.Contains("## You\n\nhi", text);
        Assert.Contains("Hello there!", text);
    }

    [Fact]
    public async Task Export_with_a_name_refuses_to_overwrite()
    {
        _ws.Write("notes.md", "keep me");
        _server.Reply("Hello there!");

        var ui = await Run("hi", "/export notes.md");

        Assert.Contains(ui.Infos, i => i.Contains("exists. Pick another name"));
        Assert.Equal("keep me", await File.ReadAllTextAsync(_ws.PathOf("notes.md"), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Export_before_the_first_message_writes_nothing()
    {
        var ui = await Run("/export");

        Assert.Contains("Nothing to export yet.", ui.Infos);
        Assert.Empty(Directory.GetFiles(_ws.Root, "solv-*.md"));
    }
}
