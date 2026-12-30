using System.Text;
using System.Text.RegularExpressions;

using Spectre.Console;

namespace SolventiusHarness.UI
{
    public static class SyntaxHighlighter
    {
        private enum Family
        {
            None,
            CLike,
            Python,
            Shell,
            PowerShell,
            Json,
            Yaml,
            Xml,
            Css,
            Sql,
            Diff,
        }

        private static readonly Dictionary<string, Family> Aliases = new(StringComparer.OrdinalIgnoreCase)
        {
            ["cs"] = Family.CLike, ["csharp"] = Family.CLike, ["c#"] = Family.CLike, ["csx"] = Family.CLike,
            ["js"] = Family.CLike, ["javascript"] = Family.CLike, ["mjs"] = Family.CLike, ["jsx"] = Family.CLike,
            ["ts"] = Family.CLike, ["typescript"] = Family.CLike, ["tsx"] = Family.CLike,
            ["java"] = Family.CLike, ["kt"] = Family.CLike, ["kotlin"] = Family.CLike,
            ["c"] = Family.CLike, ["h"] = Family.CLike, ["cpp"] = Family.CLike, ["c++"] = Family.CLike, ["hpp"] = Family.CLike,
            ["go"] = Family.CLike, ["rs"] = Family.CLike, ["rust"] = Family.CLike, ["swift"] = Family.CLike,
            ["dart"] = Family.CLike, ["php"] = Family.CLike, ["glsl"] = Family.CLike, ["hlsl"] = Family.CLike, ["shader"] = Family.CLike,
            ["py"] = Family.Python, ["python"] = Family.Python,
            ["sh"] = Family.Shell, ["bash"] = Family.Shell, ["shell"] = Family.Shell, ["zsh"] = Family.Shell, ["console"] = Family.Shell,
            ["ps1"] = Family.PowerShell, ["powershell"] = Family.PowerShell, ["pwsh"] = Family.PowerShell,
            ["json"] = Family.Json, ["jsonc"] = Family.Json,
            ["yml"] = Family.Yaml, ["yaml"] = Family.Yaml, ["toml"] = Family.Yaml, ["ini"] = Family.Yaml,
            ["xml"] = Family.Xml, ["csproj"] = Family.Xml, ["html"] = Family.Xml, ["htm"] = Family.Xml, ["svg"] = Family.Xml, ["xaml"] = Family.Xml,
            ["css"] = Family.Css, ["scss"] = Family.Css,
            ["sql"] = Family.Sql,
            ["diff"] = Family.Diff, ["patch"] = Family.Diff,
        };

