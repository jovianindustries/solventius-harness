using SolventiusHarness.Logger;
using SolventiusHarness.UI;

namespace SolventiusHarness.Core;

public record AgentResult(int Number, string Description, string Text)
{
    public string Message => $"Sub-agent #{Number} ({Description}) finished. Its result:\n{Text}";
}

public sealed class BackgroundAgents
{
    private readonly Lock _lock = new();
    private readonly Lock _publishLock = new();
    private readonly List<Entry> _running = [];
    private readonly List<Entry> _stopping = [];
    private readonly Queue<AgentResult> _results = new();
    private readonly Dictionary<int, (string Description, string Path)> _logs = [];
    private readonly List<string> _logFiles = [];
    private readonly IUserInterface _ui;
    private readonly Classifier _classifier;
    private readonly CancellationToken _quit;
    private TaskCompletionSource _signal = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private CancellationTokenSource _all = new();
    private int _generation;
    private int _next = 1;

    public BackgroundAgents(IUserInterface ui, Classifier classifier, CancellationToken quit)
    {
        _ui = ui;
        _classifier = classifier;
        _quit = quit;
    }

    public int Running
    {
        get
        {
            lock (_lock)
            {
                return _running.Count;
            }
        }
    }

    public bool HasResults
    {
        get
        {
            lock (_lock)
            {
                return _results.Count > 0;
            }
        }
    }

    public Func<string, string, bool> OpenViewer { get; set; } = LogViewer.TryOpen;

    public int NextNumber
    {
        get
        {
            lock (_lock)
            {
                return _next;
            }
        }
    }

    public int Start(string description, SubAgent agent, bool onClassifier, Func<CancellationToken, Task<string>> run, Action? cleanup = null, string? logPath = null)
    {
        Entry entry;
        CancellationTokenSource linked;
        lock (_lock)
        {
            entry = new Entry(_next++, description, agent, onClassifier, _generation, DateTime.Now);
            _running.Add(entry);
            if (logPath != null)
            {
                _logs[entry.Number] = (description, logPath);
                _logFiles.Add(logPath);
            }
            linked = CancellationTokenSource.CreateLinkedTokenSource(_all.Token, _quit);
            UpdateClassifier();
        }
        agent.OnTool = tool => SetTool(entry, tool);
        agent.OnUsage = (percent, tokens) => SetUsage(entry, percent, tokens);
        Publish();
        entry.Run = Task.Run(() => RunAsync(entry, run, cleanup, linked), CancellationToken.None);
        return entry.Number;
    }

    public bool Stop(int number)
    {
        Entry? entry;
        lock (_lock)
        {
            entry = _running.FirstOrDefault(e => e.Number == number);
        }
        entry?.Agent.Stop();
        return entry != null;
    }

    public void StopAll()
    {
        CancellationTokenSource old;
        lock (_lock)
        {
            _generation++;
            old = _all;
            _all = new CancellationTokenSource();
            _results.Clear();
            _stopping.AddRange(_running);
            _running.Clear();
            _logs.Clear();
            _next = 1;
            UpdateClassifier();
        }
        old.Cancel();
        old.Dispose();
        Publish();
    }

    public async Task StopAllAsync(TimeSpan wait)
    {
        StopAll();
        Task[] runs;
        lock (_lock)
        {
            runs = [.. _stopping.Select(e => e.Run).OfType<Task>()];
        }
        try
        {
            await Task.WhenAll(runs).WaitAsync(wait);
        }
        catch (TimeoutException)
        {
        }
    }

    public bool TryOpenLog(int number, out string message)
    {
        string? path;
        lock (_lock)
        {
            path = _logs.TryGetValue(number, out var log) ? log.Path : null;
        }
        if (path == null)
        {
            message = $"Sub-agent #{number} has no live log. /agent-log lists them.";
            return false;
        }
        if (!OpenViewer(path, $"solv sub-agent #{number}"))
        {
            message = $"Could not open a new window. Follow the log of sub-agent #{number} with:\n{LogViewer.FollowCommand(path)}";
            return false;
        }
        message = $"Opened the live log of sub-agent #{number} in a new window.";
        return true;
    }

