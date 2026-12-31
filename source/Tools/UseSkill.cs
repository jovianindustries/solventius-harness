using System.Text.Json;
using System.Text.Json.Nodes;

using SolventiusHarness.Core;
namespace SolventiusHarness.Tools;

public class UseSkill : ITool
{
    public Risk Risk { get; } = Risk.ReadOnly;
    public string Name => UseSkillDefinition.Function!.Name!;
    public Tool Definition => UseSkillDefinition;

    private static readonly Tool UseSkillDefinition = new()
    {
        Type = "function",
        Function = new()
        {
            Name = "use_skill",
            Description = "Load the instructions of a skill from the Skills list in the system prompt, or read an extra file of that skill",
            Parameters = JsonNode
        .Parse(
            """
                    {
                    "type": "object",
                    "properties": {
                        "name":       {"type": "string",  "description": "Skill name from the Skills list"},
                        "arguments":  {"type": "string",  "description": "Optional text for the skill, for example a file name"},
                        "file":       {"type": "string",  "description": "Optional extra file to read, relative to the skill folder"},
                        "start_line": {"type": "integer", "description": "First line to return from file, 1-based. Default 1"}
                        },
                    "required": ["name"]
                    }
                    """
        )!
        .AsObject(),
        },
    };

    public Task<string> RunTool(Dictionary<string, JsonElement> args, ToolContext context, CancellationToken ct)
    {
        var toolArgs = new ToolArgs(args);
        var name = toolArgs.String("name");
        var arguments = toolArgs.OptionalString("arguments", "");
        var file = toolArgs.OptionalString("file", "");
        int start = Math.Max(toolArgs.Int("start_line", 1), 1);
        if (toolArgs.Error is { } error)
        {
            return Task.FromResult(error);
        }

        var skills = context.SessionData.Skills;
        if (skills.Find(name) is not { } skill)
        {
            return Task.FromResult($"error: no skill \"{name}\". Available: {string.Join(", ", skills.All.Select(s => s.Name))}");
        }
        if (file.Length > 0)
        {
            return Task.FromResult(skills.ReadPart(skill, file, start, arguments, context.ReadFileMaxChars, context));
        }
        if (skills.IsLoaded(skill))
        {
            skills.RememberArguments(skill, arguments);
            string extra = arguments.Length > 0 ? $"\n\nARGUMENTS: {arguments}" : "";
            return Task.FromResult($"ok: skill {skill.Name} is already loaded above; follow it{extra}");
        }
        skills.TryLoad(skill, arguments, context.ReadFileMaxChars, out string text, context);
        return Task.FromResult(text);
    }
}
