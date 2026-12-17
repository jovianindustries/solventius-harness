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
    }
}
