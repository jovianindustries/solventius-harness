using SolventiusHarness.Core;
using SolventiusHarness.Tools;
using SolventiusHarness.UI;

namespace SolventiusHarness.Logger;

public sealed class TranscriptUi : IUserInterface
{
    private readonly IUserInterface _inner;
    private readonly ILogger _log;

    public TranscriptUi(IUserInterface inner, ILogger log)
    {
        _inner = inner;
        _log = log;
    }

    public CancellationToken GetTurnToken()
    {
        return _inner.GetTurnToken();
    }

    public async Task<string?> ReadInputAsync(SessionMode mode, CancellationToken ct, string? target = null)
    {
        var input = await _inner.ReadInputAsync(mode, ct, target);
        if (!string.IsNullOrWhiteSpace(input))
        {
            _log.LogTranscript($"user (mode {mode}, model {target ?? "none"})", input);
        }
        return input;
    }

    public void ShowBtw(string question, string answer)
    {
        _log.LogTranscript("btw question", question);
        _log.LogTranscript("btw answer", answer);
        _inner.ShowBtw(question, answer);
    }

    public IReadOnlyList<string> TakeSteering(Func<string, bool> accept)
    {
        var steering = _inner.TakeSteering(accept);
        foreach (var text in steering)
        {
            _log.LogTranscript("user (steering)", text);
        }
        return steering;
    }

    public async Task<ConfirmAnswer> ConfirmAsync(string description, Risk risk, CancellationToken ct)
    {
        _log.LogTranscript($"confirm ({risk})", description);
        ConfirmAnswer answer = await _inner.ConfirmAsync(description, risk, ct);
        _log.LogTranscript("confirm answer", answer switch { ConfirmAnswer.Yes => "yes", ConfirmAnswer.Always => "always", _ => "no" });
        return answer;
    }

    public async Task<string?> AskAsync(string question, CancellationToken ct)
    {
        _log.LogTranscript("question", question);
        var answer = await _inner.AskAsync(question, ct);
        _log.LogTranscript("answer", answer ?? "(skipped)");
        return answer;
    }

    public void ShowReport(Report report)
    {
        _log.LogTranscript("info", report.Text);
        _inner.ShowReport(report);
    }

    public void ShowAgents(IReadOnlyList<AgentStatus> agents)
    {
        _inner.ShowAgents(agents);
    }

    public Action<int>? StopAgent
    {
        get => _inner.StopAgent;
        set => _inner.StopAgent = value;
    }

    public Action<int>? OpenAgentLog
    {
        get => _inner.OpenAgentLog;
        set => _inner.OpenAgentLog = value;
    }

    public bool CanWake => _inner.CanWake;

    public void StartTurn()
    {
        _inner.StartTurn();
    }

    public void ShowReasoningProgress(string latestLine)
    {
        _inner.ShowReasoningProgress(latestLine);
    }

    public void ShowReasoningStream(string textSoFar)
    {
        _inner.ShowReasoningStream(textSoFar);
    }

    public void ShowReplyProgress(string textSoFar)
    {
        _inner.ShowReplyProgress(textSoFar);
    }

    public void StopReplyProgress()
    {
        _inner.StopReplyProgress();
    }

    public void ShowImage(string relativePath, string fullPath)
    {
        _log.LogTranscript("image", fullPath);
        _inner.ShowImage(relativePath, fullPath);
    }

    public async Task<string?> AskChoiceAsync(string question, IReadOnlyList<(string Label, string Description)> options, bool multiSelect, CancellationToken ct)
    {
        _log.LogTranscript("question", AskUserQuestion.Prompt(question, options, multiSelect));
        var answer = await _inner.AskChoiceAsync(question, options, multiSelect, ct);
        _log.LogTranscript("answer", answer ?? "(skipped)");
        return answer;
    }

    public async Task<string?> AskSecretAsync(string question, CancellationToken ct)
    {
        _log.LogTranscript("question", question);
        var answer = await _inner.AskSecretAsync(question, ct);
        Secrets.Add(answer);
        _log.LogTranscript("answer", string.IsNullOrWhiteSpace(answer) ? "(skipped)" : "[secret entered]");
        return answer;
    }

    public void ShowWelcome(string? model, string? endpoint, string? workspace, SessionMode mode, string? context = null)
    {
        _log.LogTranscript("session", $"model: {model ?? "none"}\ncontext: {context ?? "unknown"}\nendpoint: {endpoint ?? "none"}\nworkspace: {workspace}\nmode: {mode}");
        _inner.ShowWelcome(model, endpoint, workspace, mode, context);
    }

    public void ShowUserMessage(string text)
    {
        _inner.ShowUserMessage(text);
    }

    public void ShowReply(string text)
    {
        _log.LogTranscript("assistant", text);
        _inner.ShowReply(text);
    }

    public void ShowReasoning(string text, bool expanded)
    {
        _log.LogTranscript("reasoning", text);
        _inner.ShowReasoning(text, expanded);
    }

    public void ShowToolCall(string name, string arguments)
    {
        _log.LogTranscript($"tool call {name}", arguments);
        _inner.ShowToolCall(name, arguments);
    }

    public void ShowToolResult(string name, string result, ResultView view)
    {
        _log.LogTranscript($"tool result {name}", result);
        _inner.ShowToolResult(name, result, view);
    }

    public void ShowStats(Timings timings, int contextSize)
    {
        if (timings is not null)
        {
            _log.LogTranscript("tokens", $"prompt {timings.PromptN ?? 0}, cached {timings.CacheN ?? 0}, output {timings.PredictedN ?? 0}, context size {contextSize}");
        }
        _inner.ShowStats(timings!, contextSize);
    }

    public void ShowTurnMetrics(TurnMetrics metrics)
    {
        _inner.ShowTurnMetrics(metrics);
    }

    public void ShowContext(int used, int contextSize)
    {
        _inner.ShowContext(used, contextSize);
    }

    public void ClearScreen()
    {
        _inner.ClearScreen();
    }

    public void ShowBusy(string label)
    {
        _inner.ShowBusy(label);
    }

    public void ShowInfo(string message)
    {
        _log.LogTranscript("info", message);
        _inner.ShowInfo(message);
    }

    public void ShowWarning(string message)
    {
        _log.LogTranscript("warning", message);
        _inner.ShowWarning(message);
    }

    public void ShowError(string message)
    {
        _log.LogTranscript("error", message);
        _inner.ShowError(message);
    }
}
