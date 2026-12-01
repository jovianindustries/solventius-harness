using SolventiusHarness.Core;
using SolventiusHarness.Tools;

namespace SolventiusHarness.Tests;

public class GlobTests : IDisposable
{
    private readonly TestWorkspace _ws = new();

    public void Dispose()
    {
        _ws.Dispose();
    }

    private async Task<string[]> Find(string pattern)
    {
        var result = await _ws.Run(new Glob(), new { pattern });
        return result.Split('\n').Order(StringComparer.Ordinal).ToArray();
    }

    [Fact]
    public async Task Double_star_finds_files_at_every_depth_also_the_top()
    {
        _ws.Write("a.cs", "");
        _ws.Write("src/b.cs", "");
        _ws.Write("src/deep/c.cs", "");
        _ws.Write("src/d.txt", "");

        Assert.Equal(["a.cs", "src/b.cs", "src/deep/c.cs"], await Find("**/*.cs"));
    }

    [Fact]
    public async Task A_gitignore_in_a_subfolder_hides_its_ignored_files()
    {
        _ws.Write("game/.gitignore", "/[Ll]ibrary/\n");
        _ws.Write("game/Library/cache.cs", "");
        _ws.Write("game/Assets/Player.cs", "");

        var found = await Find("**/*.cs");

        Assert.Contains("game/Assets/Player.cs", found);
        Assert.DoesNotContain("game/Library/cache.cs", found);
    }

    [Fact]
    public async Task Single_star_stays_in_one_folder()
    {
        _ws.Write("a.cs", "");
        _ws.Write("src/b.cs", "");

        Assert.Equal(["a.cs"], await Find("*.cs"));
    }

    [Fact]
    public async Task Folder_prefix_limits_the_match()
    {
        _ws.Write("Tools/a.cs", "");
        _ws.Write("Other/b.cs", "");

        Assert.Equal(["Tools/a.cs"], await Find("Tools/*.cs"));
    }

    [Fact]
    public async Task Trailing_double_star_finds_everything_below()
    {
        _ws.Write("src/a.cs", "");
        _ws.Write("src/deep/b.txt", "");
        _ws.Write("c.cs", "");

        Assert.Equal(["src/a.cs", "src/deep/b.txt"], await Find("src/**"));
    }

    [Fact]
    public async Task Braces_match_either_alternative()
    {
        _ws.Write("a.txt", "");
        _ws.Write("b.txt", "");
        _ws.Write("c.txt", "");

        Assert.Equal(["a.txt", "b.txt"], await Find("{a,b}.txt"));
    }

    [Fact]
    public async Task Question_mark_matches_one_character_but_not_a_folder_separator()
    {
        _ws.Write("a.txt", "");
        _ws.Write("ab.txt", "");
        _ws.Write("x/y.txt", "");

        Assert.Equal(["a.txt"], await Find("?.txt"));
        Assert.Equal(["no matches"], await Find("x?y.txt"));
    }

    [Fact]
    public async Task Regex_characters_in_the_pattern_are_plain_text()
    {
        _ws.Write("a+b.txt", "");
        _ws.Write("aab.txt", "");

        Assert.Equal(["a+b.txt"], await Find("a+b.txt"));
    }

    [Fact]
    public async Task Backslashes_and_a_leading_dot_slash_are_accepted()
    {
        _ws.Write("src/a.cs", "");

        Assert.Equal(["src/a.cs"], await Find("src\\*.cs"));
        Assert.Equal(["src/a.cs"], await Find("./src/*.cs"));
    }

    [Fact]
    public async Task Pattern_is_relative_to_path_and_results_to_the_workspace()
    {
        _ws.Write("src/a.cs", "");
        _ws.Write("b.cs", "");

        Assert.Equal("src/a.cs", await _ws.Run(new Glob(), new { pattern = "*.cs", path = "src" }));
    }

    [Fact]
    public async Task Ignored_folders_are_skipped()
    {
        _ws.Write("bin/a.cs", "");
        _ws.Write(".git/b.cs", "");
        _ws.Write("c.cs", "");

        Assert.Equal(["(skipped ignored folders: bin. Give one as path to search it)", "c.cs"], await Find("**/*.cs"));
    }

    [Fact]
    public async Task Newest_file_comes_first()
    {
        var old = _ws.Write("old.txt", "");
        _ws.Write("new.txt", "");
        File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddDays(-1));

        Assert.Equal("new.txt\nold.txt", await _ws.Run(new Glob(), new { pattern = "*.txt" }));
    }

    [Fact]
    public async Task Long_results_are_capped_with_a_note()
    {
        for (int i = 0; i < 60; i++)
        {
            _ws.Write($"f{i}.txt", "");
        }

        var lines = (await _ws.Run(new Glob(), new { pattern = "*.txt" })).Split('\n');

        Assert.Equal(51, lines.Length);
        Assert.Equal("… 50 of 60 files shown. Narrow the pattern or the path.", lines[^1]);
    }

    [Fact]
    public async Task No_match_says_so()
    {
        Assert.Equal("no matches", await _ws.Run(new Glob(), new { pattern = "*.nothing" }));
    }

    [Theory]
    [InlineData("{a,b.txt")]
    [InlineData("a}.txt")]
    public async Task Unbalanced_braces_are_an_error(string pattern)
    {
        Assert.Equal("error: pattern has unbalanced { }", await _ws.Run(new Glob(), new { pattern }));
    }

    [Fact]
    public async Task Empty_pattern_is_an_error()
    {
        Assert.Equal("error: pattern must not be empty", await _ws.Run(new Glob(), new { pattern = "" }));
    }

    [Fact]
    public async Task Path_outside_the_workspace_is_refused()
    {
        var result = await _ws.Run(new Glob(), new { pattern = "*", path = ".." });

        Assert.StartsWith(ToolContext.OutsideWorkspaceError, result);
    }

    [Fact]
    public async Task Missing_folder_and_file_path_are_errors()
    {
        _ws.Write("a.txt", "");

        Assert.Equal("error: path nope does not exist", await _ws.Run(new Glob(), new { pattern = "*", path = "nope" }));
        Assert.Equal("error: path a.txt is a file. Give a folder.", await _ws.Run(new Glob(), new { pattern = "*", path = "a.txt" }));
    }
}
