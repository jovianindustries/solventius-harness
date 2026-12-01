using System.Text.RegularExpressions;

using SolventiusHarness.Core;
using SolventiusHarness.Herdr;
using SolventiusHarness.UI;
using SolventiusHarness.UI.LineEditor;

using Spectre.Console;

namespace SolventiusHarness.Tests;

public class AgentPanelViewTests
{
    private static string Plain(string row)
    {
        return Regex.Replace(row, "\e\\[[0-9;?]*[A-Za-z]", "");
    }

    [Fact]
    public void Agent_rows_render_below_the_status_row()
    {
        var model = new FooterModel
        {
            Status = [("Auto", "green")],
            Agents = [("1 · find X", "blue", true), ("2 · tests · queued", "grey", false)]
        };

        var rows = FooterView.Render(model, 60).Rows.Select(Plain).ToList();

        int status = rows.FindIndex(r => r.Contains("Auto"));
        Assert.Equal(status + 1, rows.FindIndex(r => r.Contains("1 · find X")));
        Assert.Equal("  … 2 · tests · queued", rows[status + 2]);
        Assert.Equal(status + 2, rows.Count - 1);
    }

    [Fact]
    public void Agent_rows_cap_with_a_more_line()
    {
        var model = new FooterModel
        {
            Agents = Enumerable.Range(1, UiTheme.AgentMaxRows + 2).Select(i => ($"{i} · task", "grey", false)).ToList()
        };

        var rows = FooterView.Render(model, 60).Rows.Select(Plain).ToList();

        Assert.Equal("  … 2 more", rows[^1]);
        Assert.DoesNotContain(rows, r => r.Contains($"{UiTheme.AgentMaxRows + 1} · task"));
    }

    [Fact]
    public void No_agents_add_no_rows()
    {
        var with = FooterView.Render(new FooterModel { Status = [("Auto", "green")] }, 60);
        Assert.Contains("Auto", Plain(with.Rows[^1]));
    }

    [Fact]
    public void Agent_rows_are_cut_to_the_width()
    {
        var frame = FooterView.Render(new FooterModel { Agents = [(new string('x', 200), "grey", true)] }, 40);
        Assert.True(frame.Widths[^1] <= 39);
    }

    [Fact]
    public void Running_row_has_time_tool_and_stop_hint_only_on_the_first_row()
    {
        var started = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var first = SpectreUi.AgentRow(new AgentStatus(1, "find where X is handled", AgentState.Running, "grep  X", started), started.AddSeconds(12), true);
        var second = SpectreUi.AgentRow(new AgentStatus(2, "summarize tests", AgentState.Queued, null, started), started, false);
        var waiting = SpectreUi.AgentRow(new AgentStatus(3, "edit", AgentState.Waiting, null, started), started, false);

        Assert.Equal("1 · find where X is handled · grep  X · 12 s   alt+shift+1 stops · alt+1 log", first.Text);
        Assert.True(first.Running);
        Assert.Equal(UiTheme.AgentRunning, first.Color);
        Assert.Equal("2 · summarize tests · queued", second.Text);
        Assert.False(second.Running);
        Assert.Equal("3 · edit · waiting for you", waiting.Text);
        Assert.Equal(UiTheme.AgentWaiting, waiting.Color);
    }

    [Theory]
    [InlineData(30, 41234L, "1 · read · 5 s · ▰▰▰▱▱▱▱▱▱▱ 30% · 41.2k tok")]
    [InlineData(null, 812L, "1 · read · 5 s · 812 tok")]
    [InlineData(null, 0L, "1 · read · 5 s")]
    public void Running_row_shows_the_context_bar_and_tokens_when_known(int? percent, long tokens, string expected)
    {
        var started = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var row = SpectreUi.AgentRow(new AgentStatus(1, "read", AgentState.Running, null, started, percent, tokens), started.AddSeconds(5), false);

        Assert.Equal(expected, row.Text);
    }

    [Fact]
    public void A_long_task_is_cut()
    {
        var row = SpectreUi.AgentRow(new AgentStatus(1, new string('t', 200), AgentState.Queued, null, DateTime.UtcNow), DateTime.UtcNow, false);
        Assert.Contains(new string('t', UiTheme.AgentTaskMaxChars - 1) + "…", row.Text);
        Assert.DoesNotContain(new string('t', UiTheme.AgentTaskMaxChars), row.Text);
    }

    [Theory]
    [InlineData(ConsoleKey.D2, '@', true, true, false, 2)]
    [InlineData(ConsoleKey.D9, '(', true, true, false, 9)]
    [InlineData((ConsoleKey)0, '@', false, true, false, 2)]
    [InlineData((ConsoleKey)0, '!', false, true, false, 1)]
    [InlineData(ConsoleKey.D2, '2', false, true, false, null)]
    [InlineData(ConsoleKey.D2, '@', true, false, false, null)]
    [InlineData(ConsoleKey.D2, '@', true, true, true, null)]
    public void Stop_key_reads_alt_shift_digits_and_the_unix_form(ConsoleKey key, char c, bool shift, bool alt, bool ctrl, int? expected)
    {
        Assert.Equal(expected, LineEditor.StopAgentKey(new ConsoleKeyInfo(c, key, shift, alt, ctrl)));
    }
}

public sealed class AgentPanelEditorTests : IDisposable
{
    private readonly FakeTerminal _terminal = new() { Width = 80 };
    private readonly LineEditor _editor;
    private readonly List<int> _stopped = [];

    public AgentPanelEditorTests()
    {
        _editor = new LineEditor(_terminal, new InputHistory(), () => new FooterStatus("green", [("Auto", "green")]))
        {
            StopAgent = _stopped.Add
        };
        _editor.Start(readKeys: false);
    }

