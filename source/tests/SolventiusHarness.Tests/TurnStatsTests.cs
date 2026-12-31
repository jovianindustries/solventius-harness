using SolventiusHarness.Core;
using SolventiusHarness.UI;

namespace SolventiusHarness.Tests;

public class TurnStatsTests
{
    [Fact]
    public void End_without_a_turn_returns_nothing()
    {
        Assert.Null(new TurnStats().End((text, _) => text));
    }

    [Fact]
    public void End_closes_the_turn_once()
    {
        var stats = new TurnStats();
        stats.Begin();

        Assert.NotNull(stats.End((text, _) => text));
        Assert.False(stats.InTurn);
        Assert.Null(stats.End((text, _) => text));
    }

    [Fact]
    public void Begin_resets_the_previous_turn()
    {
        var stats = new TurnStats();
        stats.Begin();
        stats.AddTool();
        stats.Add(new Timings { PromptN = 1, CacheN = 0, PredictedN = 10, PredictedMs = 1000, DraftN = 2, DraftNAccepted = 1 }, 100);
        stats.End((text, _) => text);

        stats.Begin();
        var parts = stats.End((text, _) => text)!;

        Assert.Single(parts);
        Assert.EndsWith(" s", parts[0]);
    }

    [Fact]
    public void Metrics_replace_the_tool_count()
    {
        var stats = new TurnStats { ShowDetails = true };
        stats.Begin();
        stats.AddTool();
        stats.SetMetrics(new TurnMetrics(2, 1, 1, 1, TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(0.5), TimeSpan.Zero));

        var parts = stats.End((text, _) => text)!;

        Assert.Equal(["2 steps", "1 tool", "model 3.0 s", "tool time 0.5 s"], parts.Skip(1));
    }

    [Fact]
    public void Without_details_metrics_are_hidden_and_the_tool_count_stays()
    {
        var stats = new TurnStats { ShowDetails = false };
        stats.Begin();
        stats.AddTool();
        stats.AddTool();
        stats.SetMetrics(new TurnMetrics(2, 2, 1, 2, TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(0.5), TimeSpan.FromSeconds(1)));

        var parts = stats.End((text, _) => text)!;

        Assert.Equal(["2 tools"], parts.Skip(1));
    }

    [Theory]
    [InlineData("0.2.0", false)]
    [InlineData("0.2.0+abc1234", false)]
    [InlineData("0.2.0-dev", true)]
    [InlineData("0.2.1-dev.42+abc1234", true)]
    [InlineData("0.2.0+abc-def", false)]
    [InlineData("", false)]
    public void Dev_version_is_one_with_a_suffix_before_the_plus(string version, bool dev)
    {
        Assert.Equal(dev, AppVersion.IsDevVersion(version));
    }

    [Fact]
    public void Begin_drops_the_previous_metrics()
    {
        var stats = new TurnStats { ShowDetails = true };
        stats.Begin();
        stats.SetMetrics(new TurnMetrics(2, 1, 1, 1, TimeSpan.FromSeconds(3), TimeSpan.Zero, TimeSpan.Zero));
        stats.End((text, _) => text);

        stats.Begin();

        Assert.Single(stats.End((text, _) => text)!);
    }

    [Fact]
    public void Context_formatter_gets_the_percent()
    {
        var stats = new TurnStats();
        stats.Begin();
        stats.Add(new Timings { PromptN = 700, CacheN = 0, PredictedN = 0 }, 1000);
        int? seen = null;

        var parts = stats.End((text, percent) => { seen = percent; return text; })!;

        Assert.Equal(70, seen);
        Assert.Contains("context 700 / 1,000 (70%)", parts);
    }

    [Theory]
    [InlineData(0, "context 300", null)]
    [InlineData(-1, "context 300", null)]
    [InlineData(1000, "context 300 / 1,000 (30%)", 30)]
    public void Context_counts_prompt_cached_and_predicted(int size, string text, int? percent)
    {
        var result = TurnStats.Context(new Timings { PromptN = 100, CacheN = 150, PredictedN = 50 }, size);

        Assert.Equal((text, percent), result);
    }

