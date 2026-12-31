using SolventiusHarness.Backend;
using SolventiusHarness.Core;

namespace SolventiusHarness.Tests;

public class ContextHandlerTests : IDisposable
{
    private readonly FakeModelServer _server = new();
    private readonly FakeUi _ui = new();
    private readonly SessionUsage _usage = new();
    private readonly HttpClient _http;

    public ContextHandlerTests()
    {
        _http = new HttpClient { BaseAddress = new Uri(_server.Endpoint) };
    }

    public void Dispose()
    {
        _http.Dispose();
        _server.Dispose();
    }

    private (ContextHandler Handler, ChatRequest Request, HarnessSettings Settings) Create(int contextSize, int maxTokens = 0, int modelCompactAt = 0, int globalCompactAt = 0, List<Message>? messages = null)
    {
        var settings = new HarnessSettings
        {
            UserSettings = new UserSettings { CompactAt = globalCompactAt },
            AppState = new AppState
            {
                ActiveModel = "fake",
                ActiveModelConfig = new ModelConfig { Id = "fake", ContextSize = contextSize, MaxTokens = maxTokens > 0 ? maxTokens : null, CompactAt = modelCompactAt }
            }
        };
        var request = new ChatRequest { Model = "fake", Messages = messages ?? [] };
        return (new ContextHandler(settings, request, _ui, new GenericBackend(), _http, _usage, new Logger.Logger()), request, settings);
    }

    private static Message M(string role, string content)
    {
        return new Message { Role = role, Content = content };
    }

    private static List<Message> Turns(int count, int charsPerMessage)
    {
        var messages = new List<Message> { M(Role.System, "sys") };
        for (int i = 1; i <= count; i++)
        {
            messages.Add(M(Role.User, $"u{i}" + new string('x', charsPerMessage)));
            messages.Add(M(Role.Assistant, $"a{i}" + new string('y', charsPerMessage)));
        }
        return messages;
    }

    [Fact]
    public void Budget_is_context_minus_max_tokens_minus_five_percent()
    {
        var (handler, _, _) = Create(1000, maxTokens: 100);

        Assert.Equal(850, handler.Budget());
        Assert.Equal(807, handler.Trigger());
    }

    [Fact]
    public void Unknown_context_size_gives_no_budget_and_no_trigger()
    {
        var (handler, _, _) = Create(0);

        Assert.Equal(0, handler.Budget());
        Assert.Equal(0, handler.Trigger());
    }

    [Fact]
    public void Compact_at_below_the_budget_is_the_trigger()
    {
        Assert.Equal(300, Create(1000, 100, modelCompactAt: 300).Handler.Trigger());
        Assert.Equal(850, Create(1000, 100, modelCompactAt: 300).Handler.Budget());
    }

    [Fact]
    public void Compact_at_above_the_budget_wins_up_to_context_minus_margin_and_a_sixteenth()
    {
        var (fits, _, _) = Create(1000, 100, modelCompactAt: 870);
        Assert.Equal(870, fits.Budget());
        Assert.Equal(870, fits.Trigger());

        var (capped, _, _) = Create(1000, 100, modelCompactAt: 5000);
        Assert.Equal(888, capped.Budget());
        Assert.Equal(888, capped.Trigger());
    }

    [Fact]
    public void Large_max_tokens_reserves_at_most_an_eighth_of_the_context()
    {
        var (handler, _, _) = Create(65536, maxTokens: 28672);

        Assert.Equal(65536 - 8192 - 3276, handler.Budget());
        Assert.Equal((int)((65536 - 8192 - 3276) * 0.95), handler.Trigger());
    }

    [Fact]
    public void Qwen_settings_compact_at_57000_applies()
    {
        var (handler, _, _) = Create(65536, maxTokens: 28672, modelCompactAt: 57000);

        Assert.Equal(57000, handler.Trigger());
    }

    [Fact]
    public void Reply_max_tokens_is_the_configured_value_when_there_is_room()
    {
        var (handler, _, _) = Create(65536, maxTokens: 28672, messages: [M(Role.User, "hi")]);

        Assert.Equal(28672, handler.ReplyMaxTokens());
    }

    [Fact]
    public void Reply_max_tokens_shrinks_to_the_room_left()
    {
        var (handler, _, _) = Create(65536, maxTokens: 28672, messages: [M(Role.User, new string('x', 50000 * 7 / 2))]);

        int? max = handler.ReplyMaxTokens();
        Assert.InRange(max!.Value, 1024, 65536 - 50000 - 3276);
        Assert.True(max < 28672);
    }

    [Fact]
    public void Reply_max_tokens_never_goes_below_1024()
    {
        var (handler, _, _) = Create(10000, maxTokens: 4000, messages: [M(Role.User, new string('x', 40000))]);

        Assert.Equal(1024, handler.ReplyMaxTokens());
    }

    [Fact]
    public void Reply_max_tokens_stays_unset_when_not_configured()
    {
        Assert.Null(Create(65536, messages: [M(Role.User, "hi")]).Handler.ReplyMaxTokens());
    }

    [Fact]
    public void Model_compact_at_wins_over_the_global_value()
    {
        Assert.Equal(200, Create(1000, 100, globalCompactAt: 200).Handler.Trigger());
        Assert.Equal(300, Create(1000, 100, modelCompactAt: 300, globalCompactAt: 200).Handler.Trigger());
    }

    [Fact]
    public void Cut_index_is_the_second_to_last_user_message()
    {
        var (handler, _, _) = Create(1000, messages: Turns(3, 1));

        Assert.Equal(3, handler.FindCutIndex());
    }

    [Fact]
    public void Cut_index_needs_two_user_messages()
    {
        var (handler, _, _) = Create(1000, messages: Turns(1, 1));

        Assert.Equal(-1, handler.FindCutIndex());
    }

    [Fact]
    public void Pass_1_stubs_old_tool_results_and_keeps_the_pairing_and_the_last_two_turns()
    {
        var messages = new List<Message> { M(Role.System, "sys"), M(Role.User, "u1") };
        messages.Add(new Message { Role = Role.Assistant, Content = "", ToolCalls = [new ToolCall { Id = "c1", Function = new FunctionCall { Name = "read_file", Arguments = "{\"path\":\"a.cs\"}" } }] });
        messages.Add(new Message { Role = Role.Tool, ToolCallId = "c1", Content = "line1\nline2\n" + new string('z', 200) });
        messages.Add(M(Role.Assistant, "a1"));
        messages.Add(M(Role.User, "u2"));
        messages.Add(new Message { Role = Role.Assistant, Content = "", ToolCalls = [new ToolCall { Id = "c2", Function = new FunctionCall { Name = "grep", Arguments = "{}" } }] });
        messages.Add(new Message { Role = Role.Tool, ToolCallId = "c2", Content = "kept result" });
        messages.Add(M(Role.User, "u3"));
        var (handler, request, _) = Create(1000, messages: messages);

        handler.StubOldToolResults();

        Assert.Equal("[removed to save space: read_file {\"path\":\"a.cs\"}, 3 lines — call again if needed]", request.Messages![3].Content);
        Assert.Equal("c1", request.Messages[3].ToolCallId);
        Assert.Equal("kept result", request.Messages[7].Content);
    }

