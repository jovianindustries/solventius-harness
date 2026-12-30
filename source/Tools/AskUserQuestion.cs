using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

using SolventiusHarness.Core;

namespace SolventiusHarness.Tools;

public class AskUserQuestion : ITool
{
    private const int MinOptions = 2;
    private const int MaxOptions = 4;
    public const string SkipWord = "skip";

    public Risk Risk { get; } = Risk.ReadOnly;
    public string Name => AskUserQuestionDefinition.Function!.Name!;
    public Tool Definition => AskUserQuestionDefinition;

    private static readonly Tool AskUserQuestionDefinition = new()
    {
        Type = "function",
        Function = new()
        {
            Name = "ask_user_question",
            Description = "Ask the user one question with 2 to 4 options and wait for the answer. The user can also type their own answer. The turn continues with the answer.",
            Parameters = JsonNode
        .Parse(
            """
                    {
                    "type": "object",
                    "properties": {
                        "question":     {"type": "string",  "description": "The full question"},
                        "options":      {"type": "array",   "description": "2 to 4 choices",
                                         "items": {"type": "object",
                                                   "properties": {
                                                       "label":       {"type": "string", "description": "Short name of the choice"},
                                                       "description": {"type": "string", "description": "What this choice means"}
                                                   },
                                                   "required": ["label"]}},
                        "multi_select": {"type": "boolean", "description": "Allow more than one choice. Default false"}
                        },
                    "required": ["question", "options"]
                    }
                    """
        )!
        .AsObject(),
        },
    };

    public async Task<string> RunTool(Dictionary<string, JsonElement> args, ToolContext context, CancellationToken ct)
    {
        var toolArgs = new ToolArgs(args);
        var question = toolArgs.String("question");
        var items = toolArgs.Array("options");
        var multiSelect = toolArgs.Bool("multi_select", false);
        if (toolArgs.Error is { } error)
        {
            return error;
        }

        if (string.IsNullOrWhiteSpace(question))
        {
            return "error: question must not be empty";
        }
        if (items.Count is < MinOptions or > MaxOptions)
        {
            return $"error: options must have {MinOptions} to {MaxOptions} items";
        }

        var options = new List<(string Label, string Description)>();
        foreach (var item in items)
        {
            if (ReadOption(item) is not { } option)
            {
                return "error: each option needs a label";
            }
            options.Add(option);
        }

        if (context.Ui is not { } ui)
        {
            return "error: no user is present; decide yourself and say what you assumed";
        }

        var safeQuestion = TerminalText.Visible(question);
        var safeOptions = options.Select(o => (TerminalText.Visible(o.Label), TerminalText.Visible(o.Description))).ToList();
        var answer = await ui.AskChoiceAsync(safeQuestion, safeOptions, multiSelect, ct);
        if (string.IsNullOrWhiteSpace(answer) || IsSkip(answer, safeOptions))
        {
            return "cancelled: user did not answer";
        }
        return Result(answer.Trim(), safeOptions.Select(o => o.Item1).ToList(), multiSelect);
    }

    private static bool IsSkip(string answer, IReadOnlyList<(string Label, string Description)> options)
    {
        return answer.Trim().Equals(SkipWord, StringComparison.OrdinalIgnoreCase)
            && !options.Any(o => o.Label.Equals(SkipWord, StringComparison.OrdinalIgnoreCase));
    }

    private static (string Label, string Description)? ReadOption(JsonElement item)
    {
        if (item.ValueKind == JsonValueKind.String)
        {
            return string.IsNullOrWhiteSpace(item.GetString()) ? null : (item.GetString()!, "");
        }
        if (item.ValueKind != JsonValueKind.Object
            || !item.TryGetProperty("label", out var label)
            || label.ValueKind != JsonValueKind.String
            || string.IsNullOrWhiteSpace(label.GetString()))
        {
            return null;
        }
        var description = item.TryGetProperty("description", out var text) && text.ValueKind == JsonValueKind.String ? text.GetString()! : "";
        return (label.GetString()!, description);
    }

    public static string Prompt(string question, IReadOnlyList<(string Label, string Description)> options, bool multiSelect)
    {
        var prompt = new StringBuilder(question).Append('\n');
        for (int i = 0; i < options.Count; i++)
        {
            prompt.Append($"\n{i + 1}. {options[i].Label}");
            if (options[i].Description.Length > 0)
            {
                prompt.Append($" - {options[i].Description}");
            }
        }
        string skip = IsSkip(SkipWord, options) ? $"An empty reply or {SkipWord} skips the question." : "An empty reply skips the question.";
        prompt.Append(multiSelect
            ? $"\n\nType one or more numbers (1,3), or your own answer. {skip}"
            : $"\n\nType a number, or your own answer. {skip}");
        return prompt.ToString();
    }

    private static string Result(string answer, List<string> labels, bool multiSelect)
    {
        var parts = multiSelect ? answer.Split([',', ' '], StringSplitOptions.RemoveEmptyEntries) : [answer];
        var chosen = new List<string>();
        foreach (var part in parts)
        {
            if (!int.TryParse(part, out var number) || number < 1 || number > labels.Count)
            {
                chosen.Clear();
                break;
            }
            if (!chosen.Contains(labels[number - 1]))
            {
                chosen.Add(labels[number - 1]);
            }
        }

        if (chosen.Count == 0 && labels.FirstOrDefault(l => l.Equals(answer, StringComparison.OrdinalIgnoreCase)) is { } label)
        {
            chosen.Add(label);
        }

        return chosen.Count > 0
            ? $"ok: user chose {string.Join(", ", chosen.Select(c => $"\"{c}\""))}"
            : $"ok: user answered: {answer}";
    }
}