    public void Dispose()
    {
        _editor.Dispose();
    }

    [Fact]
    public void Alt_shift_digit_stops_that_agent()
    {
        _editor.SetAgents([("1 · a", "grey", true), ("2 · b", "grey", true)], [1, 2]);

        _editor.HandleKey(new ConsoleKeyInfo('@', ConsoleKey.D2, true, true, false));
        _editor.HandleKey(new ConsoleKeyInfo('!', (ConsoleKey)0, false, true, false));

        Assert.Equal([2, 1], _stopped);
        Assert.Contains("Stopped sub-agent 1", Regex.Replace(_terminal.Output.ToString(), "\e\\[[0-9;?]*[A-Za-z]", ""));
    }

    [Fact]
    public void Stop_key_without_agents_does_nothing()
    {
        _editor.HandleKey(new ConsoleKeyInfo('@', ConsoleKey.D2, true, true, false));
        Assert.Empty(_stopped);
    }

    [Fact]
    public void Stop_key_for_a_missing_agent_does_nothing()
    {
        _editor.SetAgents([("1 · a", "grey", true)], [1]);
        _editor.HandleKey(new ConsoleKeyInfo('#', ConsoleKey.D3, true, true, false));
        Assert.Empty(_stopped);
    }

    [Fact]
    public void Stop_key_uses_the_agent_number_not_the_row_position()
    {
        _editor.SetAgents([("2 · b", "grey", true), ("3 · c", "grey", true)], [2, 3]);

        _editor.HandleKey(new ConsoleKeyInfo('#', ConsoleKey.D3, true, true, false));
        _editor.HandleKey(new ConsoleKeyInfo('!', ConsoleKey.D1, true, true, false));

        Assert.Equal([3], _stopped);
    }
}

[Collection(nameof(ConsoleCollection))]
public sealed class AgentPanelUiTests : IDisposable
{
    private readonly StringWriter _output = new();
    private readonly SpectreUi _ui;
    private readonly FakeTerminal _terminal = new() { Width = 100 };

    public AgentPanelUiTests()
    {
        var console = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Ansi = AnsiSupport.No,
            ColorSystem = ColorSystemSupport.NoColors,
            Out = new AnsiConsoleOutput(_output)
        });
        _ui = new SpectreUi(console);
        _ui.EnableLineEditor(new LineEditorOptions { Mode = () => SessionMode.Manual }, _terminal);
    }

    public void Dispose()
    {
        _ui.Editor?.Dispose();
    }

    private string Footer => Regex.Replace(_terminal.Output.ToString(), @"\x1b\[[0-9;?]*[A-Za-z]|\x1b\][^\x07]*\x07", "");

    [Fact]
    public void Show_agents_draws_rows_and_the_stop_key_reaches_the_ui_callback()
    {
        var stopped = new List<int>();
        _ui.StopAgent = stopped.Add;
        _ui.ShowAgents([new AgentStatus(1, "find X", AgentState.Running, null, DateTime.UtcNow)]);

        Assert.Contains("1 · find X", Footer);
        _ui.Editor!.HandleKey(new ConsoleKeyInfo('!', ConsoleKey.D1, true, true, false));
        Assert.Equal([1], stopped);
    }

    [Fact]
    public void An_empty_agent_list_draws_nothing_extra()
    {
        _ui.ShowAgents([]);
        _terminal.Output.Clear();
        _terminal.Width++;
        _ui.Editor!.SetBusy(null);

        Assert.DoesNotContain(" · ", Footer.Replace("Manual · ", "").Replace(" · ? for shortcuts", ""));
    }

    [Fact]
    public void Reasoning_progress_shows_in_the_window_and_clears_on_a_reply()
    {
        _ui.ShowReasoningProgress("first thought");
        _ui.ShowReasoningProgress("checking the\nsecond file");
        var footer = Footer;
        Assert.Contains("✻ checking the second file", footer);

        _ui.ShowReply("Done.");
        _terminal.Output.Clear();
        _terminal.Width++;
        _ui.Editor!.SetBusy(null);
        Assert.DoesNotContain("✻", Footer);
    }

    [Fact]
    public void Reasoning_progress_clears_on_a_tool_call()
    {
        _ui.ShowReasoningProgress("thinking");
        _ui.ShowToolCall("read_file", """{"path":"a.cs"}""");
        _terminal.Output.Clear();
        _terminal.Width++;
        _ui.Editor!.SetBusy(null);

        Assert.DoesNotContain("✻", Footer);
        Assert.Contains("read_file  a.cs", Footer);
    }
}

public class AgentHookForwardingTests
{
    [Fact]
    public void Wrappers_forward_agents_stop_callback_and_reasoning_progress()
    {
        var spectreOutput = new StringWriter();
        var console = AnsiConsole.Create(new AnsiConsoleSettings { Ansi = AnsiSupport.No, Out = new AnsiConsoleOutput(spectreOutput) });
        var inner = new SpectreUi(console);
        Action<int> stop = _ => { };
        IUserInterface notify = new NotifyUi(inner, 60, () => { });
        IUserInterface herdr = new HerdrUi(notify, "w1:p2", _ => Task.CompletedTask);

        herdr.StopAgent = stop;
        herdr.OpenAgentLog = stop;
        herdr.ShowAgents([new AgentStatus(1, "t", AgentState.Queued, null, DateTime.UtcNow)]);
        herdr.ShowReasoningProgress("x");

        Assert.Same(stop, inner.StopAgent);
        Assert.Same(stop, herdr.StopAgent);
        Assert.Same(stop, inner.OpenAgentLog);
        Assert.Same(stop, herdr.OpenAgentLog);
    }
}
