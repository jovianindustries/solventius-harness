using SolventiusHarness.Tools;

namespace SolventiusHarness.Tests;

public class GrepTests : IDisposable
{
    private readonly TestWorkspace _ws = new();

    public void Dispose()
    {
        _ws.Dispose();
    }

    [Fact]
    public async Task Plain_text_match_shows_path_line_and_text()
    {
        _ws.Write("src/a.cs", "class A\n{\nvoid ApplyDiscount() {}\n}");

        Assert.Equal("src/a.cs:3: void ApplyDiscount() {}", await _ws.Run(new Grep(), new { pattern = "ApplyDiscount" }));
    }

    [Fact]
    public async Task Keeps_indentation_so_a_hit_can_be_used_as_old_string()
    {
        _ws.Write("a.cs", "class A\n{\n    void Run() {}\n}");

        Assert.Equal("a.cs:3:     void Run() {}", await _ws.Run(new Grep(), new { pattern = "Run" }));
    }

    [Fact]
    public async Task Results_are_sorted_by_path()
    {
        _ws.Write("b.txt", "needle");
        _ws.Write("a.txt", "needle");
        _ws.Write("sub/c.txt", "needle");

        var paths = (await _ws.Run(new Grep(), new { pattern = "needle" })).Split('\n').Select(l => l.Split(':')[0]);

        Assert.Equal(["a.txt", "b.txt", "sub/c.txt"], paths);
    }

    [Fact]
    public async Task Skips_files_over_5_mb()
    {
        _ws.Write("small.txt", "needle");
        File.WriteAllText(_ws.PathOf("huge.txt"), "needle\n" + new string('x', 5 * 1024 * 1024));

        var result = await _ws.Run(new Grep(), new { pattern = "needle" });

        Assert.StartsWith("small.txt:1: needle", result);
        Assert.DoesNotContain("huge.txt", result);
    }

