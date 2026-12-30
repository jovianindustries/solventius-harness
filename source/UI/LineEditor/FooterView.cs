using System.Text;

namespace SolventiusHarness.UI.LineEditor;

public class FooterModel
{
    public string Prompt { get; set; } = ">> ";
    public string PromptColor { get; set; } = "green";
    public string Text { get; set; } = "";
    public int Cursor { get; set; }
    public string? Busy { get; set; }
    public int Frame { get; set; }
    public IReadOnlyList<string> Queued { get; set; } = [];
    public (string Question, string Answer)? Pin { get; set; }
    public bool PinExpanded { get; set; }
    public string? Search { get; set; }
    public bool SearchMiss { get; set; }
    public string? Confirm { get; set; }
    public string ConfirmTyped { get; set; } = "";
    public string ConfirmColor { get; set; } = "yellow";
    public Completion? Menu { get; set; }
    public int Selected { get; set; }
    public bool Help { get; set; }
    public string? Hint { get; set; }
    public IReadOnlyList<(string Text, string Color)> Status { get; set; } = [];
    public string? RuleTitle { get; set; }
    public string? RuleDetail { get; set; }
    public ChoiceModel? Choice { get; set; }
    public IReadOnlyList<(string Text, string Color)> Activity { get; set; } = [];
    public IReadOnlyList<(string Text, string Color, bool Running)> Agents { get; set; } = [];
}

public class ChoiceModel
{
    public string Question { get; set; } = "";
    public IReadOnlyList<(string Label, string Description)> Options { get; set; } = [];
    public bool Multi { get; set; }
    public int Selected { get; set; }
    public HashSet<int> Toggled { get; set; } = [];
    public string Color { get; set; } = "blue";
}

public record FooterFrame(IReadOnlyList<string> Rows, IReadOnlyList<int> Widths, int CursorRow, int CursorCol);

public static class FooterView
{
    public const int MinWidth = 20;

    public const int MinHeight = 4;

