using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

using SolventiusHarness.Backend;
using SolventiusHarness.Core;
using SolventiusHarness.UI;

namespace SolventiusHarness.Tests;

public class StreamingTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class Sink : IChatStream
    {
        public StringBuilder Text { get; } = new();
        public StringBuilder ReasoningText { get; } = new();
        public List<(string Name, int Chars)> Calls { get; } = [];

        public void Reasoning(string delta) => ReasoningText.Append(delta);

        void IChatStream.Text(string delta) => Text.Append(delta);

        public void ToolCall(string name, int argumentChars) => Calls.Add((name, argumentChars));
    }

    private sealed class Handler(Func<string, int, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<string> Bodies { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct);
            Bodies.Add(body);
            return respond(body, Bodies.Count);
        }
    }

    private static HttpResponseMessage Sse(params string[] events)
    {
        var text = string.Concat(events.Select(e => e.StartsWith("event:", StringComparison.Ordinal) ? e + "\n\n" : $"data: {e}\n\n"));
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(text, Encoding.UTF8, "text/event-stream") };
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string body)
    {
        return new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
    }

    private static HttpClient Client(HttpMessageHandler handler, string endpoint = "http://host/")
    {
        return new HttpClient(handler) { BaseAddress = new Uri(endpoint), Timeout = TimeSpan.FromSeconds(30) };
    }

    private static ChatRequest Request()
    {
        return new ChatRequest { Model = "m", Messages = [new Message { Role = Role.User, Content = "hi" }] };
    }

    private static string Chunk(string delta, string? finish = null)
    {
        return $$"""{"id":"c1","model":"m","choices":[{"index":0,"delta":{{delta}},"finish_reason":{{(finish is null ? "null" : $"\"{finish}\"")}}}]}""";
    }

    private static Task<ChatResult> SendGeneric(Handler handler, IChatStream? sink)
    {
        return new GenericBackend().SendChatAsync(Client(handler), Request(), null, Ct, sink);
    }

    [Fact]
    public async Task OpenAi_style_stream_builds_the_same_reply_and_feeds_the_sink()
    {
        var handler = new Handler((_, _) => Sse(
            Chunk("""{"role":"assistant"}"""),
            Chunk("""{"reasoning_content":"Let me "}"""),
            Chunk("""{"reasoning_content":"think"}"""),
            Chunk("""{"content":"Hel"}"""),
            Chunk("""{"content":"lo"}"""),
            Chunk("""{}""", "stop"),
            """{"id":"c1","choices":[],"usage":{"prompt_tokens":12,"completion_tokens":5,"total_tokens":17},"timings":{"predicted_n":5,"predicted_per_second":20.5}}""",
            "[DONE]"));
        var sink = new Sink();

        var result = await SendGeneric(handler, sink);

        var message = result.Response!.Choices![0].Message!;
        Assert.Equal("Hello", message.Content);
        Assert.Equal("Let me think", message.ReasoningContent);
        Assert.Equal("stop", result.Response.Choices[0].FinishReason);
        Assert.Equal(12, result.Response.Usage!.PromptTokens);
        Assert.Equal(5, result.Response.Timings!.PredictedN);
        Assert.Equal("Hello", sink.Text.ToString());
        Assert.Equal("Let me think", sink.ReasoningText.ToString());
    }

    [Fact]
    public async Task Request_asks_for_a_stream_with_usage_only_when_a_sink_is_given()
    {
        var handler = new Handler((_, _) => Json(HttpStatusCode.OK, """{"choices":[{"index":0,"message":{"role":"assistant","content":"hi"}}]}"""));

        await SendGeneric(handler, new Sink());
        await SendGeneric(handler, null);

        var streamed = JsonNode.Parse(handler.Bodies[0])!;
        Assert.True((bool)streamed["stream"]!);
        Assert.True((bool)streamed["stream_options"]!["include_usage"]!);
        var buffered = JsonNode.Parse(handler.Bodies[1])!;
        Assert.Null(buffered["stream"]);
        Assert.Null(buffered["stream_options"]);
    }

    [Fact]
    public async Task A_server_that_answers_json_to_a_stream_request_still_works()
    {
        var handler = new Handler((_, _) => Json(HttpStatusCode.OK, """{"choices":[{"index":0,"message":{"role":"assistant","content":"plain"}}]}"""));

        var result = await SendGeneric(handler, new Sink());

        Assert.Equal("plain", result.Response!.Choices![0].Message!.Content);
    }

    [Fact]
    public async Task Tool_call_arguments_are_joined_per_index_even_when_interleaved()
    {
        var handler = new Handler((_, _) => Sse(
            Chunk("""{"tool_calls":[{"index":0,"id":"a","type":"function","function":{"name":"read_file","arguments":""}}]}"""),
            Chunk("""{"tool_calls":[{"index":1,"id":"b","type":"function","function":{"name":"grep","arguments":"{\"pat"}}]}"""),
            Chunk("""{"tool_calls":[{"index":0,"function":{"arguments":"{\"path\":"}}]}"""),
            Chunk("""{"tool_calls":[{"index":1,"function":{"arguments":"tern\":\"x\"}"}}]}"""),
            Chunk("""{"tool_calls":[{"index":0,"function":{"arguments":"\"a.txt\"}"}}]}"""),
            Chunk("""{}""", "tool_calls")));
        var sink = new Sink();

        var result = await SendGeneric(handler, sink);

        var calls = result.Response!.Choices![0].Message!.ToolCalls!;
        Assert.Equal(2, calls.Count);
        Assert.Equal(("a", "read_file", """{"path":"a.txt"}"""), (calls[0].Id, calls[0].Function!.Name, calls[0].Function!.Arguments));
        Assert.Equal(("b", "grep", """{"pattern":"x"}"""), (calls[1].Id, calls[1].Function!.Name, calls[1].Function!.Arguments));
        Assert.Equal("tool_calls", result.Response.Choices[0].FinishReason);
        Assert.Contains(sink.Calls, c => c.Name == "read_file" && c.Chars == 16);
    }

    [Fact]
    public async Task A_tool_call_without_arguments_gets_an_empty_object_and_one_without_a_name_is_an_error()
    {
        var empty = new Handler((_, _) => Sse(Chunk("""{"tool_calls":[{"index":0,"id":"a","function":{"name":"list_dir"}}]}"""), "[DONE]"));
        var nameless = new Handler((_, _) => Sse(Chunk("""{"tool_calls":[{"index":0,"id":"a","function":{"arguments":"{}"}}]}"""), "[DONE]"));

        var ok = await SendGeneric(empty, new Sink());
        var bad = await SendGeneric(nameless, new Sink());

        Assert.Equal("{}", ok.Response!.Choices![0].Message!.ToolCalls![0].Function!.Arguments);
        Assert.Null(bad.Response);
        Assert.Contains("tool call without a name", bad.Error);
    }

    [Fact]
    public async Task Unknown_tool_call_fields_are_kept_for_the_next_request()
    {
        var handler = new Handler((_, _) => Sse(
            Chunk("""{"tool_calls":[{"index":0,"id":"a","type":"function","function":{"name":"grep","arguments":"{}"},"extra_content":{"google":{"thought_signature":"sig"}}}]}"""),
            "[DONE]"));

        var result = await SendGeneric(handler, new Sink());

        var call = result.Response!.Choices![0].Message!.ToolCalls![0];
        Assert.Equal("sig", call.Extra!["extra_content"].GetProperty("google").GetProperty("thought_signature").GetString());
    }

    [Fact]
    public async Task Reasoning_field_name_and_empty_deltas_and_a_missing_done_marker_work()
    {
        var handler = new Handler((_, _) => Sse(
            Chunk("""{"role":"assistant","content":""}"""),
            Chunk("""{"reasoning":"hmm"}"""),
            Chunk("""{}"""),
            Chunk("""{"content":"ok"}""", "stop")));

        var result = await SendGeneric(handler, new Sink());

        Assert.Equal("ok", result.Response!.Choices![0].Message!.Content);
        Assert.Equal("hmm", result.Response.Choices[0].Message!.ReasoningContent);
    }

    [Fact]
    public async Task An_error_inside_the_stream_is_an_error_result()
    {
        var handler = new Handler((_, _) => Sse(Chunk("""{"content":"par"}"""), """{"error":{"message":"model crashed"}}"""));

        var result = await SendGeneric(handler, new Sink());

        Assert.Null(result.Response);
        Assert.Contains("model crashed", result.Error);
    }

    [Fact]
    public async Task A_stream_without_any_choice_is_a_bad_response()
    {
        var handler = new Handler((_, _) => Sse("[DONE]"));

        var result = await SendGeneric(handler, new Sink());

        Assert.Null(result.Response);
        Assert.Contains("stream ended without an answer", result.Error);
    }

    [Fact]
    public async Task An_http_error_before_the_stream_goes_through_the_normal_failure_path()
    {
        var handler = new Handler((_, _) => Json(HttpStatusCode.BadRequest, """{"error":{"message":"the request exceeds the maximum context length"}}"""));

        var result = await SendGeneric(handler, new Sink());

        Assert.Equal(400, result.Status);
        Assert.True(result.ContextExceeded);
    }

    [Fact]
    public async Task Stream_options_rejected_is_resent_without_it_and_remembered_for_the_model()
    {
        var handler = new Handler((body, _) => body.Contains("stream_options")
            ? Json(HttpStatusCode.BadRequest, """{"error":"unknown field stream_options"}""")
            : Sse(Chunk("""{"content":"ok"}""", "stop"), "[DONE]"));
        var request = new ChatRequest { Model = "rejects-stream-options", Messages = [new Message { Role = Role.User, Content = "hi" }] };

        var first = await new GenericBackend().SendChatAsync(Client(handler), request, null, Ct, new Sink());
        var second = await new GenericBackend().SendChatAsync(Client(handler), request, null, Ct, new Sink());

        Assert.Equal("ok", first.Response!.Choices![0].Message!.Content);
        Assert.Equal("ok", second.Response!.Choices![0].Message!.Content);
        Assert.Equal(3, handler.Bodies.Count);
        Assert.DoesNotContain("stream_options", handler.Bodies[2]);
    }

    [Fact]
    public async Task No_chunk_for_the_request_timeout_is_a_timeout()
    {
        var handler = new StallingHandler();
        var client = new HttpClient(handler) { BaseAddress = new Uri("http://host/"), Timeout = TimeSpan.FromMilliseconds(300) };

        var result = await new GenericBackend().SendChatAsync(client, Request(), null, Ct, new Sink());

        Assert.Null(result.Response);
        Assert.Contains("timed out", result.Error);
    }

    private sealed class StallingHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var content = new StreamContent(new StallingStream(Encoding.UTF8.GetBytes(Chunk("""{"content":"a"}""").Insert(0, "data: ") + "\n\n")));
            content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("text/event-stream");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        }
    }

    private sealed class StallingStream(byte[] first) : Stream
    {
        private bool _sent;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => 0; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            if (!_sent)
            {
                _sent = true;
                first.CopyTo(buffer);
                return first.Length;
            }
            await Task.Delay(Timeout.Infinite, ct);
            return 0;
        }
    }

    [Fact]
    public async Task Anthropic_stream_rebuilds_thinking_blocks_text_tool_calls_and_usage()
    {
        var handler = new Handler((_, _) => Sse(
            "event: message_start\ndata: {\"type\":\"message_start\",\"message\":{\"id\":\"msg_1\",\"model\":\"claude\",\"usage\":{\"input_tokens\":10,\"cache_read_input_tokens\":90,\"output_tokens\":1}}}",
            "event: ping\ndata: {\"type\":\"ping\"}",
            "event: content_block_start\ndata: {\"type\":\"content_block_start\",\"index\":0,\"content_block\":{\"type\":\"thinking\",\"thinking\":\"\",\"signature\":\"\"}}",
            "event: content_block_delta\ndata: {\"type\":\"content_block_delta\",\"index\":0,\"delta\":{\"type\":\"thinking_delta\",\"thinking\":\"Plan \"}}",
            "event: content_block_delta\ndata: {\"type\":\"content_block_delta\",\"index\":0,\"delta\":{\"type\":\"thinking_delta\",\"thinking\":\"it.\"}}",
            "event: content_block_delta\ndata: {\"type\":\"content_block_delta\",\"index\":0,\"delta\":{\"type\":\"signature_delta\",\"signature\":\"SIG\"}}",
            "event: content_block_stop\ndata: {\"type\":\"content_block_stop\",\"index\":0}",
            "event: content_block_start\ndata: {\"type\":\"content_block_start\",\"index\":1,\"content_block\":{\"type\":\"text\",\"text\":\"\"}}",
            "event: content_block_delta\ndata: {\"type\":\"content_block_delta\",\"index\":1,\"delta\":{\"type\":\"text_delta\",\"text\":\"Reading.\"}}",
            "event: content_block_stop\ndata: {\"type\":\"content_block_stop\",\"index\":1}",
            "event: content_block_start\ndata: {\"type\":\"content_block_start\",\"index\":2,\"content_block\":{\"type\":\"tool_use\",\"id\":\"tu_1\",\"name\":\"read_file\",\"input\":{}}}",
            "event: content_block_delta\ndata: {\"type\":\"content_block_delta\",\"index\":2,\"delta\":{\"type\":\"input_json_delta\",\"partial_json\":\"{\\\"path\\\":\"}}",
            "event: content_block_delta\ndata: {\"type\":\"content_block_delta\",\"index\":2,\"delta\":{\"type\":\"input_json_delta\",\"partial_json\":\"\\\"a.txt\\\"}\"}}",
            "event: content_block_stop\ndata: {\"type\":\"content_block_stop\",\"index\":2}",
            "event: message_delta\ndata: {\"type\":\"message_delta\",\"delta\":{\"stop_reason\":\"tool_use\"},\"usage\":{\"output_tokens\":42}}",
            "event: message_stop\ndata: {\"type\":\"message_stop\"}"));
        var sink = new Sink();

        var result = await new Anthropic("k").SendChatAsync(Client(handler, "https://api.anthropic.com/"), Request(), null, Ct, sink);

        var message = result.Response!.Choices![0].Message!;
        Assert.Equal("Reading.", message.Content);
        Assert.Equal("Plan it.", message.ReasoningContent);
        var block = Assert.Single(message.ThinkingBlocks!);
        Assert.Equal("""{"type":"thinking","thinking":"Plan it.","signature":"SIG"}""", block.GetRawText());
        var call = Assert.Single(message.ToolCalls!);
        Assert.Equal(("tu_1", "read_file", """{"path":"a.txt"}"""), (call.Id, call.Function!.Name, call.Function.Arguments));
        Assert.Equal("tool_use", result.Response.Choices[0].FinishReason);
        Assert.Equal(100, result.Response.Usage!.PromptTokens);
        Assert.Equal(42, result.Response.Usage.CompletionTokens);
        Assert.Equal("Reading.", sink.Text.ToString());
        Assert.Equal("Plan it.", sink.ReasoningText.ToString());
        Assert.Contains(("read_file", 16), sink.Calls);
        Assert.True((bool)JsonNode.Parse(handler.Bodies[0])!["stream"]!);
    }

    [Fact]
    public async Task Anthropic_stream_error_event_is_an_error_result()
    {
        var handler = new Handler((_, _) => Sse("event: error\ndata: {\"type\":\"error\",\"error\":{\"type\":\"overloaded_error\",\"message\":\"Overloaded\"}}"));

        var result = await new Anthropic("k").SendChatAsync(Client(handler, "https://api.anthropic.com/"), Request(), null, Ct, new Sink());

        Assert.Null(result.Response);
        Assert.Contains("Overloaded", result.Error);
    }

    [Fact]
    public async Task OpenAi_responses_stream_shows_deltas_and_parses_the_completed_response()
    {
        const string completed = """{"type":"response.completed","response":{"output":[{"type":"reasoning","summary":[{"type":"summary_text","text":"Think"}]},{"type":"message","content":[{"type":"output_text","text":"Hi there"}]},{"type":"function_call","call_id":"c1","name":"grep","arguments":"{\"pattern\":\"x\"}"}],"usage":{"input_tokens":5,"output_tokens":3}}}""";
        var handler = new Handler((_, _) => Sse(
            "event: response.reasoning_summary_text.delta\ndata: {\"type\":\"response.reasoning_summary_text.delta\",\"delta\":\"Think\"}",
            "event: response.output_text.delta\ndata: {\"type\":\"response.output_text.delta\",\"delta\":\"Hi \"}",
            "event: response.output_text.delta\ndata: {\"type\":\"response.output_text.delta\",\"delta\":\"there\"}",
            "event: response.output_item.added\ndata: {\"type\":\"response.output_item.added\",\"item\":{\"type\":\"function_call\",\"id\":\"fc_1\",\"name\":\"grep\"}}",
            "event: response.function_call_arguments.delta\ndata: {\"type\":\"response.function_call_arguments.delta\",\"item_id\":\"fc_1\",\"delta\":\"{\\\"pattern\\\":\\\"x\\\"}\"}",
            "event: response.completed\ndata: " + completed));
        var sink = new Sink();

        var result = await new OpenAi("k").SendChatAsync(Client(handler, "https://api.openai.com/v1/"), Request(), null, Ct, sink);

        var message = result.Response!.Choices![0].Message!;
        Assert.Equal("Hi there", message.Content);
        Assert.Equal("Think", message.ReasoningContent);
        Assert.Equal("grep", Assert.Single(message.ToolCalls!).Function!.Name);
        Assert.Equal("Hi there", sink.Text.ToString());
        Assert.Equal("Think", sink.ReasoningText.ToString());
        Assert.Contains(("grep", 15), sink.Calls);
        Assert.True((bool)JsonNode.Parse(handler.Bodies[0])!["stream"]!);
    }

    [Fact]
    public async Task Gemini_streams_through_the_openai_style_path()
    {
        var handler = new Handler((_, _) => Sse(Chunk("""{"content":"hey"}""", "stop"), "[DONE]"));
        var sink = new Sink();

        var result = await new Gemini("k").SendChatAsync(Client(handler, "https://generativelanguage.googleapis.com/v1beta/openai/"), Request(), null, Ct, sink);

        Assert.Equal("hey", result.Response!.Choices![0].Message!.Content);
        Assert.Equal("hey", sink.Text.ToString());
    }

    private sealed class Clock
    {
        public long Now { get; set; } = 1000;
    }

    [Fact]
    public void Reply_stream_throttles_updates_and_shows_reasoning_before_the_first_text()
    {
        var ui = new FakeUi();
        var clock = new Clock();
        var stream = new ReplyStream(ui, expandedReasoning: true, () => clock.Now);
        IChatStream sink = stream;

        sink.Reasoning("a");
        sink.Reasoning("b");
        clock.Now += ReplyStream.IntervalMs;
        sink.Text("Hel");
        sink.Text("lo");
        clock.Now += ReplyStream.IntervalMs;
        sink.Text("!");

        Assert.Equal(("ab", true), Assert.Single(ui.Reasonings));
        Assert.True(stream.ReasoningShown);
        Assert.Equal(["Hel", "Hello!"], ui.ReplyProgress);
        Assert.Contains(ui.Busies, b => b.StartsWith("Writing · ", StringComparison.Ordinal));
    }

    [Fact]
    public void Expanded_reasoning_streams_the_whole_text_so_far()
    {
        var ui = new FakeUi();
        var clock = new Clock();
        IChatStream sink = new ReplyStream(ui, expandedReasoning: true, () => clock.Now);

        sink.Reasoning("first line\n");
        clock.Now += ReplyStream.IntervalMs;
        sink.Reasoning("second");

        Assert.Equal(["first line\n", "first line\nsecond"], ui.ReasoningStream);
        Assert.Empty(ui.ReasoningProgress);
    }

    [Fact]
    public void Collapsed_reasoning_shows_only_the_last_line()
    {
        var ui = new FakeUi();
        var clock = new Clock();
        IChatStream sink = new ReplyStream(ui, expandedReasoning: false, () => clock.Now);

        sink.Reasoning("first line\n");
        clock.Now += ReplyStream.IntervalMs;
        sink.Reasoning("second");

        Assert.Equal(["first line", "second"], ui.ReasoningProgress);
        Assert.Empty(ui.ReasoningStream);
    }

    [Fact]
    public void Stop_during_expanded_reasoning_shows_the_reasoning_so_far()
    {
        var ui = new FakeUi();
        var stream = new ReplyStream(ui, expandedReasoning: true, () => 0);

        ((IChatStream)stream).Reasoning("half a thought");
        stream.Stop();

        Assert.Equal(("half a thought", true), Assert.Single(ui.Reasonings));
        Assert.True(stream.ReasoningShown);
    }

    [Fact]
    public void Stop_during_collapsed_reasoning_shows_no_reasoning()
    {
        var ui = new FakeUi();
        var stream = new ReplyStream(ui, expandedReasoning: false, () => 0);

        ((IChatStream)stream).Reasoning("half a thought");
        stream.Stop();

        Assert.Empty(ui.Reasonings);
        Assert.False(stream.ReasoningShown);
    }

    [Fact]
    public void Reply_stream_stop_draws_the_last_text_and_marks_it_stopped()
    {
        var ui = new FakeUi();
        var clock = new Clock();
        IChatStream sink = new ReplyStream(ui, false, () => clock.Now);

        sink.Text("one");
        sink.Text(" two");
        ((ReplyStream)sink).Stop();

        Assert.Equal(["one", "one two"], ui.ReplyProgress);
        Assert.Equal("reply_stopped", ui.Events[^1]);
    }

    [Fact]
    public void Reply_stream_stop_without_text_does_nothing()
    {
        var ui = new FakeUi();
        var stream = new ReplyStream(ui, false);

        ((IChatStream)stream).Reasoning("thinking");
        stream.Stop();

        Assert.DoesNotContain("reply_stopped", ui.Events);
    }

    [Fact]
    public void Tool_call_progress_shows_the_tool_name_and_size()
    {
        var ui = new FakeUi();
        IChatStream sink = new ReplyStream(ui, false, () => 0);

        sink.ToolCall("edit_file", 3200);

        Assert.Contains("Writing edit_file · 3.2k chars", ui.Busies);
        Assert.Equal("12 chars", ReplyStream.Chars(12));
    }

    [Theory]
    [InlineData("Hello", 0)]
    [InlineData("Para one.\n\n", 0)]
    [InlineData("Para one.\n\nPara", 11)]
    [InlineData("Para one.\n\nPara two.\n\nThree", 22)]
    [InlineData("1. one\n\n2. two\n\nAfter", 16)]
    [InlineData("- a\n\n- b", 0)]
    [InlineData("Text\n\n```cs\nvar a;\n\nvar b;\n", 6)]
    [InlineData("Text\n\n```cs\nvar a;\n\nvar b;\n```\n\nNext", 32)]
    [InlineData("Text\n\n    indented", 0)]
    public void Finished_reply_length_ends_after_blank_lines_outside_fences_and_lists(string text, int expected)
    {
        Assert.Equal(expected, SpectreUi.FinishedReplyLength(text));
    }

    [Fact]
    public async Task Tool_calls_that_reuse_the_same_index_with_different_ids_stay_separate()
    {
        var handler = new Handler((_, _) => Sse(
            Chunk("""{"tool_calls":[{"index":0,"id":"c1","type":"function","function":{"name":"read_file","arguments":"{\"path\":\"a.txt\"}"}}]}"""),
            Chunk("""{"tool_calls":[{"index":0,"id":"c2","type":"function","function":{"name":"grep","arguments":"{\"pat"}}]}"""),
            Chunk("""{"tool_calls":[{"index":0,"function":{"arguments":"tern\":\"x\"}"}}]}"""),
            Chunk("""{}""", "tool_calls"),
            "[DONE]"));

        var result = await SendGeneric(handler, new Sink());

        var calls = result.Response!.Choices![0].Message!.ToolCalls!;
        Assert.Equal(2, calls.Count);
        Assert.Equal(("c1", "read_file", """{"path":"a.txt"}"""), (calls[0].Id, calls[0].Function!.Name, calls[0].Function!.Arguments));
        Assert.Equal(("c2", "grep", """{"pattern":"x"}"""), (calls[1].Id, calls[1].Function!.Name, calls[1].Function!.Arguments));
    }

    [Fact]
    public async Task Tool_calls_without_index_match_earlier_calls_by_id()
    {
        var handler = new Handler((_, _) => Sse(
            Chunk("""{"tool_calls":[{"id":"c1","type":"function","function":{"name":"read_file","arguments":"{\"path\":"}}]}"""),
            Chunk("""{"tool_calls":[{"id":"c2","type":"function","function":{"name":"grep","arguments":"{\"pattern\":\"x\"}"}}]}"""),
            Chunk("""{"tool_calls":[{"id":"c1","function":{"arguments":"\"a.txt\"}"}}]}"""),
            Chunk("""{}""", "tool_calls"),
            "[DONE]"));

        var result = await SendGeneric(handler, new Sink());

        var calls = result.Response!.Choices![0].Message!.ToolCalls!;
        Assert.Equal(2, calls.Count);
        Assert.Equal(("c1", "read_file", """{"path":"a.txt"}"""), (calls[0].Id, calls[0].Function!.Name, calls[0].Function!.Arguments));
        Assert.Equal(("c2", "grep", """{"pattern":"x"}"""), (calls[1].Id, calls[1].Function!.Name, calls[1].Function!.Arguments));
    }

    [Fact]
    public async Task Empty_reasoning_content_falls_back_to_reasoning_field()
    {
        var handler = new Handler((_, _) => Sse(
            Chunk("""{"reasoning_content":"","reasoning":"thought"}"""),
            Chunk("""{"content":"ok"}""", "stop"),
            "[DONE]"));
        var sink = new Sink();

        var result = await SendGeneric(handler, sink);

        Assert.Equal("thought", result.Response!.Choices![0].Message!.ReasoningContent);
        Assert.Equal("thought", sink.ReasoningText.ToString());
    }

    [Fact]
    public async Task Unexpected_metadata_types_in_stream_do_not_abort_the_reply()
    {
        var handler = new Handler((_, _) => Sse(
            """{"id":12345,"model":99,"choices":[{"index":0,"delta":{"content":"ok"},"finish_reason":"stop"}],"usage":{"prompt_tokens":"bad"}}""",
            "[DONE]"));

        var result = await SendGeneric(handler, new Sink());

        Assert.Equal("ok", result.Response!.Choices![0].Message!.Content);
    }

    [Fact]
    public async Task Stalled_non_sse_body_on_a_stream_request_times_out()
    {
        var handler = new StallingJsonHandler();
        var client = new HttpClient(handler) { BaseAddress = new Uri("http://host/"), Timeout = TimeSpan.FromMilliseconds(300) };
        using var guard = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        guard.CancelAfter(TimeSpan.FromSeconds(2));

        var result = await new GenericBackend().SendChatAsync(client, Request(), null, guard.Token, new Sink());

        Assert.Null(result.Response);
        Assert.Contains("timed out", result.Error);
    }

    private sealed class StallingJsonHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var content = new StreamContent(new StallingStream(Encoding.UTF8.GetBytes("{\"error\":")));
            content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = content });
        }
    }

    [Fact]
    public async Task Anthropic_stream_keeps_prepopulated_tool_input_when_no_json_deltas_arrive()
    {
        var handler = new Handler((_, _) => Sse(
            "event: message_start\ndata: {\"type\":\"message_start\",\"message\":{\"id\":\"msg_1\",\"model\":\"claude\"}}",
            "event: content_block_start\ndata: {\"type\":\"content_block_start\",\"index\":0,\"content_block\":{\"type\":\"tool_use\",\"id\":\"tu_1\",\"name\":\"read_file\",\"input\":{\"path\":\"a.txt\"}}}",
            "event: content_block_stop\ndata: {\"type\":\"content_block_stop\",\"index\":0}",
            "event: message_delta\ndata: {\"type\":\"message_delta\",\"delta\":{\"stop_reason\":\"tool_use\"}}",
            "event: message_stop\ndata: {\"type\":\"message_stop\"}"));

        var result = await new Anthropic("k").SendChatAsync(Client(handler, "https://api.anthropic.com/"), Request(), null, Ct, new Sink());

        var call = Assert.Single(result.Response!.Choices![0].Message!.ToolCalls!);
        Assert.Equal("""{"path":"a.txt"}""", call.Function!.Arguments);
        Assert.Null(result.Response.Usage);
    }

    [Fact]
    public void Fake_server_cuts_only_chat_replies_into_chunks()
    {
        Assert.NotNull(FakeModelServer.SseChunks("""{"choices":[{"index":0,"message":{"role":"assistant","content":"hi"}}]}"""));
        Assert.Null(FakeModelServer.SseChunks("""{"choices":[]}"""));
    }

    [Fact]
    public async Task Empty_sse_event_line_resets_name_to_null()
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes("event: custom\nevent:\ndata: {\"type\":\"response.output_text.delta\",\"delta\":\"hi\"}\n\n"));
        var events = new List<SseEvent>();
        await foreach (var item in SseReader.ReadAsync(stream, Ct))
        {
            events.Add(item);
        }

        var ev = Assert.Single(events);
        Assert.Null(ev.Name);
        Assert.Equal("{\"type\":\"response.output_text.delta\",\"delta\":\"hi\"}", ev.Data);
    }

    [Fact]
    public async Task OpenAi_responses_stream_ignores_unexpected_json_types_and_empty_event_name()
    {
        var handler = new Handler((_, _) => Sse(
            "event:\ndata: {\"type\":\"response.output_text.delta\",\"delta\":\"hello\"}",
            "{\"type\":123,\"delta\":456}",
            "{\"type\":\"response.output_text.delta\",\"delta\":{\"bad\":true}}",
            "{\"type\":\"response.output_item.added\",\"item\":{\"type\":\"function_call\",\"id\":7,\"name\":9}}",
            "{\"type\":\"response.function_call_arguments.delta\",\"item_id\":7,\"delta\":9}",
            "{\"type\":\"response.completed\",\"response\":{\"id\":\"resp_1\",\"model\":\"gpt-5\",\"status\":\"completed\",\"output\":[{\"type\":\"message\",\"content\":[{\"type\":\"output_text\",\"text\":\"hello\"}]}]}}"));
        var sink = new Sink();

        var result = await new OpenAi("k").SendChatAsync(Client(handler, "https://api.openai.com/"), Request(), null, Ct, sink);

        Assert.Equal("hello", result.Response!.Choices![0].Message!.Content);
        Assert.Equal("hello", sink.Text.ToString());
    }

    [Fact]
    public async Task OpenAi_responses_stream_handles_non_object_failed_response()
    {
        var handler = new Handler((_, _) => Sse(
            "{\"type\":\"response.failed\",\"response\":\"boom\"}"));

        var result = await new OpenAi("k").SendChatAsync(Client(handler, "https://api.openai.com/"), Request(), null, Ct, new Sink());

        Assert.Null(result.Response);
        Assert.Contains("boom", result.Error);
    }

    [Fact]
    public async Task Stream_options_rejection_is_scoped_per_endpoint_and_handles_422()
    {
        string model = $"scoped-model-{Guid.NewGuid():N}";
        int host1Calls = 0;
        var host1Handler = new Handler((body, _) =>
        {
            host1Calls++;
            if (body.Contains("stream_options"))
            {
                return new HttpResponseMessage(HttpStatusCode.UnprocessableEntity)
                {
                    Content = new StringContent("""{"detail":"stream_options is not supported"}""", Encoding.UTF8, "application/json")
                };
            }
            return Sse(Chunk("""{"content":"ok1"}""", "stop"), "[DONE]");
        });

        bool host2SawStreamOptions = false;
        var host2Handler = new Handler((body, _) =>
        {
            host2SawStreamOptions = body.Contains("stream_options");
            return Sse(Chunk("""{"content":"ok2"}""", "stop"), "[DONE]");
        });

        var req1 = Request() with { Model = model };
        var r1 = await new GenericBackend().SendChatAsync(Client(host1Handler, "http://host1/"), req1, null, Ct, new Sink());
        var r2 = await new GenericBackend().SendChatAsync(Client(host2Handler, "http://host2/"), req1, null, Ct, new Sink());

        Assert.Equal("ok1", r1.Response!.Choices![0].Message!.Content);
        Assert.Equal(2, host1Calls);
        Assert.Equal("ok2", r2.Response!.Choices![0].Message!.Content);
        Assert.True(host2SawStreamOptions);
    }

    [Fact]
    public async Task Stream_options_does_not_retry_context_exceeded_400()
    {
        string model = $"ctx-model-{Guid.NewGuid():N}";
        int calls = 0;
        var handler = new Handler((_, _) =>
        {
            calls++;
            return new HttpResponseMessage(HttpStatusCode.BadRequest)
            {
                Content = new StringContent("""{"error":"context_length_exceeded while handling stream_options"}""", Encoding.UTF8, "application/json")
            };
        });

        var result = await new GenericBackend().SendChatAsync(Client(handler, "http://ctx-host/"), Request() with { Model = model }, null, Ct, new Sink());

        Assert.True(result.ContextExceeded);
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task Send_local_does_not_mutate_caller_request()
    {
        var handler = new Handler((_, _) => Sse(Chunk("""{"content":"ok"}""", "stop"), "[DONE]"));
        var request = Request() with { ReasoningEffort = "high", ChatTemplateKwargs = null };

        await new GenericBackend().SendChatAsync(Client(handler, "http://no-mutate/"), request, new ModelThinking { Enabled = false }, Ct, new Sink());

        Assert.Equal("high", request.ReasoningEffort);
        Assert.Null(request.ChatTemplateKwargs);
    }
}
