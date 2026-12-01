using System.Text.Json;
using System.Text.Json.Nodes;

using SolventiusHarness.Core;

namespace SolventiusHarness.Tools;

public class EnterPlanMode : ITool
{
    public const string YesLabel = "Yes, plan first";
    public const string NoLabel = "No, continue";

    public Risk Risk { get; } = Risk.ReadOnly;
    public string Name => EnterPlanModeDefinition.Function!.Name!;
    public Tool Definition => EnterPlanModeDefinition;

    private static readonly Tool EnterPlanModeDefinition = new()
    {
        Type = "function",
        Function = new()
        {
            Name = "enter_plan_mode",
            Description = "Ask the user to switch to Plan mode before a large or unclear change: you then only read and explore, and present a plan with exit_plan_mode before you change anything.",
            Parameters = JsonNode.Parse("""{"type": "object", "properties": {}, "required": []}""")!.AsObject(),
        },
    };

    public async Task<string> RunTool(Dictionary<string, JsonElement> args, ToolContext context, CancellationToken ct)
    {
        var session = context.SessionData;
        var current = session.GetCurrentSessionRiskSet?.SessionMode;
        if (current == SessionMode.Plan)
        {
            return "error: already in plan mode. Explore, then call exit_plan_mode with your plan.";
        }
        if (context.Ui is not { } ui)
        {
            return "error: no user is present; continue without plan mode";
        }

        var answer = await ui.AskChoiceAsync("The model wants to plan first. Switch to Plan mode (read-only until you approve a plan)?",
            [(YesLabel, "read and plan, no changes"), (NoLabel, $"stay in {current} mode")], false, ct);
        var text = answer?.Trim() ?? "";
        int chosen = ExitPlanMode.ChoiceIndex(text, [YesLabel, NoLabel]);
        if (chosen != 0)
        {
            return chosen == 1 || text.Length == 0
                ? "cancelled: the user wants you to continue without a plan"
                : $"cancelled: the user wants you to continue without a plan. They said: {text}";
        }

        session.ModeBeforePlan = current;
        session.SetSessionMode(SessionMode.Plan);
        return "ok: plan mode on. Read and explore only; do not change files. When the plan is ready, call exit_plan_mode with it.";
    }
}
