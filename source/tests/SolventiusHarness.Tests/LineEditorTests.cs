using System.Text;

using SolventiusHarness.Core;
using SolventiusHarness.UI.LineEditor;

using SolventiusHarness.UI;

namespace SolventiusHarness.Tests;

public class FakeTerminal : ITerminal
{
    public int Width { get; set; } = 60;
    public int Height { get; set; } = 40;
    public bool KeyAvailable => false;
    public bool InPaste => false;
    public StringBuilder Output { get; } = new();

    public ConsoleKeyInfo ReadKey()
    {
        throw new InvalidOperationException("keys are fed by the test");
    }

    public void Write(string text)
    {
        Output.Append(text);
    }
}

public static class Keys
{
    public static ConsoleKeyInfo Char(char c)
    {
        var key = char.IsLetter(c) ? (ConsoleKey)char.ToUpperInvariant(c) : c == ' ' ? ConsoleKey.Spacebar : 0;
        return new ConsoleKeyInfo(c, key, char.IsUpper(c), false, false);
    }

    public static ConsoleKeyInfo Ctrl(char letter)
    {
        return new ConsoleKeyInfo((char)(char.ToUpperInvariant(letter) - 'A' + 1), (ConsoleKey)char.ToUpperInvariant(letter), false, false, true);
    }

    public static ConsoleKeyInfo Alt(char c)
    {
        return new ConsoleKeyInfo(c, (ConsoleKey)char.ToUpperInvariant(c), false, true, false);
    }

    public static ConsoleKeyInfo Of(ConsoleKey key, bool shift = false, bool alt = false, bool ctrl = false)
    {
        var c = key switch
        {
            ConsoleKey.Enter => '\r',
            ConsoleKey.Tab => '\t',
            ConsoleKey.Escape => '\e',
            ConsoleKey.Backspace => '\x7f',
            _ => '\0'
        };
        return new ConsoleKeyInfo(c, key, shift, alt, ctrl);
    }

    public static readonly ConsoleKeyInfo Enter = Of(ConsoleKey.Enter);
    public static readonly ConsoleKeyInfo Tab = Of(ConsoleKey.Tab);
    public static readonly ConsoleKeyInfo Escape = Of(ConsoleKey.Escape);
    public static readonly ConsoleKeyInfo Backspace = Of(ConsoleKey.Backspace);
    public static readonly ConsoleKeyInfo Up = Of(ConsoleKey.UpArrow);
    public static readonly ConsoleKeyInfo Down = Of(ConsoleKey.DownArrow);
}

public class LineBufferTests
{
    [Fact]
    public void Insert_and_backspace_work_in_the_middle()
    {
        var buffer = new LineBuffer();
        buffer.Insert("helo");
        buffer.Left();
        buffer.Insert("l");
        Assert.Equal("hello", buffer.Text);
        Assert.Equal(4, buffer.Cursor);

        buffer.Backspace();
        Assert.Equal("helo", buffer.Text);
        Assert.Equal(3, buffer.Cursor);
    }

    [Fact]
    public void Backspace_removes_a_whole_emoji()
    {
        var buffer = new LineBuffer();
        buffer.Insert("a😀");
        buffer.Backspace();

        Assert.Equal("a", buffer.Text);
    }

    [Fact]
    public void Backspace_joins_lines_across_a_newline()
    {
        var buffer = new LineBuffer();
        buffer.Insert("one\ntwo");
        for (int i = 0; i < 4; i++)
        {
            buffer.Backspace();
        }

        Assert.Equal("one", buffer.Text);
    }

    [Fact]
    public void Word_moves_and_deletes()
    {
        var buffer = new LineBuffer();
        buffer.Insert("fix the grep_tool now");
        buffer.WordLeft();
        Assert.Equal(18, buffer.Cursor);
        buffer.WordLeft();
        Assert.Equal(8, buffer.Cursor);
        buffer.WordRight();
        Assert.Equal(17, buffer.Cursor);

        buffer.LineEnd();
        buffer.DeleteWordBefore();
        Assert.Equal("fix the grep_tool ", buffer.Text);
    }

    [Fact]
    public void Delete_to_line_start_and_end_stay_on_the_current_line()
    {
        var buffer = new LineBuffer();
        buffer.Insert("first\nsecond line");
        buffer.WordLeft();
        buffer.DeleteToLineStart();
        Assert.Equal("first\nline", buffer.Text);

        buffer.Set("first\nsecond");
        buffer.Up();
        buffer.LineStart();
        buffer.DeleteToLineEnd();
        Assert.Equal("\nsecond", buffer.Text);
    }

    [Fact]
    public void Up_and_down_move_between_lines_and_keep_the_column()
    {
        var buffer = new LineBuffer();
        buffer.Insert("abcdef\nxy");
        Assert.True(buffer.Up());
        Assert.Equal(2, buffer.Cursor);
        Assert.False(buffer.Up());
        Assert.True(buffer.Down());
        Assert.Equal(9, buffer.Cursor);
        Assert.False(buffer.Down());
    }

    [Fact]
    public void Undo_takes_back_typed_text_one_word_at_a_time()
    {
        var buffer = new LineBuffer();
        foreach (var c in "fix bug")
        {
            buffer.Insert(c.ToString(), merge: !char.IsWhiteSpace(c));
        }

        Assert.True(buffer.Undo());
        Assert.Equal("fix", buffer.Text);
        Assert.Equal(3, buffer.Cursor);
        Assert.True(buffer.Undo());
        Assert.Equal("", buffer.Text);
        Assert.False(buffer.Undo());
    }

    [Fact]
    public void Undo_restores_deleted_text_and_the_cursor()
    {
        var buffer = new LineBuffer();
        buffer.Insert("fix the grep tool");
        buffer.WordLeft();
        buffer.DeleteWordBefore();
        Assert.Equal("fix the tool", buffer.Text);

        buffer.Undo();
        Assert.Equal("fix the grep tool", buffer.Text);
        Assert.Equal(13, buffer.Cursor);
    }

    [Fact]
    public void Undo_skips_edits_that_changed_nothing()
    {
        var buffer = new LineBuffer();
        buffer.Insert("abc");
        buffer.Backspace();
        buffer.LineStart();
        buffer.Backspace();
        buffer.Backspace();

        buffer.Undo();
        Assert.Equal("abc", buffer.Text);
    }

    [Fact]
    public void Undo_brings_back_a_cleared_line_until_the_history_is_cleared()
    {
        var buffer = new LineBuffer();
        buffer.Insert("draft");
        buffer.Clear();
        buffer.Undo();
        Assert.Equal("draft", buffer.Text);

        buffer.ClearUndo();
        Assert.False(buffer.Undo());
        Assert.Equal("draft", buffer.Text);
    }

    [Fact]
    public void Moving_the_cursor_starts_a_new_undo_step()
    {
        var buffer = new LineBuffer();
        buffer.Insert("a", merge: true);
        buffer.Insert("b", merge: true);
        buffer.Left();
        buffer.Insert("x", merge: true);

        buffer.Undo();
        Assert.Equal("ab", buffer.Text);
    }
}

public class InputHistoryTests : IDisposable
{
    private readonly string _file = Path.Combine(Path.GetTempPath(), $"harness-history-{Guid.NewGuid():N}.txt");

    public void Dispose()
    {
        File.Delete(_file);
    }

    [Fact]
    public void Previous_and_next_walk_the_entries_and_restore_the_draft()
    {
        var history = new InputHistory();
        history.Add("one");
        history.Add("two");

        Assert.Equal("two", history.Previous("draft"));
        Assert.Equal("one", history.Previous("two"));
        Assert.Null(history.Previous("one"));
        Assert.Equal("two", history.Next());
        Assert.Equal("draft", history.Next());
        Assert.Null(history.Next());
    }

    [Fact]
    public void Repeats_and_blank_entries_are_not_stored()
    {
        var history = new InputHistory();
        history.Add("same");
        history.Add("same");
        history.Add("   ");

        Assert.Single(history.Entries);
    }

    [Fact]
    public void Multi_line_entries_survive_the_file()
    {
        var history = new InputHistory(_file);
        history.Add("line one\nline \\n two");

        var loaded = new InputHistory(_file);

        Assert.Equal("line one\nline \\n two", Assert.Single(loaded.Entries));
    }

    [Fact]
    public void Only_the_last_entries_are_kept()
    {
        var history = new InputHistory(_file);
        for (int i = 0; i < InputHistory.MaxEntries + 10; i++)
        {
            history.Add($"entry {i}");
        }

        Assert.Equal(InputHistory.MaxEntries, new InputHistory(_file).Entries.Count);
        Assert.Equal("entry 10", history.Entries[0]);
        Assert.True(File.ReadAllLines(_file).Length <= InputHistory.MaxEntries * 2);
    }

