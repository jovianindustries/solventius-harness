using System.Text;

using SolventiusHarness.Core;
using SolventiusHarness.Tools;

namespace SolventiusHarness.UI
{
    public class ConsoleUi : IUserInterface, IDisposable
    {
        private readonly Lock _outputLock = new();
        private CancellationTokenSource _turn = new();
        private readonly TurnStats _stats = new();
        private readonly ConsoleCancelEventHandler? _cancelHandler;
        private bool _disposed;

        public ConsoleUi(bool handleCancelKey = true)
        {
            try
            {
                Console.OutputEncoding = Encoding.UTF8;
            }
            catch (IOException)
            {
            }
            if (handleCancelKey)
            {
                _cancelHandler = (_, e) =>
                {
                    e.Cancel = true;
                    CancelTurn();
                };
                Console.CancelKeyPress += _cancelHandler;
            }
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            if (_cancelHandler is not null)
            {
                Console.CancelKeyPress -= _cancelHandler;
            }
            Volatile.Read(ref _turn).Dispose();
        }

        private void CancelTurn()
        {
            try
            {
                Volatile.Read(ref _turn).Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        }

        public CancellationToken GetTurnToken()
        {
            var next = new CancellationTokenSource();
            var old = Interlocked.Exchange(ref _turn, next);
            old.Dispose();
            return next.Token;
        }

        public void StartTurn()
        {
            _stats.Begin();
        }

        public async Task<string?> ReadInputAsync(SessionMode mode, CancellationToken ct, string? target = null)
        {
            EndTurn();
            ct.ThrowIfCancellationRequested();
            var line = await Task.Run(() => ReadUserMessage(mode, target), ct).WaitAsync(ct);
            if (!string.IsNullOrWhiteSpace(line) && line[0] != '/')
            {
                _stats.Begin();
            }
            return line;
        }

        public IReadOnlyList<string> TakeSteering(Func<string, bool> accept)
        {
            return [];
        }

        public void ShowBtw(string question, string answer)
        {
            lock (_outputLock)
            {
                Console.WriteLine($"btw › {question}");
                Console.WriteLine(answer);
                Console.WriteLine();
            }
        }

        public void ShowWelcome(string? model, string? endpoint, string? workspace, SessionMode mode, string? context = null)
        {
            lock (_outputLock)
            {
                foreach (var line in AppLogo.Lines)
                {
                    Console.WriteLine(line);
                }
                Console.WriteLine($"Solventius Harness {AppVersion.Text}");
                Console.WriteLine($"model: {(string.IsNullOrEmpty(model) ? "none, pick one with /model" : model)}");
                if (!string.IsNullOrEmpty(context))
                {
                    Console.WriteLine($"context: {context}");
                }
                Console.WriteLine($"endpoint: {endpoint}");
                Console.WriteLine($"workspace: {workspace}");
                Console.WriteLine($"mode: {mode}");
                Console.WriteLine("/help for commands");
                Console.WriteLine();
            }
        }

        public void ShowError(string message)
        {
            lock (_outputLock)
            {
                Console.ForegroundColor = ConsoleColor.Red;
                Console.WriteLine($"Error: {message}");
                Console.WriteLine();
                ResetUi();
            }
        }

        public async Task<ConfirmAnswer> ConfirmAsync(string description, Risk risk, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var kind = risk switch
            {
                Risk.Destructive => "destructive",
                Risk.Write => "write",
                _ => "read-only"
            };
            lock (_outputLock)
            {
                Console.ForegroundColor = risk switch
                {
                    Risk.Destructive => ConsoleColor.Red,
                    Risk.Write => ConsoleColor.Yellow,
                    _ => ConsoleColor.Gray
                };
                Console.WriteLine($"confirm · {kind}: {description}");
                Console.Write($"{ConfirmAnswers.Prompt} ");
                ResetUi();
            }
            var response = await Task.Run(Console.ReadLine, ct).WaitAsync(ct);
            lock (_outputLock)
            {
                Console.WriteLine();
            }
            return ConfirmAnswers.Parse(response);
        }

        public async Task<string?> AskAsync(string question, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            lock (_outputLock)
            {
                Console.WriteLine(question);
                Console.Write("> ");
                ResetUi();
            }
            var response = await Task.Run(Console.ReadLine, ct).WaitAsync(ct);
            lock (_outputLock)
            {
                Console.WriteLine();
            }
            return response;
        }

        public async Task<string?> AskSecretAsync(string question, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            lock (_outputLock)
            {
                Console.WriteLine(question);
                Console.Write("> ");
                ResetUi();
            }
            var response = await Task.Run(() => ConsoleSecret.Read(ct), ct).WaitAsync(ct);
            lock (_outputLock)
            {
                Console.WriteLine();
            }
            return response;
        }

        public void ShowBusy(string label)
        {
        }

        public void ClearScreen()
        {
            if (!Console.IsOutputRedirected)
            {
                lock (_outputLock)
                {
                    Console.Clear();
                }
            }
        }

        public void ShowInfo(string message)
        {
            lock (_outputLock)
            {
                Console.ForegroundColor = ConsoleColor.White;
                Console.WriteLine($"Info: {message}");
                Console.WriteLine();
                ResetUi();
            }
        }

        public void ShowWarning(string message)
        {
            lock (_outputLock)
            {
                Console.ForegroundColor = ConsoleColor.Yellow;
                Console.WriteLine($"Warning: {message}");
                Console.WriteLine();
                ResetUi();
            }
        }

        public void ShowReasoning(string text, bool expanded)
        {
            lock (_outputLock)
            {
                Console.ForegroundColor = ConsoleColor.DarkGray;
                Console.WriteLine(expanded ? $"{text} [{text.Length} chars]" : $"(thought, {text.Length} chars)");
                Console.WriteLine();
                ResetUi();
            }
        }

        public void ShowUserMessage(string text)
        {
            lock (_outputLock)
            {
                Console.WriteLine($">> {text}");
                Console.WriteLine();
            }
        }

        public void ShowReply(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return;
            }
            lock (_outputLock)
            {
                Console.ForegroundColor = ConsoleColor.DarkYellow;
                Console.WriteLine($"{text}");
                Console.WriteLine();
                ResetUi();
            }
        }

