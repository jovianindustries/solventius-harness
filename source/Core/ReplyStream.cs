using System.Globalization;
using System.Text;

using SolventiusHarness.Backend;
using SolventiusHarness.UI;

namespace SolventiusHarness.Core;

public sealed class ReplyStream(IUserInterface ui, bool expandedReasoning, Func<long>? clock = null) : IChatStream
{
    public const int IntervalMs = 50;

    private readonly Func<long> _clock = clock ?? (() => Environment.TickCount64);
    private long _start = (clock ?? (() => Environment.TickCount64))();
    private readonly StringBuilder _text = new();
    private readonly StringBuilder _reasoning = new();
    private int _tokens;
    private long _firstToken = -1;
    private long _lastDraw = long.MinValue;
    private bool _textPending;

    public bool ReasoningShown { get; private set; }
    public bool Received => _tokens > 0;
    public double? FirstTokenMs => _firstToken >= 0 ? Math.Max(0, _firstToken - _start) : null;

    public void ResetStart()
    {
        _start = _clock();
    }

    public void Reasoning(string delta)
    {
        Count();
        _reasoning.Append(delta);
        if (Due())
        {
            if (expandedReasoning)
            {
                ui.ShowReasoningStream(_reasoning.ToString());
            }
            else
            {
                ui.ShowReasoningProgress(LastLine(_reasoning.ToString()));
            }
            ui.ShowBusy($"Thinking · {Rate()}");
        }
    }

    public void Text(string delta)
    {
        Count();
        if (!ReasoningShown && _reasoning.Length > 0)
        {
            ui.ShowReasoning(_reasoning.ToString(), expandedReasoning);
            ReasoningShown = true;
        }
        _text.Append(delta);
        _textPending = true;
        if (Due())
        {
            DrawText();
        }
    }

    public void ToolCall(string name, int argumentChars)
    {
        Count();
        if (Due())
        {
            if (_textPending)
            {
                DrawText();
            }
            ui.ShowBusy($"Writing {name} · {Chars(argumentChars)}");
        }
    }

    public void Stop()
    {
        if (expandedReasoning && !ReasoningShown && _reasoning.Length > 0)
        {
            ui.ShowReasoning(_reasoning.ToString(), expandedReasoning);
            ReasoningShown = true;
        }
        if (_text.Length > 0)
        {
            if (_textPending)
            {
                ui.ShowReplyProgress(_text.ToString());
                _textPending = false;
            }
            ui.StopReplyProgress();
        }
    }

    private void DrawText()
    {
        _textPending = false;
        ui.ShowReplyProgress(_text.ToString());
        ui.ShowBusy($"Writing · {Rate()}");
    }

    private void Count()
    {
        _tokens++;
        if (_firstToken < 0)
        {
            _firstToken = _clock();
        }
    }

    private bool Due()
    {
        long now = _clock();
        if (_lastDraw != long.MinValue && now - _lastDraw < IntervalMs)
        {
            return false;
        }
        _lastDraw = now;
        return true;
    }

    private string Rate()
    {
        double seconds = (_clock() - _firstToken) / 1000.0;
        if (seconds < 0.5)
        {
            return $"{_tokens} tok";
        }
        return string.Create(CultureInfo.InvariantCulture, $"{_tokens / seconds:0} tok/s");
    }

    public static string Chars(int chars)
    {
        return chars < 1000 ? $"{chars} chars" : string.Create(CultureInfo.InvariantCulture, $"{chars / 1000.0:0.0}k chars");
    }

    public static string LastLine(string text)
    {
        string all = text.TrimEnd();
        int newline = all.LastIndexOf('\n');
        return newline < 0 ? all : all[(newline + 1)..];
    }
}
