using System.Text;

using SolventiusHarness.Core;
using SolventiusHarness.Tools;
using SolventiusHarness.UI.LineEditor;

using Spectre.Console;

namespace SolventiusHarness.UI
{
    public class SpectreUi : IUserInterface
    {
        private readonly Lock _consoleLock = new();
        private CancellationTokenSource _turn = new();
        private readonly IAnsiConsole _console;
        private readonly bool _interactive;
        private readonly Spinner? _spinner;

        private string _busyLabel = "Thinking";
        private bool _lastWasTool;
        private bool _inputClosedOnce;

        private readonly TurnStats _stats = new();
        private const string AskToolName = "ask_user_question";
        private static readonly HashSet<string> MainWindowTools = ["create_file", "edit_file", "delete_file_or_folder"];
        private readonly List<ToolRun> _run = [];
        private List<ToolRun> _lastRun = [];
        private bool _runExpanded;
        private string? _reasoningLine;
        private List<string> _reasoningRows = [];
        private bool _reasoningStreaming;
        private string _reasoningText = "";
        private int _reasoningPrinted;
        private List<string> _replyLines = [];
        private bool _replyStreaming;
        private string _replyText = "";
        private int _replyPrinted;

        private sealed class ToolRun(string name, string arguments)
        {
            public string Name { get; } = name;
            public string Arguments { get; } = arguments;
            public string? Result { get; set; }
            public string? Summary { get; set; }
            public string? Color { get; set; }
            public bool Full { get; set; }

            public ToolRun Snapshot()
            {
                return new ToolRun(Name, Arguments)
                {
                    Result = Result,
                    Summary = Summary,
                    Color = Color,
                    Full = Full
                };
            }
        }
        private readonly GitBranch _gitBranch = new();
        private readonly List<(Action Write, bool Tool)> _transcript = [];
        private LineEditor.LineEditor? _editor;
        private LineEditorOptions? _editorOptions;

