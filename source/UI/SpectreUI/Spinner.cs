using System.Diagnostics;

using SolventiusHarness.Core;

namespace SolventiusHarness.UI
{
    public sealed class Spinner : IDisposable
    {
        public static readonly string[] Frames = ["⠋", "⠙", "⠹", "⠸", "⠼", "⠴", "⠦", "⠧", "⠇", "⠏"];

        private readonly Lock _lock = new();
        private CancellationTokenSource? _stop;
        private Task? _task;
        private bool _drawn;
        private bool _disposed;

        public void Start(string label)
        {
            string safeLabel = TerminalText.Visible(label).Replace('\r', ' ').Replace('\n', ' ').Trim();
            CancellationTokenSource? oldStop;
            Task? oldTask;
            CancellationToken token;
            lock (_lock)
            {
                if (_disposed)
                {
                    return;
                }
                oldStop = _stop;
                oldTask = _task;
                _stop = null;
                _task = null;
            }

            StopCore(oldStop, oldTask);

            lock (_lock)
            {
                if (_disposed)
                {
                    return;
                }
                _stop = new CancellationTokenSource();
                token = _stop.Token;
                _task = Task.Run(() => Animate(safeLabel, token));
            }
        }

        public void Stop()
        {
            CancellationTokenSource? oldStop;
            Task? oldTask;
            lock (_lock)
            {
                oldStop = _stop;
                oldTask = _task;
                _stop = null;
                _task = null;
            }

            StopCore(oldStop, oldTask);
        }

        public void Dispose()
        {
            CancellationTokenSource? oldStop;
            Task? oldTask;
            lock (_lock)
            {
                if (_disposed)
                {
                    return;
                }
                _disposed = true;
                oldStop = _stop;
                oldTask = _task;
                _stop = null;
                _task = null;
            }

            StopCore(oldStop, oldTask);
        }

        private void StopCore(CancellationTokenSource? stop, Task? task)
        {
            if (stop is null)
            {
                return;
            }

            try
            {
                stop.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
            try
            {
                task?.Wait();
            }
            catch (AggregateException)
            {
            }

            lock (_lock)
            {
                if (_drawn)
                {
                    Console.Write("\r\e[2K");
                    _drawn = false;
                }
            }
            stop.Dispose();
        }

        private async Task Animate(string label, CancellationToken token)
        {
            var clock = Stopwatch.StartNew();
            var color = AnsiColor.Fg(UiTheme.Spinner);
            var grey = AnsiColor.Fg(UiTheme.StatsLine);
            try
            {
                await Task.Delay(UiTheme.SpinnerDelayMs, token);
                for (var frame = 0; !token.IsCancellationRequested; frame++)
                {
                    var seconds = (int)clock.Elapsed.TotalSeconds;
                    var suffix = $"{(seconds > 0 ? $" {seconds} s" : "")} · Ctrl+C to stop";
                    var shownLabel = FitLabel(label, suffix.Length + 3);
                    lock (_lock)
                    {
                        if (token.IsCancellationRequested)
                        {
                            break;
                        }
                        Console.Write($"\r\e[2K{color}{Frames[frame % Frames.Length]} {shownLabel}…\e[0m{grey}{suffix}\e[0m");
                        _drawn = true;
                    }
                    await Task.Delay(100, token);
                }
            }
            catch (OperationCanceledException)
            {
            }
        }

        private static string FitLabel(string label, int reserved)
        {
            int width = 80;
            try
            {
                if (Console.WindowWidth > 0)
                {
                    width = Console.WindowWidth;
                }
            }
            catch (IOException)
            {
            }
            int max = Math.Max(width - 1 - reserved, 8);
            if (label.Length <= max)
            {
                return label;
            }
            int cut = max - 1;
            if (cut > 0 && char.IsHighSurrogate(label[cut - 1]))
            {
                cut--;
            }
            return cut > 0 ? label[..cut] + "…" : "…";
        }
    }
}