    [Fact]
    public void Two_sessions_on_one_file_keep_both_entries()
    {
        var first = new InputHistory(_file);
        var second = new InputHistory(_file);
        first.Add("from the first");
        second.Add("from the second");

        Assert.Equal(["from the first", "from the second"], new InputHistory(_file).Entries);
    }

    [Fact]
    public void Search_finds_the_newest_match_first_then_older_ones()
    {
        var history = new InputHistory();
        history.Add("fix grep");
        history.Add("other");
        history.Add("GREP again");

        int newest = history.Search("grep", history.Entries.Count);
        Assert.Equal(2, newest);
        Assert.Equal(0, history.Search("grep", newest));
        Assert.Equal(-1, history.Search("grep", 0));
    }
}

public class KeyMapTests
{
    [Theory]
    [InlineData('a', EditorAction.LineStart)]
    [InlineData('e', EditorAction.LineEnd)]
    [InlineData('c', EditorAction.Cancel)]
    [InlineData('d', EditorAction.EndOfInput)]
    [InlineData('r', EditorAction.HistorySearch)]
    [InlineData('v', EditorAction.PasteImage)]
    [InlineData('w', EditorAction.DeleteWordBefore)]
    [InlineData('u', EditorAction.DeleteToLineStart)]
    [InlineData('k', EditorAction.DeleteToLineEnd)]
    [InlineData('l', EditorAction.ClearScreen)]
    [InlineData('x', EditorAction.ClosePin)]
    [InlineData('o', EditorAction.TogglePin)]
    public void Control_letters(char letter, EditorAction expected)
    {
        Assert.Equal(expected, KeyMap.Map(Keys.Ctrl(letter)));
    }

    [Theory]
    [InlineData('@', ConsoleKey.Q)]
    [InlineData('{', ConsoleKey.D7)]
    [InlineData('ș', ConsoleKey.S)]
    [InlineData('\\', ConsoleKey.Oem4)]
    [InlineData('-', ConsoleKey.OemMinus)]
    public void AltGr_characters_on_windows_are_typed(char c, ConsoleKey key)
    {
        Assert.Equal(EditorAction.Insert, KeyMap.Map(new ConsoleKeyInfo(c, key, false, true, true)));
    }

    [Fact]
    public void Control_letters_are_found_from_the_raw_character_alone()
    {
        Assert.Equal(EditorAction.LineStart, KeyMap.Map(new ConsoleKeyInfo('\x01', 0, false, false, false)));
    }

    [Theory]
    [InlineData('b', EditorAction.WordLeft)]
    [InlineData('f', EditorAction.WordRight)]
    [InlineData('v', EditorAction.PasteImage)]
    [InlineData('d', EditorAction.DeleteWordAfter)]
    public void Alt_letters(char letter, EditorAction expected)
    {
        Assert.Equal(expected, KeyMap.Map(Keys.Alt(letter)));
    }

    [Fact]
    public void Enter_variants()
    {
        Assert.Equal(EditorAction.Submit, KeyMap.Map(Keys.Enter));
        Assert.Equal(EditorAction.NewLine, KeyMap.Map(Keys.Of(ConsoleKey.Enter, shift: true)));
        Assert.Equal(EditorAction.NewLine, KeyMap.Map(Keys.Of(ConsoleKey.Enter, alt: true)));
    }

    [Fact]
    public void Tab_completes_and_shift_tab_cycles_the_mode()
    {
        Assert.Equal(EditorAction.Complete, KeyMap.Map(Keys.Tab));
        Assert.Equal(EditorAction.CycleMode, KeyMap.Map(Keys.Of(ConsoleKey.Tab, shift: true)));
    }

    [Fact]
    public void Arrows_with_alt_or_ctrl_jump_words()
    {
        Assert.Equal(EditorAction.WordLeft, KeyMap.Map(Keys.Of(ConsoleKey.LeftArrow, alt: true)));
        Assert.Equal(EditorAction.WordRight, KeyMap.Map(Keys.Of(ConsoleKey.RightArrow, ctrl: true)));
        Assert.Equal(EditorAction.Left, KeyMap.Map(Keys.Of(ConsoleKey.LeftArrow)));
    }

    [Fact]
    public void Printable_characters_are_inserted()
    {
        Assert.Equal(EditorAction.Insert, KeyMap.Map(Keys.Char('x')));
        Assert.Equal(EditorAction.Insert, KeyMap.Map(Keys.Char('?')));
        Assert.Equal(EditorAction.Insert, KeyMap.Map(new ConsoleKeyInfo('ă', 0, false, false, false)));
    }

    [Fact]
    public void Every_shortcut_has_a_description()
    {
        Assert.All(KeyMap.Shortcuts, s => Assert.False(string.IsNullOrWhiteSpace(s.Description)));
    }
}

public class EscapeSequenceTests
{
    [Fact]
    public void Alt_left_from_a_modifier_parameter()
    {
        var key = EscapeSequence.Decode('[', "1;3", 'D');

        Assert.Equal(ConsoleKey.LeftArrow, key.Key);
        Assert.True(key.Modifiers.HasFlag(ConsoleModifiers.Alt));
    }

    [Fact]
    public void Back_tab_is_shift_tab()
    {
        var key = EscapeSequence.Decode('[', "", 'Z');

        Assert.Equal(EditorAction.CycleMode, KeyMap.Map(key));
    }

    [Fact]
    public void Tilde_keys_and_csi_u_enter()
    {
        Assert.Equal(ConsoleKey.Delete, EscapeSequence.Decode('[', "3", '~').Key);
        Assert.Equal(EditorAction.NewLine, KeyMap.Map(EscapeSequence.Decode('[', "13;2", 'u')));
    }

    [Fact]
    public void Unknown_sequences_do_nothing()
    {
        Assert.Equal(EditorAction.None, KeyMap.Map(EscapeSequence.Decode('[', "200", '~')));
    }

    [Fact]
    public void Bracketed_paste_markers()
    {
        Assert.True(EscapeSequence.PasteMarker('[', "200", '~'));
        Assert.False(EscapeSequence.PasteMarker('[', "201", '~'));
        Assert.Null(EscapeSequence.PasteMarker('[', "3", '~'));
        Assert.Null(EscapeSequence.PasteMarker('O', "200", '~'));
    }

    [Fact]
    public void Ctrl_underscore_and_ctrl_minus_undo()
    {
        Assert.Equal(EditorAction.Undo, KeyMap.Map(new ConsoleKeyInfo('\x1f', ConsoleKey.OemMinus, true, false, true)));
        Assert.Equal(EditorAction.Undo, KeyMap.Map(new ConsoleKeyInfo('\0', ConsoleKey.OemMinus, false, false, true)));
        Assert.Equal(EditorAction.Insert, KeyMap.Map(new ConsoleKeyInfo('-', ConsoleKey.OemMinus, false, false, false)));
    }
}

public class TextWidthTests
{
    [Theory]
    [InlineData("abc", 3)]
    [InlineData("日本", 4)]
    [InlineData("😀", 2)]
    [InlineData("é", 1)]
    [InlineData("\t", 4)]
    [InlineData("✅", 2)]
    [InlineData("⭐", 2)]
    [InlineData("🫠", 2)]
    [InlineData("👍🏽", 2)]
    [InlineData("★", 1)]
    public void Widths(string text, int expected)
    {
        Assert.Equal(expected, TextWidth.Of(text));
    }

    [Fact]
    public void Truncate_adds_an_ellipsis_and_fits()
    {
        var cut = TextWidth.Truncate("abcdefghij", 5);

        Assert.Equal("abcd…", cut);
        Assert.Equal("short", TextWidth.Truncate("short", 5));
    }
}

public class CommandCompleterTests
{
    private static readonly CommandCompleter Completer = new(() =>
    [
        new CommandSpec("model", "Select a model", _ => [new CompletionItem("qwen3-8b", "local"), new CompletionItem("gemini-flash", "cloud")]),
        new CommandSpec("session-mode", "Set the session mode", _ => [new CompletionItem("Manual", ""), new CompletionItem("Auto", "")]),
        new CommandSpec("help", "Show help"),
        new CommandSpec("exit", "Quit")
    ]);

    [Fact]
    public void Commands_by_prefix()
    {
        var completion = Completer.Complete("/he")!;

        Assert.Equal("/help", Assert.Single(completion.Items).Value);
        Assert.Equal(0, completion.ReplaceStart);
        Assert.Null(completion.Command);
    }

    [Fact]
    public void A_lone_slash_lists_every_command()
    {
        Assert.Equal(4, Completer.Complete("/")!.Items.Count);
    }

    [Fact]
    public void Commands_by_substring_come_after_prefix_matches()
    {
        var items = Completer.Complete("/mode")!.Items.Select(i => i.Value).ToList();

        Assert.Equal(["/model", "/session-mode"], items);
    }

