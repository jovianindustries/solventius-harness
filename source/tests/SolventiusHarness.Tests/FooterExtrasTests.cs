using System.Text.RegularExpressions;

using SolventiusHarness.UI;
using SolventiusHarness.UI.LineEditor;

namespace SolventiusHarness.Tests;

public class FooterExtrasTests
{
    private static FooterModel Model(string text = "")
    {
        return new FooterModel
        {
            Text = text,
            Cursor = text.Length,
            Status = [("Auto", "green"), ("qwen3-8b", "grey")]
        };
    }

    private static string Plain(string row)
    {
        return Regex.Replace(row, "\e\\[[0-9;?]*[A-Za-z]", "");
    }

    private static int InputRow(FooterFrame frame)
    {
        return frame.Rows.Select(Plain).ToList().FindIndex(r => r.StartsWith(">> ", StringComparison.Ordinal));
    }

    private static List<string> InputRows(FooterFrame frame)
    {
        int first = InputRow(frame);
        return frame.Rows.Skip(first).Select(Plain).TakeWhile(r => !r.StartsWith('─')).ToList();
    }

    [Fact]
    public void A_word_that_does_not_fit_moves_to_the_next_line()
    {
        var frame = FooterView.Render(Model("hello brave new world"), 20);

        Assert.Equal([">> hello brave new ", "   world"], InputRows(frame));
        Assert.Equal((frame.Rows.Count - 3, 8), (frame.CursorRow, frame.CursorCol));
    }

    [Fact]
    public void A_word_longer_than_the_line_is_still_split()
    {
        var frame = FooterView.Render(Model("a " + new string('x', 30)), 20);
        var rows = InputRows(frame);

        Assert.Equal(">> a ", rows[0]);
        Assert.Equal("   " + new string('x', 16), rows[1]);
        Assert.Equal("   " + new string('x', 14), rows[2]);
    }

    [Fact]
    public void The_cursor_inside_a_moved_word_follows_it()
    {
        var text = "hello brave new world";
        var model = Model(text);
        model.Cursor = text.IndexOf("world", StringComparison.Ordinal) + 2;

        var frame = FooterView.Render(model, 20);

        Assert.Equal(InputRow(frame) + 1, frame.CursorRow);
        Assert.Equal(5, frame.CursorCol);
    }

    [Fact]
    public void A_cursor_at_the_start_of_a_moved_word_sits_at_the_line_start()
    {
        var text = "hello brave new world";
        var model = Model(text);
        model.Cursor = text.IndexOf("world", StringComparison.Ordinal);

        var frame = FooterView.Render(model, 20);

        Assert.Equal((InputRow(frame) + 1, 3), (frame.CursorRow, frame.CursorCol));
    }

    [Fact]
    public void Wrapped_rows_never_reach_the_last_column()
    {
        var text = string.Join(" ", Enumerable.Range(1, 40).Select(i => new string((char)('a' + i % 26), i % 9 + 1)));
        var frame = FooterView.Render(Model(text), 30);

        Assert.All(frame.Widths, w => Assert.True(w <= 29, $"row width {w}"));
        Assert.Equal(text, string.Concat(InputRows(frame).Select(r => r[3..])));
    }

    [Fact]
    public void Newlines_still_start_new_lines()
    {
        var frame = FooterView.Render(Model("one\ntwo three"), 40);
        Assert.Equal([">> one", "   two three"], InputRows(frame));
    }

    [Fact]
    public void Top_rule_ends_with_the_workspace_name()
    {
        var model = Model();
        model.RuleTitle = "solventius-harness";

        var frame = FooterView.Render(model, 60);

        var top = Plain(frame.Rows[0]);
        Assert.EndsWith(" solventius-harness ──", top);
        Assert.Equal(59, TextWidth.Of(top));
        Assert.Equal(59, frame.Widths[0]);
        Assert.Equal(new string('─', 59), Plain(frame.Rows[2]));
    }

    [Fact]
    public void Top_rule_shows_the_branch_after_the_name()
    {
        var model = Model();
        model.RuleTitle = "solventius-harness";
        model.RuleDetail = "alpha-bug-fixes";

        var top = Plain(FooterView.Render(model, 80).Rows[0]);

        Assert.EndsWith(" solventius-harness · alpha-bug-fixes ──", top);
        Assert.Equal(79, TextWidth.Of(top));
    }

    [Fact]
    public void No_title_gives_a_plain_rule()
    {
        Assert.Equal(new string('─', 39), Plain(FooterView.Render(Model(), 40).Rows[0]));
    }

    [Fact]
    public void A_narrow_window_cuts_the_branch_first_then_the_name()
    {
        var (row, width) = FooterView.TitleRule("solventius-harness", "alpha-bug-fixes", 36);
        var plain = Plain(row);
        Assert.Equal(36, width);
        Assert.Equal(36, TextWidth.Of(plain));
        Assert.Contains("solventius-harness · ", plain);
        Assert.Contains("…", plain);

        var (narrow, _) = FooterView.TitleRule("solventius-harness", "alpha-bug-fixes", 24);
        var narrowPlain = Plain(narrow);
        Assert.Equal(24, TextWidth.Of(narrowPlain));
        Assert.DoesNotContain("alpha", narrowPlain);
        Assert.Contains("solvent", narrowPlain);
        Assert.StartsWith(new string('─', 8), narrowPlain);
    }

    [Fact]
    public void A_title_with_no_room_gives_a_plain_rule()
    {
        var (row, width) = FooterView.TitleRule("name", null, 12);
        Assert.Equal(new string('─', 12), Plain(row));
        Assert.Equal(12, width);
    }

    [Theory]
    [InlineData(@"D:\repos\solventius-harness", "solventius-harness")]
    [InlineData(@"D:\repos\solventius-harness\", "solventius-harness")]
    [InlineData("/home/me/project/", "project")]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void Workspace_name_is_the_last_folder(string? workspace, string? expected)
    {
        Assert.Equal(expected, SpectreUi.WorkspaceName(workspace));
    }

    [Fact]
    public void A_drive_root_shows_the_full_path()
    {
        var root = Path.GetPathRoot(Path.GetTempPath())!;
        Assert.Equal(root, SpectreUi.WorkspaceName(root));
    }
}
