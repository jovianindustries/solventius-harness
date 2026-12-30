namespace SolventiusHarness.UI.LineEditor;

public interface ITerminal
{
    int Width { get; }
    int Height { get; }
    bool KeyAvailable { get; }
    bool InPaste { get; }
    ConsoleKeyInfo ReadKey();
    void Write(string text);
}

public class ConsoleTerminal : ITerminal
{
    private const int EscapeWaitMs = 30;

    private readonly Queue<ConsoleKeyInfo> _pending = new();

    public int Width
    {
        get
        {
            try
            {
                return Console.WindowWidth > 0 ? Console.WindowWidth : 80;
            }
            catch (IOException)
            {
                return 80;
            }
        }
    }

    public int Height
    {
        get
        {
            try
            {
                return Console.WindowHeight > 0 ? Console.WindowHeight : 24;
            }
            catch (IOException)
            {
                return 24;
            }
        }
    }

    public bool KeyAvailable => _pending.Count > 0 || Console.KeyAvailable;

    public bool InPaste { get; private set; }

    public void Write(string text)
    {
        Console.Out.Write(text);
        Console.Out.Flush();
    }

    public ConsoleKeyInfo ReadKey()
    {
        if (_pending.Count > 0)
        {
            return _pending.Dequeue();
        }

        var key = Console.ReadKey(true);
        if (key.Key != ConsoleKey.Escape || !WaitForKey())
        {
            return key;
        }

        var next = Console.ReadKey(true);
        if (next.Key == ConsoleKey.Escape)
        {
            _pending.Enqueue(next);
            return key;
        }
        if (next.KeyChar is '[' or 'O')
        {
            return ReadSequence(next.KeyChar);
        }
        return new ConsoleKeyInfo(next.KeyChar, next.Key, next.Modifiers.HasFlag(ConsoleModifiers.Shift), true, next.Modifiers.HasFlag(ConsoleModifiers.Control));
    }

    private ConsoleKeyInfo ReadSequence(char introducer)
    {
        var body = "";
        int seen = 0;
        while (WaitForKey())
        {
            var c = Console.ReadKey(true).KeyChar;
            if (c is >= '@' and <= '~' && !(introducer == '[' && seen == 0 && c == '['))
            {
                if (seen > 16)
                {
                    return default;
                }
                if (EscapeSequence.PasteMarker(introducer, body, c) is { } start)
                {
                    InPaste = start;
                    return default;
                }
                return EscapeSequence.Decode(introducer, body, c);
            }
            seen++;
            if (seen <= 16)
            {
                body += c;
            }
            if (seen >= 256)
            {
                break;
            }
        }
        return default;
    }

    private static bool WaitForKey()
    {
        for (int waited = 0; waited < EscapeWaitMs; waited += 5)
        {
            if (Console.KeyAvailable)
            {
                return true;
            }
            Thread.Sleep(5);
        }
        return Console.KeyAvailable;
    }
}

public static class EscapeSequence
{
    public static bool? PasteMarker(char introducer, string parameters, char final)
    {
        if (introducer != '[' || final != '~')
        {
            return null;
        }
        return parameters switch
        {
            "200" => true,
            "201" => false,
            _ => null
        };
    }

    public static ConsoleKeyInfo Decode(char introducer, string parameters, char final)
    {
        var parts = parameters.Split(';');
        int modifier = parts.Length > 1 && int.TryParse(parts[1], out var m) ? m - 1 : 0;
        bool shift = (modifier & 1) != 0;
        bool alt = (modifier & 2) != 0;
        bool ctrl = (modifier & 4) != 0;
        int first = int.TryParse(parts[0], out var f) ? f : 0;

        ConsoleKey? key = final switch
        {
            'A' => ConsoleKey.UpArrow,
            'B' => ConsoleKey.DownArrow,
            'C' => ConsoleKey.RightArrow,
            'D' => ConsoleKey.LeftArrow,
            'H' => ConsoleKey.Home,
            'F' => ConsoleKey.End,
            'Z' => ConsoleKey.Tab,
            '~' => first switch
            {
                1 or 7 => ConsoleKey.Home,
                3 => ConsoleKey.Delete,
                4 or 8 => ConsoleKey.End,
                _ => null
            },
            'u' => first switch
            {
                13 => ConsoleKey.Enter,
                9 => ConsoleKey.Tab,
                127 => ConsoleKey.Backspace,
                27 => ConsoleKey.Escape,
                _ => null
            },
            _ => null
        };
        if (key is null)
        {
            return default;
        }
        if (final == 'Z')
        {
            shift = true;
        }

        var keyChar = key switch
        {
            ConsoleKey.Enter => '\r',
            ConsoleKey.Tab => '\t',
            ConsoleKey.Backspace => '\x7f',
            ConsoleKey.Escape => '\e',
            _ => '\0'
        };
        return new ConsoleKeyInfo(keyChar, key.Value, shift, alt, ctrl);
    }
}