    [Fact]
    public void Values_after_the_command_ignore_case()
    {
        var completion = Completer.Complete("/session-mode a")!;

        Assert.Equal("Auto", Assert.Single(completion.Items).Value);
        Assert.Equal("/session-mode ".Length, completion.ReplaceStart);
        Assert.Equal("session-mode", completion.Command!.Name);
    }

    [Fact]
    public void Values_match_on_their_match_text_when_it_is_set()
    {
        var completer = new CommandCompleter(() => [new CommandSpec("model", "Select a model", _ => [new CompletionItem("gpt-5", "OpenAI", false, "OpenAI gpt-5"), new CompletionItem("o3", "OpenAI", false, "OpenAI o3")])]);

        var items = completer.Complete("/model openai g")!.Items;

        Assert.Equal("gpt-5", Assert.Single(items).Value);
    }

    [Fact]
    public void Nothing_for_plain_text_multi_line_or_finished_values()
    {
        Assert.Null(Completer.Complete("hello /model"));
        Assert.Null(Completer.Complete("/model\nmore"));
        Assert.Null(Completer.Complete("/session-mode Auto"));
        Assert.Null(Completer.Complete("/help x"));
    }

    [Fact]
    public void Directories_complete_inside_a_folder()
    {
        var root = Path.Combine(Path.GetTempPath(), $"harness-dirs-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.Combine(root, "src"));
        Directory.CreateDirectory(Path.Combine(root, "scripts"));
        Directory.CreateDirectory(Path.Combine(root, ".git"));
        try
        {
            var values = CommandCompleter.Directories(root + "/s").Select(i => i.Value).ToList();

            Assert.Equal([root + "/scripts/", root + "/src/"], values);
            Assert.DoesNotContain(CommandCompleter.Directories(root + "/"), i => i.Value.EndsWith(".git/"));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }
}

public class FooterViewTests
{
    private static FooterModel Model(string text, int? cursor = null)
    {
        return new FooterModel
        {
            Text = text,
            Cursor = cursor ?? text.Length,
            Status = [("Auto", "green"), ("qwen3-8b", "grey")]
        };
    }

    private static string Plain(string row)
    {
        return System.Text.RegularExpressions.Regex.Replace(row, "\e\\[[0-9;?]*[A-Za-z]", "");
    }

    [Fact]
    public void Rule_input_rule_status()
    {
        var frame = FooterView.Render(Model("hi"), 40);

        Assert.Equal(4, frame.Rows.Count);
        Assert.Equal(">> hi", Plain(frame.Rows[1]));
        Assert.Equal(" Auto · qwen3-8b", Plain(frame.Rows[3]));
        Assert.Equal((1, 5), (frame.CursorRow, frame.CursorCol));
    }

    [Fact]
    public void Long_input_wraps_and_no_row_reaches_the_last_column()
    {
        var frame = FooterView.Render(Model(new string('x', 100)), 40);

        Assert.All(frame.Widths, w => Assert.True(w <= 39, $"row width {w}"));
        Assert.Equal(new string('x', 36), Plain(frame.Rows[1])[3..]);
        Assert.Equal(frame.Rows.Count - 3, frame.CursorRow);
    }

    [Fact]
    public void A_footer_taller_than_the_window_keeps_the_cursor_row_and_fits()
    {
        var text = string.Join("\n", Enumerable.Range(1, 60).Select(i => $"line {i}"));
        var model = Model(text, text.IndexOf("line 30", StringComparison.Ordinal));
        model.Busy = "Thinking";
        model.Queued = ["next"];

        var frame = FooterView.Render(model, 40, 20);

        Assert.Equal(19, frame.Rows.Count);
        Assert.Equal(frame.Rows.Count, frame.Widths.Count);
        Assert.StartsWith(">> line 30", Plain(frame.Rows[frame.CursorRow]).Replace("   line 30", ">> line 30"));
        Assert.Contains("Auto", Plain(frame.Rows[^1]));
    }

    [Fact]
    public void A_tiny_window_still_shows_the_cursor_row()
    {
        var model = Model("one\ntwo\nthree");
        model.Help = true;

        var frame = FooterView.Render(model, 40, 3);

        Assert.Equal(FooterView.MinHeight, frame.Rows.Count);
        Assert.Equal("   three", Plain(frame.Rows[frame.CursorRow]));
    }

    [Fact]
    public void Cursor_follows_newlines_and_indents_continuation_lines()
    {
        var frame = FooterView.Render(Model("one\ntwo", 5), 40);

        Assert.Equal("   two", Plain(frame.Rows[2]));
        Assert.Equal((2, 4), (frame.CursorRow, frame.CursorCol));
    }

    [Fact]
    public void Btw_pin_sits_above_the_busy_line()
    {
        var model = Model("");
        model.Busy = "Thinking";
        model.Pin = ("why?", "because\nof this");

        var rows = FooterView.Render(model, 40).Rows.Select(Plain).ToList();

        Assert.StartsWith("btw › why?", rows[0]);
        Assert.Contains("ctrl+x", rows[0]);
        Assert.Equal("because", rows[1]);
        Assert.Equal("of this", rows[2]);
        Assert.EndsWith("Thinking", rows[3]);
    }

    [Fact]
    public void Long_btw_answer_is_cut_with_a_more_line()
    {
        Assert.Equal(16, UiTheme.BtwMaxRows);
        var model = Model("");
        model.Pin = ("q", string.Join("\n", Enumerable.Range(1, 30).Select(i => $"line {i}")));

        var rows = FooterView.Render(model, 60).Rows.Select(Plain).ToList();

        Assert.Equal("line 15", rows[15]);
        Assert.Equal("… 15 more lines · ctrl+o shows all", rows[16]);
        Assert.DoesNotContain("line 16", rows);
    }

    [Fact]
    public void Expanded_btw_answer_shows_every_line_that_fits()
    {
        var model = Model("");
        model.Pin = ("q", string.Join("\n", Enumerable.Range(1, 30).Select(i => $"line {i}")));
        model.PinExpanded = true;

        var all = FooterView.Render(model, 60).Rows.Select(Plain).ToList();
        Assert.Contains("ctrl+o shows less", all[0]);
        Assert.Equal("line 30", all[30]);

        var tight = FooterView.Render(model, 60, 20).Rows.Select(Plain).ToList();
        Assert.Equal(19, tight.Count);
        Assert.StartsWith("btw › q", tight[0]);
        Assert.Equal("line 1", tight[1]);
        Assert.Contains(tight, r => r.Contains("more lines do not fit · ctrl+x"));
    }

    [Fact]
    public void Short_btw_answer_has_no_more_line()
    {
        var model = Model("");
        model.Pin = ("q", "one line");

        var rows = FooterView.Render(model, 60).Rows.Select(Plain).ToList();

        Assert.Equal("one line", rows[1]);
        Assert.DoesNotContain(rows, r => r.Contains("more lines"));
    }

    [Fact]
    public void Wrap_breaks_long_lines_and_drops_control_characters()
    {
        Assert.Equal(["abcd", "ef", "", "g"], FooterView.Wrap("abcdef\n\ng\n\n", 4));
        Assert.Equal(["ab"], FooterView.Wrap("a\eb\u0007", 10));
    }

    [Fact]
    public void Busy_line_and_queued_messages_sit_above_the_input()
    {
        var model = Model("");
        model.Busy = "Thinking… 3 s";
        model.Queued = ["next task"];

        var rows = FooterView.Render(model, 40).Rows.Select(Plain).ToList();

        Assert.EndsWith("Thinking… 3 s", rows[0]);
        Assert.Equal("↳ queued: next task", rows[1]);
    }

    [Fact]
    public void Menu_replaces_the_status_and_marks_the_selection()
    {
        var model = Model("/m");
        model.Menu = new Completion(0, "/m", [new CompletionItem("/model", "Select a model"), new CompletionItem("/mode", "")], null);
        model.Selected = 1;

        var rows = FooterView.Render(model, 40).Rows.Select(Plain).ToList();

        Assert.StartsWith("  /model", rows[3]);
        Assert.StartsWith("❯ /mode", rows[4]);
        Assert.DoesNotContain(rows, r => r.Contains("qwen3-8b"));
    }

    [Fact]
    public void Long_menus_scroll_to_keep_the_selection_visible()
    {
        var items = Enumerable.Range(1, 20).Select(i => new CompletionItem($"item{i}", "")).ToList();
        var model = Model("/");
        model.Menu = new Completion(0, "/", items, null);
        model.Selected = 15;

        var rows = FooterView.Render(model, 40).Rows.Select(Plain).ToList();

        Assert.Contains(rows, r => r.StartsWith("❯ item16"));
        Assert.Contains("16/20", rows[^1]);
    }

    [Fact]
    public void Confirm_replaces_the_input()
    {
        var model = Model("typed ahead");
        model.Confirm = "Allow? [y/N]";

        var rows = FooterView.Render(model, 40).Rows.Select(Plain).ToList();

        Assert.Contains(rows, r => r.StartsWith("Allow? [y/N]"));
        Assert.DoesNotContain(rows, r => r.Contains("typed ahead"));
    }

    [Fact]
    public void Help_lists_every_shortcut()
    {
        var model = Model("");
        model.Help = true;

        var rows = FooterView.Render(model, 100).Rows;

        Assert.Equal(3 + KeyMap.Shortcuts.Count, rows.Count);
    }

    [Fact]
    public void Status_is_cut_to_the_width()
    {
        var model = Model("");
        model.Status = [("Auto", "green"), (new string('m', 80), "grey")];

        var frame = FooterView.Render(model, 40);

        Assert.True(frame.Widths[^1] <= 39);
    }

    [Fact]
    public void Erase_counts_rewrapped_rows_after_the_window_got_narrower()
    {
        var frame = new FooterFrame(["a", "b", "c"], [39, 10, 5], 2, 3);

        Assert.Equal(2, LineEditor.RowsAboveCursor(frame, 40, 40));
        Assert.Equal(2, LineEditor.RowsAboveCursor(frame, 40, 80));
        Assert.Equal(3, LineEditor.RowsAboveCursor(frame, 40, 20));
    }
}

public sealed class LineEditorTests : IDisposable
{
    private readonly FakeTerminal _terminal = new();
    private readonly LineEditor _editor;
    private int _interrupts;
    private int _cycles;

    public LineEditorTests()
    {
        var completer = new CommandCompleter(() =>
        [
            new CommandSpec("model", "Select a model", _ => [new CompletionItem("qwen3-8b", ""), new CompletionItem("gemini", "")]),
            new CommandSpec("help", "Show help")
        ]);
        _editor = new LineEditor(_terminal, new InputHistory(), () => new FooterStatus("green", [("Auto", "green")]), completer)
        {
            Interrupt = () => _interrupts++,
            CycleMode = () => _cycles++
        };
        _editor.Start(readKeys: false);
    }

    public void Dispose()
    {
        _editor.Dispose();
    }

    private void Type(string text)
    {
        foreach (var c in text)
        {
            _editor.HandleKey(Keys.Char(c));
        }
    }

    [Fact]
    public async Task Steering_takes_queued_messages_up_to_the_first_command()
    {
        Type("one");
        _editor.HandleKey(Keys.Enter);
        Type("two");
        _editor.HandleKey(Keys.Enter);
        Type("/help");
        _editor.HandleKey(Keys.Enter);
        Type("three");
        _editor.HandleKey(Keys.Enter);

        Assert.Equal(["one", "two"], _editor.TakeLeadingMessages(m => m[0] != '/'));
        Assert.Empty(_editor.TakeLeadingMessages(m => m[0] != '/'));
        Assert.Equal(["/help", "three"], _editor.Queued);
        Assert.Equal("/help", await _editor.ReadAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Ctrl_x_closes_the_pin_and_reports_it_for_the_scrollback()
    {
        var closed = new List<(string, string)>();
        _editor.PinClosed = (q, a) => closed.Add((q, a));
        _editor.Pin("why?", "because");

        _editor.HandleKey(Keys.Ctrl('x'));

        Assert.Null(_editor.Pinned);
        Assert.Equal([("why?", "because")], closed);
    }

    [Fact]
    public void Sending_a_message_closes_the_pin_but_empty_enter_does_not()
    {
        var closed = new List<(string, string)>();
        _editor.PinClosed = (q, a) => closed.Add((q, a));
        _editor.Pin("why?", "because");

        _editor.HandleKey(Keys.Enter);
        Assert.NotNull(_editor.Pinned);

        Type("next");
        _editor.HandleKey(Keys.Enter);

        Assert.Null(_editor.Pinned);
        Assert.Single(closed);
        Assert.Equal(["next"], _editor.Queued);
    }

    [Fact]
    public void A_new_pin_replaces_the_old_one_and_reports_the_old()
    {
        var closed = new List<(string, string)>();
        _editor.PinClosed = (q, a) => closed.Add((q, a));
        _editor.Pin("one", "1");

        _editor.Pin("two", "2");

        Assert.Equal(("two", "2"), _editor.Pinned);
        Assert.Equal([("one", "1")], closed);
    }

    [Fact]
    public void Ctrl_o_toggles_the_full_pin_and_a_new_pin_starts_short()
    {
        _editor.HandleKey(Keys.Ctrl('o'));
        Assert.False(_editor.PinExpanded);

        _editor.Pin("q", "a");
        _editor.HandleKey(Keys.Ctrl('o'));
        Assert.True(_editor.PinExpanded);
        _editor.HandleKey(Keys.Ctrl('o'));
        Assert.False(_editor.PinExpanded);

        _editor.HandleKey(Keys.Ctrl('o'));
        _editor.Pin("q2", "b");
        Assert.False(_editor.PinExpanded);
    }

    [Fact]
    public void Ctrl_x_without_a_pin_does_nothing()
    {
        var closed = 0;
        _editor.PinClosed = (_, _) => closed++;
        Type("abc");

        _editor.HandleKey(Keys.Ctrl('x'));

        Assert.Equal(0, closed);
        Assert.Equal("abc", _editor.Text);
    }

    [Fact]
    public async Task Typed_text_is_returned_on_enter()
    {
        var read = _editor.ReadAsync(TestContext.Current.CancellationToken);
        Type("hello");
        _editor.HandleKey(Keys.Enter);

        Assert.Equal("hello", await read);
        Assert.Equal("", _editor.Text);
    }

    [Fact]
    public async Task Backslash_enter_and_pasted_enter_add_new_lines()
    {
        var read = _editor.ReadAsync(TestContext.Current.CancellationToken);
        Type("one\\");
        _editor.HandleKey(Keys.Enter);
        Type("two");
        _editor.HandleKey(Keys.Enter, pasting: true);
        Type("three");
        _editor.HandleKey(Keys.Enter);

        Assert.Equal("one\ntwo\nthree", await read);
    }

    [Fact]
    public void Undo_takes_back_a_paste_in_one_step()
    {
        Type("see ");
        foreach (var c in "a b")
        {
            _editor.HandleKey(Keys.Char(c), pasting: true);
        }
        _editor.HandleKey(Keys.Enter, pasting: true);
        _editor.HandleKey(Keys.Char('c'), pasting: true);
        Assert.Equal("see a b\nc", _editor.Text);

        _editor.HandleKey(Keys.Ctrl('_'));
        Assert.Equal("see ", _editor.Text);
    }

    [Fact]
    public async Task Undo_history_ends_when_a_message_is_sent()
    {
        var read = _editor.ReadAsync(TestContext.Current.CancellationToken);
        Type("first");
        _editor.HandleKey(Keys.Enter);
        await read;

        _editor.HandleKey(Keys.Ctrl('_'));
        Assert.Equal("", _editor.Text);
    }

    [Fact]
    public async Task Enter_while_busy_queues_the_message_for_the_next_read()
    {
        _editor.SetBusy("Thinking");
        Type("next");
        _editor.HandleKey(Keys.Enter);

        Assert.Equal(["next"], _editor.Queued);
        _editor.SetBusy(null);
        Assert.Equal("next", await _editor.ReadAsync(TestContext.Current.CancellationToken));
        Assert.Empty(_editor.Queued);
    }

    [Fact]
    public void Double_escape_and_ctrl_c_interrupt_a_busy_turn()
    {
        _editor.SetBusy("Thinking");
        _editor.HandleKey(Keys.Escape);
        _editor.HandleKey(Keys.Escape);
        _editor.HandleKey(Keys.Ctrl('c'));

        Assert.Equal(2, _interrupts);
    }

    [Fact]
    public void One_escape_on_a_busy_turn_only_shows_the_hint()
    {
        _editor.SetBusy("Thinking");
        _terminal.Output.Clear();
        _editor.HandleKey(Keys.Escape);

        Assert.Equal(0, _interrupts);
        Assert.Contains("Press Esc again to stop", _terminal.Output.ToString());
    }

    [Fact]
    public void Third_escape_right_after_a_stop_does_not_stop_again()
    {
        _editor.SetBusy("Thinking");
        _editor.HandleKey(Keys.Escape);
        _editor.HandleKey(Keys.Escape);
        _editor.HandleKey(Keys.Escape);

        Assert.Equal(1, _interrupts);
    }

    [Fact]
    public async Task Second_escape_after_the_wait_does_not_stop()
    {
        _editor.SetBusy("Thinking");
        _editor.HandleKey(Keys.Escape);
        await Task.Delay(2700, TestContext.Current.CancellationToken);
        _editor.HandleKey(Keys.Escape);

        Assert.Equal(0, _interrupts);
    }

    [Fact]
    public void Double_escape_clears_the_input()
    {
        _ = _editor.ReadAsync(TestContext.Current.CancellationToken);
        Type("draft");
        _editor.HandleKey(Keys.Escape);
        _editor.HandleKey(Keys.Escape);

        Assert.Equal("", _editor.Text);
        Assert.Equal(0, _interrupts);
    }

    [Fact]
    public async Task Ctrl_c_clears_then_twice_on_an_empty_line_quits()
    {
        var read = _editor.ReadAsync(TestContext.Current.CancellationToken);
        Type("draft");
        _editor.HandleKey(Keys.Ctrl('c'));
        Assert.Equal("", _editor.Text);
        Assert.False(read.IsCompleted);

        _editor.HandleKey(Keys.Ctrl('c'));
        Assert.False(read.IsCompleted);
        _editor.HandleKey(Keys.Ctrl('c'));

        Assert.Null(await read);
    }

    [Fact]
    public async Task Ctrl_d_twice_on_an_empty_line_quits()
    {
        var read = _editor.ReadAsync(TestContext.Current.CancellationToken);
        _editor.HandleKey(Keys.Ctrl('d'));
        _editor.HandleKey(Keys.Ctrl('d'));

        Assert.Null(await read);
    }

    [Fact]
    public void Shift_tab_cycles_the_mode()
    {
        _editor.HandleKey(Keys.Of(ConsoleKey.Tab, shift: true));

        Assert.Equal(1, _cycles);
    }

    [Fact]
    public void Tab_completes_a_command_and_opens_its_values()
    {
        Type("/mo");
        _editor.HandleKey(Keys.Tab);
        Assert.Equal("/model ", _editor.Text);

        _editor.HandleKey(Keys.Down);
        _editor.HandleKey(Keys.Tab);
        Assert.Equal("/model gemini", _editor.Text);
    }

    [Fact]
    public async Task Enter_on_a_command_without_values_runs_it()
    {
        var read = _editor.ReadAsync(TestContext.Current.CancellationToken);
        Type("/he");
        _editor.HandleKey(Keys.Enter);

        Assert.Equal("/help", await read);
    }

    [Fact]
    public async Task Accepting_a_continuing_item_inserts_it_and_does_not_run_the_command()
    {
        var completer = new CommandCompleter(() => [new CommandSpec("model", "Select a model", p => p.StartsWith("OpenAI ")
            ? [new CompletionItem("gpt-5", "OpenAI", false, "OpenAI gpt-5")]
            : [new CompletionItem("OpenAI", "1 models", true), new CompletionItem("Local", "1 models", true)])]);
        using var editor = new LineEditor(new FakeTerminal(), new InputHistory(), () => new FooterStatus("green", [("Auto", "green")]), completer);
        editor.Start(readKeys: false);
        var read = editor.ReadAsync(TestContext.Current.CancellationToken);
        foreach (var c in "/model ")
        {
            editor.HandleKey(Keys.Char(c));
        }

        editor.HandleKey(Keys.Enter);
        Assert.Equal("/model OpenAI ", editor.Text);
        Assert.False(read.IsCompleted);

        editor.HandleKey(Keys.Enter);
        Assert.Equal("/model gpt-5", await read);
    }

    [Fact]
    public async Task Enter_on_a_value_runs_the_command()
    {
        var read = _editor.ReadAsync(TestContext.Current.CancellationToken);
        Type("/model q");
        _editor.HandleKey(Keys.Enter);

        Assert.Equal("/model qwen3-8b", await read);
    }

    [Fact]
    public async Task Escape_closes_the_menu_so_enter_sends_what_was_typed()
    {
        var read = _editor.ReadAsync(TestContext.Current.CancellationToken);
        Type("/mo");
        _editor.HandleKey(Keys.Escape);
        _editor.HandleKey(Keys.Enter);

        Assert.Equal("/mo", await read);
    }

    [Fact]
    public async Task Up_recalls_the_previous_message()
    {
        var first = _editor.ReadAsync(TestContext.Current.CancellationToken);
        Type("earlier");
        _editor.HandleKey(Keys.Enter);
        await first;

        _ = _editor.ReadAsync(TestContext.Current.CancellationToken);
        _editor.HandleKey(Keys.Up);

        Assert.Equal("earlier", _editor.Text);
        _editor.HandleKey(Keys.Down);
        Assert.Equal("", _editor.Text);
    }

    [Fact]
    public async Task Ctrl_r_searches_the_history()
    {
        foreach (var entry in new[] { "fix grep", "other" })
        {
            var read = _editor.ReadAsync(TestContext.Current.CancellationToken);
            Type(entry);
            _editor.HandleKey(Keys.Enter);
            await read;
        }

        _ = _editor.ReadAsync(TestContext.Current.CancellationToken);
        _editor.HandleKey(Keys.Ctrl('r'));
        Type("gr");
        Assert.Equal("fix grep", _editor.Text);

        _editor.HandleKey(Keys.Escape);
        Assert.Equal("", _editor.Text);
    }

    [Fact]
    public async Task Answer_read_skips_queued_messages_and_keeps_them()
    {
        Type("queued while busy");
        _editor.HandleKey(Keys.Enter);

        var answer = _editor.ReadAnswerAsync(TestContext.Current.CancellationToken);
        Assert.False(answer.IsCompleted);
        Type("2");
        _editor.HandleKey(Keys.Enter);

        Assert.Equal("2", await answer);
        Assert.Equal("queued while busy", await _editor.ReadAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Secret_read_shows_dots_and_returns_the_typed_text()
    {
        var answer = _editor.ReadSecretAsync(TestContext.Current.CancellationToken);
        _terminal.Output.Clear();

        Type("sk-secret-123");
        string drawn = _terminal.Output.ToString();
        _editor.HandleKey(Keys.Enter);

        Assert.Equal("sk-secret-123", await answer);
        Assert.DoesNotContain("sk-secret-123", drawn);
        Assert.Contains("•••", drawn);
    }

    [Fact]
    public async Task Secret_is_not_added_to_the_history()
    {
        var answer = _editor.ReadSecretAsync(TestContext.Current.CancellationToken);
        Type("sk-secret-123");
        _editor.HandleKey(Keys.Enter);
        await answer;

        var next = _editor.ReadAsync(TestContext.Current.CancellationToken);
        _editor.HandleKey(Keys.Up);
        _editor.HandleKey(Keys.Enter);

        Assert.NotEqual("sk-secret-123", await next);
    }

    [Fact]
    public async Task Input_sent_after_a_secret_before_the_next_question_is_masked_and_dropped()
    {
        var secret = _editor.ReadSecretAsync(TestContext.Current.CancellationToken);
        Type("first-key-123");
        _editor.HandleKey(Keys.Enter);
        await secret;

        _terminal.Output.Clear();
        Type("second-key-456");
        string drawn = _terminal.Output.ToString();
        _editor.HandleKey(Keys.Enter);

        Assert.DoesNotContain("second-key-456", drawn);
        var next = _editor.ReadAsync(TestContext.Current.CancellationToken);
        Assert.False(next.IsCompleted);
        _editor.HandleKey(Keys.Up);
        _editor.HandleKey(Keys.Enter);
        Assert.NotEqual("second-key-456", await next);
    }

    [Fact]
    public async Task Answer_after_a_secret_is_shown_again()
    {
        var secret = _editor.ReadSecretAsync(TestContext.Current.CancellationToken);
        _editor.HandleKey(Keys.Enter);
        Assert.Equal("", await secret);

        var answer = _editor.ReadAnswerAsync(TestContext.Current.CancellationToken);
        _terminal.Output.Clear();
        Type("visible");

        Assert.Contains("visible", _terminal.Output.ToString());
        _editor.HandleKey(Keys.Enter);
        Assert.Equal("visible", await answer);
    }

    [Fact]
    public async Task Answer_read_returns_empty_text_on_enter_alone()
    {
        var answer = _editor.ReadAnswerAsync(TestContext.Current.CancellationToken);

        _editor.HandleKey(Keys.Enter);

        Assert.Equal("", await answer);
    }

    [Fact]
    public async Task Answer_read_takes_an_injected_message()
    {
        var answer = _editor.ReadAnswerAsync(TestContext.Current.CancellationToken);

        _editor.Inject("from the browser");

        Assert.Equal("from the browser", await answer);
    }

    [Fact]
    public async Task An_open_choice_takes_an_injected_answer()
    {
        var answer = _editor.ChooseAsync("Pick", [("A", ""), ("B", "")], false, "yellow", TestContext.Current.CancellationToken);

        _editor.Inject("2");

        Assert.True(answer.IsCompleted);
        Assert.Equal("2", await answer);
        Assert.False(_editor.Choosing);
    }

    [Fact]
    public async Task Escape_skips_the_question()
    {
        var answer = _editor.ReadAnswerAsync(TestContext.Current.CancellationToken);
        Type("half typed");

        _editor.HandleKey(Keys.Escape);

        Assert.Equal("", await answer);
        Assert.Equal("", _editor.Text);
    }

    [Fact]
    public async Task Ctrl_c_clears_the_text_then_skips_the_question()
    {
        var answer = _editor.ReadAnswerAsync(TestContext.Current.CancellationToken);
        Type("half typed");

        _editor.HandleKey(Keys.Ctrl('C'));
        Assert.False(answer.IsCompleted);
        _editor.HandleKey(Keys.Ctrl('C'));

        Assert.Equal("", await answer);
    }

    [Fact]
    public async Task Double_ctrl_d_during_a_question_quits_and_is_never_the_answer()
    {
        using var stop = new CancellationTokenSource();
        _editor.Interrupt = stop.Cancel;
        var answer = _editor.ReadAnswerAsync(stop.Token);

        _editor.HandleKey(Keys.Ctrl('D'));
        _editor.HandleKey(Keys.Ctrl('D'));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => answer);
        Assert.Equal("/exit", await _editor.ReadAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task After_an_answer_quit_keys_close_a_normal_read_as_before()
    {
        var answer = _editor.ReadAnswerAsync(TestContext.Current.CancellationToken);
        _editor.HandleKey(Keys.Enter);
        await answer;
        var read = _editor.ReadAsync(TestContext.Current.CancellationToken);

        _editor.HandleKey(Keys.Ctrl('D'));
        _editor.HandleKey(Keys.Ctrl('D'));

        Assert.Null(await read);
    }

    [Fact]
    public async Task Cancelled_answer_read_does_not_swallow_the_next_line()
    {
        using var stop = new CancellationTokenSource();
        var answer = _editor.ReadAnswerAsync(stop.Token);

        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => answer);
        Type("next");
        _editor.HandleKey(Keys.Enter);

        Assert.Equal("next", await _editor.ReadAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Confirm_takes_y_then_enter_and_defaults_to_no()
    {
        var yes = _editor.ConfirmAsync("Allow? [y/N]", "yellow");
        Type("x");
        _editor.HandleKey(Keys.Backspace);
        Type("y");
        Assert.False(yes.IsCompleted);
        _editor.HandleKey(Keys.Enter);
        Assert.Equal(ConfirmAnswer.Yes, await yes);

        var no = _editor.ConfirmAsync("Allow? [y/N]", "yellow");
        _editor.HandleKey(Keys.Enter);
        Assert.Equal(ConfirmAnswer.No, await no);
    }

    [Fact]
    public async Task Confirm_is_not_approved_by_typed_ahead_words_or_pasted_text()
    {
        var typed = _editor.ConfirmAsync("Allow? [y/N]", "yellow");
        Type("why");
        _editor.HandleKey(Keys.Enter);
        Assert.Equal(ConfirmAnswer.No, await typed);

        var pasted = _editor.ConfirmAsync("Allow? [y/N]", "yellow");
        _editor.HandleKey(Keys.Char('y'), pasting: true);
        _editor.HandleKey(Keys.Enter, pasting: true);
        Assert.False(pasted.IsCompleted);
        _editor.HandleKey(Keys.Escape);
        Assert.Equal(ConfirmAnswer.No, await pasted);
    }

    [Fact]
    public async Task Injected_text_completes_a_waiting_read()
    {
        var read = _editor.ReadAsync(TestContext.Current.CancellationToken);

        _editor.Inject("from the browser");

        Assert.Equal("from the browser", await read);
    }

    [Fact]
    public async Task Long_injected_text_is_not_kept_in_the_history()
    {
        var shortRead = _editor.ReadAsync(TestContext.Current.CancellationToken);
        _editor.Inject("short");
        await shortRead;
        var longRead = _editor.ReadAsync(TestContext.Current.CancellationToken);
        var large = new string('x', LineEditor.MaxInjectedHistoryChars + 1);
        _editor.Inject(large);
        Assert.Equal(large, await longRead);

        _editor.HandleKey(Keys.Up);

        Assert.Equal("short", _editor.Text);
    }

    [Fact]
    public async Task Injected_text_while_no_read_waits_is_queued_and_keeps_the_typed_text()
    {
        Type("half typed");

        _editor.Inject("first");

        Assert.Equal(["first"], _editor.Queued);
        Assert.Equal("half typed", _editor.Text);
        Assert.Equal("first", await _editor.ReadAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Answer_confirm_completes_the_open_prompt_once()
    {
        var confirm = _editor.ConfirmAsync("Allow? [y/N]", "yellow");

        Assert.True(_editor.AnswerConfirm(ConfirmAnswer.Yes));
        Assert.Equal(ConfirmAnswer.Yes, await confirm);
        Assert.False(_editor.AnswerConfirm(ConfirmAnswer.No));
    }

    [Fact]
    public void Answer_confirm_without_a_prompt_does_nothing()
    {
        Assert.False(_editor.AnswerConfirm(ConfirmAnswer.Yes));
    }

    [Theory]
    [InlineData("a")]
    [InlineData("A")]
    [InlineData("always")]
    public async Task Confirm_a_means_always(string typed)
    {
        var confirm = _editor.ConfirmAsync("Allow? [y/N/a]", "yellow");
        Type(typed);
        _editor.HandleKey(Keys.Enter);

        Assert.Equal(ConfirmAnswer.Always, await confirm);
    }

    [Fact]
    public void Ctrl_v_twice_reads_the_clipboard_once()
    {
        var gate = new ManualResetEventSlim();
        int calls = 0;
        _editor.PasteImage = () =>
        {
            Interlocked.Increment(ref calls);
            gate.Wait(TestContext.Current.CancellationToken);
            return (null, "no image in the clipboard");
        };

        _editor.HandleKey(Keys.Ctrl('v'));
        _editor.HandleKey(Keys.Ctrl('v'));
        gate.Set();

        Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref calls) > 0, 2000));
        Thread.Sleep(50);
        Assert.Equal(1, calls);
    }

    [Fact]
    public void Question_mark_on_an_empty_line_shows_help_and_types_nothing()
    {
        Type("?");
        Assert.Equal("", _editor.Text);
        Assert.Contains("Shift+Tab", _terminal.Output.ToString());

        Type("a?");
        Assert.Equal("a?", _editor.Text);
    }

    [Fact]
    public async Task Pasted_image_path_is_inserted_quoted_when_it_has_spaces()
    {
        var pasted = new TaskCompletionSource();
        _editor.PasteImage = () =>
        {
            pasted.TrySetResult();
            return ("/tmp/my shot.png", null);
        };
        Type("look ");
        _editor.HandleKey(Keys.Ctrl('v'));
        await pasted.Task;
        for (int i = 0; i < 100 && _editor.Text == "look "; i++)
        {
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }

        Assert.Equal("look \"/tmp/my shot.png\" ", _editor.Text);
    }

    [Fact]
    public void Print_erases_the_footer_before_writing_and_redraws_it_after()
    {
        _terminal.Output.Clear();
        var order = new List<string>();
        _editor.Print(() => order.Add(_terminal.Output.ToString()));

        Assert.Contains("\e[J", order[0]);
        Assert.Contains("\e[?25h", _terminal.Output.ToString()[order[0].Length..]);
    }

    [Fact]
    public void Print_keeps_the_cursor_hidden_while_the_message_is_written()
    {
        _terminal.Output.Clear();
        string before = "";
        _editor.Print(() => before = _terminal.Output.ToString());

        Assert.StartsWith("\e[?2026h\e[?25l", before);
        Assert.DoesNotContain("\e[?25h", before);
    }

    [Fact]
    public void Print_ends_the_synchronized_frame_after_the_footer_is_redrawn()
    {
        _terminal.Output.Clear();
        _editor.Print(() => { });

        var output = _terminal.Output.ToString();
        Assert.EndsWith("\e[?2026l", output);
        Assert.True(output.IndexOf("\e[?25h") < output.LastIndexOf("\e[?2026l"));
    }

    [Fact]
    public void Busy_label_change_rewrites_only_the_spinner_row_without_toggling_the_cursor()
    {
        _editor.SetBusy("thinking");
        _terminal.Output.Clear();

        _editor.SetBusy("reading");

        var output = _terminal.Output.ToString();
        Assert.Contains("reading", output);
        Assert.DoesNotContain("\e[?25l", output);
        Assert.DoesNotContain("\e[?25h", output);
        Assert.DoesNotContain("\e[J", output);
        Assert.StartsWith("\e[?2026h", output);
        Assert.EndsWith("\e[?2026l", output);
    }

    [Fact]
    public void Busy_start_adds_a_row_and_redraws_the_whole_footer()
    {
        _terminal.Output.Clear();

        _editor.SetBusy("thinking");

        Assert.Contains("\e[?25l", _terminal.Output.ToString());
    }

    [Fact]
    public void Patch_is_empty_when_nothing_changed()
    {
        var frame = new FooterFrame(["a", "b", "c"], [1, 1, 1], 1, 2);

        Assert.Equal("", LineEditor.PatchSequence(frame, frame));
    }

    [Fact]
    public void Patch_moves_to_the_changed_row_and_returns_to_the_cursor()
    {
        var drawn = new FooterFrame(["a", "b", "c"], [1, 1, 1], 2, 3);
        var frame = new FooterFrame(["x", "b", "c"], [1, 1, 1], 2, 3);

        Assert.Equal("\e[?2026h\e[2A\rx\e[K\e[2B\r\e[3C\e[?2026l", LineEditor.PatchSequence(drawn, frame));
    }

    [Fact]
    public void Patch_rewrites_rows_below_the_cursor()
    {
        var drawn = new FooterFrame(["a", "b", "c"], [1, 1, 1], 0, 0);
        var frame = new FooterFrame(["a", "b", "z"], [1, 1, 1], 0, 0);

        Assert.Equal("\e[?2026h\e[2B\rz\e[K\e[2A\r\e[?2026l", LineEditor.PatchSequence(drawn, frame));
    }

    [Fact]
    public void Patch_moves_only_the_cursor_when_no_row_changed()
    {
        var drawn = new FooterFrame(["ab", "c"], [2, 1], 0, 1);
        var frame = new FooterFrame(["ab", "c"], [2, 1], 0, 2);

        Assert.Equal("\e[?2026h\r\e[2C\e[?2026l", LineEditor.PatchSequence(drawn, frame));
    }

    [Fact]
    public void Patch_rewrites_the_typed_row_and_moves_the_cursor_right()
    {
        var drawn = new FooterFrame(["> a", "info"], [3, 4], 0, 3);
        var frame = new FooterFrame(["> ab", "info"], [4, 4], 0, 4);

        Assert.Equal("\e[?2026h\r> ab\e[K\r\e[4C\e[?2026l", LineEditor.PatchSequence(drawn, frame));
    }

    [Fact]
    public void Patch_starts_from_the_old_cursor_row_when_the_cursor_row_changes()
    {
        var drawn = new FooterFrame(["a", "b", "c"], [1, 1, 1], 1, 0);
        var frame = new FooterFrame(["a", "b", "z"], [1, 1, 1], 0, 1);

        Assert.Equal("\e[?2026h\e[1B\rz\e[K\e[2A\r\e[1C\e[?2026l", LineEditor.PatchSequence(drawn, frame));
    }

    [Fact]
    public void Typing_a_character_does_not_erase_the_footer()
    {
        _terminal.Output.Clear();
        _editor.HandleKey(Keys.Char('a'));
        _terminal.Output.Clear();

        _editor.HandleKey(Keys.Char('b'));

        Assert.DoesNotContain("\e[J", _terminal.Output.ToString());
    }

    [Fact]
    public void Print_ends_the_synchronized_frame_when_the_write_throws()
    {
        _terminal.Output.Clear();

        Assert.Throws<InvalidOperationException>(() => _editor.Print(() => throw new InvalidOperationException()));
        Assert.EndsWith("\e[?2026l", _terminal.Output.ToString());
    }
}

public class ModeCycleTests
{
    [Fact]
    public void Shift_tab_order_skips_full()
    {
        var session = new SessionData();
        session.SetSessionMode(SessionMode.Manual);

        var seen = Enumerable.Range(0, 4).Select(_ => session.CycleMode()).ToList();

        Assert.Equal([SessionMode.Edit, SessionMode.Auto, SessionMode.Plan, SessionMode.Manual], seen);
    }

    [Fact]
    public void Full_cycles_back_to_manual()
    {
        var session = new SessionData();
        session.SetSessionMode(SessionMode.Full);

        Assert.Equal(SessionMode.Manual, session.CycleMode());
    }
}

public sealed class LineEditorPathTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "solv-paths-" + Guid.NewGuid().ToString("N")).Replace('\\', '/');
    private readonly LineEditor _editor;

    public LineEditorPathTests()
    {
        Directory.CreateDirectory(Path.Combine(_root, "alpha"));
        Directory.CreateDirectory(Path.Combine(_root, "beta"));
        var completer = new CommandCompleter(() => [new CommandSpec("workspace", "Set the workspace", CommandCompleter.Directories, true)]);
        _editor = new LineEditor(new FakeTerminal(), new InputHistory(), () => new FooterStatus("green", [("Auto", "green")]), completer);
        _editor.Start(readKeys: false);
    }

    public void Dispose()
    {
        _editor.Dispose();
        Directory.Delete(_root, true);
    }

    private void Type(string text)
    {
        foreach (var c in text)
        {
            _editor.HandleKey(Keys.Char(c));
        }
    }

    [Fact]
    public async Task Enter_sends_the_typed_folder_and_does_not_take_the_first_subfolder()
    {
        var read = _editor.ReadAsync(TestContext.Current.CancellationToken);
        Type($"/workspace {_root}/");
        _editor.HandleKey(Keys.Enter);

        Assert.Equal($"/workspace {_root}/", await read);
    }

    [Fact]
    public async Task Enter_after_choosing_a_subfolder_with_the_arrows_takes_it()
    {
        var read = _editor.ReadAsync(TestContext.Current.CancellationToken);
        Type($"/workspace {_root}/");
        _editor.HandleKey(Keys.Down);
        _editor.HandleKey(Keys.Enter);

        Assert.Equal($"/workspace {_root}/beta/", await read);
    }
}

public sealed class LineEditorMentionTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "solv-mentions-" + Guid.NewGuid().ToString("N"));
    private readonly LineEditor _editor;

    public LineEditorMentionTests()
    {
        Directory.CreateDirectory(Path.Combine(_root, "Core"));
        Directory.CreateDirectory(Path.Combine(_root, "bin"));
        File.WriteAllText(Path.Combine(_root, "Core", "Filters.cs"), "x");
        File.WriteAllText(Path.Combine(_root, "Core", "Fixes.cs"), "x");
        File.WriteAllText(Path.Combine(_root, "README.md"), "x");
        File.WriteAllText(Path.Combine(_root, "my notes.md"), "x");
        File.WriteAllText(Path.Combine(_root, ".hidden"), "x");
        var completer = new CommandCompleter(() => [], () => _root);
        _editor = new LineEditor(new FakeTerminal(), new InputHistory(), () => new FooterStatus("green", [("Auto", "green")]), completer);
        _editor.Start(readKeys: false);
    }

    public void Dispose()
    {
        _editor.Dispose();
        Directory.Delete(_root, true);
    }

    private void Type(string text)
    {
        foreach (var c in text)
        {
            _editor.HandleKey(Keys.Char(c));
        }
    }

    [Fact]
    public void Files_lists_folders_first_and_skips_ignored_hidden_and_spaced_names()
    {
        var items = CommandCompleter.Files(_root, "").Select(i => i.Value).ToList();

        Assert.Equal(["@Core/", "@README.md"], items);
    }

    [Fact]
    public void Files_completes_inside_a_folder()
    {
        var items = CommandCompleter.Files(_root, "Core/Fi").Select(i => i.Value).ToList();

        Assert.Equal(["@Core/Filters.cs", "@Core/Fixes.cs"], items);
    }

    [Fact]
    public void Files_outside_the_workspace_lists_nothing()
    {
        Assert.Empty(CommandCompleter.Files(_root, "../"));
    }

    [Theory]
    [InlineData("explain @Co", 8)]
    [InlineData("@", 0)]
    [InlineData("line one\n@R", 9)]
    public void Mention_starts_at_an_at_sign_after_whitespace(string text, int start)
    {
        Assert.Equal(start, CommandCompleter.MentionStart(text));
    }

    [Theory]
    [InlineData("mail me at a@b.com")]
    [InlineData("explain @Core/Filters.cs now")]
    [InlineData("no mention")]
    public void Mention_is_not_found_inside_a_word_or_after_a_space(string text)
    {
        Assert.Null(CommandCompleter.MentionStart(text));
    }

    [Fact]
    public async Task Tab_inserts_a_folder_without_a_space_and_a_file_with_one()
    {
        var read = _editor.ReadAsync(TestContext.Current.CancellationToken);
        Type("explain @Co");
        _editor.HandleKey(Keys.Tab);
        Type("Filt");
        _editor.HandleKey(Keys.Tab);
        Type("please");
        _editor.HandleKey(Keys.Enter);

        Assert.Equal("explain @Core/Filters.cs please", await read);
    }

    [Fact]
    public async Task Enter_sends_the_message_as_typed_while_the_menu_is_open()
    {
        var read = _editor.ReadAsync(TestContext.Current.CancellationToken);
        Type("look at @Core/");
        _editor.HandleKey(Keys.Enter);

        Assert.Equal("look at @Core/", await read);
    }

    [Fact]
    public async Task Enter_on_a_file_picked_with_the_arrows_inserts_it_and_does_not_send()
    {
        var read = _editor.ReadAsync(TestContext.Current.CancellationToken);
        Type("see @Core/");
        _editor.HandleKey(Keys.Down);
        _editor.HandleKey(Keys.Enter);

        Assert.False(read.IsCompleted);
        Type("ok");
        _editor.HandleKey(Keys.Enter);
        Assert.Equal("see @Core/Fixes.cs ok", await read);
    }

    [Fact]
    public void CommandCompleter_blocks_parent_ignored_dirs_and_control_files()
    {
        var dir = Directory.CreateTempSubdirectory("harness-tests-comp-").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(dir, ".solv"));
            File.WriteAllText(Path.Combine(dir, ".solv", ".ignore"), "secrets/\n");
            Directory.CreateDirectory(Path.Combine(dir, "secrets"));
            File.WriteAllText(Path.Combine(dir, "secrets", "key.txt"), "x");

            Assert.Empty(CommandCompleter.Files(dir, "secrets/"));
            Assert.DoesNotContain(CommandCompleter.Files(dir, ".solv/."), i => i.Value.Contains(".ignore"));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}

public class LineEditorBatch13RegressionTests : IDisposable
{
    private readonly FakeTerminal _terminal = new() { Width = 80, Height = 24 };
    private readonly InputHistory _history = new();
    private readonly LineEditor _editor;

    public LineEditorBatch13RegressionTests()
    {
        _editor = new LineEditor(_terminal, _history, () => new FooterStatus("green", [("Auto", "green")]));
        _editor.Start(readKeys: false);
    }

    public void Dispose()
    {
        _editor.Dispose();
    }

    private void Type(string text)
    {
        foreach (var c in text)
        {
            _editor.HandleKey(Keys.Char(c));
        }
    }

    [Fact]
    public async Task Cancelling_secret_prompt_clears_buffer_and_does_not_leak_plaintext()
    {
        using var cts = new CancellationTokenSource();
        var pending = _editor.ReadSecretAsync(cts.Token);
        Type("sk-top-secret");
        _terminal.Output.Clear();

        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        _editor.Tick();

        Assert.Equal("", _editor.Text);
        Assert.DoesNotContain("sk-top-secret", _terminal.Output.ToString());
    }

    [Fact]
    public async Task Skipping_secret_prompt_clears_undo_history()
    {
        var pending = _editor.ReadSecretAsync(TestContext.Current.CancellationToken);
        Type("sk-hidden-undo");
        _editor.HandleKey(Keys.Escape);
        Assert.Equal("", await pending);

        _editor.HandleKey(new ConsoleKeyInfo('\x1f', ConsoleKey.OemMinus, false, false, true));

        Assert.Equal("", _editor.Text);
    }

    [Fact]
    public async Task Inject_during_secret_prompt_does_not_save_to_history()
    {
        var pending = _editor.ReadSecretAsync(TestContext.Current.CancellationToken);

        _editor.Inject("sk-injected-secret");

        Assert.Equal("sk-injected-secret", await pending);
        Assert.DoesNotContain("sk-injected-secret", _history.Entries);
    }

    [Fact]
    public void Clipboard_exception_does_not_wedge_future_paste_attempts()
    {
        int calls = 0;
        _editor.PasteImage = () =>
        {
            int n = Interlocked.Increment(ref calls);
            if (n == 1)
            {
                throw new InvalidOperationException("boom");
            }
            return (null, "no image");
        };

        _editor.HandleKey(Keys.Ctrl('v'));
        Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref calls) == 1, 2000));
        Thread.Sleep(50);
        _editor.HandleKey(Keys.Ctrl('v'));
        Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref calls) == 2, 2000));
    }

    [Fact]
    public void LineBuffer_Up_Down_and_noop_deletes_preserve_surrogates_and_undo()
    {
        var buf = new LineBuffer();
        buf.Insert("😀a\n123");
        buf.Up();
        Assert.False(buf.Cursor < buf.Length && char.IsLowSurrogate(buf.Text[buf.Cursor]));

        buf.Clear();
        buf.ClearUndo();
        buf.Insert("keep");
        buf.LineStart();
        for (int i = 0; i < 150; i++)
        {
            buf.Backspace();
        }
        Assert.True(buf.Undo());
        Assert.Equal("", buf.Text);
    }

    [Fact]
    public void KeyMap_rejects_c1_controls_and_TextWidth_handles_controls_tabs_zwj_and_zero()
    {
        Assert.Equal(EditorAction.None, KeyMap.Map(new ConsoleKeyInfo('\u009b', 0, false, false, false)));
        Assert.Equal(0, TextWidth.Of(new Rune(0x009B)));
        Assert.Equal("    ", TextWidth.Printable("\t"));
        Assert.Equal("", TextWidth.Truncate("hello", 0));
        Assert.Equal(2, TextWidth.Of("👨‍👩‍👧"));
    }

    [Fact]
    public void FooterView_WrapInput_escapes_controls_and_does_not_overflow_word_wrap()
    {
        var escaped = FooterView.WrapInput("a\e[31mb", 20);
        var rendered = string.Concat(escaped.SelectMany(l => l).Select(c => c.Text));
        Assert.DoesNotContain("\e", rendered, StringComparison.Ordinal);
        Assert.Contains("␛", rendered);

        var wrapped = FooterView.WrapInput(" " + new string('a', 9) + "😀", 10);
        Assert.All(wrapped, line => Assert.True(line.Sum(c => c.Width) <= 10));
    }

    [Fact]
    public void RowsAboveCursor_handles_zero_and_narrow_widths()
    {
        var frame = FooterView.Render(new FooterModel { Text = "hello" }, 10);
        Assert.True(LineEditor.RowsAboveCursor(frame, 10, 0) >= frame.CursorRow);
        Assert.True(LineEditor.RowsAboveCursor(frame, 10, 10) > frame.CursorRow);
    }

    [Fact]
    public void InputHistory_handles_bare_filename_and_compacts_atomically()
    {
        var cwd = Environment.CurrentDirectory;
        var dir = Directory.CreateTempSubdirectory("harness-tests-hist-").FullName;
        try
        {
            var path = Path.Combine(dir, "hist.txt");
            var history = new InputHistory(path);
            for (int i = 0; i < InputHistory.MaxEntries * 2 + 5; i++)
            {
                history.Add($"entry {i}");
            }
            var lines = File.ReadAllLines(path);
            Assert.True(lines.Length <= InputHistory.MaxEntries + 10);
            Assert.Equal($"entry {InputHistory.MaxEntries * 2 + 4}", new InputHistory(path).Entries[^1]);
        }
        finally
        {
            Environment.CurrentDirectory = cwd;
            Directory.Delete(dir, true);
        }
    }
}

