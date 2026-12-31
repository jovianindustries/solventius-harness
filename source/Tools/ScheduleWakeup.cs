using System.Text.Json;
using System.Text.Json.Nodes;

using SolventiusHarness.Core;

namespace SolventiusHarness.Tools;

public class ScheduleWakeup : ITool
{
    public Risk Risk { get; } = Risk.ReadOnly;
    public string Name => ScheduleWakeupDefinition.Function!.Name!;
    public Tool Definition => ScheduleWakeupDefinition;

    private static readonly Tool ScheduleWakeupDefinition = new()
    {
        Type = "function",
        Function = new()
        {
            Name = "schedule_wakeup",
            Description = "Run a prompt again later in this session, while solv stays open: used by /loop without an interval to pick the next delay. One wake-up at a time; a new call replaces it. stop ends the loop.",
            Parameters = JsonNode
        .Parse(
            """
                    {
                    "type": "object",
                    "properties": {
                        "delay_seconds": {"type": "integer", "description": "Seconds from now, 60 to 3600"},
                        "prompt":        {"type": "string",  "description": "The prompt to run then (pass the /loop prompt again to continue the loop)"},
                        "reason":        {"type": "string",  "description": "One short sentence: why this delay"},
                        "stop":          {"type": "boolean", "description": "true ends the loop; the other fields are then ignored"}
                        },
                    "required": []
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
        var stop = toolArgs.Bool("stop", false);
        var delay = toolArgs.Int("delay_seconds", 0);
        var prompt = toolArgs.OptionalString("prompt", "");
        var reason = toolArgs.OptionalString("reason", "");
        if (toolArgs.Error is { } error)
        {
            return error;
        }

        var scheduler = context.SessionData.Scheduler;
        if (stop)
        {
            return scheduler.StopLoop() ? "ok: loop stopped; nothing is scheduled" : "ok: nothing was scheduled";
        }
        if (delay <= 0 || string.IsNullOrWhiteSpace(prompt))
        {
            return "error: give delay_seconds (60 to 3600) and prompt, or stop: true";
        }

        bool fromTool = !scheduler.IsLoopPrompt(prompt.Trim());
        if (fromTool && prompt.TrimStart().StartsWith('/'))
        {
            return "error: a scheduled prompt cannot be a /command unless it is the prompt of the user's /loop";
        }
        var wait = Scheduler.Clamp(delay);
        var due = scheduler.SetWakeup(wait, prompt.Trim(), reason.Trim().Length > 0 ? reason.Trim() : "scheduled wake-up", fromTool, isLoop: scheduler.Loop is { Interval: null });
        string clamped = wait.TotalSeconds != delay ? $" (clamped from {delay} s)" : "";
        return $"ok: wake-up at {due:HH:mm:ss}, in {Scheduler.Format(wait)}{clamped}. It runs only while solv stays open.{Scheduler.NoWakeNote(context.Ui)}";
    }
}
