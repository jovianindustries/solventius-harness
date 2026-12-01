using SolventiusHarness.Core;
using SolventiusHarness.Tools;

namespace SolventiusHarness.Tests;

public class ReviewFixesTests : IDisposable
{
    private readonly TestWorkspace _ws = new();

    public void Dispose()
    {
        _ws.Dispose();
    }

    private static ToolCall Call(string name, string? arguments)
    {
        return new ToolCall { Id = "1", Function = new FunctionCall { Name = name, Arguments = arguments } };
    }

    [Theory]
    [InlineData("null")]
    [InlineData("[1, 2]")]
    [InlineData("\"text\"")]
    public void Arguments_that_are_not_an_object_become_empty(string arguments)
    {
        var reply = new Message { Role = Role.Assistant, ToolCalls = [Call("read_file", arguments)] };

        Assert.Equal("{}", ToolCalls.WithValidArguments(reply).ToolCalls![0].Function!.Arguments);
    }

    [Fact]
    public async Task A_tool_call_with_null_arguments_gets_an_error_instead_of_a_crash()
    {
        var runner = new ToolRunner(new Logger.Logger());

        string result = await runner.RunAsync(Call("read_file", "null"), [new ReadFile()], _ws.Context, new ToolApproval(_ws.Session, new FakeUi()), null, null, TestContext.Current.CancellationToken);

        Assert.Equal("error: the tool arguments must be a JSON object.", result);
    }

    [Fact]
    public void Stop_after_dispose_does_not_throw()
    {
        var budget = new HeadlessBudget(TimeSpan.FromMinutes(1));
        budget.Dispose();

        budget.Stop();
        budget.Dispose();
    }

    [Fact]
    public void Restricted_mode_does_not_ask_to_pre_approve_file_tools_for_a_sub_agent()
    {
        _ws.Session.SetSessionMode(SessionMode.Restricted);
        var approval = new ToolApproval(_ws.Session, new FakeUi());

        Assert.False(approval.CouldAsk([new CreateFile(), new EditFile(), new DeleteFileOrFolder()]));
    }

    [Fact]
    public void Usage_models_is_a_copy()
    {
        var usage = new SessionUsage();
        usage.Add("m", new Usage { PromptTokens = 10 });
        var snapshot = usage.Models;

        usage.Add("m", new Usage { PromptTokens = 5 });

        Assert.Equal(10, snapshot["m"].Input);
        Assert.Equal(15, usage.Models["m"].Input);
    }

    [Fact]
    public void Deleting_the_folder_that_holds_global_skills_counts_as_a_global_skill_change()
    {
        string skills = _ws.Session.GlobalSkillsFolder;

        Assert.True(_ws.Context.TargetsGlobalSkills(skills, orHoldsThem: true));
        Assert.True(_ws.Context.TargetsGlobalSkills(Path.GetDirectoryName(skills)!, orHoldsThem: true));
        Assert.False(_ws.Context.TargetsGlobalSkills(Path.GetDirectoryName(skills)!));
        Assert.False(_ws.Context.TargetsGlobalSkills("src/a.cs", orHoldsThem: true));
    }

    [Fact]
    public void A_long_path_prefix_does_not_hide_a_global_skill()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows path prefix");

        Assert.True(_ws.Context.TargetsGlobalSkills(@"\\?\" + Path.Combine(_ws.Session.GlobalSkillsFolder, "g", "SKILL.md")));
    }
}
