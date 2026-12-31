using SolventiusHarness.Core;
using SolventiusHarness.Tools;
using SolventiusHarness.UI;

namespace SolventiusHarness.Tests;

[Collection(nameof(ConsoleCollection))]
public class ConsoleUiTests : IDisposable
{
    private readonly TextReader _in = Console.In;
    private readonly TextWriter _out = Console.Out;
    private readonly StringWriter _output = new();
    private readonly ConsoleUi _ui;

    public ConsoleUiTests()
    {
        Console.SetOut(_output);
        _ui = new ConsoleUi();
    }

    public void Dispose()
    {
        Console.SetIn(_in);
        Console.SetOut(_out);
    }

    private static int Count(string text, string part)
    {
        return text.Split(part).Length - 1;
    }

    [Fact]
    public async Task Prompt_shows_the_mode_and_a_space()
    {
        Console.SetIn(new StringReader("hi\n"));

        await _ui.ReadInputAsync(SessionMode.Plan, CancellationToken.None);

        Assert.StartsWith("Plan >> ", _output.ToString());
    }

    [Fact]
    public async Task Stats_print_once_per_turn_after_all_requests()
    {
        Console.SetIn(new StringReader("hi\nnext\n"));

        await _ui.ReadInputAsync(SessionMode.Manual, CancellationToken.None);
        _ui.ShowToolCall("read_file", "{}");
        _ui.ShowStats(new Timings { PromptN = 100, CacheN = 0, PredictedN = 50, PredictedMs = 1000 }, 1000);
        _ui.ShowStats(new Timings { PromptN = 20, CacheN = 150, PredictedN = 30, PredictedMs = 1000 }, 1000);
        Assert.DoesNotContain("tok/s", _output.ToString());

        await _ui.ReadInputAsync(SessionMode.Manual, CancellationToken.None);

        var text = _output.ToString();
        Assert.Equal(1, Count(text, "tok/s"));
        Assert.Contains("1 tool · 40 tok/s · prompt 20 · cached 150 (88%) · context 200 / 1,000 (20%)", text);
    }

    [Fact]
    public async Task Slash_commands_print_no_stats()
    {
        Console.SetIn(new StringReader("/help\nnext\n"));

        await _ui.ReadInputAsync(SessionMode.Manual, CancellationToken.None);
        await _ui.ReadInputAsync(SessionMode.Manual, CancellationToken.None);

        Assert.DoesNotContain(" s", _output.ToString().Replace("Manual >> ", ""));
    }

    [Fact]
    public async Task Draft_rate_is_a_percentage()
    {
        Console.SetIn(new StringReader("hi\nnext\n"));

        await _ui.ReadInputAsync(SessionMode.Manual, CancellationToken.None);
        _ui.ShowStats(new Timings { PromptN = 1, CacheN = 0, PredictedN = 1, PredictedMs = 10, DraftN = 4, DraftNAccepted = 3 }, 0);
        await _ui.ReadInputAsync(SessionMode.Manual, CancellationToken.None);

        var text = _output.ToString();
        Assert.Contains("draft 75%", text);
        Assert.Contains("context 2 ·", text);
    }

    [Theory]
    [InlineData(Risk.Destructive, "confirm · destructive")]
    [InlineData(Risk.Write, "confirm · write")]
    [InlineData(Risk.ReadOnly, "confirm · read-only")]
    public async Task Confirm_names_the_risk(Risk risk, string expected)
    {
        Console.SetIn(new StringReader("n\n"));

        await _ui.ConfirmAsync("delete file a.txt", risk, CancellationToken.None);

        var text = _output.ToString();
        Assert.Contains($"{expected}: delete file a.txt", text);
        Assert.Contains("Allow? [y/N/a] ", text);
    }

    [Fact]
    public async Task Prompt_shows_the_backend_after_the_mode()
    {
        Console.SetIn(new StringReader("hi\n"));

        await _ui.ReadInputAsync(SessionMode.Plan, CancellationToken.None, "claude (Anthropic)");

        Assert.StartsWith("Plan · claude (Anthropic) >> ", _output.ToString());
    }

    [Fact]
    public async Task StartTurn_records_stats_without_ReadInputAsync()
    {
        Console.SetIn(new StringReader("next\n"));

        _ui.StartTurn();
        _ui.ShowStats(new Timings { PromptN = null, CacheN = null, PredictedN = 10, PredictedMs = 100 }, 1000);
        await _ui.ReadInputAsync(SessionMode.Manual, CancellationToken.None);

        var text = _output.ToString();
        Assert.Contains("prompt 0 · cached 0", text);
    }

    [Fact]
    public void BackgroundUi_Cut_caps_single_long_line_by_chars()
    {
        var huge = new string('a', BackgroundUi.LiveResultChars + 500);

        var cut = BackgroundUi.Cut(huge);

        Assert.Contains("more chars", cut);
        Assert.True(cut.Length < huge.Length);
    }

    [Fact]
    public void HeadlessUi_forwards_agent_callbacks_to_inner()
    {
        var inner = new FakeUi();
        using var budget = new HeadlessBudget(TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1));
        var headless = new HeadlessUi(inner, budget);
        Action<int> stop = _ => { };
        Action<int> open = _ => { };

        headless.StopAgent = stop;
        headless.OpenAgentLog = open;

        Assert.Same(stop, inner.StopAgent);
        Assert.Same(open, inner.OpenAgentLog);
        Assert.Same(stop, headless.StopAgent);
        Assert.Same(open, headless.OpenAgentLog);
    }
}