    public bool Dismiss(int number)
    {
        lock (_lock)
        {
            return !_running.Any(e => e.Number == number) && _logs.Remove(number);
        }
    }

    public IReadOnlyList<(int Number, string Description, string Path)> Logs
    {
        get
        {
            lock (_lock)
            {
                return [.. _logs.OrderBy(l => l.Key).Select(l => (l.Key, l.Value.Description, l.Value.Path))];
            }
        }
    }

    public string DescribeLogs()
    {
        List<string> lines;
        lock (_lock)
        {
            lines = [.. _logs.OrderBy(l => l.Key).Select(l => $"    {l.Key}. {l.Value.Description}: {l.Value.Path}")];
        }
        return lines.Count == 0
            ? "No sub-agent has a live log in this conversation."
            : $"Live logs of the sub-agents:\n{string.Join("\n", lines)}\n/agent-log <number> opens one in a new window (Alt+<number> while it runs).";
    }

    public void DeleteLogs()
    {
        List<string> files;
        lock (_lock)
        {
            files = [.. _logFiles];
            _logFiles.Clear();
        }
        files.ForEach(AgentLog.Delete);
    }

    public IReadOnlyList<AgentResult> TakeResults()
    {
        lock (_lock)
        {
            var taken = _results.ToList();
            _results.Clear();
            return taken;
        }
    }

    public Task WaitForResultAsync(CancellationToken ct)
    {
        lock (_lock)
        {
            return _results.Count > 0 ? Task.CompletedTask : _signal.Task.WaitAsync(ct);
        }
    }

    private async Task RunAsync(Entry entry, Func<CancellationToken, Task<string>> run, Action? cleanup, CancellationTokenSource linked)
    {
        CancellationToken token = linked.Token;
        string? text;
        try
        {
            text = await run(token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            text = null;
        }
        catch (Exception e)
        {
            text = $"error: sub-agent failed: {e.Message}";
        }
        finally
        {
            try
            {
                cleanup?.Invoke();
            }
            catch (Exception)
            {
            }
            linked.Dispose();
        }

        TaskCompletionSource? signal = null;
        lock (_lock)
        {
            if (entry.Generation != _generation)
            {
                _stopping.Remove(entry);
                UpdateClassifier();
                return;
            }
            if (text != null)
            {
                _results.Enqueue(new AgentResult(entry.Number, entry.Description, text));
                signal = _signal;
                _signal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            }
            _running.Remove(entry);
            UpdateClassifier();
        }
        signal?.TrySetResult();
        Publish();
        if (text != null && !_ui.CanWake)
        {
            _ui.ShowInfo($"Sub-agent #{entry.Number} ({entry.Description}) finished. Its result goes to the model with your next message.");
        }
    }

    private void SetTool(Entry entry, string? tool)
    {
        lock (_lock)
        {
            entry.Tool = tool;
        }
        Publish();
    }

    private void SetUsage(Entry entry, int? percent, long tokens)
    {
        lock (_lock)
        {
            entry.ContextPercent = percent;
            entry.Tokens = tokens;
        }
        Publish();
    }

    private void UpdateClassifier()
    {
        _classifier.Busy = _running.Any(e => e.OnClassifier) || _stopping.Any(e => e.OnClassifier);
    }

    private void Publish()
    {
        lock (_publishLock)
        {
            List<AgentStatus> list;
            lock (_lock)
            {
                list = [.. _running.Select(e => new AgentStatus(e.Number, e.Description, AgentState.Running, e.Tool, e.Started, e.ContextPercent, e.Tokens))];
            }
            _ui.ShowAgents(list);
        }
    }

    private sealed class Entry(int number, string description, SubAgent agent, bool onClassifier, int generation, DateTime started)
    {
        public int Number { get; } = number;
        public string Description { get; } = description;
        public SubAgent Agent { get; } = agent;
        public bool OnClassifier { get; } = onClassifier;
        public int Generation { get; } = generation;
        public DateTime Started { get; } = started;
        public string? Tool { get; set; }
        public int? ContextPercent { get; set; }
        public long Tokens { get; set; }
        public Task? Run { get; set; }
    }
}
