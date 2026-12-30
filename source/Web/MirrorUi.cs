using SolventiusHarness.Core;
using SolventiusHarness.Tools;
using SolventiusHarness.UI;

namespace SolventiusHarness.Web;

public sealed class MirrorUi : IUserInterface
{
    private readonly IUserInterface _terminal;
    private readonly WebUi _web;
    private readonly Func<UI.LineEditor.LineEditor?> _editor;
    private readonly Func<bool> _webRunning;
    private CancellationTokenSource? _linked;

    public Action? AfterWelcome { get; set; }
    public Func<bool> TerminalCanType { get; set; } = () => !Console.IsInputRedirected;
    public Func<string?> ReadTerminalLine { get; set; } = Console.ReadLine;
    private Task? _terminalPump;

    public MirrorUi(IUserInterface terminal, WebUi web, Func<UI.LineEditor.LineEditor?> editor, Func<bool> webRunning)
    {
        _terminal = terminal;
        _web = web;
        _editor = editor;
        _webRunning = webRunning;
        _web.InputHandler = text =>
        {
            if (_editor() is not { } lineEditor)
            {
                return false;
            }
            lineEditor.Inject(text);
            return true;
        };
        _web.ConfirmHandler = answer => _editor()?.AnswerConfirm(answer) == true;
        _web.SecretHandler = text => _editor()?.AnswerSecret(text) == true;
    }

    public IUserInterface Terminal => _terminal;
    public WebUi Web => _web;

    public CancellationToken GetTurnToken()
    {
        var terminal = _terminal.GetTurnToken();
        var web = _web.GetTurnToken();
        _linked?.Dispose();
        _linked = CancellationTokenSource.CreateLinkedTokenSource(terminal, web);
        return _linked.Token;
    }

    public async Task<string?> ReadInputAsync(SessionMode mode, CancellationToken ct, string? target = null)
    {
        if (_editor() is null && _webRunning())
        {
            PumpTerminal();
            var fromWeb = await _web.ReadInputAsync(mode, ct, target);
            if (!string.IsNullOrWhiteSpace(fromWeb))
            {
                _terminal.ShowInfo($"From the browser: {fromWeb}");
            }
            return fromWeb;
        }

        _web.ShowWaiting(mode, target);
        string? line;
        using (_web.BeginReadingInput())
        {
            line = await _terminal.ReadInputAsync(mode, ct, target);
        }
        _web.ShowReceived(line);
        return line;
    }

    public IReadOnlyList<string> TakeSteering(Func<string, bool> accept)
    {
        return [.. _terminal.TakeSteering(accept), .. _web.TakeSteering(accept)];
    }

    public void ShowBtw(string question, string answer)
    {
        _terminal.ShowBtw(question, answer);
        _web.ShowBtw(question, answer);
    }

    public async Task<ConfirmAnswer> ConfirmAsync(string description, Risk risk, CancellationToken ct)
    {
        if (_editor() is null && _webRunning())
        {
            var pumping = PumpTerminal();
            _terminal.ShowWarning(pumping ? $"Waiting for approval in the browser, or type y, n or a here: {description}" : $"Waiting for approval in the browser: {description}");
            var answer = await _web.ConfirmAsync(description, risk, ct);
            _terminal.ShowInfo(answer switch { ConfirmAnswer.Yes => "Allowed in the browser.", ConfirmAnswer.Always => "Allowed for this session in the browser.", _ => "Denied in the browser." });
            return answer;
        }

        var id = _web.ShowConfirm(description, risk);
        ConfirmAnswer allowed = ConfirmAnswer.No;
        try
        {
            allowed = await _terminal.ConfirmAsync(description, risk, ct);
            return allowed;
        }
        finally
        {
            _web.ShowConfirmDone(id, allowed);
        }
    }

    public async Task<string?> AskAsync(string question, CancellationToken ct)
    {
        if (_editor() is null && _webRunning())
        {
            PumpTerminal();
            _terminal.ShowInfo(question);
            var fromWeb = await _web.AskAsync(question, ct);
            _terminal.ShowInfo($"From the browser: {fromWeb}");
            return fromWeb;
        }

        _web.ShowInfo(question);
        var answer = await _terminal.AskAsync(question, ct);
        _web.ShowAnswer(answer);
        return answer;
    }

    public void ShowReport(Report report)
    {
        _terminal.ShowReport(report);
        _web.ShowReport(report);
    }

    public void ShowAgents(IReadOnlyList<AgentStatus> agents)
    {
        _terminal.ShowAgents(agents);
        _web.ShowAgents(agents);
    }

    public Action<int>? StopAgent
    {
        get => _terminal.StopAgent;
        set
        {
            _terminal.StopAgent = value;
            _web.StopAgent = value;
        }
    }

    public Action<int>? OpenAgentLog
    {
        get => _terminal.OpenAgentLog;
        set => _terminal.OpenAgentLog = value;
    }

    public bool CanWake => _editor() is not null ? _terminal.CanWake : _webRunning() && _web.CanWake;

