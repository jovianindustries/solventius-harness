using Spectre.Console;

namespace SolventiusHarness.UI;

public static class AnsiColor
{
    public const string Reset = "\e[0m";

    public static string Fg(string color)
    {
        var c = Style.Parse(color).Foreground;
        return $"\e[38;5;{16 + 36 * Level(c.R) + 6 * Level(c.G) + Level(c.B)}m";
    }

    private static int Level(byte value)
    {
        return value < 48 ? 0 : value < 115 ? 1 : (value - 35) / 40;
    }
}
