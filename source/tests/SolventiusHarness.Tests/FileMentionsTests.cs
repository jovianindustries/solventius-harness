using SolventiusHarness.Core;

namespace SolventiusHarness.Tests;

public class FileMentionsTests : IDisposable
{
    private readonly TestWorkspace _ws = new();

    public void Dispose()
    {
        _ws.Dispose();
    }

    private (string Text, List<string> Warnings) Expand(string message, int maxChars = 60000)
    {
        return FileMentions.Expand(message, _ws.Root, path => _ws.Context.ResolveInWorkspace(path), maxChars);
    }

    [Fact]
    public void Mention_is_replaced_by_the_path_and_the_file_is_appended()
    {
        _ws.Write("src/a.cs", "int a;");

        var (text, warnings) = Expand("explain @src/a.cs, please");

        Assert.Equal("explain src/a.cs, please\n\nsrc/a.cs:\n```cs\nint a;\n```", text);
        Assert.Empty(warnings);
    }

    [Fact]
    public void Same_file_twice_is_attached_once()
    {
        _ws.Write("a.txt", "A");

        var (text, _) = Expand("@a.txt and @a.txt");

        Assert.Equal("a.txt and a.txt\n\na.txt:\n```txt\nA\n```", text);
    }

    [Fact]
    public void Unknown_names_and_email_addresses_stay_as_typed()
    {
        var (text, warnings) = Expand("ask @someone or mail a@b.com");

        Assert.Equal("ask @someone or mail a@b.com", text);
        Assert.Empty(warnings);
    }

    [Fact]
    public void Folder_is_not_attached()
    {
        _ws.Write("src/a.cs", "int a;");

        var (text, _) = Expand("look in @src");

        Assert.Equal("look in @src", text);
    }

    [Fact]
    public void File_outside_the_workspace_is_refused_with_a_warning()
    {
        string outside = Path.Combine(Path.GetDirectoryName(_ws.Root)!, "solv-outside-" + Guid.NewGuid().ToString("N") + ".txt");
        File.WriteAllText(outside, "secret");
        try
        {
            var (text, warnings) = Expand($"read @../{Path.GetFileName(outside)}");

            Assert.DoesNotContain("secret", text);
            Assert.Contains(warnings, w => w.Contains("outside the workspace"));
        }
        finally
        {
            File.Delete(outside);
        }
    }

    [Fact]
    public void Binary_file_is_not_attached_and_warns()
    {
        File.WriteAllBytes(_ws.PathOf("a.bin"), [1, 0, 2]);

        var (text, warnings) = Expand("what is @a.bin");

        Assert.Equal("what is @a.bin", text);
        Assert.Contains(warnings, w => w.StartsWith("@a.bin not attached:"));
    }

    [Fact]
    public void Long_file_is_cut_at_the_read_limit()
    {
        _ws.Write("big.txt", new string('x', 5000));

        var (text, _) = Expand("@big.txt", maxChars: 4000);

        Assert.Contains("[cut at 4000 characters; read_file big.txt for the rest]", text);
        Assert.DoesNotContain(new string('x', 4001), text);
    }
}
