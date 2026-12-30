using System.Diagnostics;

using SolventiusHarness.Core;
using SolventiusHarness.Tools;
using SolventiusHarness.UI;

namespace SolventiusHarness.Herdr;

public sealed class HerdrUi : IUserInterface
{
    public const string Source = "solventius-harness";
    public const string Agent = "solv";

    private readonly IUserInterface _inner;
    private readonly string _paneId;
    private readonly Func<IReadOnlyList<string>, Task> _run;
    private long _seq = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    private string? _reportedSession;
    private string? _reportedRoot;
    private bool _pathNoticeShown;
    private readonly Lock _queueLock = new();
    private Task _queue = Task.CompletedTask;

    public HerdrUi(IUserInterface inner, string paneId, Func<IReadOnlyList<string>, Task> run)
    {
        _inner = inner;
        _paneId = paneId;
        _run = run;
    }

    public string? ResumeCommand { get; set; }

    public static IUserInterface WrapIfInHerdr(IUserInterface ui, SessionData session)
    {
        var paneId = Environment.GetEnvironmentVariable("HERDR_PANE_ID");
        if (Environment.GetEnvironmentVariable("HERDR_ENV") != "1" || string.IsNullOrEmpty(paneId))
        {
            return ui;
        }

        var exe = Environment.GetEnvironmentVariable("HERDR_BIN_PATH") is { Length: > 0 } path ? path : "herdr";
        var herdr = new HerdrUi(ui, paneId, args => RunAsync(exe, args))
        {
            ResumeCommand = string.Equals(
                Path.GetFileNameWithoutExtension(Environment.ProcessPath),
                typeof(HerdrUi).Assembly.GetName().Name,
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)
                ? CommandOnPath(Environment.ProcessPath, Environment.GetEnvironmentVariable("PATH"), Environment.GetEnvironmentVariable("PATHEXT"), OperatingSystem.IsWindows())
                : null
        };
        herdr.Watch(session);
        return herdr;
    }

    public void Watch(SessionData session)
    {
        if (session.History is { } history)
        {
            history.Saved += record => ReportSession(record.Id);
        }
        session.WorkspaceChanged += ReportWorkspace;
        ReportWorkspace(session.WorkspaceRoot);
        session.Ended += () =>
        {
            try
            {
                Release().Wait(TimeSpan.FromSeconds(1));
            }
            catch
            {
            }
        };
    }

    public void ReportWorkspace(string? root)
    {
        if (string.IsNullOrEmpty(root))
        {
            return;
        }
        var folder = Path.GetFileName(root) is { Length: > 0 } name ? name : root;
        lock (_queueLock)
        {
            if (root == _reportedRoot)
            {
                return;
            }
            _reportedRoot = root;
            _ = EnqueueLocked(["pane", "report-metadata", _paneId, "--source", Source, "--agent", Agent, "--display-agent", $"{Agent} · {folder}", "--seq", NextSeq()]);
            if (ResumeCommand is null)
            {
                return;
            }
            _reportedSession = null;
            _ = EnqueueLocked(["pane", "report-agent-session", "--source", Source, "--agent", Agent, "--seq", NextSeq(), _paneId, "--", ResumeCommand, Arguments.Workspace, root]);
        }
    }

    public Task Release()
    {
        lock (_queueLock)
        {
            _reportedSession = null;
            if (_reportedRoot is not null)
            {
                _reportedRoot = null;
                _ = EnqueueLocked(["pane", "report-metadata", _paneId, "--source", Source, "--agent", Agent, "--clear-display-agent", "--seq", NextSeq()]);
            }
            return EnqueueLocked(["pane", "release-agent", _paneId, "--source", Source, "--agent", Agent, "--seq", NextSeq()]);
        }
    }

    private Task EnqueueLocked(IReadOnlyList<string> args)
    {
        _queue = _queue.ContinueWith(_ => _run(args), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default).Unwrap();
        return _queue;
    }

    public void ReportSession(string id)
    {
        bool showPathNotice = false;
        lock (_queueLock)
        {
            if (id == _reportedSession)
            {
                return;
            }
            if (ResumeCommand is null)
            {
                if (!_pathNoticeShown)
                {
                    _pathNoticeShown = true;
                    showPathNotice = true;
                }
            }
            else
            {
                _reportedSession = id;
                _ = EnqueueLocked(["pane", "report-agent-session", "--source", Source, "--agent", Agent, "--seq", NextSeq(), "--agent-session-id", id, _paneId, "--", ResumeCommand, Arguments.Resume, id]);
            }
        }
        if (showPathNotice)
        {
            _inner.ShowInfo("herdr can reopen this session after a herdr restart only when solv is on your PATH.");
        }
    }

