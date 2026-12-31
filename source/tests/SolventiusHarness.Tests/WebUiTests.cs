using System.Text.Json;

using SolventiusHarness.Core;
using SolventiusHarness.Tools;
using SolventiusHarness.UI;
using SolventiusHarness.UI.LineEditor;
using SolventiusHarness.Web;

namespace SolventiusHarness.Tests;

public static class WebEvents
{
    public static List<JsonElement> All(WebUi ui)
    {
        var (backlog, _, subscription) = ui.Subscribe(0);
        subscription.Dispose();
        return backlog.Select(e => JsonDocument.Parse(e.Json).RootElement.Clone()).ToList();
    }

    public static List<string> Types(WebUi ui)
    {
        return All(ui).Select(e => e.GetProperty("type").GetString()!).ToList();
    }

    public static JsonElement Last(WebUi ui, string type)
    {
        return All(ui).Last(e => e.GetProperty("type").GetString() == type);
    }
}

public class WebUiTests
{
    [Fact]
    public void Mirror_forwards_every_interface_member()
    {
        Assert.Empty(UiDecoratorTests.NotForwarded(typeof(MirrorUi)));
    }

    private readonly WebUi _ui = new();

    [Fact]
    public void Show_calls_become_numbered_json_events()
    {
        _ui.ShowReply("hello **world**");
        _ui.ShowWarning("careful");
        _ui.ShowError("broken");
        _ui.ShowInfo("fyi");

        var events = WebEvents.All(_ui);
        Assert.Equal(["reply", "warning", "error", "info"], events.Select(e => e.GetProperty("type").GetString()));
        Assert.Equal([1L, 2L, 3L, 4L], events.Select(e => e.GetProperty("seq").GetInt64()));
        Assert.Equal("hello **world**", events[0].GetProperty("text").GetString());
    }

    [Fact]
    public void Report_becomes_one_event_with_its_blocks()
    {
        _ui.ShowReport(new Report("plain", [
            new ReportNote("summary"),
            new ReportTable("Tokens", ["part", "tokens"], [["history", "1,000"]], [1], CodeFirstColumn: true),
            new ReportItems("built-in", [new ReportItem("init", "Use when the user wants AGENTS.md", "loaded"), new ReportItem("handoff", "Hand off")])
        ]));

        var e = WebEvents.Last(_ui, "report");
        Assert.Equal("plain", e.GetProperty("text").GetString());
        var blocks = e.GetProperty("blocks").EnumerateArray().ToList();
        Assert.Equal(["note", "table", "items"], blocks.Select(b => b.GetProperty("kind").GetString()));
        Assert.Equal("summary", blocks[0].GetProperty("text").GetString());
        Assert.Equal("Tokens", blocks[1].GetProperty("title").GetString());
        Assert.True(blocks[1].GetProperty("code").GetBoolean());
        Assert.Equal(["part", "tokens"], blocks[1].GetProperty("headers").EnumerateArray().Select(h => h.GetString()));
        Assert.Equal([1], blocks[1].GetProperty("right").EnumerateArray().Select(r => r.GetInt32()));
        Assert.Equal("1,000", blocks[1].GetProperty("rows")[0][1].GetString());
        var items = blocks[2].GetProperty("items").EnumerateArray().ToList();
        Assert.Equal("init", items[0].GetProperty("name").GetString());
        Assert.Equal("loaded", items[0].GetProperty("badge").GetString());
        Assert.Equal(JsonValueKind.Null, items[1].GetProperty("badge").ValueKind);
    }

    [Fact]
    public void Clear_screen_emits_the_event_and_empties_the_backlog()
    {
        _ui.ShowReply("old");
        _ui.ShowWarning("also old");
        _ui.ClearScreen();
        _ui.ShowInfo("fresh");

        var events = WebEvents.All(_ui);
        Assert.Equal(["context_cleared", "info"], events.Select(e => e.GetProperty("type").GetString()));
        Assert.Equal([3L, 4L], events.Select(e => e.GetProperty("seq").GetInt64()));
    }

    [Fact]
    public void Welcome_carries_the_logo_and_the_version()
    {
        _ui.ShowWelcome("m", "e", "w", SessionMode.Auto);

        var welcome = WebEvents.Last(_ui, "welcome");
        Assert.Equal(AppLogo.Text, welcome.GetProperty("logo").GetString());
        Assert.Equal(AppVersion.Text, welcome.GetProperty("version").GetString());
    }

