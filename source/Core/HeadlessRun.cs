using System.Text;
using System.Text.Json;

using SolventiusHarness.Logger;
using SolventiusHarness.UI;

namespace SolventiusHarness.Core;

public record HeadlessTurns(string? Answer, bool Done, bool StepLimitHit, IReadOnlyList<TurnMetrics> Turns, bool CutOff = false);

public static class HeadlessRun
{
    public const int ExitDone = 0;
    public const int ExitError = 1;
    public const int ExitLimit = 2;

    public static async Task<int> RunAsync(AgenticLoop loop, HeadlessOptions options, HeadlessBudget budget, SessionData sessionData, string? model, IUserInterface ui, ILogger log, TextWriter output)
    {
        if (options.AllowAll)
        {
            log.LogWarning(Warning.HeadlessAllowAll);
            ui.ShowWarning(Warning.HeadlessAllowAll.Message);
        }
        HeadlessTurns turns = await loop.RunHeadlessAsync(options.Prompt, budget);
        string status = Status(budget.Reason, turns);
        int exitCode = ExitCode(status);
        log.LogInfo($"non-interactive run: {status}, exit code {exitCode}, {turns.Turns.Sum(t => t.Steps)} steps, active {budget.ActiveTime.TotalSeconds:0.0} s, wall {budget.WallTime.TotalSeconds:0.0} s");
        if (status != "done")
        {
            ui.ShowWarning(StatusText(status, options));
        }
        if (options.Quiet && turns.Answer != null)
        {
            output.WriteLine(turns.Answer);
        }
        if (options.JsonPath is { } path)
        {
            try
            {
                string full = Path.GetFullPath(path);
                if (Path.GetDirectoryName(full) is { Length: > 0 } folder)
                {
                    Directory.CreateDirectory(folder);
                }
                await File.WriteAllTextAsync(full, Json(status, exitCode, turns, budget, sessionData, model));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                ui.ShowError($"Could not write {path}: {e.Message}");
                return ExitError;
            }
        }
        return exitCode;
    }

    public static string Status(BudgetStop stop, HeadlessTurns turns)
    {
        return stop switch
        {
            BudgetStop.Stopped => "stopped",
            BudgetStop.WallTimeout => "wall_timeout",
            BudgetStop.Timeout => "timeout",
            _ => turns.StepLimitHit ? "step_limit" : turns.CutOff ? "cut_off" : turns.Done ? "done" : "error"
        };
    }

    public static int ExitCode(string status)
    {
        return status switch
        {
            "done" => ExitDone,
            "step_limit" or "cut_off" or "timeout" or "wall_timeout" => ExitLimit,
            _ => ExitError
        };
    }

    private static string StatusText(string status, HeadlessOptions options)
    {
        return status switch
        {
            "step_limit" => $"The run reached the step limit ({options.MaxSteps}, {Arguments.MaxSteps}).",
            "timeout" => $"The run reached its time limit ({options.Timeout.TotalMinutes:0.#} min, {Arguments.Timeout}).",
            "wall_timeout" => $"The run reached its total time limit ({options.WallTimeout?.TotalMinutes:0.#} min, {Arguments.WallTimeout}).",
            "cut_off" => $"The model's answer was cut off at the token limit {AgenticLoop.MaxCutOffContinues + 1} times in a row. Raise max_tokens or lower the model's thinking budget.",
            "stopped" => "The run was stopped.",
            _ => "The run ended without an answer from the model."
        };
    }

    public static string Json(string status, int exitCode, HeadlessTurns turns, HeadlessBudget budget, SessionData sessionData, string? model)
    {
        using var stream = new MemoryStream();
        using (var json = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            json.WriteStartObject();
            json.WriteString("status", status);
            json.WriteNumber("exit_code", exitCode);
            json.WriteString("answer", turns.Answer);
            json.WriteString("model", model);
            json.WriteString("session_id", sessionData.SessionId);
            json.WriteString("version", AppVersion.Text);
            json.WriteNumber("turns", turns.Turns.Count);
            json.WriteNumber("steps", turns.Turns.Sum(t => t.Steps));
            json.WriteNumber("tool_calls", turns.Turns.Sum(t => t.Calls));
            json.WriteNumber("model_seconds", Seconds(turns.Turns.Aggregate(TimeSpan.Zero, (sum, t) => sum + t.Model)));
            json.WriteNumber("tool_seconds", Seconds(turns.Turns.Aggregate(TimeSpan.Zero, (sum, t) => sum + t.Tools)));
            json.WriteNumber("check_seconds", Seconds(turns.Turns.Aggregate(TimeSpan.Zero, (sum, t) => sum + t.Check)));
            json.WriteNumber("active_seconds", Seconds(budget.ActiveTime));
            json.WriteNumber("wall_seconds", Seconds(budget.WallTime));
            var models = sessionData.Usage.Models;
            json.WriteStartObject("tokens");
            json.WriteNumber("input", models.Values.Sum(m => m.Input));
            json.WriteNumber("cached", models.Values.Sum(m => m.Cached));
            json.WriteNumber("output", models.Values.Sum(m => m.Output));
            json.WriteNumber("requests", models.Values.Sum(m => m.Requests));
            json.WriteEndObject();
            json.WriteStartObject("tokens_by_model");
            foreach ((string name, ModelUsage usage) in models.OrderBy(m => m.Key, StringComparer.Ordinal))
            {
                json.WriteStartObject(name);
                json.WriteNumber("input", usage.Input);
                json.WriteNumber("cached", usage.Cached);
                json.WriteNumber("output", usage.Output);
                json.WriteNumber("requests", usage.Requests);
                json.WriteEndObject();
            }
            json.WriteEndObject();
            json.WriteEndObject();
        }
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static double Seconds(TimeSpan time)
    {
        return Math.Round(time.TotalSeconds, 1);
    }
}