    [Fact]
    public void Pass_1_keeps_an_old_tool_result_that_is_shorter_than_its_stub()
    {
        var messages = new List<Message> { M(Role.System, "sys"), M(Role.User, "u1") };
        messages.Add(new Message { Role = Role.Assistant, Content = "", ToolCalls = [new ToolCall { Id = "c1", Function = new FunctionCall { Name = "edit_file", Arguments = "{\"path\":\"a.cs\"}" } }] });
        messages.Add(new Message { Role = Role.Tool, ToolCallId = "c1", Content = "ok: done" });
        messages.Add(M(Role.Assistant, "a1"));
        messages.Add(M(Role.User, "u2"));
        messages.Add(M(Role.Assistant, "a2"));
        messages.Add(M(Role.User, "u3"));
        var (handler, request, _) = Create(1000, messages: messages);

        handler.StubOldToolResults();

        Assert.Equal("ok: done", request.Messages![3].Content);
    }

    [Fact]
    public async Task Tool_definitions_count_against_the_room_for_one_summary_request()
    {
        _server.Reply("S1").Reply("S2");
        var messages = Turns(3, 1500);
        messages.Add(M(Role.User, "u4"));
        var (handler, request, _) = Create(4000, messages: messages);
        request.Tools = [new Tool { Type = "function", Function = new FunctionDefinition { Name = "t", Description = new string('d', 3500) } }];

        var outcome = await handler.CompactAsync(0, null, CompactReason.Command, TestContext.Current.CancellationToken);

        Assert.True(outcome.Summarized);
        Assert.Equal(2, _server.Requests.Count);
        Assert.StartsWith("[Summary of the earlier conversation] S2", request.Messages![1].Content);
    }

    [Fact]
    public async Task One_summary_request_replaces_the_old_turns_and_keeps_the_last_two()
    {
        _server.Reply("SUMMARY");
        var (handler, request, _) = Create(40000, messages: Turns(3, 5));
        request.Messages!.Add(M(Role.User, "u4"));

        var outcome = await handler.CompactAsync(0, null, CompactReason.Command, TestContext.Current.CancellationToken);

        Assert.True(outcome.Summarized);
        Assert.Equal(["system", "user", "assistant", "user"], request.Messages.Select(m => m.Role));
        Assert.StartsWith("[Summary of the earlier conversation] SUMMARY\n\n[End of summary]\n\nu3", request.Messages[1].Content);
        Assert.Equal(1, _usage.Compactions);
        var sent = _server.MessagesOf(0);
        Assert.Equal("user", (string?)sent[^1]!["role"]);
        Assert.Contains("Mistakes not to repeat", (string?)sent[^1]!["content"]);
        Assert.Contains("compact", _ui.Busies.Select(b => b.ToLowerInvariant()).First());
    }

    [Fact]
    public async Task Focus_text_goes_into_the_summary_prompt()
    {
        _server.Reply("SUMMARY");
        var (handler, request, _) = Create(40000, messages: Turns(3, 5));

        await handler.CompactAsync(0, "the database schema", CompactReason.Command, TestContext.Current.CancellationToken);

        Assert.Contains("Keep details about: the database schema.", (string?)_server.MessagesOf(0)[^1]!["content"]);
    }

    [Fact]
    public async Task A_summary_request_counts_in_the_session_usage()
    {
        _server.ReplyRaw("""{"choices":[{"message":{"role":"assistant","content":"S"}}],"usage":{"prompt_tokens":100,"completion_tokens":20}}""");
        var (handler, _, _) = Create(40000, messages: Turns(3, 5));

        await handler.CompactAsync(0, null, CompactReason.Command, TestContext.Current.CancellationToken);

        Assert.Equal(1, _usage.Models["fake"].Requests);
        Assert.Equal(100, _usage.Models["fake"].Input);
        Assert.Equal(20, _usage.Models["fake"].Output);
    }

    [Fact]
    public async Task An_old_part_that_does_not_fit_is_summarized_in_chunks_that_split_at_turn_boundaries()
    {
        _server.Reply("S1").Reply("S2").Reply("S3").Reply("S4");
        var messages = Turns(7, 1500);
        messages.Add(M(Role.User, "u8"));
        messages.Add(M(Role.Assistant, "a8"));
        messages.Add(M(Role.User, "u9"));
        var (handler, request, _) = Create(4000, messages: messages);

        var outcome = await handler.CompactAsync(0, null, CompactReason.Command, TestContext.Current.CancellationToken);

        Assert.True(outcome.Summarized);
        Assert.Equal(4, _server.Requests.Count);
        for (int i = 0; i < 4; i++)
        {
            var sent = _server.MessagesOf(i);
            Assert.Equal("system", (string?)sent[0]!["role"]);
            Assert.Equal("user", (string?)sent[1]!["role"]);
            Assert.Equal(i == 0, ((string?)sent[1]!["content"])!.StartsWith("u1"));
            Assert.Equal(i > 0, ((string?)sent[1]!["content"])!.StartsWith("[Summary of the earlier conversation] S" + i));
            Assert.Equal(i == 0 ? 6 : i == 3 ? 4 : 6, sent.Count);
        }
        Assert.Equal(["system", "user", "assistant", "user"], request.Messages!.Select(m => m.Role));
        Assert.StartsWith("[Summary of the earlier conversation] S4\n\n", request.Messages![1].Content);
        Assert.Equal(1, _usage.Compactions);
    }

    [Fact]
    public async Task A_turn_larger_than_one_summary_request_is_dropped_with_a_note()
    {
        _server.Reply("S1");
        var messages = new List<Message> { M(Role.System, "sys") };
        messages.Add(M(Role.User, "huge" + new string('x', 20000)));
        messages.Add(M(Role.Assistant, "a1"));
        messages.Add(M(Role.User, "small"));
        messages.Add(M(Role.Assistant, "a2"));
        messages.Add(M(Role.User, "u3"));
        messages.Add(M(Role.Assistant, "a3"));
        messages.Add(M(Role.User, "u4"));
        var (handler, request, _) = Create(4000, messages: messages);

        var outcome = await handler.CompactAsync(0, null, CompactReason.Command, TestContext.Current.CancellationToken);

        Assert.True(outcome.Summarized);
        Assert.Single(_server.Requests);
        Assert.StartsWith("[Summary of the earlier conversation] S1\n[1 earlier turn dropped]\n\n", request.Messages![1].Content);
    }

