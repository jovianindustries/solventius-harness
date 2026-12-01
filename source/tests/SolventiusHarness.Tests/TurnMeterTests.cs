using SolventiusHarness.Core;

namespace SolventiusHarness.Tests;

public class TurnMeterTests
{
    [Fact]
    public void Result_sums_steps_calls_and_times()
    {
        var meter = new TurnMeter();
        meter.AddStep(TimeSpan.FromSeconds(2));
        meter.AddCalls(3);
        meter.AddTool("read_file", TimeSpan.FromMilliseconds(300));
        meter.AddCheck(TimeSpan.FromMilliseconds(500));
        meter.AddStep(TimeSpan.FromSeconds(1));
        meter.AddCalls(1);
        meter.AddStep(TimeSpan.FromSeconds(4));

        var result = meter.Result();

        Assert.Equal(new TurnMetrics(3, 4, 2, 3, TimeSpan.FromSeconds(7), TimeSpan.FromMilliseconds(300), TimeSpan.FromMilliseconds(500), "read_file 1× 0.3 s"), result);
    }

    [Fact]
    public void Zero_calls_do_not_count_as_a_tool_step()
    {
        var meter = new TurnMeter();
        meter.AddCalls(0);

        Assert.Equal(0, meter.Result().CallSteps);
    }

    [Fact]
    public void Reset_clears_everything()
    {
        var meter = new TurnMeter();
        meter.AddStep(TimeSpan.FromSeconds(1));
        meter.AddCalls(2);
        meter.AddTool("grep", TimeSpan.FromSeconds(1));
        meter.AddCheck(TimeSpan.FromSeconds(1));

        meter.Reset();

        Assert.Equal(new TurnMetrics(0, 0, 0, 0, TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero), meter.Result());
    }

    [Fact]
    public void Stats_parts_show_steps_tools_and_times()
    {
        var metrics = new TurnMetrics(4, 7, 3, 3, TimeSpan.FromSeconds(10.12), TimeSpan.FromSeconds(0.84), TimeSpan.FromSeconds(0.3));

        Assert.Equal(["4 steps", "7 tools", "model 10.1 s", "tool time 0.8 s", "check 0.3 s"], metrics.StatsParts());
    }

    [Fact]
    public void Stats_parts_without_tools_or_check_show_only_steps_and_model()
    {
        var metrics = new TurnMetrics(1, 0, 0, 0, TimeSpan.FromSeconds(2), TimeSpan.Zero, TimeSpan.Zero);

        Assert.Equal(["1 step", "model 2.0 s"], metrics.StatsParts());
    }

    [Fact]
    public void Stats_parts_use_singular_for_one_tool()
    {
        var metrics = new TurnMetrics(2, 1, 1, 1, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(0.1), TimeSpan.Zero);

        Assert.Contains("1 tool", metrics.StatsParts());
    }

    [Fact]
    public void Log_line_has_calls_per_tool_step_and_all_times()
    {
        var metrics = new TurnMetrics(4, 7, 3, 3, TimeSpan.FromSeconds(10.12), TimeSpan.FromSeconds(0.84), TimeSpan.Zero);

        Assert.Equal("turn: 4 steps, 7 tool calls (2.3 per tool step, max 3), model 10.1 s, tools 0.8 s, check 0.0 s", metrics.LogLine());
    }

    [Fact]
    public void Log_line_without_tool_calls_has_zero_per_step()
    {
        var metrics = new TurnMetrics(1, 0, 0, 0, TimeSpan.FromSeconds(1), TimeSpan.Zero, TimeSpan.Zero);

        Assert.Equal("turn: 1 step, 0 tool calls (0 per tool step, max 0), model 1.0 s, tools 0.0 s, check 0.0 s", metrics.LogLine());
    }

    [Fact]
    public void By_tool_sums_per_tool_and_sorts_by_time()
    {
        var meter = new TurnMeter();
        meter.AddTool("read_file", TimeSpan.FromSeconds(0.1));
        meter.AddTool("run_shell", TimeSpan.FromSeconds(12));
        meter.AddTool("read_file", TimeSpan.FromSeconds(0.2));
        meter.AddTool("grep", TimeSpan.FromSeconds(0.3));

        Assert.Equal("run_shell 1× 12.0 s, grep 1× 0.3 s, read_file 2× 0.3 s", meter.Result().ByTool);
    }

    [Fact]
    public void Log_line_ends_with_the_tools_when_there_are_any()
    {
        var metrics = new TurnMetrics(2, 2, 1, 2, TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(12.3), TimeSpan.Zero, "run_shell 1× 12.0 s, grep 1× 0.3 s");

        Assert.Equal("turn: 2 steps, 2 tool calls (2.0 per tool step, max 2), model 3.0 s, tools 12.3 s, check 0.0 s, by tool: run_shell 1× 12.0 s, grep 1× 0.3 s", metrics.LogLine());
    }
}
