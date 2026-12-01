using System.Text.RegularExpressions;

using SolventiusHarness.Core;
using SolventiusHarness.UI;
using SolventiusHarness.UI.LineEditor;

using Spectre.Console;

namespace SolventiusHarness.Tests;

public class ToolWindowViewTests
{
    private static string Plain(string text)
    {
        return Regex.Replace(text, @"\[[^\]]*\]", "");
    }

    [Theory]
    [InlineData("read_file", """{"path":"src/a.cs","offset":3}""", "read_file  src/a.cs")]
    [InlineData("grep", """{"pattern":"TODO","path":"src"}""", "grep  TODO")]
    [InlineData("run_shell", """{"command":"dotnet build\n--no-restore"}""", "run_shell  dotnet build⏎--no-restore")]
    [InlineData("web_search", """{"query":"spectre console"}""", "web_search  spectre console")]
    [InlineData("web_fetch", """{"url":"https://example.com"}""", "web_fetch  https://example.com")]
    [InlineData("list_dir", "{}", "list_dir")]
    [InlineData("list_dir", "not json", "list_dir")]
    [InlineData("list_dir", "", "list_dir")]
    public void One_line_call_picks_the_main_argument(string tool, string args, string expected)
    {
        Assert.Equal(expected, ToolViews.OneLineCall(tool, args));
    }

    [Fact]
    public void Summary_groups_tools_and_counts_failures()
    {
        var summary = ToolViews.RunSummary(
        [
            ("read_file", UiTheme.ToolOk),
            ("grep", UiTheme.ToolOk),
            ("read_file", UiTheme.ToolOk),
            ("glob", UiTheme.ToolOk),
            ("read_file", UiTheme.ToolFailed),
            ("run_shell", UiTheme.ToolRefused)
        ]);

        Assert.Equal("● read 3 files · searched 2 patterns · ran 1 command · 1 failed · 1 refused", Plain(summary));
        Assert.Contains($"[{UiTheme.ToolFailed}]1 failed[/]", summary);
    }

    [Fact]
    public void Summary_uses_singular_and_other_tools()
    {
        Assert.Equal("● listed 1 folder · called 2 tools", Plain(ToolViews.RunSummary([("list_dir", null), ("mystery", null), ("other", null)])));
    }

    [Fact]
    public void Activity_rows_render_above_the_input_and_cap()
    {
        var model = new FooterModel
        {
            Status = [("Auto", "green")],
            Activity = Enumerable.Range(1, UiTheme.ActivityMaxRows + 3).Select(i => ($"✓ read_file f{i}.cs", "grey")).ToList()
        };

        var frame = FooterView.Render(model, 60);
        var rows = frame.Rows.Select(r => Regex.Replace(r, "\e\\[[0-9;?]*[A-Za-z]", "")).ToList();

        Assert.Equal("  … 3 earlier", rows[0]);
        Assert.Equal("  ✓ read_file f4.cs", rows[1]);
        Assert.Equal($"  ✓ read_file f{UiTheme.ActivityMaxRows + 3}.cs", rows[UiTheme.ActivityMaxRows]);
        Assert.True(rows.FindIndex(r => r.StartsWith(">> ")) > UiTheme.ActivityMaxRows);
    }

    [Fact]
    public void Activity_rows_are_cut_to_the_width()
    {
        var model = new FooterModel { Activity = [(new string('x', 200), "grey")] };
        var frame = FooterView.Render(model, 40);
        Assert.True(frame.Widths[0] <= 39);
    }
}

[Collection(nameof(ConsoleCollection))]
public sealed class ToolWindowTests : IDisposable
{
    private readonly StringWriter _output = new();
    private readonly SpectreUi _ui;
    private readonly FakeTerminal _terminal = new() { Width = 100 };

