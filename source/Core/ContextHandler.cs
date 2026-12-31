using System.Diagnostics;
using System.Globalization;
using System.Text;

using SolventiusHarness.Backend;
using SolventiusHarness.UI;

namespace SolventiusHarness.Core;

public record CompactOutcome(bool Changed, bool Summarized, string? Error = null, Exception? Exception = null, bool InTurn = false, bool Skipped = false);

public enum CompactReason { Auto, Command, ServerFull }

public class ContextHandler
{
    public const string SummaryPrefix = "[Summary of the earlier conversation]";
    public const string TurnSummaryPrefix = "[Summary of the earlier steps of this task]";
    public const string SummaryEnd = "[End of summary]";
    private const string EarlierStepsNote = "[harness] The messages below are earlier steps of the current task.";
    public Action? HistoryRewritten { get; init; }
    public Func<int>? TurnStart { get; set; }
    private const string SummaryPrompt = "Summarize the conversation above so you can continue the work without it. Write plain text in short sections (omit empty ones): Goal, Decisions, Files changed and their state, Open tasks, User preferences, Mistakes not to repeat. Keep the summary shorter than the messages above. Do not call tools.";
    private const int PromptReserve = 500;
    private static readonly ModelThinking SummaryThinking = new() { Enabled = false };

    private readonly HarnessSettings _settings;
    private readonly ChatRequest _chatRequest;
    private readonly IUserInterface _ui;
    private readonly IInferenceBackend _inference;
    private readonly HttpClient _httpClient;
    private readonly SessionUsage _usage;
    private readonly Logger.ILogger _log;
    private string? _previousModel = "none";
    private bool _warnedNoTrigger;

    public ContextHandler(HarnessSettings settings, ChatRequest chatRequest, IUserInterface ui, IInferenceBackend inference, HttpClient httpClient, SessionUsage usage, Logger.ILogger log)
    {
        _settings = settings;
        _chatRequest = chatRequest;
        _ui = ui;
        _inference = inference;
        _httpClient = httpClient;
        _usage = usage;
        _log = log;
    }

    public int Budget()
    {
        var model = _settings.AppState.ActiveModelConfig;
        int ctx = model?.ContextSize ?? 0;
        if (ctx <= 0)
        {
            return 0;
        }
        int reserve = Math.Min(model?.MaxTokens ?? 0, ctx / 8);
        int budget = Math.Max(0, ctx - reserve - ctx / 20);
        int compactAt = CompactAt();
        return compactAt > budget ? Math.Min(compactAt, Math.Max(0, ctx - ctx / 20 - ctx / 16)) : budget;
    }

    public int Trigger()
    {
        int budget = Budget();
        if (budget <= 0)
        {
            return 0;
        }
        int compactAt = CompactAt();
        return compactAt > 0 ? Math.Min(compactAt, budget) : (int)(budget * 0.95);
    }

    public int? ReplyMaxTokens()
    {
        var model = _settings.AppState.ActiveModelConfig;
        int? configured = model?.MaxTokens;
        int ctx = model?.ContextSize ?? 0;
        if (configured is not > 0 || ctx <= 0)
        {
            return configured;
        }
        int room = ctx - EstimateUsed() - ctx / 20;
        return Math.Clamp(room, Math.Min(configured.Value, 1024), configured.Value);
    }

    private int CompactAt()
    {
        int modelCompactAt = _settings.AppState.ActiveModelConfig?.CompactAt ?? 0;
        return modelCompactAt > 0 ? modelCompactAt : _settings.UserSettings.CompactAt;
    }

    public int FindCutIndex()
    {
        var messages = _chatRequest.Messages;
        if (messages == null)
        {
            return -1;
        }
        var userIndexes = new List<int>();
        for (int i = 0; i < messages.Count; i++)
        {
            if (messages[i].Role == Role.User)
            {
                userIndexes.Add(i);
            }
        }
        if (userIndexes.Count < 2)
        {
            return -1;
        }
        int cut = userIndexes[^2];
        if (TurnStart?.Invoke() is int start && start >= 1 && start < cut && messages[start].Role == Role.User)
        {
            cut = start;
        }
        return cut;
    }

