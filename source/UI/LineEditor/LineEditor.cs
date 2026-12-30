using System.Diagnostics;
using System.Text;

namespace SolventiusHarness.UI.LineEditor;

public record FooterStatus(string PromptColor, IReadOnlyList<(string Text, string Color)> Parts, string? Title = null, string? Detail = null);

public sealed class LineEditor : IDisposable
{
    private static readonly TimeSpan PasteGap = TimeSpan.FromMilliseconds(15);
    private static readonly TimeSpan PasteSettle = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan DoublePress = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan DoubleEscape = TimeSpan.FromMilliseconds(600);
    private static readonly TimeSpan EscapeToStop = TimeSpan.FromMilliseconds(2500);
    private static readonly TimeSpan HintTime = TimeSpan.FromSeconds(3);
    public const int MaxInjectedHistoryChars = 4000;

    private readonly object _sync = new();
    private readonly ITerminal _terminal;
    private readonly InputHistory _history;
    private readonly CommandCompleter? _completer;
    private readonly Func<FooterStatus> _status;
    private readonly LineBuffer _buffer = new();
    private readonly List<string> _queued = [];
    private readonly FileAttachments _files = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();

    private TaskCompletionSource<string?>? _read;
    private TaskCompletionSource<ConfirmAnswer>? _confirm;
    private TaskCompletionSource<string?>? _answer;
    private ChoiceModel? _choice;
    private IReadOnlyList<(string Text, string Color)> _activity = [];
    private IReadOnlyList<(string Text, string Color, bool Running)> _agents = [];
    private IReadOnlyCollection<int> _agentNumbers = [];
    private const string ShiftedDigits = "!@#$%^&*(";
    private TaskCompletionSource<string?>? _choiceDone;
    private bool _secret;
    private bool _afterSecret;
    private string _confirmQuestion = "";
    private string _confirmColor = "yellow";
    private string _confirmTyped = "";
    private bool _interruptRequested;
    private bool _readingClipboard;
    private bool _attachingPaste;
    private string? _busy;
    private TimeSpan _busySince;
    private int _frame;
    private Completion? _menu;
    private int _selected;
    private bool _menuDismissed;
    private bool _picked;
    private bool _pasted;
    private int? _pasteStart;
    private bool _help;
    private string? _hint;
    private TimeSpan _hintUntil;
    private string? _search;
    private int _searchIndex = -1;
    private string _searchOriginal = "";
    private TimeSpan _lastKey = TimeSpan.FromHours(-1);
    private TimeSpan _lastCancel = TimeSpan.FromHours(-1);
    private TimeSpan _lastEndOfInput = TimeSpan.FromHours(-1);
    private TimeSpan _lastEscape = TimeSpan.FromHours(-1);
    private TimeSpan _stopArmedUntil = TimeSpan.FromHours(-1);

    private bool _started;
    private bool _drawn;
    private int _drawnWidth;
    private FooterFrame? _drawnFrame;
    private Timer? _timer;
    private Thread? _reader;
    private volatile bool _stopReading;

    public bool IsReading => _reader?.IsAlive == true;

    private (string Question, string Answer)? _pin;
    private (string Question, string Answer)? _closedPin;
    private bool _pinExpanded;
    private int _seenWidth;
    private TimeSpan _seenAt;
    private int _paintedWidth;

    public Action? Interrupt { get; set; }
    public Action? Resized { get; set; }
    public Action? ExpandLast { get; set; }
    public Action<int>? StopAgent { get; set; }
    public Action<int>? OpenAgentLog { get; set; }

    public Func<string, bool>? IsBlockedPath
    {
        get => _files.IsBlocked;
        set => _files.IsBlocked = value;
    }
    public TimeSpan ResizeSettle { get; set; } = TimeSpan.FromMilliseconds(UiTheme.ResizeSettleMs);
    public Action? CycleMode { get; set; }
    public Action<string, string>? PinClosed { get; set; }
    public Func<(string? Path, string? Error)> PasteImage { get; set; } = ClipboardImage.TryPaste;

    public LineEditor(ITerminal terminal, InputHistory history, Func<FooterStatus> status, CommandCompleter? completer = null)
    {
        _terminal = terminal;
        _history = history;
        _status = status;
        _completer = completer;
    }

    public string Text
    {
        get
        {
            lock (_sync)
            {
                return _buffer.Text;
            }
        }
    }

    public IReadOnlyList<string> Queued
    {
        get
        {
            lock (_sync)
            {
                return _queued.ToList();
            }
        }
    }

    public bool IsBusy => _busy is not null;

    public void Start(bool readKeys = true)
    {
        lock (_sync)
        {
            _started = true;
            _seenWidth = _paintedWidth = _terminal.Width;
            if (readKeys)
            {
                Write("\e[?2004h");
            }
            Draw();
        }
        _timer = new Timer(_ => Tick(), null, 100, 100);
        if (readKeys)
        {
            _reader = new Thread(ReadKeys) { IsBackground = true, Name = "line-editor-keys" };
            _reader.Start();
        }
    }

    public void StopReading()
    {
        _stopReading = true;
        _reader?.Join(TimeSpan.FromSeconds(1));
        Dispose();
    }

