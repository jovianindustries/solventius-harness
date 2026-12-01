using System.Net;
using System.Text;

namespace SolventiusHarness.Tools;

public static class HtmlToText
{
    private static readonly HashSet<string> Skipped = new(StringComparer.Ordinal)
    {
        "script", "style", "noscript", "svg", "head", "nav", "footer", "template"
    };

    private static readonly HashSet<string> Blocks = new(StringComparer.Ordinal)
    {
        "p", "div", "section", "article", "main", "header", "aside", "blockquote", "pre", "ul", "ol", "dl", "dt", "dd", "table", "tr", "hr", "figure", "figcaption", "form"
    };

    public static string Convert(string html, Uri? baseUrl = null)
    {
        var output = new StringBuilder();
        string? link = null;
        int preDepth = 0;
        int position = 0;

        while (position < html.Length)
        {
            int open = html.IndexOf('<', position);
            if (open < 0)
            {
                AppendText(output, html[position..], preDepth > 0);
                break;
            }
            AppendText(output, html[position..open], preDepth > 0);

            if (string.CompareOrdinal(html, open, "<!--", 0, 4) == 0)
            {
                int end = html.IndexOf("-->", open + 4, StringComparison.Ordinal);
                position = end < 0 ? html.Length : end + 3;
                continue;
            }

            char next = open + 1 < html.Length ? html[open + 1] : ' ';
            if (!char.IsAsciiLetter(next) && next is not ('/' or '!' or '?'))
            {
                output.Append('<');
                position = open + 1;
                continue;
            }

            int close = FindTagEnd(html, open + 1);
            if (close < 0)
            {
                close = html.IndexOf('>', open + 1);
            }
            if (close < 0)
            {
                break;
            }
            string tag = html[(open + 1)..close];
            position = close + 1;

            bool closing = tag.StartsWith('/');
            string name = TagName(closing ? tag[1..] : tag);

            if (!closing && Skipped.Contains(name) && !tag.EndsWith('/'))
            {
                position = name == "head" ? SkipHead(html, position) : SkipElement(html, name, position);
                continue;
            }

            switch (name)
            {
                case "h1" or "h2" or "h3" or "h4" or "h5" or "h6":
                    NewLine(output, 2);
                    if (!closing)
                    {
                        output.Append('#', name[1] - '0').Append(' ');
                    }
                    break;
                case "li":
                    NewLine(output, 1);
                    if (!closing)
                    {
                        output.Append("- ");
                    }
                    break;
                case "br":
                    output.Append('\n');
                    break;
                case "td" or "th":
                    output.Append(' ');
                    break;
                case "a" when !closing:
                    link = LinkTarget(tag, baseUrl);
                    break;
                case "a":
                    if (link is not null)
                    {
                        output.Append(" (").Append(link).Append(')');
                        link = null;
                    }
                    break;
                default:
                    if (Blocks.Contains(name))
                    {
                        NewLine(output, name is "p" or "pre" or "blockquote" or "table" ? 2 : 1);
                    }
                    break;
            }

            if (name == "pre")
            {
                preDepth = closing ? Math.Max(0, preDepth - 1) : preDepth + 1;
            }
        }

        return Tidy(output.ToString());
    }

    private static int SkipElement(string html, string name, int position)
    {
        int end = html.IndexOf("</" + name, position, StringComparison.OrdinalIgnoreCase);
        int close = end < 0 ? -1 : html.IndexOf('>', end);
        return close < 0 ? html.Length : close + 1;
    }

    private static int SkipHead(string html, int position)
    {
        while (position < html.Length)
        {
            int open = html.IndexOf('<', position);
            if (open < 0)
            {
                break;
            }
            if (string.CompareOrdinal(html, open, "<!--", 0, 4) == 0)
            {
                int end = html.IndexOf("-->", open + 4, StringComparison.Ordinal);
                position = end < 0 ? html.Length : end + 3;
                continue;
            }

            int close = FindTagEnd(html, open + 1);
            if (close < 0)
            {
                close = html.IndexOf('>', open + 1);
            }
            if (close < 0)
            {
                break;
            }
            string tag = html[(open + 1)..close];
            position = close + 1;

            if (tag.StartsWith('/'))
            {
                if (TagName(tag[1..]) == "head")
                {
                    return position;
                }
                continue;
            }

            string name = TagName(tag);
            if (name is "script" or "style" or "title" or "noscript" or "template")
            {
                position = tag.EndsWith('/') ? position : SkipElement(html, name, position);
            }
            else if (name is not ("" or "meta" or "link" or "base"))
            {
                return open;
            }
        }
        return html.Length;
    }

