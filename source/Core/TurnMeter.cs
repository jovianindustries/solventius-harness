using System.Globalization;

namespace SolventiusHarness.Core;

public record TurnMetrics(int Steps, int Calls, int CallSteps, int MaxCalls, TimeSpan Model, TimeSpan Tools, TimeSpan Check, string ByTool = "")
{
    public List<string> StatsParts()
    {
        var parts = new List<string> { Count(Steps, "step", "steps") };
        if (Calls > 0)
        {
            parts.Add(Count(Calls, "tool", "tools"));
        }
        parts.Add($"model {Seconds(Model)}");
        if (Calls > 0)
        {
            parts.Add($"tool time {Seconds(Tools)}");
        }
        if (Check > TimeSpan.Zero)
        {
            parts.Add($"check {Seconds(Check)}");
        }
        return parts;
    }

    public string LogLine()
    {
        var inv = CultureInfo.InvariantCulture;
        string perStep = CallSteps > 0 ? ((double)Calls / CallSteps).ToString("0.0", inv) : "0";
        return $"turn: {Count(Steps, "step", "steps")}, {Count(Calls, "tool call", "tool calls")} ({perStep} per tool step, max {MaxCalls}), model {Seconds(Model)}, tools {Seconds(Tools)}, check {Seconds(Check)}{(ByTool.Length > 0 ? $", by tool: {ByTool}" : "")}";
    }

    private static string Count(int n, string one, string many)
    {
        return $"{n} {(n == 1 ? one : many)}";
    }

    internal static string Seconds(TimeSpan time)
    {
        return $"{time.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture)} s";
    }
}

public class TurnMeter
{
    private int _steps;
    private int _calls;
    private int _callSteps;
    private int _maxCalls;
    private TimeSpan _model;
    private TimeSpan _tools;
    private TimeSpan _check;
    private readonly Dictionary<string, (int Count, TimeSpan Time)> _byTool = [];

    public void Reset()
    {
        _steps = 0;
        _calls = 0;
        _callSteps = 0;
        _maxCalls = 0;
        _model = TimeSpan.Zero;
        _tools = TimeSpan.Zero;
        _check = TimeSpan.Zero;
        _byTool.Clear();
    }

    public void AddStep(TimeSpan elapsed)
    {
        _steps++;
        _model += elapsed;
    }

    public void AddCalls(int count)
    {
        if (count <= 0)
        {
            return;
        }
        _calls += count;
        _callSteps++;
        _maxCalls = Math.Max(_maxCalls, count);
    }

    public void AddTool(string name, TimeSpan elapsed)
    {
        _tools += elapsed;
        (int count, TimeSpan time) = _byTool.GetValueOrDefault(name);
        _byTool[name] = (count + 1, time + elapsed);
    }

    public void AddCheck(TimeSpan elapsed)
    {
        _check += elapsed;
    }

    public TurnMetrics Result()
    {
        string byTool = string.Join(", ", _byTool.OrderByDescending(t => t.Value.Time).ThenBy(t => t.Key, StringComparer.Ordinal)
            .Select(t => $"{t.Key} {t.Value.Count}× {TurnMetrics.Seconds(t.Value.Time)}"));
        return new TurnMetrics(_steps, _calls, _callSteps, _maxCalls, _model, _tools, _check, byTool);
    }
}