    public void StartTurn()
    {
        _terminal.StartTurn();
    }

    public void ShowReasoningProgress(string latestLine)
    {
        _terminal.ShowReasoningProgress(latestLine);
        _web.ShowReasoningProgress(latestLine);
    }

    public void ShowReasoningStream(string textSoFar)
    {
        _terminal.ShowReasoningStream(textSoFar);
        _web.ShowReasoningProgress(ReplyStream.LastLine(textSoFar));
    }

    public void ShowReplyProgress(string textSoFar)
    {
        _terminal.ShowReplyProgress(textSoFar);
        _web.ShowReplyProgress(textSoFar);
    }

    public void StopReplyProgress()
    {
        _terminal.StopReplyProgress();
        _web.StopReplyProgress();
    }

    public void ShowImage(string relativePath, string fullPath)
    {
        _terminal.ShowImage(relativePath, fullPath);
        _web.ShowImage(relativePath, fullPath);
    }

    public async Task<string?> AskChoiceAsync(string question, IReadOnlyList<(string Label, string Description)> options, bool multiSelect, CancellationToken ct)
    {
        if (_editor() is null && _webRunning())
        {
            PumpTerminal();
            _terminal.ShowInfo(AskUserQuestion.Prompt(question, options, multiSelect));
            var fromWeb = await _web.AskChoiceAsync(question, options, multiSelect, ct);
            _terminal.ShowInfo($"From the browser: {fromWeb}");
            return fromWeb;
        }

        _web.ShowInfo(AskUserQuestion.Prompt(question, options, multiSelect));
        var answer = await _terminal.AskChoiceAsync(question, options, multiSelect, ct);
        _web.ShowAnswer(answer);
        return answer;
    }

    public async Task<string?> AskSecretAsync(string question, CancellationToken ct)
    {
        if (_editor() is null && _webRunning())
        {
            _terminal.ShowWarning($"Waiting for the answer in the browser: {question}");
            return await _web.AskSecretAsync(question, ct);
        }

        var id = _web.ShowSecret(question);
        string? answer = null;
        try
        {
            answer = await _terminal.AskSecretAsync(question, ct);
            return answer;
        }
        finally
        {
            _web.ShowSecretDone(id, !string.IsNullOrWhiteSpace(answer));
        }
    }

    private bool PumpTerminal()
    {
        if (_terminalPump != null)
        {
            return true;
        }
        if (!TerminalCanType())
        {
            return false;
        }
        _terminalPump = Task.Run(() =>
        {
            while (ReadTerminalLine() is { } line)
            {
                if (_web.PendingConfirmId is { } id)
                {
                    _web.PostConfirm(id, ConfirmAnswers.Parse(line));
                }
                else if (!string.IsNullOrWhiteSpace(line))
                {
                    _web.PostInput(line);
                }
            }
        });
        return true;
    }

    public void ShowWelcome(string? model, string? endpoint, string? workspace, SessionMode mode, string? context = null)
    {
        _terminal.ShowWelcome(model, endpoint, workspace, mode, context);
        _web.ShowWelcome(model, endpoint, workspace, mode, context);
        AfterWelcome?.Invoke();
    }

    public void ShowUserMessage(string text)
    {
        _terminal.ShowUserMessage(text);
        _web.ShowUserMessage(text);
    }

    public void ShowReply(string text)
    {
        _terminal.ShowReply(text);
        _web.ShowReply(text);
    }

    public void ShowReasoning(string text, bool expanded)
    {
        _terminal.ShowReasoning(text, expanded);
        _web.ShowReasoning(text, expanded);
    }

    public void ShowToolCall(string name, string arguments)
    {
        _terminal.ShowToolCall(name, arguments);
        _web.ShowToolCall(name, arguments);
    }

    public void ShowToolResult(string name, string result, ResultView view)
    {
        _terminal.ShowToolResult(name, result, view);
        _web.ShowToolResult(name, result, view);
    }

    public void ShowStats(Timings? timings, int contextSize)
    {
        _terminal.ShowStats(timings, contextSize);
        _web.ShowStats(timings, contextSize);
    }

    public void ShowTurnMetrics(TurnMetrics metrics)
    {
        _terminal.ShowTurnMetrics(metrics);
        _web.ShowTurnMetrics(metrics);
    }

    public void ShowContext(int used, int contextSize)
    {
        _terminal.ShowContext(used, contextSize);
        _web.ShowContext(used, contextSize);
    }

    public void ClearScreen()
    {
        _terminal.ClearScreen();
        _web.ClearScreen();
    }

    public void ShowBusy(string label)
    {
        _terminal.ShowBusy(label);
        _web.ShowBusy(label);
    }

    public void ShowInfo(string message)
    {
        _terminal.ShowInfo(message);
        _web.ShowInfo(message);
    }

    public void ShowWarning(string message)
    {
        _terminal.ShowWarning(message);
        _web.ShowWarning(message);
    }

    public void ShowError(string message)
    {
        _terminal.ShowError(message);
        _web.ShowError(message);
    }
}
