using SolventiusHarness.Core;

namespace SolventiusHarness.Tests;

public class OutputRepeatGuardTests
{
    private const string Failed = "exit code: 1\nall tests failed: decompressed output does not match the input file";

    private readonly OutputRepeatGuard _guard = new();

    private static ToolCall Call(string tool, string arguments = "{}")
    {
        return new ToolCall { Id = "1", Function = new FunctionCall { Name = tool, Arguments = arguments } };
    }

    private bool Shell(string result, int n = 0)
    {
        return _guard.IsStuck(Call("run_shell", $"{{\"command\":\"gcc enc{n}.c\"}}"), result);
    }

    [Fact]
    public void Fourth_identical_output_in_a_row_is_stuck()
    {
        Assert.False(Shell(Failed, 1));
        Assert.False(Shell(Failed, 2));
        Assert.False(Shell(Failed, 3));
        Assert.True(Shell(Failed, 4));
    }

    [Fact]
    public void Outputs_that_differ_only_in_numbers_count_as_the_same()
    {
        for (int i = 0; i < 3; i++)
        {
            Assert.False(Shell($"exit code: {i}\n-rw-r--r-- 1 root root {2500 + i} Nov 28 12:0{i} comp.c"));
        }
        Assert.True(Shell("exit code: 9\n-rw-r--r-- 1 root root 2999 Nov 28 13:59 comp.c"));
    }

    [Fact]
    public void Other_tools_in_between_do_not_reset_the_count()
    {
        Shell(Failed);
        Shell(Failed);
        Assert.False(_guard.IsStuck(Call("edit_file"), "ok: edited comp.c"));
        Shell(Failed);

        Assert.True(Shell(Failed));
    }

    [Fact]
    public void Other_tools_never_count()
    {
        for (int i = 0; i < 6; i++)
        {
            Assert.False(_guard.IsStuck(Call("read_file"), Failed));
        }
    }

    [Fact]
    public void Short_outputs_never_count()
    {
        for (int i = 0; i < 6; i++)
        {
            Assert.False(Shell("exit code: 0\n"));
            Assert.False(Shell("exit code: 0"));
        }
    }

    [Fact]
    public void A_different_output_resets_the_count()
    {
        Shell(Failed);
        Shell(Failed);
        Shell(Failed);
        Assert.False(Shell("exit code: 0\nall tests passed, the encoder output decompresses correctly"));

        Assert.False(Shell(Failed));
    }

    [Fact]
    public void After_a_note_the_next_one_comes_after_four_more()
    {
        for (int i = 0; i < 4; i++)
        {
            Shell(Failed);
        }

        Assert.False(Shell(Failed));
        Assert.False(Shell(Failed));
        Assert.False(Shell(Failed));
        Assert.True(Shell(Failed));
    }

    [Fact]
    public void Reset_starts_the_count_again()
    {
        Shell(Failed);
        Shell(Failed);
        Shell(Failed);
        _guard.Reset();

        Assert.False(Shell(Failed));
    }
}
