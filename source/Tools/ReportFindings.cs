using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

using SolventiusHarness.Core;
using SolventiusHarness.UI;

namespace SolventiusHarness.Tools;

public class ReportFindings : ITool
{
    private const int MaxFindings = 50;
    private static readonly string[] Severities = ["important", "pre_existing", "nit"];

    public Risk Risk { get; } = Risk.ReadOnly;
    public string Name => ReportFindingsDefinition.Function!.Name!;
    public Tool Definition => ReportFindingsDefinition;

    private static readonly Tool ReportFindingsDefinition = new()
    {
        Type = "function",
        Function = new()
        {
            Name = "report_findings",
            Description = "Show verified findings (of a code review, an audit or a check) to the user as a table, most severe first. Call it once with all findings; an empty list means nothing was found. Do not repeat the findings as text afterwards.",
            Parameters = JsonNode
        .Parse(
            """
                    {
                    "type": "object",
                    "properties": {
                        "title":    {"type": "string", "description": "What was checked, for example \"Review of the uncommitted changes\""},
                        "findings": {"type": "array",  "description": "The findings, most severe first",
                                     "items": {"type": "object",
                                               "properties": {
                                                   "file":             {"type": "string",  "description": "Workspace-relative path"},
                                                   "line":             {"type": "integer", "description": "1-based line"},
                                                   "summary":          {"type": "string",  "description": "One sentence that states the problem"},
                                                   "failure_scenario": {"type": "string",  "description": "The input or state that makes it fail"},
                                                   "severity":         {"type": "string",  "description": "important, pre_existing or nit"}
                                               },
                                               "required": ["file", "summary"]}}
                        },
                    "required": ["findings"]
                    }
                    """
        )!
        .AsObject(),
        },
    };

    private sealed record Finding(string File, int Line, string Summary, string Scenario, string Severity);

    public async Task<string> RunTool(Dictionary<string, JsonElement> args, ToolContext context, CancellationToken ct)
    {
        await Task.Yield();
        var toolArgs = new ToolArgs(args);
        var title = toolArgs.OptionalString("title", "Findings").Trim();
        var items = toolArgs.Array("findings");
        if (toolArgs.Error is { } error)
        {
            return error;
        }
        if (items.Count > MaxFindings)
        {
            return $"error: at most {MaxFindings} findings; keep the most severe";
        }

        var findings = new List<Finding>();
        for (int i = 0; i < items.Count; i++)
        {
            if (Read(items[i]) is not { } finding)
            {
                return $"error: finding {i + 1} needs file and summary as text; line must be a number; severity must be {string.Join(", ", Severities)}";
            }
            findings.Add(finding);
        }

        if (title.Length == 0)
        {
            title = "Findings";
        }
        var report = Build(title, findings);
        context.Ui?.ShowReport(report);
        return findings.Count == 0
            ? "ok: shown to the user: no findings"
            : $"ok: shown to the user as a table ({findings.Count} finding(s)); do not repeat them as text\n{report.Text}";
    }

    private static Finding? Read(JsonElement item)
    {
        if (item.ValueKind != JsonValueKind.Object || Text(item, "file") is not { } file || Text(item, "summary") is not { } summary)
        {
            return null;
        }
        int line = 0;
        if (item.TryGetProperty("line", out var lineValue) && lineValue.ValueKind != JsonValueKind.Null)
        {
            if (lineValue.ValueKind != JsonValueKind.Number || !lineValue.TryGetInt32(out line) || line < 0)
            {
                return null;
            }
        }
        string severity = Text(item, "severity")?.ToLowerInvariant() ?? "";
        if (severity.Length > 0 && !Severities.Contains(severity))
        {
            return null;
        }
        return new Finding(file, line, summary, Text(item, "failure_scenario") ?? "", severity);
    }

    private static string? Text(JsonElement item, string name)
    {
        return item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(value.GetString())
            ? value.GetString()!.Trim()
            : null;
    }

    private static Report Build(string title, List<Finding> findings)
    {
        if (findings.Count == 0)
        {
            return new Report($"{title}: no findings", [new ReportNote($"{title}: no findings")]);
        }

        bool withSeverity = findings.Any(f => f.Severity.Length > 0);
        var headers = new List<string> { "#", "Location" };
        if (withSeverity)
        {
            headers.Add("Severity");
        }
        headers.AddRange(["Finding", "Fails when"]);

        var rows = new List<IReadOnlyList<string>>();
        var text = new StringBuilder(title);
        for (int i = 0; i < findings.Count; i++)
        {
            var f = findings[i];
            string location = f.Line > 0 ? $"{f.File}:{f.Line}" : f.File;
            var row = new List<string> { $"{i + 1}", location };
            if (withSeverity)
            {
                row.Add(f.Severity);
            }
            row.AddRange([f.Summary, f.Scenario]);
            rows.Add(row);

            text.Append($"\n{i + 1}. {location}");
            if (f.Severity.Length > 0)
            {
                text.Append($" [{f.Severity}]");
            }
            text.Append($" {f.Summary}");
            if (f.Scenario.Length > 0)
            {
                text.Append($" Fails when: {f.Scenario}");
            }
        }
        return new Report(text.ToString(), [new ReportTable(title, headers, rows, [0])]);
    }
}
