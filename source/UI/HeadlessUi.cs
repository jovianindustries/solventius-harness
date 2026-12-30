using SolventiusHarness.Core;
using SolventiusHarness.Logger;
using SolventiusHarness.Tools;

namespace SolventiusHarness.UI;

public sealed class HeadlessUi : IUserInterface
{
    private readonly IUserInterface? _inner;
    private readonly HeadlessBudget _budget;
    private readonly TextWriter _errors;

    public HeadlessUi(IUserInterface? inner, HeadlessBudget budget, TextWriter? errors = null)
    {
        _inner = inner;
        _budget = budget;
        _errors = errors ?? Console.Error;
    }

    public ILogger? Log { get; set; }

    public static string Unanswered(string kind, string question) => $"non-interactive run: nobody can answer this {kind}, so it was answered no: {question}";

    private void NobodyThere(string kind, string question)
    {
        string text = Unanswered(kind, question);
        Log?.LogWarning(new Warning(text));
        ShowWarning(text);
    }

    public CancellationToken GetTurnToken()
    {
        return _budget.Token;
    }

    public Task<string?> ReadInputAsync(SessionMode mode, CancellationToken ct, string? target = null)
    {
        return Task.FromResult<string?>(null);
    }

    public IReadOnlyList<string> TakeSteering(Func<string, bool> accept)
    {
        return [];
    }

    public Task<ConfirmAnswer> ConfirmAsync(string description, Risk risk, CancellationToken ct)
    {
        NobodyThere("approval", description);
        return Task.FromResult(ConfirmAnswer.No);
    }

    public Task<string?> AskAsync(string question, CancellationToken ct)
    {
        NobodyThere("question", question);
        return Task.FromResult<string?>(null);
    }

    public Task<string?> AskChoiceAsync(string question, IReadOnlyList<(string Label, string Description)> options, bool multiSelect, CancellationToken ct)
    {
        NobodyThere("question", question);
        return Task.FromResult<string?>(null);
    }

    public Task<string?> AskSecretAsync(string question, CancellationToken ct)
    {
        NobodyThere("question", question);
        return Task.FromResult<string?>(null);
    }

    public void ShowReport(Report report)
    {
        _inner?.ShowReport(report);
    }

    public void ShowAgents(IReadOnlyList<AgentStatus> agents)
    {
        _inner?.ShowAgents(agents);
    }

    public Action<int>? StopAgent
    {
        get => _inner?.StopAgent;
        set
        {
            if (_inner is not null)
            {
                _inner.StopAgent = value;
            }
        }
    }

    public Action<int>? OpenAgentLog
    {
        get => _inner?.OpenAgentLog;
        set
        {
            if (_inner is not null)
            {
                _inner.OpenAgentLog = value;
            }
        }
    }

    public bool CanWake => true;

    public void StartTurn()
    {
        _inner?.StartTurn();
    }

    public void ShowReasoningProgress(string latestLine)
    {
        _inner?.ShowReasoningProgress(latestLine);
    }

    public void ShowReasoningStream(string textSoFar)
    {
        _inner?.ShowReasoningStream(textSoFar);
    }

    public void ShowReplyProgress(string textSoFar)
    {
        _inner?.ShowReplyProgress(textSoFar);
    }

    public void StopReplyProgress()
    {
        _inner?.StopReplyProgress();
    }

    public void ShowImage(string relativePath, string fullPath)
    {
        _inner?.ShowImage(relativePath, fullPath);
    }

    public void ShowWelcome(string? model, string? endpoint, string? workspace, SessionMode mode, string? context = null)
    {
        _inner?.ShowInfo($"Solventius Harness {AppVersion.Text}, non-interactive run · model: {model ?? "none"} · workspace: {workspace} · approval: {mode}");
    }

    public void ShowUserMessage(string text)
    {
        _inner?.ShowUserMessage(text);
    }

    public void ShowBtw(string question, string answer)
    {
        _inner?.ShowBtw(question, answer);
    }

    public void ShowReply(string text)
    {
        _inner?.ShowReply(text);
    }

    public void ShowReasoning(string text, bool expanded)
    {
        _inner?.ShowReasoning(text, expanded);
    }

    public void ShowToolCall(string name, string arguments)
    {
        _inner?.ShowToolCall(name, arguments);
    }

    public void ShowToolResult(string name, string result, ResultView view)
    {
        _inner?.ShowToolResult(name, result, view);
    }

    public void ShowStats(Timings? timings, int contextSize)
    {
        _inner?.ShowStats(timings, contextSize);
    }

    public void ShowTurnMetrics(TurnMetrics metrics)
    {
        _inner?.ShowTurnMetrics(metrics);
    }

    public void ShowContext(int used, int contextSize)
    {
        _inner?.ShowContext(used, contextSize);
    }

    public void ClearScreen()
    {
    }

    public void ShowBusy(string label)
    {
        _inner?.ShowBusy(label);
    }

    public void ShowInfo(string message)
    {
        _inner?.ShowInfo(message);
    }

    public void ShowWarning(string message)
    {
        if (_inner == null)
        {
            _errors.WriteLine($"Warning: {message}");
            return;
        }
        _inner.ShowWarning(message);
    }

    public void ShowError(string message)
    {
        if (_inner == null)
        {
            _errors.WriteLine($"Error: {message}");
            return;
        }
        _inner.ShowError(message);
    }
}
