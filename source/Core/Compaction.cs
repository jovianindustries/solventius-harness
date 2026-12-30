using SolventiusHarness.UI;

namespace SolventiusHarness.Core;

public sealed class Compaction(ChatRequest chat, TurnHistory turn, Func<ContextHandler?> context, IUserInterface ui, Reporter report, Action showEstimate)
{
    private Timings? _timings;
    private bool _usageSeen;
    private bool _summarizedLastStep;
    private bool _paused;

    public Action<CompactOutcome>? OnCompacted { get; init; }

    public Timings? Timings
    {
        get => _timings;
        set
        {
            _timings = value;
            _usageSeen = value != null;
        }
    }

    public void Reset()
    {
        _timings = null;
        _usageSeen = false;
    }
    public int Used => Timings != null ? (Timings.PromptN ?? 0) + (Timings.CacheN ?? 0) + (Timings.PredictedN ?? 0) : 0;

    public static Timings? FromUsage(Usage? usage)
    {
        if (usage?.PromptTokens is not { } input)
        {
            return null;
        }

        int cached = usage.PromptTokensDetails?.CachedTokens ?? 0;
        return new Timings { PromptN = input - cached, CacheN = cached, PredictedN = usage.CompletionTokens ?? 0 };
    }

    public void NewTurn()
    {
        _summarizedLastStep = false;
        _paused = false;
    }

    public async Task AutoAsync(CancellationToken ct)
    {
        if (_paused)
        {
            return;
        }
        int countBefore = chat.Messages!.Count;
        ContextHandler handler = context()!;
        CompactOutcome? outcome = await handler.VerifyAutoCompact(Used > 0 || _usageSeen ? Used : handler.EstimateUsedBeforeNew(), ct);
        if (outcome?.Error != null)
        {
            report.Outcome(outcome);
        }
        Apply(outcome, countBefore);
        bool summarized = outcome?.Summarized == true;
        if (summarized && _summarizedLastStep)
        {
            _paused = true;
            ui.ShowWarning(Warning.CompactionRepeats(handler.Trigger()).Message);
        }
        _summarizedLastStep = summarized;
    }

    public async Task NowAsync(string? focus, CancellationToken ct)
    {
        if (context() is not { } handler)
        {
            ui.ShowInfo("No model is set. Nothing to compact.");
            return;
        }
        try
        {
            int countBefore = chat.Messages!.Count;
            CompactOutcome outcome = await handler.CompactAsync(Used, focus, CompactReason.Command, ct);
            if (outcome.Error != null)
            {
                report.Outcome(outcome);
            }
            else if (!outcome.Changed && !outcome.Skipped)
            {
                ui.ShowInfo("Nothing to compact yet.");
            }
            Apply(outcome, countBefore);
        }
        catch (OperationCanceledException)
        {
            report.Info("Action canceled...");
        }
    }

    public async Task<bool> ServerFullAsync(CancellationToken ct)
    {
        if (context() is not { } handler)
        {
            return false;
        }
        ui.ShowInfo("The server says the context is full - compacting...");
        int countBefore = chat.Messages!.Count;
        CompactOutcome outcome = await handler.CompactAsync(Used, null, CompactReason.ServerFull, ct);
        if (outcome.Error != null)
        {
            report.Outcome(outcome);
            Apply(outcome, countBefore);
            return false;
        }
        if (!outcome.Changed)
        {
            return false;
        }
        Apply(outcome, countBefore);
        return true;
    }

    private void Apply(CompactOutcome? outcome, int countBefore)
    {
        if (!turn.Compacted(outcome, countBefore))
        {
            return;
        }
        _timings = null;
        OnCompacted?.Invoke(outcome!);
        showEstimate();
    }
}