    public void Dispose()
    {
        _stopReading = true;
        _timer?.Dispose();
        lock (_sync)
        {
            if (_started)
            {
                Write(EraseSequence() + (_reader is null ? "" : "\e[?2004l"));
                _started = false;
            }
        }
        if (_terminal is ConsoleTerminal)
        {
            try
            {
                Console.TreatControlCAsInput = false;
            }
            catch (IOException)
            {
            }
        }
    }

    public Task<string?> ReadAsync(CancellationToken ct)
    {
        lock (_sync)
        {
            EndAfterSecret();
            if (_queued.Count > 0)
            {
                var next = _queued[0];
                _queued.RemoveAt(0);
                var expanded = _files.Expand(next);
                PruneAttachments();
                Draw();
                return Task.FromResult<string?>(expanded);
            }

            var read = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
            _read = read;
            var reg = ct.Register(() =>
            {
                lock (_sync)
                {
                    if (_read == read)
                    {
                        _read = null;
                    }
                }
                read.TrySetCanceled(ct);
            });
            _ = read.Task.ContinueWith(_ => reg.Dispose(), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            Draw();
            return read.Task;
        }
    }

    public (string Question, string Answer)? Pinned
    {
        get
        {
            lock (_sync)
            {
                return _pin;
            }
        }
    }

    public bool PinExpanded
    {
        get
        {
            lock (_sync)
            {
                return _pinExpanded;
            }
        }
    }

    public void Pin(string question, string answer)
    {
        lock (_sync)
        {
            ClosePin();
            _pin = (question, answer);
            _pinExpanded = false;
            Draw();
        }
        ReportClosedPin();
    }

    private void ClosePin()
    {
        if (_pin is { } pin)
        {
            _closedPin = pin;
            _pin = null;
        }
    }

    private void ReportClosedPin()
    {
        (string Question, string Answer)? closed;
        lock (_sync)
        {
            closed = _closedPin;
            _closedPin = null;
        }
        if (closed is { } pin)
        {
            PinClosed?.Invoke(pin.Question, pin.Answer);
        }
    }

    public IReadOnlyList<string> TakeLeadingMessages(Func<string, bool> accept)
    {
        lock (_sync)
        {
            var taken = new List<string>();
            while (_queued.Count > 0 && accept(_queued[0]))
            {
                taken.Add(_files.Expand(_queued[0]));
                _queued.RemoveAt(0);
            }
            if (taken.Count > 0)
            {
                PruneAttachments();
                Draw();
            }
            return taken;
        }
    }

    public Task<string?> ReadAnswerAsync(CancellationToken ct)
    {
        return ReadAnswerAsync(ct, secret: false);
    }

    public Task<string?> ReadSecretAsync(CancellationToken ct)
    {
        return ReadAnswerAsync(ct, secret: true);
    }

    private Task<string?> ReadAnswerAsync(CancellationToken ct, bool secret)
    {
        lock (_sync)
        {
            EndAfterSecret();
            _secret = secret;
            var answer = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
            _read = answer;
            _answer = answer;
            var reg = ct.Register(() =>
            {
                lock (_sync)
                {
                    if (_read == answer)
                    {
                        _read = null;
                    }
                    if (_answer == answer)
                    {
                        _answer = null;
                    }
                    if (secret)
                    {
                        _secret = false;
                        _buffer.Clear();
                        _buffer.ClearUndo();
                        Draw();
                    }
                }
                answer.TrySetCanceled(ct);
            });
            _ = answer.Task.ContinueWith(_ => reg.Dispose(), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            Draw();
            return answer.Task;
        }
    }

    public Task<string?> ChooseAsync(string question, IReadOnlyList<(string Label, string Description)> options, bool multi, string color, CancellationToken ct)
    {
        lock (_sync)
        {
            var done = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
            _choice = new ChoiceModel { Question = question, Options = options, Multi = multi, Color = color };
            _choiceDone = done;
            var reg = ct.Register(() =>
            {
                lock (_sync)
                {
                    if (_choiceDone == done)
                    {
                        _choice = null;
                        _choiceDone = null;
                    }
                    if (_read == done)
                    {
                        _read = null;
                    }
                    if (_answer == done)
                    {
                        _answer = null;
                    }
                    Draw();
                }
                done.TrySetCanceled(ct);
            });
            _ = done.Task.ContinueWith(_ => reg.Dispose(), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            Draw();
            return done.Task;
        }
    }

    public bool Choosing
    {
        get
        {
            lock (_sync)
            {
                return _choice is not null;
            }
        }
    }

    public Task<ConfirmAnswer> ConfirmAsync(string question, string color)
    {
        lock (_sync)
        {
            _confirm = new TaskCompletionSource<ConfirmAnswer>(TaskCreationOptions.RunContinuationsAsynchronously);
            _confirmQuestion = question;
            _confirmColor = color;
            _confirmTyped = "";
            Draw();
            return _confirm.Task;
        }
    }

    public void Inject(string text)
    {
        lock (_sync)
        {
            if (Masked)
            {
                if (_secret && Answering)
                {
                    var answer = _read!;
                    _read = null;
                    _answer = null;
                    _secret = false;
                    _afterSecret = true;
                    _buffer.Clear();
                    _buffer.ClearUndo();
                    answer.TrySetResult(text.Trim());
                    Draw();
                }
                return;
            }
            _history.Add(text.Length <= MaxInjectedHistoryChars ? text : "");
            if (_choiceDone is not null)
            {
                FinishChoice(text);
            }
            else if (_read is { } read)
            {
                _read = null;
                read.TrySetResult(text);
            }
            else if (!string.IsNullOrWhiteSpace(text))
            {
                _queued.Add(text);
            }
            Draw();
        }
    }

    public bool AnswerSecret(string text)
    {
        lock (_sync)
        {
            if (!(_secret && Answering))
            {
                return false;
            }
            var answer = _read!;
            _read = null;
            _secret = false;
            _afterSecret = true;
            _buffer.Clear();
            _buffer.ClearUndo();
            answer.TrySetResult(text.Trim());
            Draw();
            return true;
        }
    }

    public bool AnswerConfirm(ConfirmAnswer answer)
    {
        lock (_sync)
        {
            if (_confirm is not { } confirm)
            {
                return false;
            }
            _confirm = null;
            confirm.TrySetResult(answer);
            Draw();
            return true;
        }
    }

    public void Print(Action write)
    {
        lock (_sync)
        {
            bool started = _started;
            if (started)
            {
                Write("\e[?2026h\e[?25l" + EraseSequence());
            }
            try
            {
                write();
                Console.Out.Flush();
                Draw();
            }
            finally
            {
                if (started)
                {
                    Write("\e[?2026l");
                }
            }
        }
    }

    public void SetBusy(string? label)
    {
        lock (_sync)
        {
            if (label is not null && _busy is null)
            {
                _busySince = _clock.Elapsed;
            }
            _busy = label;
            Draw();
        }
    }

    public void SetActivity(IReadOnlyList<(string Text, string Color)>? rows)
    {
        lock (_sync)
        {
            _activity = rows ?? [];
            Draw();
        }
    }

    public void SetAgents(IReadOnlyList<(string Text, string Color, bool Running)>? rows, IReadOnlyCollection<int>? numbers)
    {
        lock (_sync)
        {
            _agents = rows ?? [];
            _agentNumbers = numbers ?? [];
            Draw();
        }
    }

    private bool AgentsRunning => _agents.Any(a => a.Running);

    public static int? StopAgentKey(ConsoleKeyInfo key)
    {
        if (!key.Modifiers.HasFlag(ConsoleModifiers.Alt) || key.Modifiers.HasFlag(ConsoleModifiers.Control))
        {
            return null;
        }
        if (key.Modifiers.HasFlag(ConsoleModifiers.Shift) && key.Key is >= ConsoleKey.D1 and <= ConsoleKey.D9)
        {
            return key.Key - ConsoleKey.D0;
        }
        int index = ShiftedDigits.IndexOf(key.KeyChar);
        return index >= 0 ? index + 1 : null;
    }

    public static int? OpenAgentLogKey(ConsoleKeyInfo key)
    {
        if (!key.Modifiers.HasFlag(ConsoleModifiers.Alt) || key.Modifiers.HasFlag(ConsoleModifiers.Control) || key.Modifiers.HasFlag(ConsoleModifiers.Shift))
        {
            return null;
        }
        if (key.KeyChar is >= '1' and <= '9')
        {
            return key.KeyChar - '0';
        }
        return key.KeyChar == '\0' && key.Key is >= ConsoleKey.D1 and <= ConsoleKey.D9 ? key.Key - ConsoleKey.D0 : null;
    }

    public void ShowHint(string hint)
    {
        lock (_sync)
        {
            _hint = hint;
            _hintUntil = _clock.Elapsed + HintTime;
            Draw();
        }
    }

    public void HandleKey(ConsoleKeyInfo key, bool pasting = false)
    {
        (int Start, int End, string Slice, IReadOnlyList<string> Paths)? pendingPaste = null;
        if (!pasting)
        {
            lock (_sync)
            {
                pendingPaste = TakePendingPasteLocked();
            }
        }
        if (pendingPaste is { } job)
        {
            var loaded = LoadPasteFiles(job.Paths);
            lock (_sync)
            {
                ApplyPasteLocked(job.Start, job.End, job.Slice, loaded);
            }
        }

        bool interrupt;
        lock (_sync)
        {
            if (pasting && !_pasted && _confirm is null && _choice is null && _search is null)
            {
                _pasteStart = _buffer.Cursor;
            }
            Handle(key, pasting);
            _pasted = pasting;
            UpdateMenu(pasting);
            Draw();
            interrupt = _interruptRequested;
            _interruptRequested = false;
        }
        if (interrupt)
        {
            Interrupt?.Invoke();
        }
        ReportClosedPin();
    }

    private void ReadKeys()
    {
        while (!_stopReading)
        {
            ConsoleKeyInfo key;
            try
            {
                if (!_terminal.KeyAvailable)
                {
                    Thread.Sleep(10);
                    continue;
                }
                key = _terminal.ReadKey();
            }
            catch (Exception e) when (e is InvalidOperationException or IOException)
            {
                return;
            }

            var now = _clock.Elapsed;
            bool pasting = _terminal.InPaste || _terminal.KeyAvailable || now - _lastKey < PasteGap;
            _lastKey = now;
            try
            {
                HandleKey(key, pasting);
            }
            catch (Exception e)
            {
                try
                {
                    ShowHint($"input error: {e.Message}");
                }
                catch (Exception)
                {
                }
            }
        }
    }

    public void Tick()
    {
        try
        {
            Redraw();
        }
        catch (Exception)
        {
        }
    }

    private void Redraw()
    {
        (int Start, int End, string Slice, IReadOnlyList<string> Paths)? pendingPaste = null;
        lock (_sync)
        {
            if (!_started)
            {
                return;
            }

            bool hintExpired = _hint is not null && _clock.Elapsed > _hintUntil;
            if (hintExpired)
            {
                _hint = null;
            }
            if (_busy is not null || AgentsRunning)
            {
                _frame++;
            }
            if (!_attachingPaste && _pasteStart is not null && _clock.Elapsed - _lastKey > PasteSettle)
            {
                pendingPaste = TakePendingPasteLocked();
                if (pendingPaste is not null)
                {
                    _attachingPaste = true;
                }
            }
            if (_busy is not null || AgentsRunning || hintExpired || _terminal.Width != _drawnWidth)
            {
                Draw();
            }
            CheckResize();
        }
        if (pendingPaste is { } job)
        {
            try
            {
                var loaded = LoadPasteFiles(job.Paths);
                lock (_sync)
                {
                    if (_started && ApplyPasteLocked(job.Start, job.End, job.Slice, loaded))
                    {
                        Draw();
                    }
                }
            }
            finally
            {
                lock (_sync)
                {
                    _attachingPaste = false;
                }
            }
        }
    }

    private void CheckResize()
    {
        int width = _terminal.Width;
        if (width != _seenWidth)
        {
            _seenWidth = width;
            _seenAt = _clock.Elapsed;
            return;
        }
        if (width != _paintedWidth && _clock.Elapsed - _seenAt >= ResizeSettle)
        {
            _paintedWidth = width;
            Resized?.Invoke();
        }
    }

    public void Repaint(Action writeAll)
    {
        lock (_sync)
        {
            if (!_started)
            {
                writeAll();
                return;
            }
            Write("\e[?2026h\e[?25l\e[2J\e[3J\e[H");
            _drawn = false;
            _drawnFrame = null;
            try
            {
                writeAll();
                Console.Out.Flush();
                Draw();
            }
            finally
            {
                Write("\e[?2026l");
            }
        }
    }

    private void Handle(ConsoleKeyInfo key, bool pasting)
    {
        var action = KeyMap.Map(key);
        if (pasting && action == EditorAction.Submit)
        {
            action = EditorAction.NewLine;
        }
        if (pasting && action == EditorAction.Complete)
        {
            _buffer.Insert("\t", merge: _pasted);
            return;
        }

        if (!pasting && _agents.Count > 0 && StopAgentKey(key) is { } agent && _agentNumbers.Contains(agent))
        {
            StopAgent?.Invoke(agent);
            _hint = $"Stopped sub-agent {agent}";
            _hintUntil = _clock.Elapsed + HintTime;
            return;
        }

        if (!pasting && _agents.Count > 0 && OpenAgentLogKey(key) is { } logged && _agentNumbers.Contains(logged))
        {
            OpenAgentLog?.Invoke(logged);
            _hint = $"Opening the log of sub-agent {logged}";
            _hintUntil = _clock.Elapsed + HintTime;
            return;
        }

        if (_confirm is not null)
        {
            if (!pasting)
            {
                HandleConfirm(key, action);
            }
            return;
        }

        if (_choice is not null)
        {
            if (!pasting)
            {
                HandleChoice(key, action);
            }
            return;
        }

        if (_help)
        {
            _help = false;
            if (action == EditorAction.Escape || (action == EditorAction.Insert && key.KeyChar == '?'))
            {
                return;
            }
        }

        if (_search is not null && HandleSearch(key, action))
        {
            return;
        }

        if (action != EditorAction.Cancel && action != EditorAction.EndOfInput)
        {
            _hint = null;
        }

        switch (action)
        {
            case EditorAction.Insert:
                if (key.KeyChar == '?' && _buffer.IsEmpty && !pasting && !Masked)
                {
                    _help = true;
                    return;
                }
                _buffer.Insert(key.KeyChar.ToString(), merge: pasting ? _pasted : !char.IsWhiteSpace(key.KeyChar));
                Edited();
                break;
            case EditorAction.Submit:
                if (MenuVisible)
                {
                    Accept(submit: true);
                }
                else if (_buffer.Cursor == _buffer.Length && _buffer.Text.EndsWith('\\'))
                {
                    _buffer.Backspace();
                    _buffer.Insert("\n");
                }
                else
                {
                    Submit();
                }
                break;
            case EditorAction.NewLine:
                _buffer.Insert("\n", merge: pasting && _pasted);
                Edited();
                break;
            case EditorAction.Backspace:
                _buffer.Backspace();
                Edited();
                break;
            case EditorAction.Delete:
                _buffer.Delete();
                Edited();
                break;
            case EditorAction.Left:
                _buffer.Left();
                break;
            case EditorAction.Right:
                _buffer.Right();
                break;
            case EditorAction.WordLeft:
                _buffer.WordLeft();
                break;
            case EditorAction.WordRight:
                _buffer.WordRight();
                break;
            case EditorAction.LineStart:
                _buffer.LineStart();
                break;
            case EditorAction.LineEnd:
                _buffer.LineEnd();
                break;
            case EditorAction.DeleteWordBefore:
                _buffer.DeleteWordBefore();
                Edited();
                break;
            case EditorAction.DeleteWordAfter:
                _buffer.DeleteWordAfter();
                Edited();
                break;
            case EditorAction.DeleteToLineStart:
                _buffer.DeleteToLineStart();
                Edited();
                break;
            case EditorAction.DeleteToLineEnd:
                _buffer.DeleteToLineEnd();
                Edited();
                break;
            case EditorAction.Up:
                if (MenuVisible)
                {
                    _selected = (_selected - 1 + _menu!.Items.Count) % _menu.Items.Count;
                    _picked = true;
                }
                else if (!_buffer.Up() && _history.Previous(_buffer.Text) is { } previous)
                {
                    _buffer.Set(previous);
                    _menuDismissed = true;
                }
                break;
            case EditorAction.Down:
                if (MenuVisible)
                {
                    _selected = (_selected + 1) % _menu!.Items.Count;
                    _picked = true;
                }
                else if (!_buffer.Down() && _history.Next() is { } next)
                {
                    _buffer.Set(next);
                    _menuDismissed = true;
                }
                break;
            case EditorAction.Complete:
                if (MenuVisible)
                {
                    Accept(submit: false);
                }
                break;
            case EditorAction.CycleMode:
                CycleMode?.Invoke();
                break;
            case EditorAction.Escape:
                HandleEscape();
                break;
            case EditorAction.Cancel:
                HandleCancel();
                break;
            case EditorAction.EndOfInput:
                HandleEndOfInput();
                break;
            case EditorAction.HistorySearch:
                _search = "";
                _searchIndex = -1;
                _searchOriginal = _buffer.Text;
                break;
            case EditorAction.ClearScreen:
                Write("\e[2J\e[3J\e[H");
                _drawn = false;
                break;
            case EditorAction.PasteImage:
                StartImagePaste();
                break;
            case EditorAction.Undo:
                _buffer.Undo();
                Edited();
                break;
            case EditorAction.ClosePin:
                ClosePin();
                break;
            case EditorAction.TogglePin:
                if (_pin is null)
                {
                    _pinExpanded = false;
                    ExpandLast?.Invoke();
                }
                else
                {
                    _pinExpanded = !_pinExpanded;
                }
                break;
        }
    }

    private bool MenuVisible => _menu is { Items.Count: > 0 } && !_menuDismissed;

    private void Edited()
    {
        _menuDismissed = false;
        _history.ResetPosition();
    }

    private void UpdateMenu(bool pasting)
    {
        var previous = _menu;
        _menu = _completer is null || pasting || _confirm is not null || _choice is not null || _search is not null || Masked
            ? null
            : _completer.Complete(_buffer.TextBeforeCursor());
        if (_menu is null || previous is null || previous.ReplaceStart != _menu.ReplaceStart || previous.Typed != _menu.Typed)
        {
            _selected = 0;
            _picked = false;
        }
        if (_menu is not null)
        {
            _selected = Math.Clamp(_selected, 0, _menu.Items.Count - 1);
        }
    }

    private void Accept(bool submit)
    {
        var menu = _menu!;
        var item = menu.Items[_selected];
        var typed = _buffer.TextBeforeCursor();

        if (menu.InsertOnly)
        {
            if (submit && !_picked)
            {
                Submit();
                return;
            }
            _buffer.Replace(menu.ReplaceStart, item.Value.EndsWith('/') ? item.Value : item.Value + " ");
            return;
        }

        if (menu.Command is null)
        {
            var name = item.Value.TrimStart('/');
            var spec = _completer?.Find(name);
            bool takesValue = spec?.Values is not null;
            if (submit && typed.Equals(item.Value, StringComparison.OrdinalIgnoreCase))
            {
                Submit();
                return;
            }

            _buffer.Replace(menu.ReplaceStart, item.Value + (takesValue ? " " : ""));
            if (submit && !takesValue)
            {
                Submit();
            }
            return;
        }

        if (item.Continues)
        {
            _buffer.Replace(menu.ReplaceStart, item.Value + " ");
            return;
        }

        if (submit && menu.Command.TypedValueIsValid && !_picked)
        {
            Submit();
            return;
        }

        _buffer.Replace(menu.ReplaceStart, item.Value);
        if (submit)
        {
            Submit();
        }
    }

    private (int Start, int End, string Slice, IReadOnlyList<string> Paths)? TakePendingPasteLocked()
    {
        if (_pasteStart is not { } start)
        {
            return null;
        }
        _pasteStart = null;
        int end = _buffer.Cursor;
        if (start > end || end > _buffer.Length)
        {
            return null;
        }
        string slice = _buffer.Text[start..end];
        if (FileAttachments.PathsIn(slice) is not { } paths)
        {
            return null;
        }
        return (start, end, slice, paths);
    }

    private (List<(string Path, string Text)>? Files, string? Error) LoadPasteFiles(IReadOnlyList<string> paths)
    {
        var loaded = new List<(string Path, string Text)>(paths.Count);
        foreach (var path in paths)
        {
            var (text, error) = _files.ReadIfAllowed(path);
            if (text is null)
            {
                return (null, error);
            }
            loaded.Add((path, text));
        }
        return (loaded, null);
    }

    private bool ApplyPasteLocked(int start, int end, string slice, (List<(string Path, string Text)>? Files, string? Error) result)
    {
        if (result.Files is null)
        {
            _hint = result.Error;
            _hintUntil = _clock.Elapsed + HintTime;
            return true;
        }
        string current = _buffer.Text;
        if (start < 0 || end > current.Length || !current.AsSpan(start, end - start).SequenceEqual(slice))
        {
            return false;
        }
        var tokens = new List<string>(result.Files.Count);
        foreach (var (path, text) in result.Files)
        {
            tokens.Add(_files.Register(path, text));
        }
        _buffer.ReplaceRange(start, end, string.Join(" ", tokens) + " ");
        _hint = $"📎 {tokens.Count} {(tokens.Count == 1 ? "file" : "files")} attached";
        _hintUntil = _clock.Elapsed + HintTime;
        return true;
    }

    private void PruneAttachments()
    {
        _files.Prune(_queued.Append(_buffer.Text));
    }

    private void Submit()
    {
        var text = _buffer.Text.TrimEnd('\n', '\r');
        _buffer.Clear();
        _buffer.ClearUndo();
        _menu = null;
        _menuDismissed = false;
        if (_afterSecret && _read is null)
        {
            _hint = "Wait for the next question. That input was dropped.";
            _hintUntil = _clock.Elapsed + HintTime;
            return;
        }
        if (Masked)
        {
            var answer = _read!;
            _read = null;
            _answer = null;
            _secret = false;
            _afterSecret = true;
            answer.TrySetResult(text.Trim());
            return;
        }
        if (text.Length <= MaxInjectedHistoryChars)
        {
            _history.Add(text);
        }
        if (!string.IsNullOrWhiteSpace(text))
        {
            ClosePin();
        }

        if (_read is { } read)
        {
            _read = null;
            var expanded = _files.Expand(text);
            PruneAttachments();
            read.TrySetResult(expanded);
            return;
        }
        if (!string.IsNullOrWhiteSpace(text))
        {
            _queued.Add(text);
        }
        PruneAttachments();
    }

    private void HandleConfirm(ConsoleKeyInfo key, EditorAction action)
    {
        ConfirmAnswer? answer = null;
        switch (action)
        {
            case EditorAction.Submit:
                answer = ConfirmAnswers.Parse(_confirmTyped);
                break;
            case EditorAction.Escape:
            case EditorAction.Cancel:
                answer = ConfirmAnswer.No;
                break;
            case EditorAction.Backspace:
                _confirmTyped = _confirmTyped.Length > 0 ? _confirmTyped[..^1] : "";
                break;
            case EditorAction.Insert:
                if (_confirmTyped.Length < 10)
                {
                    _confirmTyped += key.KeyChar;
                }
                break;
        }
        if (answer is null)
        {
            return;
        }

        var confirm = _confirm!;
        _confirm = null;
        confirm.TrySetResult(answer.Value);
    }

    private void HandleChoice(ConsoleKeyInfo key, EditorAction action)
    {
        var choice = _choice!;
        int count = choice.Options.Count;
        int rows = count + 1;
        switch (action)
        {
            case EditorAction.Up:
                choice.Selected = (choice.Selected - 1 + rows) % rows;
                break;
            case EditorAction.Down:
                choice.Selected = (choice.Selected + 1) % rows;
                break;
            case EditorAction.Escape:
            case EditorAction.Cancel:
                FinishChoice(null);
                break;
            case EditorAction.Submit:
                if (choice.Selected == count)
                {
                    StartCustomAnswer();
                }
                else if (choice.Multi)
                {
                    var picked = choice.Toggled.Count > 0 ? choice.Toggled.Order() : Enumerable.Repeat(choice.Selected, 1);
                    FinishChoice(string.Join(",", picked.Select(i => i + 1)));
                }
                else
                {
                    FinishChoice((choice.Selected + 1).ToString());
                }
                break;
            case EditorAction.Insert:
                if (key.KeyChar == ' ' && choice.Multi && choice.Selected < count)
                {
                    Toggle(choice, choice.Selected);
                }
                else if (key.KeyChar is >= '1' and <= '9' && key.KeyChar - '1' < rows)
                {
                    int index = key.KeyChar - '1';
                    choice.Selected = index;
                    if (index == count)
                    {
                        StartCustomAnswer();
                    }
                    else if (choice.Multi)
                    {
                        Toggle(choice, index);
                    }
                    else
                    {
                        FinishChoice((index + 1).ToString());
                    }
                }
                break;
        }
    }

    private static void Toggle(ChoiceModel choice, int index)
    {
        if (!choice.Toggled.Remove(index))
        {
            choice.Toggled.Add(index);
        }
    }

    private void FinishChoice(string? answer)
    {
        var done = _choiceDone!;
        _choice = null;
        _choiceDone = null;
        done.TrySetResult(answer);
    }

    private void StartCustomAnswer()
    {
        var done = _choiceDone!;
        _choice = null;
        _choiceDone = null;
        _secret = false;
        _read = done;
        _answer = done;
        _hint = "Type your answer · Enter sends · Esc skips";
        _hintUntil = _clock.Elapsed + TimeSpan.FromMinutes(10);
    }

    private bool HandleSearch(ConsoleKeyInfo key, EditorAction action)
    {
        switch (action)
        {
            case EditorAction.Insert:
                _search += key.KeyChar;
                FindSearch(_history.Entries.Count);
                return true;
            case EditorAction.Backspace:
                if (_search!.Length > 0)
                {
                    _search = _search[..^1];
                }
                FindSearch(_history.Entries.Count);
                return true;
            case EditorAction.HistorySearch:
                FindSearch(_searchIndex < 0 ? _history.Entries.Count : _searchIndex);
                return true;
            case EditorAction.Escape:
            case EditorAction.Cancel:
                _buffer.Set(_searchOriginal);
                _search = null;
                return true;
            case EditorAction.Submit:
                _search = null;
                _menuDismissed = true;
                return true;
            default:
                _search = null;
                return false;
        }
    }

    private void FindSearch(int before)
    {
        int found = _history.Search(_search!, before);
        if (found >= 0)
        {
            _searchIndex = found;
            _buffer.Set(_history.Entries[found]);
        }
        else if (_search!.Length == 0)
        {
            _searchIndex = -1;
            _buffer.Set(_searchOriginal);
        }
    }

    private bool SearchMiss => _search is { Length: > 0 } && (_searchIndex < 0 || !_history.Entries[_searchIndex].Contains(_search, StringComparison.OrdinalIgnoreCase));

    private void HandleEscape()
    {
        var now = _clock.Elapsed;
        if (MenuVisible)
        {
            _menuDismissed = true;
        }
        else if (Answering)
        {
            SkipAnswer();
        }
        else if (_busy is not null && _read is null)
        {
            if (now < _stopArmedUntil)
            {
                _interruptRequested = true;
                _stopArmedUntil = TimeSpan.FromHours(-1);
            }
            else
            {
                _hint = "Press Esc again to stop";
                _hintUntil = now + EscapeToStop;
                _stopArmedUntil = now + EscapeToStop;
            }
        }
        else if (now - _lastEscape < DoubleEscape && !_buffer.IsEmpty)
        {
            _buffer.Clear();
            Edited();
        }
        _lastEscape = now;
    }

    private void HandleCancel()
    {
        var now = _clock.Elapsed;
        if (_busy is not null && _read is null)
        {
            _interruptRequested = true;
        }
        else if (!_buffer.IsEmpty)
        {
            _buffer.Clear();
            Edited();
        }
        else if (Answering)
        {
            SkipAnswer();
        }
        else if (now - _lastCancel < DoublePress)
        {
            Quit();
        }
        else
        {
            _hint = "Press Ctrl+C again to quit";
            _hintUntil = now + DoublePress;
            _lastCancel = now;
        }
    }

    private void HandleEndOfInput()
    {
        var now = _clock.Elapsed;
        if (!_buffer.IsEmpty)
        {
            _buffer.Delete();
            Edited();
            return;
        }
        if (now - _lastEndOfInput < DoublePress)
        {
            Quit();
        }
        else
        {
            _hint = "Press Ctrl+D again to quit";
            _hintUntil = now + DoublePress;
        }
        _lastEndOfInput = now;
    }

    private bool Answering => _read is not null && _read == _answer;
    private bool Masked => (_secret && Answering) || _afterSecret;

    private void EndAfterSecret()
    {
        if (!_afterSecret)
        {
            return;
        }
        _afterSecret = false;
        _buffer.Clear();
        _buffer.ClearUndo();
    }

    private void SkipAnswer()
    {
        var read = _read!;
        _read = null;
        _answer = null;
        _secret = false;
        _buffer.Clear();
        _buffer.ClearUndo();
        Edited();
        read.TrySetResult("");
    }

    private void Quit()
    {
        if (!Answering && _read is { } read)
        {
            _read = null;
            read.TrySetResult(null);
        }
        else
        {
            _interruptRequested = true;
            _queued.Clear();
            _queued.Add("/exit");
        }
    }

    private void StartImagePaste()
    {
        _hint = "reading the clipboard…";
        _hintUntil = _clock.Elapsed + HintTime;
        if (_readingClipboard)
        {
            return;
        }
        _readingClipboard = true;
        Task.Run(() =>
        {
            string? path = null;
            string? error = null;
            try
            {
                (path, error) = PasteImage();
            }
            catch (Exception e)
            {
                error = $"could not read the clipboard: {e.Message}";
            }
            lock (_sync)
            {
                _readingClipboard = false;
                if (path is not null)
                {
                    _buffer.Insert(ClipboardImage.ForInput(path));
                    Edited();
                    _hint = $"📎 {Path.GetFileName(path)}";
                }
                else
                {
                    _hint = error ?? "no image in the clipboard";
                }
                _hintUntil = _clock.Elapsed + HintTime;
                Draw();
            }
        });
    }

    private FooterModel Model()
    {
        var status = _status();
        string? busy = null;
        if (_busy is not null)
        {
            var seconds = (int)(_clock.Elapsed - _busySince).TotalSeconds;
            busy = $"{_busy}…{(seconds > 0 ? $" {seconds} s" : "")} · esc twice to stop";
        }
        return new FooterModel
        {
            PromptColor = status.PromptColor,
            Text = Masked ? new string('•', _buffer.Text.Length) : _buffer.Text,
            Cursor = _buffer.Cursor,
            Busy = _confirm is null && _choice is null ? busy : null,
            Frame = _frame,
            Queued = _queued,
            Pin = _pin,
            PinExpanded = _pinExpanded,
            Search = _search,
            SearchMiss = SearchMiss,
            Confirm = _confirm is null ? null : _confirmQuestion,
            ConfirmTyped = _confirmTyped,
            ConfirmColor = _confirmColor,
            Menu = MenuVisible ? _menu : null,
            Selected = _selected,
            Help = _help,
            Hint = _hint,
            Status = status.Parts,
            RuleTitle = status.Title,
            RuleDetail = status.Detail,
            Choice = _choice,
            Activity = _activity,
            Agents = _agents
        };
    }

    private void Draw()
    {
        if (!_started)
        {
            return;
        }

        int width = _terminal.Width;
        var frame = FooterView.Render(Model(), width, _terminal.Height);
        if (_drawn && _drawnFrame is not null && width == _drawnWidth && width >= FooterView.MinWidth && SameShape(_drawnFrame, frame))
        {
            var patch = PatchSequence(_drawnFrame, frame);
            if (patch.Length > 0)
            {
                Write(patch);
            }
            _drawnFrame = frame;
            return;
        }

        var output = new StringBuilder("\e[?2026h\e[?25l");
        output.Append(EraseSequence());
        output.Append(string.Join("\r\n", frame.Rows));
        int up = frame.Rows.Count - 1 - frame.CursorRow;
        if (up > 0)
        {
            output.Append($"\e[{up}A");
        }
        output.Append('\r');
        if (frame.CursorCol > 0)
        {
            output.Append($"\e[{frame.CursorCol}C");
        }
        output.Append("\e[?25h\e[?2026l");
        Write(output.ToString());

        _drawn = true;
        _drawnFrame = frame;
        _drawnWidth = width;
    }

    private static bool SameShape(FooterFrame drawn, FooterFrame frame)
    {
        return drawn.Rows.Count == frame.Rows.Count;
    }

    public static string PatchSequence(FooterFrame drawn, FooterFrame frame)
    {
        var output = new StringBuilder();
        int row = drawn.CursorRow;
        for (int i = 0; i < frame.Rows.Count; i++)
        {
            if (frame.Rows[i] == drawn.Rows[i])
            {
                continue;
            }

            if (i < row)
            {
                output.Append($"\e[{row - i}A");
            }
            else if (i > row)
            {
                output.Append($"\e[{i - row}B");
            }
            output.Append('\r').Append(frame.Rows[i]).Append("\e[K");
            row = i;
        }
        if (output.Length == 0 && drawn.CursorRow == frame.CursorRow && drawn.CursorCol == frame.CursorCol)
        {
            return "";
        }

        if (row < frame.CursorRow)
        {
            output.Append($"\e[{frame.CursorRow - row}B");
        }
        else if (row > frame.CursorRow)
        {
            output.Append($"\e[{row - frame.CursorRow}A");
        }
        output.Append('\r');
        if (frame.CursorCol > 0)
        {
            output.Append($"\e[{frame.CursorCol}C");
        }
        return "\e[?2026h" + output + "\e[?2026l";
    }

    private string EraseSequence()
    {
        if (!_drawn || _drawnFrame is null)
        {
            return "";
        }

        _drawn = false;
        int up = RowsAboveCursor(_drawnFrame, _drawnWidth, _terminal.Width);
        return "\r" + (up > 0 ? $"\e[{up}A" : "") + "\e[J";
    }

    public static int RowsAboveCursor(FooterFrame frame, int drawnWidth, int width)
    {
        width = Math.Max(width, 1);
        int effectiveDrawn = Math.Max(drawnWidth, FooterView.MinWidth);
        if (width >= effectiveDrawn)
        {
            return frame.CursorRow;
        }

        int rows = 0;
        for (int i = 0; i < frame.CursorRow; i++)
        {
            rows += Math.Max(1, (frame.Widths[i] + width - 1) / width);
        }
        return rows + frame.CursorCol / width;
    }

    private void Write(string text)
    {
        _terminal.Write(text);
    }
}
