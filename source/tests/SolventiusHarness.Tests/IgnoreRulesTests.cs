using SolventiusHarness.Core;

namespace SolventiusHarness.Tests;

public class IgnoreRulesTests
{
    private static IgnoreRules Git(params string[] lines)
    {
        var rules = new IgnoreRules();
        rules.AddGitStyle(lines);
        return rules;
    }

    [Fact]
    public void A_pattern_that_does_not_compile_is_reported()
    {
        var rules = Git("data[2024-2020]/", "*.pem");

        Assert.Equal(["data[2024-2020]/"], rules.Unusable);
        Assert.Equal(1, rules.Count);
    }

    [Fact]
    public void Folder_rule_matches_folders_at_any_depth_but_not_files()
    {
        var rules = Git("Library/");

        Assert.True(rules.Matches("Library", true));
        Assert.True(rules.Matches("sub/Library", true));
        Assert.False(rules.Matches("Library", false));
    }

    [Fact]
    public void Leading_slash_anchors_to_the_root()
    {
        var rules = Git("/Temp");

        Assert.True(rules.Matches("Temp", true));
        Assert.False(rules.Matches("src/Temp", true));
    }

    [Fact]
    public void Slash_in_the_middle_anchors_to_the_root()
    {
        var rules = Git("src/gen");

        Assert.True(rules.Matches("src/gen", true));
        Assert.False(rules.Matches("a/src/gen", true));
    }

    [Theory]
    [InlineData("x.log", true)]
    [InlineData("a/b/x.log", true)]
    [InlineData("x.logs", false)]
    public void Star_matches_inside_one_name(string path, bool expected)
    {
        Assert.Equal(expected, Git("*.log").Matches(path, false));
    }

    [Theory]
    [InlineData("docs/a/b/c.md", true)]
    [InlineData("docs/c.md", true)]
    [InlineData("other/docs/c.md", false)]
    public void Double_star_matches_any_number_of_folders(string path, bool expected)
    {
        Assert.Equal(expected, Git("docs/**/*.md").Matches(path, false));
    }

    [Fact]
    public void Leading_double_star_matches_at_any_depth()
    {
        var rules = Git("**/cache");

        Assert.True(rules.Matches("cache", true));
        Assert.True(rules.Matches("a/b/cache", true));
    }

    [Fact]
    public void Question_mark_matches_one_character_but_not_a_slash()
    {
        var rules = Git("a?c");

        Assert.True(rules.Matches("abc", false));
        Assert.False(rules.Matches("a/c", false));
    }

    [Fact]
    public void Character_class_matches_one_of_its_characters()
    {
        var rules = Git("[Tt]emp/");

        Assert.True(rules.Matches("temp", true));
        Assert.True(rules.Matches("Temp", true));
        Assert.False(rules.Matches("xemp", true));
    }

    [Fact]
    public void Negation_brings_a_path_back_and_the_last_rule_wins()
    {
        var rules = Git("*.log", "!keep.log");

        Assert.True(rules.Matches("other.log", false));
        Assert.False(rules.Matches("keep.log", false));
    }

    [Fact]
    public void Comments_and_blank_lines_add_no_rules()
    {
        Assert.Equal(1, Git("# comment", "", "   ", "bin/").Count);
    }

    [Fact]
    public void Backslash_escapes_a_leading_hash()
    {
        Assert.True(Git("\\#notes").Matches("#notes", false));
    }

    [Fact]
    public void Is_ignored_checks_the_parent_folders()
    {
        var rules = Git("build/");

        Assert.True(rules.IsIgnored("build/x/y.cs", false));
        Assert.False(rules.Matches("build/x/y.cs", false));
        Assert.False(rules.IsIgnored("src/y.cs", false));
    }

    [Fact]
    public void Tfignore_backslash_is_a_separator_and_anchors()
    {
        var rules = new IgnoreRules();
        rules.AddGitStyle(["\\bin", "obj", "a\\b"], backslashIsSeparator: true);

        Assert.True(rules.Matches("bin", true));
        Assert.False(rules.Matches("src/bin", true));
        Assert.True(rules.Matches("src/obj", true));
        Assert.True(rules.Matches("a/b", true));
    }

    [Fact]
    public void Mercurial_default_syntax_is_an_unanchored_regexp()
    {
        var rules = new IgnoreRules();
        rules.AddMercurial(["\\.pyc$"]);

        Assert.True(rules.Matches("a/b.pyc", false));
        Assert.False(rules.Matches("a/b.py", false));
    }

    [Fact]
    public void Mercurial_syntax_glob_switches_the_following_lines()
    {
        var rules = new IgnoreRules();
        rules.AddMercurial(["syntax: glob", "*.o", "# comment"]);

        Assert.True(rules.Matches("x/y.o", false));
        Assert.Equal(1, rules.Count);
    }

    [Fact]
    public void Mercurial_prefixes_pick_the_syntax_per_line()
    {
        var rules = new IgnoreRules();
        rules.AddMercurial(["syntax: glob", "rootglob:build", "path:out/gen", "re:^tmp"]);

        Assert.True(rules.Matches("build", true));
        Assert.False(rules.Matches("a/build", true));
        Assert.True(rules.Matches("out/gen", true));
        Assert.True(rules.Matches("tmp", true));
    }

    [Fact]
    public void Invalid_regular_expressions_are_skipped()
    {
        var rules = new IgnoreRules();
        rules.AddMercurial(["re:(", "re:ok"]);

        Assert.Equal(1, rules.Count);
    }

    [Fact]
    public void Bazaar_supports_regex_root_anchor_and_negation()
    {
        var rules = new IgnoreRules();
        rules.AddBazaar(["RE:lib/.*\\.o", "./root.txt", "*.tmp", "!keep.tmp"]);

        Assert.True(rules.Matches("lib/a/b.o", false));
        Assert.True(rules.Matches("root.txt", false));
        Assert.False(rules.Matches("a/root.txt", false));
        Assert.True(rules.Matches("a/x.tmp", false));
        Assert.False(rules.Matches("keep.tmp", false));
    }

    [Fact]
    public void Fossil_globs_are_split_by_comma_and_newline_and_star_crosses_folders()
    {
        var rules = new IgnoreRules();
        rules.AddFossil("*.o, build/*\n\"cache\"");

        Assert.True(rules.Matches("a/b.o", false));
        Assert.True(rules.Matches("build/x/y", false));
        Assert.True(rules.Matches("cache", true));
        Assert.Equal(3, rules.Count);
    }
}