    [Fact]
    public void Welcome_event_carries_the_context_label()
    {
        _ui.ShowWelcome("m", "e", "w", SessionMode.Auto, "65536 (server)");

        Assert.Equal("65536 (server)", WebEvents.Last(_ui, "welcome").GetProperty("context").GetString());
    }

    [Fact]
    public void The_backlog_drops_the_oldest_events_above_the_size_limit()
    {
        var big = new string('x', WebUi.MaxBacklogChars / 4);

        for (int i = 0; i < 6; i++)
        {
            _ui.ShowReply(big);
        }

        var events = WebEvents.All(_ui);
        Assert.InRange(events.Count, 1, 4);
        Assert.Equal(6, events[^1].GetProperty("seq").GetInt64());
    }

    [Fact]
    public void One_event_larger_than_the_limit_is_still_kept()
    {
        _ui.ShowReply(new string('x', WebUi.MaxBacklogChars + 1));

        Assert.Single(WebEvents.All(_ui));
    }

    [Fact]
    public async Task A_subscriber_that_does_not_read_is_closed_and_not_grown()
    {
        var (_, live, subscription) = _ui.Subscribe(0);
        using (subscription)
        {
            for (int i = 0; i < WebUi.MaxPendingEvents + 10; i++)
            {
                _ui.ShowInfo($"event {i}");
            }

            var read = 0;
            while (live.TryRead(out _))
            {
                read++;
            }
            Assert.Equal(WebUi.MaxPendingEvents, read);
            Assert.False(await live.WaitToReadAsync(TestContext.Current.CancellationToken));
        }
    }

    [Fact]
    public async Task A_late_answer_for_an_old_confirm_does_not_answer_the_new_one()
    {
        using var first = new CancellationTokenSource();
        var old = _ui.ConfirmAsync("old", Risk.Write, first.Token);
        var oldId = _ui.PendingConfirmId!.Value;
        first.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => old);

        var current = _ui.ConfirmAsync("new", Risk.Write, TestContext.Current.CancellationToken);