    private int TurnTaskIndex()
    {
        var messages = _chatRequest.Messages!;
        if (TurnStart?.Invoke() is int start && start >= 1 && start < messages.Count && messages[start].Role == Role.User)
        {
            return start;
        }
        return messages.FindLastIndex(m => m.Role == Role.User);
    }

    public int FindTurnCutIndex()
    {
        var messages = _chatRequest.Messages;
        if (messages == null)
        {
            return -1;
        }
        int task = TurnTaskIndex();
        if (task < 1)
        {
            return -1;
        }
        var rounds = new List<int>();
        for (int i = task + 1; i < messages.Count; i++)
        {
            if (messages[i].Role == Role.Assistant)
            {
                rounds.Add(i);
            }
        }
        if (rounds.Count < 2)
        {
            return -1;
        }

        int trigger = Trigger();
        int keep = trigger > 0 ? trigger / 4 : int.MaxValue;
        int cut = rounds[^1];
        for (int k = rounds.Count - 2; k >= 1 && EstimateTokens(messages.Skip(rounds[k])) <= keep; k--)
        {
            cut = rounds[k];
        }
        return cut;
    }

    public string Describe(int usedContext)
    {
        return DescribeReport(usedContext).Text;
    }

    public UI.Report DescribeReport(int usedContext)
    {
        int budget = Budget();
        var messages = _chatRequest.Messages ?? [];
        int system = EstimateTokens(messages.Take(1)) + EstimateToolTokens();
        int history = EstimateTokens(messages.Skip(1));
        var summary = $"Context: used {Number(usedContext)}, budget {Number(budget)}, compaction at {Number(Trigger())}, compactions this session {_usage.Compactions}";
        var text = new StringBuilder();
        text.Append($"{summary}\n");
        text.Append($"  {"part",-16}{"tokens",10}{"% of budget",14}\n");
        text.Append($"  {"system + tools",-16}{Number(system),10}{Percent(system, budget),14}\n");
        text.Append($"  {"history",-16}{Number(history),10}{Percent(history, budget),14}");
        var table = new UI.ReportTable(null, ["part", "tokens", "% of budget"],
            [["system + tools", Number(system), Percent(system, budget)], ["history", Number(history), Percent(history, budget)]], [1, 2]);
        return new UI.Report(text.ToString(), [new UI.ReportNote(summary), table]);
    }

    public async Task<CompactOutcome?> VerifyAutoCompact(int usedContext, CancellationToken ct)
    {
        int expected = usedContext + EstimateNewTokens();
        if (usedContext < 0 || expected <= 0 || !_settings.AutoCompactFor(_settings.AppState.ActiveModel))
        {
            return null;
        }

        if (_previousModel != _settings.AppState.ActiveModel)
        {
            _previousModel = _settings.AppState.ActiveModel;
            _warnedNoTrigger = false;
        }

        int trigger = Trigger();
        if (trigger <= 0)
        {
            if (!_warnedNoTrigger)
            {
                _ui.ShowWarning("Could not determine context for automatic compression. Use /compact command if needed.");
                _warnedNoTrigger = true;
            }
            return null;
        }

        if (expected <= trigger || FindCut().Index < 0)
        {
            return null;
        }

        string reason = CompactAt() > 0 && trigger < (int)(Budget() * 0.95)
            ? $"Context reached {Number(expected)} / {Number(trigger)} tokens (compact_at) - compacting..."
            : $"Context {Percent(expected, _settings.AppState.ActiveModelConfig?.ContextSize ?? 0)} full - compacting...";
        _ui.ShowInfo(reason);
        return await CompactAsync(usedContext, null, CompactReason.Auto, ct);
    }

