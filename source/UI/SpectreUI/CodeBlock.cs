using Spectre.Console;
using Spectre.Console.Rendering;

namespace SolventiusHarness.UI
{
    public sealed class CodeBlock : IRenderable
    {
        private const int NoWrapWidth = 1_000_000;

        private readonly string _header;
        private readonly IReadOnlyList<string> _lines;

        public CodeBlock(string code, string? language)
        {
            var name = Core.TerminalText.Visible(language?.Trim() ?? "");
            _header = name.Length > 0 ? $"[{UiTheme.CodePanelHeader}]{Markup.Escape(name)}[/]" : "";
            _lines = SyntaxHighlighter.HighlightLines(code.Replace("\r\n", "\n").TrimEnd('\n'), name);
        }

        public CodeBlock(IReadOnlyList<string> markupLines, string headerMarkup)
        {
            _header = headerMarkup;
            _lines = markupLines;
        }

        public Measurement Measure(RenderOptions options, int maxWidth)
        {
            return new Measurement(maxWidth, maxWidth);
        }

        public IEnumerable<Segment> Render(RenderOptions options, int maxWidth)
        {
            var top = _header.Length > 0
                ? new Rule(_header) { Justification = Justify.Left }
                : new Rule();
            top.Style = new Style(UiTheme.CodePanelBorder);
            foreach (var segment in ((IRenderable)top).Render(options, maxWidth))
            {
                yield return segment;
            }
            foreach (var line in _lines)
            {
                foreach (var segment in ((IRenderable)new Markup(line)).Render(options, NoWrapWidth))
                {
                    if (!segment.IsLineBreak)
                    {
                        yield return segment;
                    }
                }
                yield return Segment.LineBreak;
            }
            foreach (var segment in ((IRenderable)new Rule { Style = new Style(UiTheme.CodePanelBorder) }).Render(options, maxWidth))
            {
                yield return segment;
            }
        }
    }
}