    [Fact]
    public async Task A_rejected_summary_request_drops_the_oldest_turns_with_a_note()
    {
        _server.Fail(400, """{"error":{"code":"context_length_exceeded","message":"too big"}}""");
        var (handler, request, _) = Create(40000, messages: Turns(3, 5));

        var outcome = await handler.CompactAsync(0, null, CompactReason.Command, TestContext.Current.CancellationToken);

        Assert.True(outcome.Summarized);
        Assert.StartsWith("[1 earlier turn dropped]\n\n", request.Messages![1].Content);
    }

    [Theory]
    [InlineData(400, "credit balance too low")]
    [InlineData(401, "invalid api key")]
    [InlineData(404, "model not found")]
    [InlineData(500, "boom")]
    public async Task A_summary_request_that_fails_for_another_reason_keeps_the_history(int status, string body)
    {
        _server.Fail(status, body);
        var (handler, request, _) = Create(40000, messages: Turns(3, 5));
        var before = request.Messages!.Select(m => m.Content).ToList();

        var outcome = await handler.CompactAsync(0, null, CompactReason.Command, TestContext.Current.CancellationToken);

        Assert.False(outcome.Changed);
        Assert.NotNull(outcome.Error);
        Assert.Equal(before, request.Messages!.Select(m => m.Content));
    }

    [Fact]
    public async Task A_network_failure_keeps_the_history_and_reports_the_error()
    {
        var (handler, request, _) = Create(40000, messages: Turns(3, 5));
        int count = request.Messages!.Count;
        _http.BaseAddress = new Uri("http://localhost:1/");

        var outcome = await handler.CompactAsync(0, null, CompactReason.Command, TestContext.Current.CancellationToken);

        Assert.False(outcome.Changed);
        Assert.NotNull(outcome.Error);
        Assert.Equal(count, request.Messages.Count);
    }

    [Fact]
    public async Task Kept_turns_that_alone_fill_the_budget_give_a_reset_hint()
    {
        var (handler, request, _) = Create(1000, messages: Turns(3, 2000));

        var outcome = await handler.CompactAsync(0, null, CompactReason.Command, TestContext.Current.CancellationToken);

        Assert.False(outcome.Changed);
        Assert.Contains("/reset", outcome.Error);
        Assert.Empty(_server.Requests);
    }

    private static List<Message> OneLongTurn(int rounds, int charsPerResult)
    {
        var messages = new List<Message> { M(Role.System, "sys"), M(Role.User, "fix the bug") };
        for (int i = 1; i <= rounds; i++)
        {
            messages.Add(new Message { Role = Role.Assistant, Content = "", ToolCalls = [new ToolCall { Id = $"c{i}", Function = new FunctionCall { Name = "read_file", Arguments = "{}" } }] });
            messages.Add(new Message { Role = Role.Tool, ToolCallId = $"c{i}", Content = $"r{i}" + new string('z', charsPerResult) });
        }
        return messages;
    }

    [Fact]
    public void Turn_cut_index_is_an_assistant_message_and_needs_two_rounds()
    {
        Assert.Equal(-1, Create(1000, messages: OneLongTurn(1, 5)).Handler.FindTurnCutIndex());

        int cut = Create(1000, messages: OneLongTurn(4, 5)).Handler.FindTurnCutIndex();

        Assert.True(cut >= 4);
        Assert.Equal(Role.Assistant, OneLongTurn(4, 5)[cut].Role);
    }

    [Fact]
    public void Turn_cut_index_keeps_only_the_rounds_that_fit_a_quarter_of_the_trigger()
    {
        var (handler, _, _) = Create(1000, messages: OneLongTurn(6, 300));

        Assert.Equal(10, handler.FindTurnCutIndex());
    }

    [Fact]
    public async Task A_single_long_turn_is_summarized_into_the_task_message_and_keeps_the_last_rounds()
    {
        _server.Reply("SUMMARY");
        var (handler, request, _) = Create(2000, messages: OneLongTurn(6, 600));

        var outcome = await handler.CompactAsync(0, null, CompactReason.Command, TestContext.Current.CancellationToken);

        Assert.True(outcome.Summarized);
        Assert.True(outcome.InTurn);
        Assert.Equal(["system", "user", "assistant", "tool", "assistant", "tool"], request.Messages!.Select(m => m.Role));
        Assert.StartsWith("fix the bug\n\n[Summary of the earlier steps of this task] SUMMARY", request.Messages?[1].Content);
        Assert.Equal(request.Messages?[2].ToolCalls![0].Id, request.Messages?[3].ToolCallId);
        Assert.Equal("r6", request.Messages?[5].Content![..2]);
    }

    [Fact]
    public async Task A_second_in_turn_summary_replaces_the_first()
    {
        _server.Reply("S1").Reply("S2");
        var (handler, request, _) = Create(2000, messages: OneLongTurn(6, 600));
        await handler.CompactAsync(0, null, CompactReason.Command, TestContext.Current.CancellationToken);
        for (int i = 7; i <= 10; i++)
        {
            request.Messages!.Add(new Message { Role = Role.Assistant, Content = "", ToolCalls = [new ToolCall { Id = $"c{i}", Function = new FunctionCall { Name = "read_file", Arguments = "{}" } }] });
            request.Messages.Add(new Message { Role = Role.Tool, ToolCallId = $"c{i}", Content = $"r{i}" + new string('z', 600) });
        }

        await handler.CompactAsync(0, null, CompactReason.Command, TestContext.Current.CancellationToken);

        Assert.Equal("fix the bug\n\n[Summary of the earlier steps of this task] S2", request.Messages![1].Content);
        Assert.Contains("[Summary of the earlier steps of this task] S1", (string?)_server.MessagesOf(1)[1]!["content"]);
    }

    [Fact]
    public async Task Auto_compaction_works_inside_a_single_long_turn()
    {
        _server.Reply("S");
        var (handler, request, _) = Create(2000, messages: OneLongTurn(6, 600));

        var outcome = await handler.VerifyAutoCompact(1900, TestContext.Current.CancellationToken);

        Assert.True(outcome!.Summarized);
        Assert.True(outcome.InTurn);
        Assert.Contains("[Summary of the earlier steps of this task] S", request.Messages![1].Content);
    }

    [Fact]
    public async Task A_single_round_turn_has_nothing_to_summarize()
    {
        var (handler, request, _) = Create(2000, messages: OneLongTurn(1, 300));

        var outcome = await handler.CompactAsync(0, null, CompactReason.Command, TestContext.Current.CancellationToken);

        Assert.False(outcome.Changed);
        Assert.Empty(_server.Requests);
        Assert.Equal(4, request.Messages!.Count);
    }

    [Fact]
    public async Task The_summary_request_turns_thinking_off_and_starts_with_the_system_prompt()
    {
        _server.Reply("S");
        var (handler, _, _) = Create(40000, messages: Turns(3, 5));

        await handler.CompactAsync(0, null, CompactReason.Command, TestContext.Current.CancellationToken);

        Assert.False((bool?)_server.Requests[0]["chat_template_kwargs"]?["enable_thinking"]);
        Assert.Equal("off", (string?)_server.Requests[0]["chat_template_kwargs"]?["reasoning_effort"]);
        Assert.Equal("system", (string?)_server.MessagesOf(0)[0]!["role"]);
        Assert.Equal("sys", (string?)_server.MessagesOf(0)[0]!["content"]);
    }

