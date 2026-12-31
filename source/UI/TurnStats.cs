using System.Diagnostics;
using System.Globalization;

using SolventiusHarness.Core;

namespace SolventiusHarness.UI
{
    public class TurnStats
    {
        private readonly Stopwatch _clock = new();
        private int _tools;
        private long _predictedN;
        private double _predictedMs;
        private double _promptMs;
        private double? _ttftMs;
        private long _draftN;
        private long _draftAccepted;
        private Timings? _lastTimings;
        private int _contextSize;
        private TurnMetrics? _metrics;

        public bool ShowDetails { get; set; } = AppVersion.IsDev;
        public bool InTurn { get; private set; }
        public (string Text, int? Percent)? LastContext { get; private set; }
        public (int Used, int Size)? LastContextTokens { get; private set; }
        public int? LastCachePercent { get; private set; }

        public void Begin()
        {
            InTurn = true;
            _clock.Restart();
            _tools = 0;
            _predictedN = 0;
            _predictedMs = 0;
            _promptMs = 0;
            _ttftMs = null;
            _draftN = 0;
            _draftAccepted = 0;
            _lastTimings = null;
            _metrics = null;
        }

        public void AddTool()
        {
            _tools++;
        }

        public void SetMetrics(TurnMetrics metrics)
        {
            _metrics = metrics;
        }

        public void Add(Timings? timings, int contextSize)
        {
            if (timings == null)
            {
                return;
            }

            if (timings.PromptMs is > 0)
            {
                _promptMs += timings.PromptMs.Value;
            }
            if (timings.TtftMs is >= 0)
            {
                _ttftMs = (_ttftMs ?? 0) + timings.TtftMs.Value;
            }
            if (timings.PredictedN is { } n && timings.PredictedMs is { } ms)
            {
                _predictedN += n;
                _predictedMs += ms;
            }
            if (timings.DraftN is > 0 && timings.DraftNAccepted is { } accepted)
            {
                _draftN += timings.DraftN.Value;
                _draftAccepted += accepted;
            }
            if (timings.PromptN is null && timings.CacheN is null && timings.PredictedN is null)
            {
                return;
            }

            _lastTimings = timings;
            _contextSize = contextSize;
            LastContext = Context(timings, contextSize);
            LastContextTokens = contextSize > 0 ? ((timings.PromptN ?? 0) + (timings.CacheN ?? 0) + (timings.PredictedN ?? 0), contextSize) : null;
            LastCachePercent = CachePercent(timings);
        }

        public void SetContext(int used, int contextSize)
        {
            LastContext = contextSize > 0 ? Context(used, contextSize) : null;
            LastContextTokens = contextSize > 0 ? (used, contextSize) : null;
            LastCachePercent = null;
        }

        public List<string>? End(Func<string, int?, string> context)
        {
            if (!InTurn)
            {
                return null;
            }

            InTurn = false;
            var inv = CultureInfo.InvariantCulture;
            var parts = new List<string> { $"{_clock.Elapsed.TotalSeconds.ToString("0.0", inv)} s" };
            if (_metrics != null && ShowDetails)
            {
                parts.AddRange(_metrics.StatsParts());
            }
            else if (_tools > 0)
            {
                parts.Add($"{_tools} {(_tools == 1 ? "tool" : "tools")}");
            }
            if (_promptMs > 0)
            {
                parts.Add($"prefill {FormatMs(_promptMs)}");
            }
            else if (_ttftMs is > 0)
            {
                parts.Add($"ttft {FormatMs(_ttftMs.Value)}");
            }
            if (_predictedMs > 0)
            {
                parts.Add($"{Math.Ceiling(_predictedN * 1000 / _predictedMs).ToString(inv)} tok/s");
            }
            if (_lastTimings != null)
            {
                parts.Add($"prompt {_lastTimings.PromptN ?? 0}");
                var cachePercent = CachePercent(_lastTimings);
                parts.Add(cachePercent is > 0 ? $"cached {_lastTimings.CacheN ?? 0} ({cachePercent}%)" : $"cached {_lastTimings.CacheN ?? 0}");
                var (text, percent) = Context(_lastTimings, _contextSize);
                parts.Add(context(text, percent));
            }
            if (_draftN > 0)
            {
                parts.Add($"draft {Math.Round(100.0 * _draftAccepted / _draftN).ToString(inv)}%");
            }
            return parts;
        }

        public static int? CachePercent(Timings timings)
        {
            int total = (timings.PromptN ?? 0) + (timings.CacheN ?? 0);
            return total > 0 ? (int)Math.Round(100.0 * (timings.CacheN ?? 0) / total) : null;
        }

        public static string FormatMs(double ms)
        {
            var inv = CultureInfo.InvariantCulture;
            return Math.Round(ms) < 1000 ? $"{Math.Round(ms).ToString(inv)} ms" : $"{(ms / 1000.0).ToString("0.0", inv)} s";
        }

        public static (string Text, int? Percent) Context(Timings timings, int contextSize)
        {
            return Context((timings.PromptN ?? 0) + (timings.CacheN ?? 0) + (timings.PredictedN ?? 0), contextSize);
        }

        public static (string Text, int? Percent) Context(int used, int contextSize)
        {
            var inv = CultureInfo.InvariantCulture;
            if (contextSize <= 0)
            {
                return ($"context {used.ToString("N0", inv)}", null);
            }

            var percent = (int)Math.Round(100.0 * used / contextSize);
            return ($"context {used.ToString("N0", inv)} / {contextSize.ToString("N0", inv)} ({percent}%)", percent);
        }
    }
}