    [Fact]
    public async Task Caps_total_matches_and_says_how_to_narrow()
    {
        for (var i = 0; i < 10; i++)
        {
            _ws.Write($"f{i}.txt", string.Join("\n", Enumerable.Repeat("needle", 20)));
        }

        var result = await _ws.Run(new Grep(), new { pattern = "needle" });

        var shown = result.Split('\n').Count(l => l.Contains(".txt:"));
        Assert.InRange(shown, 30, 100);
        Assert.Contains("200", result);
        Assert.Contains("Narrow", result, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Plain_text_is_case_sensitive_by_default()
    {
        _ws.Write("a.txt", "Hello");

        Assert.Equal("no matches", await _ws.Run(new Grep(), new { pattern = "hello" }));
    }

    [Theory]
    [InlineData(@"\[Fact\]|\[Theory\]")]
    [InlineData(@"passed \(")]
    [InlineData(@"Tests\.")]
    [InlineData("^using")]
    public async Task Regex_looking_pattern_without_regex_flag_gets_a_hint(string pattern)
    {
        _ws.Write("a.cs", "using System;\n[Fact]\npublic void Tests_run() {}");

        var result = await _ws.Run(new Grep(), new { pattern });

        Assert.StartsWith("no matches", result);
        Assert.Contains("set regex to true", result);
    }

    [Fact]
    public async Task Regex_looking_pattern_with_regex_flag_gets_no_hint()
    {
        _ws.Write("a.cs", "nothing here");

        Assert.Equal("no matches", await _ws.Run(new Grep(), new { pattern = @"\[Fact\]", regex = true }));
    }

    [Fact]
    public async Task Ignore_case_matches_any_case()
    {
        _ws.Write("a.txt", "Hello");

        Assert.Equal("a.txt:1: Hello", await _ws.Run(new Grep(), new { pattern = "hello", ignore_case = true }));
    }

    [Fact]
    public async Task Regex_characters_are_literal_without_regex_flag()
    {
        _ws.Write("a.txt", "a.b\naxb");

        Assert.Equal("a.txt:1: a.b", await _ws.Run(new Grep(), new { pattern = "a.b" }));
    }

    [Fact]
    public async Task Regex_flag_enables_patterns()
    {
        _ws.Write("a.txt", "x1\ny\nx22");

        Assert.Equal("a.txt:1: x1\na.txt:3: x22", await _ws.Run(new Grep(), new { pattern = @"x\d+", regex = true }));
    }

    [Fact]
    public async Task Invalid_regex_is_an_error_not_an_exception()
    {
        _ws.Write("a.txt", "x");

        Assert.StartsWith("error: invalid regex", await _ws.Run(new Grep(), new { pattern = "(", regex = true }));
    }

    [Fact]
    public async Task Skips_ignored_folders()
    {
        _ws.Write("src/a.cs", "needle");
        _ws.Write("bin/a.cs", "needle");
        _ws.Write("Obj/a.cs", "needle");
        _ws.Write(".git/config", "needle");
        _ws.Write(".solv/temp/shell_output_1.txt", "needle");

        Assert.Equal("src/a.cs:1: needle\n(skipped ignored folders: bin, Obj. Give one as path to search it)", await _ws.Run(new Grep(), new { pattern = "needle" }));
    }

    [Fact]
    public async Task Searches_a_single_file()
    {
        _ws.Write("a.txt", "needle");
        _ws.Write("b.txt", "needle");

        Assert.Equal("b.txt:1: needle", await _ws.Run(new Grep(), new { pattern = "needle", path = "b.txt" }));
    }

    [Fact]
    public async Task Long_lines_are_cut_around_the_match()
    {
        _ws.Write("a.txt", new string('x', 500) + "needle" + new string('y', 500));

        var line = await _ws.Run(new Grep(), new { pattern = "needle" });

        Assert.Contains("needle", line);
        Assert.True(line.Length < 1000, $"line is {line.Length} chars");
    }

    [Fact]
    public async Task One_noisy_file_does_not_hide_the_rest()
    {
        _ws.Write("a.txt", string.Join("\n", Enumerable.Repeat("needle", 500)));
        _ws.Write("b.txt", "needle");

        var result = await _ws.Run(new Grep(), new { pattern = "needle" });

        Assert.Contains("b.txt:1: needle", result);
    }

    [Fact]
    public async Task Refuses_paths_outside_the_workspace()
    {
        var outsideFile = _ws.WriteOutside("needle-secret");
        var outsideDir = Path.GetDirectoryName(outsideFile)!.Replace('\\', '/');

        foreach (var path in new[] { "..", outsideDir, outsideFile })
        {
            var result = await _ws.Run(new Grep(), new { pattern = "needle-secret", path });

            Assert.StartsWith("error:", result);
            Assert.DoesNotContain("secret.txt", result);
        }
    }

    [Fact]
    public async Task Missing_path_is_an_error()
    {
        Assert.StartsWith("error:", await _ws.Run(new Grep(), new { pattern = "x", path = "nope" }));
    }

    [Fact]
    public async Task Empty_pattern_is_an_error()
    {
        Assert.StartsWith("error:", await _ws.Run(new Grep(), new { pattern = "" }));
    }

    [Fact]
    public async Task Wrong_argument_types_are_errors()
    {
        Assert.StartsWith("error:", await _ws.Run(new Grep(), new { pattern = 5 }));
        Assert.StartsWith("error:", await _ws.Run(new Grep(), new { pattern = "x", regex = "yes" }));
        Assert.StartsWith("error:", await _ws.Run(new Grep(), new { pattern = "x", path = 3 }));
    }

    [Theory]
    [InlineData(16384, 40)]
    [InlineData(65536, 80)]
    public async Task Shown_matches_are_halved_on_small_contexts(int contextSize, int expected)
    {
        _ws.Context.Settings.AppState.ActiveModelConfig = new ModelConfig { ContextSize = contextSize };
        for (int f = 0; f < 4; f++)
        {
            _ws.Write($"f{f}.txt", string.Join("\n", Enumerable.Range(1, 30).Select(i => $"needle {i}")));
        }

        var result = await _ws.Run(new Grep(), new { pattern = "needle" });

        Assert.Equal(expected, result.Split('\n').Count(l => l.StartsWith('f')));
        Assert.Contains($"{expected} of 120 matches shown", result);
    }

    [Fact]
    public async Task Grep_and_glob_never_read_solv_control_files()
    {
        _ws.Write(".solv/.ignore", "top-secret-nda-rule/\n");
        _ws.Write(".solv/.toolsignore", "disabled-tool-name\n");

        var grepIgnore = await _ws.Run(new Grep(), new { pattern = "top-secret-nda-rule", path = ".solv" });
        var grepTools = await _ws.Run(new Grep(), new { pattern = "disabled-tool-name", path = ".solv" });
        var globSolv = await _ws.Run(new Glob(), new { pattern = "*", path = ".solv" });
        var globPattern = await _ws.Run(new Glob(), new { pattern = ".solv/*" });

        Assert.DoesNotContain("top-secret-nda-rule", grepIgnore);
        Assert.DoesNotContain("disabled-tool-name", grepTools);
        Assert.DoesNotContain(".ignore", globSolv);
        Assert.DoesNotContain(".toolsignore", globSolv);
        Assert.DoesNotContain(".ignore", globPattern);
    }

    [Fact]
    public async Task Ripgrep_skips_fallback_ignored_folders_when_no_ignore_file_exists()
    {
        if (Ripgrep.Path is null)
        {
            Assert.Skip("rg not on PATH");
        }
        var junk = string.Join("\n", Enumerable.Repeat("needle in dep", 50));
        for (int i = 0; i < 40; i++)
        {
            _ws.Write($"node_modules/pkg{i}/index.js", junk);
        }
        _ws.Write("src/app.cs", "const string s = \"needle in app\";\n");

        var result = await _ws.Run(new Grep(), new { pattern = "needle" });

        Assert.Contains("src/app.cs:1:", result);
        Assert.DoesNotContain("node_modules/", result);
        Assert.DoesNotContain("20000+", result);
    }
}
