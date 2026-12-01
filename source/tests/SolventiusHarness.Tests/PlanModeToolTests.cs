using System.Text.Json;

using SolventiusHarness.Core;
using SolventiusHarness.Tools;

namespace SolventiusHarness.Tests;

public class PlanModeToolTests : IDisposable
{
    private readonly TestWorkspace _ws = new();
    private readonly FakeUi _ui = new();

    public void Dispose()
    {
        _ws.Dispose();
    }

    private SessionMode Mode => _ws.Session.GetCurrentSessionRiskSet!.SessionMode;

    private Task<string> Run(ITool tool, string? answer, string json = "{}", bool withUi = true)
    {
        _ui.AskAnswer = answer;
        var context = new ToolContext(new HarnessSettings(), _ws.Session, new HttpClient(), withUi ? _ui : null);
        var args = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json)!;
        return tool.RunTool(args, context, TestContext.Current.CancellationToken);
    }

    private static string PlanArgs(string plan)
    {
        return JsonSerializer.Serialize(new { plan });
    }

    [Theory]
    [InlineData("1")]
    [InlineData("yes, plan first")]
    public async Task Enter_switches_to_plan_mode_when_the_user_agrees(string answer)
    {
        _ws.Session.SetSessionMode(SessionMode.Auto);

        var result = await Run(new EnterPlanMode(), answer);

        Assert.StartsWith("ok: plan mode on", result);
        Assert.Equal(SessionMode.Plan, Mode);
        Assert.Equal(SessionMode.Auto, _ws.Session.ModeBeforePlan);
    }

    [Theory]
    [InlineData("2", "cancelled: the user wants you to continue without a plan")]
    [InlineData("", "cancelled: the user wants you to continue without a plan")]
    [InlineData("just do it", "cancelled: the user wants you to continue without a plan. They said: just do it")]
    public async Task Enter_keeps_the_mode_when_the_user_declines(string answer, string expected)
    {
        _ws.Session.SetSessionMode(SessionMode.Edit);

        Assert.Equal(expected, await Run(new EnterPlanMode(), answer));
        Assert.Equal(SessionMode.Edit, Mode);
    }

    [Fact]
    public async Task Enter_in_plan_mode_is_an_error_and_asks_nothing()
    {
        _ws.Session.SetSessionMode(SessionMode.Plan);

        Assert.StartsWith("error: already in plan mode", await Run(new EnterPlanMode(), "1"));
        Assert.Empty(_ui.ChoiceAsks);
    }

    [Fact]
    public async Task Enter_without_a_user_is_an_error()
    {
        Assert.StartsWith("error: no user is present", await Run(new EnterPlanMode(), "1", withUi: false));
    }

    [Fact]
    public async Task Exit_outside_plan_mode_is_an_error()
    {
        _ws.Session.SetSessionMode(SessionMode.Edit);

        Assert.StartsWith("error: not in plan mode", await Run(new ExitPlanMode(), "1", PlanArgs("1. do it")));
    }

    [Fact]
    public async Task Exit_needs_a_plan()
    {
        _ws.Session.SetSessionMode(SessionMode.Plan);

        Assert.Equal("error: plan must not be empty", await Run(new ExitPlanMode(), "1", PlanArgs("  ")));
    }

    [Fact]
    public async Task Exit_shows_the_plan_and_offers_the_mode_from_before_first()
    {
        _ws.Session.SetSessionMode(SessionMode.Auto);
        await Run(new EnterPlanMode(), "1");

        var result = await Run(new ExitPlanMode(), "1", PlanArgs("1. Change Grep.cs\n2. Run the tests"));

        Assert.Contains(_ui.Replies, r => r.Contains("1. Change Grep.cs"));
        Assert.Equal(4, _ui.ChoiceAsks[^1].Options);
        Assert.StartsWith("ok: plan approved, mode is now Auto.", result);
        Assert.Equal(SessionMode.Auto, Mode);
        Assert.Null(_ws.Session.ModeBeforePlan);
    }

    [Fact]
    public async Task Approved_plan_is_saved_in_the_workspace_plans_folder()
    {
        _ws.Session.SetSessionMode(SessionMode.Plan);

        var result = await Run(new ExitPlanMode(), "Approve, Manual mode", PlanArgs("the plan"));

        Assert.Equal(SessionMode.Manual, Mode);
        var file = Assert.Single(Directory.GetFiles(Path.Combine(_ws.Root, _ws.Session.ConfigFolder, ExitPlanMode.PlansFolder)));
        Assert.Equal("the plan\n", File.ReadAllText(file));
        Assert.Contains(Path.GetFileName(file), result);
    }

    [Theory]
    [InlineData("4", "rejected: the user wants to keep planning")]
    [InlineData("", "rejected: the user wants to keep planning")]
    [InlineData("add tests first", "rejected: the user wants changes: add tests first.")]
    public async Task Rejected_plan_stays_in_plan_mode(string answer, string expected)
    {
        _ws.Session.SetSessionMode(SessionMode.Plan);

        var result = await Run(new ExitPlanMode(), answer, PlanArgs("the plan"));

        Assert.StartsWith(expected, result);
        Assert.Equal(SessionMode.Plan, Mode);
        Assert.False(Directory.Exists(Path.Combine(_ws.Root, _ws.Session.ConfigFolder, ExitPlanMode.PlansFolder)));
    }

    [Fact]
    public void Plan_mode_tools_are_registered()
    {
        var tools = ToolRegistry.All();

        Assert.Contains(tools, t => t is EnterPlanMode);
        Assert.Contains(tools, t => t is ExitPlanMode);
    }
}
