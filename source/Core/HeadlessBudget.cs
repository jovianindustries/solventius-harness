using System.Diagnostics;

namespace SolventiusHarness.Core;

public enum BudgetStop
{
    None,
    Timeout,
    WallTimeout,
    Stopped
}

public sealed class HeadlessBudget : IDisposable
{
    private readonly object _lock = new();
    private readonly TimeSpan _limit;
    private readonly Stopwatch _active = new();
    private readonly Stopwatch _wall = Stopwatch.StartNew();
    private readonly CancellationTokenSource _activeTimer = new();
    private readonly CancellationTokenSource _wallTimer = new();
    private readonly CancellationTokenSource _stopped = new();
    private readonly CancellationTokenSource _any;
    private bool _disposed;

    public HeadlessBudget(TimeSpan limit, TimeSpan? wallLimit = null)
    {
        _limit = limit;
        if (wallLimit is { } wall)
        {
            _wallTimer.CancelAfter(wall);
        }
        _any = CancellationTokenSource.CreateLinkedTokenSource(_activeTimer.Token, _wallTimer.Token, _stopped.Token);
    }

    public CancellationToken Token => _any.Token;

    public bool IsOver => _any.IsCancellationRequested;

    public TimeSpan ActiveTime => _active.Elapsed;

    public TimeSpan WallTime => _wall.Elapsed;

    public BudgetStop Reason => _stopped.IsCancellationRequested ? BudgetStop.Stopped
        : _wallTimer.IsCancellationRequested ? BudgetStop.WallTimeout
        : _activeTimer.IsCancellationRequested ? BudgetStop.Timeout
        : BudgetStop.None;

    public void Resume()
    {
        lock (_lock)
        {
            if (_active.IsRunning || _activeTimer.IsCancellationRequested)
            {
                return;
            }
            _active.Start();
            TimeSpan left = _limit - _active.Elapsed;
            if (left <= TimeSpan.Zero)
            {
                _activeTimer.Cancel();
                return;
            }
            _activeTimer.CancelAfter(left);
        }
    }

    public void Pause()
    {
        lock (_lock)
        {
            if (!_active.IsRunning)
            {
                return;
            }
            _active.Stop();
            if (!_activeTimer.IsCancellationRequested)
            {
                _activeTimer.CancelAfter(System.Threading.Timeout.InfiniteTimeSpan);
            }
        }
    }

    public void Stop()
    {
        lock (_lock)
        {
            if (!_disposed)
            {
                _stopped.Cancel();
            }
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
        }
        _any.Dispose();
        _activeTimer.Dispose();
        _wallTimer.Dispose();
        _stopped.Dispose();
    }
}
