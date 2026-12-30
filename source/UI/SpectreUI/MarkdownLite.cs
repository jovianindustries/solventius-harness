using System.Text.RegularExpressions;

using Spectre.Console;
using Spectre.Console.Rendering;

namespace SolventiusHarness.UI
{
    public static class MarkdownLite
    {
        private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(250);
        private static readonly Regex Fence = new(@"^\s*(`{3,}|~{3,})(.*)$", RegexOptions.Compiled, RegexTimeout);
        private static readonly Regex Heading = new(@"^(#{1,6})\s+(.*)$", RegexOptions.Compiled, RegexTimeout);
        private static readonly Regex UnorderedList = new(@"^(\s*)[-*+]\s+(.*)$", RegexOptions.Compiled, RegexTimeout);
        private static readonly Regex OrderedList = new(@"^(\s*)(\d+)[.)]\s+(.*)$", RegexOptions.Compiled, RegexTimeout);
        private static readonly Regex Quote = new(@"^>\s?(.*)$", RegexOptions.Compiled, RegexTimeout);
        private static readonly Regex Rule = new(@"^\s*(-{3,}|\*{3,}|_{3,})\s*$", RegexOptions.Compiled, RegexTimeout);
        private static readonly Regex TableSeparator = new(@"^\s*:?-{1,}:?\s*$", RegexOptions.Compiled, RegexTimeout);
        private static readonly Regex InlineCode = new(@"`([^`]+)`", RegexOptions.Compiled, RegexTimeout);
        private static readonly Regex Slot = new(@"\u0001(\d+)\u0002", RegexOptions.Compiled, RegexTimeout);
        private static readonly Regex Bold = new(@"\*\*(?!\s)(.+?)(?<!\s)\*\*|(?<!\w)__(?!\s)(.+?)(?<!\s)__(?!\w)", RegexOptions.Compiled, RegexTimeout);
        private static readonly Regex Italic = new(@"(?<!\*)\*(?![\s*])([^*]+?)(?<!\s)\*(?!\*)|(?<!\w)_(?![\s_])([^_]+?)(?<!\s)_(?!\w)", RegexOptions.Compiled, RegexTimeout);
        private static readonly Regex Link = new(@"\[([^\[\]]+)\]\((\S+?)\)", RegexOptions.Compiled, RegexTimeout);

