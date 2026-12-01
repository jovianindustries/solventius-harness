using SolventiusHarness.Backend;
using SolventiusHarness.Core;
using SolventiusHarness.Tools;
using SolventiusHarness.UI;

namespace SolventiusHarness.Tests;

public class BackgroundAgentsTests
{
    private readonly HarnessSettings _settings = new() { UserSettings = new UserSettings { ClassifierModel = "small" } };
    private readonly Classifier _classifier;
    private readonly FakeUi _ui = new();
    private readonly BackgroundAgents _agents;

    public BackgroundAgentsTests()
    {
        _classifier = new Classifier(new ModelCatalog(_settings), _settings.UserSettings, new SessionUsage(), new Logger.Logger());
        _agents = new BackgroundAgents(_ui, _classifier, CancellationToken.None);
    }

    private static SubAgent Agent()
    {
        var target = new SubAgentTarget("m", new HttpClient(), new GenericBackend(), 8192, null);
        return new SubAgent("task", target, [], (_, _) => Task.FromResult("ok"), new FakeUi(), new SessionUsage());
    }

    private static async Task<string> SlowStop(TaskCompletionSource finished, CancellationToken token)
    {
        try
        {
            await Task.Delay(Timeout.Infinite, token);
        }
        catch (OperationCanceledException)
        {
            await Task.Delay(300, CancellationToken.None);
            finished.TrySetResult();
            throw;
        }
        return "never";
    }

    private IReadOnlyList<AgentStatus> LastPanel()
    {
        lock (_ui.AgentPanels)
        {
            return _ui.AgentPanels[^1];
        }
    }

    [Fact]
    public async Task A_failing_clean_up_still_removes_the_agent_and_delivers_its_result()
    {
        _agents.Start("task", Agent(), false, _ => Task.FromResult("done"), () => throw new IOException("log is locked"));

        await _agents.WaitForResultAsync(TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        await WaitUntil(() => _agents.Running == 0);

        Assert.Equal("done", Assert.Single(_agents.TakeResults()).Text);
        Assert.Empty(LastPanel());
    }

    [Fact]
    public async Task Dismiss_refuses_a_running_agent_and_removes_a_finished_log()
    {
        var release = new TaskCompletionSource();
        int number = _agents.Start("task", Agent(), false, async _ => { await release.Task; return "done"; }, logPath: "agent.log");

        Assert.False(_agents.Dismiss(number));
        release.SetResult();
        await WaitUntil(() => _agents.Running == 0);

        Assert.True(_agents.Dismiss(number));
        Assert.Empty(_agents.Logs);
        Assert.False(_agents.Dismiss(number));
    }

    [Fact]
    public async Task Usage_of_a_running_agent_reaches_the_panel()
    {
        var agent = Agent();
        var finish = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        _agents.Start("task", agent, false, _ => finish.Task);

        agent.OnUsage!(42, 12345);

        var row = Assert.Single(LastPanel());
        Assert.Equal(42, row.ContextPercent);
        Assert.Equal(12345, row.Tokens);
        finish.SetResult("done");
        await WaitUntil(() => _agents.Running == 0);
    }

    [Fact]
    public async Task An_agent_without_an_answer_leaves_the_panel()
    {
        _agents.Start("task", Agent(), false, _ => Task.FromResult(""));

        await WaitUntil(() => _agents.Running == 0);

        Assert.Empty(LastPanel());
    }

    [Fact]
    public async Task A_slow_older_update_never_hides_the_newer_one()
    {
        var agent = Agent();
        var finish = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        _agents.Start("task", agent, false, _ => finish.Task);
        var slowShown = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _ui.BeforeAgentPanel = list =>
        {
            if (list.Any(a => a.CurrentTool == "grep"))
            {
                slowShown.TrySetResult();
                Thread.Sleep(300);
            }
        };

        var tool = Task.Run(() => agent.OnTool!("grep"), TestContext.Current.CancellationToken);
        await slowShown.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        finish.SetResult("done");
        await tool;
        await WaitUntil(() => _agents.Running == 0);
        await Task.Delay(400, TestContext.Current.CancellationToken);

        Assert.Empty(LastPanel());
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (!condition() && watch.Elapsed < TimeSpan.FromSeconds(5))
        {
            await Task.Delay(10);
        }
        Assert.True(condition());
    }

    [Fact]
    public async Task Stop_all_async_waits_until_the_agents_have_stopped()
    {
        var finished = new TaskCompletionSource();
        _agents.Start("slow", Agent(), false, token => SlowStop(finished, token));

        await _agents.StopAllAsync(TimeSpan.FromSeconds(5));

        Assert.True(finished.Task.IsCompleted);
        Assert.Equal(0, _agents.Running);
        Assert.False(_agents.HasResults);
    }

    [Fact]
    public async Task Stop_all_async_gives_up_after_the_wait()
    {
        _agents.Start("stuck", Agent(), false, _ => new TaskCompletionSource<string>().Task);
        var watch = System.Diagnostics.Stopwatch.StartNew();

        await _agents.StopAllAsync(TimeSpan.FromMilliseconds(200));

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(3), $"took {watch.Elapsed}");
    }

    [Fact]
    public async Task Classifier_stays_busy_until_a_stopped_classifier_agent_has_finished()
    {
        var finished = new TaskCompletionSource();
        _agents.Start("small", Agent(), true, token => SlowStop(finished, token));
        Assert.True(_classifier.Busy);

        _agents.StopAll();
        Assert.True(_classifier.Busy);

        await finished.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        await Task.Delay(100, TestContext.Current.CancellationToken);
        Assert.False(_classifier.Busy);
    }

    [Fact]
    public async Task Without_wake_support_a_finished_agent_tells_the_user()
    {
        _ui.CanWake = false;
        _agents.Start("find it", Agent(), false, _ => Task.FromResult("found"));

        await _agents.WaitForResultAsync(TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        await Task.Delay(100, TestContext.Current.CancellationToken);

        Assert.Contains("Sub-agent #1 (find it) finished. Its result goes to the model with your next message.", _ui.Infos);
    }

    [Fact]
    public async Task With_wake_support_a_finished_agent_adds_no_notice()
    {
        _ui.CanWake = true;
        _agents.Start("find it", Agent(), false, _ => Task.FromResult("found"));

        await _agents.WaitForResultAsync(TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        await Task.Delay(100, TestContext.Current.CancellationToken);

        Assert.Empty(_ui.Infos);
    }
}
