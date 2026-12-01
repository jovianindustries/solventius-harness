using SolventiusHarness.Backend;
using SolventiusHarness.Core;

namespace SolventiusHarness.Tests;

public class ModelSessionTests
{
    private readonly HarnessSettings _settings = new() { UserSettings = new UserSettings { RequestTimeout = 5 }, AppState = new AppState() };
    private readonly CatalogModel _model = new() { Id = "m", UserModel = new ModelConfig { Id = "m", Endpoint = "http://127.0.0.1:9/v1", ContextSize = 8000 } };
    private bool _inUse;

    private ModelSession Create()
    {
        return new ModelSession(_settings, new ModelCatalog(_settings), new FakeUi(), new Logger.Logger()) { InUse = () => _inUse };
    }

    [Fact]
    public async Task A_reload_while_sub_agents_run_keeps_the_old_client_open()
    {
        var session = Create();
        await session.ApplyAsync(_model, null, TestContext.Current.CancellationToken);
        HttpClient first = session.Http!;
        _inUse = true;

        await session.ApplyAsync(_model, null, TestContext.Current.CancellationToken);

        Assert.NotSame(first, session.Http);
        first.CancelPendingRequests();
    }

    [Fact]
    public async Task The_old_client_is_closed_at_the_next_reload_without_sub_agents()
    {
        var session = Create();
        await session.ApplyAsync(_model, null, TestContext.Current.CancellationToken);
        HttpClient first = session.Http!;
        _inUse = true;
        await session.ApplyAsync(_model, null, TestContext.Current.CancellationToken);
        HttpClient second = session.Http!;
        _inUse = false;

        await session.ApplyAsync(_model, null, TestContext.Current.CancellationToken);

        Assert.Throws<ObjectDisposedException>(first.CancelPendingRequests);
        Assert.Throws<ObjectDisposedException>(second.CancelPendingRequests);
    }
}