    public static string? CommandOnPath(string? processPath, string? pathVariable, string? pathExt, bool windows)
    {
        if (string.IsNullOrEmpty(processPath) || string.IsNullOrEmpty(pathVariable))
        {
            return null;
        }
        string name = Path.GetFileNameWithoutExtension(processPath);
        if (name.Length == 0 || name.Any(c => c == '\'' || char.IsControl(c) || char.IsWhiteSpace(c)))
        {
            return null;
        }

        var comparison = windows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        string self = Resolve(processPath);
        string[] extensions = windows ? (pathExt ?? ".EXE").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) : [""];
        char separator = windows ? ';' : ':';
        foreach (var rawFolder in pathVariable.Split(separator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string folder = rawFolder.Trim('"');
            if (string.IsNullOrWhiteSpace(folder))
            {
                continue;
            }
            foreach (var extension in extensions)
            {
                string candidate;
                try
                {
                    candidate = Path.Combine(folder, name + extension);
                }
                catch (ArgumentException)
                {
                    continue;
                }
                if (File.Exists(candidate))
                {
                    return string.Equals(Resolve(candidate), self, comparison) ? name : null;
                }
            }
        }
        return null;
    }

    private static string Resolve(string path)
    {
        try
        {
            var full = Path.GetFullPath(path);
            return ToolContext.RealPath(full) ?? new FileInfo(full).ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? full;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return path;
        }
    }

    private void Report(string state, string? message = null)
    {
        lock (_queueLock)
        {
            var args = new List<string> { "pane", "report-agent", "--source", Source, "--agent", Agent, "--state", state, "--seq", NextSeq() };
            if (message is not null)
            {
                args.AddRange(["--message", message]);
            }
            args.Add(_paneId);
            _ = EnqueueLocked(args);
        }
    }

    private string NextSeq()
    {
        return Interlocked.Increment(ref _seq).ToString();
    }

    private static readonly TimeSpan ProcessTimeout = TimeSpan.FromSeconds(5);

    private static Task RunAsync(string exe, IReadOnlyList<string> args)
    {
        return Task.Run(async () =>
        {
            try
            {
                var info = new ProcessStartInfo(exe)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };
                foreach (var arg in args)
                {
                    info.ArgumentList.Add(arg);
                }

                using var process = Process.Start(info);
                if (process is null)
                {
                    return;
                }
                using var timeout = new CancellationTokenSource(ProcessTimeout);
                var stdout = process.StandardOutput.ReadToEndAsync(timeout.Token);
                var stderr = process.StandardError.ReadToEndAsync(timeout.Token);
                try
                {
                    await process.WaitForExitAsync(timeout.Token);
                    await Task.WhenAll(stdout, stderr);
                }
                catch (OperationCanceledException)
                {
                    try
                    {
                        process.Kill(entireProcessTree: true);
                    }
                    catch
                    {
                    }
                    try
                    {
                        await Task.WhenAll(stdout, stderr);
                    }
                    catch
                    {
                    }
                }
            }
            catch
            {
            }
        });
    }

    public CancellationToken GetTurnToken()
    {
        return _inner.GetTurnToken();
    }

    public async Task<string?> ReadInputAsync(SessionMode mode, CancellationToken ct, string? target = null)
    {
        Report("idle");
        var input = await _inner.ReadInputAsync(mode, ct, target);
        if (input is not null)
        {
            Report("working");
        }
        return input;
    }

    public IReadOnlyList<string> TakeSteering(Func<string, bool> accept)
    {
        return _inner.TakeSteering(accept);
    }

    public void ShowBtw(string question, string answer)
    {
        _inner.ShowBtw(question, answer);
    }

    public async Task<ConfirmAnswer> ConfirmAsync(string description, Risk risk, CancellationToken ct)
    {
        Report("blocked", "Waiting for approval");
        try
        {
            return await _inner.ConfirmAsync(description, risk, ct);
        }
        finally
        {
            Report("working");
        }
    }

    public async Task<string?> AskAsync(string question, CancellationToken ct)
    {
        Report("blocked", "Waiting for an answer");
        try
        {
            return await _inner.AskAsync(question, ct);
        }
        finally
        {
            Report("working");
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
        Report("working");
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
        Report("blocked", "Waiting for an answer");
        try
        {
            return await _inner.AskChoiceAsync(question, options, multiSelect, ct);
        }
        finally
        {
            Report("working");
        }
    }

    public async Task<string?> AskSecretAsync(string question, CancellationToken ct)
    {
        Report("blocked", "Waiting for an answer");
        try
        {
            return await _inner.AskSecretAsync(question, ct);
        }
        finally
        {
            Report("working");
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

    public void ShowInfo(string message)
    {
        _inner.ShowInfo(message);
    }

    public void ShowBusy(string label)
    {
        _inner.ShowBusy(label);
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
