using SolventiusHarness.Core;
using SolventiusHarness.Tools;
using SolventiusHarness.UI;

namespace SolventiusHarness.Tests;

public class NotifyUiTests
{
    private readonly FakeUi _inner = new("first", "second", "third");
    private DateTime _now = new(2026, 11, 16, 12, 0, 0, DateTimeKind.Utc);
    private int _rings;
    private readonly NotifyUi _ui;

    public NotifyUiTests()
    {
        _ui = new NotifyUi(_inner, 30, () => _rings++, () => _now);
    }

    private CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task First_prompt_does_not_ring()
    {
        await _ui.ReadInputAsync(SessionMode.Auto, Ct);

        Assert.Equal(0, _rings);
    }

    [Fact]
    public async Task Long_turn_rings_when_the_next_prompt_opens()
    {
        await _ui.ReadInputAsync(SessionMode.Auto, Ct);
        _now += TimeSpan.FromSeconds(30);

        await _ui.ReadInputAsync(SessionMode.Auto, Ct);

        Assert.Equal(1, _rings);
    }

    [Fact]
    public async Task Short_turn_does_not_ring()
    {
        await _ui.ReadInputAsync(SessionMode.Auto, Ct);
        _now += TimeSpan.FromSeconds(29);

        await _ui.ReadInputAsync(SessionMode.Auto, Ct);

        Assert.Equal(0, _rings);
    }

    [Fact]
    public async Task Confirm_after_a_long_wait_rings_and_restarts_the_timer()
    {
        await _ui.ReadInputAsync(SessionMode.Auto, Ct);
        _now += TimeSpan.FromSeconds(45);

        await _ui.ConfirmAsync("run it", Risk.Destructive, Ct);
        _now += TimeSpan.FromSeconds(10);
        await _ui.ReadInputAsync(SessionMode.Auto, Ct);

        Assert.Equal(1, _rings);
        Assert.Single(_inner.Confirms);
    }

    [Fact]
    public async Task Quick_question_does_not_ring()
    {
        await _ui.ReadInputAsync(SessionMode.Auto, Ct);
        _now += TimeSpan.FromSeconds(5);

        await _ui.AskAsync("which file?", Ct);

        Assert.Equal(0, _rings);
        Assert.Single(_inner.Asks);
    }

    [Fact]
    public async Task Input_passes_through_unchanged()
    {
        Assert.Equal("first", await _ui.ReadInputAsync(SessionMode.Plan, Ct));

        Assert.Equal([SessionMode.Plan], _inner.PromptModes);
    }

    [Fact]
    public void Zero_seconds_turns_it_off()
    {
        Assert.Same(_inner, NotifyUi.WrapIfEnabled(_inner, 0));
    }
}
