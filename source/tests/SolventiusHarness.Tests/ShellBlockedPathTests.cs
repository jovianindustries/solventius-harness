using System.Text.Json;

using SolventiusHarness.Tools;

namespace SolventiusHarness.Tests;

public class ShellBlockedPathTests : IDisposable
{
    private readonly TestWorkspace _ws = new();

    public ShellBlockedPathTests()
    {
        _ws.Write(".solv/.ignore", "secrets/\n*.pem\n");
        _ws.Write("secrets/nda.txt", "x");
        _ws.Write("src/app.cs", "x");
    }

    public void Dispose()
    {
        _ws.Dispose();
    }

    private string? Check(string command)
    {
        var args = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(JsonSerializer.Serialize(new { command }))!;
        return RunShell.BlockedPathIn(args, _ws.Context);
    }

    [Theory]
    [InlineData("cat secrets/nda.txt", "secrets/nda.txt")]
    [InlineData("Get-Content secrets\\nda.txt", "secrets\\nda.txt")]
    [InlineData("cd secrets && ls", "secrets")]
    [InlineData("type \"secrets/nda.txt\"", "secrets/nda.txt")]
    [InlineData("cat secrets/*", "secrets/*")]
    [InlineData("openssl x509 -in key.pem", "key.pem")]
    [InlineData("grep --file=secrets/nda.txt src", "secrets/nda.txt")]
    [InlineData("git log | tee secrets/", "secrets/")]
    [InlineData("cat .solv/.ignore", ".solv/.ignore")]
    [InlineData("git show HEAD:secrets/nda.txt", "secrets/nda.txt")]
    [InlineData("git show main~2:certs/key.pem", "main~2:certs/key.pem")]
    [InlineData("git show :secrets/nda.txt", "secrets/nda.txt")]
    [InlineData("cat {secrets/nda.txt,src/app.cs}", "secrets/nda.txt")]
    [InlineData("Get-Content \u201csecrets/nda.txt\u201d", "secrets/nda.txt")]
    public void A_blocked_path_in_the_command_is_found(string command, string expected)
    {
        Assert.Equal(expected, Check(command));
    }

    [Theory]
    [InlineData("cat src/app.cs")]
    [InlineData("git status")]
    [InlineData("ls -la .")]
    [InlineData("dotnet test --filter-class *GrepTests")]
    public void Commands_without_a_blocked_path_pass(string command)
    {
        Assert.Null(Check(command));
    }

    [Fact]
    public void Checking_does_not_mark_the_turn_as_refused()
    {
        Check("cat secrets/nda.txt");

        Assert.False(_ws.Context.PathRefused);
    }

    [Fact]
    public void Extended_prefix_blocked_path_is_caught_on_windows()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }
        string extended = @"\\?\" + _ws.PathOf("secrets/nda.txt");

        Assert.True(_ws.Context.IsBlockedPath(extended));
        Assert.Equal(extended, Check($"Get-Content {extended}"));
    }
}
