using SolventiusHarness.Core;
using SolventiusHarness.Logger;
using SolventiusHarness.Tools;

namespace SolventiusHarness.UI;

public sealed class BackgroundUi : IUserInterface
{
    public const int LiveResultLines = 40;
    public const int LiveResultChars = 8_000;

    private readonly ILogger _log;
    private readonly string _label;
    private readonly AgentLog? _agentLog;

    public BackgroundUi(ILogger log, string label, AgentLog? agentLog = null)
    {
        _log = log;
        _label = label;
        _agentLog = agentLog;
    }

    public CancellationToken GetTurnToken()
    {
        return CancellationToken.None;
    }

    public Task<string?> ReadInputAsync(SessionMode mode, CancellationToken ct, string? target = null)
    {
        return Task.FromResult<string?>(null);
    }

    public IReadOnlyList<string> TakeSteering(Func<string, bool> accept)
    {
        return [];
    }

    public void ShowWelcome(string? model, string? endpoint, string? workspace, SessionMode mode, string? context = null)
    {
    }

    public void ShowUserMessage(string text)
    {
    }

    public void ShowBtw(string question, string answer)
    {
    }

    public void ShowReply(string text)
    {
    }

    public void ShowReasoning(string text, bool expanded)
    {
    }

    public void ShowToolCall(string name, string arguments)
    {
        _log.LogTranscript($"{_label} tool call {name}", arguments);
        _agentLog?.Write($"tool call {name}", arguments);
    }

    public void ShowToolResult(string name, string result, ResultView view)
    {
        _log.LogTranscript($"{_label} tool result {name}", result);
        _agentLog?.Write($"tool result {name}", Cut(result));
    }

    public void ShowStats(Timings? timings, int contextSize)
    {
    }

    public void ShowTurnMetrics(TurnMetrics metrics)
    {
    }

    public void ShowContext(int used, int contextSize)
    {
    }

    public void ClearScreen()
    {
    }

    public void ShowBusy(string label)
    {
    }

    public void ShowInfo(string message)
    {
        _log.LogTranscript($"{_label} info", message);
        _agentLog?.Write("info", message);
    }

    public void ShowWarning(string message)
    {
        _log.LogTranscript($"{_label} warning", message);
        _agentLog?.Write("warning", message);
    }

    public void ShowError(string message)
    {
        _log.LogTranscript($"{_label} error", message);
        _agentLog?.Write("error", message);
    }

    public static string Cut(string text)
    {
        string[] lines = text.Split('\n');
        bool clippedLines = lines.Length > LiveResultLines;
        string body = clippedLines ? string.Join('\n', lines[..LiveResultLines]) : text;
        if (body.Length > LiveResultChars)
        {
            int cut = char.IsHighSurrogate(body[LiveResultChars - 1]) ? LiveResultChars - 1 : LiveResultChars;
            int moreChars = text.Length - cut;
            return body[..cut] + $"\n… ({moreChars} more chars)";
        }
        return clippedLines ? body + $"\n… ({lines.Length - LiveResultLines} more lines)" : body;
    }

    public Task<ConfirmAnswer> ConfirmAsync(string description, Risk risk, CancellationToken ct)
    {
        return Task.FromResult(ConfirmAnswer.No);
    }

    public Task<string?> AskAsync(string question, CancellationToken ct)
    {
        return Task.FromResult<string?>(null);
    }

    public Task<string?> AskSecretAsync(string question, CancellationToken ct)
    {
        return Task.FromResult<string?>(null);
    }
}