    [Fact]
    public async Task Compaction_drops_the_reasoning_of_older_replies_and_keeps_the_last()
    {
        var messages = OneLongTurn(6, 50);
        foreach (var message in messages.Where(m => m.Role == Role.Assistant))
        {
            message.ReasoningContent = new string('t', 600);
        }
        var (handler, request, _) = Create(2000, messages: messages);

        var outcome = await handler.VerifyAutoCompact(1900, TestContext.Current.CancellationToken);

        Assert.True(outcome!.Changed);
        Assert.False(outcome.Summarized);
        Assert.Empty(_server.Requests);
        var replies = request.Messages!.Where(m => m.Role == Role.Assistant).ToList();
        Assert.All(replies[..^1], m => Assert.Null(m.ReasoningContent));
        Assert.Equal(600, replies[^1].ReasoningContent!.Length);
    }

    [Fact]
    public void The_estimate_counts_reasoning_only_after_the_last_user_message()
    {
        List<Message> Build(string? earlier, string? current) =>
        [
            M(Role.System, "sys"),
            M(Role.User, "u1"),
            new Message { Role = Role.Assistant, Content = "a1", ReasoningContent = earlier },
            M(Role.User, "u2"),
            new Message { Role = Role.Assistant, Content = "a2", ReasoningContent = current }
        ];
        string thinking = new('t', 700);

        int both = Create(40000, messages: Build(thinking, thinking)).Handler.EstimateUsed();
        int lastOnly = Create(40000, messages: Build(null, thinking)).Handler.EstimateUsed();
        int none = Create(40000, messages: Build(null, null)).Handler.EstimateUsed();

        Assert.Equal(lastOnly, both);
        Assert.Equal(none + 200, lastOnly);
    }

    private static List<Message> OneStepWithHugeResults(int calls, int charsPerResult)
    {
        var messages = new List<Message> { M(Role.System, "sys"), M(Role.User, "read everything") };
        var toolCalls = new List<ToolCall>();
        for (int i = 1; i <= calls; i++)
        {
            toolCalls.Add(new ToolCall { Id = $"c{i}", Function = new FunctionCall { Name = "read_file", Arguments = $"{{\"path\":\"f{i}.cs\"}}" } });
        }
        messages.Add(new Message { Role = Role.Assistant, Content = "", ToolCalls = toolCalls });
        for (int i = 1; i <= calls; i++)
        {
            messages.Add(new Message { Role = Role.Tool, ToolCallId = $"c{i}", Content = $"r{i}" + new string('z', charsPerResult) });
        }
        return messages;
    }

    [Fact]
    public void Pass_1_over_the_whole_history_stubs_the_results_of_the_current_turn()
    {
        var (handler, request, _) = Create(2000, messages: OneStepWithHugeResults(2, 500));

        handler.StubOldToolResults(wholeHistory: true);

        Assert.StartsWith("[removed to save space: read_file", request.Messages![3].Content);
        Assert.StartsWith("[removed to save space: read_file", request.Messages[4].Content);
        Assert.Equal("c2", request.Messages[4].ToolCallId);
    }

    [Fact]
    public async Task A_step_too_large_to_keep_is_stubbed_instead_of_giving_a_reset_hint()
    {
        var (handler, request, _) = Create(2000, messages: OneStepWithHugeResults(3, 3000));
        request.Messages!.Add(M(Role.User, "how many exchanges?"));

        var outcome = await handler.CompactAsync(0, null, CompactReason.Command, TestContext.Current.CancellationToken);

        Assert.True(outcome.Changed);
        Assert.False(outcome.Summarized);
        Assert.Null(outcome.Error);
        Assert.Empty(_server.Requests);
        Assert.All(request.Messages.Where(m => m.Role == Role.Tool), m => Assert.StartsWith("[removed to save space", m.Content));
        Assert.Equal("how many exchanges?", request.Messages[^1].Content);
    }

    [Fact]
    public async Task A_full_server_stubs_the_results_even_when_the_estimate_is_below_the_trigger()
    {
        var (quiet, quietRequest, _) = Create(40000, messages: OneStepWithHugeResults(2, 500));
        quietRequest.Messages!.Add(M(Role.User, "next"));
        var (handler, request, _) = Create(40000, messages: OneStepWithHugeResults(2, 500));
        request.Messages!.Add(M(Role.User, "next"));

        var quietOutcome = await quiet.CompactAsync(0, null, CompactReason.Command, TestContext.Current.CancellationToken);
        var outcome = await handler.CompactAsync(0, null, CompactReason.ServerFull, TestContext.Current.CancellationToken);

        Assert.False(quietOutcome.Changed);
        Assert.True(outcome.Changed);
        Assert.Empty(_server.Requests);
        Assert.All(request.Messages.Where(m => m.Role == Role.Tool), m => Assert.StartsWith("[removed to save space", m.Content));
    }

    [Fact]
    public async Task A_huge_last_round_inside_a_turn_is_stubbed_when_the_summary_cannot_fit()
    {
        var messages = OneLongTurn(3, 50);
        messages.Add(new Message { Role = Role.Assistant, Content = "", ToolCalls = [new ToolCall { Id = "big", Function = new FunctionCall { Name = "read_file", Arguments = "{}" } }] });
        messages.Add(new Message { Role = Role.Tool, ToolCallId = "big", Content = new string('z', 8000) });
        var (handler, request, _) = Create(2000, messages: messages);

        var outcome = await handler.CompactAsync(0, null, CompactReason.Command, TestContext.Current.CancellationToken);

        Assert.True(outcome.Changed);
        Assert.Empty(_server.Requests);
        Assert.StartsWith("[removed to save space", request.Messages![^1].Content);
    }

    [Fact]
    public void A_tool_result_fits_only_inside_the_budget_and_half_of_it_per_step()
    {
        var (handler, request, _) = Create(1000, maxTokens: 100, messages: OneStepWithHugeResults(1, 700));

        Assert.True(handler.ToolResultFits(new string('a', 350), 100));
        Assert.False(handler.ToolResultFits(new string('a', 1400), 100));
        Assert.False(handler.ToolResultFits(new string('a', 350), 750));
        Assert.True(Create(0, messages: OneStepWithHugeResults(1, 700)).Handler.ToolResultFits(new string('a', 100000), 0));
    }

    [Fact]
    public async Task Auto_compaction_percentage_counts_the_new_messages()
    {
        _server.Reply("S");
        var messages = Turns(3, 5);
        messages.Add(M(Role.User, new string('n', 1500)));
        var (handler, _, _) = Create(1000, messages: messages);

        await handler.VerifyAutoCompact(500, TestContext.Current.CancellationToken);

        Assert.Contains(_ui.Infos, i => i.Contains("93 % full"));
    }