    public async Task<CompactOutcome> CompactAsync(int usedContext, string? focus, CompactReason reason, CancellationToken ct)
    {
        var messages = _chatRequest.Messages;
        if (messages == null)
        {
            return new CompactOutcome(Changed: false, Summarized: false);
        }

        var clock = Stopwatch.StartNew();
        int trigger = Trigger();
        int before = EstimateTokens(messages);
        int used = usedContext > 0 ? usedContext + EstimateNewTokens() : before + EstimateToolTokens();
        var original = messages.ToList();
        DropOldReasoning();
        StubOldToolResults();
        int afterStubs = EstimateTokens(messages);

        bool stillOver = used - (before - afterStubs) > trigger;
        if (reason == CompactReason.Auto && !stillOver)
        {
            return StubOutcome(before, afterStubs, used, "stubs", clock);
        }

        var (cutIndex, inTurn) = FindCut();
        bool over = reason == CompactReason.ServerFull || (trigger > 0 && (stillOver || afterStubs + EstimateToolTokens() > trigger));
        if (over && (cutIndex < 0 || !KeptPartFits(cutIndex, inTurn)))
        {
            StubOldToolResults(wholeHistory: true);
            int afterAll = EstimateTokens(messages);
            if (afterAll < afterStubs)
            {
                return StubOutcome(before, afterAll, used, "stubs-all", clock);
            }
        }

        if (cutIndex < 0)
        {
            return StubOutcome(before, afterStubs, used, "stubs", clock);
        }
        return await SummarizeAsync(original, focus, reason, cutIndex, inTurn, before, afterStubs < before, used, clock, ct);
    }

    private (int Index, bool InTurn) FindCut()
    {
        int cut = FindCutIndex();
        return cut >= 3 ? (cut, false) : (FindTurnCutIndex(), true);
    }

    private int TaskIndex(bool inTurn)
    {
        return inTurn ? TurnTaskIndex() : 0;
    }

    private CompactOutcome StubOutcome(int before, int after, int used, string pass, Stopwatch clock)
    {
        bool changed = after < before;
        if (changed)
        {
            Finish(before, after, used, pass, 0, clock);
        }
        return new CompactOutcome(Changed: changed, Summarized: false);
    }

