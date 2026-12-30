using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

using SolventiusHarness.Backend;
using SolventiusHarness.Core;

namespace SolventiusHarness.Tests;

public class CloudBackendTests
{
    private sealed record Sent(HttpMethod Method, Uri Uri, Dictionary<string, string> Headers, string? Body);

    private sealed class Handler(Func<HttpRequestMessage, (HttpStatusCode Status, string Body)> respond) : HttpMessageHandler
    {
        public List<Sent> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var headers = request.Headers.ToDictionary(h => h.Key.ToLowerInvariant(), h => string.Join(",", h.Value));
            var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(ct);
            Requests.Add(new Sent(request.Method, request.RequestUri!, headers, body));
            var (status, text) = respond(request);
            return new HttpResponseMessage(status) { Content = new StringContent(text, Encoding.UTF8, "application/json") };
        }
    }

    private static HttpClient Client(Handler handler, string endpoint)
    {
        return new HttpClient(handler) { BaseAddress = new Uri(endpoint) };
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string GeminiEndpoint = "https://generativelanguage.googleapis.com/v1beta/openai/";
    private const string AnthropicEndpoint = "https://api.anthropic.com/";
    private const string OpenAiEndpoint = "https://api.openai.com/v1/";

    private const string GeminiModels =
        """
        {"models":[
          {"name":"models/gemini-2.5-flash","inputTokenLimit":1048576,"outputTokenLimit":65536,"supportedGenerationMethods":["generateContent","countTokens"],"thinking":true},
          {"name":"models/text-embedding-004","inputTokenLimit":2048,"supportedGenerationMethods":["embedContent"]},
          {"name":"models/gemini-2.0-flash-lite","inputTokenLimit":1048576,"supportedGenerationMethods":["generateContent"]}],
         "nextPageToken":"x"}
        """;

    private const string OpenAiReply = """{"choices":[{"index":0,"finish_reason":"stop","message":{"role":"assistant","content":"hi"}}]}""";

    private static ChatRequest Request(params Message[] messages)
    {
        return new ChatRequest { Model = "m", Messages = [.. messages] };
    }

    [Fact]
    public async Task Gemini_lists_chat_models_without_the_prefix_and_sends_the_key_header()
    {
        var handler = new Handler(_ => (HttpStatusCode.OK, GeminiModels));

        var models = await new Gemini("secret").GetAppModelInfoListAsync(Client(handler, GeminiEndpoint), Ct);

        Assert.Equal(["gemini-2.5-flash", "gemini-2.0-flash-lite"], models.Select(m => m.Id));
        Assert.True(models[0].Features.Thinking);
        var sent = Assert.Single(handler.Requests);
        Assert.Equal("https://generativelanguage.googleapis.com/v1beta/models?pageSize=1000", sent.Uri.ToString());
        Assert.Equal("secret", sent.Headers["x-goog-api-key"]);
        Assert.False(sent.Headers.ContainsKey("authorization"));
    }

    [Fact]
    public async Task Gemini_context_size_is_the_input_token_limit()
    {
        var handler = new Handler(_ => (HttpStatusCode.OK, """{"name":"models/gemini-2.5-flash","inputTokenLimit":1048576}"""));

        var size = await new Gemini("secret").GetCtxSizeAsync(Client(handler, GeminiEndpoint), "gemini-2.5-flash", Ct);

        Assert.Equal(1048576, size);
        Assert.Equal("https://generativelanguage.googleapis.com/v1beta/models/gemini-2.5-flash", handler.Requests.Single().Uri.ToString());
    }

    [Fact]
    public async Task Gemini_chat_goes_to_the_openai_path_with_a_bearer_key()
    {
        var handler = new Handler(_ => (HttpStatusCode.OK, OpenAiReply));

        var result = await new Gemini("secret").SendChatAsync(Client(handler, GeminiEndpoint), Request(new Message { Role = Role.User, Content = "hi" }), null, Ct);

        Assert.Equal("hi", result.Response!.Choices![0].Message!.Content);
        var sent = handler.Requests.Single();
        Assert.Equal("https://generativelanguage.googleapis.com/v1beta/openai/chat/completions", sent.Uri.ToString());
        Assert.Equal("Bearer secret", sent.Headers["authorization"]);
        Assert.False(JsonNode.Parse(sent.Body!)!.AsObject().ContainsKey("reasoning_effort"));
    }

    [Theory]
    [InlineData(null, "low", "low")]
    [InlineData(false, null, "none")]
    [InlineData(true, "high", "high")]
    public async Task Gemini_thinking_becomes_reasoning_effort_not_template_kwargs(bool? enabled, string? level, string expected)
    {
        var handler = new Handler(_ => (HttpStatusCode.OK, OpenAiReply));

        await new Gemini("k").SendChatAsync(Client(handler, GeminiEndpoint), Request(new Message { Role = Role.User, Content = "hi" }), new ModelThinking { Enabled = enabled, Level = level }, Ct);

        var body = JsonNode.Parse(handler.Requests.Single().Body!)!.AsObject();
        Assert.Equal(expected, (string?)body["reasoning_effort"]);
        Assert.False(body.ContainsKey("chat_template_kwargs"));
    }

    [Fact]
    public async Task Gemini_drops_parallel_tool_calls()
    {
        var handler = new Handler(_ => (HttpStatusCode.OK, OpenAiReply));
        var request = Request(new Message { Role = Role.User, Content = "hi" }) with { ParallelToolCalls = true };

        await new Gemini("k").SendChatAsync(Client(handler, GeminiEndpoint), request, null, Ct);

        var body = JsonNode.Parse(handler.Requests.Single().Body!)!.AsObject();
        Assert.False(body.ContainsKey("parallel_tool_calls"));
    }

    [Fact]
    public void Anthropic_request_has_no_parallel_tool_calls_field()
    {
        var request = Request(new Message { Role = Role.User, Content = "hi" }) with { ParallelToolCalls = true };

        var body = Anthropic.BuildRequest(request, null);

        Assert.False(body.ContainsKey("parallel_tool_calls"));
    }

    [Theory]
    [InlineData("gpt-6-luna", 1050000)]
    [InlineData("gpt-6-luna-2026-09-22", 1050000)]
    [InlineData("gpt-5.6-luna", 272000)]
    [InlineData("gpt-4o", 128000)]
    [InlineData("unknown-model", 272000)]
    public void OpenAi_known_context_size_matches_the_model_family(string id, int expected)
    {
        Assert.Equal(expected, OpenAi.KnownContextSize(id));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(true)]
    public async Task Local_backends_send_parallel_tool_calls_only_when_set(bool? value)
    {
        var handler = new Handler(_ => (HttpStatusCode.OK, OpenAiReply));
        var request = Request(new Message { Role = Role.User, Content = "hi" }) with { ParallelToolCalls = value };

        await new LlamaSwap().SendChatAsync(Client(handler, "http://host/"), request, null, Ct);

        var body = JsonNode.Parse(handler.Requests.Single().Body!)!.AsObject();
        Assert.Equal(value, (bool?)body["parallel_tool_calls"]);
    }

    [Fact]
    public async Task Local_backends_keep_template_kwargs_and_send_no_reasoning_effort()
    {
        var handler = new Handler(_ => (HttpStatusCode.OK, OpenAiReply));
        var request = Request(new Message { Role = Role.User, Content = "hi" });
        request.ReasoningEffort = "stale";

        await new LlamaSwap().SendChatAsync(Client(handler, "http://host/"), request, new ModelThinking { Level = "low" }, Ct);

        var sent = handler.Requests.Single();
        var body = JsonNode.Parse(sent.Body!)!.AsObject();
        Assert.Equal("http://host/v1/chat/completions", sent.Uri.ToString());
        Assert.Equal("low", (string?)body["chat_template_kwargs"]!["reasoning_effort"]);
        Assert.False(body.ContainsKey("reasoning_effort"));
    }

    [Theory]
    [InlineData(null, "low", "low")]
    [InlineData(true, "high", "high")]
    [InlineData(true, null, null)]
    [InlineData(false, "high", null)]
    public async Task Lm_studio_sends_reasoning_effort_not_template_kwargs(bool? enabled, string? level, string? expected)
    {
        var handler = new Handler(_ => (HttpStatusCode.OK, OpenAiReply));
        var request = Request(new Message { Role = Role.User, Content = "hi" });
        request.ChatTemplateKwargs = new ChatTemplateKwargs { EnableThinking = true };

        await new LmStudio().SendChatAsync(Client(handler, "http://host:1234/"), request, new ModelThinking { Enabled = enabled, Level = level }, Ct);

        var sent = handler.Requests.Single();
        var body = JsonNode.Parse(sent.Body!)!.AsObject();
        Assert.Equal("http://host:1234/v1/chat/completions", sent.Uri.ToString());
        Assert.Equal(expected, (string?)body["reasoning_effort"]);
        Assert.False(body.ContainsKey("chat_template_kwargs"));
    }

    [Fact]
    public async Task Anthropic_lists_models_with_capabilities_and_sends_its_headers()
    {
        var handler = new Handler(_ => (HttpStatusCode.OK,
            """{"data":[{"id":"claude-opus-5-5","display_name":"Claude Opus 5.5","max_input_tokens":1000000,"max_tokens":128000,"capabilities":{"image_input":{"supported":true},"thinking":{"supported":true},"pdf_input":{"supported":false}}}],"has_more":false}"""));

        var models = await new Anthropic("secret").GetAppModelInfoListAsync(Client(handler, AnthropicEndpoint), Ct);

        var model = Assert.Single(models);
        Assert.Equal("claude-opus-5-5", model.Id);
        Assert.True(model.InputSupport.Vision);
        Assert.False(model.InputSupport.Documents);
        Assert.True(model.Features.Thinking);
        Assert.True(model.Features.ToolCalling);
        var sent = handler.Requests.Single();
        Assert.Equal("https://api.anthropic.com/v1/models?limit=1000", sent.Uri.ToString());
        Assert.Equal("secret", sent.Headers["x-api-key"]);
        Assert.Equal(Anthropic.ApiVersion, sent.Headers["anthropic-version"]);
        Assert.False(sent.Headers.ContainsKey("authorization"));
    }

    [Fact]
    public async Task Anthropic_context_size_is_max_input_tokens()
    {
        var handler = new Handler(_ => (HttpStatusCode.OK, """{"id":"claude-opus-5-5","max_input_tokens":1000000,"max_tokens":128000}"""));

        Assert.Equal(1000000, await new Anthropic("k").GetCtxSizeAsync(Client(handler, AnthropicEndpoint), "claude-opus-5-5", Ct));
        Assert.Equal("https://api.anthropic.com/v1/models/claude-opus-5-5", handler.Requests.Single().Uri.ToString());
    }

    [Fact]
    public void Anthropic_request_moves_system_out_and_maps_tools_and_results()
    {
        var thinking = JsonDocument.Parse("""{"type":"thinking","thinking":"plan","signature":"sig=="}""").RootElement.Clone();
        var request = new ChatRequest
        {
            Model = "claude-opus-5-5",
            MaxTokens = 2000,
            Tools = [new Tool { Type = "function", Function = new FunctionDefinition { Name = "read_file", Description = "Read", Parameters = JsonNode.Parse("""{"type":"object","properties":{"path":{"type":"string"}}}""")!.AsObject() } }],
            Messages =
            [
                new Message { Role = Role.System, Content = "be terse" },
                new Message { Role = Role.User, Content = "read a.txt" },
                new Message
                {
                    Role = Role.Assistant, Content = "", ThinkingBlocks = [thinking],
                    ToolCalls = [new ToolCall { Id = "toolu_1", Type = "function", Function = new FunctionCall { Name = "read_file", Arguments = """{"path":"a.txt"}""" } }, new ToolCall { Id = "toolu_2", Type = "function", Function = new FunctionCall { Name = "read_file", Arguments = """{"path":"b.txt"}""" } }]
                },
                new Message { Role = Role.Tool, ToolCallId = "toolu_1", Content = "ok: one" },
                new Message { Role = Role.Tool, ToolCallId = "toolu_2", Content = "ok: two" },
                new Message { Role = Role.User, Content = "Tool limit reached." },
            ],
            ToolChoice = "none",
        };

        var body = Anthropic.BuildRequest(request, null);

        Assert.Equal("be terse", (string?)body["system"]);
        Assert.Equal(2000, (int?)body["max_tokens"]);
        Assert.Equal("ephemeral", (string?)body["cache_control"]!["type"]);
        Assert.Equal("none", (string?)body["tool_choice"]!["type"]);
        var tool = body["tools"]![0]!;
        Assert.Equal("read_file", (string?)tool["name"]);
        Assert.Equal("string", (string?)tool["input_schema"]!["properties"]!["path"]!["type"]);
        var messages = body["messages"]!.AsArray();
        Assert.Equal(["user", "assistant", "user"], messages.Select(m => (string?)m!["role"]));
        var assistant = messages[1]!["content"]!.AsArray();
        Assert.Equal(["thinking", "tool_use", "tool_use"], assistant.Select(b => (string?)b!["type"]));
        Assert.Equal("sig==", (string?)assistant[0]!["signature"]);
        Assert.Equal("a.txt", (string?)assistant[1]!["input"]!["path"]);
        var results = messages[2]!["content"]!.AsArray();
        Assert.Equal(["tool_result", "tool_result", "text"], results.Select(b => (string?)b!["type"]));
        Assert.Equal("toolu_2", (string?)results[1]!["tool_use_id"]);
        Assert.Equal("ok: two", (string?)results[1]!["content"]);
        Assert.False(body.ContainsKey("thinking"));
        Assert.False(body.ContainsKey("output_config"));
    }

    [Theory]
    [InlineData(true, null, "adaptive", null)]
    [InlineData(false, null, "disabled", null)]
    [InlineData(null, "low", null, "low")]
    [InlineData(true, "xhigh", "adaptive", "xhigh")]
    public void Anthropic_thinking_maps_to_thinking_and_effort(bool? enabled, string? level, string? thinkingType, string? effort)
    {
        var body = Anthropic.BuildRequest(Request(new Message { Role = Role.User, Content = "hi" }), new ModelThinking { Enabled = enabled, Level = level });

        Assert.Equal(thinkingType, (string?)body["thinking"]?["type"]);
        Assert.Equal(effort, (string?)body["output_config"]?["effort"]);
        Assert.Equal(Anthropic.DefaultMaxTokens, (int?)body["max_tokens"]);
    }

    [Fact]
    public void Anthropic_response_maps_text_tool_calls_thinking_and_usage()
    {
        const string text =
            """
            {"id":"msg_1","model":"claude-opus-5-5","stop_reason":"tool_use",
             "content":[{"type":"thinking","thinking":"look first","signature":"abc"},{"type":"redacted_thinking","data":"zzz"},
                        {"type":"text","text":"Reading."},{"type":"tool_use","id":"toolu_9","name":"read_file","input":{"path":"a.txt"}}],
             "usage":{"input_tokens":10,"cache_read_input_tokens":90,"cache_creation_input_tokens":5,"output_tokens":7}}
            """;

        var response = Anthropic.ParseResponse(text)!;

        var message = response.Choices![0].Message!;
        Assert.Equal("Reading.", message.Content);
        Assert.Equal("look first", message.ReasoningContent);
        Assert.Equal("tool_use", response.Choices[0].FinishReason);
        var call = Assert.Single(message.ToolCalls!);
        Assert.Equal("toolu_9", call.Id);
        Assert.Equal("read_file", call.Function!.Name);
        Assert.Equal("a.txt", JsonNode.Parse(call.Function.Arguments!)!["path"]!.GetValue<string>());
        Assert.Equal(["thinking", "redacted_thinking"], message.ThinkingBlocks!.Select(b => b.GetProperty("type").GetString()));
        Assert.Equal(105, response.Usage!.PromptTokens);
        Assert.Equal(90, response.Usage.PromptTokensDetails!.CachedTokens);
        Assert.Equal(7, response.Usage.CompletionTokens);
    }

    [Fact]
    public async Task Thinking_blocks_round_trip_unchanged_and_never_reach_openai_servers()
    {
        var response = Anthropic.ParseResponse("""{"content":[{"type":"thinking","thinking":"t","signature":"s1"},{"type":"text","text":"x"}]}""")!;
        var message = response.Choices![0].Message!;
        var handler = new Handler(_ => (HttpStatusCode.OK, OpenAiReply));

        var body = Anthropic.BuildRequest(Request(new Message { Role = Role.User, Content = "q" }, message, new Message { Role = Role.User, Content = "again" }), null);
        await new GenericBackend().SendChatAsync(Client(handler, "http://host/"), Request(message), null, Ct);

        Assert.Equal("s1", (string?)body["messages"]![1]!["content"]![0]!["signature"]);
        Assert.DoesNotContain("signature", handler.Requests.Single().Body);
    }

    [Fact]
    public async Task Null_extra_fields_on_an_assistant_message_are_not_sent_back()
    {
        var message = new Message
        {
            Role = Role.Assistant,
            Content = "x",
            Extra = new()
            {
                ["refusal"] = JsonDocument.Parse("null").RootElement,
                ["extra_content"] = JsonDocument.Parse("""{"a":1}""").RootElement,
            },
        };
        var handler = new Handler(_ => (HttpStatusCode.OK, OpenAiReply));

        await new Gemini("k").SendChatAsync(Client(handler, GeminiEndpoint), Request(message), null, Ct);

        var body = handler.Requests.Single().Body;
        Assert.DoesNotContain("refusal", body);
        Assert.Contains("extra_content", body);
    }

    [Fact]
    public async Task Gemini_thought_signature_on_a_tool_call_is_sent_back()
    {
        const string reply = """{"choices":[{"index":0,"finish_reason":"tool_calls","message":{"role":"assistant","tool_calls":[{"id":"c1","type":"function","function":{"name":"read_file","arguments":"{\"path\":\"a.txt\"}"},"extra_content":{"google":{"thought_signature":"sig-123"}}}]}}]}""";
        var first = new Handler(_ => (HttpStatusCode.OK, reply));
        var result = await new Gemini("k").SendChatAsync(Client(first, GeminiEndpoint), Request(new Message { Role = Role.User, Content = "q" }), null, Ct);
        var assistant = result.Response!.Choices![0].Message!;
        var second = new Handler(_ => (HttpStatusCode.OK, OpenAiReply));

        await new Gemini("k").SendChatAsync(Client(second, GeminiEndpoint), Request(new Message { Role = Role.User, Content = "q" }, assistant, new Message { Role = Role.Tool, ToolCallId = "c1", Content = "ok" }), null, Ct);

        var sent = JsonNode.Parse(second.Requests.Single().Body!)!;
        Assert.Equal("sig-123", (string?)sent["messages"]![1]!["tool_calls"]![0]!["extra_content"]!["google"]!["thought_signature"]);
    }

    [Fact]
    public async Task Tool_call_without_extra_fields_serializes_as_before()
    {
        var call = new ToolCall { Id = "c1", Type = "function", Function = new FunctionCall { Name = "x", Arguments = "{}" } };
        var handler = new Handler(_ => (HttpStatusCode.OK, OpenAiReply));

        await new GenericBackend().SendChatAsync(Client(handler, "http://host/"), Request(new Message { Role = Role.Assistant, ToolCalls = [call] }), null, Ct);

        Assert.Contains("""{"id":"c1","type":"function","function":{"name":"x","arguments":"{}"}}""", handler.Requests.Single().Body);
    }

    [Fact]
    public void Anthropic_refusal_without_text_says_so()
    {
        var response = Anthropic.ParseResponse("""{"stop_reason":"refusal","content":[]}""")!;

        Assert.Equal("(The model declined this request.)", response.Choices![0].Message!.Content);
    }

    [Fact]
    public async Task Anthropic_http_error_is_returned_with_its_status()
    {
        var handler = new Handler(_ => (HttpStatusCode.BadRequest, """{"type":"error","error":{"type":"invalid_request_error","message":"thinking.type: disabled is not supported"}}"""));

        var result = await new Anthropic("k").SendChatAsync(Client(handler, AnthropicEndpoint), Request(new Message { Role = Role.User, Content = "hi" }), null, Ct);

        Assert.Null(result.Response);
        Assert.Equal(400, result.Status);
        Assert.Contains("disabled is not supported", result.Error);
        Assert.Equal("https://api.anthropic.com/v1/messages", handler.Requests.Single().Uri.ToString());
    }

    [Theory]
    [InlineData(400, """{"error":{"code":"context_length_exceeded"}}""", true)]
    [InlineData(400, """{"error":{"type":"exceed_context_size_error"}}""", true)]
    [InlineData(400, """{"error":{"message":"prompt is too long: 210000 tokens > 200000 maximum"}}""", true)]
    [InlineData(400, """[{"error":{"message":"The input token count (1200000) exceeds the maximum number of tokens allowed (1048576)."}}]""", true)]
    [InlineData(400, """{"object":"error","message":"This model's maximum context length is 32768 tokens. However, you requested 40000 tokens.","code":400}""", true)]
    [InlineData(400, """{"error":{"code":"thinking_budget_capacity_insufficient","message":"effective output capacity after the thinking budget must fit"}}""", true)]
    [InlineData(400, """{"error":{"message":"invalid tool schema"}}""", false)]
    [InlineData(500, """{"error":{"code":"context_length_exceeded"}}""", false)]
    public async Task Context_exceeded_errors_are_flagged_for_the_reactive_compaction(int status, string body, bool expected)
    {
        var handler = new Handler(_ => ((HttpStatusCode)status, body));

        var result = await new GenericBackend().SendChatAsync(Client(handler, "http://host/"), Request(new Message { Role = Role.User, Content = "hi" }), null, Ct);

        Assert.Equal(status, result.Status);
        Assert.Equal(expected, result.ContextExceeded);
    }

    [Fact]
    public async Task Anthropic_unreachable_server_is_an_error_not_a_crash()
    {
        var handler = new Handler(_ => throw new HttpRequestException("no route"));

        var result = await new Anthropic("k").SendChatAsync(Client(handler, AnthropicEndpoint), Request(new Message { Role = Role.User, Content = "hi" }), null, Ct);

        Assert.Contains("no route", result.Error);
        Assert.NotNull(result.Exception);
    }

    [Theory]
    [InlineData(GeminiEndpoint, BackendType.Gemini)]
    [InlineData(AnthropicEndpoint, BackendType.Anthropic)]
    public async Task Cloud_hosts_are_detected_without_asking_v1_models(string endpoint, BackendType expected)
    {
        var handler = new Handler(_ => (HttpStatusCode.OK, "{}"));
        var provider = new BackendProvider(Client(handler, endpoint), new HarnessSettings(), new Backends { Id = "cloud" });

        var backend = await provider.GetBackendAsync(Ct);

        Assert.Equal(expected, backend.Type);
        Assert.DoesNotContain(handler.Requests, r => r.Uri.AbsolutePath.EndsWith("/v1/models") && r.Uri.Host != "api.anthropic.com");
    }

    [Fact]
    public async Task Missing_api_key_variable_warns_and_names_it()
    {
        var variable = $"SOLV_TEST_KEY_{Guid.NewGuid():N}";
        var provider = new BackendProvider(Client(new Handler(_ => (HttpStatusCode.Unauthorized, "{}")), AnthropicEndpoint), new HarnessSettings(), new Backends { Id = "claude", ApiKeyEnv = variable });

        await provider.GetBackendAsync(Ct);

        Assert.Contains(provider.Warnings, w => w.Message.Contains(variable));
    }

    [Fact]
    public async Task Api_key_from_the_environment_reaches_the_cloud_backend()
    {
        var variable = $"SOLV_TEST_KEY_{Guid.NewGuid():N}";
        Environment.SetEnvironmentVariable(variable, "from-env");
        try
        {
            var handler = new Handler(_ => (HttpStatusCode.OK, """{"data":[]}"""));
            var provider = new BackendProvider(Client(handler, AnthropicEndpoint), new HarnessSettings(), new Backends { Id = "claude", ApiKeyEnv = variable });

            await provider.GetBackendAsync(Ct);

            Assert.DoesNotContain(provider.Warnings, w => w.Message.Contains(variable));
            Assert.Equal("from-env", handler.Requests.First().Headers["x-api-key"]);
        }
        finally
        {
            Environment.SetEnvironmentVariable(variable, null);
        }
    }

    [Fact]
    public async Task Api_key_on_a_local_backend_is_sent_as_bearer()
    {
        var variable = $"SOLV_TEST_KEY_{Guid.NewGuid():N}";
        Environment.SetEnvironmentVariable(variable, "local-key");
        try
        {
            var handler = new Handler(_ => (HttpStatusCode.OK, """{"object":"list","data":[{"id":"m","owned_by":"vllm","max_model_len":4096}]}"""));
            var provider = new BackendProvider(Client(handler, "http://host/"), new HarnessSettings(), new Backends { Id = "vllm", ApiKeyEnv = variable });

            var backend = await provider.GetBackendAsync(Ct);

            Assert.Equal(BackendType.Vllm, backend.Type);
            Assert.All(handler.Requests, r => Assert.Equal("Bearer local-key", r.Headers["authorization"]));
        }
        finally
        {
            Environment.SetEnvironmentVariable(variable, null);
        }
    }

    [Fact]
    public async Task Anthropic_effort_levels_come_from_the_capabilities()
    {
        var handler = new Handler(_ => (HttpStatusCode.OK,
            """{"data":[{"id":"claude-opus-5-5","capabilities":{"effort":{"supported":true,"low":{"supported":true},"medium":{"supported":true},"high":{"supported":true},"xhigh":{"supported":true},"max":{"supported":false}}}},{"id":"claude-haiku-4-5","capabilities":{"effort":{"supported":false}}}]}"""));

        var models = await new Anthropic("k").GetAppModelInfoListAsync(Client(handler, AnthropicEndpoint), Ct);

        Assert.Equal(["low", "medium", "high", "xhigh"], models[0].Features.ThinkingLevels!);
        Assert.Null(models[1].Features.ThinkingLevels);
    }

    [Fact]
    public async Task Gemini_thinking_models_get_the_documented_levels()
    {
        var handler = new Handler(_ => (HttpStatusCode.OK, GeminiModels));

        var models = await new Gemini("k").GetAppModelInfoListAsync(Client(handler, GeminiEndpoint), Ct);

        Assert.Equal(["minimal", "low", "medium", "high"], models[0].Features.ThinkingLevels!);
        Assert.Null(models[1].Features.ThinkingLevels);
    }

    private const string ClaudeReply = """{"content":[{"type":"text","text":"ok"}],"stop_reason":"end_turn"}""";

    private static Handler RejectsThinkingType()
    {
        return new Handler(request =>
        {
            var body = request.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
            return body.Contains("\"thinking\"")
                ? (HttpStatusCode.BadRequest, """{"type":"error","error":{"type":"invalid_request_error","message":"thinking.type.disabled: not supported for this model"}}""")
                : (HttpStatusCode.OK, ClaudeReply);
        });
    }

    [Fact]
    public async Task Rejected_thinking_off_is_retried_once_without_it_and_remembered()
    {
        var handler = RejectsThinkingType();
        var claude = new Anthropic("k");
        var request = Request(new Message { Role = Role.User, Content = "hi" });
        request.Model = "claude-opus-5-5";
        var thinking = new ModelThinking { Enabled = false, Level = "low" };

        var first = await claude.SendChatAsync(Client(handler, AnthropicEndpoint), request, thinking, Ct);
        var second = await claude.SendChatAsync(Client(handler, AnthropicEndpoint), request, thinking, Ct);

        Assert.Equal("ok", first.Response!.Choices![0].Message!.Content);
        Assert.Contains("can't turn thinking off", first.Notice);
        Assert.Contains("/thinking low", first.Notice);
        Assert.Null(second.Notice);
        Assert.Equal("ok", second.Response!.Choices![0].Message!.Content);
        Assert.Equal(3, handler.Requests.Count);
        var retried = JsonNode.Parse(handler.Requests[1].Body!)!.AsObject();
        Assert.False(retried.ContainsKey("thinking"));
        Assert.Equal("low", (string?)retried["output_config"]!["effort"]);
        Assert.False(thinking.Enabled);
    }

    [Fact]
    public async Task Other_400_errors_are_not_retried()
    {
        var handler = new Handler(_ => (HttpStatusCode.BadRequest, """{"type":"error","error":{"type":"invalid_request_error","message":"max_tokens: too large"}}"""));
        var request = Request(new Message { Role = Role.User, Content = "hi" });

        var result = await new Anthropic("k").SendChatAsync(Client(handler, AnthropicEndpoint), request, new ModelThinking { Enabled = false }, Ct);

        Assert.Null(result.Response);
        Assert.Null(result.Notice);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public void Process_variable_is_read_first()
    {
        var variable = $"SOLV_TEST_KEY_{Guid.NewGuid():N}";
        Environment.SetEnvironmentVariable(variable, "from-process");
        try
        {
            Assert.Equal("from-process", BackendProvider.ReadEnvironment(variable));
        }
        finally
        {
            Environment.SetEnvironmentVariable(variable, null);
        }
    }

    [Fact]
    public void Windows_user_variable_is_found_when_the_process_has_none()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "the User scope exists only on Windows");
        var variable = $"SOLV_TEST_KEY_{Guid.NewGuid():N}";
        Environment.SetEnvironmentVariable(variable, "from-user", EnvironmentVariableTarget.User);
        try
        {
            Assert.Null(Environment.GetEnvironmentVariable(variable));
            Assert.Equal("from-user", BackendProvider.ReadEnvironment(variable));
        }
        finally
        {
            Environment.SetEnvironmentVariable(variable, null, EnvironmentVariableTarget.User);
        }
    }

    private const string OpenAiModels =
        """
        {"object":"list","data":[
          {"id":"gpt-5.2","object":"model","owned_by":"system"},
          {"id":"gpt-5-mini","object":"model","owned_by":"system"},
          {"id":"o3","object":"model","owned_by":"system"},
          {"id":"gpt-4.1","object":"model","owned_by":"system"},
          {"id":"text-embedding-3-small","object":"model","owned_by":"system"},
          {"id":"gpt-4o-realtime-preview","object":"model","owned_by":"system"},
          {"id":"gpt-image-1","object":"model","owned_by":"system"},
          {"id":"whisper-1","object":"model","owned_by":"openai-internal"},
          {"id":"dall-e-3","object":"model","owned_by":"system"}]}
        """;

    private const string OpenAiResponse =
        """
        {"id":"resp_1","object":"response","status":"completed","model":"gpt-5.2",
         "output":[
           {"type":"reasoning","id":"rs_1","summary":[{"type":"summary_text","text":"plan"}],"encrypted_content":"enc=="},
           {"type":"message","id":"msg_1","role":"assistant","status":"completed","content":[{"type":"output_text","text":"Reading.","annotations":[]}]},
           {"type":"function_call","id":"fc_1","call_id":"call_1","name":"read_file","arguments":"{\"path\":\"a.txt\"}","status":"completed"}],
         "usage":{"input_tokens":120,"input_tokens_details":{"cached_tokens":100},"output_tokens":9,"output_tokens_details":{"reasoning_tokens":4},"total_tokens":129}}
        """;

    [Fact]
    public async Task OpenAi_lists_only_chat_models_with_a_bearer_key()
    {
        var handler = new Handler(_ => (HttpStatusCode.OK, OpenAiModels));

        var models = await new OpenAi("k").GetAppModelInfoListAsync(Client(handler, OpenAiEndpoint), Ct);

        Assert.Equal(["gpt-5.2", "gpt-5-mini", "o3", "gpt-4.1"], models.Select(m => m.Id));
        Assert.Equal("https://api.openai.com/v1/models", handler.Requests.Single().Uri.ToString());
        Assert.Equal("Bearer k", handler.Requests.Single().Headers["authorization"]);
    }

    private const string RateLimited = """{"error":{"message":"Rate limit reached","type":"requests","code":"rate_limit_exceeded"}}""";

    public static TheoryData<string> CloudTypes => ["openai", "anthropic", "gemini"];

    private static (IInferenceBackend Backend, string Endpoint) Cloud(string type)
    {
        return type switch
        {
            "openai" => (new OpenAi("k"), OpenAiEndpoint),
            "anthropic" => (new Anthropic("k"), AnthropicEndpoint),
            _ => (new Gemini("k"), GeminiEndpoint),
        };
    }

    [Theory]
    [MemberData(nameof(CloudTypes))]
    public async Task Failed_model_list_keeps_the_status_and_the_body(string type)
    {
        var (backend, endpoint) = Cloud(type);
        var handler = new Handler(_ => (HttpStatusCode.TooManyRequests, RateLimited));

        var models = await backend.GetAppModelInfoListAsync(Client(handler, endpoint), Ct);

        Assert.Empty(models);
        Assert.StartsWith("HTTP 429: ", backend.ModelListError);
        Assert.Contains("rate_limit_exceeded", backend.ModelListError);
    }

    [Theory]
    [MemberData(nameof(CloudTypes))]
    public async Task Network_error_on_the_model_list_keeps_the_message(string type)
    {
        var (backend, endpoint) = Cloud(type);
        var handler = new Handler(_ => throw new HttpRequestException("Name or service not known"));

        var models = await backend.GetAppModelInfoListAsync(Client(handler, endpoint), Ct);

        Assert.Empty(models);
        Assert.Equal("Name or service not known", backend.ModelListError);
    }

    [Fact]
    public async Task Successful_model_list_clears_the_earlier_error()
    {
        var fail = true;
        var handler = new Handler(_ => fail ? (HttpStatusCode.InternalServerError, "") : (HttpStatusCode.OK, OpenAiModels));
        var openAi = new OpenAi("k");

        await openAi.GetAppModelInfoListAsync(Client(handler, OpenAiEndpoint), Ct);
        var failed = openAi.ModelListError;
        fail = false;
        var models = await openAi.GetAppModelInfoListAsync(Client(handler, OpenAiEndpoint), Ct);

        Assert.Equal("HTTP 500", failed);
        Assert.NotEmpty(models);
        Assert.Null(openAi.ModelListError);
    }

    [Fact]
    public void Local_backends_have_no_model_list_error()
    {
        Assert.Null(((IInferenceBackend)new Llamacpp()).ModelListError);
    }

    [Theory]
    [InlineData("gpt-5.2", "none,low,medium,high,xhigh")]
    [InlineData("gpt-5-mini", "minimal,low,medium,high")]
    [InlineData("gpt-5", "minimal,low,medium,high")]
    [InlineData("o3", "low,medium,high")]
    [InlineData("gpt-4.1", null)]
    public async Task OpenAi_thinking_levels_come_from_the_model_family(string id, string? levels)
    {
        var handler = new Handler(_ => (HttpStatusCode.OK, $$"""{"data":[{"id":"{{id}}"}]}"""));

        var model = await new OpenAi("k").GetAppModelInfoAsync(Client(handler, OpenAiEndpoint), id, Ct);

        Assert.Equal(levels, model.Features.ThinkingLevels is null ? null : string.Join(",", model.Features.ThinkingLevels));
        Assert.Equal(levels != null, model.Features.Thinking);
    }

    [Theory]
    [InlineData("gpt-5.2", 272000)]
    [InlineData("gpt-5-mini", 272000)]
    [InlineData("gpt-4.1-mini", 1047576)]
    [InlineData("gpt-4o", 128000)]
    [InlineData("o4-mini", 200000)]
    [InlineData("gpt-6.1-sol", 272000)]
    [InlineData("unknown-model", 272000)]
    public async Task OpenAi_context_size_comes_from_a_known_table_without_a_request(string id, int? expected)
    {
        var handler = new Handler(_ => (HttpStatusCode.OK, "{}"));

        var size = await new OpenAi("k").GetCtxSizeAsync(Client(handler, OpenAiEndpoint), id, Ct);

        Assert.Equal(expected, size);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public void OpenAi_request_uses_instructions_items_and_stateless_reasoning()
    {
        var request = new ChatRequest
        {
            Model = "gpt-5.2",
            MaxTokens = 2000,
            Tools = [new Tool { Type = "function", Function = new FunctionDefinition { Name = "read_file", Description = "Read", Parameters = JsonNode.Parse("""{"type":"object","properties":{"path":{"type":"string"}}}""")!.AsObject() } }],
            Messages =
            [
                new Message { Role = Role.System, Content = "be terse" },
                new Message { Role = Role.User, Content = "read a.txt" },
                new Message
                {
                    Role = Role.Assistant, Content = "Reading.",
                    ToolCalls = [new ToolCall { Id = "call_1", Type = "function", Function = new FunctionCall { Name = "read_file", Arguments = """{"path":"a.txt"}""" } }]
                },
                new Message { Role = Role.Tool, ToolCallId = "call_1", Content = "ok: one" },
            ],
            ToolChoice = "none",
        };

        var body = OpenAi.BuildRequest(request, null);

        Assert.Equal("be terse", (string?)body["instructions"]);
        Assert.Equal(2000, (int?)body["max_output_tokens"]);
        Assert.Null(body["max_tokens"]);
        Assert.False((bool?)body["store"]);
        Assert.Equal("reasoning.encrypted_content", (string?)body["include"]![0]);
        Assert.Equal("none", (string?)body["tool_choice"]);
        Assert.Null(body["reasoning"]);
        var tool = body["tools"]![0]!;
        Assert.Equal("function", (string?)tool["type"]);
        Assert.Equal("read_file", (string?)tool["name"]);
        Assert.False((bool?)tool["strict"]);
        Assert.Equal("string", (string?)tool["parameters"]!["properties"]!["path"]!["type"]);
        var input = body["input"]!.AsArray();
        Assert.Equal(4, input.Count);
        Assert.Equal("user", (string?)input[0]!["role"]);
        Assert.Equal("assistant", (string?)input[1]!["role"]);
        Assert.Equal("Reading.", (string?)input[1]!["content"]);
        Assert.Equal("function_call", (string?)input[2]!["type"]);
        Assert.Equal("call_1", (string?)input[2]!["call_id"]);
        Assert.Equal("""{"path":"a.txt"}""", (string?)input[2]!["arguments"]);
        Assert.Equal("function_call_output", (string?)input[3]!["type"]);
        Assert.Equal("call_1", (string?)input[3]!["call_id"]);
        Assert.Equal("ok: one", (string?)input[3]!["output"]);
    }

    [Theory]
    [InlineData("gpt-5.2", null, "high", "high")]
    [InlineData("gpt-5.2", false, null, "none")]
    [InlineData("gpt-5-mini", false, null, "minimal")]
    [InlineData("o3", false, null, null)]
    [InlineData("gpt-5.2", true, null, null)]
    public void OpenAi_thinking_maps_to_reasoning_effort(string model, bool? enabled, string? level, string? effort)
    {
        var body = OpenAi.BuildRequest(new ChatRequest { Model = model, Messages = [new Message { Role = Role.User, Content = "hi" }] }, new ModelThinking { Enabled = enabled, Level = level });

        Assert.Equal(effort, (string?)body["reasoning"]?["effort"]);
        Assert.Null(body["chat_template_kwargs"]);
        Assert.Null(body["reasoning_effort"]);
    }

    [Fact]
    public void OpenAi_response_maps_text_tool_calls_reasoning_and_usage()
    {
        var response = OpenAi.ParseResponse(OpenAiResponse)!;
        var message = response.Choices![0].Message!;

        Assert.Equal("Reading.", message.Content);
        Assert.Equal("plan", message.ReasoningContent);
        var call = message.ToolCalls!.Single();
        Assert.Equal("call_1", call.Id);
        Assert.Equal("read_file", call.Function!.Name);
        Assert.Equal("""{"path":"a.txt"}""", call.Function.Arguments);
        Assert.Equal("tool_calls", response.Choices[0].FinishReason);
        Assert.Equal(120, response.Usage!.PromptTokens);
        Assert.Equal(100, response.Usage.PromptTokensDetails!.CachedTokens);
        Assert.Equal(9, response.Usage.CompletionTokens);
        Assert.Equal(["reasoning", "message", "function_call"], message.ResponseItems!.Select(i => i.GetProperty("type").GetString()));
    }

    [Fact]
    public async Task OpenAi_output_items_round_trip_in_order_and_never_reach_other_servers()
    {
        var message = OpenAi.ParseResponse(OpenAiResponse)!.Choices![0].Message!;
        var handler = new Handler(_ => (HttpStatusCode.OK, OpenAiReply));
        var history = Request(new Message { Role = Role.User, Content = "q" }, message, new Message { Role = Role.Tool, ToolCallId = "call_1", Content = "ok" });

        var body = OpenAi.BuildRequest(history, null);
        var claude = Anthropic.BuildRequest(history, null).ToJsonString();
        await new GenericBackend().SendChatAsync(Client(handler, "http://host/"), Request(message), null, Ct);

        var input = body["input"]!.AsArray();
        Assert.Equal(["message", "reasoning", "message", "function_call", "function_call_output"], input.Select(i => (string?)i!["type"] ?? "message"));
        Assert.Equal("enc==", (string?)input[1]!["encrypted_content"]);
        Assert.DoesNotContain("enc==", claude);
        Assert.DoesNotContain("enc==", handler.Requests.Single().Body);
    }

    [Fact]
    public void OpenAi_incomplete_response_at_the_token_limit_is_length()
    {
        var response = OpenAi.ParseResponse("""{"status":"incomplete","incomplete_details":{"reason":"max_output_tokens"},"output":[{"type":"message","content":[{"type":"output_text","text":"par"}]}]}""")!;

        Assert.Equal("length", response.Choices![0].FinishReason);
        Assert.Equal("par", response.Choices[0].Message!.Content);
    }

    [Fact]
    public void OpenAi_refusal_says_so()
    {
        var response = OpenAi.ParseResponse("""{"status":"completed","output":[{"type":"message","content":[{"type":"refusal","refusal":"no"}]}]}""")!;

        Assert.Equal("(The model declined this request: no)", response.Choices![0].Message!.Content);
    }

    [Fact]
    public async Task OpenAi_chat_goes_to_v1_responses_with_a_bearer_key()
    {
        var handler = new Handler(_ => (HttpStatusCode.OK, OpenAiResponse));

        var result = await new OpenAi("k").SendChatAsync(Client(handler, OpenAiEndpoint), Request(new Message { Role = Role.User, Content = "hi" }), null, Ct);

        Assert.Null(result.Error);
        Assert.Equal("https://api.openai.com/v1/responses", handler.Requests.Single().Uri.ToString());
        Assert.Equal("Bearer k", handler.Requests.Single().Headers["authorization"]);
    }

    [Fact]
    public async Task OpenAi_http_error_is_returned_with_its_status()
    {
        var handler = new Handler(_ => (HttpStatusCode.BadRequest, """{"error":{"message":"Unsupported value: 'reasoning.effort'","type":"invalid_request_error","param":"reasoning.effort"}}"""));

        var result = await new OpenAi("k").SendChatAsync(Client(handler, OpenAiEndpoint), Request(new Message { Role = Role.User, Content = "hi" }), null, Ct);

        Assert.Null(result.Response);
        Assert.Equal(400, result.Status);
        Assert.Contains("reasoning.effort", result.Error);
    }

    [Fact]
    public async Task OpenAi_unreachable_server_is_an_error_not_a_crash()
    {
        var handler = new Handler(_ => throw new HttpRequestException("no route"));

        var result = await new OpenAi("k").SendChatAsync(Client(handler, OpenAiEndpoint), Request(new Message { Role = Role.User, Content = "hi" }), null, Ct);

        Assert.Contains("no route", result.Error);
        Assert.NotNull(result.Exception);
    }

    [Theory]
    [InlineData("https://api.openai.com/v1/")]
    [InlineData("https://api.openai.com/")]
    public async Task OpenAi_host_is_detected_and_asks_v1_models_once_for_the_list(string endpoint)
    {
        var handler = new Handler(_ => (HttpStatusCode.OK, OpenAiModels));
        var provider = new BackendProvider(Client(handler, endpoint), new HarnessSettings(), new Backends { Id = "openai" });

        var backend = await provider.GetBackendAsync(Ct);

        Assert.Equal(BackendType.OpenAi, backend.Type);
        Assert.Equal("https://api.openai.com/v1/models", handler.Requests.Single().Uri.ToString());
        Assert.Equal(4, provider.BackendData!.AppModels!.Count);
    }

    [Fact]
    public async Task OpenAi_type_from_settings_is_used()
    {
        var provider = new BackendProvider(Client(new Handler(_ => (HttpStatusCode.OK, "{}")), "https://proxy.example/"), new HarnessSettings(), new Backends { Id = "o", Type = "OpenAI" });

        var backend = await provider.GetBackendAsync(Ct);

        Assert.Equal(BackendType.OpenAi, backend.Type);
        Assert.Equal("https://platform.openai.com/usage", BackendProvider.DefaultCostPage(backend.Type));
    }

    private static ImagePart Img(string name, string type = "image/png", int w = 100, int h = 50) => new() { MediaType = type, Base64 = "QUJD", Name = name, Bytes = 3, Width = w, Height = h };

    [Fact]
    public void Anthropic_user_message_with_images_has_image_blocks_before_the_text()
    {
        var request = new ChatRequest { Model = "c", Messages = [new Message { Role = Role.User, Content = "what is this", Images = [Img("a.png"), Img("b.jpg", "image/jpeg")] }] };

        var body = Anthropic.BuildRequest(request, null);

        var blocks = body["messages"]![0]!["content"]!.AsArray();
        Assert.Equal(["image", "image", "text"], blocks.Select(b => (string?)b!["type"]));
        Assert.Equal("base64", (string?)blocks[0]!["source"]!["type"]);
        Assert.Equal("image/png", (string?)blocks[0]!["source"]!["media_type"]);
        Assert.Equal("QUJD", (string?)blocks[0]!["source"]!["data"]);
        Assert.Equal("image/jpeg", (string?)blocks[1]!["source"]!["media_type"]);
    }

    [Fact]
    public void Anthropic_tool_result_with_images_has_text_and_image_blocks()
    {
        var request = new ChatRequest { Model = "c", Messages = [
            new Message { Role = Role.User, Content = "look" },
            new Message { Role = Role.Assistant, ToolCalls = [new ToolCall { Id = "t1", Type = "function", Function = new FunctionCall { Name = "shot", Arguments = "{}" } }] },
            new Message { Role = Role.Tool, ToolCallId = "t1", Content = "the scene", Images = [Img("shot.png")] }] };

        var body = Anthropic.BuildRequest(request, null);

        var result = body["messages"]![2]!["content"]![0]!;
        Assert.Equal("tool_result", (string?)result["type"]);
        Assert.Equal(["text", "image"], result["content"]!.AsArray().Select(b => (string?)b!["type"]));
        Assert.Equal("QUJD", (string?)result["content"]![1]!["source"]!["data"]);
    }

    [Fact]
    public void OpenAi_responses_tool_images_go_in_the_function_call_output()
    {
        var request = new ChatRequest { Model = "g", Messages = [
            new Message { Role = Role.User, Content = "look" },
            new Message { Role = Role.Assistant, ToolCalls = [new ToolCall { Id = "t1", Type = "function", Function = new FunctionCall { Name = "shot", Arguments = "{}" } }] },
            new Message { Role = Role.Tool, ToolCallId = "t1", Content = "the scene", Images = [Img("shot.png")] }] };

        var input = OpenAi.BuildRequest(request, null)["input"]!.AsArray();

        var output = input.First(i => (string?)i!["type"] == "function_call_output")!;
        Assert.Equal(input.Count - 1, input.IndexOf(output));
        var parts = output["output"]!.AsArray();
        Assert.Equal(["input_text", "input_image"], parts.Select(p => (string?)p!["type"]));
        Assert.Equal("the scene", (string?)parts[0]!["text"]);
        Assert.Equal("data:image/png;base64,QUJD", (string?)parts[1]!["image_url"]);
    }

    [Fact]
    public void OpenAi_responses_parallel_tool_images_do_not_split_tool_outputs()
    {
        var request = new ChatRequest { Model = "g", Messages = [
            new Message { Role = Role.User, Content = "look" },
            new Message { Role = Role.Assistant, ToolCalls = [
                new ToolCall { Id = "t1", Type = "function", Function = new FunctionCall { Name = "shot", Arguments = "{}" } },
                new ToolCall { Id = "t2", Type = "function", Function = new FunctionCall { Name = "info", Arguments = "{}" } }] },
            new Message { Role = Role.Tool, ToolCallId = "t1", Content = "the scene", Images = [Img("shot.png")] },
            new Message { Role = Role.Tool, ToolCallId = "t2", Content = "ok" }] };

        var input = OpenAi.BuildRequest(request, null)["input"]!.AsArray();

        Assert.Equal(["user", "function_call", "function_call", "function_call_output", "function_call_output"],
            input.Select(i => (string?)i!["type"] ?? (string?)i["role"]));
    }

    [Fact]
    public async Task OpenAi_non_streaming_rejects_nameless_tool_call_and_normalizes_blank_arguments()
    {
        var nameless = new Handler(_ => (HttpStatusCode.OK, """{"status":"completed","output":[{"type":"function_call","call_id":"c1","arguments":"{}"}]}"""));
        var blankArgs = new Handler(_ => (HttpStatusCode.OK, """{"status":"completed","output":[{"type":"function_call","call_id":"c1","name":"list_dir","arguments":"   "}]}"""));

        var bad = await new OpenAi("k").SendChatAsync(Client(nameless, OpenAiEndpoint), Request(new Message { Role = Role.User, Content = "hi" }), null, Ct);
        var ok = await new OpenAi("k").SendChatAsync(Client(blankArgs, OpenAiEndpoint), Request(new Message { Role = Role.User, Content = "hi" }), null, Ct);

        Assert.Null(bad.Response);
        Assert.Contains("tool call without a name", bad.Error);
        Assert.Equal("{}", ok.Response!.Choices![0].Message!.ToolCalls![0].Function!.Arguments);
    }

    [Fact]
    public async Task OpenAi_requests_reasoning_summary_and_falls_back_when_org_is_unverified()
    {
        var handler = new Handler(request =>
        {
            var body = request.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
            return body.Contains("\"summary\"")
                ? (HttpStatusCode.BadRequest, """{"error":{"message":"Your organization must be verified to generate reasoning summaries.","type":"invalid_request_error","param":"reasoning.summary"}}""")
                : (HttpStatusCode.OK, OpenAiResponse);
        });
        var openAi = new OpenAi("k");
        var request = new ChatRequest { Model = "gpt-5.2", Messages = [new Message { Role = Role.User, Content = "hi" }] };

        var first = await openAi.SendChatAsync(Client(handler, OpenAiEndpoint), request, new ModelThinking { Level = "high" }, Ct);
        var second = await openAi.SendChatAsync(Client(handler, OpenAiEndpoint), request, new ModelThinking { Level = "high" }, Ct);

        Assert.NotNull(first.Response);
        Assert.NotNull(second.Response);
        Assert.Equal(3, handler.Requests.Count);
        Assert.Equal("auto", (string?)JsonNode.Parse(handler.Requests[0].Body!)!["reasoning"]!["summary"]);
        Assert.Null(JsonNode.Parse(handler.Requests[1].Body!)!["reasoning"]!["summary"]);
        Assert.Equal("high", (string?)JsonNode.Parse(handler.Requests[1].Body!)!["reasoning"]!["effort"]);
        Assert.Null(JsonNode.Parse(handler.Requests[2].Body!)!["reasoning"]!["summary"]);
    }

    [Fact]
    public void Anthropic_and_OpenAi_return_null_usage_when_response_has_no_usage()
    {
        var claude = Anthropic.ParseResponse("""{"content":[{"type":"text","text":"ok"}],"stop_reason":"end_turn"}""")!;
        var openAi = OpenAi.ParseResponse("""{"status":"completed","output":[{"type":"message","content":[{"type":"output_text","text":"ok"}]}]}""")!;

        Assert.Null(claude.Usage);
        Assert.Null(openAi.Usage);
    }

    [Fact]
    public void Anthropic_omits_tool_choice_when_there_are_no_tools()
    {
        var request = Request(new Message { Role = Role.User, Content = "hi" }) with { ToolChoice = "none" };

        var body = Anthropic.BuildRequest(request, null);

        Assert.False(body.ContainsKey("tool_choice"));
    }

    [Fact]
    public async Task Anthropic_context_exceeded_thinking_budget_error_is_not_retried_as_unsupported_thinking()
    {
        var handler = new Handler(_ => (HttpStatusCode.BadRequest, """{"type":"error","error":{"type":"invalid_request_error","code":"thinking_budget_capacity_insufficient","message":"effective output capacity after the thinking budget must fit"}}"""));
        var claude = new Anthropic("k");
        var request = new ChatRequest { Model = "claude-opus-5-5", Messages = [new Message { Role = Role.User, Content = "hi" }] };

        var result = await claude.SendChatAsync(Client(handler, AnthropicEndpoint), request, new ModelThinking { Enabled = true }, Ct);

        Assert.Null(result.Response);
        Assert.True(result.ContextExceeded);
        Assert.Null(result.Notice);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task Gemini_rejected_thinking_off_is_retried_without_reasoning_effort_and_remembered()
    {
        var handler = new Handler(request =>
        {
            var body = request.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
            return body.Contains("\"reasoning_effort\":\"none\"")
                ? (HttpStatusCode.BadRequest, """{"error":{"message":"Thinking cannot be disabled for this model (reasoning_effort: none)","status":"INVALID_ARGUMENT"}}""")
                : (HttpStatusCode.OK, OpenAiReply);
        });
        var gemini = new Gemini("k");
        var request = new ChatRequest { Model = "gemini-3-pro", Messages = [new Message { Role = Role.User, Content = "hi" }] };
        var thinking = new ModelThinking { Enabled = false };

        var first = await gemini.SendChatAsync(Client(handler, GeminiEndpoint), request, thinking, Ct);
        var second = await gemini.SendChatAsync(Client(handler, GeminiEndpoint), request, thinking, Ct);

        Assert.Equal("hi", first.Response!.Choices![0].Message!.Content);
        Assert.Contains("can't turn thinking off", first.Notice);
        Assert.Null(second.Notice);
        Assert.Equal(3, handler.Requests.Count);
        Assert.False(JsonNode.Parse(handler.Requests[1].Body!)!.AsObject().ContainsKey("reasoning_effort"));
        Assert.False(JsonNode.Parse(handler.Requests[2].Body!)!.AsObject().ContainsKey("reasoning_effort"));
    }

    [Theory]
    [InlineData(null, "low", "low")]
    [InlineData(false, null, "none")]
    [InlineData(false, "high", "none")]
    [InlineData(true, "high", "high")]
    [InlineData(true, null, null)]
    public async Task Ollama_thinking_uses_reasoning_effort_not_template_kwargs(bool? enabled, string? level, string? expected)
    {
        var handler = new Handler(_ => (HttpStatusCode.OK, OpenAiReply));
        var request = Request(new Message { Role = Role.User, Content = "hi" });
        request.ChatTemplateKwargs = new ChatTemplateKwargs { EnableThinking = true };

        await new Ollama().SendChatAsync(Client(handler, "http://host:11434/"), request, new ModelThinking { Enabled = enabled, Level = level }, Ct);

        var body = JsonNode.Parse(handler.Requests.Single().Body!)!.AsObject();
        Assert.Equal(expected, (string?)body["reasoning_effort"]);
        Assert.False(body.ContainsKey("chat_template_kwargs"));
    }

    [Theory]
    [InlineData(null, "low", "low", null)]
    [InlineData(false, null, "none", false)]
    [InlineData(true, "high", "high", true)]
    public async Task Vllm_thinking_sends_top_level_reasoning_effort_and_template_enable_thinking(bool? enabled, string? level, string? expectedEffort, bool? expectedEnable)
    {
        var handler = new Handler(_ => (HttpStatusCode.OK, OpenAiReply));
        var request = Request(new Message { Role = Role.User, Content = "hi" });

        await new Vllm().SendChatAsync(Client(handler, "http://host:8000/"), request, new ModelThinking { Enabled = enabled, Level = level }, Ct);

        var body = JsonNode.Parse(handler.Requests.Single().Body!)!.AsObject();
        Assert.Equal(expectedEffort, (string?)body["reasoning_effort"]);
        Assert.Equal(expectedEnable, (bool?)body["chat_template_kwargs"]?["enable_thinking"]);
    }

    [Fact]
    public void Anthropic_image_only_message_is_still_sent()
    {
        var request = new ChatRequest { Model = "c", Messages = [new Message { Role = Role.User, Images = [Img("a.png")] }] };

        var body = Anthropic.BuildRequest(request, null);

        Assert.Equal(["image"], body["messages"]![0]!["content"]!.AsArray().Select(b => (string?)b!["type"]));
    }

    [Fact]
    public void OpenAi_responses_user_message_with_images_has_text_and_image_parts()
    {
        var request = new ChatRequest { Model = "g", Messages = [new Message { Role = Role.User, Content = "what is this", Images = [Img("a.png")] }] };

        var body = OpenAi.BuildRequest(request, null);

        var parts = body["input"]![0]!["content"]!.AsArray();
        Assert.Equal(["input_text", "input_image"], parts.Select(p => (string?)p!["type"]));
        Assert.Equal("what is this", (string?)parts[0]!["text"]);
        Assert.Equal("data:image/png;base64,QUJD", (string?)parts[1]!["image_url"]);
    }

    [Fact]
    public void OpenAi_responses_user_message_without_images_keeps_a_plain_string()
    {
        var request = new ChatRequest { Model = "g", Messages = [new Message { Role = Role.User, Content = "hi" }] };

        var body = OpenAi.BuildRequest(request, null);

        Assert.Equal("hi", (string?)body["input"]![0]!["content"]);
    }

    public static TheoryData<string> AllSenders => ["generic", "anthropic", "openai"];

    private static IInferenceBackend Sender(string kind) => kind switch
    {
        "anthropic" => new Anthropic("k"),
        "openai" => new OpenAi("k"),
        _ => new GenericBackend()
    };

    [Theory]
    [MemberData(nameof(AllSenders))]
    public async Task A_request_timeout_is_an_error_not_a_cancel(string kind)
    {
        var handler = new Handler(_ => throw new TaskCanceledException("The request was canceled due to the configured HttpClient.Timeout"));

        var result = await Sender(kind).SendChatAsync(Client(handler, "https://host/"), Request(new Message { Role = Role.User, Content = "hi" }), null, Ct);

        Assert.Null(result.Response);
        Assert.Contains("timed out", result.Error);
    }

    [Theory]
    [MemberData(nameof(AllSenders))]
    public async Task A_user_cancel_still_cancels(string kind)
    {
        using var cancel = new CancellationTokenSource();
        await cancel.CancelAsync();
        var handler = new Handler(_ => (HttpStatusCode.OK, OpenAiReply));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Sender(kind).SendChatAsync(Client(handler, "https://host/"), Request(new Message { Role = Role.User, Content = "hi" }), null, cancel.Token));
    }

    [Theory]
    [MemberData(nameof(AllSenders))]
    public async Task An_unexpected_body_is_an_error_not_a_crash(string kind)
    {
        var handler = new Handler(_ => (HttpStatusCode.OK, "[1, 2, 3]"));

        var result = await Sender(kind).SendChatAsync(Client(handler, "https://host/"), Request(new Message { Role = Role.User, Content = "hi" }), null, Ct);

        Assert.Null(result.Response);
        Assert.NotNull(result.Error);
    }
}

[Collection(nameof(SecretsCollection))]
public class ModelListErrorSecretsTests
{
    private sealed class Unauthorized(string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
        }
    }

    [Fact]
    public async Task Model_list_error_is_cut_short_on_one_line_without_secrets()
    {
        var secret = $"sk-test-{Guid.NewGuid():N}";
        Secrets.Add(secret);
        var body = $"bad key {secret}\n\n  details " + new string('x', 500);
        var openAi = new OpenAi("k");

        await openAi.GetAppModelInfoListAsync(new HttpClient(new Unauthorized(body)) { BaseAddress = new Uri("https://api.openai.com/v1/") }, TestContext.Current.CancellationToken);

        var error = openAi.ModelListError!;
        Assert.StartsWith($"HTTP 401: bad key {Secrets.Hidden} details x", error);
        Assert.DoesNotContain(secret, error);
        Assert.DoesNotContain("\n", error);
        Assert.EndsWith("…", error);
        Assert.Equal("HTTP 401: ".Length + 200 + 1, error.Length);
    }
}