        private static readonly Dictionary<Family, Regex> Lexers = new()
        {
            [Family.CLike] = Lexer(
                @"//[^\n]*|/\*[\s\S]*?(?:\*/|$)",
                @"@""(?:[^""]|"""")*""|\$?""(?:\\.|[^""\\\n])*""|'(?:\\.|[^'\\\n])*'|`(?:\\.|[^`\\])*`",
                Words("abstract as async await base bool break byte case catch char checked class const continue decimal default delegate do double else enum event explicit extern false finally fixed float for foreach goto if implicit in init int interface internal is lock long namespace new null object operator out override params private protected public readonly record ref return sbyte sealed short sizeof stackalloc static string struct switch this throw true try typeof uint ulong unchecked unsafe ushort using var virtual void volatile when where while yield get set value let function export import from extends implements undefined fn func package type impl mut pub use match loop def nil"),
                @"\b[A-Z][A-Za-z0-9_]*\b"),
            [Family.Python] = Lexer(
                @"#[^\n]*",
                @"[rRbBfFuU]{0,2}(?:""""""[\s\S]*?(?:""""""|$)|'''[\s\S]*?(?:'''|$)|""(?:\\.|[^""\\\n])*""|'(?:\\.|[^'\\\n])*')",
                Words("and as assert async await break class continue def del elif else except False finally for from global if import in is lambda None nonlocal not or pass raise return True try while with yield self print len range"),
                @"\b[A-Z][A-Za-z0-9_]*\b|@\w+"),
            [Family.Shell] = Lexer(
                @"(?<![\w$])#[^\n]*",
                @"""(?:\\.|[^""\\])*""|'[^']*'",
                Words("if then else elif fi for while do done case esac in function return export local echo cd exit set sudo"),
                @"\$\{?\w+\}?|(?<=\s|^)--?[\w-]+"),
            [Family.PowerShell] = Lexer(
                @"#[^\n]*|<#[\s\S]*?(?:#>|$)",
                @"""(?:`.|[^""`])*""|'[^']*'",
                Words("if else elseif foreach for while do switch function param return try catch finally throw begin process end in"),
                @"\$[\w:]+|\b[A-Z][a-z]+-[A-Z]\w*\b|(?<=\s)-[A-Za-z]\w*"),
            [Family.Json] = Lexer(
                @"//[^\n]*",
                @"""(?:\\.|[^""\\\n])*""",
                Words("true false null"),
                null),
            [Family.Yaml] = Lexer(
                @"(?<![\w""'])#[^\n]*",
                @"""(?:\\.|[^""\\\n])*""|'[^'\n]*'",
                Words("true false null yes no on off"),
                @"^[ \t]*(?:-[ \t]+)?[\w.-]+(?=\s*[:=])|^\s*\[[^\]\n]+\]"),
            [Family.Xml] = Lexer(
                @"<!--[\s\S]*?(?:-->|$)",
                @"""[^""\n]*""|'[^'\n]*'",
                null,
                @"</?[\w:.-]+|/?>"),
            [Family.Css] = Lexer(
                @"/\*[\s\S]*?(?:\*/|$)",
                @"""[^""\n]*""|'[^'\n]*'",
                null,
                @"[\w-]+(?=\s*:)|#[0-9a-fA-F]{3,8}\b"),
            [Family.Sql] = Lexer(
                @"--[^\n]*|/\*[\s\S]*?(?:\*/|$)",
                @"'(?:''|[^'])*'",
                Words("SELECT FROM WHERE INSERT INTO VALUES UPDATE SET DELETE CREATE TABLE DROP ALTER JOIN LEFT RIGHT INNER OUTER ON AND OR NOT NULL AS ORDER BY GROUP HAVING LIMIT PRIMARY KEY INDEX DISTINCT UNION CASE WHEN THEN ELSE END IS IN LIKE"),
                null,
                RegexOptions.IgnoreCase),
        };

        private static string DiffLine(string line)
        {
            var text = Markup.Escape(line);
            if (line.StartsWith("+++") || line.StartsWith("---") || line.StartsWith("diff ") || line.StartsWith("index "))
            {
                return $"[{UiTheme.DiffHeader}]{text}[/]";
            }
            if (line.StartsWith("@@"))
            {
                return $"[{UiTheme.DiffHunk}]{text}[/]";
            }
            if (line.StartsWith('+'))
            {
                return $"[{UiTheme.DiffAdded}]{text}[/]";
            }
            if (line.StartsWith('-'))
            {
                return $"[{UiTheme.DiffRemoved}]{text}[/]";
            }
            return text;
        }

        public static bool Supports(string? language)
        {
            return FamilyFor(language) != Family.None;
        }

        public static string? LanguageForPath(string path)
        {
            var ext = Path.GetExtension(path).TrimStart('.');
            return ext.Length > 0 && Aliases.ContainsKey(ext) ? ext : null;
        }

        public static IReadOnlyList<string> HighlightLines(string code, string? language)
        {
            code = Core.TerminalText.Visible(code.Replace("\r\n", "\n"));
            var family = FamilyFor(language);
            if (family == Family.Diff)
            {
                return code.Split('\n').Select(DiffLine).ToList();
            }
            if (family == Family.None || !Lexers.TryGetValue(family, out var lexer))
            {
                return code.Split('\n').Select(Markup.Escape).ToList();
            }

            var lines = new List<string>();
            var line = new StringBuilder();
            var pos = 0;

            void Emit(string text, string? style)
            {
                var parts = text.Split('\n');
                for (var i = 0; i < parts.Length; i++)
                {
                    if (i > 0)
                    {
                        lines.Add(line.ToString());
                        line.Clear();
                    }

                    if (parts[i].Length == 0)
                    {
                        continue;
                    }

                    var escaped = Markup.Escape(parts[i]);
                    line.Append(style is null ? escaped : $"[{style}]{escaped}[/]");
                }
            }

            try
            {
                foreach (Match m in lexer.Matches(code))
                {
                    if (m.Index > pos)
                    {
                        Emit(code[pos..m.Index], null);
                    }

                    Emit(m.Value, StyleOf(m));
                    pos = m.Index + m.Length;
                }
            }
            catch (RegexMatchTimeoutException)
            {
                return code.Split('\n').Select(Markup.Escape).ToList();
            }

            Emit(code[pos..], null);
            lines.Add(line.ToString());
            return lines;
        }

        private static string? StyleOf(Match m)
        {
            if (m.Groups["comment"].Success)
            {
                return UiTheme.SyntaxComment;
            }
            if (m.Groups["string"].Success)
            {
                return UiTheme.SyntaxString;
            }
            if (m.Groups["keyword"].Success)
            {
                return UiTheme.SyntaxKeyword;
            }
            if (m.Groups["number"].Success)
            {
                return UiTheme.SyntaxNumber;
            }
            if (m.Groups["type"].Success)
            {
                return UiTheme.SyntaxType;
            }
            return null;
        }

        private static Family FamilyFor(string? language)
        {
            if (string.IsNullOrWhiteSpace(language))
            {
                return Family.None;
            }

            var key = language.Trim().Split(' ', '{', ',')[0].TrimStart('.');
            return Aliases.TryGetValue(key, out var family) ? family : Family.None;
        }

        private static string Words(string words)
        {
            return @"\b(?:" + string.Join("|", words.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(Regex.Escape)) + @")\b";
        }

        private static Regex Lexer(string comment, string str, string? keyword, string? type, RegexOptions extra = RegexOptions.None)
        {
            var parts = new List<string>
            {
                $"(?<comment>{comment})",
                $"(?<string>{str})",
            };
            if (keyword is not null)
            {
                parts.Add($"(?<keyword>{keyword})");
            }
            parts.Add(@"(?<number>\b(?:0[xX][0-9a-fA-F_]+|\d[\d_]*(?:\.\d+)?(?:[eE][+-]?\d+)?[fFdDmMuUlL]*)\b)");
            if (type is not null)
            {
                parts.Add($"(?<type>{type})");
            }

            return new Regex(string.Join("|", parts), RegexOptions.Multiline | RegexOptions.Compiled | extra, TimeSpan.FromSeconds(1));
        }
    }
}
