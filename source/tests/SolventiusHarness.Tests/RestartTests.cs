using SolventiusHarness.Core;

namespace SolventiusHarness.Tests;

public class RestartTests
{
    [Theory]
    [InlineData(new string[0], "abc", new[] { "--resume", "abc" })]
    [InlineData(new[] { "--web" }, "abc", new[] { "--web", "--resume", "abc" })]
    [InlineData(new[] { "--resume", "old", "--workspace", "D:/x" }, "abc", new[] { "--workspace", "D:/x", "--resume", "abc" })]
    [InlineData(new[] { "--resume", "--web" }, "abc", new[] { "--web", "--resume", "abc" })]
    [InlineData(new[] { "--continue", "--model", "3" }, "abc", new[] { "--resume", "abc" })]
    [InlineData(new[] { "--setup", "claude" }, "abc", new[] { "--resume", "abc" })]
    [InlineData(new[] { "--setup", "--web" }, null, new[] { "--web" })]
    [InlineData(new[] { "--workspace", "D:/x" }, null, new[] { "--workspace", "D:/x" })]
    public void Arguments_resume_this_session(string[] args, string? id, string[] expected)
    {
        Assert.Equal(expected, Restart.Arguments(args, id));
    }

    [Theory]
    [InlineData(new string[0], null, new[] { "--workspace", "D:/new" })]
    [InlineData(new[] { "--workspace", "D:/old", "--web" }, null, new[] { "--web", "--workspace", "D:/new" })]
    [InlineData(new[] { "--workspace", "D:/old", "--workspace", "D:/older" }, "abc", new[] { "--workspace", "D:/new", "--resume", "abc" })]
    [InlineData(new[] { "--resume", "old", "--workspace", "D:/old" }, "abc", new[] { "--workspace", "D:/new", "--resume", "abc" })]
    public void Arguments_start_in_the_current_workspace(string[] args, string? id, string[] expected)
    {
        Assert.Equal(expected, Restart.Arguments(args, id, "D:/new"));
    }

    [Fact]
    public void Start_info_runs_this_program_in_the_same_console()
    {
        var start = Restart.StartInfo(["--resume", "abc"]);

        Assert.False(start.UseShellExecute);
        Assert.False(start.RedirectStandardInput);
        Assert.False(start.RedirectStandardOutput);
        Assert.False(start.CreateNoWindow);
        Assert.Equal(Directory.GetCurrentDirectory(), start.WorkingDirectory);
        Assert.Equal(["--resume", "abc"], start.ArgumentList.TakeLast(2));
    }
}
