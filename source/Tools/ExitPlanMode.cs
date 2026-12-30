using System.Text.Json;
using System.Text.Json.Nodes;

using SolventiusHarness.Core;

namespace SolventiusHarness.Tools;

public class ExitPlanMode : ITool
{
    public const string KeepPlanning = "Keep planning";
    public const string PlansFolder = "plans";

    private static readonly SessionMode[] Targets = [SessionMode.Edit, SessionMode.Auto, SessionMode.Manual];

    public Risk Risk { get; } = Risk.ReadOnly;
    public string Name => ExitPlanModeDefinition.Function!.Name!;
    public Tool Definition => ExitPlanModeDefinition;

    private static readonly Tool ExitPlanModeDefinition = new()
    {
        Type = "function",
        Function = new()
        {
            Name = "exit_plan_mode",
            Description = "In Plan mode, present your finished plan to the user for approval. If approved, the mode changes and you do the plan; if not, you get the user's feedback and revise it.",
            Parameters = JsonNode
        .Parse(
            """
                    {
                    "type": "object",
                    "properties": {
                        "plan": {"type": "string", "description": "The plan in Markdown: the steps, the files to change, how to check the result"}
                        },
                    "required": ["plan"]
                    }
                    """
        )!
        .AsObject(),
        },
    };

    public async Task<string> RunTool(Dictionary<string, JsonElement> args, ToolContext context, CancellationToken ct)
    {
        var toolArgs = new ToolArgs(args);
        var plan = toolArgs.String("plan");
        if (toolArgs.Error is { } error)
        {
            return error;
        }
        if (string.IsNullOrWhiteSpace(plan))
        {
            return "error: plan must not be empty";
        }

        var session = context.SessionData;
        if (session.GetCurrentSessionRiskSet?.SessionMode != SessionMode.Plan)
        {
            return "error: not in plan mode. Do the work in the current mode.";
        }
        if (context.Ui is not { } ui)
        {
            return "error: no user is present to approve the plan";
        }

        var first = session.ModeBeforePlan is { } before && Targets.Contains(before) ? before : SessionMode.Edit;
        var order = Targets.OrderBy(m => m == first ? 0 : 1).ToList();
        var options = order.Select(m => ($"Approve, {m} mode", session.SessionRiskSets.FirstOrDefault(s => s.SessionMode == m)?.Description ?? "")).ToList();
        options.Add((KeepPlanning, "stay in Plan mode; type what to change instead"));

        ui.ShowReply(plan.Trim());
        var answer = (await ui.AskChoiceAsync("Approve this plan?", options, false, ct))?.Trim() ?? "";
        int chosen = ChoiceIndex(answer, options.Select(o => o.Item1).ToList());
        if (chosen < 0 || chosen >= order.Count)
        {
            return chosen < 0 && answer.Length > 0
                ? $"rejected: the user wants changes: {answer}. Revise the plan and call exit_plan_mode again."
                : "rejected: the user wants to keep planning. Ask what to change, or refine the plan and call exit_plan_mode again.";
        }

        var mode = order[chosen];
        string? saved = Save(context, plan);
        session.ModeBeforePlan = null;
        session.SetSessionMode(mode);
        return $"ok: plan approved, mode is now {mode}.{(saved != null ? $" Plan saved to {saved}." : "")} Do the plan now.";
    }

    public static int ChoiceIndex(string answer, IReadOnlyList<string> labels)
    {
        if (int.TryParse(answer, out int number) && number >= 1 && number <= labels.Count)
        {
            return number - 1;
        }
        for (int i = 0; i < labels.Count; i++)
        {
            if (labels[i].Equals(answer, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }
        return -1;
    }

    private static string? Save(ToolContext context, string plan)
    {
        if (context.SessionData.WorkspaceRoot is not { } root)
        {
            return null;
        }
        string config = Path.Combine(root, context.SessionData.ConfigFolder);
        string folder = Path.Combine(config, PlansFolder);
        if (ToolContext.IsLink(config) || ToolContext.IsLink(folder))
        {
            return null;
        }
        try
        {
            Directory.CreateDirectory(folder);
            string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            byte[] data = System.Text.Encoding.UTF8.GetBytes(plan.Trim() + "\n");
            for (int number = 1; ; number++)
            {
                string name = number == 1 ? $"{stamp}.md" : $"{stamp}-{number}.md";
                string path = Path.Combine(folder, name);
                if (File.Exists(path) || ToolContext.IsLink(path))
                {
                    continue;
                }
                FileStream stream;
                try
                {
                    stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
                }
                catch (IOException) when (File.Exists(path))
                {
                    continue;
                }
                using (stream)
                {
                    stream.Write(data);
                }
                return $"{context.SessionData.ConfigFolder}/{PlansFolder}/{name}";
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