        public SpectreUi(IAnsiConsole? console = null)
        {
            _interactive = console == null && !Console.IsOutputRedirected;
            if (_interactive)
            {
                try
                {
                    Console.OutputEncoding = Encoding.UTF8;
                }
                catch (IOException)
                {
                }
                var inHerdr = Environment.GetEnvironmentVariable("HERDR_ENV") == "1";
                var dumb = Environment.GetEnvironmentVariable("TERM") == "dumb";
                if (!inHerdr && !dumb)
                {
                    if (UiTheme.ConsoleBackground.Length > 0)
                    {
                        Console.Write($"\e]11;{UiTheme.ConsoleBackground}\a");
                        AppDomain.CurrentDomain.ProcessExit += (_, _) => Console.Write("\e]111\a");
                    }
                    if (UiTheme.ConsoleForeground.Length > 0)
                    {
                        Console.Write($"\e]10;{UiTheme.ConsoleForeground}\a");
                        AppDomain.CurrentDomain.ProcessExit += (_, _) => Console.Write("\e[0m\e]110\a");
                    }
                }
                _spinner = new Spinner();
                AppDomain.CurrentDomain.ProcessExit += (_, _) => _spinner.Dispose();
            }

            _console = console ?? AnsiConsole.Console;

            Console.CancelKeyPress += (_, e) =>
            {
                e.Cancel = true;
                CancelTurn();
            };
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

        private static string SafeMarkup(string text)
        {
            return Markup.Escape(TerminalText.Visible(text));
        }

        public bool EnableLineEditor(LineEditorOptions options, ITerminal? terminal = null)
        {
            if (terminal is null && (!_interactive || Console.IsInputRedirected || Environment.GetEnvironmentVariable("TERM") == "dumb"))
            {
                return false;
            }

            _editorOptions = options;
            var completer = new CommandCompleter(options.Commands, options.Workspace);
            _editor = new LineEditor.LineEditor(terminal ?? new ConsoleTerminal(), new InputHistory(options.HistoryFile), FooterStatus, completer)
            {
                Interrupt = CancelTurn,
                CycleMode = () =>
                {
                    if (options.Mode() == Core.SessionMode.Restricted)
                    {
                        _editor?.ShowHint("Restricted mode stays until you leave it with /session-mode");
                        return;
                    }
                    options.CycleMode?.Invoke();
                },
                PinClosed = PrintBtw,
                Resized = Replay,
                ExpandLast = ExpandLastRun,
                StopAgent = number => StopAgent?.Invoke(number),
                OpenAgentLog = number => OpenAgentLog?.Invoke(number),
                IsBlockedPath = path => options.Workspace?.Invoke() is { } root && Core.WorkspaceIgnores.BlocksPath(root, path)
            };
            if (terminal is null)
            {
                try
                {
                    Console.TreatControlCAsInput = true;
                }
                catch (IOException)
                {
                }
                AppDomain.CurrentDomain.ProcessExit += (_, _) => _editor.Dispose();
            }
            _editor.Start(readKeys: terminal is null);
            return true;
        }

        public LineEditor.LineEditor? Editor => _editor;

        private FooterStatus FooterStatus()
        {
            var options = _editorOptions!;
            var mode = options.Mode();
            var parts = new List<(string, string)>
            {
                (mode.ToString(), UiTheme.ModeColor(mode)),
                (options.Untrusted() ? "untrusted input" : "", UiTheme.WarningLabel),
                (options.Thinking() ?? "", UiTheme.StatsLine),
                (options.Model() ?? "no model, pick one with /model", options.Model() is null ? UiTheme.WarningLabel : UiTheme.ToolMainArg),
                (options.Backend() ?? "", UiTheme.StatsLine)
            };
            if (_stats.LastContext is { } context)
            {
                var color = context.Percent >= UiTheme.ContextFullPercent ? UiTheme.ErrorLabel
                    : context.Percent >= UiTheme.ContextWarnPercent ? UiTheme.WarningLabel
                    : UiTheme.StatsLine;
                parts.Add((context.Percent is { } percent ? ContextBar(percent, _stats.LastContextTokens) : context.Text, color));
            }
            if (_stats.LastCachePercent is { } cachePercent)
            {
                var cacheColor = cachePercent < UiTheme.CacheLowPercent ? UiTheme.WarningLabel : UiTheme.StatsLine;
                parts.Add(($"cache {cachePercent}%", cacheColor));
            }
            parts.Add(("? for shortcuts", UiTheme.StatsLine));
            var workspace = options.Workspace();
            return new FooterStatus(UiTheme.ModeColor(mode), parts, WorkspaceName(workspace), _gitBranch.For(workspace));
        }

        public static string ContextBar(int percent, (int Used, int Size)? tokens = null)
        {
            int cells = UiTheme.ContextBarCells;
            int filled = (int)Math.Round(cells * Math.Clamp(percent, 0, 100) / 100.0);
            var numbers = tokens is { } t ? $" ({ShortCount(t.Used)} / {ShortCount(t.Size)})" : "";
            return $"{new string(UiTheme.ContextBarFull, filled)}{new string(UiTheme.ContextBarEmpty, cells - filled)}{numbers} {percent}%";
        }

        public static string ShortCount(int count)
        {
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            return count switch
            {
                < 1000 => count.ToString(inv),
                < 10_000 => (count / 1000.0).ToString("0.#", inv) + "k",
                < 1_000_000 => (count / 1000).ToString(inv) + "k",
                _ => (count / 1_000_000.0).ToString("0.#", inv) + "M"
            };
        }

        public static string? WorkspaceName(string? workspace)
        {
            if (string.IsNullOrWhiteSpace(workspace))
            {
                return null;
            }
            var name = Path.GetFileName(workspace.TrimEnd('/', '\\'));
            return name.Length > 0 ? name : workspace;
        }

        private void Write(Action write, bool tool = false)
        {
            if (!tool)
            {
                FlushRun();
            }
            if (_editor is null)
            {
                lock (_consoleLock)
                {
                    BeforeOutput(tool);
                    write();
                }
                return;
            }

            _editor.Print(() =>
            {
                Emit(write, tool);
                _transcript.Add((write, tool));
                if (_transcript.Count > UiTheme.ReplayMaxBlocks)
                {
                    _transcript.RemoveAt(0);
                }
            });
        }

        private void Emit(Action write, bool tool)
        {
            if (!tool && _lastWasTool)
            {
                _console.WriteLine();
            }
            _lastWasTool = tool;
            write();
        }

        public int TranscriptCount => _transcript.Count;

        public void Replay()
        {
            _editor?.Repaint(() =>
            {
                _lastWasTool = false;
                foreach (var (write, tool) in _transcript.ToList())
                {
                    Emit(write, tool);
                }
            });
        }

        public CancellationToken GetTurnToken()
        {
            var next = new CancellationTokenSource();
            Interlocked.Exchange(ref _turn, next).Dispose();
            return next.Token;
        }

        public async Task<string?> ReadInputAsync(SessionMode mode, CancellationToken ct, string? target = null)
        {
            EndTurn();
            var line = _editor is null
                ? await Task.Run(() => ReadUserMessage(mode, target), ct)
                : await ReadFromEditor(target, ct);
            if (!string.IsNullOrWhiteSpace(line) && line[0] != '/')
            {
                BeginTurn();
            }
            return line;
        }

        public IReadOnlyList<string> TakeSteering(Func<string, bool> accept)
        {
            return _editor?.TakeLeadingMessages(accept) ?? [];
        }

        public void ShowBtw(string question, string answer)
        {
            if (_editor is null)
            {
                PrintBtw(question, answer);
                return;
            }
            _editor.Pin(question, answer);
        }

        private void PrintBtw(string question, string answer)
        {
            Write(() =>
            {
                _console.Write(new Markup($"[{UiTheme.Btw}]btw › {SafeMarkup(question)}[/]\n"));
                _console.Write(new Markup($"{SafeMarkup(answer)}\n"));
                _console.WriteLine();
            });
        }

        public void ShowWelcome(string? model, string? endpoint, string? workspace, SessionMode mode, string? context = null)
        {
            var grid = new Grid();
            grid.AddColumn(new GridColumn().NoWrap().PadRight(2));
            grid.AddColumn();
            grid.AddRow(Label("model"), new Markup(model is { Length: > 0 } ? SafeMarkup(model) : $"[{UiTheme.WarningLabel}]none, pick one with /model[/]"));
            if (!string.IsNullOrEmpty(context))
            {
                grid.AddRow(Label("context"), new Markup(SafeMarkup(context)));
            }
            grid.AddRow(Label("endpoint"), new Markup(SafeMarkup(endpoint ?? "")));
            grid.AddRow(Label("workspace"), new Markup(SafeMarkup(workspace ?? "")));
            grid.AddRow(Label("mode"), new Markup(ModeMarkup(mode)));

            var tips = _editor is null
                ? "/help commands · /model · /session-mode · Ctrl+C stops an answer · /exit"
                : "? shortcuts · / commands · Shift+Tab mode · Esc stops an answer · /exit";
            Write(() =>
            {
                var content = new Grid();
                content.AddColumn(new GridColumn().NoWrap().PadRight(3));
                content.AddColumn();
                content.AddRow(new Markup($"[{UiTheme.HeaderBorder}]{Markup.Escape(AppLogo.Text)}[/]"), grid);
                _console.Write(new Panel(content)
                {
                    Header = new PanelHeader($"[{UiTheme.HeaderTitle} bold]Solventius Harness[/] [{UiTheme.HeaderLabel}]{Markup.Escape(AppVersion.Text)}[/]"),
                    Border = UiTheme.PanelBorder,
                    BorderStyle = Style.Parse(UiTheme.HeaderBorder)
                });
                _console.Write(new Markup($"[{UiTheme.HeaderLabel}]{tips}[/]\n"));
                _console.WriteLine();
            });
        }

        public void ShowUserMessage(string text)
        {
            var escaped = SafeMarkup(text).Replace("\n", "\n   ");
            Write(() =>
            {
                _console.Write(new Rule().RuleStyle(UiTheme.InputRule));
                _console.Write(new Markup($"[{UiTheme.Prompt}]>> [/][{UiTheme.UserText}]{escaped}[/]\n"));
                _console.WriteLine();
            });
            _lastWasTool = false;
        }

        public void ShowReply(string text)
        {
            ClearReasoningProgress();
            bool first = true;
            if (_replyStreaming)
            {
                if (text.AsSpan().StartsWith(_replyText.AsSpan(0, _replyPrinted), StringComparison.Ordinal))
                {
                    text = text[_replyPrinted..];
                    first = _replyPrinted == 0;
                }
                ResetReplyProgress();
            }
            if (string.IsNullOrWhiteSpace(text))
            {
                Busy("Thinking");
                return;
            }

            WriteReply(text, first);
            Busy("Thinking");
        }

        public void ShowReplyProgress(string textSoFar)
        {
            ClearReasoningProgress();
            if (_replyPrinted > textSoFar.Length || !textSoFar.AsSpan().StartsWith(_replyText.AsSpan(0, _replyPrinted), StringComparison.Ordinal))
            {
                _replyPrinted = 0;
            }
            _replyStreaming = true;
            _replyText = textSoFar;
            int done = FinishedReplyLength(textSoFar, _replyPrinted);
            if (done > _replyPrinted)
            {
                string blocks = textSoFar[_replyPrinted..done];
                bool first = _replyPrinted == 0;
                _replyPrinted = done;
                if (!string.IsNullOrWhiteSpace(blocks))
                {
                    WriteReply(blocks, first);
                }
            }
            SetLiveReply(textSoFar[_replyPrinted..]);
        }

        public void StopReplyProgress()
        {
            if (!_replyStreaming)
            {
                return;
            }
            string rest = _replyText[_replyPrinted..];
            bool first = _replyPrinted == 0;
            ResetReplyProgress();
            if (!string.IsNullOrWhiteSpace(rest))
            {
                WriteReply(rest, first);
            }
            Write(() => _console.Write(new Markup($"[{UiTheme.StatsLine}]  (stopped)[/]\n\n")));
        }

        private void ResetReplyProgress()
        {
            _replyStreaming = false;
            _replyText = "";
            _replyPrinted = 0;
            SetLiveReply("");
        }

        private void SetLiveReply(string unfinished)
        {
            var lines = string.IsNullOrWhiteSpace(unfinished) ? [] : LiveRows(unfinished, Math.Max(_console.Profile.Width - 4, 20), UiTheme.LiveReplyRows);
            bool changed;
            lock (_run)
            {
                changed = lines.Count > 0 || _replyLines.Count > 0;
                _replyLines = lines;
            }
            if (changed)
            {
                RefreshActivity();
            }
        }

        public static List<string> LiveRows(string text, int width, int maxRows)
        {
            width = Math.Max(width, 1);
            maxRows = Math.Max(maxRows, 1);
            var trimmed = text.TrimEnd();
            var rawLines = trimmed.Split('\n');
            int startLine = Math.Max(0, rawLines.Length - maxRows);
            var rows = new List<string>();
            for (int i = startLine; i < rawLines.Length; i++)
            {
                var line = TerminalText.Visible(rawLines[i].TrimEnd('\r')).Replace('\t', ' ');
                if (line.Length == 0)
                {
                    rows.Add("");
                    continue;
                }
                while (line.Length > width)
                {
                    int cut = line.LastIndexOf(' ', width);
                    if (cut <= 0)
                    {
                        cut = width;
                        if (cut > 1 && char.IsHighSurrogate(line[cut - 1]))
                        {
                            cut--;
                        }
                    }
                    rows.Add(line[..cut].TrimEnd());
                    line = line[cut..].TrimStart();
                }
                rows.Add(line);
            }
            return rows.Count > maxRows ? rows[^maxRows..] : rows;
        }

        public static int FinishedReplyLength(string text)
        {
            return FinishedReplyLength(text, 0);
        }

        private static int FinishedReplyLength(string text, int start)
        {
            int done = start;
            bool inFence = false;
            char fenceChar = '\0';
            int fenceLength = 0;
            bool blank = false;
            int pos = start;
            var span = text.AsSpan();
            while (pos < span.Length)
            {
                int relEnd = span[pos..].IndexOf('\n');
                if (relEnd < 0)
                {
                    if (blank && !inFence && StartsNewBlock(span[pos..]))
                    {
                        done = pos;
                    }
                    break;
                }
                int end = pos + relEnd;
                var line = span[pos..end];
                if (line.Length > 0 && line[^1] == '\r')
                {
                    line = line[..^1];
                }
                var trimmedStart = line.TrimStart();
                if (TryFence(trimmedStart, out char markerChar, out int markerLen, out var rest))
                {
                    if (!inFence)
                    {
                        if (markerChar != '`' || !rest.Contains('`'))
                        {
                            if (blank)
                            {
                                done = pos;
                            }
                            inFence = true;
                            fenceChar = markerChar;
                            fenceLength = markerLen;
                            blank = false;
                            pos = end + 1;
                            continue;
                        }
                    }
                    else if (markerChar == fenceChar && markerLen >= fenceLength && rest.IsWhiteSpace())
                    {
                        inFence = false;
                        fenceChar = '\0';
                        fenceLength = 0;
                        blank = false;
                        pos = end + 1;
                        continue;
                    }
                }
                if (inFence)
                {
                    blank = false;
                }
                else if (trimmedStart.Length == 0)
                {
                    blank = true;
                }
                else
                {
                    if (blank && StartsNewBlock(line))
                    {
                        done = pos;
                    }
                    blank = false;
                }
                pos = end + 1;
            }
            return done;
        }

        private static bool TryFence(ReadOnlySpan<char> trimmedStart, out char markerChar, out int markerLen, out ReadOnlySpan<char> rest)
        {
            markerChar = '\0';
            markerLen = 0;
            rest = default;
            if (trimmedStart.Length < 3 || (trimmedStart[0] != '`' && trimmedStart[0] != '~'))
            {
                return false;
            }
            char c = trimmedStart[0];
            int len = 0;
            while (len < trimmedStart.Length && trimmedStart[len] == c)
            {
                len++;
            }
            if (len < 3)
            {
                return false;
            }
            markerChar = c;
            markerLen = len;
            rest = trimmedStart[len..];
            return true;
        }

        private static bool StartsNewBlock(ReadOnlySpan<char> line)
        {
            if (line.Length == 0 || char.IsWhiteSpace(line[0]))
            {
                return false;
            }
            if (line.StartsWith("- ", StringComparison.Ordinal) || line.StartsWith("* ", StringComparison.Ordinal) || line.StartsWith("+ ", StringComparison.Ordinal) || line[0] == '|')
            {
                return false;
            }
            int digits = 0;
            while (digits < line.Length && char.IsAsciiDigit(line[digits]))
            {
                digits++;
            }
            return !(digits > 0 && digits < line.Length && line[digits] is '.' or ')');
        }

        private void WriteReply(string text, bool first)
        {
            var rendered = MarkdownLite.Render(text);
            var blocks = rendered.Select((block, i) =>
                i == rendered.Count - 1 || block is Panel or Table or CodeBlock || rendered[i + 1] is Table
                    ? block
                    : new Padder(block, new Padding(0, 0, 0, 1))).ToList();

            Write(() =>
            {
                var marker = first ? $"[{UiTheme.AssistantLabel}]●[/]" : " ";
                var prose = new List<Spectre.Console.Rendering.IRenderable>();
                void FlushProse()
                {
                    if (prose.Count == 0)
                    {
                        return;
                    }
                    var grid = new Grid();
                    grid.AddColumn(new GridColumn().NoWrap().Padding(0, 0, 1, 0));
                    grid.AddColumn(new GridColumn().Padding(0, 0, 0, 0));
                    grid.AddRow(new Markup(marker), new Rows(prose));
                    _console.Write(grid);
                    marker = " ";
                    prose.Clear();
                }

                for (var i = 0; i < blocks.Count; i++)
                {
                    if (rendered[i] is CodeBlock code)
                    {
                        FlushProse();
                        if (marker != " ")
                        {
                            _console.Write(new Markup(marker + "\n"));
                            marker = " ";
                        }
                        _console.Write(code);
                    }
                    else
                    {
                        prose.Add(blocks[i]);
                    }
                }
                FlushProse();
                _console.WriteLine();
            });
        }

        public void ShowReasoningStream(string textSoFar)
        {
            if (_reasoningPrinted > textSoFar.Length || !textSoFar.AsSpan().StartsWith(_reasoningText.AsSpan(0, _reasoningPrinted), StringComparison.Ordinal))
            {
                _reasoningPrinted = 0;
            }
            _reasoningStreaming = true;
            _reasoningText = textSoFar;
            int done = FinishedReplyLength(textSoFar, _reasoningPrinted);
            if (done > _reasoningPrinted)
            {
                string blocks = textSoFar[_reasoningPrinted..done];
                bool first = _reasoningPrinted == 0;
                _reasoningPrinted = done;
                if (!string.IsNullOrWhiteSpace(blocks))
                {
                    WriteReasoning(blocks, first);
                }
            }
            SetLiveReasoning(textSoFar[_reasoningPrinted..]);
        }

        private void WriteReasoning(string text, bool first)
        {
            var body = SafeMarkup(text.Trim('\r', '\n'));
            Write(() =>
            {
                var grid = new Grid();
                grid.AddColumn(new GridColumn().NoWrap().Padding(0, 0, 1, 0));
                grid.AddColumn(new GridColumn().Padding(0, 0, 0, 0));
                grid.AddRow(new Markup(first ? $"[{UiTheme.Thought}]✻[/]" : " "), new Markup($"[{UiTheme.Thought}]{body}[/]"));
                _console.Write(grid);
                _console.WriteLine();
            });
        }

        private void ResetReasoningStream()
        {
            _reasoningStreaming = false;
            _reasoningText = "";
            _reasoningPrinted = 0;
            SetLiveReasoning("");
        }

        private void SetLiveReasoning(string unfinished)
        {
            var lines = string.IsNullOrWhiteSpace(unfinished) ? [] : LiveRows(unfinished, Math.Max(_console.Profile.Width - 4, 20), UiTheme.LiveReplyRows);
            bool changed;
            lock (_run)
            {
                changed = lines.Count > 0 || _reasoningRows.Count > 0;
                _reasoningRows = lines;
            }
            if (changed)
            {
                RefreshActivity();
            }
        }

        public void ShowReasoning(string text, bool expanded)
        {
            ClearReasoningProgress();
            if (_reasoningStreaming)
            {
                bool continues = text.AsSpan().StartsWith(_reasoningText.AsSpan(0, _reasoningPrinted), StringComparison.Ordinal);
                string rest = continues ? text[_reasoningPrinted..] : text;
                bool first = !continues || _reasoningPrinted == 0;
                ResetReasoningStream();
                if (!string.IsNullOrWhiteSpace(rest))
                {
                    WriteReasoning(rest, first);
                }
                Busy("Thinking");
                return;
            }
            Write(() =>
            {
                if (expanded)
                {
                    _console.Write(new Panel(new Markup(SafeMarkup(text)))
                    {
                        Header = new PanelHeader($"[{UiTheme.ReasoningHeader}]reasoning · {text.Length} chars[/]"),
                        Border = UiTheme.PanelBorder,
                        BorderStyle = new Style(UiTheme.ReasoningBorder)
                    });
                }
                else
                {
                    _console.Write(new Markup($"[{UiTheme.Thought}]✻ thought · {text.Length} chars[/]\n"));
                }
                _console.WriteLine();
            });
            Busy("Thinking");
        }

        public void ShowToolCall(string name, string arguments)
        {
            ClearReasoningProgress();
            if (name == AskToolName)
            {
                _stats.AddTool();
                return;
            }
            _stats.AddTool();
            if (_editor is not null && !MainWindowTools.Contains(name))
            {
                lock (_run)
                {
                    _run.Add(new ToolRun(name, arguments));
                }
                RefreshActivity();
                Busy($"Running {name}");
                return;
            }

            FlushRun();
            var view = ToolViews.TryBuild(name, arguments, _editorOptions?.Workspace?.Invoke());
            Write(() => WriteCall(name, arguments, view), tool: true);
            Busy($"Running {name}");
        }

        public void ShowToolResult(string name, string result, ResultView view)
        {
            if (name == AskToolName)
            {
                return;
            }
            var (summary, color) = ToolViews.ResultSummary(name, result);
            bool windowed;
            lock (_run)
            {
                var pending = _run.LastOrDefault(r => r.Name == name && r.Result is null);
                windowed = pending is not null;
                if (pending is not null)
                {
                    pending.Result = result;
                    pending.Summary = summary;
                    pending.Color = color;
                    pending.Full = view == ResultView.Full;
                    _runExpanded |= view == ResultView.Capped;
                }
            }
            if (windowed)
            {
                RefreshActivity();
                Busy("Thinking");
                return;
            }

            Write(() => WriteResult(name, result, summary, color, view), tool: true);
            Busy("Thinking");
        }

        private void WriteCall(string name, string arguments, Spectre.Console.Rendering.IRenderable? view)
        {
            _console.Write(new Markup(ToolViews.ToolLine(name, arguments) + "\n"));
            if (view is not null)
            {
                _console.Write(view);
            }
        }

        private void WriteResult(string name, string result, string summary, string color, ResultView view)
        {
            _console.Write(new Markup($"  [{UiTheme.Rule}]└[/] [{color}]{SafeMarkup(summary)}[/]\n"));
            if (view == ResultView.Summary)
            {
                return;
            }

            var lines = TerminalText.Visible(result.Replace("\r\n", "\n")).TrimEnd('\n').Split('\n');
            int maxLines = view == ResultView.Capped ? UiTheme.ToolResultMaxLines : 0;
            var shown = maxLines > 0 && lines.Length > maxLines
                ? lines.Take(maxLines).Select(Markup.Escape)
                    .Append($"[{UiTheme.Rule}]… {lines.Length - maxLines} more lines[/]")
                : lines.Select(Markup.Escape);
            var header = $"{TerminalText.Visible(name)} result · {lines.Length} {(lines.Length == 1 ? "line" : "lines")}";
            var panel = new Panel(new Markup(string.Join("\n", shown)))
            {
                Header = new PanelHeader($"[{UiTheme.ToolResultHeader}]{Markup.Escape(header)}[/]"),
                Border = UiTheme.PanelBorder,
                BorderStyle = new Style(UiTheme.ToolResultBorder)
            };
            var contentWidth = lines.Take(maxLines > 0 ? maxLines : lines.Length).Max(l => l.Length);
            _console.Write(ToolViews.FitHeader(panel, contentWidth, header.Length));
        }

        private void WriteRunDetails(IReadOnlyList<ToolRun> run, bool full)
        {
            _console.Write(new Markup($"[{UiTheme.ToolArgs}]▸ tool run · {run.Count} {(run.Count == 1 ? "call" : "calls")}[/]\n"));
            foreach (var call in run)
            {
                _console.Write(new Markup(ToolViews.ToolLine(call.Name, call.Arguments) + "\n"));
                if (call.Result is { } result)
                {
                    WriteResult(call.Name, result, call.Summary!, call.Color!, full || call.Full ? ResultView.Full : ResultView.Capped);
                }
                else
                {
                    _console.Write(new Markup($"  [{UiTheme.Rule}]└[/] [{UiTheme.ToolRefused}]no result[/]\n"));
                }
            }
        }

        private void RefreshActivity()
        {
            List<(string Text, string Color)> rows;
            lock (_run)
            {
                rows = _run.Select(ActivityRow).ToList();
                if (_reasoningLine is { } line)
                {
                    rows.Add(($"✻ {line}", UiTheme.ReasoningProgress));
                }
                rows.AddRange(_reasoningRows.Select(l => (l, UiTheme.ReasoningProgress)));
                rows.AddRange(_replyLines.Select(l => (l, UiTheme.AssistantLabel)));
            }
            _editor?.SetActivity(rows);
        }

        public void ShowReasoningProgress(string latestLine)
        {
            if (_editor is null)
            {
                return;
            }
            var line = TerminalText.Visible(latestLine).Replace('\r', ' ').Replace('\n', ' ').Trim();
            lock (_run)
            {
                _reasoningLine = line.Length == 0 ? null : line;
            }
            RefreshActivity();
        }

        private void ClearReasoningProgress()
        {
            bool had;
            lock (_run)
            {
                had = _reasoningLine is not null;
                _reasoningLine = null;
            }
            if (had)
            {
                RefreshActivity();
            }
        }

        public Action<int>? StopAgent { get; set; }

        public Action<int>? OpenAgentLog { get; set; }

        public bool CanWake => _editor is not null;

        public void StartTurn()
        {
            BeginTurn();
        }

        public void ShowAgents(IReadOnlyList<AgentStatus> agents)
        {
            _editor?.SetAgents(agents.Select((agent, i) => AgentRow(agent, DateTime.UtcNow, i == 0)).ToList(), agents.Select(a => a.Number).ToList());
        }

        public static (string Text, string Color, bool Running) AgentRow(AgentStatus agent, DateTime now, bool first)
        {
            var task = TerminalText.Visible(agent.Task).Replace('\n', ' ').Trim();
            if (task.Length > UiTheme.AgentTaskMaxChars)
            {
                task = ToolViews.Truncate(task, UiTheme.AgentTaskMaxChars - 1);
            }
            var text = $"{agent.Number} · {task}";
            if (agent.CurrentTool is { Length: > 0 } tool)
            {
                text += $" · {TerminalText.Visible(tool).Replace('\n', ' ')}";
            }
            text += agent.State switch
            {
                AgentState.Queued => " · queued",
                AgentState.Waiting => " · waiting for you",
                _ => $" · {Math.Max(0, (int)(now - agent.Started).TotalSeconds)} s"
            };
            if (agent.ContextPercent is { } percent)
            {
                text += $" · {ContextBar(percent)}";
            }
            if (agent.Tokens > 0)
            {
                text += agent.Tokens < 1000 ? $" · {agent.Tokens} tok" : string.Create(System.Globalization.CultureInfo.InvariantCulture, $" · {agent.Tokens / 1000.0:0.0}k tok");
            }
            if (first && agent.Number is >= 1 and <= 9)
            {
                text += $"   alt+shift+{agent.Number} stops · alt+{agent.Number} log";
            }
            var color = agent.State switch
            {
                AgentState.Queued => UiTheme.AgentQueued,
                AgentState.Waiting => UiTheme.AgentWaiting,
                _ => UiTheme.AgentRunning
            };
            return (text, color, agent.State == AgentState.Running);
        }

        private static (string Text, string Color) ActivityRow(ToolRun call)
        {
            var line = ToolViews.OneLineCall(call.Name, call.Arguments);
            if (call.Result is null)
            {
                return ($"○ {line}", UiTheme.ToolRunning);
            }
            var mark = call.Color == UiTheme.ToolFailed ? "✗" : call.Color == UiTheme.ToolRefused ? "!" : "✓";
            return ($"{mark} {line} · {call.Summary}", call.Color ?? UiTheme.ToolOk);
        }

        private void FlushRun(bool dropPending = false)
        {
            List<ToolRun> run;
            bool expanded;
            bool dropped = false;
            lock (_run)
            {
                if (dropPending && _run.Count > 0 && _run[^1].Result is null)
                {
                    _run.RemoveAt(_run.Count - 1);
                    dropped = true;
                }
                run = _run.Select(r => r.Snapshot()).ToList();
                expanded = _runExpanded;
                _run.Clear();
                _runExpanded = false;
                if (run.Count > 0)
                {
                    _lastRun = run;
                }
            }
            if (run.Count == 0)
            {
                if (dropped)
                {
                    RefreshActivity();
                }
                return;
            }
            _editor?.SetActivity(null);
            if (expanded)
            {
                Write(() => WriteRunDetails(run, full: false), tool: true);
                return;
            }
            var summary = ToolViews.RunSummary(run.Select(r => (r.Name, r.Color)).ToList());
            Write(() => _console.Write(new Markup(summary + "\n")), tool: true);
            foreach (var call in run.Where(r => r.Full && r.Result is not null))
            {
                Write(() =>
                {
                    _console.Write(new Markup(ToolViews.ToolLine(call.Name, call.Arguments) + "\n"));
                    WriteResult(call.Name, call.Result!, call.Summary!, call.Color!, ResultView.Full);
                }, tool: true);
            }
        }

        public void ExpandLastRun()
        {
            List<ToolRun> run;
            lock (_run)
            {
                run = _run.Count > 0 ? _run.Select(r => r.Snapshot()).ToList() : _lastRun;
            }
            if (run.Count == 0)
            {
                _editor?.ShowHint("No tool run yet");
                return;
            }
            Write(() => WriteRunDetails(run, full: true), tool: true);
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

        public void ClearScreen()
        {
            if (_editor is null)
            {
                if (_interactive)
                {
                    Write(() => Console.Out.Write("\e[2J\e[3J\e[H"));
                }
                return;
            }
            _editor.Print(() =>
            {
                _transcript.Clear();
                _lastWasTool = false;
                if (_interactive)
                {
                    Console.Out.Write("\e[2J\e[3J\e[H");
                }
            });
        }

        public void ShowInfo(string message)
        {
            Write(() =>
            {
                _console.Write(new Markup($"[{UiTheme.SystemMessage}]Info: {SafeMarkup(message)}[/]\n"));
                _console.WriteLine();
            });
            Busy(_busyLabel);
        }

        public void ShowImage(string relativePath, string fullPath)
        {
            Write(() =>
            {
                var safePath = SafeMarkup(fullPath);
                Uri? uri = null;
                try
                {
                    Uri.TryCreate(Path.GetFullPath(fullPath), UriKind.Absolute, out uri);
                }
                catch (Exception e) when (e is ArgumentException or PathTooLongException or NotSupportedException)
                {
                }
                if (uri is not null)
                {
                    string url = uri.AbsoluteUri.Replace("[", "%5B").Replace("]", "%5D");
                    _console.Write(new Markup($"[{UiTheme.SystemMessage}]Image: [/][{UiTheme.Link} underline link={url}]{safePath}[/]\n"));
                }
                else
                {
                    _console.Write(new Markup($"[{UiTheme.SystemMessage}]Image: [/]{safePath}\n"));
                }
                _console.WriteLine();
            });
            Busy(_busyLabel);
        }

        public void ShowReport(Report report)
        {
            Write(() =>
            {
                foreach (var block in report.Blocks)
                {
                    WriteReportBlock(block);
                }
                _console.WriteLine();
            });
            Busy(_busyLabel);
        }

        private void WriteReportBlock(ReportBlock block)
        {
            switch (block)
            {
                case ReportNote note:
                    _console.Write(new Markup($"[{UiTheme.SystemMessage}]{SafeMarkup(note.Text)}[/]\n"));
                    break;
                case ReportTable table:
                    var grid = new Table().Border(TableBorder.Rounded).BorderStyle(new Style(UiTheme.ReportBorder));
                    if (table.Title is { } title)
                    {
                        grid.Title = new TableTitle(SafeMarkup(title), new Style(Color.Grey));
                    }
                    for (var i = 0; i < table.Headers.Count; i++)
                    {
                        var column = new TableColumn(new Markup($"[{UiTheme.ReportHeader}]{SafeMarkup(table.Headers[i])}[/]"));
                        grid.AddColumn(table.RightColumns.Contains(i) ? column.RightAligned() : column);
                    }
                    foreach (var row in table.Rows)
                    {
                        grid.AddRow(row.Select((cell, i) => new Markup(i == 0 && table.CodeFirstColumn
                            ? $"[{UiTheme.InlineCode}]{SafeMarkup(cell)}[/]"
                            : SafeMarkup(cell))).ToArray<Spectre.Console.Rendering.IRenderable>());
                    }
                    _console.Write(grid);
                    break;
                case ReportItems items:
                    if (items.Title is { } heading)
                    {
                        _console.Write(new Rule($"[{UiTheme.ReportHeader}]{SafeMarkup(heading)}[/]").LeftJustified().RuleStyle(UiTheme.InputRule));
                    }
                    foreach (var item in items.Items)
                    {
                        var badge = item.Badge is { } mark ? $" [{UiTheme.ReportBadge}]· {SafeMarkup(mark)}[/]" : "";
                        _console.Write(new Panel(new Markup(SafeMarkup(item.Text)))
                        {
                            Header = new PanelHeader($"[{UiTheme.InlineCode}]{SafeMarkup(item.Name)}[/]{badge}"),
                            Border = UiTheme.PanelBorder,
                            BorderStyle = new Style(UiTheme.ReportBorder),
                            Expand = true
                        });
                    }
                    break;
            }
        }

        public void ShowWarning(string message)
        {
            Write(() =>
            {
                _console.Write(new Markup($"[{UiTheme.WarningLabel}]Warning:[/] {SafeMarkup(message)}\n"));
                _console.WriteLine();
            });
            Busy(_busyLabel);
        }

        public void ShowError(string message)
        {
            Write(() =>
            {
                _console.Write(new Markup($"[{UiTheme.ErrorLabel}]Error:[/] {SafeMarkup(message)}\n"));
                _console.WriteLine();
            });
            Busy(_busyLabel);
        }

        public async Task<ConfirmAnswer> ConfirmAsync(string description, Risk risk, CancellationToken ct)
        {
            var (color, kind) = risk switch
            {
                Risk.Destructive => (UiTheme.Confirm, "destructive"),
                Risk.Write => (UiTheme.ConfirmWrite, "write"),
                _ => (UiTheme.ConfirmReadOnly, "read-only")
            };
            var panel = new Panel(new Markup(SafeMarkup(description)))
            {
                Header = new PanelHeader($"[{color}]confirm · {kind}[/]"),
                Border = UiTheme.PanelBorder,
                BorderStyle = Style.Parse(color)
            };

            ConfirmAnswer answer;
            if (_editor is null)
            {
                ct.ThrowIfCancellationRequested();
                lock (_consoleLock)
                {
                    BeforeOutput(tool: true);
                    _console.Write(panel);
                    _console.Write(new Markup($"[{color}]Allow?[/] [{UiTheme.StatsLine}]{Markup.Escape(ConfirmAnswers.Choices)}[/] "));
                }
                answer = ConfirmAnswers.Parse(await Task.Run(Console.ReadLine, ct).WaitAsync(ct));
            }
            else
            {
                FlushRun(dropPending: true);
                Write(() => _console.Write(panel), tool: true);
                _editor.SetBusy(null);
                var editor = _editor;
                var pending = editor.ConfirmAsync(ConfirmAnswers.Prompt, color);
                using (ct.Register(() => editor.AnswerConfirm(ConfirmAnswer.No)))
                {
                    answer = await pending;
                }
                Write(() => _console.Write(new Markup($"  [{UiTheme.Rule}]└[/] [{(answer.IsAllowed() ? UiTheme.ToolOk : UiTheme.ToolRefused)}]{answer.Label()}[/]\n")), tool: true);
            }
            Busy(answer.IsAllowed() ? _busyLabel : "Thinking");
            return answer;
        }

        public async Task<string?> AskAsync(string question, CancellationToken ct)
        {
            var panel = new Panel(new Markup(SafeMarkup(question)))
            {
                Header = new PanelHeader($"[{UiTheme.ConfirmReadOnly}]question[/]"),
                Border = UiTheme.PanelBorder,
                BorderStyle = Style.Parse(UiTheme.ConfirmReadOnly)
            };

            string? answer;
            if (_editor is null)
            {
                ct.ThrowIfCancellationRequested();
                lock (_consoleLock)
                {
                    BeforeOutput(tool: true);
                    _console.Write(panel);
                    _console.Write(new Markup($"[{UiTheme.ConfirmReadOnly}]>[/] "));
                }
                answer = await Task.Run(Console.ReadLine, ct).WaitAsync(ct);
            }
            else
            {
                FlushRun();
                Write(() => _console.Write(panel), tool: true);
                _editor.SetBusy(null);
                answer = await _editor.ReadAnswerAsync(ct);
                var shown = string.IsNullOrWhiteSpace(answer) ? "skipped" : answer;
                Write(() => _console.Write(new Markup($"  [{UiTheme.Rule}]└[/] [{UiTheme.ToolOk}]{SafeMarkup(shown)}[/]\n")), tool: true);
            }
            Busy(_busyLabel);
            return answer;
        }

        public async Task<string?> AskChoiceAsync(string question, IReadOnlyList<(string Label, string Description)> options, bool multiSelect, CancellationToken ct)
        {
            if (_editor is null)
            {
                return await AskAsync(AskUserQuestion.Prompt(question, options, multiSelect), ct);
            }

            FlushRun();
            _editor.SetBusy(null);
            var answer = await _editor.ChooseAsync(question, options, multiSelect, UiTheme.Question, ct);
            var shown = ChoiceText(answer, options);
            Write(() =>
            {
                _console.Write(new Markup($"[{UiTheme.Question}]?[/] {SafeMarkup(question.Replace("\n", " "))}\n"));
                _console.Write(new Markup($"  [{UiTheme.Rule}]└[/] [{UiTheme.ToolOk}]{SafeMarkup(shown)}[/]\n"));
            }, tool: true);
            Busy(_busyLabel);
            return answer;
        }

        public static string ChoiceText(string? answer, IReadOnlyList<(string Label, string Description)> options)
        {
            if (string.IsNullOrWhiteSpace(answer))
            {
                return "skipped";
            }
            var labels = new List<string>();
            foreach (var part in answer.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (!int.TryParse(part, out var number) || number < 1 || number > options.Count)
                {
                    return answer.Trim();
                }
                labels.Add(options[number - 1].Label);
            }
            return string.Join(", ", labels);
        }

        public async Task<string?> AskSecretAsync(string question, CancellationToken ct)
        {
            var panel = new Panel(new Markup(SafeMarkup(question)))
            {
                Header = new PanelHeader($"[{UiTheme.ConfirmReadOnly}]secret[/]"),
                Border = UiTheme.PanelBorder,
                BorderStyle = Style.Parse(UiTheme.ConfirmReadOnly)
            };

            string? answer;
            if (_editor is null)
            {
                ct.ThrowIfCancellationRequested();
                lock (_consoleLock)
                {
                    BeforeOutput(tool: true);
                    _console.Write(panel);
                    _console.Write(new Markup($"[{UiTheme.ConfirmReadOnly}]>[/] "));
                }
                answer = await Task.Run(() => ConsoleSecret.Read(ct), ct).WaitAsync(ct);
            }
            else
            {
                FlushRun();
                Write(() => _console.Write(panel), tool: true);
                _editor.SetBusy(null);
                answer = await _editor.ReadSecretAsync(ct);
                var shown = string.IsNullOrWhiteSpace(answer) ? "skipped" : "entered";
                Write(() => _console.Write(new Markup($"  [{UiTheme.Rule}]└[/] [{UiTheme.ToolOk}]{shown}[/]\n")), tool: true);
            }
            Busy(_busyLabel);
            return answer;
        }

        private static Markup Label(string text)
        {
            return new Markup($"[{UiTheme.HeaderLabel}]{text}[/]");
        }

        private static string ModeMarkup(SessionMode mode)
        {
            return $"[{UiTheme.ModeColor(mode)}]{mode}[/]";
        }

        private void BeginTurn()
        {
            _stats.Begin();
            Busy("Thinking");
        }

        private void EndTurn()
        {
            ClearReasoningProgress();
            if (_reasoningStreaming)
            {
                ResetReasoningStream();
            }
            if (_replyStreaming)
            {
                ResetReplyProgress();
            }
            FlushRun();
            _spinner?.Stop();
            _editor?.SetBusy(null);
            var parts = _stats.End(ContextMarkup);
            if (parts == null)
            {
                return;
            }

            Write(() =>
            {
                _console.Write(new Markup($"[{UiTheme.StatsLine}]{string.Join(" · ", parts)}[/]\n"));
                _console.WriteLine();
            });
        }

        private static string ContextMarkup(string text, int? percent)
        {
            var color = percent >= UiTheme.ContextFullPercent ? UiTheme.ErrorLabel
                : percent >= UiTheme.ContextWarnPercent ? UiTheme.WarningLabel
                : UiTheme.StatsLine;
            return $"[{color}]{text}[/]";
        }

        public void ShowBusy(string label)
        {
            Busy(label);
        }

        private void Busy(string label)
        {
            label = TerminalText.Visible(label).Replace('\r', ' ').Replace('\n', ' ').Trim();
            _busyLabel = label;
            if (!_stats.InTurn)
            {
                return;
            }
            if (_editor is not null)
            {
                _editor.SetBusy(label);
            }
            else
            {
                lock (_consoleLock)
                {
                    _spinner?.Start(label);
                }
            }
        }

        private void BeforeOutput(bool tool = false)
        {
            _spinner?.Stop();
            if (!tool && _lastWasTool)
            {
                _console.WriteLine();
            }
            _lastWasTool = tool;
        }

        private string? ReadUserMessage(SessionMode mode, string? target)
        {
            lock (_consoleLock)
            {
                _console.Write(new Rule().RuleStyle(UiTheme.InputRule));
                var targetMarkup = target is null ? "" : $" [{UiTheme.SystemMessage}]· {SafeMarkup(target)}[/]";
                _console.Write(new Markup($"{ModeMarkup(mode)}{targetMarkup} [{UiTheme.Prompt}]>> [/]"));
                if (_interactive)
                {
                    Console.Write(UiTheme.UserInput);
                }
            }
            var line = Console.ReadLine();
            if (line != null)
            {
                line = ReadPastedLines(line);
            }
            lock (_consoleLock)
            {
                if (_interactive)
                {
                    Console.Write("\e[0m");
                }
                if (line is null)
                {
                    return InputClosed();
                }

                _inputClosedOnce = false;
                if (!string.IsNullOrWhiteSpace(line))
                {
                    _console.Write(new Rule().RuleStyle(UiTheme.InputRule));
                    _console.WriteLine();
                }
            }
            return line;
        }

        private async Task<string?> ReadFromEditor(string? target, CancellationToken ct)
        {
            var line = await _editor!.ReadAsync(ct);
            if (line is null)
            {
                _editor.Print(() => _console.Write(new Markup($"[{UiTheme.SystemMessage}]Bye.[/]\n")));
                return null;
            }

            if (!string.IsNullOrWhiteSpace(line))
            {
                var mode = _editorOptions!.Mode();
                var targetMarkup = target is null ? "" : $" [{UiTheme.SystemMessage}]· {SafeMarkup(target)}[/]";
                var prefix = $"{mode} {(target is null ? "" : $"· {target} ")}>> ";
                var indent = "\n" + new string(' ', prefix.Length);
                var text = SafeMarkup(FileAttachments.Shorten(line)).Replace("\n", indent);
                Write(() =>
                {
                    _console.Write(new Rule().RuleStyle(UiTheme.InputRule));
                    _console.Write(new Markup($"{ModeMarkup(mode)}{targetMarkup} [{UiTheme.Prompt}]>> [/][{UiTheme.UserText}]{text}[/]\n"));
                    _console.WriteLine();
                });
                _lastWasTool = false;
            }
            return line;
        }

        private string ReadPastedLines(string first)
        {
            if (!_interactive || Console.IsInputRedirected)
            {
                return first;
            }

            var lines = new List<string> { first };
            while (MoreInputWaiting() && Console.ReadLine() is { } next)
            {
                lines.Add(next);
            }
            return string.Join("\n", lines);
        }

        private static bool MoreInputWaiting()
        {
            for (var i = 0; i < 3; i++)
            {
                if (Console.KeyAvailable)
                {
                    return true;
                }
                Thread.Sleep(10);
            }
            return false;
        }

        private string? InputClosed()
        {
            if (!_interactive || Console.IsInputRedirected || _inputClosedOnce)
            {
                _console.Write(new Markup($"[{UiTheme.SystemMessage}]Bye.[/]\n"));
                return null;
            }

            _inputClosedOnce = true;
            _console.WriteLine();
            _console.Write(new Markup($"[{UiTheme.SystemMessage}]Input closed (Ctrl+D, or Ctrl+Z on Windows). Press it again to quit, or keep typing.[/]\n"));
            return "";
        }
    }
}