    public static FooterFrame Render(FooterModel model, int width, int height = int.MaxValue)
    {
        width = Math.Max(width, MinWidth);
        int max = width - 1;
        var rows = new List<string>();
        var widths = new List<int>();

        void Add(string text, string? color = null)
        {
            var (row, rowWidth) = Row(text, color, max);
            rows.Add(row);
            widths.Add(rowWidth);
        }

        int hidden = Math.Max(model.Activity.Count - UiTheme.ActivityMaxRows, 0);
        if (hidden > 0)
        {
            Add($"  … {hidden} earlier", UiTheme.ToolOk);
        }
        foreach (var (text, color) in model.Activity.Skip(hidden))
        {
            Add("  " + text.Replace('\n', ' '), color);
        }

        if (model.Busy is { } busy)
        {
            Add($"{Spinner.Frames[model.Frame % Spinner.Frames.Length]} {busy}", UiTheme.Spinner);
        }
        foreach (var queued in model.Queued)
        {
            Add($"↳ queued: {queued.Replace('\n', ' ')}", UiTheme.Queued);
        }

        var (topRule, topWidth) = TitleRule(model.RuleTitle, model.RuleDetail, max);
        rows.Add(topRule);
        widths.Add(topWidth);
        if (model.Search is { } search)
        {
            Add($"search history{(model.SearchMiss ? " (no match)" : "")}: {search}", UiTheme.Hint);
        }

        int cursorRow;
        int cursorCol;
        int inputStart = rows.Count;
        if (model.Confirm is { } question)
        {
            Add($"{question} {model.ConfirmTyped}", model.ConfirmColor);
            cursorRow = rows.Count - 1;
            cursorCol = Math.Min(TextWidth.Of(question) + 1 + TextWidth.Of(model.ConfirmTyped), max);
        }
        else
        {
            (cursorRow, cursorCol) = AddInput(model, max, rows, widths);
        }
        int inputEnd = rows.Count;

        Add(new string(UiTheme.RuleChar, max), UiTheme.InputRule);

        if (model.Help)
        {
            int keysWidth = KeyMap.Shortcuts.Max(s => TextWidth.Of(s.Keys));
            foreach (var (keys, description) in KeyMap.Shortcuts)
            {
                var line = $"  {keys.PadRight(keysWidth)}  {description}";
                Add(line, UiTheme.MenuHint);
            }
        }
        else if (model.Menu is { Items.Count: > 0 } menu)
        {
            AddMenu(menu, model.Selected, max, rows, widths);
        }
        else if (model.Hint is { } hint)
        {
            Add(hint, UiTheme.Hint);
        }
        else
        {
            AddStatus(model.Status, max, rows, widths);
        }

        int shownAgents = Math.Min(model.Agents.Count, UiTheme.AgentMaxRows);
        foreach (var (text, color, running) in model.Agents.Take(shownAgents))
        {
            var mark = running ? Spinner.Frames[model.Frame % Spinner.Frames.Length] : "…";
            Add($"  {mark} {text.Replace('\n', ' ')}", color);
        }
        if (model.Agents.Count > shownAgents)
        {
            Add($"  … {model.Agents.Count - shownAgents} more", UiTheme.AgentQueued);
        }

        int limit = Math.Max(height - 1, MinHeight);
        if (model.Choice is { } choice)
        {
            var boxRows = ChoiceRows(choice, max);
            rows.InsertRange(0, boxRows.Select(r => r.Row));
            widths.InsertRange(0, boxRows.Select(r => r.Width));
            cursorRow += boxRows.Count;
            inputStart += boxRows.Count;
            inputEnd += boxRows.Count;
        }
        if (model.Pin is { } pin)
        {
            var pinRows = PinRows(pin.Question, pin.Answer, model.PinExpanded, max, limit - rows.Count);
            rows.InsertRange(0, pinRows.Select(r => r.Row));
            widths.InsertRange(0, pinRows.Select(r => r.Width));
            cursorRow += pinRows.Count;
            inputStart += pinRows.Count;
            inputEnd += pinRows.Count;
        }

        cursorRow = Fit(rows, widths, cursorRow, inputStart, inputEnd, limit);
        return new FooterFrame(rows, widths, cursorRow, cursorCol);
    }

    private static (string Row, int Width) Row(string text, string? color, int max)
    {
        var shown = TextWidth.Truncate(text, max);
        return (color is null ? shown : AnsiColor.Fg(color) + shown + AnsiColor.Reset, TextWidth.Of(shown));
    }

    public static (string Row, int Width) TitleRule(string? title, string? detail, int max)
    {
        const int lead = 8;
        const int tail = 2;
        int room = max - lead - tail - 2;
        title = title is null ? null : TextWidth.Printable(title.Replace('\n', ' '));
        if (string.IsNullOrEmpty(title) || room < 1)
        {
            return Row(new string(UiTheme.RuleChar, max), UiTheme.InputRule, max);
        }

        var separator = " · ";
        detail = detail?.Replace('\n', ' ');
        string shownTitle;
        string shownDetail = "";
        if (!string.IsNullOrEmpty(detail) && TextWidth.Of(title) + TextWidth.Of(separator) + 2 <= room)
        {
            shownTitle = title;
            shownDetail = TextWidth.Truncate(detail, room - TextWidth.Of(title) - TextWidth.Of(separator));
        }
        else
        {
            shownTitle = TextWidth.Truncate(title, room);
        }

        int labelWidth = TextWidth.Of(shownTitle) + (shownDetail.Length > 0 ? TextWidth.Of(separator) + TextWidth.Of(shownDetail) : 0);
        int dashes = max - tail - 2 - labelWidth;
        var rule = AnsiColor.Fg(UiTheme.InputRule);
        var row = new StringBuilder()
            .Append(rule).Append(UiTheme.RuleChar, dashes).Append(' ').Append(AnsiColor.Reset)
            .Append(AnsiColor.Fg(UiTheme.WorkspaceLabel)).Append(shownTitle).Append(AnsiColor.Reset);
        if (shownDetail.Length > 0)
        {
            row.Append(AnsiColor.Fg(UiTheme.StatsLine)).Append(separator).Append(AnsiColor.Fg(UiTheme.BranchLabel)).Append(shownDetail).Append(AnsiColor.Reset);
        }
        row.Append(rule).Append(' ').Append(UiTheme.RuleChar, tail).Append(AnsiColor.Reset);
        return (row.ToString(), max);
    }