        public static IReadOnlyList<IRenderable> Render(string markdown)
        {
            var blocks = new List<IRenderable>();
            var lines = Core.TerminalText.Visible(markdown).Replace("\r\n", "\n").Split('\n');

            var buffer = new List<string>();
            var markers = new List<string>();
            string bufferKind = "";

            void FlushBuffer()
            {
                if (buffer.Count == 0)
                {
                    return;
                }

                if (bufferKind == "table")
                {
                    var rows = buffer.ToList();
                    buffer.Clear();
                    bufferKind = "";
                    FlushTable(rows);
                    return;
                }

                if (markers.Count == buffer.Count)
                {
                    blocks.Add(new Rows(buffer.Select((text, i) => HangingIndent(markers[i], text))));
                }
                else
                {
                    blocks.Add(new Markup(string.Join("\n", buffer)));
                }
                buffer.Clear();
                markers.Clear();
                bufferKind = "";
            }

            void BeginBuffer(string kind)
            {
                if (bufferKind != kind)
                {
                    FlushBuffer();
                    bufferKind = kind;
                }
            }

            bool inCode = false;
            char fenceChar = '\0';
            int fenceLength = 0;
            var code = new List<string>();
            var codeLang = "";

            void CloseCode()
            {
                blocks.Add(new CodeBlock(string.Join("\n", code), codeLang));
                code.Clear();
                codeLang = "";
            }

            void FlushTable(List<string> rows)
            {
                var parsed = new List<string[]>();
                foreach (var row in rows)
                {
                    var trimmed = row.Trim();
                    if (trimmed.StartsWith('|'))
                    {
                        trimmed = trimmed[1..];
                    }
                    if (trimmed.EndsWith('|'))
                    {
                        trimmed = trimmed[..^1];
                    }

                    var cells = trimmed.Split('|').Select(c => c.Trim()).ToArray();
                    if (cells.All(c => TableSeparator.IsMatch(c)))
                    {
                        continue;
                    }
                    parsed.Add(cells);
                }

                if (parsed.Count == 0)
                {
                    return;
                }

                var columns = Math.Max(parsed.Max(r => r.Length), 1);
                var table = new Table().Border(TableBorder.Minimal).BorderStyle(new Style(Color.Grey));
                for (var i = 0; i < columns; i++)
                {
                    var header = i < parsed[0].Length && parsed[0][i].Length > 0 ? $"[bold]{Inline(parsed[0][i])}[/]" : "";
                    table.AddColumn(new TableColumn(new Markup(header)));
                }

                foreach (var cells in parsed.Skip(1))
                {
                    table.AddRow(Enumerable.Range(0, columns).Select(i => new Markup(i < cells.Length ? Inline(cells[i]) : "")));
                }

                blocks.Add(table);
            }

            foreach (var raw in lines)
            {
                var line = raw.TrimEnd();

                var fence = Fence.Match(line);
                if (fence.Success)
                {
                    string marker = fence.Groups[1].Value;
                    string rest = fence.Groups[2].Value;
                    if (!inCode)
                    {
                        if (marker[0] != '`' || !rest.Contains('`'))
                        {
                            FlushBuffer();
                            inCode = true;
                            fenceChar = marker[0];
                            fenceLength = marker.Length;
                            codeLang = rest.Trim();
                            continue;
                        }
                    }
                    else if (marker[0] == fenceChar && marker.Length >= fenceLength && string.IsNullOrWhiteSpace(rest))
                    {
                        inCode = false;
                        fenceChar = '\0';
                        fenceLength = 0;
                        CloseCode();
                        continue;
                    }
                }

                if (inCode)
                {
                    code.Add(line);
                    continue;
                }

                if (line.Trim().StartsWith('|') && line.TrimEnd().EndsWith('|') && line.Trim().Length > 1)
                {
                    if (bufferKind != "table")
                    {
                        FlushBuffer();
                        bufferKind = "table";
                    }

                    buffer.Add(line);
                    continue;
                }
                if (bufferKind == "table")
                {
                    FlushBuffer();
                    bufferKind = "";
                }

                if (line.Trim().Length == 0)
                {
                    FlushBuffer();
                    continue;
                }

                var rule = Rule.Match(line);
                if (rule.Success)
                {
                    FlushBuffer();
                    blocks.Add(new Markup($"[{UiTheme.Rule}]{new string(UiTheme.RuleChar, UiTheme.RuleWidth)}[/]"));
                    continue;
                }

                var heading = Heading.Match(line);
                if (heading.Success)
                {
                    FlushBuffer();
                    var level = heading.Groups[1].Value.Length;
                    var text = Inline(heading.Groups[2].Value.Trim());
                    if (level == 1)
                    {
                        blocks.Add(new Markup($"[bold]{text}[/]\n[{UiTheme.H1Underline}]{new string(UiTheme.H1UnderlineChar, UiTheme.H1UnderlineWidth)}[/]"));
                    }
                    else if (level == 2)
                    {
                        blocks.Add(new Markup($"[bold]{text}[/]"));
                    }
                    else
                    {
                        blocks.Add(new Markup($"[{UiTheme.H3Heading} bold]{text}[/]"));
                    }
                    continue;
                }

                var ul = UnorderedList.Match(line);
                if (ul.Success)
                {
                    BeginBuffer("list");
                    markers.Add($"[{UiTheme.ListMarker}]{ul.Groups[1].Value}•[/]");
                    buffer.Add(Inline(ul.Groups[2].Value));
                    continue;
                }

                var ol = OrderedList.Match(line);
                if (ol.Success)
                {
                    BeginBuffer("list");
                    markers.Add($"[{UiTheme.ListMarker}]{ol.Groups[1].Value}{ol.Groups[2].Value}.[/]");
                    buffer.Add(Inline(ol.Groups[3].Value));
                    continue;
                }

                var quote = Quote.Match(line);
                if (quote.Success)
                {
                    BeginBuffer("quote");
                    markers.Add($"[{UiTheme.Quote}]>[/]");
                    buffer.Add(Inline(quote.Groups[1].Value));
                    continue;
                }

                BeginBuffer("");
                buffer.Add(Inline(line));
            }

            if (inCode)
            {
                CloseCode();
            }

            FlushBuffer();

            return blocks;
        }
        
        private static Grid HangingIndent(string marker, string markup)
        {
            var grid = new Grid();
            grid.AddColumn(new GridColumn().NoWrap().Padding(0, 0, 1, 0));
            grid.AddColumn(new GridColumn().Padding(0, 0, 0, 0));
            grid.AddRow(new Markup(marker), new Markup(markup));
            return grid;
        }

        private static string Inline(string line)
        {
            try
            {
                var slots = new List<string>();
                string text = InlineCode.Replace(line.Replace("\u0001", "").Replace("\u0002", ""), m =>
                {
                    slots.Add($"[{UiTheme.InlineCode}]{Markup.Escape(m.Groups[1].Value)}[/]");
                    return $"\u0001{slots.Count - 1}\u0002";
                });
                text = Link.Replace(text, m =>
                {
                    string label = Emphasis(m.Groups[1].Value);
                    string url = Markup.Escape(m.Groups[2].Value);
                    slots.Add($"[{UiTheme.Link}]{label}[/] ({url})");
                    return $"\u0001{slots.Count - 1}\u0002";
                });
                text = Emphasis(text);
                while (text.Contains('\u0001'))
                {
                    string next = Slot.Replace(text, m => slots[int.Parse(m.Groups[1].Value)]);
                    if (next == text)
                    {
                        break;
                    }
                    text = next;
                }
                return text;
            }
            catch (RegexMatchTimeoutException)
            {
                return Markup.Escape(line);
            }
        }

        private static string Emphasis(string text)
        {
            var s = Markup.Escape(text);
            s = Bold.Replace(s, m => $"[bold]{First(m.Groups[1], m.Groups[2])}[/]");
            s = Italic.Replace(s, m => $"[italic]{First(m.Groups[1], m.Groups[2])}[/]");
            return s;
        }

        private static string First(Group a, Group b)
        {
            return a.Success ? a.Value : b.Value;
        }
    }
}

