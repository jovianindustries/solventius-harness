using System.Text.RegularExpressions;

using SolventiusHarness.Core;
using SolventiusHarness.Herdr;
using SolventiusHarness.UI;
using SolventiusHarness.UI.LineEditor;

using Spectre.Console;

namespace SolventiusHarness.Tests;

public sealed class PickerTests : IDisposable
{
    private static readonly IReadOnlyList<(string Label, string Description)> Options =
    [
        ("Fix both items", "replace the line"),
        ("Only the first", ""),
        ("Leave it", "do nothing")
    ];

    private readonly FakeTerminal _terminal = new() { Width = 80 };
    private readonly LineEditor _editor;

    public PickerTests()
    {
        _editor = new LineEditor(_terminal, new InputHistory(), () => new FooterStatus("green", [("Auto", "green")]));
        _editor.Start(readKeys: false);
    }

    public void Dispose()
    {
        _editor.Dispose();
    }

    private static string Plain(string row)
    {
        return Regex.Replace(row, "\e\\[[0-9;?]*[A-Za-z]", "");
    }

    private Task<string?> Choose(bool multi = false)
    {
        return _editor.ChooseAsync("How should I update it?", Options, multi, "blue", TestContext.Current.CancellationToken);
    }

    private void Type(string text)
    {
        foreach (var c in text)
        {
            _editor.HandleKey(Keys.Char(c));
        }
    }

    [Fact]
    public void Box_has_border_question_options_custom_row_and_hint()
    {
        var rows = FooterView.ChoiceRows(new ChoiceModel { Question = "How should I update it?", Options = Options, Selected = 1 }, 60)
            .Select(r => Plain(r.Row)).ToList();

        Assert.StartsWith("╭", rows[0]);
        Assert.EndsWith("╮", rows[0]);
        Assert.Contains("How should I update it?", rows[1]);
        Assert.Contains(rows, r => r.Contains("  1. Fix both items  replace the line"));
        Assert.Contains(rows, r => r.Contains("❯ 2. Only the first"));
        Assert.Contains(rows, r => r.Contains("4. Type something…"));
        Assert.StartsWith("╰", rows[^2]);
        Assert.Contains("esc skip", rows[^1]);
        Assert.All(rows.Take(rows.Count - 1), r => Assert.Equal(60, TextWidth.Of(r)));
    }

    [Fact]
    public void Multi_select_box_shows_check_boxes()
    {
        var model = new ChoiceModel { Question = "Pick", Options = Options, Multi = true, Toggled = [2] };
        var rows = FooterView.ChoiceRows(model, 60).Select(r => Plain(r.Row)).ToList();

        Assert.Contains(rows, r => r.Contains("[ ] 1. Fix both items"));
        Assert.Contains(rows, r => r.Contains("[x] 3. Leave it"));
        Assert.DoesNotContain(rows, r => r.Contains("[ ] 4."));
        Assert.Contains("space toggle", rows[^1]);
    }

    [Fact]
    public void Long_labels_are_cut_to_the_box()
    {
        var model = new ChoiceModel { Question = "q", Options = [(new string('x', 200), new string('d', 200)), ("b", "")] };
        Assert.All(FooterView.ChoiceRows(model, 40).SkipLast(1), r => Assert.Equal(40, TextWidth.Of(Plain(r.Row))));
    }

    [Fact]
    public void Footer_puts_the_box_above_the_input()
    {
        var model = new FooterModel { Status = [("Auto", "green")], Choice = new ChoiceModel { Question = "Pick one", Options = Options } };
        var frame = FooterView.Render(model, 60);
        var rows = frame.Rows.Select(Plain).ToList();

        int box = rows.FindIndex(r => r.StartsWith('╭'));
        int input = rows.FindIndex(r => r.StartsWith(">> "));
        Assert.True(box >= 0 && box < input);
        Assert.Equal(input, frame.CursorRow);
    }

    [Fact]
    public async Task Enter_picks_the_selected_option()
    {
        var answer = Choose();
        _editor.HandleKey(Keys.Down);
        _editor.HandleKey(Keys.Enter);

        Assert.Equal("2", await answer);
        Assert.False(_editor.Choosing);
    }

    [Fact]
    public async Task Up_from_the_top_wraps_to_the_custom_row()
    {
        var answer = Choose();
        _editor.HandleKey(Keys.Up);
        _editor.HandleKey(Keys.Up);
        _editor.HandleKey(Keys.Enter);

        Assert.Equal("3", await answer);
    }

    [Fact]
    public async Task A_digit_picks_at_once()
    {
        var answer = Choose();
        Type("3");

        Assert.Equal("3", await answer);
    }

    [Fact]
    public async Task Escape_skips()
    {
        var answer = Choose();
        _editor.HandleKey(Keys.Escape);

        Assert.Null(await answer);
    }

    [Fact]
    public async Task Multi_select_toggles_with_space_and_digits()
    {
        var answer = Choose(multi: true);
        _editor.HandleKey(Keys.Char(' '));
        Type("3");
        Type("2");
        Type("2");
        _editor.HandleKey(Keys.Enter);

        Assert.Equal("1,3", await answer);
    }

    [Fact]
    public async Task Multi_select_with_nothing_toggled_sends_the_selected_row()
    {
        var answer = Choose(multi: true);
        _editor.HandleKey(Keys.Down);
        _editor.HandleKey(Keys.Enter);

        Assert.Equal("2", await answer);
    }

