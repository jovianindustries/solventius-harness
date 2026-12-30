using System.Text.RegularExpressions;

using SolventiusHarness.Core;
using SolventiusHarness.Tools;
using SolventiusHarness.UI;

using Spectre.Console;

namespace SolventiusHarness.Tests;

[Collection(nameof(ConsoleCollection))]
public class SpectreUiTests : IDisposable
{
    private readonly TextReader _in = Console.In;
    private readonly StringWriter _output = new();
    private readonly IAnsiConsole _console;
    private readonly SpectreUi _ui;

    public SpectreUiTests()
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
        Console.SetIn(_in);
    }

    private List<string> Lines()
    {
        return _output.ToString().Replace("\r\n", "\n").Split('\n').Select(l => l.TrimEnd()).ToList();
    }

    private static readonly Regex StatsLine = new(@"^\d+\.\d s( · |$)");

    [Fact]
    public void Streamed_reply_prints_finished_blocks_once_and_the_rest_at_the_end()
    {
        _ui.ShowReplyProgress("First paragraph.\n\nSec");
        var during = _output.ToString();
        _ui.ShowReplyProgress("First paragraph.\n\nSecond paragraph.");
        _ui.ShowReply("First paragraph.\n\nSecond paragraph.");

        Assert.Contains("First paragraph.", during);
        Assert.DoesNotContain("Sec", during);
        var lines = Lines();
        Assert.Single(lines, l => l.Contains("First paragraph."));
        Assert.Single(lines, l => l.Contains("Second paragraph."));
        Assert.Single(lines, l => l.Contains('●'));
    }

    [Fact]
    public void Stopped_stream_prints_the_unfinished_part_with_a_mark()
    {
        _ui.ShowReplyProgress("Done block.\n\nhalf writ");
        _ui.StopReplyProgress();
        _ui.ShowReply("next answer");

        var lines = Lines();
        Assert.Single(lines, l => l.Contains("half writ"));
        Assert.Single(lines, l => l.Contains("(stopped)"));
        Assert.Single(lines, l => l.Contains("next answer") && l.Contains('●'));
    }

    [Fact]
    public void Live_rows_wrap_a_long_paragraph_at_words_and_keep_the_last_rows()
    {
        var rows = SpectreUi.LiveRows("one two three four five six seven eight nine ten", 10, 3);

        Assert.Equal(["seven", "eight nine", "ten"], rows);
        Assert.All(rows, r => Assert.True(r.Length <= 10));
    }

    [Fact]
    public void Live_rows_cut_a_word_longer_than_the_width_and_keep_blank_lines()
    {
        Assert.Equal(["abcde", "fghij", "", "x"], SpectreUi.LiveRows("abcdefghij\n\nx", 5, 10));
    }

    [Fact]
    public void Streamed_reasoning_prints_finished_paragraphs_once_and_the_rest_at_the_end()
    {
        _ui.ShowReasoningStream("Check the tests first.\n\nThen rea");
        var during = _output.ToString();
        _ui.ShowReasoningStream("Check the tests first.\n\nThen read the loop.");
        _ui.ShowReasoning("Check the tests first.\n\nThen read the loop.", true);

        Assert.Contains("Check the tests first.", during);
        Assert.DoesNotContain("Then rea", during);
        var lines = Lines();
        Assert.Single(lines, l => l.Contains("Check the tests first."));
        Assert.Single(lines, l => l.Contains("Then read the loop."));
        Assert.Single(lines, l => l.Contains('✻'));
        Assert.DoesNotContain(lines, l => l.Contains("reasoning ·"));
    }

    [Fact]
    public void Reasoning_that_differs_from_the_stream_is_printed_whole()
    {
        _ui.ShowReasoningStream("Draft idea.\n\nmore");
        _ui.ShowReasoning("Another idea", true);

        var lines = Lines();
        Assert.Single(lines, l => l.Contains("Another idea"));
        Assert.Equal(2, lines.Count(l => l.Contains('✻')));
    }

    [Fact]
    public void Reasoning_without_a_stream_still_shows_the_panel()
    {
        _ui.ShowReasoning("A plain thought that is longer than the panel header", true);

        Assert.Contains(Lines(), l => l.Contains("reasoning · 52 chars"));
    }

    [Fact]
    public void A_reply_that_differs_from_the_streamed_text_is_printed_whole()
    {
        _ui.ShowReplyProgress("Draft\n\nmore");
        _ui.ShowReply("Something else");

        Assert.Single(Lines(), l => l.Contains("Something else"));
    }

    private static Timings Timing(int predicted, double ms, int prompt, int cached)
    {
        return new Timings { PredictedN = predicted, PredictedMs = ms, PromptN = prompt, CacheN = cached };
    }

    [Fact]
    public void Welcome_shows_version_model_endpoint_workspace_and_mode()
    {
        _ui.ShowWelcome("qwen", "http://localhost:8080/", "D:\\work", SessionMode.Plan);

        var text = _output.ToString();
        Assert.Contains("Solventius Harness", text);
        Assert.Contains(AppVersion.Text, text);
        Assert.Contains("qwen", text);
        Assert.Contains("http://localhost:8080/", text);
        Assert.Contains("D:\\work", text);
        Assert.Contains("Plan", text);
        Assert.Contains("/help", text);
        Assert.All(AppLogo.Lines, line => Assert.Contains(line.Trim(), text));
    }

    [Fact]
    public void Welcome_without_a_model_says_how_to_pick_one()
    {
        _ui.ShowWelcome(null, null, "D:\\work", SessionMode.Manual);

        Assert.Contains("pick one with /model", _output.ToString());
    }

    [Fact]
    public void Welcome_shows_the_context_row_when_known()
    {
        _ui.ShowWelcome("qwen", "http://localhost:8080/", "D:\\work", SessionMode.Plan, "65536 (server)");

        var text = _output.ToString();
        Assert.Contains("context", text);
        Assert.Contains("65536 (server)", text);
    }

    [Fact]
    public void Welcome_has_no_context_row_without_a_value()
    {
        _ui.ShowWelcome("qwen", "http://localhost:8080/", "D:\\work", SessionMode.Plan);

        Assert.DoesNotContain("context", _output.ToString());
    }

    [Fact]
    public void Version_is_short_and_readable()
    {
        Assert.False(string.IsNullOrWhiteSpace(AppVersion.Text));
        Assert.DoesNotContain("+", AppVersion.Text);
    }

    [Fact]
    public async Task Stats_are_shown_once_per_turn_after_the_reply_with_totals()
    {
        Console.SetIn(new StringReader("hi\nnext\n"));
        var ct = TestContext.Current.CancellationToken;

        await _ui.ReadInputAsync(SessionMode.Manual, ct);
        _ui.ShowStats(Timing(40, 1000, 10, 100), 32768);
        _ui.ShowToolCall("grep", "{\"pattern\":\"x\"}");
        _ui.ShowToolResult("grep", "a.cs:1: x", ResultView.Summary);
        _ui.ShowStats(Timing(60, 1000, 5, 200), 32768);
        _ui.ShowReply("done");
        await _ui.ReadInputAsync(SessionMode.Manual, ct);

        var lines = Lines();
        var stats = Assert.Single(lines, l => StatsLine.IsMatch(l));
        Assert.Contains("1 tool", stats);
        Assert.Contains("50 tok/s", stats);
        Assert.Contains("prompt 5 · cached 200", stats);
        Assert.True(lines.IndexOf(stats) > lines.FindIndex(l => l.Contains("done")), "stats line is not after the reply");
    }

    [Fact]
    public async Task Slash_commands_get_no_stats_line()
    {
        Console.SetIn(new StringReader("/help\nnext\n"));
        var ct = TestContext.Current.CancellationToken;

        await _ui.ReadInputAsync(SessionMode.Manual, ct);
        _ui.ShowInfo("help text");
        await _ui.ReadInputAsync(SessionMode.Manual, ct);

        Assert.DoesNotContain(Lines(), l => StatsLine.IsMatch(l));
    }

    [Fact]
    public void Consecutive_tool_calls_sit_together_and_a_blank_line_follows_the_group()
    {
        _ui.ShowToolCall("grep", "{\"pattern\":\"x\"}");
        _ui.ShowToolResult("grep", "a.cs:1: x\nb.cs:2: x", ResultView.Summary);
        _ui.ShowToolCall("list_dir", "{\"path\":\".\"}");
        _ui.ShowToolResult("list_dir", "a.cs\nb.cs\nsrc/", ResultView.Summary);
        _ui.ShowReply("done");

        var lines = Lines();
        var first = lines.FindIndex(l => l.Contains("grep"));
        var reply = lines.FindIndex(l => l.Contains("● done"));
        Assert.Equal(["2 matches", "list_dir", "3 entries"], lines[(first + 1)..(first + 4)].Select(l => l.Contains("matches") ? "2 matches" : l.Contains("entries") ? "3 entries" : l.Contains("list_dir") ? "list_dir" : l));
        Assert.Equal("", lines[reply - 1]);
        Assert.Equal(first + 5, reply);
    }

    [Fact]
    public void Code_in_a_reply_is_printed_as_is_so_it_can_be_copied()
    {
        string longLine = "var message = \"" + new string('x', 180) + "\";";
        _ui.ShowReply($"Run this:\n\n```csharp\nif (a)\n{{\n    {longLine}\n\tTab();\n}}\n```\n\nThen build.");

        var output = _output.ToString().Replace("\r\n", "\n");
        var lines = Lines();

        Assert.Contains("\nif (a)\n{\n    " + longLine + "\n\tTab();\n}\n", output);
        Assert.DoesNotContain(lines, l => l.Contains('│'));
        Assert.Contains(lines, l => l.StartsWith("● Run this:"));
        Assert.Contains(lines, l => l.StartsWith("  Then build."));
        Assert.Contains(lines, l => l.StartsWith("── csharp ─"));
    }

    [Fact]
    public void A_reply_that_starts_with_code_still_gets_its_marker()
    {
        _ui.ShowReply("```\nls -la\n```");

        var lines = Lines();

        Assert.Equal("●", lines[0]);
        Assert.Contains("ls -la", lines);
    }

    [Fact]
    public void Collapsed_reasoning_is_one_thought_line()
    {
        _ui.ShowReasoning("Let me think about this", false);

        var lines = Lines().Where(l => l.Length > 0).ToList();
        Assert.Equal("✻ thought · 23 chars", Assert.Single(lines));
    }

    [Fact]
    public void Expanded_reasoning_shows_the_text()
    {
        _ui.ShowReasoning("Let me think about this", true);

        Assert.Contains("Let me think about this", _output.ToString());
    }

    [Theory]
    [InlineData(Risk.Destructive, "confirm · destructive")]
    [InlineData(Risk.Write, "confirm · write")]
    public async Task Confirm_shows_the_risk_and_that_enter_means_no(Risk risk, string header)
    {
        Console.SetIn(new StringReader("\n"));

        var allowed = await _ui.ConfirmAsync("delete file old.txt (5 B)", risk, TestContext.Current.CancellationToken);

        Assert.Equal(ConfirmAnswer.No, allowed);
        var text = _output.ToString();
        Assert.Contains(header, text);
        Assert.Contains("[y/N/a]", text);
        Assert.Contains("delete file old.txt (5 B)", text);
    }

    [Theory]
    [InlineData("read_file", "line1\nline2\nline3", "3 lines")]
    [InlineData("read_file", "", "0 lines")]
    [InlineData("grep", "a.cs:1: x\nb.cs:4: x\n… 2 of 9 matches shown (max 50 per file). Narrow the pattern or the path.", "2 matches")]
    [InlineData("grep", "no matches", "no matches")]
    [InlineData("grep", "no matches. The pattern was searched as plain text; it looks like a regular expression, set regex to true to use it as one.", "no matches")]
    [InlineData("list_dir", "a.cs\nsrc/\n… 3 more entries not shown. List a subdirectory to narrow down.", "2 entries")]
    [InlineData("list_dir", "(empty directory)", "empty")]
    [InlineData("web_search", "1. A\n   http://a\n   x\n\n2. B\n   http://b\n   y", "2 results")]
    [InlineData("web_search", "no results", "no results")]
    [InlineData("run_shell", "exit code: 0\nhello\nworld\n", "exit 0 · 2 lines")]
    [InlineData("run_shell", "exit code: 1\n", "exit 1 · 0 lines")]
    [InlineData("create_file", "ok: created a.txt (3 lines)", "created a.txt (3 lines)")]
    [InlineData("edit_file", "error: old_string not found in a.txt", "error: old_string not found in a.txt")]
    [InlineData("run_shell", "cancelled: user declined", "cancelled: user declined")]
    [InlineData("create_file", "blocked: Plan is read-only.", "blocked: Plan is read-only.")]
    public void Result_summary_is_short_and_specific(string tool, string result, string expected)
    {
        Assert.Equal(expected, ToolViews.ResultSummary(tool, result).Text);
    }

    [Theory]
    [InlineData("run_shell", "exit code: 1\nboom", true)]
    [InlineData("run_shell", "exit code: 0\nfine", false)]
    [InlineData("read_file", "error: file not found", true)]
    [InlineData("read_file", "hello", false)]
    public void Failures_are_marked_in_the_failure_color(string tool, string result, bool failed)
    {
        Assert.Equal(failed, ToolViews.ResultSummary(tool, result).Color == UiTheme.ToolFailed);
    }

    [Fact]
    public void Long_summaries_are_cut()
    {
        var text = ToolViews.ResultSummary("edit_file", "error: " + new string('x', 500)).Text;

        Assert.Equal(UiTheme.ToolSummaryMaxChars, text.Length);
        Assert.EndsWith("…", text);
    }

    [Theory]
    [InlineData(1000, 2000, 276, 32768, "context 3,276 / 32,768 (10%)")]
    [InlineData(20000, 9000, 1000, 32768, "context 30,000 / 32,768 (92%)")]
    [InlineData(10, 20, 30, 0, "context 60")]
    public async Task Stats_line_shows_context_used_out_of_the_model_size(int prompt, int cached, int predicted, int size, string expected)
    {
        Console.SetIn(new StringReader("hi\nnext\n"));
        var ct = TestContext.Current.CancellationToken;

        await _ui.ReadInputAsync(SessionMode.Manual, ct);
        _ui.ShowStats(new Timings { PromptN = prompt, CacheN = cached, PredictedN = predicted, PredictedMs = 1000 }, size);
        await _ui.ReadInputAsync(SessionMode.Manual, ct);

        Assert.Contains(expected, Assert.Single(Lines(), l => StatsLine.IsMatch(l)));
    }

    [Fact]
    public async Task Context_comes_from_the_last_request_of_the_turn()
    {
        Console.SetIn(new StringReader("hi\nnext\n"));
        var ct = TestContext.Current.CancellationToken;

        await _ui.ReadInputAsync(SessionMode.Manual, ct);
        _ui.ShowStats(new Timings { PromptN = 100, CacheN = 0, PredictedN = 50 }, 1000);
        _ui.ShowStats(new Timings { PromptN = 20, CacheN = 150, PredictedN = 30 }, 1000);
        await _ui.ReadInputAsync(SessionMode.Manual, ct);

        Assert.Contains("context 200 / 1,000 (20%)", Assert.Single(Lines(), l => StatsLine.IsMatch(l)));
    }

    private static string FooterText(SpectreUi ui, UI.LineEditor.LineEditorOptions options)
    {
        var terminal = new FakeTerminal { Width = 120 };
        ui.EnableLineEditor(options, terminal);
        ui.Editor!.Dispose();
        return Regex.Replace(terminal.Output.ToString(), @"\x1b\[[0-9;?]*[A-Za-z]|\x1b\][^\x07]*\x07", "");
    }

    [Fact]
    public void Footer_shows_the_thinking_label_after_the_mode()
    {
        var text = FooterText(_ui, new UI.LineEditor.LineEditorOptions { Mode = () => SessionMode.Plan, Model = () => "qwen", Thinking = () => "think: high" });

        Assert.Contains("Plan · think: high · qwen", text);
    }

    [Fact]
    public void Footer_has_no_thinking_part_without_a_label()
    {
        var text = FooterText(_ui, new UI.LineEditor.LineEditorOptions { Mode = () => SessionMode.Plan, Model = () => "qwen" });

        Assert.Contains("Plan · qwen", text);
        Assert.DoesNotContain("think:", text);
    }

    [Fact]
    public void ShowReport_escapes_brackets_and_controls_in_table_title()
    {
        var report = new Report("summary", [new ReportTable("Review [Batch 12]\e]52;c;abc\a", ["Description Column Header"], [["wide enough value for title"]], [])]);

        _ui.ShowReport(report);

        var output = _output.ToString();
        Assert.Contains("Review [Batch 12]", output);
        Assert.Contains("␛]52;", output);
        Assert.DoesNotContain("\e]52;", output, StringComparison.Ordinal);
    }

    [Fact]
    public void MarkdownLite_link_does_not_span_earlier_brackets_and_supports_tilde_fences()
    {
        var blocks = MarkdownLite.Render("- [x] See [docs](https://example.com)\n\n~~~cs\nvar x = 1;\n~~~");
        foreach (var block in blocks)
        {
            _console.Write(block);
        }

        var output = _output.ToString();
        Assert.Contains("[x] See docs (https://example.com)", output);
        Assert.Contains("var x = 1;", output);
    }

    [Fact]
    public void FinishedReplyLength_matches_fence_length_and_closing_whitespace()
    {
        string text = "````md\n```cs\nint x = 1;\n```\n\nStill inside\n````\n\nAfter";

        int done = SpectreUi.FinishedReplyLength(text);

        Assert.Equal(text.IndexOf("After", StringComparison.Ordinal), done);
    }

    [Fact]
    public void LiveRows_handles_non_positive_width_and_surrogate_pairs()
    {
        var zero = SpectreUi.LiveRows("hello", 0, 3);
        Assert.NotEmpty(zero);

        var emoji = SpectreUi.LiveRows("a😀b", 2, 10);
        Assert.All(emoji, row => Assert.True(row.EnumerateRunes().All(r => r.Value != 0xFFFD)));
    }

    [Fact]
    public void ToolViews_EditPanel_caps_lines_and_sanitizes_controls()
    {
        var oldText = string.Join("\n", Enumerable.Range(0, 200).Select(i => $"old {i} \e[31mred\e[0m \u202espoof"));
        var newText = string.Join("\n", Enumerable.Range(0, 200).Select(i => $"new {i}"));
        var args = System.Text.Json.JsonSerializer.Serialize(new { path = "a.txt", old_string = oldText, new_string = newText });

        var view = ToolViews.TryBuild("edit_file", args);
        Assert.NotNull(view);
        _console.Write(view!);

        var output = _output.ToString();
        Assert.Contains("more lines", output);
        Assert.Contains("␛[31m", output);
        Assert.Contains("[U+202E]", output);
    }

    [Fact]
    public void ToolViews_ResultSummary_counts_crlf_web_search_results()
    {
        var (text, _) = ToolViews.ResultSummary("web_search", "one\r\n\r\ntwo\r\n\r\nthree");

        Assert.Equal("3 results", text);
    }

    [Fact]
    public void SyntaxHighlighter_yaml_long_hyphens_do_not_stall()
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var lines = SyntaxHighlighter.HighlightLines(new string('-', 2000), "yaml");
        sw.Stop();

        Assert.Single(lines);
        Assert.True(sw.Elapsed < TimeSpan.FromMilliseconds(500));
    }

    [Fact]
    public void ShowImage_handles_relative_or_invalid_path_without_throwing()
    {
        _ui.ShowImage("img.png", "relative/img.png");
        _ui.ShowImage("bad", "bad\0path");

        Assert.Contains("relative/img.png", _output.ToString());
    }
}
