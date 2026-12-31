namespace SolventiusHarness.Core;

public sealed class Scheduler
{
    public static readonly TimeSpan MinDelay = TimeSpan.FromSeconds(60);
    public static readonly TimeSpan MaxDelay = TimeSpan.FromHours(1);
    public const int MaxCronJobs = 20;
    public static readonly TimeSpan MaxInterval = TimeSpan.FromDays(365);

    public sealed record Wakeup(DateTime Due, string Prompt, string Reason, bool FromTool = false, bool IsLoop = false);

    public sealed record LoopJob(TimeSpan? Interval, string Prompt, DateTime? Next);

    public sealed record CronJob(string Id, CronExpression Expression, string Prompt, bool Recurring, DateTime Next, bool FromTool = false);

    public sealed record Due(string Prompt, string Reason, bool FromTool = false, bool IsLoop = false);

    private readonly Lock _lock = new();
    private readonly List<CronJob> _cron = [];
    private Wakeup? _wakeup;
    private LoopJob? _loop;
    private int _nextId = 1;
    private TaskCompletionSource _changed = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Func<DateTime> Clock { get; set; } = () => DateTime.Now;

    public LoopJob? Loop
    {
        get
        {
            lock (_lock)
            {
                return _loop;
            }
        }
    }

    public Wakeup? PendingWakeup
    {
        get
        {
            lock (_lock)
            {
                return _wakeup;
            }
        }
    }

    public IReadOnlyList<CronJob> CronJobs
    {
        get
        {
            lock (_lock)
            {
                return [.. _cron];
            }
        }
    }

    public bool HasWork
    {
        get
        {
            lock (_lock)
            {
                return _wakeup != null || _loop?.Next != null || _cron.Count > 0;
            }
        }
    }

    public static TimeSpan Clamp(int seconds)
    {
        var delay = TimeSpan.FromSeconds(seconds);
        return delay < MinDelay ? MinDelay : delay > MaxDelay ? MaxDelay : delay;
    }

    public bool IsLoopPrompt(string prompt)
    {
        lock (_lock)
        {
            return _loop is { Interval: null } loop && loop.Prompt == prompt;
        }
    }

    public DateTime SetWakeup(TimeSpan delay, string prompt, string reason, bool fromTool = false, bool isLoop = false)
    {
        lock (_lock)
        {
            var due = Clock() + delay;
            _wakeup = new Wakeup(due, prompt, reason, fromTool, isLoop);
            Signal();
            return due;
        }
    }

    public void StartLoop(TimeSpan? interval, string prompt)
    {
        lock (_lock)
        {
            _loop = new LoopJob(interval, prompt, interval is { } every ? Clock() + every : null);
            _wakeup = null;
            Signal();
        }
    }

    public bool StopLoop()
    {
        lock (_lock)
        {
            bool had = _loop != null || _wakeup != null;
            _loop = null;
            _wakeup = null;
            Signal();
            return had;
        }
    }

    public CronJob AddCron(CronExpression expression, string prompt, bool recurring, bool fromTool = false)
    {
        lock (_lock)
        {
            var next = expression.NextAfter(Clock()) ?? DateTime.MaxValue;
            var job = new CronJob($"c{_nextId++}", expression, prompt, recurring, next, fromTool);
            _cron.Add(job);
            Signal();
            return job;
        }
    }

    public bool RemoveCron(string id)
    {
        lock (_lock)
        {
            bool removed = _cron.RemoveAll(j => j.Id.Equals(id, StringComparison.OrdinalIgnoreCase)) > 0;
            Signal();
            return removed;
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            _cron.Clear();
            _loop = null;
            _wakeup = null;
            Signal();
        }
    }

    public DateTime? NextDue()
    {
        lock (_lock)
        {
            DateTime? next = _wakeup?.Due;
            if (_loop?.Next is { } loopNext && (next == null || loopNext < next))
            {
                next = loopNext;
            }
            foreach (var job in _cron)
            {
                if (next == null || job.Next < next)
                {
                    next = job.Next;
                }
            }
            return next;
        }
    }

    public Due? TakeDue()
    {
        lock (_lock)
        {
            var now = Clock();
            if (_wakeup is { } wakeup && wakeup.Due <= now)
            {
                _wakeup = null;
                return new Due(wakeup.Prompt, wakeup.Reason, wakeup.FromTool, wakeup.IsLoop);
            }
            if (_loop is { Interval: { } every, Next: { } next } loop && next <= now)
            {
                _loop = loop with { Next = now + every };
                return new Due(loop.Prompt, $"/loop every {Format(every)}");
            }
            if (_cron.FirstOrDefault(j => j.Next <= now) is { } job)
            {
                _cron.Remove(job);
                if (job.Recurring && job.Expression.NextAfter(now) is { } after)
                {
                    _cron.Add(job with { Next = after });
                }
                return new Due(job.Prompt, $"cron {job.Id} ({job.Expression.Text})", job.FromTool);
            }
            return null;
        }
    }

    public async Task WaitForDueAsync(CancellationToken ct)
    {
        while (true)
        {
            Task changed;
            DateTime? next;
            lock (_lock)
            {
                changed = _changed.Task;
                next = NextDue();
            }
            DateTime now = Clock();
            if (next is { } due && due <= now)
            {
                return;
            }
            var wait = next is { } at ? at - now : Timeout.InfiniteTimeSpan;
            if (wait > MaxDelay)
            {
                wait = MaxDelay;
            }
            using var delay = CancellationTokenSource.CreateLinkedTokenSource(ct);
            await Task.WhenAny(changed, Task.Delay(wait, delay.Token)).WaitAsync(ct);
            delay.Cancel();
        }
    }

    public static string NoWakeNote(UI.IUserInterface? ui)
    {
        return ui is { CanWake: false } ? " This interface cannot wake on its own: the job runs when the user sends the next message after it is due." : "";
    }

    public static string Format(TimeSpan span)
    {
        return span.TotalHours >= 1 && span.Minutes == 0 && span.Seconds == 0 ? $"{(int)span.TotalHours}h"
            : span.TotalMinutes >= 1 && span.Seconds == 0 ? $"{(int)span.TotalMinutes}m"
            : $"{(int)span.TotalSeconds}s";
    }

    public static TimeSpan? ParseInterval(string text)
    {
        if (text.Length < 2 || !int.TryParse(text[..^1], out int value) || value <= 0)
        {
            return null;
        }
        long? unitSeconds = char.ToLowerInvariant(text[^1]) switch
        {
            's' => 1,
            'm' => 60,
            'h' => 3600,
            'd' => 86400,
            _ => null
        };
        if (unitSeconds is not { } unit)
        {
            return null;
        }
        return TimeSpan.FromSeconds(Math.Min(value * unit, MaxInterval.TotalSeconds));
    }

    private void Signal()
    {
        var old = _changed;
        _changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        old.TrySetResult();
    }
}
