using System.Text.Json;

using SolventiusHarness.UI;

using Spectre.Console;
using Spectre.Console.Rendering;

namespace SolventiusHarness.Tests;

public class SpectreRenderingTests
{
    private static readonly string[] NastyInputs =
    [
        "",
        "[red]not markup[/]",
        "[[ ]] [/] [",
        "a ] b [ c",
        "\"unterminated string",
        "/* unterminated comment",
        "// comment with [link](x) and `code`",
        "**bold** *italic* __b__ _i_ `code [x]` [text](http://a_b.c)",
        "```\nunclosed fence [x]",
        "| a | b |\n|---|---|\n| [x] | ] |",
        "\t\ttabs and ăîșț ● emoji 🎮",
        "line\r\nwith\r\ncrlf",
        new string('x', 5000),
        string.Join("\n", Enumerable.Repeat("int x = 1; // [c]", 300))
    ];

    private static readonly string[] Languages = ["cs", "python", "sh", "powershell", "json", "yaml", "xml", "html", "css", "sql", "js", "diff", "unknown", ""];

    public static TheoryData<string, string> InputsByLanguage()
    {
        var data = new TheoryData<string, string>();
        foreach (var language in Languages)
        {
            for (var i = 0; i < NastyInputs.Length; i++)
            {
                data.Add(language, NastyInputs[i]);
            }
        }
        return data;
    }

