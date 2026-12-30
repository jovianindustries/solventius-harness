using SolventiusHarness.Core;
using SolventiusHarness.Tools;

namespace SolventiusHarness.UI;

public sealed class NotifyUi : IUserInterface
{
    public const string Bell = "\a";

    private readonly IUserInterface _inner;
    private readonly TimeSpan _after;
    private readonly Action _ring;
    private readonly Func<DateTime> _now;
    private DateTime? _since;

    public NotifyUi(IUserInterface inner, int afterSeconds, Action ring, Func<DateTime>? now = null)
    {
        _inner = inner;
        _after = TimeSpan.FromSeconds(afterSeconds);
        _ring = ring;
        _now = now ?? (() => DateTime.UtcNow);
    }

    public static IUserInterface WrapIfEnabled(IUserInterface ui, int afterSeconds)
    {
        if (afterSeconds <= 0 || Console.IsOutputRedirected)
        {
            return ui;
        }
        return new NotifyUi(ui, afterSeconds, () =>
        {
            Console.Out.Write(Bell);
            Console.Out.Flush();
        });
    }

    private void RingIfLong()
    {
        if (_since is { } since && _now() - since >= _after)
        {
            _ring();
        }
    }

    private void Restart()
    {
        _since = _now();
    }

    public CancellationToken GetTurnToken()
    {
        return _inner.GetTurnToken();
    }

    public async Task<string?> ReadInputAsync(SessionMode mode, CancellationToken ct, string? target = null)
    {
        RingIfLong();
        _since = null;
        var input = await _inner.ReadInputAsync(mode, ct, target);
        Restart();
        return input;
    }

    public IReadOnlyList<string> TakeSteering(Func<string, bool> accept)
    {
        return _inner.TakeSteering(accept);
    }

    public async Task<ConfirmAnswer> ConfirmAsync(string description, Risk risk, CancellationToken ct)
    {
        RingIfLong();
        try
        {
            return await _inner.ConfirmAsync(description, risk, ct);
        }
        finally
        {
            Restart();
        }
    }

    public async Task<string?> AskAsync(string question, CancellationToken ct)
    {
        RingIfLong();
        try
        {
            return await _inner.AskAsync(question, ct);
        }
        finally
        {
            Restart();
        }
    }

    public void ShowReport(Report report)
    {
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
        Restart();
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
        _inner.ShowImage(relativePath, fullPath);
    }

    public async Task<string?> AskChoiceAsync(string question, IReadOnlyList<(string Label, string Description)> options, bool multiSelect, CancellationToken ct)
    {
        RingIfLong();
        try
        {
            return await _inner.AskChoiceAsync(question, options, multiSelect, ct);
        }
        finally
        {
            Restart();
        }
    }

    public async Task<string?> AskSecretAsync(string question, CancellationToken ct)
    {
        RingIfLong();
        try
        {
            return await _inner.AskSecretAsync(question, ct);
        }
        finally
        {
            Restart();
        }
    }

    public void ShowWelcome(string? model, string? endpoint, string? workspace, SessionMode mode, string? context = null)
    {
        _inner.ShowWelcome(model, endpoint, workspace, mode, context);
    }

    public void ShowUserMessage(string text)
    {
        _inner.ShowUserMessage(text);
    }

    public void ShowBtw(string question, string answer)
    {
        _inner.ShowBtw(question, answer);
    }

    public void ShowReply(string text)
    {
        _inner.ShowReply(text);
    }

    public void ShowReasoning(string text, bool expanded)
    {
        _inner.ShowReasoning(text, expanded);
    }

    public void ShowToolCall(string name, string arguments)
    {
        _inner.ShowToolCall(name, arguments);
    }

    public void ShowToolResult(string name, string result, ResultView view)
    {
        _inner.ShowToolResult(name, result, view);
    }

    public void ShowStats(Timings? timings, int contextSize)
    {
        _inner.ShowStats(timings, contextSize);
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
        _inner.ShowInfo(message);
    }

    public void ShowWarning(string message)
    {
        _inner.ShowWarning(message);
    }

    public void ShowError(string message)
    {
        _inner.ShowError(message);
    }
}
