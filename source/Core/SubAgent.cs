using System.Diagnostics;
using System.Text;
using System.Text.Json;

using SolventiusHarness.Backend;
using SolventiusHarness.Tools;
using SolventiusHarness.UI;

namespace SolventiusHarness.Core;

public record SubAgentRequest(string Description, string Prompt, string? Model, bool Simple, bool UserAsked = false);

public record SubAgentPolicy(ToolApproval Approval, bool PreApproved);

public record SubAgentTarget(string Model, HttpClient Http, IInferenceBackend Inference, int ContextSize, ModelThinking? Thinking, int? MaxTokens = null);

public class SubAgent
{
    public const int MaxPerTurn = 5;
    public const int MaxRunning = 16;
    public const int MinResultChars = 2000;
    public const int MaxResultChars = 16000;
    public const double ContextGuard = 0.8;
    public const double WrapUpAt = 0.65;
    public const int WrapUpSteps = 10;
    private const double CharsPerToken = 3.5;
    private static readonly string[] FileTools = ["edit_file", "create_file", "delete_file_or_folder"];

    public const string Instructions = "\n\nYou are a sub-agent. The main agent gave you one task. Work on it alone with your tools. Do only that task. You run in the background, and the main agent presents the results to the user: do not make charts, graphs, reports, documents or other files unless the task asks for them by name. The user does not see your messages, and you cannot ask the main agent or the user anything. If the task needs the user's decision, such as approval of changes, do not make those changes: put your full proposals in your answer so the main agent can ask. Before you answer, delete the scratch files you made only for yourself (test scripts, notes, temporary output); keep the files the task asked for. Saved shell output in .solv/temp is deleted when you finish, so put what matters into your answer. When you are done, answer with your findings for the main agent: the facts, numbers and sources it asked for, with file paths and line numbers. Give the data itself, not a summary of it. Keep it compact: no introduction, no padding. Do not repeat whole files.";
    public static string TooLarge(int chars) => $"error: the tool ran, but its result ({chars} chars) is too large for your free context and was not added. Ask for a smaller part, for example read_file with start_line and end_line.";
    public const string LimitNote = "Your tools are gone: you cannot read, search or run anything more. Write your final answer now from what you already found: every finding, with file paths and line numbers. Do not write what you would check next.";
    public const string WrapUpNote = "\n\nNote from the harness: you are close to your step or context limit. Stop exploring. Within your next few steps, write your final answer with everything you found so far.";

    private readonly string _description;
    private readonly SubAgentTarget _target;
    private readonly List<Tool> _tools;
    private readonly Func<ToolCall, CancellationToken, Task<string>> _runTool;
    private readonly IUserInterface _ui;
    private readonly SessionUsage _usage;
    private readonly TurnMeter? _meter;
    private readonly CancellationTokenSource _stop = new();
    private readonly List<string> _changedFiles = [];
    private readonly List<string> _createdFiles = [];
    private bool _shellRan;
    private string? _lastText;
    private bool _wrapUpSent;
    private int _used;
    private long _tokens;
    private readonly RepeatGuard _repeats = new();
    private readonly OutputRepeatGuard _outputRepeats = new();

    public SubAgent(string description, SubAgentTarget target, List<Tool> tools, Func<ToolCall, CancellationToken, Task<string>> runTool, IUserInterface ui, SessionUsage usage, TurnMeter? meter = null)
    {
        _description = description;
        _target = target;
        _tools = tools;
        _runTool = runTool;
        _ui = ui;
        _usage = usage;
        _meter = meter;
    }

    public int ResultCap { get; init; } = MaxResultChars;
    public Action<string?>? OnTool { get; set; }
    public Action<int?, long>? OnUsage { get; set; }
    public Func<string, bool>? StillExists { get; init; }
    public int TurnLimit { get; init; } = Filters.MaxAgenticTurns;
    public TimeSpan? TimeLimit { get; init; }

    public static string TimeLimitReached(TimeSpan limit) => $"stopped: the sub-agent reached its time limit of {limit.TotalMinutes.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture)} min. Its answer so far:\n";

