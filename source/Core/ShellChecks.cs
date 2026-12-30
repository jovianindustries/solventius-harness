using System.Diagnostics;
using System.Text.Json;

using SolventiusHarness.Backend;
using SolventiusHarness.Logger;
using SolventiusHarness.Tools;
using SolventiusHarness.UI;

namespace SolventiusHarness.Core;

public record ShellCheckTarget(HttpClient? Http, IInferenceBackend Inference, string? Model, string? UserRequest);

public sealed class ShellChecks(Classifier classifier, SessionData sessionData, IUserInterface ui, ILogger log, TurnMeter meter)
{
    public const string ClassifierOff = "no classifier model is set, and a sub-agent cannot ask the user";
    public const string LocalNoClassifier = "no separate classifier model is set for this local model, and a sub-agent cannot ask the user";
    public const string ClassifierBusy = "the classifier model is busy with a sub-agent, and a sub-agent cannot ask the user";
    private readonly Dictionary<string, Task<ShellVerdict>> _early = [];

    public void StartEarly(IReadOnlyList<ToolCall> calls, string? shellName, ToolContext? context, ShellCheckTarget target, CancellationToken ct)
    {
        _early.Clear();
        if (shellName == null || context == null || !classifier.Enabled
            || sessionData.HasUntrustedInput
            || sessionData.GetCurrentSessionRiskSet?.SessionMode != SessionMode.Auto
            || classifier.SecondModel(target.Model, target.Http, target.Inference) == null)
        {
            return;
        }
        var commands = new List<string>();
        foreach (ToolCall call in calls.Where(c => c.Function?.Name == shellName))
        {
            if (call.Function?.Arguments is not { } json)
            {
                continue;
            }
            Dictionary<string, JsonElement>? args;
            try
            {
                args = JsonSerializer.Deserialize(json, Json.Api.DictionaryStringJsonElement);
            }
            catch (JsonException)
            {
                continue;
            }
            if (args == null || RunShell.CommandOf(args) is not { Length: > 0 } command || RunShell.IsReadOnlyCommand(args, context) || commands.Contains(command))
            {
                continue;
            }
            commands.Add(command);
        }
        if (commands.Count < 2)
        {
            return;
        }
        foreach (string command in commands)
        {
            _early[command] = classifier.CheckShellAsync(command, target.UserRequest, sessionData.WorkspaceRoot, target.Http, target.Inference, target.Model, ct);
        }
    }

    public void ClearEarly()
    {
        _early.Clear();
    }

    public async Task<ShellVerdict> ClassifyAsync(string command, ShellCheckTarget target, CancellationToken ct)
    {
        if (!classifier.Enabled)
        {
            return new ShellVerdict(false, "");
        }
        ui.ShowBusy("Checking command");
        ShellVerdict verdict;
        long start = Stopwatch.GetTimestamp();
        try
        {
            verdict = _early.Remove(command, out Task<ShellVerdict>? early)
                ? await early
                : await classifier.CheckShellAsync(command, target.UserRequest, sessionData.WorkspaceRoot, target.Http, target.Inference, target.Model, ct);
        }
        finally
        {
            meter.AddCheck(Stopwatch.GetElapsedTime(start));
            ui.ShowBusy("Running run_shell");
        }
        ShowWarning();
        log.LogInfo($"classifier {(verdict.Allow ? "allowed" : "asked")}: {command} ({verdict.Reason})");
        return verdict;
    }

    public async Task<ShellVerdict> CheckForSubAgentAsync(string command, ShellCheckTarget target, CancellationToken ct)
    {
        if (!classifier.Enabled)
        {
            return new ShellVerdict(false, ClassifierOff);
        }
        if (target.Inference.IsLocal && classifier.SecondModel(target.Model, target.Http, target.Inference) == null)
        {
            ShowWarning();
            string reason = classifier.Busy ? ClassifierBusy : LocalNoClassifier;
            log.LogInfo($"classifier skipped for a sub-agent on local model {target.Model}: {command} ({reason})");
            return new ShellVerdict(false, reason);
        }
        ShellVerdict verdict = await classifier.CheckShellAsync(command, target.UserRequest, sessionData.WorkspaceRoot, target.Http, target.Inference, target.Model, ct);
        if (!verdict.Allow && string.IsNullOrEmpty(verdict.Reason))
        {
            ShowWarning();
            string reason = classifier.Busy ? ClassifierBusy : LocalNoClassifier;
            log.LogInfo($"classifier refused for a sub-agent: {command} ({reason})");
            return new ShellVerdict(false, reason);
        }
        log.LogInfo($"classifier {(verdict.Allow ? "allowed" : "refused")} for a sub-agent: {command} ({verdict.Reason})");
        return verdict;
    }

    public void ShowWarning()
    {
        if (classifier.TakeWarning() is { } warning)
        {
            ui.ShowWarning(warning);
        }
    }
}
