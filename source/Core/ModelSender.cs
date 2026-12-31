using System.Diagnostics;

using SolventiusHarness.Backend;
using SolventiusHarness.UI;

namespace SolventiusHarness.Core;

public sealed class ModelSender(ChatRequest chat, ModelSession models, HarnessSettings settings, SessionUsage usage, TurnHistory turn, TurnMeter meter, Compaction compaction, Func<ContextHandler?> context, IUserInterface ui, Reporter report)
{
    private readonly HashSet<string> _parallelRejected = [];
    private string? _warnedVisionModel;

    public async Task<ChatResponse?> SendAsync(CancellationToken ct, bool retried = false)
    {
        AppState appState = settings.AppState;
        ModelThinking? thinking = models.Thinking;
        chat.MaxTokens = context()?.ReplyMaxTokens() ?? appState.ActiveModelConfig?.MaxTokens;
        var outgoing = chat;
        if (appState.ActiveModelConfig?.Vision == false && outgoing.Messages!.Any(m => m.Images?.Count > 0))
        {
            if (_warnedVisionModel != outgoing.Model)
            {
                _warnedVisionModel = outgoing.Model;
                ui.ShowInfo($"Earlier images were replaced by text notes because vision is off for {outgoing.Model} (no prompt cache for this request).");
            }
            outgoing = outgoing with { Messages = outgoing.Messages!.Select(m => ContextHandler.WithoutImages(m)).ToList() };
        }
        else if (appState.ActiveModelConfig?.Vision != false)
        {
            _warnedVisionModel = null;
        }
        if (UseParallelToolCalls(outgoing))
        {
            outgoing = outgoing with { ParallelToolCalls = true };
        }
        long start = Stopwatch.GetTimestamp();
        ChatResult result;
        var stream = UseStream() ? new ReplyStream(ui, settings.UserSettings.ShowReasoning) : null;
        LastStream = stream;
        try
        {
            result = await RateLimit.SendAsync(models.Inference, models.Http!, outgoing, thinking, ui, "Thinking", ct, stream);
            if (outgoing.ParallelToolCalls == true && result.Response == null && result.Status == 400 && !result.ContextExceeded)
            {
                stream = UseStream() ? new ReplyStream(ui, settings.UserSettings.ShowReasoning) : null;
                LastStream = stream;
                ChatResult retry = await RateLimit.SendAsync(models.Inference, models.Http!, outgoing with { ParallelToolCalls = null }, thinking, ui, "Thinking", ct, stream);
                if (retry.Response != null)
                {
                    _parallelRejected.Add(outgoing.Model ?? "");
                    ui.ShowInfo($"The server rejected parallel_tool_calls for {outgoing.Model}. It is off for this model until solv restarts.");
                    result = retry;
                }
            }
        }
        catch (OperationCanceledException)
        {
            stream?.Stop();
            throw;
        }
        finally
        {
            meter.AddStep(Stopwatch.GetElapsedTime(start));
        }
        if (stream?.Received == true)
        {
            ui.ShowBusy("Thinking");
        }
        if (result.Notice != null)
        {
            ui.ShowWarning(result.Notice);
        }
        if (result.Response != null)
        {
            usage.Add(chat.Model, result.Response.Usage);
            return result.Response;
        }
        stream?.Stop();

        if (result.ContextExceeded && !retried && await compaction.ServerFullAsync(ct))
        {
            return await SendAsync(ct, true);
        }

        string thinkingHint = result.Status != null && !RateLimit.IsTemporary(result.Status) && thinking != null ? "\nThis model has thinking settings. If the error is about them, use /thinking reset." : "";
        bool rejected = result.Status is >= 400 and < 500 && !result.ContextExceeded && !RateLimit.IsTemporary(result.Status);
        if (turn.HasWorkAfterStart && !rejected)
        {
            turn.Keep = true;
            turn.Carry(FailedNote);
            thinkingHint += result.ContextExceeded ? "\nThe work of this turn is kept. Use /compact or /reset." : "\nThe work of this turn is kept.";
        }
        else if (turn.HasWorkAfterStart)
        {
            turn.Carry(RejectedNote);
        }
        if (result.Exception != null)
        {
            report.Error($"{result.Error}{thinkingHint}", result.Exception);
        }
        else
        {
            report.Error($"{result.Error}{thinkingHint}");
        }
        return null;
    }

    private const string FailedNote = "[harness] Your previous turn stopped because a request to the model failed. Its steps so far are above; files it changed stay changed.";
    private const string RejectedNote = "[harness] The server rejected a request in your previous turn, so its steps were removed. Files it changed stay changed: check them before you change them again.";

    public ReplyStream? LastStream { get; private set; }

    public double? LastFirstTokenMs => LastStream?.FirstTokenMs;

    public bool ReasoningShown => LastStream?.ReasoningShown == true;

    private bool UseStream()
    {
        return settings.AppState.ActiveModelConfig?.Stream ?? settings.UserSettings.Stream;
    }

    public bool UseParallelToolCalls(ChatRequest request)
    {
        return request.Tools is { Count: > 0 }
            && request.ToolChoice != "none"
            && (settings.AppState.ActiveModelConfig?.ParallelToolCalls ?? settings.UserSettings.BatchToolCalls)
            && !_parallelRejected.Contains(request.Model ?? "");
    }
}
