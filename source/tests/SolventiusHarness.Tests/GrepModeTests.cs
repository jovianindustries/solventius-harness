using SolventiusHarness.Tools;

namespace SolventiusHarness.Tests;

[CollectionDefinition(nameof(RipgrepCollection), DisableParallelization = true)]
public class RipgrepCollection;

[Collection(nameof(RipgrepCollection))]
public class GrepModeTests : IDisposable
{
    private static readonly string? Installed;
    private readonly TestWorkspace _ws = new();

    static GrepModeTests()
    {
        Installed = Ripgrep.Path;
    }

    public void Dispose()
    {
        Ripgrep.Path = Installed;
        _ws.Dispose();
    }

    private void UseRipgrep(bool on)
    {
        if (on && Installed is null)
        {
            Assert.Skip("rg is not installed");
        }
        Ripgrep.Path = on ? Installed : null;
    }

    private Task<string> Grep(object args)
    {
        return _ws.Run(new Grep(), args);
    }

    [Fact]
    public async Task Built_in_grep_skips_binary_files_and_says_so()
    {
        UseRipgrep(false);
        _ws.Write("a.txt", "needle");
        File.WriteAllBytes(_ws.PathOf("b.dat"), [0x6E, 0x65, 0x65, 0x64, 0x6C, 0x65, 0x00, 0x01]);

        var result = await Grep(new { pattern = "needle" });

        Assert.StartsWith("a.txt:1: needle", result);
        Assert.Contains("skipped 1", result);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Known_binary_extensions_are_skipped_even_when_the_text_matches(bool ripgrep)
    {
        UseRipgrep(ripgrep);
        _ws.Write("a.txt", "needle");
        _ws.Write("image.png", "needle");
        _ws.Write("lib.dll", "needle");

        var result = await Grep(new { pattern = "needle" });

        Assert.Equal("a.txt:1: needle", result.Split('\n')[0]);
        Assert.DoesNotContain("image.png", result);
        Assert.DoesNotContain("lib.dll", result);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_gitignore_in_a_subfolder_skips_its_folders(bool ripgrep)
    {
        UseRipgrep(ripgrep);
        _ws.Write("game/.gitignore", "/[Ll]ibrary/\n*.log\n");
        _ws.Write("game/Library/cache.cs", "needle");
        _ws.Write("game/Assets/run.log", "needle");
        _ws.Write("game/Assets/Player.cs", "needle");
        _ws.Write("other/Library/kept.cs", "needle");

        var result = await Grep(new { pattern = "needle" });

        Assert.Contains("game/Assets/Player.cs:1: needle", result);
        Assert.Contains("other/Library/kept.cs:1: needle", result);
        Assert.DoesNotContain("cache.cs", result);
        Assert.DoesNotContain("run.log", result);
        Assert.Contains("game/Library", result);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_gitignore_above_the_searched_folder_still_applies(bool ripgrep)
    {
        UseRipgrep(ripgrep);
        _ws.Write("game/.gitignore", "*.log\n");
        _ws.Write("game/Assets/run.log", "needle");
        _ws.Write("game/Assets/Player.cs", "needle");

        var result = await Grep(new { pattern = "needle", path = "game/Assets" });

        Assert.Equal("game/Assets/Player.cs:1: needle", result);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_ignored_folder_given_as_path_is_searched(bool ripgrep)
    {
        UseRipgrep(ripgrep);
        _ws.Write("game/.gitignore", "/Library/\n");
        _ws.Write("game/Library/cache.cs", "needle");

        var result = await Grep(new { pattern = "needle", path = "game/Library" });

        Assert.Equal("game/Library/cache.cs:1: needle", result);
    }

    [Fact]
    public async Task Ripgrep_and_built_in_grep_give_the_same_result()
    {
        UseRipgrep(true);
        _ws.Write("b.txt", "needle one\nnothing\nNeedle two");
        _ws.Write("A.txt", "needle");
        _ws.Write("a/z.txt", "needle");
        _ws.Write("a/B/c.txt", "x needle y");
        _ws.Write("a/b.txt", "needle");
        _ws.Write("long.txt", new string('x', 500) + "needle" + new string('y', 500));
        _ws.Write("bin/out.txt", "needle");
        _ws.Write("many.txt", string.Join("\n", Enumerable.Repeat("needle", 40)));

        foreach (var args in new object[] { new { pattern = "needle" }, new { pattern = "needle", ignore_case = true }, new { pattern = "ne+dle", regex = true }, new { pattern = "absent" } })
        {
            Ripgrep.Path = Installed;
            string fast = await Grep(args);
            Ripgrep.Path = null;
            string slow = await Grep(args);
            Assert.Equal(slow, fast);
        }
    }

    [Fact]
    public async Task Ripgrep_that_rejects_the_pattern_falls_back_to_the_built_in_regex()
    {
        UseRipgrep(true);
        _ws.Write("a.cs", "int count = 1;");

        var result = await Grep(new { pattern = "(?<=int )count", regex = true });

        Assert.Equal("a.cs:1: int count = 1;", result);
    }

    [Fact]
    public async Task Missing_ripgrep_program_falls_back_to_the_built_in_grep()
    {
        Ripgrep.Path = Path.Combine(_ws.Root, "no-such-rg.exe");
        _ws.Write("a.txt", "needle");

        Assert.Equal("a.txt:1: needle", await Grep(new { pattern = "needle" }));
    }
}
