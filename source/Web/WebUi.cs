using System.Buffers;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;

using SolventiusHarness.Core;
using SolventiusHarness.Tools;
using SolventiusHarness.UI;

namespace SolventiusHarness.Web;

public sealed class WebUi : IUserInterface
{
    public const int MaxEvents = 5000;
    public const int MaxBacklogChars = 8 * 1024 * 1024;
    public const int MaxPendingEvents = 1000;

    private readonly object _sync = new();
    private readonly List<(long Seq, string Json)> _events = [];
    private readonly List<Channel<(long Seq, string Json)>> _subscribers = [];
    private readonly Channel<string> _inputs = Channel.CreateUnbounded<string>();
    private readonly TurnStats _stats = new();
    private CancellationTokenSource _turn = new();
    private TaskCompletionSource<ConfirmAnswer>? _confirm;
    private long _confirmId;
    private TaskCompletionSource<string?>? _secret;
    private long _secretId;
    private long _seq;
    private long _backlogChars;
    private DateTime _lastViewerUtc = DateTime.UtcNow;
    private DateTime _waitingSinceUtc;
    private int _waiting;
    private int _readingInput;
    private IReadOnlyList<AgentStatus> _agents = [];
    private long _choiceId;
    private long _lastProgressTicks;

    public string Instance { get; } = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(4)).ToLowerInvariant();

    public Func<string, bool>? InputHandler { get; set; }
    public Func<ConfirmAnswer, bool>? ConfirmHandler { get; set; }
    public Func<string, bool>? SecretHandler { get; set; }
    public Action? StopHandler { get; set; }
    public Action<int>? StopAgent { get; set; }

    public IReadOnlyList<AgentStatus> Agents
    {
        get
        {
            lock (_sync)
            {
                return _agents;
            }
        }
    }

    public void ShowAgents(IReadOnlyList<AgentStatus> agents)
    {
        lock (_sync)
        {
            _agents = agents;
            for (int i = _events.Count - 1; i >= 0; i--)
            {
                if (_events[i].Json.Contains("\"type\":\"agents\"", StringComparison.Ordinal))
                {
                    _backlogChars -= _events[i].Json.Length;
                    _events.RemoveAt(i);
                }
            }
            Publish("agents", ("agents", agents));
        }
    }

    public void PostStopAgent(int number)
    {
        StopAgent?.Invoke(number);
    }

    public long? PendingConfirmId
    {
        get
        {
            lock (_sync)
            {
                return _confirm is null ? null : _confirmId;
            }
        }
    }

    public long LastSeq
    {
        get
        {
            lock (_sync)
            {
                return _seq;
            }
        }
    }

    public bool ReadingInput => Volatile.Read(ref _readingInput) > 0;

    public bool CanWake => true;

    public IDisposable BeginReadingInput()
    {
        Interlocked.Increment(ref _readingInput);
        return new ReadingScope(this);
    }

    private sealed class ReadingScope(WebUi owner) : IDisposable
    {
        private int _done;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _done, 1) == 0)
            {
                Interlocked.Decrement(ref owner._readingInput);
            }
        }
    }

    public DateTime? IdleSinceUtc
    {
        get
        {
            lock (_sync)
            {
                if (_subscribers.Count > 0 || _waiting == 0)
                {
                    return null;
                }
                return _lastViewerUtc > _waitingSinceUtc ? _lastViewerUtc : _waitingSinceUtc;
            }
        }
    }

    public (List<(long Seq, string Json)> Backlog, ChannelReader<(long Seq, string Json)> Live, IDisposable Subscription) Subscribe(long afterSeq)
    {
        var channel = Channel.CreateBounded<(long Seq, string Json)>(new BoundedChannelOptions(MaxPendingEvents) { FullMode = BoundedChannelFullMode.Wait });
        lock (_sync)
        {
            var backlog = _events.Where(e => e.Seq > afterSeq).ToList();
            _subscribers.Add(channel);
            _lastViewerUtc = DateTime.UtcNow;
            return (backlog, channel.Reader, new Unsubscribe(this, channel));
        }
    }

    private sealed class Unsubscribe(WebUi owner, Channel<(long Seq, string Json)> channel) : IDisposable
    {
        public void Dispose()
        {
            lock (owner._sync)
            {
                owner._subscribers.Remove(channel);
                owner._lastViewerUtc = DateTime.UtcNow;
            }
            channel.Writer.TryComplete();
        }
    }

    public void PostInput(string text)
    {
        if (InputHandler?.Invoke(text) == true)
        {
            return;
        }
        _inputs.Writer.TryWrite(text);
    }

    public bool PostConfirm(long id, ConfirmAnswer answer)
    {
        Func<ConfirmAnswer, bool>? handler;
        lock (_sync)
        {
            if (id != _confirmId)
            {
                return false;
            }
            handler = ConfirmHandler;
        }
        if (handler?.Invoke(answer) == true)
        {
            return true;
        }
        TaskCompletionSource<ConfirmAnswer>? confirm;
        lock (_sync)
        {
            if (id != _confirmId)
            {
                return false;
            }
            confirm = _confirm;
            _confirm = null;
        }
        return confirm?.TrySetResult(answer) == true;
    }

    public void PostStop()
    {
        CancellationTokenSource turn;
        lock (_sync)
        {
            turn = _turn;
        }
        try
        {
            turn.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
        StopHandler?.Invoke();
    }

    public CancellationToken GetTurnToken()
    {
        var next = new CancellationTokenSource();
        CancellationTokenSource previous;
        lock (_sync)
        {
            previous = _turn;
            _turn = next;
        }
        previous.Dispose();
        return next.Token;
    }

    public async Task<string?> ReadInputAsync(SessionMode mode, CancellationToken ct, string? target = null)
    {
        ShowWaiting(mode, target);
        string line;
        using (Wait())
        using (BeginReadingInput())
        {
            line = await _inputs.Reader.ReadAsync(ct);
        }
        ShowReceived(line);
        return line;
    }

    private Waiting Wait()
    {
        lock (_sync)
        {
            if (_waiting++ == 0)
            {
                _waitingSinceUtc = DateTime.UtcNow;
            }
        }
        return new Waiting(this);
    }

    private sealed class Waiting(WebUi owner) : IDisposable
    {
        public void Dispose()
        {
            lock (owner._sync)
            {
                owner._waiting--;
            }
        }
    }

    public void ShowBtw(string question, string answer)
    {
        Publish("btw", ("question", question), ("answer", answer));
    }

    public IReadOnlyList<string> TakeSteering(Func<string, bool> accept)
    {
        var taken = new List<string>();
        while (_inputs.Reader.TryPeek(out var next) && accept(next) && _inputs.Reader.TryRead(out next))
        {
            if (!string.IsNullOrWhiteSpace(next))
            {
                taken.Add(next);
            }
        }
        return taken;
    }

    public void ShowWaiting(SessionMode mode, string? target)
    {
        var parts = _stats.End((text, _) => text);
        if (parts != null)
        {
            Publish("stats", ("text", string.Join(" · ", parts)));
        }
        Publish("idle", ("mode", mode.ToString()), ("target", target));
    }

    public void ShowUserMessage(string text)
    {
        Publish("user", ("text", text));
    }

    public void ShowReceived(string? line)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            return;
        }
        Publish("user", ("text", line));
        if (line[0] != '/')
        {
            _stats.Begin();
            Publish("busy", ("label", "Thinking"));
        }
    }

    public void ShowEnded()
    {
        Publish("ended");
    }

    public void ShowWelcome(string? model, string? endpoint, string? workspace, SessionMode mode, string? context = null)
    {
        Publish("welcome", ("model", model), ("context", context), ("endpoint", endpoint), ("workspace", workspace), ("mode", mode.ToString()), ("version", AppVersion.Text), ("logo", AppLogo.Text));
    }

    public void ShowReply(string text)
    {
        _lastReplyTicks = 0;
        _replyText = "";
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }
        Publish("reply", ("text", text));
    }

    public void ShowReasoning(string text, bool expanded)
    {
        Publish("reasoning", ("text", text), ("expanded", expanded));
    }

    public void ShowToolCall(string name, string arguments)
    {
        _stats.AddTool();
        var (language, diff) = EditPreview(name, arguments);
        Publish("tool_call", ("name", name), ("arguments", arguments), ("line", ToolLine(name, arguments)), ("language", language), ("diff", diff));
        Publish("busy", ("label", $"Running {name}"));
    }

    public void ShowToolResult(string name, string result, ResultView view)
    {
        var (summary, _) = ToolViews.ResultSummary(name, result);
        Publish("tool_result", ("name", name), ("summary", summary), ("result", result), ("expanded", view != ResultView.Summary));
        Publish("busy", ("label", "Thinking"));
    }

    public void ShowStats(Timings? timings, int contextSize)
    {
        _stats.Add(timings, contextSize);
        PublishContext();
    }

    public void ShowTurnMetrics(TurnMetrics metrics)
    {
        _stats.SetMetrics(metrics);
    }

    public void ShowContext(int used, int contextSize)
    {
        _stats.SetContext(used, contextSize);
        PublishContext();
    }

    public void ClearScreen()
    {
        lock (_sync)
        {
            _events.Clear();
            _backlogChars = 0;
        }
        Publish("context_cleared");
    }

    private void PublishContext()
    {
        var context = _stats.LastContext;
        Publish("context", ("text", context?.Text ?? ""), ("percent", context?.Percent), ("cachePercent", _stats.LastCachePercent));
    }

    public void ShowBusy(string label)
    {
        if (_stats.InTurn)
        {
            Publish("busy", ("label", label));
        }
    }

    public void ShowInfo(string message)
    {
        Publish("info", ("text", message));
    }

    public void ShowImage(string relativePath, string fullPath)
    {
        Publish("image", ("path", relativePath));
    }

    public void ShowReport(Report report)
    {
        Publish("report", ("text", report.Text), ("blocks", report.Blocks));
    }

    public void ShowWarning(string message)
    {
        Publish("warning", ("text", message));
    }

    public void ShowError(string message)
    {
        Publish("error", ("text", message));
    }

    public async Task<ConfirmAnswer> ConfirmAsync(string description, Risk risk, CancellationToken ct)
    {
        var confirm = new TaskCompletionSource<ConfirmAnswer>(TaskCreationOptions.RunContinuationsAsynchronously);
        long id;
        lock (_sync)
        {
            _confirm = confirm;
            id = ShowConfirmLocked(description, risk);
        }
        ConfirmAnswer answer = ConfirmAnswer.No;
        try
        {
            using (Wait())
            using (ct.Register(() => confirm.TrySetCanceled(ct)))
            {
                answer = await confirm.Task;
            }
            return answer;
        }
        finally
        {
            ShowConfirmDone(id, answer);
        }
    }

    public async Task<string?> AskAsync(string question, CancellationToken ct)
    {
        var held = HoldInputs();
        ShowInfo(question);
        var answer = await ReadAnswerAsync(held, ct);
        ShowAnswer(answer);
        return answer;
    }

    public async Task<string?> AskChoiceAsync(string question, IReadOnlyList<(string Label, string Description)> options, bool multiSelect, CancellationToken ct)
    {
        var held = HoldInputs();
        long id;
        lock (_sync)
        {
            id = ++_choiceId;
            Publish("choice", ("id", id), ("question", question), ("options", options), ("multi", multiSelect), ("skip", AskUserQuestion.SkipWord));
        }
        string? answer = null;
        try
        {
            answer = await ReadAnswerAsync(held, ct);
            return answer;
        }
        finally
        {
            Publish("choice_done", ("id", id), ("answer", SpectreUi.ChoiceText(answer, options)));
        }
    }

    private List<string> HoldInputs()
    {
        var held = new List<string>();
        while (_inputs.Reader.TryRead(out var waiting))
        {
            held.Add(waiting);
        }
        return held;
    }

    private async Task<string> ReadAnswerAsync(List<string> held, CancellationToken ct)
    {
        try
        {
            using (Wait())
            {
                return await _inputs.Reader.ReadAsync(ct);
            }
        }
        finally
        {
            if (held.Count > 0)
            {
                var arrived = new List<string>();
                while (_inputs.Reader.TryRead(out var next))
                {
                    arrived.Add(next);
                }
                foreach (var message in held)
                {
                    _inputs.Writer.TryWrite(message);
                }
                foreach (var message in arrived)
                {
                    _inputs.Writer.TryWrite(message);
                }
            }
        }
    }

    public void ShowReasoningProgress(string latestLine)
    {
        var line = latestLine.Replace('\r', ' ').Replace('\n', ' ').Trim();
        var now = Environment.TickCount64;
        if (line.Length > 0 && now - _lastProgressTicks < ProgressIntervalMs)
        {
            return;
        }
        _lastProgressTicks = now;
        PublishLive("reasoning_progress", ("text", line.Length > MaxProgressChars ? line[^MaxProgressChars..] : line));
    }

    public void ShowReplyProgress(string textSoFar)
    {
        var now = Environment.TickCount64;
        _replyText = textSoFar;
        if (now - _lastReplyTicks < ProgressIntervalMs)
        {
            return;
        }
        _lastReplyTicks = now;
        PublishLive("reply_progress", ("text", textSoFar));
    }

    public void StopReplyProgress()
    {
        _lastReplyTicks = 0;
        PublishLive("reply_stopped", ("text", _replyText));
        _replyText = "";
    }

    private string _replyText = "";
    private long _lastReplyTicks;

    private const int ProgressIntervalMs = 250;
    private const int MaxProgressChars = 200;

    public async Task<string?> AskSecretAsync(string question, CancellationToken ct)
    {
        var secret = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        long id;
        lock (_sync)
        {
            _secret = secret;
            id = ShowSecretLocked(question);
        }
        string? answer = null;
        try
        {
            using (Wait())
            using (ct.Register(() => secret.TrySetCanceled(ct)))
            {
                answer = await secret.Task;
            }
            return answer;
        }
        finally
        {
            ShowSecretDone(id, !string.IsNullOrWhiteSpace(answer));
        }
    }

    public long ShowSecret(string question)
    {
        lock (_sync)
        {
            return ShowSecretLocked(question);
        }
    }

    private long ShowSecretLocked(string question)
    {
        var id = ++_secretId;
        Publish("secret", ("id", id), ("question", question));
        return id;
    }

    public void ShowSecretDone(long id, bool entered)
    {
        lock (_sync)
        {
            if (_secretId == id)
            {
                _secret = null;
            }
        }
        Publish("secret_done", ("id", id), ("entered", entered));
    }

    public bool PostSecret(long id, string text)
    {
        Func<string, bool>? handler;
        lock (_sync)
        {
            if (id != _secretId)
            {
                return false;
            }
            handler = SecretHandler;
        }
        if (handler?.Invoke(text) == true)
        {
            return true;
        }
        TaskCompletionSource<string?>? secret;
        lock (_sync)
        {
            if (id != _secretId)
            {
                return false;
            }
            secret = _secret;
            _secret = null;
        }
        return secret?.TrySetResult(text) == true;
    }

    public void ShowAnswer(string? answer)
    {
        if (!string.IsNullOrWhiteSpace(answer))
        {
            Publish("user", ("text", answer));
        }
    }

    public long ShowConfirm(string description, Risk risk)
    {
        lock (_sync)
        {
            return ShowConfirmLocked(description, risk);
        }
    }

    private long ShowConfirmLocked(string description, Risk risk)
    {
        var id = ++_confirmId;
        Publish("confirm", ("id", id), ("description", description), ("risk", RiskName(risk)));
        return id;
    }

    public void ShowConfirmDone(long id, ConfirmAnswer answer)
    {
        lock (_sync)
        {
            if (_confirmId == id)
            {
                _confirm = null;
            }
        }
        Publish("confirm_done", ("id", id), ("allowed", answer.IsAllowed()), ("always", answer == ConfirmAnswer.Always));
    }

    public static string RiskName(Risk risk)
    {
        return risk switch
        {
            Risk.Destructive => "destructive",
            Risk.Write => "write",
            _ => "read-only"
        };
    }

    private static string ToolLine(string name, string arguments)
    {
        try
        {
            return Spectre.Console.Markup.Remove(ToolViews.ToolLine(name, arguments)).TrimStart('●', ' ');
        }
        catch (InvalidOperationException)
        {
            return name;
        }
    }

    public static (string? Language, string? Diff) EditPreview(string name, string arguments)
    {
        try
        {
            using var doc = JsonDocument.Parse(arguments);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("path", out var path) || path.ValueKind != JsonValueKind.String)
            {
                return (null, null);
            }
            var language = SyntaxHighlighter.LanguageForPath(path.GetString()!);
            if (name != "edit_file" || ToolViews.ParseEditArgs(root) is not { Count: > 0 } edits)
            {
                return (language, null);
            }

            var lines = new List<string>();
            foreach (var (oldText, newText) in edits)
            {
                var ops = ToolViews.DiffLines(oldText.Replace("\t", "    "), newText.Replace("\t", "    "));
                if (ops.All(o => o.Kind is ToolViews.DiffOpKind.Context or ToolViews.DiffOpKind.Gap))
                {
                    continue;
                }
                if (lines.Count > 0)
                {
                    lines.Add("…");
                }
                lines.AddRange(ops.Select(o => o.Kind switch
                {
                    ToolViews.DiffOpKind.Remove => "-" + o.Text,
                    ToolViews.DiffOpKind.Add => "+" + o.Text,
                    ToolViews.DiffOpKind.Gap => "…" + o.Text,
                    _ => " " + o.Text,
                }));
            }
            return lines.Count == 0 ? (language, null) : (language, string.Join("\n", lines));
        }
        catch (JsonException)
        {
            return (null, null);
        }
    }

    private void PublishLive(string type, params (string Name, object? Value)[] fields)
    {
        lock (_sync)
        {
            var json = ToJson(_seq, type, fields);
            foreach (var subscriber in _subscribers)
            {
                if (!subscriber.Writer.TryWrite((_seq, json)))
                {
                    subscriber.Writer.TryComplete();
                }
            }
        }
    }

    private void Publish(string type, params (string Name, object? Value)[] fields)
    {
        lock (_sync)
        {
            var seq = ++_seq;
            var json = ToJson(seq, type, fields);
            _events.Add((seq, json));
            _backlogChars += json.Length;
            var drop = 0;
            while (_events.Count - drop > 1 && (_events.Count - drop > MaxEvents || _backlogChars > MaxBacklogChars))
            {
                _backlogChars -= _events[drop].Json.Length;
                drop++;
            }
            _events.RemoveRange(0, drop);
            foreach (var subscriber in _subscribers)
            {
                if (!subscriber.Writer.TryWrite((seq, json)))
                {
                    subscriber.Writer.TryComplete();
                }
            }
        }
    }

    private static string ToJson(long seq, string type, (string Name, object? Value)[] fields)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteNumber("seq", seq);
            writer.WriteString("type", type);
            foreach (var (name, value) in fields)
            {
                switch (value)
                {
                    case null:
                        writer.WriteNull(name);
                        break;
                    case string text:
                        writer.WriteString(name, text);
                        break;
                    case bool flag:
                        writer.WriteBoolean(name, flag);
                        break;
                    case int number:
                        writer.WriteNumber(name, number);
                        break;
                    case long number:
                        writer.WriteNumber(name, number);
                        break;
                    case IReadOnlyList<(string Label, string Description)> options:
                        writer.WriteStartArray(name);
                        foreach (var (label, description) in options)
                        {
                            writer.WriteStartObject();
                            writer.WriteString("label", label);
                            writer.WriteString("description", description);
                            writer.WriteEndObject();
                        }
                        writer.WriteEndArray();
                        break;
                    case IReadOnlyList<AgentStatus> agents:
                        writer.WriteStartArray(name);
                        foreach (var agent in agents)
                        {
                            writer.WriteStartObject();
                            writer.WriteNumber("number", agent.Number);
                            writer.WriteString("task", agent.Task);
                            writer.WriteString("state", agent.State.ToString().ToLowerInvariant());
                            writer.WriteString("tool", agent.CurrentTool);
                            writer.WriteString("started", agent.Started.ToUniversalTime().ToString("O"));
                            writer.WriteEndObject();
                        }
                        writer.WriteEndArray();
                        break;
                    case IReadOnlyList<ReportBlock> blocks:
                        writer.WriteStartArray(name);
                        foreach (var block in blocks)
                        {
                            WriteBlock(writer, block);
                        }
                        writer.WriteEndArray();
                        break;
                    default:
                        writer.WriteString(name, value.ToString());
                        break;
                }
            }
            writer.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static void WriteBlock(Utf8JsonWriter writer, ReportBlock block)
    {
        writer.WriteStartObject();
        switch (block)
        {
            case ReportNote note:
                writer.WriteString("kind", "note");
                writer.WriteString("text", note.Text);
                break;
            case ReportTable table:
                writer.WriteString("kind", "table");
                writer.WriteString("title", table.Title);
                writer.WriteBoolean("code", table.CodeFirstColumn);
                writer.WriteStartArray("headers");
                foreach (var header in table.Headers)
                {
                    writer.WriteStringValue(header);
                }
                writer.WriteEndArray();
                writer.WriteStartArray("right");
                foreach (var column in table.RightColumns)
                {
                    writer.WriteNumberValue(column);
                }
                writer.WriteEndArray();
                writer.WriteStartArray("rows");
                foreach (var row in table.Rows)
                {
                    writer.WriteStartArray();
                    foreach (var cell in row)
                    {
                        writer.WriteStringValue(cell);
                    }
                    writer.WriteEndArray();
                }
                writer.WriteEndArray();
                break;
            case ReportItems items:
                writer.WriteString("kind", "items");
                writer.WriteString("title", items.Title);
                writer.WriteStartArray("items");
                foreach (var item in items.Items)
                {
                    writer.WriteStartObject();
                    writer.WriteString("name", item.Name);
                    writer.WriteString("text", item.Text);
                    writer.WriteString("badge", item.Badge);
                    writer.WriteEndObject();
                }
                writer.WriteEndArray();
                break;
        }
        writer.WriteEndObject();
    }
}