    private async Task<CompactOutcome> SummarizeAsync(List<Message> original, string? focus, CompactReason reason, int cutIndex, bool inTurn, int before, bool stubbed, int used, Stopwatch clock, CancellationToken ct)
    {
        var messages = _chatRequest.Messages!;
        int budget = Budget();
        int summaryMax = SummaryMaxTokens(budget);
        int toolTokens = EstimateToolTokens();
        int task = TaskIndex(inTurn);
        string prefix = inTurn ? TurnSummaryPrefix : SummaryPrefix;
        string startRole = inTurn ? Role.Assistant : Role.User;
        if (!KeptPartFits(cutIndex, inTurn))
        {
            return new CompactOutcome(Changed: stubbed, Summarized: false, "Conversation too long - use /reset");
        }

        Message? system = messages.Count > 0 && messages[0].Role == Role.System ? messages[0] : null;
        int systemTokens = system == null ? 0 : EstimateTokens([system]);
        int capacity = budget > 0 ? Math.Max(1, budget - 2 * summaryMax - PromptReserve - toolTokens - systemTokens) : int.MaxValue;
        int first = inTurn ? task : 1;
        var rawSlice = original.GetRange(first, cutIndex - first);
        var slice = EstimateTokens(rawSlice, countImages: false) <= capacity ? rawSlice : messages.GetRange(first, cutIndex - first);
        var (chunks, dropped) = SplitAtTurns(slice, capacity, startRole);

        _ui.ShowBusy("Compacting");
        string summary = "";
        try
        {
            foreach (var chunk in chunks)
            {
                var request = chunk.Select(m => WithoutImages(m)).ToList();
                if (summary.Length > 0 && request.Count > 0 && request[0].Role == Role.User)
                {
                    request[0] = request[0] with { Content = $"{prefix} {summary}\n\n{request[0].Content}" };
                }
                else if (summary.Length > 0)
                {
                    request.Insert(0, new Message { Role = Role.User, Content = $"{prefix} {summary}" });
                }
                else if (request.Count > 0 && request[0].Role != Role.User)
                {
                    request.Insert(0, new Message { Role = Role.User, Content = EarlierStepsNote });
                }
                request.Add(new Message { Role = Role.User, Content = string.IsNullOrWhiteSpace(focus) ? SummaryPrompt : $"{SummaryPrompt} Keep details about: {focus.Trim()}." });
                if (system != null)
                {
                    request.Insert(0, system);
                }

                ChatResult result = await RateLimit.SendAsync(_inference, _httpClient, SummaryRequest(request, summaryMax), SummaryThinking, _ui, "Compacting", ct);
                _usage.Add(_chatRequest.Model, result.Response?.Usage);
                string? text = result.Response?.Choices?.FirstOrDefault()?.Message?.Content;
                if (!string.IsNullOrWhiteSpace(text))
                {
                    summary = text;
                    continue;
                }
                if (result.Status == null || (!result.ContextExceeded && result.Status != 413))
                {
                    return new CompactOutcome(Changed: stubbed, Summarized: false, result.Error ?? "The summary was empty.", result.Exception);
                }
                dropped += chunk.Count(m => m.Role == startRole);
            }
        }
        finally
        {
            _ui.ShowBusy("Thinking");
        }

        if (summary.Length == 0 && dropped == 0)
        {
            return new CompactOutcome(Changed: stubbed, Summarized: false, "The summary was empty.");
        }

        var content = new StringBuilder();
        if (summary.Length > 0)
        {
            content.Append($"{prefix} {summary}");
        }
        if (dropped > 0)
        {
            string unit = inTurn ? "step" : "turn";
            content.Append($"{(content.Length > 0 ? "\n" : "")}[{dropped} earlier {(dropped == 1 ? unit : unit + "s")} dropped]");
        }
        if (inTurn)
        {
            string taskText = messages[task].Content ?? "";
            int old = taskText.IndexOf($"\n\n{TurnSummaryPrefix}", StringComparison.Ordinal);
            messages.RemoveRange(task + 1, cutIndex - task - 1);
            messages[task] = messages[task] with { Content = $"{(old >= 0 ? taskText[..old] : taskText)}\n\n{content}" };
        }
        else
        {
            messages.RemoveRange(1, cutIndex - 1);
            messages[1] = messages[1] with { Content = $"{content}\n\n{SummaryEnd}\n\n{messages[1].Content}" };
        }
        int after = EstimateTokens(messages);
        if (reason == CompactReason.Command && string.IsNullOrWhiteSpace(focus) && dropped == 0)
        {
            int sliceBefore = EstimateTokens(rawSlice, countReasoning: false);
            if ((sliceBefore >= 100 || summary.Length >= 200) && after >= before)
            {
                messages.Clear();
                messages.AddRange(original);
                _ui.ShowInfo("Summary was not shorter than the earlier turns; kept the original conversation (cache preserved).");
                return new CompactOutcome(Changed: false, Summarized: false, Skipped: true);
            }
        }
        HistoryRewritten?.Invoke();
        _usage.Compactions++;
        Finish(before, after, used, dropped > 0 ? "summary-dropped" : chunks.Count > 1 ? "summary-chunks" : "summary", dropped, clock);
        return new CompactOutcome(Changed: true, Summarized: true, InTurn: inTurn);
    }

    private bool KeptPartFits(int cutIndex, bool inTurn)
    {
        var messages = _chatRequest.Messages!;
        int budget = Budget();
        if (budget <= 0)
        {
            return true;
        }
        int task = TaskIndex(inTurn);
        return EstimateTokens(messages.Take(task + 1)) + EstimateToolTokens() + EstimateTokens(messages.Skip(cutIndex)) + SummaryMaxTokens(budget) <= budget;
    }

    public int EstimateUsed()
    {
        return EstimateTokens(_chatRequest.Messages ?? []) + EstimateToolTokens();
    }

    public int EstimateUsedBeforeNew()
    {
        return EstimateUsed() - EstimateNewTokens();
    }

    public bool ToolResultFits(string result, int usedContext)
    {
        int budget = Budget();
        if (budget <= 0)
        {
            return true;
        }
        int added = EstimateNewTokens() + (int)(result.Length / 3.5);
        return usedContext + added <= budget && added <= budget / 2;
    }