    [Fact]
    public async Task Auto_compaction_stays_quiet_below_the_trigger()
    {
        var (handler, request, _) = Create(40000, messages: Turns(3, 5));

        var outcome = await handler.VerifyAutoCompact(1000, TestContext.Current.CancellationToken);

        Assert.Null(outcome);
        Assert.Empty(_server.Requests);
    }

    [Fact]
    public async Task Auto_compaction_can_be_switched_off()
    {
        var (handler, request, settings) = Create(1000, messages: Turns(3, 5));
        settings.UserSettings.AutoCompact = false;

        var outcome = await handler.VerifyAutoCompact(990, TestContext.Current.CancellationToken);

        Assert.Null(outcome);
        Assert.Empty(_server.Requests);
    }

    [Fact]
    public async Task Auto_compaction_model_override_beats_the_global_setting()
    {
        var (handler, _, settings) = Create(1000, messages: Turns(3, 5));
        settings.AppState.ModelAutoCompact["fake"] = false;

        var outcome = await handler.VerifyAutoCompact(990, TestContext.Current.CancellationToken);

        Assert.Null(outcome);
        Assert.Empty(_server.Requests);
    }

    [Fact]
    public async Task Auto_compaction_model_override_turns_it_on_when_global_is_off()
    {
        var (handler, _, settings) = Create(1000, messages: Turns(3, 5));
        settings.UserSettings.AutoCompact = false;
        settings.AppState.ModelAutoCompact["fake"] = true;

        var outcome = await handler.VerifyAutoCompact(950, TestContext.Current.CancellationToken);

        Assert.NotNull(outcome);
    }

    [Fact]
    public async Task Auto_compaction_override_for_another_model_is_ignored()
    {
        var (handler, _, settings) = Create(1000, messages: Turns(3, 5));
        settings.AppState.ModelAutoCompact["other"] = false;

        var outcome = await handler.VerifyAutoCompact(950, TestContext.Current.CancellationToken);

        Assert.NotNull(outcome);
    }

    [Fact]
    public async Task Auto_compaction_with_an_unknown_context_size_warns_once()
    {
        var (handler, _, _) = Create(0, messages: Turns(3, 5));

        await handler.VerifyAutoCompact(100, TestContext.Current.CancellationToken);
        await handler.VerifyAutoCompact(100, TestContext.Current.CancellationToken);

        Assert.Single(_ui.Warnings);
    }

    [Fact]
    public async Task Auto_compaction_over_the_trigger_shows_the_percentage_and_summarizes()
    {
        _server.Reply("S");
        var (handler, request, _) = Create(1000, messages: Turns(3, 5));

        var outcome = await handler.VerifyAutoCompact(950, TestContext.Current.CancellationToken);

        Assert.True(outcome!.Summarized);
        Assert.Contains(_ui.Infos, i => i.Contains("95 % full"));
        Assert.Contains(_ui.Infos, i => i.StartsWith("Compacted "));
    }

    [Fact]
    public async Task Compaction_info_starts_from_the_server_count_and_ends_at_the_footer_estimate()
    {
        _server.Reply("S");
        var (handler, _, _) = Create(100000, messages: Turns(3, 3500));

        await handler.CompactAsync(50000, null, CompactReason.Command, TestContext.Current.CancellationToken);

        int after = handler.EstimateUsed();
        string expected = after >= 1000 ? $"{(after + 500) / 1000}k" : after.ToString();
        Assert.True(after < 48000);
        Assert.Contains(_ui.Infos, i => i.StartsWith($"Compacted 50k -> {expected} tokens."));
    }

    [Fact]
    public async Task Server_busy_during_a_summary_keeps_the_messages_and_reports_the_error()
    {
        for (int i = 0; i <= RateLimit.MaxRetries; i++)
        {
            _server.Fail(503, "{\"error\":{\"details\":[{\"retryDelay\":\"0s\"}]}}");
        }
        var (handler, request, _) = Create(100000, messages: Turns(3, 3500));
        int before = request.Messages!.Count;

        CompactOutcome outcome = await handler.CompactAsync(50000, null, CompactReason.Command, TestContext.Current.CancellationToken);

        Assert.False(outcome.Changed);
        Assert.StartsWith("Server busy", outcome.Error);
        Assert.Equal(before, request.Messages.Count);
    }

    [Fact]
    public async Task Rate_limit_during_a_summary_keeps_the_messages_and_reports_the_error()
    {
        for (int i = 0; i <= RateLimit.MaxRetries; i++)
        {
            _server.Fail(429, "{\"error\":{\"details\":[{\"retryDelay\":\"0s\"}]}}");
        }
        var (handler, request, _) = Create(100000, messages: Turns(3, 3500));
        int before = request.Messages!.Count;

        CompactOutcome outcome = await handler.CompactAsync(50000, null, CompactReason.Command, TestContext.Current.CancellationToken);

        Assert.False(outcome.Changed);
        Assert.StartsWith("Rate limit reached", outcome.Error);
        Assert.Equal(before, request.Messages.Count);
        Assert.Contains("Compacting", _ui.Busies);
    }

    [Fact]
    public void Describe_lists_used_budget_trigger_and_the_parts()
    {
        var (handler, _, _) = Create(1000, 100, messages: Turns(2, 50));

        var text = handler.Describe(400);

        Assert.Contains("used 400", text);
        Assert.Contains("budget 850", text);
        Assert.Contains("compaction at 807", text);
        Assert.Contains("system + tools", text);
        Assert.Contains("history", text);
    }

    private static ImagePart Img(string name, int w, int h) => new() { MediaType = "image/png", Base64 = "QUJD", Name = name, Bytes = 3, Width = w, Height = h };

    [Fact]
    public void Images_count_as_width_times_height_over_750_up_to_1600_tokens_and_1500_when_unknown()
    {
        var plain = Create(1000, messages: [M(Role.System, "sys"), M(Role.User, "hi")]);
        int baseline = plain.Handler.EstimateUsed();

        int Used(params ImagePart[] images)
        {
            var created = Create(1000, messages: [M(Role.System, "sys"), new Message { Role = Role.User, Content = "hi", Images = images }]);
            return created.Handler.EstimateUsed() - baseline;
        }

        Assert.Equal(300, Used(Img("a", 750, 300)));
        Assert.Equal(1600, Used(Img("b", 4000, 4000)));
        Assert.Equal(1500, Used(Img("c", 0, 0)));
        Assert.Equal(1900, Used(Img("a", 750, 300), Img("b", 4000, 4000)) - 0);
    }

