using SolventiusHarness.Core;

namespace SolventiusHarness.Tests;

public class SecretsTests
{
    private static string NewKey()
    {
        return "key-" + Guid.NewGuid().ToString("N");
    }

    [Fact]
    public void Added_value_is_hidden_everywhere_in_the_text()
    {
        string key = NewKey();
        Secrets.Add(key);

        Assert.Equal("a [hidden] b [hidden]", Secrets.Hide($"a {key} b {key}"));
    }

    [Fact]
    public void Whitespace_only_values_are_ignored()
    {
        Secrets.Add("            ");

        Assert.Equal("            indented", Secrets.Hide("            indented"));
    }

    [Fact]
    public void Short_values_are_ignored()
    {
        Secrets.Add("short");

        Assert.Equal("a short text", Secrets.Hide("a short text"));
    }

    [Fact]
    public void Null_and_empty_are_safe()
    {
        Secrets.Add(null);
        Secrets.Add("");

        Assert.Equal("", Secrets.Hide(null));
        Assert.Equal("", Secrets.Hide(""));
    }

    [Fact]
    public void Adding_twice_hides_once()
    {
        string key = NewKey();
        Secrets.Add(key);
        Secrets.Add(key);

        Assert.Equal("[hidden]", Secrets.Hide(key));
    }

    [Fact]
    public void Longer_key_that_contains_a_shorter_one_is_hidden_whole()
    {
        string shortKey = NewKey();
        string longKey = shortKey + "-extra";
        Secrets.Add(shortKey);
        Secrets.Add(longKey);

        Assert.Equal("x [hidden] y", Secrets.Hide($"x {longKey} y"));
    }

    [Fact]
    public void Text_without_keys_is_unchanged()
    {
        Secrets.Add(NewKey());

        Assert.Equal("nothing to see", Secrets.Hide("nothing to see"));
    }

    [Fact]
    public void Added_value_is_trimmed_before_hiding()
    {
        string key = NewKey();
        Secrets.Add($"  {key}\n");

        Assert.Equal("x [hidden] y", Secrets.Hide($"x {key} y"));
    }
}