    private ChatRequest SummaryRequest(List<Message> messages, int maxTokens)
    {
        return new ChatRequest
        {
            Model = _chatRequest.Model,
            ChatTemplateKwargs = _chatRequest.ChatTemplateKwargs,
            ReasoningEffort = _chatRequest.ReasoningEffort,
            Tools = _chatRequest.Tools,
            ToolChoice = _inference.IsLocal ? null : "none",
            ParallelToolCalls = _chatRequest.ParallelToolCalls,
            MaxTokens = maxTokens,
            Messages = messages
        };
    }

    private static int SummaryMaxTokens(int budget)
    {
        return budget > 0 ? Math.Max(1, Math.Min(5000, budget / 10)) : 5000;
    }

    private static (List<List<Message>> Chunks, int Dropped) SplitAtTurns(List<Message> old, int capacity, string startRole)
    {
        var turns = new List<List<Message>>();
        foreach (var message in old)
        {
            if (message.Role == startRole || turns.Count == 0)
            {
                turns.Add([]);
            }
            turns[^1].Add(message);
        }

        var chunks = new List<List<Message>>();
        var current = new List<Message>();
        int currentTokens = 0;
        int dropped = 0;
        foreach (var turn in turns)
        {
            int tokens = EstimateTokens(turn, countImages: false);
            if (tokens > capacity)
            {
                dropped++;
                continue;
            }
            if (current.Count > 0 && currentTokens + tokens > capacity)
            {
                chunks.Add(current);
                current = [];
                currentTokens = 0;
            }
            current.AddRange(turn);
            currentTokens += tokens;
        }
        if (current.Count > 0)
        {
            chunks.Add(current);
        }
        return (chunks, dropped);
    }

    private void Finish(int before, int after, int used, string pass, int dropped, Stopwatch clock)
    {
        int afterDisplay = Math.Min(EstimateUsed(), Math.Max(0, used - (before - after)));
        _log.LogInfo($"compaction: trigger={Trigger()} pass={pass} used={used} tokens {before}->{after} dropped={dropped} {clock.ElapsedMilliseconds} ms");
        _ui.ShowInfo($"Compacted {Thousands(used)} -> {Thousands(afterDisplay)} tokens. The next request reads the whole prompt again (no cache).");
    }

    private static string Thousands(int tokens)
    {
        return tokens >= 1000 ? $"{(tokens + 500) / 1000}k" : tokens.ToString();
    }

    private static string Number(int value)
    {
        return value.ToString("N0", CultureInfo.InvariantCulture);
    }

    private static string Percent(int part, int whole)
    {
        return whole <= 0 ? "?" : $"{(int)Math.Round(100.0 * part / whole)} %";
    }

    private int EstimateNewTokens()
    {
        var messages = _chatRequest.Messages;
        if (messages == null)
        {
            return 0;
        }

        int lastReply = messages.FindLastIndex(m => m.Role != Role.System && m.Role != Role.User && m.Role != Role.Tool);
        return EstimateTokens(messages.Skip(lastReply + 1));
    }

    private static int EstimateTokens(IEnumerable<Message> messages, bool countImages = true, bool countReasoning = true)
    {
        var list = messages as IReadOnlyList<Message> ?? messages.ToList();
        int lastUser = -1;
        for (int i = list.Count - 1; i >= 0 && lastUser < 0; i--)
        {
            if (list[i].Role == Role.User)
            {
                lastUser = i;
            }
        }
        int chars = 0;
        int imageTokens = 0;
        for (int i = 0; i < list.Count; i++)
        {
            var message = list[i];
            chars += message.Content?.Length ?? 0;
            if (countReasoning && i > lastUser)
            {
                chars += message.ReasoningContent?.Length ?? 0;
            }
            foreach (var call in message.ToolCalls ?? [])
            {
                chars += call.Function?.Arguments?.Length ?? 0;
            }
            if (countImages)
            {
                foreach (var image in message.Images ?? [])
                {
                    imageTokens += ImageTokens(image);
                }
            }
        }
        return (int)(chars / 3.5) + imageTokens;
    }

