using SolventiusHarness.Core;

namespace SolventiusHarness.Tests;

public sealed class SessionStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "harness-tests", $"history-{Guid.NewGuid():N}");
    private readonly SessionStore _store;

    public SessionStoreTests()
    {
        _store = new SessionStore(_dir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, true);
        }
    }

    private static SessionRecord Record(string id, DateTimeOffset? updated = null, string? title = null)
    {
        return new SessionRecord
        {
            Id = id,
            Title = title,
            Created = DateTimeOffset.UtcNow,
            Updated = updated ?? DateTimeOffset.UtcNow,
            Model = "m",
            Workspace = "/w",
            Messages = [new Message { Role = Role.User, Content = "hi" }, new Message { Role = Role.Assistant, Content = "hello" }]
        };
    }

    [Fact]
    public void New_ids_are_8_lowercase_hex_characters_and_differ()
    {
        var ids = Enumerable.Range(0, 50).Select(_ => SessionStore.NewId()).ToList();

        Assert.All(ids, id => Assert.Matches("^[0-9a-f]{8}$", id));
        Assert.Equal(ids.Count, ids.Distinct().Count());
    }

    [Fact]
    public void A_saved_session_reads_back_by_id_and_by_prefix()
    {
        Assert.Null(_store.Save(Record("ab12cd34", title: "Fix the bug")));

        var byId = _store.Find("ab12cd34");
        var byPrefix = _store.Find("AB12");

        Assert.Equal("Fix the bug", byId!.Title);
        Assert.Equal(["hi", "hello"], byId.Messages.Select(m => m.Content));
        Assert.Equal("ab12cd34", byPrefix!.Id);
    }

    [Fact]
    public void Saving_leaves_no_temp_file()
    {
        _store.Save(Record("ab12cd34"));
        _store.Save(Record("ab12cd34"));

        Assert.Equal([_store.PathOf("ab12cd34")], Directory.GetFiles(_dir));
    }

    [Fact]
    public void A_prefix_that_matches_two_sessions_finds_none()
    {
        _store.Save(Record("ab000001"));
        _store.Save(Record("ab000002"));

        Assert.Null(_store.Find("ab"));
        Assert.NotNull(_store.Find("ab000002"));
    }

    [Theory]
    [InlineData("../settings")]
    [InlineData("..\\x")]
    [InlineData("*")]
    [InlineData("")]
    [InlineData("ab12cd34ef")]
    [InlineData("zz")]
    public void Text_that_is_not_an_id_finds_nothing(string text)
    {
        _store.Save(Record("ab12cd34"));

        Assert.Null(_store.Find(text));
    }

    [Fact]
    public void List_puts_the_most_recent_first_and_skips_broken_files()
    {
        _store.Save(Record("00000001", DateTimeOffset.UtcNow.AddHours(-2)));
        _store.Save(Record("00000002", DateTimeOffset.UtcNow));
        _store.Save(Record("00000003", DateTimeOffset.UtcNow.AddHours(-1)));
        File.WriteAllText(Path.Combine(_dir, "00000004.json"), "{ broken");
        File.WriteAllText(Path.Combine(_dir, "00000005.json"), """{"id":"../evil","messages":[]}""");

        Assert.Equal(["00000002", "00000003", "00000001"], _store.List().Select(r => r.Id));
    }

    [Fact]
    public void List_of_a_missing_folder_is_empty()
    {
        Assert.Empty(_store.List());
        Assert.Null(_store.Find("ab12"));
    }

    [Fact]
    public void Saving_raises_saved_with_the_record()
    {
        var saved = new List<string>();
        _store.Saved += r => saved.Add(r.Id);

        _store.Save(Record("ab12cd34"));

        Assert.Equal(["ab12cd34"], saved);
    }

    [Fact]
    public void A_save_that_fails_returns_the_problem_and_raises_nothing()
    {
        File.WriteAllText(_dir, "a file where the folder should be");
        var saved = new List<string>();
        _store.Saved += r => saved.Add(r.Id);

        var error = _store.Save(Record("ab12cd34"));

        Assert.False(string.IsNullOrEmpty(error));
        Assert.Empty(saved);
        File.Delete(_dir);
    }

    [Fact]
    public void A_title_set_after_the_save_is_written_to_the_file()
    {
        _store.Save(Record("ab12cd34"));

        _store.SetTitle("ab12cd34", "Late title");

        Assert.Equal("Late title", _store.Find("ab12cd34")!.Title);
    }

    [Fact]
    public void A_title_set_before_the_first_save_is_used_by_that_save()
    {
        _store.SetTitle("ab12cd34", "Early title");

        _store.Save(Record("ab12cd34"));

        Assert.Equal("Early title", _store.Find("ab12cd34")!.Title);
    }

    [Fact]
    public void Old_sessions_are_removed_and_recent_ones_kept()
    {
        _store.Save(Record("00000001"));
        _store.Save(Record("00000002"));
        File.SetLastWriteTimeUtc(_store.PathOf("00000001"), DateTime.UtcNow.AddDays(-31));
        File.WriteAllText(Path.Combine(_dir, "00000003.json.tmp"), "");
        File.SetLastWriteTimeUtc(Path.Combine(_dir, "00000003.json.tmp"), DateTime.UtcNow.AddDays(-31));

        int removed = _store.RemoveOlderThan(30);

        Assert.Equal(2, removed);
        Assert.Equal(["00000002"], _store.List().Select(r => r.Id));
        Assert.Single(Directory.GetFiles(_dir));
    }

    [Fact]
    public void Cleanup_period_zero_keeps_every_session()
    {
        _store.Save(Record("00000001"));
        File.SetLastWriteTimeUtc(_store.PathOf("00000001"), DateTime.UtcNow.AddDays(-4000));

        Assert.Equal(0, _store.RemoveOlderThan(0));
        Assert.Single(_store.List());
    }

    [Fact]
    public void Tool_calls_and_extra_fields_survive_the_round_trip()
    {
        var extra = new Dictionary<string, System.Text.Json.JsonElement> { ["signature"] = System.Text.Json.JsonDocument.Parse("\"abc\"").RootElement };
        var record = Record("ab12cd34");
        record.Messages.Add(new Message { Role = Role.Assistant, Extra = extra, ToolCalls = [new ToolCall { Id = "c1", Type = "function", Function = new FunctionCall { Name = "read_file", Arguments = "{\"path\":\"a\"}" } }] });
        record.Messages.Add(new Message { Role = Role.Tool, ToolCallId = "c1", Content = "ok" });

        _store.Save(record);
        var loaded = _store.Find("ab12cd34")!;

        Assert.Equal("read_file", loaded.Messages[2].ToolCalls![0].Function!.Name);
        Assert.Equal("abc", loaded.Messages[2].Extra!["signature"].GetString());
        Assert.Equal("c1", loaded.Messages[3].ToolCallId);
    }
}