    public static List<(string Row, int Width)> ChoiceRows(ChoiceModel choice, int max)
    {
        var result = new List<(string Row, int Width)>();
        var border = AnsiColor.Fg(choice.Color);
        int inner = max - 4;
        if (inner < 8)
        {
            result.Add(Row(choice.Question.Replace('\n', ' '), choice.Color, max));
            return result;
        }

        void Line(string content, int contentWidth)
        {
            result.Add(($"{border}│ {AnsiColor.Reset}{content}{new string(' ', Math.Max(inner - contentWidth, 0))}{border} │{AnsiColor.Reset}", max));
        }

        result.Add(($"{border}╭{new string('─', max - 2)}╮{AnsiColor.Reset}", max));
        foreach (var line in Wrap(choice.Question, inner))
        {
            Line(AnsiColor.Fg(UiTheme.MenuItem) + line + AnsiColor.Reset, TextWidth.Of(line));
        }
        Line("", 0);

        int count = choice.Options.Count;
        for (int i = 0; i <= count; i++)
        {
            bool selected = i == choice.Selected;
            var marker = selected ? "❯ " : "  ";
            var box = choice.Multi && i < count ? (choice.Toggled.Contains(i) ? "[x] " : "[ ] ") : "";
            var label = i < count ? choice.Options[i].Label.Replace('\n', ' ') : "Type something…";
            var head = TextWidth.Truncate($"{marker}{box}{i + 1}. {label}", inner);
            int headWidth = TextWidth.Of(head);
            var description = i < count ? choice.Options[i].Description.Replace('\n', ' ') : "";
            var tail = description.Length == 0 || inner - headWidth < 6 ? "" : TextWidth.Truncate("  " + description, inner - headWidth);
            var color = AnsiColor.Fg(selected ? UiTheme.MenuSelected : UiTheme.MenuItem);
            Line($"{color}{head}{AnsiColor.Reset}{AnsiColor.Fg(UiTheme.MenuHint)}{tail}{AnsiColor.Reset}", headWidth + TextWidth.Of(tail));
        }

        result.Add(($"{border}╰{new string('─', max - 2)}╯{AnsiColor.Reset}", max));
        var hint = choice.Multi
            ? "  ↑↓ move · space toggle · enter send · esc skip"
            : "  ↑↓ move · enter choose · 1-9 pick · esc skip";
        result.Add(Row(hint, UiTheme.MenuHint, max));
        return result;
    }

    private static List<(string Row, int Width)> PinRows(string question, string answer, bool expanded, int max, int room)
    {
        var header = $"btw › {question.Replace('\n', ' ')} · {(expanded ? "ctrl+o shows less · " : "")}ctrl+x closes";
        var result = new List<(string Row, int Width)> { Row(header, UiTheme.Btw, max) };
        var lines = Wrap(answer, max);
        int budget = Math.Max(1, (expanded ? room : Math.Min(UiTheme.BtwMaxRows + 1, room)) - 1);
        int shown = lines.Count <= budget ? lines.Count : budget - 1;
        result.AddRange(lines.Take(shown).Select(line => Row(line, null, max)));
        if (shown < lines.Count)
        {
            var more = expanded
                ? $"… {lines.Count - shown} more lines do not fit · ctrl+x shows all in the scrollback"
                : $"… {lines.Count - shown} more lines · ctrl+o shows all";
            result.Add(Row(more, UiTheme.Btw, max));
        }
        return result;
    }