    private static int ImageTokens(ImagePart image)
    {
        return image.Width > 0 && image.Height > 0 ? (int)Math.Min(1600L, (long)image.Width * image.Height / 750) : 1500;
    }

    internal static Message WithoutImages(Message message, int count = int.MaxValue)
    {
        if (message.Images is not { Count: > 0 })
        {
            return message;
        }
        var removed = message.Images.Take(count).ToList();
        var left = message.Images.Skip(removed.Count).ToList();
        string stubs = string.Join("\n", removed.Select(i => $"[image removed: {i.Name}, {i.Width}×{i.Height} — add the image again if needed]"));
        return message with { Content = string.IsNullOrEmpty(message.Content) ? stubs : $"{message.Content}\n{stubs}", Images = left.Count > 0 ? left : null };
    }

    private int EstimateToolTokens()
    {
        int chars = 0;
        foreach (var tool in _chatRequest.Tools ?? [])
        {
            chars += (tool.Function?.Name?.Length ?? 0) + (tool.Function?.Description?.Length ?? 0) + (tool.Function?.Parameters?.ToJsonString().Length ?? 0);
        }
        return (int)(chars / 3.5);
    }

    public void StubOldToolResults(bool wholeHistory = false)
    {
        var messages = _chatRequest.Messages;
        if (messages == null)
        {
            return;
        }

        int keepFrom = messages.Count;
        if (!wholeHistory)
        {
            var userIndexes = new List<int>();
            for (int i = 0; i < messages.Count; i++)
            {
                if (messages[i].Role == Role.User)
                {
                    userIndexes.Add(i);
                }
            }
            if (userIndexes.Count <= 2)
            {
                return;
            }
            keepFrom = userIndexes[^2];
        }
        int lastUser = messages.FindLastIndex(m => m.Role == Role.User);
        var calls = new Dictionary<string, ToolCall>();
        for (int i = 0; i < keepFrom; i++)
        {
            var message = messages[i];
            if (i != lastUser && message.Images is { Count: > 0 })
            {
                message = WithoutImages(message);
                messages[i] = message;
            }
            foreach (var call in message.ToolCalls ?? [])
            {
                if (call.Id != null)
                {
                    calls[call.Id] = call;
                }
            }
            if (message.Role == Role.Tool && message.ToolCallId != null && calls.TryGetValue(message.ToolCallId, out var origin))
            {
                string stub = BuildStub(origin, message.Content);
                if (stub.Length < (message.Content?.Length ?? 0))
                {
                    messages[i] = message with { Content = stub };
                    HistoryRewritten?.Invoke();
                }
            }
        }
    }

    private void DropOldReasoning()
    {
        var messages = _chatRequest.Messages;
        if (messages == null)
        {
            return;
        }

        int lastReply = messages.FindLastIndex(m => m.Role == Role.Assistant);
        bool changed = false;
        for (int i = 0; i < lastReply; i++)
        {
            if (messages[i].Role == Role.Assistant && !string.IsNullOrEmpty(messages[i].ReasoningContent))
            {
                messages[i] = messages[i] with { ReasoningContent = null };
                changed = true;
            }
        }
        if (changed)
        {
            HistoryRewritten?.Invoke();
        }
    }

    public static string WithoutTurnSummary(string content)
    {
        int summary = content.LastIndexOf($"\n\n{TurnSummaryPrefix}", StringComparison.Ordinal);
        return summary < 0 ? content : content[..summary];
    }

    private static string BuildStub(ToolCall call, string? content)
    {
        if (content != null && content.StartsWith("[removed to save space", StringComparison.Ordinal))
        {
            return content;
        }
        string args = call.Function?.Arguments ?? "";
        if (args.Length > 100)
        {
            args = args[..100] + "…";
        }
        int lines = content == null ? 0 : content.Split('\n').Length;
        return $"[removed to save space: {call.Function?.Name} {args}, {lines} lines — call again if needed]";
    }
}
