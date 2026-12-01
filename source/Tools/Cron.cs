using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

using SolventiusHarness.Core;

namespace SolventiusHarness.Tools;

public class Cron : ITool
{
    public Risk Risk { get; } = Risk.ReadOnly;
    public string Name => CronDefinition.Function!.Name!;
    public Tool Definition => CronDefinition;

    private static readonly Tool CronDefinition = new()
    {
        Type = "function",
        Function = new()
        {
            Name = "cron",
            Description = "Schedule prompts in this session with a cron expression (local time), while solv stays open. action create (expression, prompt, recurring), list, or delete (id).",
            Parameters = JsonNode
        .Parse(
            """
                    {
                    "type": "object",
                    "properties": {
                        "action":     {"type": "string",  "enum": ["create", "list", "delete"]},
                        "expression": {"type": "string",  "description": "create: 5 fields minute hour day month weekday, for example \"0 9 * * 1-5\""},
                        "prompt":     {"type": "string",  "description": "create: the prompt to run (plain text; /commands are refused)"},
                        "recurring":  {"type": "boolean", "description": "create: false = run once. Default true"},
                        "id":         {"type": "string",  "description": "delete: the job id from list"}
                        },
                    "required": ["action"]
                    }
                    """
        )!
        .AsObject(),
        },
    };

    public async Task<string> RunTool(Dictionary<string, JsonElement> args, ToolContext context, CancellationToken ct)
    {
        await Task.Yield();
        var toolArgs = new ToolArgs(args);
        var action = toolArgs.String("action");
        var expression = toolArgs.OptionalString("expression", "");
        var prompt = toolArgs.OptionalString("prompt", "");
        var recurring = toolArgs.Bool("recurring", true);
        var id = toolArgs.OptionalString("id", "");
        if (toolArgs.Error is { } error)
        {
            return error;
        }

        var scheduler = context.SessionData.Scheduler;
        switch (action.Trim().ToLowerInvariant())
        {
            case "create":
                if (string.IsNullOrWhiteSpace(prompt))
                {
                    return "error: create needs a prompt";
                }
                if (prompt.TrimStart().StartsWith('/'))
                {
                    return "error: a scheduled prompt cannot be a /command; only the user can schedule commands with /loop";
                }
                if (scheduler.CronJobs.Count >= Scheduler.MaxCronJobs)
                {
                    return $"error: at most {Scheduler.MaxCronJobs} jobs; delete one first";
                }
                if (CronExpression.Parse(expression, out var parseError) is not { } cron)
                {
                    return $"error: {parseError}";
                }
                if (cron.NextAfter(scheduler.Clock()) is null)
                {
                    return "error: this expression never fires";
                }
                var job = scheduler.AddCron(cron, prompt.Trim(), recurring, fromTool: true);
                return $"ok: job {job.Id} next runs {job.Next:yyyy-MM-dd HH:mm}{(recurring ? ", then on schedule" : ", once")}. Jobs run only while solv stays open and end when it quits.{Scheduler.NoWakeNote(context.Ui)}";
            case "list":
                var jobs = scheduler.CronJobs;
                if (jobs.Count == 0)
                {
                    return "no cron jobs";
                }
                var text = new StringBuilder();
                foreach (var j in jobs.OrderBy(j => j.Next))
                {
                    text.Append($"{j.Id}  {j.Expression.Text}  next {j.Next:yyyy-MM-dd HH:mm}{(j.Recurring ? "" : " (once)")}  {j.Prompt}\n");
                }
                return text.ToString().TrimEnd();
            case "delete":
                return scheduler.RemoveCron(id.Trim()) ? $"ok: job {id.Trim()} deleted" : $"error: no job {id}. action list shows them";
            default:
                return "error: action must be create, list or delete";
        }
    }
}
