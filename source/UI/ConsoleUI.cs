using System.Text;

using SolventiusHarness.Core;
using SolventiusHarness.Tools;

namespace SolventiusHarness.UI
{
    public class ConsoleUi : IUserInterface
    {
        private CancellationTokenSource _turn = new();
        private readonly TurnStats _stats = new();

        public ConsoleUi()
        {
            Console.OutputEncoding = Encoding.UTF8;
            Console.CancelKeyPress += (_, e) =>
            {
                e.Cancel = true;
                _turn.Cancel();
            };
        }

        public CancellationToken GetTurnToken()
        {
            _turn = new CancellationTokenSource();
            return _turn.Token;
        }

        public async Task<string?> ReadInputAsync(SessionMode mode, CancellationToken ct, string? target = null)
        {
            EndTurn();
            var line = await Task.Run(() => ReadUserMessage(mode, target), ct);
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
            Console.WriteLine($"btw › {question}");
            Console.WriteLine(answer);
            Console.WriteLine();
        }

        public void ShowWelcome(string? model, string? endpoint, string? workspace, SessionMode mode, string? context = null)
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

        public void ShowError(string message)
        {
            Console.ForegroundColor = ConsoleColor.Red;
            Console.WriteLine($"Error: {message}");
            Console.WriteLine();
            ResetUi();
        }

        public Task<ConfirmAnswer> ConfirmAsync(string description, Risk risk, CancellationToken ct)
        {
            var kind = risk switch
            {
                Risk.Destructive => "destructive",
                Risk.Write => "write",
                _ => "read-only"
            };
            Console.ForegroundColor = risk switch
            {
                Risk.Destructive => ConsoleColor.Red,
                Risk.Write => ConsoleColor.Yellow,
                _ => ConsoleColor.Gray
            };
            Console.WriteLine($"confirm · {kind}: {description}");
            Console.Write($"{ConfirmAnswers.Prompt} ");
            ResetUi();
            var response = Console.ReadLine();
            Console.WriteLine();
            return Task.FromResult(ConfirmAnswers.Parse(response));
        }

        public Task<string?> AskAsync(string question, CancellationToken ct)
        {
            Console.WriteLine(question);
            Console.Write("> ");
            ResetUi();
            var response = Console.ReadLine();
            Console.WriteLine();
            return Task.FromResult(response);
        }

        public Task<string?> AskSecretAsync(string question, CancellationToken ct)
        {
            Console.WriteLine(question);
            Console.Write("> ");
            ResetUi();
            var response = ConsoleSecret.Read();
            Console.WriteLine();
            return Task.FromResult(response);
        }

        public void ShowBusy(string label)
        {
        }

        public void ClearScreen()
        {
            if (!Console.IsOutputRedirected)
            {
                Console.Clear();
            }
        }

        public void ShowInfo(string message)
        {
            Console.ForegroundColor = ConsoleColor.White;
            Console.WriteLine($"Info: {message}");
            Console.WriteLine();
            ResetUi();
        }

        public void ShowWarning(string message)
        {
            Console.ForegroundColor = ConsoleColor.Yellow;
            Console.WriteLine($"Warning: {message}");
            Console.WriteLine();
            ResetUi();
        }

        public void ShowReasoning(string text, bool expanded)
        {
            Console.ForegroundColor = ConsoleColor.DarkGray;
            Console.WriteLine(expanded ? $"{text} [{text.Length} chars]" : $"(thought, {text.Length} chars)");
            Console.WriteLine();
            ResetUi();
        }

        public void ShowUserMessage(string text)
        {
            Console.WriteLine($">> {text}");
            Console.WriteLine();
        }

        public void ShowReply(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return;
            }
            Console.ForegroundColor = ConsoleColor.DarkYellow;
            Console.WriteLine($"{text}");
            Console.WriteLine();
            ResetUi();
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
            Console.ForegroundColor = ConsoleColor.Magenta;
            Console.WriteLine($"→ {name}({arguments})");
            ResetUi();
        }

        private void EndTurn()
        {
            var parts = _stats.End((text, _) => text);
            if (parts == null)
            {
                return;
            }

            Console.ForegroundColor = ConsoleColor.DarkGray;
            Console.WriteLine(string.Join(" · ", parts));
            Console.WriteLine();
            ResetUi();
        }

        public void ShowToolResult(string name, string result, ResultView view)
        {
            Console.ForegroundColor = ConsoleColor.DarkMagenta;
            Console.WriteLine(view != ResultView.Summary ? $"Tool \"{name}\" returned: {result}" : $"  └ {ToolViews.ResultSummary(name, result).Text}");
            Console.WriteLine();
            ResetUi();
        }

        private void ResetUi()
        {
            Console.ResetColor();
        }

        private string? ReadUserMessage(SessionMode mode, string? target)
        {
            Console.Write(target is null ? $"{mode} >> " : $"{mode} · {target} >> ");
            var line = Console.ReadLine();
            if (line is null)
            {
                Console.ResetColor();
                return null;
            }
            if (!string.IsNullOrWhiteSpace(line))
            {
                Console.WriteLine();
            }
            return line;
        }
    }
}