    public static List<string> Wrap(string text, int width)
    {
        var lines = new List<string>();
        foreach (var paragraph in text.Replace("\r", "").Split('\n'))
        {
            var line = new StringBuilder();
            int lineWidth = 0;
            foreach (var rune in paragraph.EnumerateRunes())
            {
                if (rune.Value != '\t' && Rune.IsControl(rune))
                {
                    continue;
                }
                int w = rune.Value == '\t' ? TextWidth.TabWidth : TextWidth.Of(rune);
                if (lineWidth + w > width && lineWidth > 0)
                {
                    lines.Add(line.ToString());
                    line.Clear();
                    lineWidth = 0;
                }
                line.Append(rune.Value == '\t' ? new string(' ', TextWidth.TabWidth) : rune.ToString());
                lineWidth += w;
            }
            lines.Add(line.ToString());
        }
        while (lines.Count > 0 && lines[^1].Length == 0)
        {
            lines.RemoveAt(lines.Count - 1);
        }
        return lines;
    }

    private static int Fit(List<string> rows, List<int> widths, int cursorRow, int inputStart, int inputEnd, int limit)
    {
        int over = rows.Count - limit;
        if (over <= 0)
        {
            return cursorRow;
        }

        int inputRows = inputEnd - inputStart;
        int cut = Math.Min(over, inputRows - 1);
        if (cut > 0)
        {
            int keep = inputRows - cut;
            int first = Math.Clamp(cursorRow - keep + 1, inputStart, inputEnd - keep);
            Remove(first + keep, inputEnd - first - keep);
            Remove(inputStart, first - inputStart);
            cursorRow -= first - inputStart;
            inputEnd = inputStart + keep;
            over -= cut;
        }

        int below = Math.Min(over, rows.Count - inputEnd);
        Remove(rows.Count - below, below);
        over -= below;

        int above = Math.Min(over, inputStart);
        Remove(0, above);
        return cursorRow - above;

        void Remove(int index, int count)
        {
            rows.RemoveRange(index, count);
            widths.RemoveRange(index, count);
        }
    }

    private static (int Row, int Col) AddInput(FooterModel model, int max, List<string> rows, List<int> widths)
    {
        int promptWidth = TextWidth.Of(model.Prompt);
        int available = Math.Max(max - promptWidth, 8);
        var indent = new string(' ', promptWidth);
        var promptColor = AnsiColor.Fg(model.PromptColor);

        var lines = WrapInput(model.Text, available);

        int cursorLine = -1;
        int cursorCol = 0;
        for (int l = 0; l < lines.Count && cursorLine < 0; l++)
        {
            int col = 0;
            foreach (var cell in lines[l])
            {
                if (cell.Index == model.Cursor)
                {
                    cursorLine = l;
                    cursorCol = col;
                    break;
                }
                col += cell.Width;
            }
        }
        if (cursorLine < 0)
        {
            int lastWidth = lines[^1].Sum(c => c.Width);
            if (lastWidth >= available)
            {
                lines.Add([]);
                lastWidth = 0;
            }
            cursorLine = lines.Count - 1;
            cursorCol = lastWidth;
        }

        int cursorRow = rows.Count + cursorLine;
        for (int l = 0; l < lines.Count; l++)
        {
            var row = new StringBuilder(l == 0 ? promptColor + model.Prompt + AnsiColor.Reset : indent).Append(UiTheme.UserInput);
            foreach (var cell in lines[l])
            {
                row.Append(cell.Text);
            }
            rows.Add(row.Append(AnsiColor.Reset).ToString());
            widths.Add(promptWidth + lines[l].Sum(c => c.Width));
        }
        return (cursorRow, promptWidth + cursorCol);
    }