    [Fact]
    public async Task Type_something_reads_a_free_answer()
    {
        var answer = Choose();
        Type("4");
        Assert.False(_editor.Choosing);
        Type("my own idea");
        _editor.HandleKey(Keys.Enter);

        Assert.Equal("my own idea", await answer);
    }

    [Fact]
    public async Task Escape_in_the_free_answer_skips()
    {
        var answer = Choose();
        _editor.HandleKey(Keys.Up);
        _editor.HandleKey(Keys.Enter);
        _editor.HandleKey(Keys.Escape);

        Assert.True(string.IsNullOrEmpty(await answer));
    }

    [Fact]
    public async Task Cancelling_the_turn_closes_the_picker()
    {
        using var cts = new CancellationTokenSource();
        var answer = _editor.ChooseAsync("q", Options, false, "blue", cts.Token);
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => answer);
        Assert.False(_editor.Choosing);
    }

    [Fact]
    public void The_footer_shows_the_picker_while_open()
    {
        _ = Choose();
        var output = Plain(_terminal.Output.ToString());

        Assert.Contains("How should I update it?", output);
        Assert.Contains("Type something…", output);
    }

    [Theory]
    [InlineData("2", "Only the first")]
    [InlineData("1,3", "Fix both items, Leave it")]
    [InlineData("my idea", "my idea")]
    [InlineData("", "skipped")]
    [InlineData(null, "skipped")]
    [InlineData("9", "9")]
    public void Choice_text_maps_numbers_to_labels(string? answer, string expected)
    {
        Assert.Equal(expected, SpectreUi.ChoiceText(answer, Options));
    }
}

[Collection(nameof(ConsoleCollection))]
public sealed class SpectreUiPickerTests : IDisposable
{
    private readonly StringWriter _output = new();
    private readonly SpectreUi _ui;
    private readonly FakeTerminal _terminal = new() { Width = 100 };

    public SpectreUiPickerTests()
    {
        var console = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Ansi = AnsiSupport.No,
            ColorSystem = ColorSystemSupport.NoColors,
            Out = new AnsiConsoleOutput(_output)
        });
        console.Profile.Width = 100;
        _ui = new SpectreUi(console);
    }

    public void Dispose()
    {
        _ui.Editor?.Dispose();
    }

    [Fact]
    public void Ask_user_question_prints_no_call_line_and_no_result_line()
    {
        _ui.ShowToolCall("ask_user_question", """{"question":"Which?","options":[{"label":"a"},{"label":"b"}]}""");
        _ui.ShowToolResult("ask_user_question", "ok: user chose \"a\"", ResultView.Summary);

        Assert.DoesNotContain("ask_user_question", _output.ToString());
        Assert.DoesNotContain("options", _output.ToString());
    }

    [Fact]
    public async Task Picker_answer_leaves_a_two_line_record()
    {
        _ui.EnableLineEditor(new LineEditorOptions { Mode = () => SessionMode.Manual }, _terminal);
        var ask = _ui.AskChoiceAsync("Which one?", [("Alpha", ""), ("Beta", "")], false, TestContext.Current.CancellationToken);
        _ui.Editor!.HandleKey(Keys.Down);
        _ui.Editor.HandleKey(Keys.Enter);

        Assert.Equal("2", await ask);
        var lines = _output.ToString().Replace("\r\n", "\n").Split('\n').Select(l => l.TrimEnd()).ToList();
        int question = lines.FindIndex(l => l == "? Which one?");
        Assert.True(question >= 0);
        Assert.Equal("  └ Beta", lines[question + 1]);
    }

    [Fact]
    public async Task Without_the_editor_the_flat_prompt_is_used()
    {
        var original = Console.In;
        Console.SetIn(new StringReader("1\n"));
        try
        {
            var answer = await _ui.AskChoiceAsync("Which one?", [("Alpha", ""), ("Beta", "")], false, TestContext.Current.CancellationToken);

            Assert.Equal("1", answer);
            Assert.Contains("1. Alpha", _output.ToString());
        }
        finally
        {
            Console.SetIn(original);
        }
    }
}

public class AskChoiceForwardingTests
{
    private static readonly IReadOnlyList<(string Label, string Description)> Options = [("a", ""), ("b", "")];

    [Fact]
    public async Task Notify_ui_forwards_the_picker()
    {
        var inner = new FakeUi { AskAnswer = "1" };
        IUserInterface ui = new NotifyUi(inner, 60, () => { });

        Assert.Equal("1", await ui.AskChoiceAsync("q", Options, false, TestContext.Current.CancellationToken));
        Assert.Single(inner.ChoiceAsks);
    }

    [Fact]
    public async Task Herdr_ui_forwards_the_picker()
    {
        var inner = new FakeUi { AskAnswer = "2" };
        IUserInterface ui = new HerdrUi(inner, "w1:p2", _ => Task.CompletedTask);

        Assert.Equal("2", await ui.AskChoiceAsync("q", Options, true, TestContext.Current.CancellationToken));
        Assert.Equal(("q", 2, true), Assert.Single(inner.ChoiceAsks));
    }

    [Fact]
    public async Task The_default_falls_back_to_the_flat_prompt()
    {
        var inner = new FakeUi { AskAnswer = "b" };
        IUserInterface ui = inner;
        await ui.AskChoiceAsync("Pick", Options, false, TestContext.Current.CancellationToken);

        Assert.Contains("1. a", Assert.Single(inner.Asks));
    }
}