        Assert.False(_ui.PostConfirm(oldId, ConfirmAnswer.Yes));
        Assert.False(current.IsCompleted);
        Assert.True(_ui.PostConfirm(_ui.PendingConfirmId!.Value, ConfirmAnswer.No));
        Assert.Equal(ConfirmAnswer.No, await current);
        Assert.Null(_ui.PendingConfirmId);
    }

    [Fact]
    public void Each_web_ui_has_its_own_instance_id()
    {
        Assert.NotEqual(new WebUi().Instance, _ui.Instance);
        Assert.Equal(8, _ui.Instance.Length);
    }

    [Fact]
    public void Ended_is_sent_as_its_own_event()
    {
        _ui.ShowEnded();

        Assert.Equal(["ended"], WebEvents.Types(_ui));
    }

    [Fact]
    public void Empty_replies_are_not_sent()
    {
        _ui.ShowReply("  ");

        Assert.Empty(WebEvents.All(_ui));
    }

    [Fact]
    public void Tool_call_and_result_carry_a_plain_line_and_a_summary()
    {
        _ui.ShowToolCall("read_file", """{"path":"a.cs"}""");
        _ui.ShowToolResult("read_file", "error: not found", ResultView.Summary);

        var call = WebEvents.Last(_ui, "tool_call");
        var result = WebEvents.Last(_ui, "tool_result");
        Assert.Equal("read_file", call.GetProperty("name").GetString());
        Assert.StartsWith("read_file", call.GetProperty("line").GetString());
        Assert.DoesNotContain("[", call.GetProperty("line").GetString());
        Assert.StartsWith("error: not found", result.GetProperty("summary").GetString());
        Assert.False(result.GetProperty("expanded").GetBoolean());
    }

    [Fact]
    public void An_edit_call_carries_the_diff_and_the_language()
    {
        _ui.ShowToolCall("edit_file", """{"path":"src/a.cs","old_string":"int a = 1;\nkeep();","new_string":"int a = 2;\nkeep();"}""");

        var call = WebEvents.Last(_ui, "tool_call");
        Assert.Equal("cs", call.GetProperty("language").GetString());
        Assert.Equal("-int a = 1;\n+int a = 2;\n keep();", call.GetProperty("diff").GetString());
    }

    [Fact]
    public void Other_calls_carry_no_diff()
    {
        _ui.ShowToolCall("read_file", """{"path":"a.py"}""");

        var call = WebEvents.Last(_ui, "tool_call");
        Assert.Equal("py", call.GetProperty("language").GetString());
        Assert.Equal(JsonValueKind.Null, call.GetProperty("diff").ValueKind);
    }

    [Theory]
    [InlineData("edit_file", """{"path":"a.cs","old_string":"same","new_string":"same"}""")]
    [InlineData("edit_file", """{"path":"a.unknownext","old_string":"x","new_string":"x"}""")]
    [InlineData("edit_file", "not json")]
    [InlineData("edit_file", """["array"]""")]
    [InlineData("edit_file", """{"old_string":"a","new_string":"b"}""")]
    public void Edit_preview_has_no_diff_without_a_change_or_a_path(string name, string arguments)
    {
        Assert.Null(WebUi.EditPreview(name, arguments).Diff);
    }

    [Fact]
    public void Edit_preview_shows_skipped_lines_as_a_gap_and_tabs_as_spaces()
    {
        var lines = string.Join("\\n", Enumerable.Range(1, 12).Select(i => $"line{i}"));

        var (language, diff) = WebUi.EditPreview("edit_file", $$"""{"path":"a.txt","old_string":"{{lines}}\n\tx = 1;","new_string":"{{lines}}\n\tx = 2;"}""");

        Assert.Null(language);
        Assert.StartsWith("…", diff);
        Assert.Contains("-    x = 1;", diff);
        Assert.Contains("+    x = 2;", diff);
        Assert.DoesNotContain('\t', diff!);
    }

    [Fact]
    public async Task Posted_input_is_read_echoed_and_starts_a_turn()
    {
        var read = _ui.ReadInputAsync(SessionMode.Edit, TestContext.Current.CancellationToken);
        _ui.PostInput("fix the bug");

        Assert.Equal("fix the bug", await read);
        Assert.Equal(["idle", "user", "busy"], WebEvents.Types(_ui));
        Assert.Equal("Edit", WebEvents.Last(_ui, "idle").GetProperty("mode").GetString());
    }

    [Fact]
    public async Task A_command_is_echoed_but_starts_no_turn()
    {
        _ui.PostInput("/help");

        Assert.Equal("/help", await _ui.ReadInputAsync(SessionMode.Edit, TestContext.Current.CancellationToken));
        Assert.Equal(["idle", "user"], WebEvents.Types(_ui));
    }

    [Fact]
    public void Btw_answer_is_published_with_its_question()
    {
        _ui.ShowBtw("why?", "because");

        var btw = WebEvents.Last(_ui, "btw");
        Assert.Equal("why?", btw.GetProperty("question").GetString());
        Assert.Equal("because", btw.GetProperty("answer").GetString());
    }

    [Fact]
    public async Task Steering_takes_messages_up_to_the_first_command()
    {
        _ui.PostInput("one");
        _ui.PostInput("two");
        _ui.PostInput("/help");
        _ui.PostInput("three");

        Assert.Equal(["one", "two"], _ui.TakeSteering(m => m[0] != '/'));
        Assert.Empty(_ui.TakeSteering(m => m[0] != '/'));
        Assert.Equal("/help", await _ui.ReadInputAsync(SessionMode.Edit, TestContext.Current.CancellationToken));
        Assert.Equal("three", await _ui.ReadInputAsync(SessionMode.Edit, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Input_posted_during_a_turn_waits_for_the_next_read()
    {
        _ui.PostInput("one");
        _ui.PostInput("two");

        Assert.Equal("one", await _ui.ReadInputAsync(SessionMode.Edit, TestContext.Current.CancellationToken));
        Assert.Equal("two", await _ui.ReadInputAsync(SessionMode.Edit, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task The_next_read_sends_the_stats_line_of_the_finished_turn()
    {
        _ui.PostInput("go");
        await _ui.ReadInputAsync(SessionMode.Edit, TestContext.Current.CancellationToken);
        _ui.ShowToolCall("grep", "{}");
        _ui.PostInput("next");
        await _ui.ReadInputAsync(SessionMode.Edit, TestContext.Current.CancellationToken);

        Assert.Contains("1 tool", WebEvents.Last(_ui, "stats").GetProperty("text").GetString());
    }

    [Fact]
    public void Busy_is_sent_only_inside_a_turn()
    {
        _ui.ShowBusy("Compacting");

        Assert.Empty(WebEvents.All(_ui));
    }

    [Fact]
    public async Task Ask_holds_earlier_messages_and_sends_them_after_the_answer()
    {
        var ct = TestContext.Current.CancellationToken;
        _ui.PostInput("sent while busy");

        var ask = _ui.AskAsync("which?", ct);
        Assert.False(ask.IsCompleted);
        Assert.Equal("which?", WebEvents.Last(_ui, "info").GetProperty("text").GetString());

        _ui.PostInput("2");

        Assert.Equal("2", await ask);
        Assert.Equal("2", WebEvents.Last(_ui, "user").GetProperty("text").GetString());
        Assert.Equal("sent while busy", await _ui.ReadInputAsync(SessionMode.Edit, ct));
    }

    [Fact]
    public async Task Stopped_ask_keeps_the_held_messages()
    {
        using var stop = new CancellationTokenSource();
        _ui.PostInput("sent while busy");

        var ask = _ui.AskAsync("which?", stop.Token);
        stop.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ask);
        Assert.Equal("sent while busy", await _ui.ReadInputAsync(SessionMode.Edit, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Secret_waits_for_the_answer_with_the_matching_id_and_is_never_published()
    {
        var secret = _ui.AskSecretAsync("Paste your key", TestContext.Current.CancellationToken);
        var shown = WebEvents.Last(_ui, "secret");
        var id = shown.GetProperty("id").GetInt64();

        Assert.False(_ui.PostSecret(id + 1, "web-secret-123"));
        Assert.False(secret.IsCompleted);
        Assert.True(_ui.PostSecret(id, "web-secret-123"));

        Assert.Equal("web-secret-123", await secret);
        Assert.Equal("Paste your key", shown.GetProperty("question").GetString());
        Assert.True(WebEvents.Last(_ui, "secret_done").GetProperty("entered").GetBoolean());
        Assert.DoesNotContain(WebEvents.All(_ui), e => e.GetRawText().Contains("web-secret-123"));
    }

    [Fact]
    public async Task Skipped_secret_is_reported_as_skipped()
    {
        var secret = _ui.AskSecretAsync("Paste your key", TestContext.Current.CancellationToken);
        var id = WebEvents.Last(_ui, "secret").GetProperty("id").GetInt64();

        _ui.PostSecret(id, "");

        Assert.Equal("", await secret);
        Assert.False(WebEvents.Last(_ui, "secret_done").GetProperty("entered").GetBoolean());
    }

    [Fact]
    public async Task Confirm_waits_for_the_answer_with_the_matching_id()
    {
        var confirm = _ui.ConfirmAsync("delete a.txt", Risk.Destructive, TestContext.Current.CancellationToken);
        var shown = WebEvents.Last(_ui, "confirm");
        var id = shown.GetProperty("id").GetInt64();

        Assert.False(_ui.PostConfirm(id + 1, ConfirmAnswer.Yes));
        Assert.False(confirm.IsCompleted);
        Assert.True(_ui.PostConfirm(id, ConfirmAnswer.Yes));

        Assert.Equal(ConfirmAnswer.Yes, await confirm);
        Assert.Equal("destructive", shown.GetProperty("risk").GetString());
        Assert.True(WebEvents.Last(_ui, "confirm_done").GetProperty("allowed").GetBoolean());
    }

    [Fact]
    public async Task A_cancelled_confirm_is_marked_denied()
    {
        using var cts = new CancellationTokenSource();
        var confirm = _ui.ConfirmAsync("run x", Risk.Write, cts.Token);

        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => confirm);
        Assert.False(WebEvents.Last(_ui, "confirm_done").GetProperty("allowed").GetBoolean());
    }

    [Fact]
    public void Stop_cancels_the_current_turn_token()
    {
        var token = _ui.GetTurnToken();

        _ui.PostStop();

        Assert.True(token.IsCancellationRequested);
    }

    [Fact]
    public void Context_sends_the_text_and_percent()
    {
        _ui.ShowContext(500, 1000);

        var context = WebEvents.Last(_ui, "context");
        Assert.Equal(50, context.GetProperty("percent").GetInt32());
        Assert.Contains("500", context.GetProperty("text").GetString());
    }

    [Fact]
    public void Context_without_a_size_clears_the_page()
    {
        _ui.ShowContext(500, 1000);

        _ui.ShowContext(500, 0);

        Assert.Equal("", WebEvents.Last(_ui, "context").GetProperty("text").GetString());
    }

    [Fact]
    public async Task Subscribers_get_the_backlog_after_their_last_seq_and_then_live_events()
    {
        _ui.ShowInfo("a");
        _ui.ShowInfo("b");

        var (backlog, live, subscription) = _ui.Subscribe(1);
        using (subscription)
        {
            _ui.ShowInfo("c");

            Assert.Equal([2L], backlog.Select(e => e.Seq));
            var next = await live.ReadAsync(TestContext.Current.CancellationToken);
            Assert.Equal(3, next.Seq);
        }
    }

    [Fact]
    public void The_event_log_keeps_the_last_events_only()
    {
        for (int i = 0; i < WebUi.MaxEvents + 10; i++)
        {
            _ui.ShowInfo($"m{i}");
        }

        var events = WebEvents.All(_ui);
        Assert.Equal(WebUi.MaxEvents, events.Count);
        Assert.Equal(11, events[0].GetProperty("seq").GetInt64());
    }
}

public sealed class MirrorUiTests : IDisposable
{
    private readonly FakeUi _terminal;
    private readonly WebUi _web = new();
    private readonly LineEditor _editor;
    private LineEditor? _activeEditor;
    private bool _webRunning = true;
    private readonly MirrorUi _mirror;

    public MirrorUiTests()
    {
        _terminal = new FakeUi("typed in the terminal");
        _editor = new LineEditor(new FakeTerminal(), new InputHistory(), () => new FooterStatus("green", []));
        _editor.Start(readKeys: false);
        _activeEditor = _editor;
        _mirror = new MirrorUi(_terminal, _web, () => _activeEditor, () => _webRunning);
    }

    public void Dispose()
    {
        _editor.Dispose();
    }

    [Fact]
    public void Show_calls_reach_the_terminal_and_the_browser()
    {
        _mirror.ShowReply("answer");
        _mirror.ShowError("oops");

        Assert.Equal(["answer"], _terminal.Replies);
        Assert.Equal(["oops"], _terminal.Errors);
        Assert.Equal(["reply", "error"], WebEvents.Types(_web));
    }

    [Fact]
    public async Task Terminal_input_is_echoed_to_the_browser()
    {
        var line = await _mirror.ReadInputAsync(SessionMode.Auto, TestContext.Current.CancellationToken);

        Assert.Equal("typed in the terminal", line);
        Assert.Equal(["idle", "user", "busy"], WebEvents.Types(_web));
    }

    [Fact]
    public async Task Browser_input_goes_into_the_line_editor()
    {
        var read = _editor.ReadAsync(TestContext.Current.CancellationToken);

        _web.PostInput("from the phone");

        Assert.Equal("from the phone", await read);
    }

    [Fact]
    public async Task Browser_secret_answers_the_masked_terminal_prompt()
    {
        var mirror = new MirrorUi(new EditorConfirmUi(_editor), _web, () => _editor, () => true);
        var secret = mirror.AskSecretAsync("Paste your key", TestContext.Current.CancellationToken);
        var id = WebEvents.Last(_web, "secret").GetProperty("id").GetInt64();

        Assert.True(_web.PostSecret(id, "phone-secret-123"));

        Assert.Equal("phone-secret-123", await secret);
        Assert.True(WebEvents.Last(_web, "secret_done").GetProperty("entered").GetBoolean());
        Assert.DoesNotContain(WebEvents.All(_web), e => e.GetRawText().Contains("phone-secret-123"));
    }

    [Fact]
    public async Task Secret_goes_to_the_browser_when_the_terminal_cannot_type()
    {
        var terminal = new FakeUi();
        var mirror = new MirrorUi(terminal, _web, () => null, () => true);
        var secret = mirror.AskSecretAsync("Paste your key", TestContext.Current.CancellationToken);
        var id = WebEvents.Last(_web, "secret").GetProperty("id").GetInt64();

        Assert.True(_web.PostSecret(id, "web-only-secret-123"));

        Assert.Equal("web-only-secret-123", await secret);
        Assert.Empty(terminal.SecretAsks);
    }

    [Fact]
    public async Task Browser_answer_closes_the_terminal_confirm()
    {
        var mirror = new MirrorUi(new EditorConfirmUi(_editor), _web, () => _editor, () => true);
        var confirm = mirror.ConfirmAsync("delete x", Risk.Destructive, TestContext.Current.CancellationToken);
        var id = WebEvents.Last(_web, "confirm").GetProperty("id").GetInt64();

        Assert.True(_web.PostConfirm(id, ConfirmAnswer.Yes));

        Assert.Equal(ConfirmAnswer.Yes, await confirm);
        Assert.True(WebEvents.Last(_web, "confirm_done").GetProperty("allowed").GetBoolean());
    }

    [Fact]
    public async Task Ask_in_the_terminal_is_shown_in_the_browser()
    {
        _terminal.AskAnswer = "2";

        var answer = await _mirror.AskAsync("which?", TestContext.Current.CancellationToken);

        Assert.Equal("2", answer);
        Assert.Equal(["which?"], _terminal.Asks);
        Assert.Equal("which?", WebEvents.Last(_web, "info").GetProperty("text").GetString());
        Assert.Equal("2", WebEvents.Last(_web, "user").GetProperty("text").GetString());
    }

    [Fact]
    public async Task Ask_without_a_line_editor_is_answered_in_the_browser()
    {
        var mirror = new MirrorUi(_terminal, _web, () => null, () => true);

        var ask = mirror.AskAsync("which?", TestContext.Current.CancellationToken);
        Assert.False(ask.IsCompleted);
        _web.PostInput("1");

        Assert.Equal("1", await ask);
        Assert.Empty(_terminal.Asks);
    }

    [Fact]
    public async Task Terminal_answer_is_shown_in_the_browser()
    {
        _terminal.ConfirmAnswer = false;

        var allowed = await _mirror.ConfirmAsync("run x", Risk.Write, TestContext.Current.CancellationToken);

        Assert.Equal(ConfirmAnswer.No, allowed);
        Assert.Equal(["confirm", "confirm_done"], WebEvents.Types(_web));
    }

    [Fact]
    public async Task Without_a_line_editor_input_comes_from_the_browser()
    {
        _activeEditor = null;
        var read = _mirror.ReadInputAsync(SessionMode.Edit, TestContext.Current.CancellationToken);

        _web.PostInput("headless");

        Assert.Equal("headless", await read);
        Assert.Contains(_terminal.Infos, i => i.Contains("headless"));
        Assert.Empty(_terminal.PromptModes);
    }

    [Fact]
    public async Task Without_a_line_editor_confirm_is_answered_in_the_browser()
    {
        _activeEditor = null;
        var confirm = _mirror.ConfirmAsync("delete y", Risk.Destructive, TestContext.Current.CancellationToken);
        var id = WebEvents.Last(_web, "confirm").GetProperty("id").GetInt64();

        _web.PostConfirm(id, ConfirmAnswer.Yes);

        Assert.Equal(ConfirmAnswer.Yes, await confirm);
        Assert.Empty(_terminal.Confirms);
        Assert.Contains(_terminal.Warnings, w => w.Contains("delete y"));
    }

    [Fact]
    public async Task Without_a_running_server_input_comes_from_the_terminal()
    {
        _activeEditor = null;
        _webRunning = false;

        Assert.Equal("typed in the terminal", await _mirror.ReadInputAsync(SessionMode.Edit, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task With_redirected_output_terminal_lines_still_reach_the_session()
    {
        var lines = new System.Collections.Concurrent.BlockingCollection<string?>();
        _activeEditor = null;
        _mirror.TerminalCanType = () => true;
        _mirror.ReadTerminalLine = () => lines.Take();
        try
        {
            var read = _mirror.ReadInputAsync(SessionMode.Edit, TestContext.Current.CancellationToken);
            lines.Add("typed while output goes to a file", TestContext.Current.CancellationToken);
            Assert.Equal("typed while output goes to a file", await read);

            var confirm = _mirror.ConfirmAsync("delete z", Risk.Destructive, TestContext.Current.CancellationToken);
            Assert.Contains(_terminal.Warnings, w => w.Contains("type y, n or a"));
            lines.Add("y", TestContext.Current.CancellationToken);
            Assert.Equal(ConfirmAnswer.Yes, await confirm);
        }
        finally
        {
            lines.Add(null, CancellationToken.None);
        }
    }

    [Fact]
    public async Task With_redirected_input_the_terminal_is_not_read()
    {
        var reads = 0;
        _activeEditor = null;
        _mirror.TerminalCanType = () => false;
        _mirror.ReadTerminalLine = () => { Interlocked.Increment(ref reads); return null; };

        var read = _mirror.ReadInputAsync(SessionMode.Edit, TestContext.Current.CancellationToken);
        _web.PostInput("from the page");

        Assert.Equal("from the page", await read);
        Assert.Equal(0, reads);
    }

    [Fact]
    public void Browser_stop_cancels_the_turn_token()
    {
        var token = _mirror.GetTurnToken();

        _web.PostStop();

        Assert.True(token.IsCancellationRequested);
    }

    [Fact]
    public void Welcome_runs_the_after_welcome_action_once_both_sides_have_it()
    {
        var calls = 0;
        _mirror.AfterWelcome = () => calls++;

        _mirror.ShowWelcome("m", "e", "w", SessionMode.Auto);

        Assert.Equal(1, calls);
        Assert.NotNull(_terminal.Welcome);
        Assert.Equal(["welcome"], WebEvents.Types(_web));
    }

    [Fact]
    public void A_replayed_user_message_reaches_both_sides_without_a_busy_state()
    {
        _mirror.ShowUserMessage("old question");

        Assert.Equal(["old question"], _terminal.UserMessages);
        Assert.Equal(["user"], WebEvents.Types(_web));
    }

    private sealed class EditorConfirmUi(LineEditor editor) : UiStub
    {
        public override Task<ConfirmAnswer> ConfirmAsync(string description, Risk risk, CancellationToken ct)
        {
            return editor.ConfirmAsync("Allow? [y/N]", "yellow");
        }

        public override Task<string?> AskSecretAsync(string question, CancellationToken ct)
        {
            return editor.ReadSecretAsync(ct);
        }
    }
}

public abstract class UiStub : UI.IUserInterface
{
    public CancellationToken GetTurnToken() => CancellationToken.None;
    public virtual Task<string?> ReadInputAsync(SessionMode mode, CancellationToken ct, string? target = null) => Task.FromResult<string?>(null);
    public IReadOnlyList<string> TakeSteering(Func<string, bool> accept) => [];
    public void ShowBtw(string question, string answer) { }
    public void ShowWelcome(string? model, string? endpoint, string? workspace, SessionMode mode, string? context = null) { }
    public void ShowUserMessage(string text) { }
    public void ShowReply(string text) { }
    public void ShowReasoning(string text, bool expanded) { }
    public void ShowToolCall(string name, string arguments) { }
    public void ShowToolResult(string name, string result, ResultView view) { }
    public void ShowStats(Timings? timings, int contextSize) { }
    public void ShowTurnMetrics(TurnMetrics metrics) { }
    public void ShowContext(int used, int contextSize) { }
    public void ClearScreen() { }
    public void ShowBusy(string label) { }
    public void ShowInfo(string message) { }
    public void ShowWarning(string message) { }
    public void ShowError(string message) { }
    public virtual Task<ConfirmAnswer> ConfirmAsync(string description, Risk risk, CancellationToken ct) => Task.FromResult(ConfirmAnswer.No);
    public virtual Task<string?> AskAsync(string question, CancellationToken ct) => Task.FromResult<string?>(null);
    public virtual Task<string?> AskSecretAsync(string question, CancellationToken ct) => Task.FromResult<string?>(null);
}

public class WebIdleTests
{
    private static readonly DateTime Now = new(2026, 11, 19, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Not_idle_while_nothing_waits_for_the_user()
    {
        Assert.Null(new WebUi().IdleSinceUtc);
    }

    [Fact]
    public async Task Idle_while_waiting_for_input_with_no_browser()
    {
        var ui = new WebUi();
        using var stop = new CancellationTokenSource();
        var read = ui.ReadInputAsync(SessionMode.Auto, stop.Token);

        Assert.NotNull(ui.IdleSinceUtc);

        ui.PostInput("hi");
        Assert.Equal("hi", await read);
        Assert.Null(ui.IdleSinceUtc);
    }

    [Fact]
    public async Task A_connected_browser_is_never_idle_and_leaving_restarts_the_clock()
    {
        var ui = new WebUi();
        using var stop = new CancellationTokenSource();
        var read = ui.ReadInputAsync(SessionMode.Auto, stop.Token);
        var before = ui.IdleSinceUtc!.Value;

        var (_, _, subscription) = ui.Subscribe(0);
        Assert.Null(ui.IdleSinceUtc);

        await Task.Delay(20, TestContext.Current.CancellationToken);
        subscription.Dispose();
        Assert.True(ui.IdleSinceUtc > before);

        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => read);
        Assert.Null(ui.IdleSinceUtc);
    }

    [Fact]
    public async Task A_pending_confirm_or_secret_counts_as_waiting()
    {
        var ui = new WebUi();
        var confirm = ui.ConfirmAsync("edit a.txt", Risk.Write, TestContext.Current.CancellationToken);
        Assert.NotNull(ui.IdleSinceUtc);
        Assert.True(ui.PostConfirm(ui.PendingConfirmId!.Value, ConfirmAnswer.Yes));
        await confirm;
        Assert.Null(ui.IdleSinceUtc);

        var secret = ui.AskSecretAsync("key", TestContext.Current.CancellationToken);
        Assert.NotNull(ui.IdleSinceUtc);
        var id = WebEvents.Last(ui, "secret").GetProperty("id").GetInt64();
        Assert.True(ui.PostSecret(id, "abc"));
        await secret;
        Assert.Null(ui.IdleSinceUtc);
    }

    [Fact]
    public async Task A_question_counts_as_waiting()
    {
        var ui = new WebUi();
        var ask = ui.AskAsync("which?", TestContext.Current.CancellationToken);
        Assert.NotNull(ui.IdleSinceUtc);
        ui.PostInput("a");
        Assert.Equal("a", await ask);
        Assert.Null(ui.IdleSinceUtc);
    }

    [Theory]
    [InlineData(31, 30, 0, false, true)]
    [InlineData(30, 30, 0, false, true)]
    [InlineData(29, 30, 0, false, false)]
    [InlineData(60, 0, 0, false, false)]
    [InlineData(60, 30, 1, false, false)]
    [InlineData(60, 30, 0, true, false)]
    public void Quits_only_after_the_idle_minutes_with_no_agent_work(int minutesIdle, int idleMinutes, int running, bool results, bool expected)
    {
        Assert.Equal(expected, WebModule.ShouldQuitIdle(Now.AddMinutes(-minutesIdle), idleMinutes, running, results, Now));
    }

    [Fact]
    public void Never_quits_when_not_idle()
    {
        Assert.False(WebModule.ShouldQuitIdle(null, 30, 0, false, Now));
    }

    [Fact]
    public async Task Mirror_sets_ReadingInput_on_terminal_read_and_CanWake_in_web_only_mode()
    {
        var terminal = new WebUi();
        var web = new WebUi();
        var mirror = new MirrorUi(terminal, web, () => null, () => true);

        Assert.True(web.CanWake);
        Assert.True(mirror.CanWake);

        var mirrorWithTerminal = new MirrorUi(terminal, web, () => null, () => false);
        Assert.False(mirrorWithTerminal.CanWake);

        var read = mirrorWithTerminal.ReadInputAsync(SessionMode.Auto, TestContext.Current.CancellationToken);
        Assert.True(web.ReadingInput);
        terminal.PostInput("hello");
        Assert.Equal("hello", await read);
        Assert.False(web.ReadingInput);
    }

    [Fact]
    public async Task PostConfirm_and_PostSecret_do_not_hold_lock_while_invoking_handlers()
    {
        var ui = new WebUi();
        var confirmReentered = false;
        var secretReentered = false;
        ui.ConfirmHandler = _ =>
        {
            ui.ShowInfo("reentered confirm");
            confirmReentered = true;
            return true;
        };
        ui.SecretHandler = _ =>
        {
            ui.ShowInfo("reentered secret");
            secretReentered = true;
            return true;
        };

        var confirmId = ui.ShowConfirm("edit a.txt", Risk.Write);
        Assert.True(ui.PostConfirm(confirmId, ConfirmAnswer.Yes));
        Assert.True(confirmReentered);

        var secretId = ui.ShowSecret("api key");
        Assert.True(ui.PostSecret(secretId, "secret-value"));
        Assert.True(secretReentered);
        await Task.CompletedTask;
    }

    [Fact]
    public async Task AskAsync_preserves_FIFO_order_of_held_inputs_ahead_of_new_ones()
    {
        var ui = new WebUi();
        ui.PostInput("first-held");
        ui.PostInput("second-held");

        var ask = ui.AskAsync("question?", TestContext.Current.CancellationToken);
        ui.PostInput("answer");
        ui.PostInput("arrived-during-ask");

        Assert.Equal("answer", await ask);
        Assert.Equal("first-held", await ui.ReadInputAsync(SessionMode.Auto, TestContext.Current.CancellationToken));
        Assert.Equal("second-held", await ui.ReadInputAsync(SessionMode.Auto, TestContext.Current.CancellationToken));
        Assert.Equal("arrived-during-ask", await ui.ReadInputAsync(SessionMode.Auto, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Context_event_includes_cache_percent_and_clears_on_context_reset()
    {
        var ui = new WebUi();
        ui.ShowStats(new Timings { PromptN = 100, CacheN = 900, PredictedN = 50 }, 4096);

        Assert.Equal(90, WebEvents.Last(ui, "context").GetProperty("cachePercent").GetInt32());

        ui.ShowContext(200, 4096);

        Assert.Equal(System.Text.Json.JsonValueKind.Null, WebEvents.Last(ui, "context").GetProperty("cachePercent").ValueKind);
    }

    [Fact]
    public void Edit_preview_supports_multi_edit_arguments()
    {
        var args = """{"path":"a.cs","edits":[{"old_string":"int a = 1;","new_string":"int a = 2;"},{"old_string":"int b = 3;","new_string":"int b = 4;"}]}""";

        var (language, diff) = WebUi.EditPreview("edit_file", args);

        Assert.Equal("cs", language);
        Assert.NotNull(diff);
        Assert.Contains("-int a = 1;", diff);
        Assert.Contains("+int a = 2;", diff);
        Assert.Contains("-int b = 3;", diff);
        Assert.Contains("+int b = 4;", diff);
    }
}