    public static int ResultCapFor(int mainContextSize)
    {
        return Math.Clamp(mainContextSize / 8, MinResultChars, MaxResultChars);
    }

    public static int TotalResultCapFor(int mainContextSize)
    {
        return mainContextSize <= 0 ? MaxResultChars * 4 : Math.Clamp(mainContextSize, MinResultChars * 2, MaxResultChars * 4);
    }

    public void Stop()
    {
        _stop.Cancel();
    }

    public async Task<string> RunAsync(string systemPrompt, string task, CancellationToken ct)
    {
        using var timer = new CancellationTokenSource();
        if (TimeLimit is { } limit)
        {
            timer.CancelAfter(limit);
        }
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _stop.Token, timer.Token);
        var request = new ChatRequest
        {
            Model = _target.Model,
            Messages = [new Message { Role = Role.System, Content = systemPrompt }, new Message { Role = Role.User, Content = task }],
            Tools = _tools
        };
        try
        {
            return await LoopAsync(request, linked.Token);
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            return Finish("stopped: the user stopped the sub-agent. Its answer so far:\n" + (_lastText ?? "(none)"));
        }
        catch (OperationCanceledException) when (timer.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            return Finish(TimeLimitReached(TimeLimit!.Value) + (_lastText ?? "(none)"));
        }
    }

    private async Task<string> LoopAsync(ChatRequest request, CancellationToken ct)
    {
        for (int turn = 0; turn < TurnLimit; turn++)
        {
            (ChatResponse? response, string? error) = await SendAsync(request, ct);
            if (response is null)
            {
                return Finish($"error: sub-agent failed: {error}" + (_lastText is null ? "" : $"\nIts answer so far:\n{_lastText}"));
            }

            Message reply = response.Choices![0].Message!;
            request.Messages!.Add(ToolCalls.WithValidArguments(reply));
            if (!string.IsNullOrWhiteSpace(reply.Content))
            {
                _lastText = reply.Content;
            }
            if (reply.ToolCalls is not { Count: > 0 })
            {
                return Finish(reply.Content);
            }

            _meter?.AddCalls(reply.ToolCalls.Count);
            int used = PromptTokens(response);
            foreach (ToolCall call in reply.ToolCalls)
            {
                string name = call.Function?.Name ?? "";
                OnTool?.Invoke(name);
                _ui.ShowToolCall($"{_description} › {name}", call.Function?.Arguments ?? "");
                string result = _repeats.IsRepeated(call)
                    ? RepeatGuard.Refusal(name)
                    : Secrets.Hide(await _runTool(call, ct));
                Track(call, result);
                if (_outputRepeats.IsStuck(call, result))
                {
                    result += $"\n\n{OutputRepeatGuard.Note}";
                }
                int tokens = (int)(result.Length / CharsPerToken);
                if (used + tokens > _target.ContextSize * ContextGuard)
                {
                    result = TooLarge(result.Length);
                    tokens = (int)(result.Length / CharsPerToken);
                }
                used += tokens;
                _ui.ShowToolResult($"{_description} › {name}", UntrustedInput.Unwrap(result), ResultView.Summary);
                request.Messages.Add(new Message { Role = Role.Tool, ToolCallId = call.Id, Content = result });
            }
            _used = used;

            if (PromptTokens(response) > _target.ContextSize * ContextGuard)
            {
                break;
            }
            if (!_wrapUpSent && (TurnLimit - turn - 1 <= WrapUpSteps || used > _target.ContextSize * WrapUpAt))
            {
                _wrapUpSent = true;
                request.Messages[^1].Content += WrapUpNote;
            }
        }

        request.Messages!.Add(new Message { Role = Role.User, Content = LimitNote });
        request.ToolChoice = _target.Inference.IsLocal ? null : "none";
        (ChatResponse? last, string? lastError) = await SendAsync(request, ct, new ModelThinking { Enabled = false });
        if (last is null)
        {
            return Finish($"error: sub-agent failed: {lastError}" + (_lastText is null ? "" : $"\nIts answer so far:\n{_lastText}"));
        }
        return Finish(last.Choices![0].Message!.Content);
    }

    private async Task<(ChatResponse? Response, string? Error)> SendAsync(ChatRequest request, CancellationToken ct, ModelThinking? thinking = null)
    {
        request.MaxTokens = ReplyMaxTokens();
        long start = Stopwatch.GetTimestamp();
        ChatResult result;
        try
        {
            result = await RateLimit.SendAsync(_target.Inference, _target.Http, request, thinking ?? _target.Thinking, _ui, $"Sub-agent: {_description}", ct);
        }
        finally
        {
            _meter?.AddStep(Stopwatch.GetElapsedTime(start));
        }
        if (result.Response?.Choices is not { Count: > 0 } || result.Response.Choices[0].Message is null)
        {
            return (null, result.Error ?? "no reply");
        }
        _usage.Add(request.Model, result.Response.Usage);
        int step = PromptTokens(result.Response);
        _tokens += step;
        OnUsage?.Invoke(_target.ContextSize > 0 ? (int)(step * 100L / _target.ContextSize) : null, _tokens);
        return (result.Response, null);
    }

    private int? ReplyMaxTokens()
    {
        if (_target.MaxTokens is not > 0 || _target.ContextSize <= 0)
        {
            return _target.MaxTokens;
        }
        int configured = _target.MaxTokens.Value;
        int room = _target.ContextSize - _used - _target.ContextSize / 20;
        return Math.Clamp(room, Math.Min(configured, 1024), configured);
    }

    private static int PromptTokens(ChatResponse response)
    {
        if (response.Usage?.PromptTokens is { } prompt)
        {
            return prompt + (response.Usage.CompletionTokens ?? 0);
        }
        return (response.Timings?.PromptN ?? 0) + (response.Timings?.CacheN ?? 0) + (response.Timings?.PredictedN ?? 0);
    }

    private void Track(ToolCall call, string result)
    {
        string name = call.Function?.Name ?? "";
        if (name == "run_shell")
        {
            _shellRan = true;
            return;
        }
        if (!FileTools.Contains(name) || !result.StartsWith("ok", StringComparison.Ordinal))
        {
            return;
        }
        try
        {
            using var doc = JsonDocument.Parse(call.Function?.Arguments ?? "");
            if (!doc.RootElement.TryGetProperty("path", out var path) || path.ValueKind != JsonValueKind.String || path.GetString() is not { Length: > 0 } text)
            {
                return;
            }
            if (name == "delete_file_or_folder" && _createdFiles.Remove(text))
            {
                _changedFiles.Remove(text);
                return;
            }
            if (name == "create_file" && result.StartsWith("ok: created", StringComparison.Ordinal) && !_createdFiles.Contains(text))
            {
                _createdFiles.Add(text);
            }
            if (!_changedFiles.Contains(text))
            {
                _changedFiles.Add(text);
            }
        }
        catch (JsonException)
        {
        }
    }

    private string Finish(string? text)
    {
        string answer = string.IsNullOrWhiteSpace(text) ? "(the sub-agent gave no answer)" : text.Trim();
        if (answer.Length > ResultCap)
        {
            answer = answer[..ResultCap] + $"\n[cut at {ResultCap} chars]";
        }
        var result = new StringBuilder(answer);
        result.Append(_changedFiles.Count > 0 ? $"\n\nFiles changed: {string.Join(", ", _changedFiles)}" : "\n\nFiles changed: none");
        if (_shellRan)
        {
            result.Append(" (shell commands ran; they may also have changed files)");
        }
        List<string> left = [.. _createdFiles.Where(f => StillExists?.Invoke(f) ?? true)];
        if (left.Count > 0)
        {
            result.Append($"\nNew files it left: {string.Join(", ", left)}. If one is a scratch file, ask the user before deleting it.");
        }
        return result.ToString();
    }
}