    [Fact]
    public void Set_context_replaces_the_last_context_without_timings()
    {
        var stats = new TurnStats();
        stats.Add(new Timings { PromptN = 600, CacheN = 0, PredictedN = 100 }, 1000);

        stats.SetContext(250, 1000);

        Assert.Equal(("context 250 / 1,000 (25%)", 25), stats.LastContext);
        Assert.Equal((250, 1000), stats.LastContextTokens);
    }

    [Fact]
    public void Set_context_without_a_size_hides_the_context()
    {
        var stats = new TurnStats();
        stats.SetContext(250, 1000);

        stats.SetContext(250, 0);

        Assert.Null(stats.LastContext);
        Assert.Null(stats.LastContextTokens);
    }

    [Fact]
    public void Add_keeps_the_used_tokens_and_the_context_size()
    {
        var stats = new TurnStats();
        stats.Add(new Timings { PromptN = 600, CacheN = 50, PredictedN = 100 }, 1000);

        Assert.Equal((750, 1000), stats.LastContextTokens);
        Assert.Equal(8, stats.LastCachePercent);
    }

    [Fact]
    public void End_shows_prefill_time_and_cache_hit_percent_from_timings()
    {
        var stats = new TurnStats();
        stats.Begin();
        stats.Add(new Timings { PromptN = 50, CacheN = 950, PromptMs = 420, PredictedN = 20, PredictedMs = 1000, TtftMs = 500 }, 4096);

        var parts = stats.End((text, _) => text)!;

        Assert.Contains("prefill 420 ms", parts);
        Assert.DoesNotContain(parts, p => p.StartsWith("ttft "));
        Assert.Contains("cached 950 (95%)", parts);
    }

    [Fact]
    public void End_falls_back_to_streaming_ttft_when_prompt_ms_is_missing()
    {
        var stats = new TurnStats();
        stats.Begin();
        stats.Add(new Timings { PromptN = 100, CacheN = 900, TtftMs = 1250 }, 4096);

        var parts = stats.End((text, _) => text)!;

        Assert.Contains("ttft 1.3 s", parts);
        Assert.Contains("cached 900 (90%)", parts);
    }

    [Fact]
    public void Ttft_only_timings_do_not_overwrite_last_context_or_cache()
    {
        var stats = new TurnStats();
        stats.Begin();
        stats.Add(new Timings { PromptN = 100, CacheN = 900, PredictedN = 50 }, 4096);
        stats.Add(new Timings { TtftMs = 300 }, 4096);

        Assert.Equal((1050, 4096), stats.LastContextTokens);
        Assert.Equal(90, stats.LastCachePercent);
    }

    [Fact]
    public void Set_context_clears_last_cache_percent()
    {
        var stats = new TurnStats();
        stats.Add(new Timings { PromptN = 100, CacheN = 900, PredictedN = 50 }, 4096);

        stats.SetContext(250, 4096);

        Assert.Null(stats.LastCachePercent);
    }

    [Theory]
    [InlineData(0, "0 ms")]
    [InlineData(42.4, "42 ms")]
    [InlineData(999.4, "999 ms")]
    [InlineData(999.6, "1.0 s")]
    [InlineData(1000, "1.0 s")]
    [InlineData(1250, "1.3 s")]
    public void Format_ms_uses_ms_under_one_second_and_seconds_above(double ms, string expected)
    {
        Assert.Equal(expected, TurnStats.FormatMs(ms));
    }

    [Fact]
    public void Reply_stream_measures_first_token_latency()
    {
        long now = 1000;
        var stream = new ReplyStream(new FakeUi(), expandedReasoning: false, clock: () => now);
        Assert.Null(stream.FirstTokenMs);

        now = 1350;
        stream.Text("hi");

        Assert.Equal(350, stream.FirstTokenMs);
    }

    [Fact]
    public void Reply_stream_reset_start_excludes_retry_wait_from_ttft()
    {
        long now = 1000;
        var stream = new ReplyStream(new FakeUi(), expandedReasoning: false, clock: () => now);
        now = 6000;
        stream.ResetStart();
        now = 6250;
        stream.Text("hi");

        Assert.Equal(250, stream.FirstTokenMs);
    }
}