    public ToolWindowTests()
    {
        var console = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Ansi = AnsiSupport.No,
            ColorSystem = ColorSystemSupport.NoColors,
            Out = new AnsiConsoleOutput(_output)
        });
        console.Profile.Width = 100;
        _ui = new SpectreUi(console);
        _ui.EnableLineEditor(new LineEditorOptions { Mode = () => SessionMode.Manual }, _terminal);
    }

    public void Dispose()
    {
        _ui.Editor?.Dispose();
    }

    private string Text => _output.ToString().Replace("\r\n", "\n");

    private string Footer => Regex.Replace(_terminal.Output.ToString(), @"\x1b\[[0-9;?]*[A-Za-z]|\x1b\][^\x07]*\x07", "");

    private void ReadTwoFiles()
    {
        _ui.ShowToolCall("read_file", """{"path":"a.cs"}""");
        _ui.ShowToolResult("read_file", "line1\nline2", ResultView.Summary);
        _ui.ShowToolCall("grep", """{"pattern":"TODO"}""");
        _ui.ShowToolResult("grep", "a.cs:1: TODO", ResultView.Summary);
    }

    [Fact]
    public void Windowed_tools_show_in_the_footer_not_the_main_output()
    {
        ReadTwoFiles();

        Assert.Equal("", Text.Trim());
        Assert.Contains("✓ read_file  a.cs · 2 lines", Footer);
        Assert.Contains("✓ grep  TODO · 1 match", Footer);
    }

    [Fact]
    public void A_running_tool_shows_an_open_mark()
    {
        _ui.ShowToolCall("run_shell", """{"command":"dotnet test"}""");
        Assert.Contains("○ run_shell  dotnet test", Footer);
    }

    [Fact]
    public void A_reply_flushes_one_summary_line_first()
    {
        ReadTwoFiles();
        _ui.ShowReply("Done.");

        var lines = Text.Split('\n').Select(l => l.TrimEnd()).Where(l => l.Length > 0).ToList();
        Assert.Equal("● read 1 file · searched 1 pattern", lines[0]);
        Assert.Contains("Done.", lines[1]);
        Assert.DoesNotContain("a.cs", Text);
    }

    [Fact]
    public void The_end_of_the_turn_flushes()
    {
        ReadTwoFiles();
        _ = _ui.ReadInputAsync(SessionMode.Manual, TestContext.Current.CancellationToken);

        Assert.Contains("● read 1 file · searched 1 pattern", Text);
        Assert.Single(Regex.Matches(Text, "● read"));
    }

    [Fact]
    public void Edit_file_stays_in_the_main_window_and_flushes_the_run_before_it()
    {
        ReadTwoFiles();
        _ui.ShowToolCall("edit_file", """{"path":"a.cs","old_string":"x","new_string":"y"}""");
        _ui.ShowToolResult("edit_file", "ok: edited a.cs", ResultView.Summary);

        var text = Text;
        int summary = text.IndexOf("● read 1 file", StringComparison.Ordinal);
        int edit = text.IndexOf("edit_file", StringComparison.Ordinal);
        Assert.True(summary >= 0 && edit > summary);
        Assert.Contains("└ edited a.cs", text);
    }

    [Fact]
    public void Failures_show_in_the_summary()
    {
        _ui.ShowToolCall("read_file", """{"path":"missing.cs"}""");
        _ui.ShowToolResult("read_file", "error: file not found", ResultView.Summary);
        _ui.ShowReply("Sorry.");

        Assert.Contains("● read 1 file · 1 failed", Text);
    }

    [Fact]
    public async Task A_confirm_drops_the_pending_call_from_the_summary_and_shows_its_result_below()
    {
        ReadTwoFiles();
        _ui.ShowToolCall("run_shell", """{"command":"rm x"}""");
        var confirm = _ui.ConfirmAsync("rm x", Tools.Risk.Destructive, TestContext.Current.CancellationToken);
        _ui.Editor!.HandleKey(Keys.Char('y'));
        _ui.Editor.HandleKey(Keys.Enter);
        await confirm;
        _ui.ShowToolResult("run_shell", "exit code: 0\n", ResultView.Summary);

        var text = Text;
        Assert.Contains("● read 1 file · searched 1 pattern", text);
        Assert.DoesNotContain("ran 1 command", text);
        Assert.True(text.IndexOf("│ rm x", StringComparison.Ordinal) > text.IndexOf("● read", StringComparison.Ordinal), text);
        Assert.Contains("└ exit 0", text);
    }

    [Fact]
    public async Task A_confirm_on_the_only_call_clears_its_open_row_from_the_footer()
    {
        _ui.ShowToolCall("run_shell", """{"command":"rm x"}""");
        var confirm = _ui.ConfirmAsync("rm x", Tools.Risk.Destructive, TestContext.Current.CancellationToken);
        _ui.Editor!.HandleKey(Keys.Char('y'));
        _ui.Editor.HandleKey(Keys.Enter);
        await confirm;
        _ui.ShowToolResult("run_shell", "exit code: 0\n", ResultView.Summary);
        _ui.ShowReply("Done.");
        _terminal.Output.Clear();
        _terminal.Width = 90;

        _ui.Editor.ShowHint("redraw");

        Assert.Contains("redraw", Footer);
        Assert.DoesNotContain("○ run_shell", Footer);
    }

    [Fact]
    public void Ctrl_o_prints_the_last_run_in_full()
    {
        ReadTwoFiles();
        _ui.ShowReply("Done.");
        _ui.Editor!.HandleKey(Keys.Ctrl('o'));

        var text = Text;
        Assert.Contains("▸ tool run · 2 calls", text);
        Assert.Contains("read_file", text);
        Assert.Contains("a.cs", text);
        Assert.Contains("line2", text);
        Assert.Contains("TODO", text);
    }

    [Fact]
    public void Ctrl_o_with_no_run_shows_a_hint()
    {
        _ui.Editor!.HandleKey(Keys.Ctrl('o'));
        Assert.Contains("No tool run yet", Footer);
    }

    [Fact]
    public void The_next_run_replaces_the_last_run()
    {
        ReadTwoFiles();
        _ui.ShowReply("one");
        _ui.ShowToolCall("list_dir", """{"path":"src"}""");
        _ui.ShowToolResult("list_dir", "a\nb", ResultView.Summary);
        _ui.ShowReply("two");
        _output.GetStringBuilder().Clear();

        _ui.Editor!.HandleKey(Keys.Ctrl('o'));

        Assert.Contains("▸ tool run · 1 call", Text);
        Assert.Contains("list_dir", Text);
        Assert.DoesNotContain("grep", Text);
    }

    [Fact]
    public void Expanded_results_print_the_full_run_at_the_flush()
    {
        _ui.ShowToolCall("read_file", """{"path":"a.cs"}""");
        _ui.ShowToolResult("read_file", "line1\nline2", ResultView.Capped);
        _ui.ShowReply("Done.");

        Assert.Contains("▸ tool run · 1 call", Text);
        Assert.Contains("line2", Text);
    }

    [Fact]
    public void Ctrl_o_shows_long_results_without_the_line_cap()
    {
        var lines = string.Join("\n", Enumerable.Range(1, 30).Select(i => $"row{i}"));
        _ui.ShowToolCall("read_file", """{"path":"a.cs"}""");
        _ui.ShowToolResult("read_file", lines, ResultView.Summary);
        _ui.ShowReply("Done.");
        _output.GetStringBuilder().Clear();

        _ui.Editor!.HandleKey(Keys.Ctrl('o'));

        Assert.Contains("row30", Text);
        Assert.DoesNotContain("more lines", Text);
    }

    [Fact]
    public void Expanded_run_still_caps_long_results()
    {
        var lines = string.Join("\n", Enumerable.Range(1, 30).Select(i => $"row{i}"));
        _ui.ShowToolCall("read_file", """{"path":"a.cs"}""");
        _ui.ShowToolResult("read_file", lines, ResultView.Capped);
        _ui.ShowReply("Done.");

        Assert.Contains("more lines", Text);
        Assert.DoesNotContain("row30", Text);
    }

    [Fact]
    public void Full_result_prints_in_full_after_a_summary_run()
    {
        var lines = string.Join("\n", Enumerable.Range(1, 30).Select(i => $"row{i}"));
        _ui.ShowToolCall("grep", """{"pattern":"x"}""");
        _ui.ShowToolResult("grep", "a.cs:1: x", ResultView.Summary);
        _ui.ShowToolCall("read_file", """{"path":"a.cs","show":true}""");
        _ui.ShowToolResult("read_file", lines, ResultView.Full);
        _ui.ShowReply("Done.");

        Assert.Matches(new Regex(@"\brow1\b"), Text);
        Assert.Contains("row30", Text);
        Assert.DoesNotContain("more lines", Text);
        Assert.DoesNotContain("a.cs:1: x", Text);
    }

    [Fact]
    public void Replay_after_a_run_shows_the_summary_line()
    {
        ReadTwoFiles();
        _ui.ShowReply("Done.");
        _output.GetStringBuilder().Clear();

        _ui.Replay();

        Assert.Contains("● read 1 file · searched 1 pattern", Text);
    }

    [Fact]
    public void Shift_tab_in_restricted_mode_shows_a_hint_and_keeps_the_mode()
    {
        var output = new StringWriter();
        var console = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Ansi = AnsiSupport.No,
            ColorSystem = ColorSystemSupport.NoColors,
            Out = new AnsiConsoleOutput(output)
        });
        var terminal = new FakeTerminal { Width = 100 };
        var ui = new SpectreUi(console);
        int cycled = 0;
        ui.EnableLineEditor(new LineEditorOptions { Mode = () => SessionMode.Restricted, CycleMode = () => cycled++ }, terminal);
        try
        {
            ui.Editor!.HandleKey(Keys.Of(ConsoleKey.Tab, shift: true));

            Assert.Equal(0, cycled);
            Assert.Contains("Restricted mode stays until you leave it with /session-mode", terminal.Output.ToString());
        }
        finally
        {
            ui.Editor?.Dispose();
        }
    }
}
