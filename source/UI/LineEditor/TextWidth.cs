using System.Globalization;
using System.Text;

namespace SolventiusHarness.UI.LineEditor;

public static class TextWidth
{
    public const int TabWidth = 4;

    public static int Of(Rune rune)
    {
        int value = rune.Value;
        if (value == '\t')
        {
            return TabWidth;
        }
        if (Rune.IsControl(rune))
        {
            return 0;
        }

        var category = Rune.GetUnicodeCategory(rune);
        if (category is UnicodeCategory.NonSpacingMark or UnicodeCategory.EnclosingMark or UnicodeCategory.Format)
        {
            return 0;
        }
        if (value is >= 0xFE00 and <= 0xFE0F or >= 0x1F3FB and <= 0x1F3FF)
        {
            return 0;
        }
        return IsWide(value) ? 2 : 1;
    }

    public static int Of(string text)
    {
        int width = 0;
        var elements = StringInfo.GetTextElementEnumerator(text);
        while (elements.MoveNext())
        {
            width += ElementWidth(elements.GetTextElement());
        }
        return width;
    }

    private static int ElementWidth(string element)
    {
        if (element.Contains('\u200D'))
        {
            int max = 0;
            foreach (var rune in element.EnumerateRunes())
            {
                int w = Of(rune);
                if (w > max)
                {
                    max = w;
                }
            }
            return max;
        }
        int width = 0;
        foreach (var rune in element.EnumerateRunes())
        {
            width += Of(rune);
        }
        return width;
    }

    public static string Printable(string text)
    {
        if (!text.Any(c => c == '\t' || char.IsControl(c)))
        {
            return text;
        }
        var clean = new StringBuilder(text.Length);
        foreach (char c in text)
        {
            if (c == '\t')
            {
                clean.Append(' ', TabWidth);
            }
            else if (!char.IsControl(c))
            {
                clean.Append(c);
            }
        }
        return clean.ToString();
    }

    public static string Truncate(string text, int maxWidth)
    {
        if (maxWidth <= 0)
        {
            return "";
        }
        text = Printable(text);
        if (Of(text) <= maxWidth)
        {
            return text;
        }

        var result = new StringBuilder();
        int width = 0;
        var elements = StringInfo.GetTextElementEnumerator(text);
        while (elements.MoveNext())
        {
            string element = elements.GetTextElement();
            int w = ElementWidth(element);
            if (width + w > maxWidth - 1)
            {
                break;
            }
            result.Append(element);
            width += w;
        }
        return result.Append('…').ToString();
    }

    private static bool IsWide(int value)
    {
        return value is >= 0x1100 and <= 0x115F
            or 0x231A or 0x231B or >= 0x23E9 and <= 0x23EC or 0x23F0 or 0x23F3 or 0x25FD or 0x25FE
            or 0x2614 or 0x2615 or >= 0x2648 and <= 0x2653 or 0x267F or 0x2693 or 0x26A1 or 0x26AA or 0x26AB
            or 0x26BD or 0x26BE or 0x26C4 or 0x26C5 or 0x26CE or 0x26D4 or 0x26EA or 0x26F2 or 0x26F3 or 0x26F5
            or 0x26FA or 0x26FD or 0x2705 or 0x270A or 0x270B or 0x2728 or 0x274C or 0x274E or >= 0x2753 and <= 0x2755
            or 0x2757 or >= 0x2795 and <= 0x2797 or 0x27B0 or 0x27BF or 0x2B1B or 0x2B1C or 0x2B50 or 0x2B55
            or >= 0x2E80 and <= 0x303E
            or >= 0x3041 and <= 0x33FF
            or >= 0x3400 and <= 0x4DBF
            or >= 0x4E00 and <= 0x9FFF
            or >= 0xA000 and <= 0xA4CF
            or >= 0xAC00 and <= 0xD7A3
            or >= 0xF900 and <= 0xFAFF
            or >= 0xFE30 and <= 0xFE4F
            or >= 0xFF00 and <= 0xFF60
            or >= 0xFFE0 and <= 0xFFE6
            or 0x1F004 or 0x1F0CF or 0x1F18E or >= 0x1F191 and <= 0x1F19A or >= 0x1F200 and <= 0x1F251
            or >= 0x1F300 and <= 0x1F64F
            or >= 0x1F7E0 and <= 0x1F7EB
            or >= 0x1FA70 and <= 0x1FAFF
            or >= 0x1F900 and <= 0x1F9FF
            or >= 0x1F680 and <= 0x1F6FF
            or >= 0x20000 and <= 0x3FFFD;
    }
}