    [Fact]
    public void Stubbing_old_results_removes_images_from_old_turns_and_keeps_the_last_two()
    {
        var messages = new List<Message>
        {
            M(Role.System, "sys"),
            new() { Role = Role.User, Content = "u1", Images = [Img("old.png", 640, 480)] },
            M(Role.Assistant, "a1"),
            new() { Role = Role.User, Content = "u2", Images = [Img("mid.png", 10, 10)] },
            M(Role.Assistant, "a2"),
            new() { Role = Role.User, Content = "u3", Images = [Img("new.png", 10, 10)] },
        };
        var (handler, request, _) = Create(1000, messages: messages);

        handler.StubOldToolResults();

        Assert.Null(request.Messages![1].Images);
        Assert.StartsWith("u1", request.Messages[1].Content);
        Assert.Contains("[image removed: old.png, 640×480 — add the image again if needed]", request.Messages[1].Content);
        Assert.NotNull(request.Messages[3].Images);
        Assert.NotNull(request.Messages[5].Images);
    }

    [Fact]
    public async Task Summary_requests_carry_no_image_data()
    {
        _server.Reply("SUMMARY");
        var messages = Turns(3, 5);
        messages[1] = messages[1] with { Images = [Img("shot.png", 640, 480)] };
        var (handler, request, _) = Create(40000, messages: messages);
        request.Messages!.Add(M(Role.User, "u4"));

        var outcome = await handler.CompactAsync(0, null, CompactReason.Command, TestContext.Current.CancellationToken);

        Assert.True(outcome.Summarized);
        var sent = _server.MessagesOf(0);
        Assert.All(sent, m => Assert.Equal(System.Text.Json.JsonValueKind.String, m!["content"]!.GetValueKind()));
        Assert.Contains("[image removed: shot.png", (string?)sent[1]!["content"]);
    }

    [Fact]
    public async Task The_first_message_of_a_summary_chunk_loses_its_images_too()
    {
        _server.Reply("SUMMARY");
        var messages = OneLongTurn(6, 600);
        messages[1] = messages[1] with { Images = [Img("shot.png", 10, 10)] };
        var (handler, _, _) = Create(2000, messages: messages);

        var outcome = await handler.CompactAsync(0, null, CompactReason.Command, TestContext.Current.CancellationToken);

        Assert.True(outcome.Summarized);
        Assert.All(_server.MessagesOf(0), m => Assert.Equal(System.Text.Json.JsonValueKind.String, m!["content"]!.GetValueKind()));
    }