    public static List<List<(int Index, string Text, int Width)>> WrapInput(string text, int available)
    {
        var lines = new List<List<(int Index, string Text, int Width)>> { new() };
        int rowWidth = 0;
        int index = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            var current = lines[^1];
            if (rune.Value == '\n')
            {
                current.Add((index, "", 0));
                lines.Add([]);
                rowWidth = 0;
            }
            else
            {
                string rendered;
                int w;
                if (rune.Value == '\t')
                {
                    rendered = new string(' ', TextWidth.TabWidth);
                    w = TextWidth.TabWidth;
                }
                else if (Rune.IsControl(rune))
                {
                    rendered = Core.TerminalText.Visible(rune.ToString());
                    w = TextWidth.Of(rendered);
                }
                else
                {
                    rendered = rune.ToString();
                    w = TextWidth.Of(rune);
                }
                if (rowWidth + w > available && current.Count > 0)
                {
                    int space = current.FindLastIndex(c => c.Text == " ");
                    if (rune.Value != ' ' && space >= 0 && space < current.Count - 1)
                    {
                        var word = current.GetRange(space + 1, current.Count - space - 1);
                        int wordWidth = word.Sum(c => c.Width);
                        if (wordWidth + w <= available)
                        {
                            current.RemoveRange(space + 1, word.Count);
                            lines.Add(word);
                            rowWidth = wordWidth;
                        }
                        else
                        {
                            lines.Add([]);
                            rowWidth = 0;
                        }
                    }
                    else
                    {
                        lines.Add([]);
                        rowWidth = 0;
                    }
                }
                lines[^1].Add((index, rendered, w));
                rowWidth += w;
            }
            index += rune.Utf16SequenceLength;
        }
        return lines;
    }

    private static void AddMenu(Completion menu, int selected, int max, List<string> rows, List<int> widths)
    {
        int visible = Math.Min(menu.Items.Count, UiTheme.MenuMaxRows);
        int first = Math.Clamp(selected - visible + 1, 0, Math.Max(0, menu.Items.Count - visible));
        int valueWidth = Math.Min(menu.Items.Max(i => TextWidth.Of(i.Value)), max / 2);
        for (int i = first; i < first + visible; i++)
        {
            var item = menu.Items[i];
            bool isSelected = i == selected;
            var value = TextWidth.Truncate(item.Value, valueWidth);
            var pad = new string(' ', valueWidth - TextWidth.Of(value));
            var marker = isSelected ? "❯ " : "  ";
            var hint = item.Hint.Length == 0 ? "" : TextWidth.Truncate("  " + item.Hint.Replace('\n', ' '), Math.Max(max - 2 - valueWidth, 0));
            var color = AnsiColor.Fg(isSelected ? UiTheme.MenuSelected : UiTheme.MenuItem);
            rows.Add($"{color}{marker}{value}{pad}{AnsiColor.Reset}{AnsiColor.Fg(UiTheme.MenuHint)}{hint}{AnsiColor.Reset}");
            widths.Add(2 + valueWidth + TextWidth.Of(hint));
        }
        if (menu.Items.Count > visible)
        {
            var more = $"  {selected + 1}/{menu.Items.Count}";
            rows.Add(AnsiColor.Fg(UiTheme.MenuHint) + more + AnsiColor.Reset);
            widths.Add(TextWidth.Of(more));
        }
    }

    private static void AddStatus(IReadOnlyList<(string Text, string Color)> status, int max, List<string> rows, List<int> widths)
    {
        var line = new StringBuilder();
        int width = 0;
        var separator = " · ";
        foreach (var (raw, color) in status.Where(s => s.Text.Length > 0))
        {
            var text = TextWidth.Printable(raw);
            var part = (width == 0 ? " " : separator) + text;
            int partWidth = TextWidth.Of(part);
            if (width + partWidth > max)
            {
                var room = max - width;
                if (room > 2)
                {
                    var cut = TextWidth.Truncate(part, room);
                    line.Append(AnsiColor.Fg(color)).Append(cut).Append(AnsiColor.Reset);
                    width += TextWidth.Of(cut);
                }
                break;
            }
            line.Append(AnsiColor.Fg(UiTheme.StatsLine)).Append(width == 0 ? " " : separator).Append(AnsiColor.Fg(color)).Append(text).Append(AnsiColor.Reset);
            width += partWidth;
        }
        rows.Add(line.ToString());
        widths.Add(width);
    }
}
