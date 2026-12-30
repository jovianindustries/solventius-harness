using SolventiusHarness.Core;
using SolventiusHarness.Tools;

namespace SolventiusHarness.UI;

public enum ResultView
{
    Summary,
    Capped,
    Full
}

public interface IUserInterface
{
    public CancellationToken GetTurnToken();
    Task<string?> ReadInputAsync(SessionMode mode, CancellationToken ct, string? target = null);
    IReadOnlyList<string> TakeSteering(Func<string, bool> accept);
    void ShowWelcome(string? model, string? endpoint, string? workspace, SessionMode mode, string? context = null);
    void ShowUserMessage(string text);
    void ShowBtw(string question, string answer);
    void ShowReply(string text);
    void ShowReasoning(string text, bool expanded);
    void ShowToolCall(string name, string arguments);
    void ShowToolResult(string name, string result, ResultView view);
    void ShowStats(Timings? timings, int contextSize);
    void ShowTurnMetrics(TurnMetrics metrics);
    void ShowContext(int used, int contextSize);
    void ClearScreen();
    void ShowBusy(string label);
    void ShowInfo(string message);
    void ShowWarning(string message);
    void ShowError(string message);
    Task<ConfirmAnswer> ConfirmAsync(string description, Risk risk, CancellationToken ct);
    Task<string?> AskAsync(string question, CancellationToken ct);
    Task<string?> AskSecretAsync(string question, CancellationToken ct);

    Task<string?> AskChoiceAsync(string question, IReadOnlyList<(string Label, string Description)> options, bool multiSelect, CancellationToken ct)
    {
        return AskAsync(AskUserQuestion.Prompt(question, options, multiSelect), ct);
    }

    void ShowReport(Report report)
    {
        ShowInfo(report.Text);
    }

    void ShowAgents(IReadOnlyList<AgentStatus> agents)
    {
    }

    Action<int>? StopAgent
    {
        get => null;
        set
        {
        }
    }

    Action<int>? OpenAgentLog
    {
        get => null;
        set
        {
        }
    }

    void ShowReasoningProgress(string latestLine)
    {
    }

    void ShowReasoningStream(string textSoFar)
    {
        ShowReasoningProgress(ReplyStream.LastLine(textSoFar));
    }

    void ShowReplyProgress(string textSoFar)
    {
    }

    void StopReplyProgress()
    {
    }

    void ShowImage(string relativePath, string fullPath)
    {
        ShowInfo($"Image saved: {fullPath}");
    }

    bool CanWake => false;

    void StartTurn()
    {
    }
}