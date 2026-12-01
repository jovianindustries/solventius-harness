namespace SolventiusHarness.UI.LineEditor;

public enum EditorAction
{
    None,
    Insert,
    Submit,
    NewLine,
    Backspace,
    Delete,
    Left,
    Right,
    WordLeft,
    WordRight,
    LineStart,
    LineEnd,
    Up,
    Down,
    DeleteWordBefore,
    DeleteWordAfter,
    DeleteToLineStart,
    DeleteToLineEnd,
    Complete,
    CycleMode,
    Escape,
    Cancel,
    EndOfInput,
    HistorySearch,
    ClearScreen,
    PasteImage,
    Undo,
    ClosePin,
    TogglePin
}

public static class KeyMap
{
    public static readonly IReadOnlyList<(string Keys, string Description)> Shortcuts =
    [
        ("Enter", "send the message"),
        ("\\ + Enter, Shift+Enter, Alt+Enter", "new line"),
        ("Shift+Tab", "next session mode (Manual → Edit → Auto → Plan)"),
        ("Esc", "close a menu · twice: stop the answer"),
        ("Esc Esc", "clear the input"),
        ("Ctrl+C", "stop the answer · clear the input · twice to quit"),
        ("Ctrl+D", "quit (on an empty line, twice)"),
        ("Tab", "complete a command or its value"),
        ("↑ / ↓", "history (or move between lines)"),
        ("Ctrl+R", "search the history"),
        ("Ctrl+V, Alt+V", "paste an image from the clipboard"),
        ("Ctrl+A / Ctrl+E", "start / end of the line"),
        ("Alt+← / Alt+→, Ctrl+← / Ctrl+→", "word left / right"),
        ("Ctrl+W, Alt+Backspace", "delete the word before"),
        ("Ctrl+U / Ctrl+K", "delete to the start / end of the line"),
        ("Ctrl+_, Ctrl+-", "undo the last edit"),
        ("Ctrl+L", "clear the screen"),
        ("Ctrl+O", "show the last tool run in full · with /btw open: show all / less"),
        ("Ctrl+X", "close the /btw answer (it moves into the scrollback)"),
        ("Alt+Shift+1…9", "stop that sub-agent (numbers in the panel below the input)"),
        ("Alt+1…9", "open that sub-agent's live log in a new window"),
        ("?", "this help (on an empty line)")
    ];

    public static EditorAction Map(ConsoleKeyInfo key)
    {
        bool ctrl = key.Modifiers.HasFlag(ConsoleModifiers.Control);
        bool alt = key.Modifiers.HasFlag(ConsoleModifiers.Alt);
        bool shift = key.Modifiers.HasFlag(ConsoleModifiers.Shift);

        if (ctrl && alt && key.KeyChar >= ' ' && key.KeyChar != '\x7f')
        {
            return EditorAction.Insert;
        }

        if (key.KeyChar == '\x1f' || (ctrl && key.Key == ConsoleKey.OemMinus))
        {
            return EditorAction.Undo;
        }

        if (ControlLetter(key) is { } letter && !alt)
        {
            return letter switch
            {
                'A' => EditorAction.LineStart,
                'B' => EditorAction.Left,
                'C' => EditorAction.Cancel,
                'D' => EditorAction.EndOfInput,
                'E' => EditorAction.LineEnd,
                'F' => EditorAction.Right,
                'K' => EditorAction.DeleteToLineEnd,
                'L' => EditorAction.ClearScreen,
                'N' => EditorAction.Down,
                'O' => EditorAction.TogglePin,
                'P' => EditorAction.Up,
                'R' => EditorAction.HistorySearch,
                'U' => EditorAction.DeleteToLineStart,
                'V' => EditorAction.PasteImage,
                'W' => EditorAction.DeleteWordBefore,
                'X' => EditorAction.ClosePin,
                _ => EditorAction.None
            };
        }

        switch (key.Key)
        {
            case ConsoleKey.Enter:
                return shift || alt || ctrl ? EditorAction.NewLine : EditorAction.Submit;
            case ConsoleKey.Backspace:
                return alt || (ctrl && OperatingSystem.IsWindows()) ? EditorAction.DeleteWordBefore : EditorAction.Backspace;
            case ConsoleKey.Delete:
                return alt || ctrl ? EditorAction.DeleteWordAfter : EditorAction.Delete;
            case ConsoleKey.LeftArrow:
                return alt || ctrl ? EditorAction.WordLeft : EditorAction.Left;
            case ConsoleKey.RightArrow:
                return alt || ctrl ? EditorAction.WordRight : EditorAction.Right;
            case ConsoleKey.UpArrow:
                return EditorAction.Up;
            case ConsoleKey.DownArrow:
                return EditorAction.Down;
            case ConsoleKey.Home:
                return EditorAction.LineStart;
            case ConsoleKey.End:
                return EditorAction.LineEnd;
            case ConsoleKey.Tab:
                return shift ? EditorAction.CycleMode : EditorAction.Complete;
            case ConsoleKey.Escape:
                return EditorAction.Escape;
        }

        if (alt)
        {
            return char.ToLowerInvariant(key.KeyChar) switch
            {
                'b' => EditorAction.WordLeft,
                'f' => EditorAction.WordRight,
                'd' => EditorAction.DeleteWordAfter,
                'v' => EditorAction.PasteImage,
                '\x7f' or '\b' => EditorAction.DeleteWordBefore,
                '\r' or '\n' => EditorAction.NewLine,
                _ => EditorAction.None
            };
        }

        return key.KeyChar >= ' ' && key.KeyChar != '\x7f' ? EditorAction.Insert : EditorAction.None;
    }

    private static char? ControlLetter(ConsoleKeyInfo key)
    {
        if (key.KeyChar is >= '\x01' and <= '\x1a' && key.KeyChar is not ('\t' or '\r' or '\n' or '\b'))
        {
            return (char)('A' + key.KeyChar - 1);
        }
        if (key.Modifiers.HasFlag(ConsoleModifiers.Control) && key.Key is >= ConsoleKey.A and <= ConsoleKey.Z)
        {
            return (char)('A' + (key.Key - ConsoleKey.A));
        }
        return null;
    }
}