        public void ShowStats(Timings? timings, int contextSize)
        {
            _stats.Add(timings, contextSize);
        }

        public void ShowTurnMetrics(TurnMetrics metrics)
        {
            _stats.SetMetrics(metrics);
        }

        public void ShowContext(int used, int contextSize)
        {
            _stats.SetContext(used, contextSize);
        }

        public void ShowToolCall(string name, string arguments)
        {
            _stats.AddTool();
            lock (_outputLock)
            {
                Console.ForegroundColor = ConsoleColor.Magenta;
                Console.WriteLine($"→ {name}({arguments})");
                ResetUi();
            }
        }

        private void EndTurn()
        {
            var parts = _stats.End((text, _) => text);
            if (parts == null)
            {
                return;
            }

            lock (_outputLock)
            {
                Console.ForegroundColor = ConsoleColor.DarkGray;
                Console.WriteLine(string.Join(" · ", parts));
                Console.WriteLine();
                ResetUi();
            }
        }

        public void ShowToolResult(string name, string result, ResultView view)
        {
            lock (_outputLock)
            {
                Console.ForegroundColor = ConsoleColor.DarkMagenta;
                Console.WriteLine(view != ResultView.Summary ? $"Tool \"{name}\" returned: {result}" : $"  └ {ToolViews.ResultSummary(name, result).Text}");
                Console.WriteLine();
                ResetUi();
            }
        }

        private void ResetUi()
        {
            Console.ResetColor();
        }

        private string? ReadUserMessage(SessionMode mode, string? target)
        {
            lock (_outputLock)
            {
                Console.Write(target is null ? $"{mode} >> " : $"{mode} · {target} >> ");
            }
            var line = Console.ReadLine();
            lock (_outputLock)
            {
                if (line is null)
                {
                    Console.ResetColor();
                    return null;
                }
                if (!string.IsNullOrWhiteSpace(line))
                {
                    Console.WriteLine();
                }
            }
            return line;
        }
    }
}
