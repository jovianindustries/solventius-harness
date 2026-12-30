using System.Text;

namespace SolventiusHarness.UI.LineEditor;

public class LineBuffer
{
    private const int UndoLimit = 100;

    private readonly StringBuilder _text = new();
    private readonly List<(string Text, int Cursor)> _undo = [];
    private int _mergeEnd = -1;

    public string Text => _text.ToString();
    public int Cursor { get; private set; }
    public int Length => _text.Length;
    public bool IsEmpty => _text.Length == 0;
    public bool IsMultiLine => Text.Contains('\n');

    public void Set(string text)
    {
        Save();
        _text.Clear().Append(text);
        Cursor = _text.Length;
    }

    public void Clear()
    {
        Set("");
    }

    public void Insert(string text, bool merge = false)
    {
        if (!merge || Cursor != _mergeEnd)
        {
            Save();
        }
        _text.Insert(Cursor, text);
        Cursor += text.Length;
        _mergeEnd = Cursor;
    }

    public void Replace(int start, string text)
    {
        Save();
        _text.Remove(start, Cursor - start).Insert(start, text);
        Cursor = start + text.Length;
    }

    public void ReplaceRange(int start, int end, string text)
    {
        Save();
        _text.Remove(start, end - start).Insert(start, text);
        int delta = text.Length - (end - start);
        if (Cursor >= end)
        {
            Cursor += delta;
        }
        else if (Cursor > start)
        {
            Cursor = start + text.Length;
        }
    }

    public void Backspace()
    {
        if (Cursor == 0)
        {
            return;
        }
        Save();

        int start = PreviousIndex(Cursor);
        _text.Remove(start, Cursor - start);
        Cursor = start;
    }

    public void Delete()
    {
        if (Cursor >= _text.Length)
        {
            return;
        }
        Save();

        _text.Remove(Cursor, NextIndex(Cursor) - Cursor);
    }

    public void Left()
    {
        Cursor = Cursor == 0 ? 0 : PreviousIndex(Cursor);
    }

    public void Right()
    {
        Cursor = Cursor >= _text.Length ? _text.Length : NextIndex(Cursor);
    }

    public void WordLeft()
    {
        Cursor = WordStartBefore(Cursor);
    }

    public void WordRight()
    {
        int i = Cursor;
        while (i < _text.Length && !IsWordChar(_text[i]))
        {
            i++;
        }
        while (i < _text.Length && IsWordChar(_text[i]))
        {
            i++;
        }
        Cursor = i;
    }

    public void LineStart()
    {
        Cursor = LineStartOf(Cursor);
    }

    public void LineEnd()
    {
        Cursor = LineEndOf(Cursor);
    }

    public void DeleteWordBefore()
    {
        int start = WordStartBefore(Cursor);
        if (start == Cursor)
        {
            return;
        }
        Save();
        _text.Remove(start, Cursor - start);
        Cursor = start;
    }

    public void DeleteWordAfter()
    {
        int start = Cursor;
        WordRight();
        if (Cursor == start)
        {
            return;
        }
        int end = Cursor;
        Cursor = start;
        Save();
        _text.Remove(start, end - start);
    }

    public void DeleteToLineStart()
    {
        int start = LineStartOf(Cursor);
        if (start == Cursor && start > 0)
        {
            start--;
        }
        if (start == Cursor)
        {
            return;
        }
        Save();
        _text.Remove(start, Cursor - start);
        Cursor = start;
    }

    public void DeleteToLineEnd()
    {
        int end = LineEndOf(Cursor);
        if (end == Cursor && end < _text.Length)
        {
            end++;
        }
        if (end == Cursor)
        {
            return;
        }
        Save();
        _text.Remove(Cursor, end - Cursor);
    }

    public bool Up()
    {
        int start = LineStartOf(Cursor);
        if (start == 0)
        {
            return false;
        }

        int column = Cursor - start;
        int previousStart = LineStartOf(start - 1);
        Cursor = AlignSurrogate(Math.Min(previousStart + column, start - 1));
        return true;
    }

    public bool Down()
    {
        int end = LineEndOf(Cursor);
        if (end >= _text.Length)
        {
            return false;
        }

        int column = Cursor - LineStartOf(Cursor);
        int nextStart = end + 1;
        Cursor = AlignSurrogate(Math.Min(nextStart + column, LineEndOf(nextStart)));
        return true;
    }

    private int AlignSurrogate(int index)
    {
        return index > 0 && index < _text.Length && char.IsLowSurrogate(_text[index]) && char.IsHighSurrogate(_text[index - 1]) ? index - 1 : index;
    }

    public bool Undo()
    {
        var text = Text;
        while (_undo.Count > 0)
        {
            var (previous, cursor) = _undo[^1];
            _undo.RemoveAt(_undo.Count - 1);
            if (previous != text)
            {
                _text.Clear().Append(previous);
                Cursor = cursor;
                _mergeEnd = -1;
                return true;
            }
        }
        return false;
    }

    public void ClearUndo()
    {
        _undo.Clear();
        _mergeEnd = -1;
    }

    public string TextBeforeCursor()
    {
        return _text.ToString(0, Cursor);
    }

    private void Save()
    {
        _undo.Add((Text, Cursor));
        if (_undo.Count > UndoLimit)
        {
            _undo.RemoveAt(0);
        }
        _mergeEnd = -1;
    }

    private int LineStartOf(int index)
    {
        int i = index;
        while (i > 0 && _text[i - 1] != '\n')
        {
            i--;
        }
        return i;
    }

    private int LineEndOf(int index)
    {
        int i = index;
        while (i < _text.Length && _text[i] != '\n')
        {
            i++;
        }
        return i;
    }

    private int WordStartBefore(int index)
    {
        int i = index;
        while (i > 0 && !IsWordChar(_text[i - 1]))
        {
            i--;
        }
        while (i > 0 && IsWordChar(_text[i - 1]))
        {
            i--;
        }
        return i;
    }

    private int PreviousIndex(int index)
    {
        return index >= 2 && char.IsLowSurrogate(_text[index - 1]) && char.IsHighSurrogate(_text[index - 2]) ? index - 2 : index - 1;
    }

    private int NextIndex(int index)
    {
        return index + 1 < _text.Length && char.IsHighSurrogate(_text[index]) && char.IsLowSurrogate(_text[index + 1]) ? index + 2 : index + 1;
    }

    private static bool IsWordChar(char c)
    {
        return char.IsLetterOrDigit(c) || c == '_';
    }
}