    [Fact]
    public async Task A_turn_with_an_image_is_not_dropped_for_the_image_tokens()
    {
        _server.Reply("SUMMARY");
        var messages = Turns(3, 5);
        messages[1] = messages[1] with { Images = [Img("big.png", 4000, 4000)] };
        var (handler, request, _) = Create(3000, messages: messages);
        request.Messages!.Add(M(Role.User, "u4"));

        var outcome = await handler.CompactAsync(0, null, CompactReason.Command, TestContext.Current.CancellationToken);

        Assert.True(outcome.Summarized);
        Assert.DoesNotContain("dropped", request.Messages[1].Content ?? "", StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Stubbing_the_whole_history_keeps_the_images_of_the_current_user_message()
    {
        var messages = new List<Message>
        {
            M(Role.System, "sys"),
            new() { Role = Role.User, Content = "u1", Images = [Img("old.png", 10, 10)] },
            M(Role.Assistant, "a1"),
            new() { Role = Role.User, Content = "u2", Images = [Img("now.png", 10, 10)] },
        };
        var (handler, request, _) = Create(1000, messages: messages);

        handler.StubOldToolResults(wholeHistory: true);

        Assert.Null(request.Messages![1].Images);
        Assert.Equal("now.png", Assert.Single(request.Messages[3].Images!).Name);
    }

    private TurnHistory TurnOver(ChatRequest request)
    {
        var session = new SessionData();
        return new TurnHistory(request, session, new TurnImages(session, new AppState(), _ui), _ui);
    }

    [Fact]
    public async Task Compaction_during_a_turn_with_steering_messages_keeps_the_turn_start_on_the_task()
    {
        _server.Reply("SUMMARY");
        var (handler, request, _) = Create(40000, messages: Turns(2, 5));
        var turn = TurnOver(request);
        handler.TurnStart = () => turn.Start;
        turn.BeginTurn();
        turn.AddUserMessage("the task", []);
        request.Messages!.Add(new Message { Role = Role.Assistant, Content = "", ToolCalls = [new ToolCall { Id = "c1", Function = new FunctionCall { Name = "read_file", Arguments = "{}" } }] });
        request.Messages.Add(new Message { Role = Role.Tool, ToolCallId = "c1", Content = "r1" });
        request.Messages.Add(M(Role.User, "steer 1"));
        request.Messages.Add(M(Role.Assistant, "a"));
        request.Messages.Add(M(Role.User, "steer 2"));
        int countBefore = request.Messages.Count;

        var outcome = await handler.CompactAsync(0, null, CompactReason.Command, TestContext.Current.CancellationToken);
        turn.Compacted(outcome, countBefore);

        Assert.InRange(turn.Start, 0, request.Messages.Count - 1);
        Assert.Contains("the task", request.Messages[turn.Start].Content);
    }

    [Fact]
    public async Task Compaction_after_two_cut_off_notes_keeps_the_turn_start_on_the_task()
    {
        _server.Reply("SUMMARY");
        var (handler, request, _) = Create(40000, messages: Turns(2, 5));
        var turn = TurnOver(request);
        handler.TurnStart = () => turn.Start;
        turn.BeginTurn();
        turn.AddUserMessage("the task", []);
        request.Messages!.Add(M(Role.Assistant, "half"));
        request.Messages.Add(M(Role.User, AgenticLoop.HeadlessCutOffNote));
        request.Messages.Add(M(Role.Assistant, "half again"));
        request.Messages.Add(M(Role.User, AgenticLoop.HeadlessCutOffNote));
        int countBefore = request.Messages.Count;

        var outcome = await handler.CompactAsync(0, null, CompactReason.Command, TestContext.Current.CancellationToken);
        turn.Compacted(outcome, countBefore);

        Assert.InRange(turn.Start, 0, request.Messages.Count - 1);
        Assert.Contains("the task", request.Messages[turn.Start].Content);
    }

    [Fact]
    public async Task In_turn_summary_request_starts_with_a_user_message_when_the_task_message_is_too_large_for_a_chunk()
    {
        _server.Reply("SUMMARY");
        var messages = new List<Message> { M(Role.System, "sys"), M(Role.User, "task" + new string('x', 54000)) };
        for (int i = 1; i <= 6; i++)
        {
            messages.Add(new Message { Role = Role.Assistant, Content = "", ToolCalls = [new ToolCall { Id = $"c{i}", Function = new FunctionCall { Name = "read_file", Arguments = "{}" } }] });
            messages.Add(new Message { Role = Role.Tool, ToolCallId = $"c{i}", Content = $"r{i}" + new string('z', 100) });
        }
        var (handler, _, _) = Create(20000, messages: messages);

        await handler.CompactAsync(0, null, CompactReason.Command, TestContext.Current.CancellationToken);

        var sent = _server.MessagesOf(0);
        Assert.Equal("system", (string?)sent[0]!["role"]);
        Assert.Equal("user", (string?)sent[1]!["role"]);
    }

    [Fact]
    public async Task Auto_compaction_without_server_usage_counts_each_message_once()
    {
        _server.Reply("SUMMARY");
        var messages = Turns(3, 3000);
        messages.Add(M(Role.User, "u4" + new string('x', 3000)));
        int all = Create(40000, messages: messages).Handler.EstimateUsed();
        int withoutLast = Create(40000, messages: messages[..^1]).Handler.EstimateUsed();
        int compactAt = all + (all - withoutLast) / 2;
        var (handler, request, _) = Create(40000, modelCompactAt: compactAt, messages: messages);
        var turn = TurnOver(request);
        var compaction = new Compaction(request, turn, () => handler, _ui, new Reporter(_ui, new Logger.Logger()), () => { });

        await compaction.AutoAsync(TestContext.Current.CancellationToken);

        Assert.Empty(_server.Requests);
        Assert.Equal(8, request.Messages!.Count);
    }

    [Fact]
    public void Turn_cut_index_follows_compact_at_not_the_large_context()
    {
        var (handler, _, _) = Create(1_000_000, modelCompactAt: 950, messages: OneLongTurn(20, 300));

        Assert.Equal(38, handler.FindTurnCutIndex());
    }

    [Fact]
    public async Task Auto_compaction_pauses_for_the_turn_after_two_summaries_in_a_row()
    {
        _server.Reply("S1");
        _server.Reply("S2");
        _server.Reply("S3");
        var (handler, request, _) = Create(20000, modelCompactAt: 2000, messages: OneLongTurn(12, 600));
        var turn = TurnOver(request);
        var compaction = new Compaction(request, turn, () => handler, _ui, new Reporter(_ui, new Logger.Logger()), () => { });
        var ct = TestContext.Current.CancellationToken;

        for (int step = 0; step < 3; step++)
        {
            compaction.Timings = new Timings { PromptN = 2100, CacheN = 0, PredictedN = 0 };
            await compaction.AutoAsync(ct);
            request.Messages!.Add(new Message { Role = Role.Assistant, Content = "", ToolCalls = [new ToolCall { Id = $"s{step}", Function = new FunctionCall { Name = "read_file", Arguments = "{}" } }] });
            request.Messages.Add(new Message { Role = Role.Tool, ToolCallId = $"s{step}", Content = new string('z', 600) });
        }

        Assert.Equal(2, _server.Requests.Count);
        Assert.Single(_ui.Warnings, w => w.Contains("paused until your next message"));

        compaction.NewTurn();
        compaction.Timings = new Timings { PromptN = 2100, CacheN = 0, PredictedN = 0 };
        await compaction.AutoAsync(ct);

        Assert.Equal(3, _server.Requests.Count);
    }

    [Fact]
    public async Task In_turn_compaction_after_a_steering_message_still_summarizes_earlier_rounds()
    {
        _server.Reply("SUMMARY");
        var messages = new List<Message> { M(Role.System, "sys"), M(Role.User, "the task") };
        for (int i = 1; i <= 4; i++)
        {
            messages.Add(new Message { Role = Role.Assistant, Content = "", ToolCalls = [new ToolCall { Id = $"c{i}", Function = new FunctionCall { Name = "read_file", Arguments = "{}" } }] });
            messages.Add(new Message { Role = Role.Tool, ToolCallId = $"c{i}", Content = $"r{i}" + new string('z', 400) });
        }
        messages.Add(M(Role.User, "steer"));
        messages.Add(new Message { Role = Role.Assistant, Content = "", ToolCalls = [new ToolCall { Id = "c5", Function = new FunctionCall { Name = "read_file", Arguments = "{}" } }] });
        messages.Add(new Message { Role = Role.Tool, ToolCallId = "c5", Content = "r5" });
        var (handler, request, _) = Create(20000, modelCompactAt: 1000, messages: messages);
        handler.TurnStart = () => 1;
        int countBefore = messages.Count;

        var outcome = await handler.CompactAsync(0, null, CompactReason.Command, TestContext.Current.CancellationToken);

        Assert.True(outcome.Changed);
        Assert.True(outcome.Summarized);
        Assert.True(outcome.InTurn);
        Assert.Contains("SUMMARY", request.Messages![1].Content);
        Assert.True(request.Messages.Count < countBefore);
    }

    [Fact]
    public async Task Auto_compaction_falls_back_to_estimate_after_reset_when_usage_was_seen()
    {
        _server.Reply("SUMMARY");
        var messages = Turns(4, 3000);
        var (handler, request, _) = Create(40000, modelCompactAt: 2000, messages: messages);
        var turn = TurnOver(request);
        var compaction = new Compaction(request, turn, () => handler, _ui, new Reporter(_ui, new Logger.Logger()), () => { });
        compaction.Timings = new Timings { PromptN = 500, CacheN = 0, PredictedN = 0 };
        compaction.Reset();

        await compaction.AutoAsync(TestContext.Current.CancellationToken);

        Assert.Single(_server.Requests);
    }

    [Fact]
    public async Task Auto_compaction_falls_back_to_estimate_when_a_reply_reports_no_usage()
    {
        _server.Reply("SUMMARY");
        var messages = Turns(4, 3000);
        var (handler, request, _) = Create(40000, modelCompactAt: 2000, messages: messages);
        var turn = TurnOver(request);
        var compaction = new Compaction(request, turn, () => handler, _ui, new Reporter(_ui, new Logger.Logger()), () => { });
        compaction.Timings = new Timings { PromptN = 500, CacheN = 0, PredictedN = 0 };
        compaction.Timings = null;

        await compaction.AutoAsync(TestContext.Current.CancellationToken);

        Assert.Single(_server.Requests);
    }

    [Fact]
    public async Task Failed_summary_reports_changed_when_earlier_stubbing_shrank_history()
    {
        _server.Fail(500, "boom");
        var messages = new List<Message>
        {
            M(Role.System, "sys"),
            M(Role.User, "u1"),
            new Message { Role = Role.Assistant, Content = "", ToolCalls = [new ToolCall { Id = "c1", Function = new FunctionCall { Name = "read_file", Arguments = "{}" } }] },
            new Message { Role = Role.Tool, ToolCallId = "c1", Content = new string('z', 2000) },
            M(Role.Assistant, "a1"),
            M(Role.User, "u2"),
            M(Role.Assistant, "a2"),
            M(Role.User, "u3"),
            M(Role.Assistant, "a3")
        };
        var (handler, _, _) = Create(40000, messages: messages);

        var outcome = await handler.CompactAsync(0, null, CompactReason.Command, TestContext.Current.CancellationToken);

        Assert.NotNull(outcome.Error);
        Assert.False(outcome.Summarized);
        Assert.True(outcome.Changed);
    }

    [Fact]
    public async Task Summary_request_keeps_parallel_tool_calls_and_unmutated_prefix_for_cache()
    {
        _server.Reply("short summary");
        var messages = new List<Message>
        {
            M(Role.System, "sys"),
            M(Role.User, "u1"),
            new Message { Role = Role.Assistant, Content = "", ReasoningContent = "kept thought", ToolCalls = [new ToolCall { Id = "c1", Function = new FunctionCall { Name = "read_file", Arguments = "{}" } }] },
            new Message { Role = Role.Tool, ToolCallId = "c1", Content = new string('z', 2000) },
            M(Role.Assistant, "a1"),
            M(Role.User, "u2"),
            M(Role.Assistant, "a2"),
            M(Role.User, "u3"),
            M(Role.Assistant, "a3")
        };
        var (handler, request, _) = Create(40000, messages: messages);
        request.ParallelToolCalls = true;

        var outcome = await handler.CompactAsync(0, null, CompactReason.Command, TestContext.Current.CancellationToken);

        Assert.True(outcome.Summarized);
        Assert.True((bool?)_server.Requests[0]["parallel_tool_calls"]);
        var sentTool = _server.MessagesOf(0)[3]!["content"]!.GetValue<string>();
        Assert.Equal(new string('z', 2000), sentTool);
        Assert.Equal("kept thought", (string?)_server.MessagesOf(0)[2]!["reasoning_content"]);
    }

    [Fact]
    public async Task Auto_compaction_triggered_by_compact_at_names_the_limit_instead_of_context_percent()
    {
        _server.Reply("S");
        var (handler, _, _) = Create(262144, modelCompactAt: 13500, messages: Turns(3, 5));

        var outcome = await handler.VerifyAutoCompact(16000, TestContext.Current.CancellationToken);

        Assert.True(outcome!.Summarized);
        Assert.Contains(_ui.Infos, i => i.Contains("13,500") && i.Contains("compact_at"));
        Assert.DoesNotContain(_ui.Infos, i => i.Contains("6 % full"));
    }

    [Fact]
    public async Task Compaction_info_does_not_report_growth_when_estimate_exceeds_server_count()
    {
        _server.Reply("S");
        var (handler, request, _) = Create(100000, messages:
        [
            M(Role.System, new string('s', 14000)),
            M(Role.User, new string('a', 3500)),
            M(Role.Assistant, new string('b', 3500)),
            new Message { Role = Role.User, Content = "u2", Images = [Img("big.png", 4000, 4000)] },
            M(Role.Assistant, "a2"),
            M(Role.User, "u3"),
            M(Role.Assistant, "a3")
        ]);

        await handler.CompactAsync(5000, null, CompactReason.Command, TestContext.Current.CancellationToken);

        Assert.Contains(_ui.Infos, i => i.StartsWith("Compacted 5k -> 3k tokens."));
    }

    [Fact]
    public async Task Manual_compact_keeps_original_history_when_summary_is_not_shorter()
    {
        _server.Reply(new string('S', 1200));
        var messages = Turns(3, 250);
        var (handler, request, _) = Create(40000, messages: messages);
        var snapshot = request.Messages!.ToList();

        var outcome = await handler.CompactAsync(0, null, CompactReason.Command, TestContext.Current.CancellationToken);

        Assert.False(outcome.Changed);
        Assert.False(outcome.Summarized);
        Assert.True(outcome.Skipped);
        Assert.Equal(snapshot.Count, request.Messages!.Count);
        Assert.Equal(snapshot[1].Content, request.Messages[1].Content);
        Assert.Contains(_ui.Infos, i => i.Contains("cache preserved"));
    }

    [Fact]
    public async Task Manual_compact_skips_when_earlier_turn_reasoning_was_not_counted_in_before()
    {
        _server.Reply(new string('S', 700));
        var messages = new List<Message>
        {
            M(Role.System, new string('x', 4000)),
            M(Role.User, "Read Browser.cs"),
            new Message { Role = Role.Assistant, Content = new string('a', 500), ReasoningContent = new string('r', 1500) },
            M(Role.User, "List Commands"),
            M(Role.Assistant, "Commands.cs"),
            M(Role.User, "Done"),
            M(Role.Assistant, "Ok")
        };
        var (handler, request, _) = Create(40000, messages: messages);
        var snapshot = request.Messages!.ToList();

        var outcome = await handler.CompactAsync(0, null, CompactReason.Command, TestContext.Current.CancellationToken);

        Assert.False(outcome.Changed);
        Assert.True(outcome.Skipped);
        Assert.Equal(snapshot.Count, request.Messages!.Count);
        Assert.Contains(_ui.Infos, i => i.Contains("cache preserved"));
    }

    [Fact]
    public async Task Manual_compact_skips_when_short_in_turn_summary_grows_context()
    {
        _server.Reply(new string('S', 400));
        var messages = new List<Message>
        {
            M(Role.System, new string('x', 4000)),
            M(Role.User, "Read Browser.cs"),
            M(Role.Assistant, "It checks http/https."),
            M(Role.User, "List Commands"),
            new Message { Role = Role.Assistant, ToolCalls = [new ToolCall { Id = "c1", Type = "function", Function = new FunctionCall { Name = "glob", Arguments = "{\"pattern\":\"Commands/*.cs\"}" } }] },
            new Message { Role = Role.Tool, ToolCallId = "c1", Content = "Commands.cs\nCommandsHandler.cs" },
            M(Role.Assistant, "Commands.cs and CommandsHandler.cs")
        };
        var (handler, request, _) = Create(40000, messages: messages);
        var snapshot = request.Messages!.ToList();

        var outcome = await handler.CompactAsync(0, null, CompactReason.Command, TestContext.Current.CancellationToken);

        Assert.False(outcome.Changed);
        Assert.True(outcome.Skipped);
        Assert.Equal(snapshot.Count, request.Messages!.Count);
        Assert.Contains(_ui.Infos, i => i.Contains("cache preserved"));
    }

    [Fact]
    public async Task Auto_compaction_still_runs_on_a_large_next_message_after_manual_compact()
    {
        _server.Reply("FIRST_SUMMARY").Reply("SECOND_SUMMARY");
        var messages = Turns(4, 3000);
        var (handler, request, _) = Create(40000, modelCompactAt: 2000, messages: messages);
        var turn = TurnOver(request);
        var compaction = new Compaction(request, turn, () => handler, _ui, new Reporter(_ui, new Logger.Logger()), () => { });
        compaction.Timings = new Timings { PromptN = 500, CacheN = 0, PredictedN = 0 };

        await compaction.NowAsync(null, TestContext.Current.CancellationToken);
        Assert.Single(_server.Requests);

        request.Messages!.Add(M(Role.User, new string('a', 10000)));

        await compaction.AutoAsync(TestContext.Current.CancellationToken);

        Assert.Equal(2, _server.Requests.Count);
    }
}
