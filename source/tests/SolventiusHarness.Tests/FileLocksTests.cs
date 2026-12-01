using SolventiusHarness.Tools;

namespace SolventiusHarness.Tests;

public class FileLocksTests : IDisposable
{
    private readonly TestWorkspace _ws = new();
    private readonly FileLocks _locks = new();

    public void Dispose()
    {
        _ws.Dispose();
    }

    [Fact]
    public async Task Parallel_edits_of_one_file_all_land()
    {
        const int count = 40;
        _ws.Write("shared.txt", string.Join("\n", Enumerable.Range(0, count).Select(i => $"line {i} old")));

        var results = await Task.WhenAll(Enumerable.Range(0, count).Select(i =>
            Task.Run(() => _ws.Run(new EditFile(), new { path = "shared.txt", old_string = $"line {i} old", new_string = $"line {i} new" }))));

        Assert.All(results, r => Assert.StartsWith("ok:", r));
        string text = File.ReadAllText(_ws.PathOf("shared.txt"));
        Assert.DoesNotContain("old", text);
        Assert.Equal(count, text.Split('\n').Count(l => l.EndsWith(" new", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Two_creates_of_one_file_give_one_create_and_one_replace()
    {
        var results = await Task.WhenAll(Enumerable.Range(0, 2).Select(i =>
            Task.Run(() => _ws.Run(new CreateFile(), new { path = "new.txt", content = $"from {i}" }))));

        Assert.Single(results, r => r.StartsWith("ok: created", StringComparison.Ordinal));
        Assert.Single(results, r => r.StartsWith("ok: replaced", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_held_lock_blocks_the_same_file_but_not_another()
    {
        var ct = TestContext.Current.CancellationToken;
        string a = _ws.PathOf("a.txt");
        IDisposable held = await _locks.AcquireAsync(a, ct);

        Task<IDisposable> same = _locks.AcquireAsync(a, ct);
        using (await _locks.AcquireAsync(_ws.PathOf("b.txt"), ct).WaitAsync(TimeSpan.FromSeconds(5), ct))
        {
            await Task.Delay(50, ct);
            Assert.False(same.IsCompleted);
        }
        held.Dispose();

        (await same.WaitAsync(TimeSpan.FromSeconds(5), ct)).Dispose();
    }

    [Fact]
    public async Task Released_lock_lets_the_next_caller_in()
    {
        var ct = TestContext.Current.CancellationToken;
        string a = _ws.PathOf("a.txt");
        IDisposable first = await _locks.AcquireAsync(a, ct);
        Task<IDisposable> second = _locks.AcquireAsync(a, ct);

        first.Dispose();
        first.Dispose();

        using IDisposable got = await second.WaitAsync(TimeSpan.FromSeconds(5), ct);
        Task<IDisposable> third = _locks.AcquireAsync(a, ct);
        await Task.Delay(50, ct);
        Assert.False(third.IsCompleted);
        got.Dispose();
        (await third.WaitAsync(TimeSpan.FromSeconds(5), ct)).Dispose();
    }

    [Fact]
    public async Task A_held_folder_blocks_files_inside_it_but_not_a_sibling_with_a_longer_name()
    {
        var ct = TestContext.Current.CancellationToken;
        IDisposable folder = await _locks.AcquireAsync(_ws.PathOf("src"), ct);

        Task<IDisposable> inside = _locks.AcquireAsync(_ws.PathOf("src/a.cs"), ct);
        using (await _locks.AcquireAsync(_ws.PathOf("src2/a.cs"), ct).WaitAsync(TimeSpan.FromSeconds(5), ct))
        {
            await Task.Delay(50, ct);
            Assert.False(inside.IsCompleted);
        }
        folder.Dispose();

        (await inside.WaitAsync(TimeSpan.FromSeconds(5), ct)).Dispose();
    }

    [Fact]
    public async Task A_held_file_blocks_deleting_its_folder()
    {
        var ct = TestContext.Current.CancellationToken;
        IDisposable file = await _locks.AcquireAsync(_ws.PathOf("src/a.cs"), ct);

        Task<IDisposable> folder = _locks.AcquireAsync(_ws.PathOf("src/"), ct);
        await Task.Delay(50, ct);
        Assert.False(folder.IsCompleted);
        file.Dispose();

        (await folder.WaitAsync(TimeSpan.FromSeconds(5), ct)).Dispose();
    }

    [Fact]
    public async Task Waiting_for_a_lock_can_be_cancelled()
    {
        string a = _ws.PathOf("a.txt");
        using IDisposable held = await _locks.AcquireAsync(a, TestContext.Current.CancellationToken);
        using var cts = new CancellationTokenSource(100);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _locks.AcquireAsync(a, cts.Token));
    }
}