    private static int FindTagEnd(string html, int start)
    {
        char quote = '\0';
        bool afterEquals = false;
        for (int i = start; i < html.Length; i++)
        {
            char c = html[i];
            if (quote != '\0')
            {
                if (c == quote)
                {
                    quote = '\0';
                }
                continue;
            }
            if (c == '>')
            {
                return i;
            }
            if (afterEquals && c is '"' or '\'')
            {
                quote = c;
            }
            if (!char.IsWhiteSpace(c))
            {
                afterEquals = c == '=';
            }
        }
        return -1;
    }

    private static string TagName(string tag)
    {
        int length = 0;
        while (length < tag.Length && char.IsAsciiLetterOrDigit(tag[length]))
        {
            length++;
        }
        return tag[..length].ToLowerInvariant();
    }

    private static string? LinkTarget(string tag, Uri? baseUrl)
    {
        if (Attribute(tag, "href") is not { Length: > 0 } href || href.StartsWith('#'))
        {
            return null;
        }
        if (Uri.TryCreate(href, UriKind.Absolute, out var absolute) && !href.StartsWith('/'))
        {
            return absolute.Scheme is "http" or "https" ? absolute.ToString() : null;
        }
        if (baseUrl is null)
        {
            return href;
        }
        return Uri.TryCreate(baseUrl, href, out var resolved) && resolved.Scheme is "http" or "https" ? resolved.ToString() : null;
    }

    private static string? Attribute(string tag, string name)
    {
        int position = 0;
        while (position < tag.Length)
        {
            int found = tag.IndexOf(name, position, StringComparison.OrdinalIgnoreCase);
            if (found < 0)
            {
                return null;
            }
            position = found + name.Length;
            if (found == 0 || !char.IsWhiteSpace(tag[found - 1]))
            {
                continue;
            }

            int value = position;
            while (value < tag.Length && char.IsWhiteSpace(tag[value]))
            {
                value++;
            }
            if (value >= tag.Length || tag[value] != '=')
            {
                continue;
            }
            value++;
            while (value < tag.Length && char.IsWhiteSpace(tag[value]))
            {
                value++;
            }
            if (value >= tag.Length)
            {
                return null;
            }

            int end;
            if (tag[value] is '"' or '\'')
            {
                char quote = tag[value];
                value++;
                end = tag.IndexOf(quote, value);
                end = end < 0 ? tag.Length : end;
            }
            else
            {
                end = value;
                while (end < tag.Length && !char.IsWhiteSpace(tag[end]))
                {
                    end++;
                }
            }
            return WebUtility.HtmlDecode(tag[value..end]).Trim();
        }
        return null;
    }

    private static void AppendText(StringBuilder output, string text, bool preformatted)
    {
        if (text.Length == 0)
        {
            return;
        }

        string decoded = WebUtility.HtmlDecode(text).Replace(' ', ' ');
        if (preformatted)
        {
            output.Append(decoded.Replace("\r\n", "\n"));
            return;
        }

        foreach (char c in decoded)
        {
            if (!char.IsWhiteSpace(c))
            {
                output.Append(c);
            }
            else if (output.Length > 0 && !char.IsWhiteSpace(output[^1]))
            {
                output.Append(' ');
            }
        }
    }

    private static void NewLine(StringBuilder output, int count)
    {
        while (output.Length > 0 && output[^1] == ' ')
        {
            output.Length--;
        }
        int existing = 0;
        while (existing < output.Length && output[output.Length - 1 - existing] == '\n')
        {
            existing++;
        }
        if (output.Length > 0 && existing < count)
        {
            output.Append('\n', count - existing);
        }
    }

    private static string Tidy(string text)
    {
        var lines = new List<string>();
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.TrimEnd();
            if (line.Length > 0 || (lines.Count > 0 && lines[^1].Length > 0))
            {
                lines.Add(line);
            }
        }
        return string.Join("\n", lines).TrimEnd();
    }
}