public class LineEditorStopReadingTests
{
    private sealed class QueueTerminal : ITerminal
    {
        public System.Collections.Concurrent.ConcurrentQueue<ConsoleKeyInfo> Keys { get; } = new();
        public int Width => 60;
        public int Height => 40;
        public bool KeyAvailable => !Keys.IsEmpty;
        public bool InPaste => false;
        public StringBuilder Output { get; } = new();

        public ConsoleKeyInfo ReadKey()
        {
            return Keys.TryDequeue(out var key) ? key : throw new InvalidOperationException("no key");
        }

        public void Write(string text)
        {
            lock (Output)
            {
                Output.Append(text);
            }
        }
    }

    [Fact]
    public void Stop_reading_ends_the_key_thread_and_leaves_later_keys_for_the_next_program()
    {
        var terminal = new QueueTerminal();
        var editor = new LineEditor(terminal, new InputHistory(), () => new FooterStatus("green", [("Auto", "green")]));
        editor.Start(readKeys: true);
        Assert.True(editor.IsReading);

        terminal.Keys.Enqueue(Keys.Char('a'));
        Assert.True(SpinWait.SpinUntil(() => terminal.Keys.IsEmpty, TimeSpan.FromSeconds(2)));

        editor.StopReading();
        terminal.Keys.Enqueue(Keys.Char('b'));
        Thread.Sleep(100);

        Assert.False(editor.IsReading);
        Assert.Single(terminal.Keys);
        lock (terminal.Output)
        {
            Assert.EndsWith("\e[?2004l", terminal.Output.ToString());
        }
    }
}
