using System.Diagnostics;

namespace SolventiusHarness.UI
{
    public sealed class Spinner
    {
        public static readonly string[] Frames = ["⠋", "⠙", "⠹", "⠸", "⠼", "⠴", "⠦", "⠧", "⠇", "⠏"];

        private CancellationTokenSource? _stop;
        private Task? _task;
        private bool _drawn;

        public void Start(string label)
        {
            Stop();
            _stop = new CancellationTokenSource();
            var token = _stop.Token;
            _task = Task.Run(() => Animate(label, token));
        }

        public void Stop()
        {
            if (_stop == null)
            {
                return;
            }

            _stop.Cancel();
            try
            {
                _task?.Wait();
            }
            catch (AggregateException)
            {
            }

            if (_drawn)
            {
                Console.Write("\r\e[2K");
                _drawn = false;
            }
            _stop.Dispose();
            _stop = null;
            _task = null;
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
                    var time = seconds > 0 ? $" {seconds} s" : "";
                    Console.Write($"\r\e[2K{color}{Frames[frame % Frames.Length]} {label}…\e[0m{grey}{time} · Ctrl+C to stop\e[0m");
                    _drawn = true;
                    await Task.Delay(100, token);
                }
            }
            catch (OperationCanceledException)
            {
            }
        }
    }
}
