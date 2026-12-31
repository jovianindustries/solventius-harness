using System.Text.RegularExpressions;

using SolventiusHarness.Core;
using SolventiusHarness.Tools;
using SolventiusHarness.UI;
using SolventiusHarness.UI.LineEditor;

using Spectre.Console;

namespace SolventiusHarness.Tests;

[Collection(nameof(ConsoleCollection))]
public sealed class SpectreUiFlowTests : IDisposable
{
    private readonly StringWriter _output = new();
    private readonly IAnsiConsole _console;
    private readonly SpectreUi _ui;
    private readonly FakeTerminal _terminal = new() { Width = 120 };

    public SpectreUiFlowTests()
    {
        _console = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Ansi = AnsiSupport.No,
            ColorSystem = ColorSystemSupport.NoColors,
            Out = new AnsiConsoleOutput(_output)
        });
        _console.Profile.Width = 120;
        _ui = new SpectreUi(_console);
    }

    public void Dispose()
    {
        _ui.Editor?.Dispose();
    }

    private void WithEditor(LineEditorOptions? options = null)
    {
        _ui.EnableLineEditor(options ?? new LineEditorOptions { Mode = () => SessionMode.Manual, Model = () => "qwen" }, _terminal);
    }

    private List<string> Lines()
    {
        return _output.ToString().Replace("\r\n", "\n").Split('\n').Select(l => l.TrimEnd()).ToList();
    }

    private string Footer()
    {
        return Regex.Replace(_terminal.Output.ToString(), @"\x1b\[[0-9;?]*[A-Za-z]|\x1b\][^\x07]*\x07", "");
    }

    private void ClearOutput()
    {
        _output.GetStringBuilder().Clear();
        _terminal.Output.Clear();
    }

    private static bool IsRule(string line)
    {
        return line.Length > 0 && line.All(c => c == '─');
    }

    [Fact]
    public async Task An_open_confirm_ends_as_no_when_the_turn_is_cancelled()
    {
        WithEditor();
        using var stop = new CancellationTokenSource();

        var confirm = _ui.ConfirmAsync("delete a", Risk.Destructive, stop.Token);
        Assert.False(confirm.IsCompleted);
        stop.Cancel();

        Assert.Equal(ConfirmAnswer.No, await confirm.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
        Assert.False(_ui.Editor!.AnswerConfirm(ConfirmAnswer.Yes));
    }

    [Fact]
    public void User_echo_has_one_rule_above_the_text()
    {
        _ui.ShowUserMessage("hello");

        var lines = Lines();
        Assert.Single(lines, IsRule);
        int text = lines.FindIndex(l => l.Contains(">> hello"));
        Assert.True(IsRule(lines[text - 1]));
        Assert.False(IsRule(lines[text + 1]));
    }

    [Fact]
    public void Report_draws_tables_and_one_box_per_item_with_the_full_text()
    {
        string longText = string.Join(' ', Enumerable.Repeat("word", 60)) + " END";
        _ui.ShowReport(new Report("plain", [
            new ReportNote("summary line"),
            new ReportTable(null, ["part", "tokens"], [["history", "20,989"]], [1]),
            new ReportItems("built-in", [new ReportItem("init", longText, "loaded")])
        ]));

        var text = _output.ToString();
        Assert.Contains("summary line", text);
        Assert.Contains("20,989", text);
        Assert.Contains("╭─init · loaded", text);
        Assert.Contains("END", text);
        Assert.DoesNotContain("plain", text);
        Assert.DoesNotContain("…", text);
    }

    [Fact]
    public void Replay_reemits_the_blocks_in_order_after_a_clear()
    {
        WithEditor();
        _ui.ShowInfo("first block");
        _ui.ShowWarning("second block");
        ClearOutput();

        _ui.Replay();

        var text = _output.ToString();
        Assert.True(text.IndexOf("first block", StringComparison.Ordinal) < text.IndexOf("second block", StringComparison.Ordinal));
        Assert.Contains("first block", text);
        var raw = _terminal.Output.ToString();
        Assert.Contains("\e[2J\e[3J\e[H", raw);
        Assert.Contains("qwen", Footer());
    }

    [Fact]
    public void Replay_renders_rules_at_the_new_width()
    {
        WithEditor();
        _ui.ShowUserMessage("hi");
        Assert.Equal(120, Lines().First(IsRule).Length);
        ClearOutput();

        _console.Profile.Width = 50;
        _ui.Replay();

        Assert.Equal(50, Lines().First(IsRule).Length);
    }

    [Fact]
    public void Clear_screen_empties_the_replay_list()
    {
        WithEditor();
        _ui.ShowInfo("old");
        _ui.ClearScreen();
        ClearOutput();

        _ui.Replay();

        Assert.Equal(0, _ui.TranscriptCount);
        Assert.DoesNotContain("old", _output.ToString());
    }

    [Fact]
    public void Replay_list_keeps_only_the_newest_blocks()
    {
        WithEditor();
        for (int i = 0; i < UiTheme.ReplayMaxBlocks + 5; i++)
        {
            _ui.ShowInfo($"block {i}");
        }
        ClearOutput();

        _ui.Replay();

        Assert.Equal(UiTheme.ReplayMaxBlocks, _ui.TranscriptCount);
        var text = _output.ToString();
        Assert.DoesNotContain("block 4\n", text.Replace("\r\n", "\n"));
        Assert.Contains($"block {UiTheme.ReplayMaxBlocks + 4}", text);
    }

    [Fact]
    public void A_resize_calls_replay_after_the_width_settles()
    {
        WithEditor();
        _ui.ShowInfo("kept");
        _ui.Editor!.ResizeSettle = TimeSpan.Zero;
        _ui.Editor.Tick();
        ClearOutput();
        Assert.DoesNotContain("kept", _output.ToString());

        _terminal.Width = 80;
        _ui.Editor.Tick();
        _ui.Editor.Tick();

        Assert.Contains("kept", _output.ToString());
    }

    [Theory]
    [InlineData(0, "▱▱▱▱▱▱▱▱▱▱ 0%")]
    [InlineData(31, "▰▰▰▱▱▱▱▱▱▱ 31%")]
    [InlineData(100, "▰▰▰▰▰▰▰▰▰▰ 100%")]
    [InlineData(130, "▰▰▰▰▰▰▰▰▰▰ 130%")]
    public void Context_bar_fills_by_percent(int percent, string expected)
    {
        Assert.Equal(expected, SpectreUi.ContextBar(percent));
    }

    [Theory]
    [InlineData(999, "999")]
    [InlineData(3412, "3.4k")]
    [InlineData(45123, "45k")]
    [InlineData(262144, "262k")]
    [InlineData(1000000, "1M")]
    [InlineData(1500000, "1.5M")]
    public void Short_count_uses_k_and_M(int count, string expected)
    {
        Assert.Equal(expected, SpectreUi.ShortCount(count));
    }

    [Fact]
    public void Context_bar_shows_used_and_size_before_the_percent()
    {
        Assert.Equal("▰▰▱▱▱▱▱▱▱▱ (45k / 262k) 17%", SpectreUi.ContextBar(17, (45123, 262144)));
    }

    [Fact]
    public void Footer_shows_the_context_bar_not_the_long_text()
    {
        WithEditor();
        _ui.ShowContext(310, 1000);
        _ui.Editor!.SetBusy(null);

        var footer = Footer();
        Assert.Contains("▰▰▰▱▱▱▱▱▱▱ (310 / 1k) 31%", footer);
        Assert.DoesNotContain("context 310", footer);
    }

    [Fact]
    public void Footer_shows_last_cache_percent_after_stats_and_hides_after_context_reset()
    {
        WithEditor();
        _ui.ShowStats(new Timings { PromptN = 100, CacheN = 900, PredictedN = 50 }, 4096);
        _ui.Editor!.SetBusy(null);

        Assert.Contains("cache 90%", Footer());

        ClearOutput();
        _ui.ShowContext(200, 4096);
        _ui.Editor!.SetBusy(null);

        Assert.DoesNotContain("cache 90%", Footer());
    }

    [Fact]
    public void Footer_top_rule_shows_the_workspace_folder_name()
    {
        var dir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "solv-ws-" + Guid.NewGuid().ToString("N")[..6]));
        try
        {
            WithEditor(new LineEditorOptions { Mode = () => SessionMode.Manual, Workspace = () => dir.FullName });

            Assert.Contains($" {dir.Name} ──", Footer());
        }
        finally
        {
            _ui.Editor?.Dispose();
            dir.Delete();
        }
    }

    [Fact]
    public void Replay_preserves_edit_line_numbers_after_file_changes()
    {
        using var ws = new TestWorkspace();
        ws.Write("app.cs", "line1\nline2\nvar a = 1;\n");
        WithEditor(new LineEditorOptions { Mode = () => SessionMode.Manual, Workspace = () => ws.Root });
        var args = """{"path":"app.cs","old_string":"var a = 1;","new_string":"var a = 2;"}""";

        _ui.ShowToolCall("edit_file", args);
        Assert.Contains("3 - ", _output.ToString());

        ws.Write("app.cs", "line1\nline2\nvar a = 2;\n");
        ClearOutput();
        _ui.Replay();

        Assert.Contains("3 - ", _output.ToString());
    }
}