    private static string Render(IRenderable renderable)
    {
        var console = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Ansi = AnsiSupport.No,
            ColorSystem = ColorSystemSupport.NoColors,
            Out = new AnsiConsoleOutput(new StringWriter())
        });
        console.Profile.Width = 100;
        var recorder = new Recorder(console);
        recorder.Write(renderable);
        return recorder.ExportText();
    }

    [Theory]
    [MemberData(nameof(InputsByLanguage))]
    public void Highlighted_lines_are_always_valid_markup(string language, string code)
    {
        foreach (var line in SyntaxHighlighter.HighlightLines(code, language))
        {
            Render(new Markup(line));
        }
    }

    [Theory]
    [MemberData(nameof(InputsByLanguage))]
    public void Highlighting_keeps_the_text(string language, string code)
    {
        var expected = code.Replace("\r\n", "\n").Split('\n');
        var lines = SyntaxHighlighter.HighlightLines(code, language);

        Assert.Equal(expected.Length, lines.Count);
        for (var i = 0; i < lines.Count; i++)
        {
            Assert.Equal(expected[i], Markup.Remove(lines[i]));
        }
    }

    [Theory]
    [MemberData(nameof(InputsByLanguage))]
    public void Markdown_never_throws(string language, string text)
    {
        var markdown = $"# Title\n\n{text}\n\n```{language}\n{text}\n```\n\n- {text}\n> {text}";

        foreach (var block in MarkdownLite.Render(markdown))
        {
            Render(block);
        }
    }

    [Theory]
    [InlineData("**bold** text")]
    [InlineData("**`file.cs`** changed")]
    [InlineData("**Use `x` here**")]
    [InlineData("1. **Step**: do it")]
    [InlineData("- **Item** with text")]
    [InlineData("| **a** | b |\n|---|---|\n| c | **d** |")]
    [InlineData("**bold with *italic* inside**")]
    [InlineData("***bold italic***")]
    [InlineData("**Note:** text")]
    [InlineData("## **Heading**")]
    public void Markdown_bold_markers_are_not_shown(string markdown)
    {
        var text = string.Concat(MarkdownLite.Render(markdown).Select(Render));

        Assert.DoesNotContain("**", text);
    }

    [Fact]
    public void Markdown_bold_around_code_keeps_the_code_text()
    {
        var text = string.Concat(MarkdownLite.Render("**Use `a[0]` and `b`** now").Select(Render));

        Assert.Contains("Use a[0] and b now", text);
    }

    [Theory]
    [InlineData("\u00010\u0002")]
    [InlineData("\u000199\u0002 and `x`")]
    [InlineData("`x` \u00011\u0002")]
    public void Markdown_placeholder_characters_from_the_model_never_throw(string markdown)
    {
        foreach (var block in MarkdownLite.Render(markdown))
        {
            Render(block);
        }
    }

    [Fact]
    public void Markdown_escapes_model_markup()
    {
        var text = string.Concat(MarkdownLite.Render("[red]hi[/] and `[x]`").Select(Render));

        Assert.Contains("[red]hi[/]", text);
        Assert.Contains("[x]", text);
    }

    [Theory]
    [InlineData("create_file")]
    [InlineData("edit_file")]
    [InlineData("read_file")]
    [InlineData("run_shell")]
    [InlineData("grep")]
    [InlineData("anything")]
    public void Tool_views_never_throw(string tool)
    {
        foreach (var code in NastyInputs)
        {
            var args = JsonSerializer.Serialize(new { path = "src/a.cs", content = code, old_string = code, new_string = code + "\nx", command = code, pattern = code });
            foreach (var raw in new[] { args, "not json", "{}", "[]", "", "{\"path\":5}" })
            {
                Render(new Markup(ToolViews.ToolLine(tool, raw)));
                if (ToolViews.TryBuild(tool, raw) is { } view)
                {
                    Render(view);
                }
            }
        }
    }

    [Fact]
    public void Edit_view_shows_removed_and_added_lines()
    {
        var args = JsonSerializer.Serialize(new { path = "a.cs", old_string = "int a = 1;\nint b = 2;", new_string = "int a = 1;\nint b = 3;" });

        var text = Render(ToolViews.TryBuild("edit_file", args)!);

        var lines = text.Split('\n');
        Assert.Contains(lines, l => l.Contains('-') && l.Contains("int b = 2;"));
        Assert.Contains(lines, l => l.Contains('+') && l.Contains("int b = 3;"));
        Assert.Contains("+1 -1", text);
    }

    [Fact]
    public void Edit_view_has_no_side_borders_so_lines_can_be_copied()
    {
        var longLine = "var x = \"" + new string('a', 300) + "\";";
        var args = JsonSerializer.Serialize(new { path = "a.cs", old_string = "int a = 1;\n    int b = 2;", new_string = "int a = 1;\n    int b = 3;\n" + longLine });

        var lines = Render(ToolViews.TryBuild("edit_file", args)!).Split('\n');

        Assert.DoesNotContain(lines, l => l.Contains('│'));
        Assert.Contains(lines, l => l.StartsWith("+     int b = 3;"));
        Assert.Contains(lines, l => l.TrimEnd().EndsWith(longLine));
        Assert.Contains("a.cs", lines[0]);
    }

    [Theory]
    [InlineData("a\nb\nc", "a\nB\nc", "=a -b +B =c")]
    [InlineData("a", "a\nc", "=a +c")]
    [InlineData("a\nb", "b", "-a =b")]
    [InlineData("1\n2\n3\n4\n5\nx", "1\n2\n3\n4\n5\ny", "~ =5 -x +y")]
    [InlineData("x\n1\n2\n3\n4\n5", "y\n1\n2\n3\n4\n5", "-x +y =1 ~")]
    [InlineData("x", "y", "-x +y")]
    [InlineData("", "new", "+new")]
    public void Diff_lines_are_minimal(string oldText, string newText, string expected)
    {
        var ops = ToolViews.DiffLines(oldText, newText)
            .Select(o => o.Kind switch
            {
                ToolViews.DiffOpKind.Context => "=" + o.Text,
                ToolViews.DiffOpKind.Remove => "-" + o.Text,
                ToolViews.DiffOpKind.Add => "+" + o.Text,
                _ => "~"
            });

        Assert.Equal(expected, string.Join(" ", ops));
    }

    [Theory]
    [InlineData("a.cs", "class", true)]
    [InlineData("game.py", "def", true)]
    [InlineData("build.ps1", "function", true)]
    [InlineData("game.js", "function", true)]
    [InlineData("README", "class", false)]
    [InlineData("notes.txt", "class", false)]
    public void Files_get_highlighted_by_extension(string path, string keyword, bool highlighted)
    {
        var line = SyntaxHighlighter.HighlightLines($"{keyword} x", SyntaxHighlighter.LanguageForPath(path)).Single();

        Assert.Equal(highlighted, line != Markup.Escape($"{keyword} x"));
    }

    [Fact]
    public void Only_user_input_is_white()
    {
        var white = new[] { "white", "#ffffff", "#fff" };
        var fields = typeof(UiTheme).GetFields().Where(f => f.FieldType == typeof(string) && f.Name != nameof(UiTheme.UserInput) && f.Name != nameof(UiTheme.UserText));

        foreach (var field in fields)
        {
            var value = ((string)field.GetValue(null)!).ToLowerInvariant();
            Assert.False(white.Any(w => value.Split(' ').Contains(w)), $"UiTheme.{field.Name} is white; only user input should be");
        }
        Assert.Equal("\e[97m", UiTheme.UserInput);
    }

    [Theory]
    [InlineData("#61afef", "\e[38;5;75m")]
    [InlineData("grey", "\e[38;5;102m")]
    [InlineData("#000000", "\e[38;5;16m")]
    [InlineData("#ffffff", "\e[38;5;231m")]
    public void Raw_ansi_colors_use_256_colors_because_macOS_Terminal_dims_truecolor(string color, string expected)
    {
        Assert.Equal(expected, AnsiColor.Fg(color));
    }

    [Fact]
    public void Info_message_is_in_the_system_color_and_escaped()
    {
        var writer = new StringWriter();
        var console = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Ansi = AnsiSupport.Yes,
            ColorSystem = ColorSystemSupport.TrueColor,
            Out = new AnsiConsoleOutput(writer)
        });
        var color = Color.FromHex(UiTheme.SystemMessage);

        new SpectreUi(console).ShowInfo("[red]not markup[/] done");

        var output = writer.ToString();
        Assert.Contains($"38;2;{color.R};{color.G};{color.B}m", output);
        Assert.Contains("Info: [red]not markup[/] done", output);
    }

    private const string ScreenshotReply =
        "You handle it once, in the project file - the version is baked into the .NET assembly metadata, which is platform-independent, so one value works for every runtime.\n\n" +
        "| Property | What it does |\n|---|---|\n" +
        "| `<Version>` (or `AssemblyVersion`/`FileVersion`) in `SolventiusHarness.csproj` | Default version, e.g. `<Version>1.4.0</Version>` |\n" +
        "| `-p:Version=1.4.0` on `dotnet build` / `dotnet publish` | Overrides it for one build |\n\n" +
        "- `Version` should be `major.minor[.patch[.revision]]`. `AssemblyVersion`/`FileVersion` accept the same but you normally set `Version` and let the other two derive from it.\n" +
        "  - nested item that is also long enough to wrap around the edge of a narrow console window\n" +
        "> a quoted line that is long enough to wrap around the edge of a narrow console window for sure\n\n" +
        "```cs\nvar x = 1;\n```\n" +
        "Last line.";

    private static List<string> ReplyLines(int width)
    {
        var writer = new StringWriter();
        var console = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Ansi = AnsiSupport.No,
            ColorSystem = ColorSystemSupport.NoColors,
            Out = new AnsiConsoleOutput(writer)
        });
        console.Profile.Width = width;
        new SpectreUi(console).ShowReply(ScreenshotReply);
        return writer.ToString().Replace("\r\n", "\n").Split('\n').ToList();
    }

    [Theory]
    [InlineData(60)]
    [InlineData(100)]
    [InlineData(200)]
    public void Reply_lines_never_exceed_the_console_width(int width)
    {
        var lines = ReplyLines(width);

        Assert.All(lines, l => Assert.True(l.Length <= width, $"{l.Length} > {width}: '{l}'"));
    }

    [Fact]
    public void Reply_text_is_indented_under_the_bullet()
    {
        var lines = ReplyLines(60);

        Assert.StartsWith("● You handle it once", lines[0]);
        var inCode = false;
        var prose = new List<string>();
        foreach (var line in lines.Skip(1))
        {
            if (line.StartsWith("──"))
            {
                inCode = !inCode;
                continue;
            }
            if (!inCode && line.Trim().Length > 0)
            {
                prose.Add(line);
            }
        }
        Assert.All(prose, l => Assert.StartsWith("  ", l));
    }

    [Fact]
    public void Wrapped_list_and_quote_lines_hang_under_their_text()
    {
        var lines = ReplyLines(60);

        var item = lines.FindIndex(l => l.Contains("• Version should be"));
        var textColumn = lines[item].IndexOf("Version", StringComparison.Ordinal);
        Assert.Equal(textColumn, lines[item + 1].Length - lines[item + 1].TrimStart().Length);

        var nested = lines.FindIndex(l => l.Contains("• nested item"));
        Assert.True(lines[nested].IndexOf('•') > lines[item].IndexOf('•'), "nested bullet is not indented");
        Assert.Equal(lines[nested].IndexOf("nested", StringComparison.Ordinal), lines[nested + 1].Length - lines[nested + 1].TrimStart().Length);

        var quote = lines.FindIndex(l => l.Contains("> a quoted line"));
        Assert.Equal(lines[quote].IndexOf("a quoted", StringComparison.Ordinal), lines[quote + 1].Length - lines[quote + 1].TrimStart().Length);
    }

    [Fact]
    public void Table_columns_line_up_when_cells_have_inline_code()
    {
        var lines = ReplyLines(200);

        var header = lines.Single(l => l.Contains("Property"));
        var column = header.IndexOf("What it does", StringComparison.Ordinal);
        Assert.Equal(column, lines.Single(l => l.Contains("SolventiusHarness.csproj")).IndexOf("Default version", StringComparison.Ordinal));
        Assert.Equal(column, lines.Single(l => l.Contains("-p:Version=1.4.0")).IndexOf("Overrides it", StringComparison.Ordinal));
        Assert.DoesNotContain(lines, l => l.Contains('`'));
    }

    [Theory]
    [InlineData("diff --git a/x b/x", "header")]
    [InlineData("index 546db68..19fae91 100644", "header")]
    [InlineData("--- a/build.ps1", "header")]
    [InlineData("+++ b/build.ps1", "header")]
    [InlineData("@@ -33,6 +33,18 @@ if (x) {", "hunk")]
    [InlineData("+$versionSuffix = 'dev'", "added")]
    [InlineData("+", "added")]
    [InlineData("-    dotnet publish [red]x[/]", "removed")]
    [InlineData(" unchanged line", "plain")]
    [InlineData("", "plain")]
    public void Diff_blocks_color_each_line_by_its_kind(string line, string kind)
    {
        var expected = kind switch
        {
            "header" => UiTheme.DiffHeader,
            "hunk" => UiTheme.DiffHunk,
            "added" => UiTheme.DiffAdded,
            "removed" => UiTheme.DiffRemoved,
            _ => null
        };

        var markup = SyntaxHighlighter.HighlightLines(line, "diff").Single();

        Assert.Equal(expected is null ? Markup.Escape(line) : $"[{expected}]{Markup.Escape(line)}[/]", markup);
        Assert.Equal(line, Markup.Remove(markup));
    }

    [Theory]
    [InlineData("diff")]
    [InlineData("patch")]
    public void Diff_and_patch_fences_are_highlighted(string language)
    {
        Assert.True(SyntaxHighlighter.Supports(language));
    }

    [Fact]
    public void Inline_diff_range_finds_the_changed_substring()
    {
        var range = ToolViews.InlineDiffRange("var timeout = 30;", "var timeout = 60;");

        Assert.NotNull(range);
        Assert.Equal(("3", "6"), ("var timeout = 30;".Substring(range.Value.OldStart, range.Value.OldLength),
            "var timeout = 60;".Substring(range.Value.NewStart, range.Value.NewLength)));
    }

    [Fact]
    public void Inline_diff_range_returns_null_for_completely_different_lines()
    {
        Assert.Null(ToolViews.InlineDiffRange("abc", "xyz"));
    }

    [Fact]
    public void Find_start_line_returns_one_based_line_number()
    {
        Assert.Equal(3, ToolViews.FindStartLine("a\nb\nc\nd", "c\nd"));
        Assert.Null(ToolViews.FindStartLine("a\nb\n", "missing"));
    }

    [Fact]
    public void Edit_panel_renders_real_file_line_numbers_and_multi_edits()
    {
        using var ws = new TestWorkspace();
        ws.Write("app.cs", "line1\nline2\nvar a = 1;\nline4\nline5\nvar b = 2;\n");
        var args = """{"path":"app.cs","edits":[{"old_string":"var a = 1;","new_string":"var a = 10;"},{"old_string":"var b = 2;","new_string":"var b = 20;"}]}""";

        var view = ToolViews.TryBuild("edit_file", args, ws.Root);

        Assert.NotNull(view);
        var output = new StringWriter();
        var console = AnsiConsole.Create(new AnsiConsoleSettings { Ansi = AnsiSupport.No, ColorSystem = ColorSystemSupport.NoColors, Out = new AnsiConsoleOutput(output) });
        console.Profile.Width = 120;
        console.Write(view!);
        var rendered = output.ToString();
        Assert.Contains("2 edits", rendered);
        Assert.Contains("3 - ", rendered);
        Assert.Contains("6 + ", rendered);
    }

    [Fact]
    public void Inline_diff_range_does_not_split_surrogate_pairs()
    {
        var oldLine = "status: 😀 ok";
        var newLine = "status: 😎 ok";

        var range = ToolViews.InlineDiffRange(oldLine, newLine);

        Assert.NotNull(range);
        Assert.Equal("😀", oldLine.Substring(range.Value.OldStart, range.Value.OldLength));
        Assert.Equal("😎", newLine.Substring(range.Value.NewStart, range.Value.NewLength));
    }

    [Fact]
    public void Edit_panel_does_not_read_sibling_prefix_or_ignored_files_for_line_numbers()
    {
        using var ws = new TestWorkspace();
        var siblingDir = Directory.CreateDirectory(ws.Root + "-secret");
        try
        {
            File.WriteAllText(Path.Combine(siblingDir.FullName, "leak.txt"), "line1\nline2\nsecret = 1;\n");
            var relSibling = Path.Combine("..", Path.GetFileName(siblingDir.FullName), "leak.txt");
            var siblingArgs = System.Text.Json.JsonSerializer.Serialize(new { path = relSibling, old_string = "secret = 1;", new_string = "secret = 2;" });

            var view = ToolViews.TryBuild("edit_file", siblingArgs, ws.Root);
            Assert.NotNull(view);
            var output = new StringWriter();
            var console = AnsiConsole.Create(new AnsiConsoleSettings { Ansi = AnsiSupport.No, ColorSystem = ColorSystemSupport.NoColors, Out = new AnsiConsoleOutput(output) });
            console.Profile.Width = 120;
            console.Write(view!);
            Assert.DoesNotContain("3 - ", output.ToString());

            ws.Write(".solv/.ignore", "blocked.txt\n");
            ws.Write("blocked.txt", "line1\nline2\nsecret = 1;\n");
            var blockedArgs = """{"path":"blocked.txt","old_string":"secret = 1;","new_string":"secret = 2;"}""";
            var blockedView = ToolViews.TryBuild("edit_file", blockedArgs, ws.Root);
            Assert.NotNull(blockedView);
            var blockedOutput = new StringWriter();
            var blockedConsole = AnsiConsole.Create(new AnsiConsoleSettings { Ansi = AnsiSupport.No, ColorSystem = ColorSystemSupport.NoColors, Out = new AnsiConsoleOutput(blockedOutput) });
            blockedConsole.Profile.Width = 120;
            blockedConsole.Write(blockedView!);
            Assert.DoesNotContain("3 - ", blockedOutput.ToString());

            ws.Write(".solv/.credentials", "line1\nline2\nKEY=secret\n");
            var credArgs = """{"path":".solv/.credentials","old_string":"KEY=secret","new_string":"KEY=other"}""";
            var credView = ToolViews.TryBuild("edit_file", credArgs, ws.Root);
            Assert.NotNull(credView);
            var credOutput = new StringWriter();
            var credConsole = AnsiConsole.Create(new AnsiConsoleSettings { Ansi = AnsiSupport.No, ColorSystem = ColorSystemSupport.NoColors, Out = new AnsiConsoleOutput(credOutput) });
            credConsole.Profile.Width = 120;
            credConsole.Write(credView!);
            Assert.DoesNotContain("3 - ", credOutput.ToString());
        }
        finally
        {
            siblingDir.Delete(recursive: true);
        }
    }
}
