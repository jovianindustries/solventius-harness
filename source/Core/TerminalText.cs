using System.Text;

namespace SolventiusHarness.Core;

public static class TerminalText
{
    public static string Visible(string text)
    {
        if (!text.Any(c => IsControl(c) || IsBidi(c)))
        {
            return text;
        }
        var clean = new StringBuilder(text.Length);
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n')
            {
                clean.Append(c);
            }
            else if (IsBidi(c))
            {
                clean.Append($"[U+{(int)c:X4}]");
            }
            else if (!IsControl(c))
            {
                clean.Append(c);
            }
            else
            {
                clean.Append(c < 0x20 ? (char)(0x2400 + c) : c == 0x7F ? '␡' : '�');
            }
        }
        return clean.ToString();
    }

    private static bool IsBidi(char c)
    {
        return c is >= '‪' and <= '‮' or >= '⁦' and <= '⁩' or '‎' or '‏' or '؜';
    }

    private static bool IsControl(char c)
    {
        return c is not ('\n' or '\t') && (c < 0x20 || c is >= (char)0x7F and <= (char)0x9F);
    }
}
