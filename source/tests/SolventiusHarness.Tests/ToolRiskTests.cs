using SolventiusHarness.Tools;

namespace SolventiusHarness.Tests;

public class ToolRiskTests
{
    public static TheoryData<ITool, string, Risk> Tools => new()
    {
        { new ReadFile(), "read_file", Risk.ReadOnly },
        { new ListDirectory(), "list_dir", Risk.ReadOnly },
        { new Grep(), "grep", Risk.ReadOnly },
        { new Glob(), "glob", Risk.ReadOnly },
        { new WebSearch(), "web_search", Risk.ReadOnly },
        { new WebFetch(), "web_fetch", Risk.ReadOnly },
        { new AskUserQuestion(), "ask_user_question", Risk.ReadOnly },
        { new ReportFindings(), "report_findings", Risk.ReadOnly },
        { new EnterPlanMode(), "enter_plan_mode", Risk.ReadOnly },
        { new ToolSearch(), "tool_search", Risk.ReadOnly },
        { new ScheduleWakeup(), "schedule_wakeup", Risk.ReadOnly },
        { new Cron(), "cron", Risk.ReadOnly },
        { new ExitPlanMode(), "exit_plan_mode", Risk.ReadOnly },
        { new SpawnAgent(), "spawn_agent", Risk.ReadOnly },
        { new UseSkill(), "use_skill", Risk.ReadOnly },
        { new Memory(), "memory", Risk.Write },
        { new CreateFile(), "create_file", Risk.Write },
        { new EditFile(), "edit_file", Risk.Write },
        { new DeleteFileOrFolder(), "delete_file_or_folder", Risk.Destructive },
        { new GenerateImage(), "generate_image", Risk.Write },
        { new RunShell(), "run_shell", Risk.Destructive }
    };

    [Fact]
    public void The_risk_table_lists_every_registered_tool()
    {
        var listed = Tools.Select(row => row.Data.Item1.Name).Order().ToList();

        Assert.Equal(ToolRegistry.All().Select(t => t.Name).Order().ToList(), listed);
    }

    [Theory]
    [MemberData(nameof(Tools))]
    public void Every_tool_declares_the_risk_from_the_design(ITool tool, string name, Risk risk)
    {
        Assert.Equal(name, tool.Name);
        Assert.Equal(risk, tool.Risk);
    }

    [Theory]
    [MemberData(nameof(Tools))]
    public void Every_tool_schema_is_an_object_with_required_fields_that_exist(ITool tool, string name, Risk risk)
    {
        var parameters = tool.Definition.Function!.Parameters!;
        var properties = parameters["properties"]!.AsObject();

        Assert.True(Enum.IsDefined(risk));
        Assert.Equal("function", tool.Definition.Type);
        Assert.Equal("object", (string?)parameters["type"]);
        Assert.False(string.IsNullOrWhiteSpace(tool.Definition.Function.Description));
        foreach (var required in parameters["required"]!.AsArray())
        {
            Assert.True(properties.ContainsKey((string)required!), $"{name}: required '{required}' is not a property");
        }
    }
}
