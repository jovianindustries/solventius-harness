using System.Text.Json;
using System.Text.Json.Nodes;

using SolventiusHarness.Core;

namespace SolventiusHarness.Tools;

public class SpawnAgent : ITool
{
    public Risk Risk { get; } = Risk.ReadOnly;
    public string Name => SpawnAgentDefinition.Function!.Name!;
    public Tool Definition => SpawnAgentDefinition;

    private static readonly Tool SpawnAgentDefinition = new()
    {
        Type = "function",
        Function = new()
        {
            Name = "spawn_agent",
            Description = "Give a self-contained task to a sub-agent. It starts with an empty context, uses the same tools and runs in the background; its short summary arrives later as a message, so its file reads and searches do not fill your context. You can start several at once. It sees nothing but prompt: put every fact it needs there. Good for exploring (find, read and summarize) or for one separate change. You may delegate simple, well-bounded tasks without being asked; mark them simple.",
            Parameters = JsonNode
        .Parse(
            """
                    {
                    "type": "object",
                    "properties": {
                        "description": {"type": "string",  "description": "3 to 5 words, shown to the user"},
                        "prompt":      {"type": "string",  "description": "The full task and what the answer must contain"},
                        "model":       {"type": "string",  "description": "Only when the user names a model for this task. Default: the current model"},
                        "simple":      {"type": "boolean", "description": "True for a simple, well-bounded task. Default false"},
                        "user_asked":  {"type": "boolean", "description": "True only when the user explicitly asked for sub-agents in this request. Default false"}
                        },
                    "required": ["description", "prompt"]
                    }
                    """
        )!
        .AsObject(),
        },
    };

    public async Task<string> RunTool(Dictionary<string, JsonElement> args, ToolContext context, CancellationToken ct)
    {
        var toolArgs = new ToolArgs(args);
        var description = toolArgs.String("description");
        var prompt = toolArgs.String("prompt");
        var model = toolArgs.OptionalString("model", "");
        var simple = toolArgs.Bool("simple", false);
        var userAsked = toolArgs.Bool("user_asked", false);
        if (toolArgs.Error is { } error)
        {
            return error;
        }

        if (string.IsNullOrWhiteSpace(prompt))
        {
            return "error: prompt must not be empty";
        }
        if (context.RunSubAgent is not { } run)
        {
            return "error: a sub-agent cannot start another sub-agent. Do the task yourself.";
        }

        string label = string.IsNullOrWhiteSpace(description) ? "sub-agent" : description.Trim();
        return await run(new SubAgentRequest(label, prompt, string.IsNullOrWhiteSpace(model) ? null : model.Trim(), simple, userAsked), ct);
    }
}
