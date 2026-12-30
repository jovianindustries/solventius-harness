using System.Net;
using System.Text;

using SolventiusHarness.Backend;

namespace SolventiusHarness.Tests;

public class BackendProviderTests
{
    private const string LlamaSwapJson =
        """
        {"data":[{"id":"lfm2.5-8b-a1b-cpu","object":"model","created":1792225307,"owned_by":"llama-swap",
          "architecture":{"input_modalities":["text"],"modality":"text->text","output_modalities":["text"]},
          "capabilities":{"function_calling":true},"supported_parameters":["tools","tool_choice"],
          "context_length":32768,"context_window":32768,"meta":{"llamaswap":{"type":"model"},"n_ctx":32768},
          "status":{"value":"unloaded"}}],"object":"list"}
        """;

    private const string LlamaCppJson =
        """
        {"models":[{"name":"qwen","model":"qwen","modified_at":"","size":"","digest":"","type":"model",
          "capabilities":["completion"],"details":{"format":"gguf"}}],
         "object":"list",
         "data":[{"id":"qwen","aliases":[],"tags":[],"object":"model","created":1792225307,"owned_by":"llamacpp",
          "meta":{"vocab_type":2,"n_vocab":151936,"n_ctx":65536,"n_ctx_train":262144,"n_embd":5120,"n_params":27000000000,"size":1,"ftype":"Q4_K"}}]}
        """;

    private const string NinferJson =
        """
        {"object":"list","data":[{"id":"qwen3.8-27b","object":"model","created":1792225307,"owned_by":"ninfer","max_model_len":65536}]}
        """;

    private const string VllmJson =
        """
        {"object":"list","data":[{"id":"Qwen/Qwen3-8B","object":"model","created":1792225307,"owned_by":"vllm","root":"Qwen/Qwen3-8B","parent":null,"max_model_len":40960,"permission":[]}]}
        """;

    private const string OllamaTagsJson =
        """
        {"models":[
          {"name":"qwen3:8b","model":"qwen3:8b","size":5225388164,"digest":"abc","details":{"format":"gguf"},"capabilities":["completion","tools","thinking"]},
          {"name":"llava:latest","model":"llava:latest","size":4733363377,"digest":"def","details":{"format":"gguf"},"capabilities":["completion","vision"]},
          {"name":"old:latest","model":"old:latest","size":1,"digest":"ghi"}]}
        """;

    private const string OllamaPsJson =
        """
        {"models":[{"name":"qwen3:8b","model":"qwen3:8b","size":6000000000,"digest":"abc","expires_at":"2026-10-18T10:00:00Z","size_vram":6000000000,"context_length":8192}]}
        """;

    private const string LmStudioJson =
        """
        {"models":[
          {"type":"llm","publisher":"google","key":"google/gemma-4-26b-a4b","display_name":"Gemma 4 26B A4B","architecture":"gemma4",
           "quantization":{"name":"Q4_K_M","bits_per_weight":4},"size_bytes":17000000000,"params_string":"26B",
           "loaded_instances":[{"id":"google/gemma-4-26b-a4b","config":{"context_length":4096,"eval_batch_size":512,"flash_attention":true}}],
           "max_context_length":131072,"format":"gguf",
           "capabilities":{"vision":true,"trained_for_tool_use":true,"reasoning":{"allowed_options":["off","on"],"default":"on"}}},
          {"type":"llm","publisher":"openai","key":"openai/gpt-oss-20b","display_name":"gpt-oss 20B","architecture":"gpt-oss",
           "loaded_instances":[],"max_context_length":131072,"format":"gguf",
           "capabilities":{"vision":false,"trained_for_tool_use":true,"reasoning":{"allowed_options":["low","medium","high"],"default":"medium"}}},
          {"type":"llm","publisher":"deepseek","key":"deepseek/deepseek-r1","loaded_instances":[],"max_context_length":131072,"format":"gguf",
           "capabilities":{"vision":false,"trained_for_tool_use":false}},
          {"type":"embedding","publisher":"nomic-ai","key":"text-embedding-nomic-embed-text-v1.5","loaded_instances":[],"max_context_length":2048,"format":"gguf"}]}
        """;

    private sealed class StubHandler(Func<HttpRequestMessage, CancellationToken, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<Uri> Requests { get; } = [];

        public StubHandler(string body, HttpStatusCode status = HttpStatusCode.OK)
            : this((_, _) => new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") })
        {
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add(request.RequestUri!);
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(respond(request, ct));
        }
    }

    private static HttpClient Client(HttpMessageHandler handler)
    {
        return new HttpClient(handler) { BaseAddress = new Uri("http://host:11434/") };
    }

    private static StubHandler Routes(params (string Path, string Body)[] routes)
    {
        return new StubHandler((request, _) =>
        {
            foreach (var (path, body) in routes)
            {
                if (request.RequestUri!.AbsolutePath == path)
                {
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
                }
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });
    }

    private static BackendProvider Provider(HttpMessageHandler handler, string? type = null, string? activeModel = null)
    {
        var settings = new HarnessSettings { AppState = new AppState { ActiveModel = activeModel } };
        return new BackendProvider(Client(handler), settings, new Backends { Id = "local", Type = type });
    }

    private static Task<IInferenceBackend> Detect(HttpMessageHandler handler, CancellationToken? ct = null)
    {
        return Provider(handler).GetBackendAsync(ct ?? TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData(LlamaSwapJson, BackendType.LlamaSwap)]
    [InlineData(LlamaCppJson, BackendType.Llamacpp)]
    [InlineData(NinferJson, BackendType.Ninfer)]
    [InlineData(VllmJson, BackendType.Vllm)]
    public async Task Owned_by_picks_the_backend(string body, BackendType expected)
    {
        var backend = await Detect(new StubHandler(body));

        Assert.Equal(expected, backend.Type);
    }

    [Fact]
    public async Task Owned_by_is_compared_ignoring_case()
    {
        var backend = await Detect(new StubHandler(LlamaSwapJson.Replace("\"llama-swap\"", "\"Llama-Swap\"")));

        Assert.Equal(BackendType.LlamaSwap, backend.Type);
    }

    [Fact]
    public async Task Asks_v1_models_relative_to_the_endpoint()
    {
        var handler = new StubHandler(LlamaSwapJson);

        await Detect(handler);

        Assert.NotEmpty(handler.Requests);
        Assert.All(handler.Requests, uri => Assert.Equal("http://host:11434/v1/models", uri.ToString()));
    }

    [Theory]
    [InlineData("""{"object":"list","data":[{"id":"m"}]}""")]
    [InlineData("""{"object":"list","data":[{"id":"m","owned_by":"library"}]}""")]
    [InlineData("""{"object":"list","data":[]}""")]
    [InlineData("""{"object":"list"}""")]
    [InlineData("""{ broken""")]
    [InlineData("""<html>not json</html>""")]
    public async Task Unrecognised_answer_falls_back_to_generic(string body)
    {
        var backend = await Detect(new StubHandler(body));

        Assert.Equal(BackendType.Generic, backend.Type);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task Error_status_falls_back_to_generic(HttpStatusCode status)
    {
        var backend = await Detect(new StubHandler(LlamaSwapJson, status));

        Assert.Equal(BackendType.Generic, backend.Type);
    }

    [Fact]
    public async Task Unreachable_server_falls_back_to_generic()
    {
        var backend = await Detect(new StubHandler((_, _) => throw new HttpRequestException("connection refused")));

        Assert.Equal(BackendType.Generic, backend.Type);
    }

    [Fact]
    public async Task Timeout_falls_back_to_generic()
    {
        var backend = await Detect(new StubHandler((_, _) => throw new TaskCanceledException("timeout", new TimeoutException())));

        Assert.Equal(BackendType.Generic, backend.Type);
    }

    [Fact]
    public async Task User_cancel_is_not_swallowed()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Detect(new StubHandler(LlamaSwapJson), cts.Token));
    }

    [Theory]
    [InlineData("llama-swap", BackendType.LlamaSwap)]
    [InlineData("LlamaSwap", BackendType.LlamaSwap)]
    [InlineData("llama.cpp", BackendType.Llamacpp)]
    [InlineData("LLAMACPP", BackendType.Llamacpp)]
    [InlineData(" ninfer ", BackendType.Ninfer)]
    [InlineData("Ollama", BackendType.Ollama)]
    [InlineData("vllm", BackendType.Vllm)]
    [InlineData("generic", BackendType.Generic)]
    [InlineData("openai-compatible", BackendType.Generic)]
    [InlineData("OpenAI-Compatible", BackendType.Generic)]
    [InlineData("Gemini", BackendType.Gemini)]
    [InlineData("ANTHROPIC", BackendType.Anthropic)]
    [InlineData("OpenAI", BackendType.OpenAi)]
    [InlineData("lmstudio", BackendType.LmStudio)]
    [InlineData("LM-Studio", BackendType.LmStudio)]
    public void Type_names_are_parsed_ignoring_case(string text, BackendType expected)
    {
        Assert.True(BackendProvider.TryParseType(text, out var type));
        Assert.Equal(expected, type);
    }

    [Theory]
    [InlineData("None")]
    [InlineData("3")]
    [InlineData("llama")]
    [InlineData("lm studio")]
    [InlineData("")]
    [InlineData(null)]
    public void Unknown_type_names_are_rejected(string? text)
    {
        Assert.False(BackendProvider.TryParseType(text, out _));
    }

    [Fact]
    public async Task Type_from_settings_skips_detection()
    {
        var handler = Routes(("/v1/models", LlamaSwapJson), ("/api/tags", OllamaTagsJson));
        var provider = Provider(handler, type: "ollama");

        var backend = await provider.GetBackendAsync(TestContext.Current.CancellationToken);

        Assert.Equal(BackendType.Ollama, backend.Type);
        Assert.DoesNotContain(handler.Requests, uri => uri.AbsolutePath == "/v1/models");
        Assert.Empty(provider.Warnings);
    }

    [Fact]
    public async Task Unknown_type_warns_once_and_detects()
    {
        var provider = Provider(new StubHandler(LlamaSwapJson), type: "lama-swop");

        var backend = await provider.GetBackendAsync(TestContext.Current.CancellationToken);

        Assert.Equal(BackendType.LlamaSwap, backend.Type);
        var warning = Assert.Single(provider.Warnings);
        Assert.Contains("lama-swop", warning.Message);
        Assert.Contains(BackendProvider.ValidTypes, warning.Message);
    }

    [Fact]
    public async Task Api_version_answer_detects_ollama()
    {
        var backend = await Detect(Routes(("/api/version", """{"version":"0.12.6"}""")));

        Assert.Equal(BackendType.Ollama, backend.Type);
    }

    [Fact]
    public async Task Api_v1_models_with_keys_detects_lm_studio()
    {
        var handler = Routes(("/v1/models", """{"data":[{"id":"google/gemma-4-26b-a4b","object":"model","owned_by":"organization_owner"}],"object":"list"}"""), ("/api/v1/models", LmStudioJson), ("/api/version", """{"version":"0.12.6"}"""));

        var backend = await Detect(handler);

        Assert.Equal(BackendType.LmStudio, backend.Type);
    }

    [Fact]
    public async Task Api_v1_models_without_keys_is_not_lm_studio()
    {
        var backend = await Detect(Routes(("/api/v1/models", """{"models":[{"name":"qwen3:8b"}]}""")));

        Assert.Equal(BackendType.Generic, backend.Type);
    }

    [Fact]
    public async Task Lm_studio_lists_only_llms_with_capabilities()
    {
        var provider = Provider(Routes(("/api/v1/models", LmStudioJson)), type: "lmstudio");

        await provider.GetBackendAsync(TestContext.Current.CancellationToken);

        var models = provider.BackendData!.AppModels!;
        Assert.Equal(["google/gemma-4-26b-a4b", "openai/gpt-oss-20b", "deepseek/deepseek-r1"], models.Select(m => m.Id));
        Assert.True(models[0].Features.ToolCalling);
        Assert.True(models[0].InputSupport.Vision);
        Assert.True(models[0].Features.Thinking);
        Assert.Null(models[0].Features.ThinkingLevels);
        Assert.Equal(["low", "medium", "high"], models[1].Features.ThinkingLevels!);
        Assert.False(models[1].InputSupport.Vision);
        Assert.False(models[2].Features.ToolCalling);
        Assert.False(models[2].Features.Thinking);
    }

    [Fact]
    public async Task Lm_studio_context_size_comes_from_the_loaded_instance()
    {
        var client = Client(Routes(("/api/v1/models", LmStudioJson)));

        var ctx = await new LmStudio().GetCtxSizeAsync(client, "google/gemma-4-26b-a4b", TestContext.Current.CancellationToken);

        Assert.Equal(4096, ctx);
    }

    [Fact]
    public async Task Lm_studio_model_not_loaded_has_unknown_context_size()
    {
        var client = Client(Routes(("/api/v1/models", LmStudioJson)));

        var ctx = await new LmStudio().GetCtxSizeAsync(client, "openai/gpt-oss-20b", TestContext.Current.CancellationToken);

        Assert.Null(ctx);
    }

    [Fact]
    public async Task Api_version_without_version_is_not_ollama()
    {
        var backend = await Detect(Routes(("/api/version", """{"error":"nope"}""")));

        Assert.Equal(BackendType.Generic, backend.Type);
    }

    [Fact]
    public async Task Llama_swap_lists_models_with_capabilities()
    {
        var json = LlamaSwapJson.Replace("\"capabilities\":{\"function_calling\":true}", "\"capabilities\":{\"function_calling\":true,\"vision\":true}");
        var provider = Provider(new StubHandler(json));

        await provider.GetBackendAsync(TestContext.Current.CancellationToken);

        var model = Assert.Single(provider.BackendData!.AppModels!);
        Assert.Equal("lfm2.5-8b-a1b-cpu", model.Id);
        Assert.True(model.Features.ToolCalling);
        Assert.True(model.InputSupport.Vision);
        Assert.True(model.InputSupport.Text);
        Assert.True(model.OutputSupport.Text);
        Assert.Null(model.InputSupport.Audio);
    }

    [Fact]
    public async Task Undeclared_capabilities_stay_unknown()
    {
        var provider = Provider(new StubHandler(NinferJson));

        await provider.GetBackendAsync(TestContext.Current.CancellationToken);

        var model = Assert.Single(provider.BackendData!.AppModels!);
        Assert.Null(model.Features.ToolCalling);
        Assert.Null(model.InputSupport.Vision);
        Assert.Null(model.InputSupport.Text);
    }

    [Fact]
    public async Task Generic_lists_models_whose_status_is_a_string()
    {
        const string bedrockJson =
            """
            {"data":[{"created":1775692800,"data_retention":{"allowed_modes":["none","default"],"mode":"default","source":"model_default"},
              "id":"anthropic.claude-opus-4-7","object":"model","owned_by":"system","status":"available"}]}
            """;
        var provider = Provider(new StubHandler(bedrockJson), type: "generic");

        await provider.GetBackendAsync(TestContext.Current.CancellationToken);

        var model = Assert.Single(provider.BackendData!.AppModels!);
        Assert.Equal("anthropic.claude-opus-4-7", model.Id);
    }

    [Fact]
    public async Task Llamacpp_vision_comes_from_input_modalities()
    {
        var json = LlamaCppJson.Replace("\"owned_by\":\"llamacpp\",", "\"owned_by\":\"llamacpp\",\"architecture\":{\"input_modalities\":[\"text\",\"image\"],\"output_modalities\":[\"text\"]},");
        var provider = Provider(new StubHandler(json));

        await provider.GetBackendAsync(TestContext.Current.CancellationToken);

        Assert.True(Assert.Single(provider.BackendData!.AppModels!).InputSupport.Vision);
    }

    [Theory]
    [InlineData(LlamaSwapJson, "lfm2.5-8b-a1b-cpu", 32768)]
    [InlineData(LlamaCppJson, "qwen", 65536)]
    [InlineData(NinferJson, "qwen3.8-27b", 65536)]
    [InlineData(VllmJson, "Qwen/Qwen3-8B", 40960)]
    public async Task Active_model_context_size_comes_from_the_server(string body, string activeModel, int expected)
    {
        var client = Client(new StubHandler(body));
        var settings = new HarnessSettings();
        var provider = new BackendProvider(client, settings, new Backends { Id = "test", Endpoint = "http://host:11434" });

        var backend = await provider.GetBackendAsync(TestContext.Current.CancellationToken);
        var ctx = await backend.GetCtxSizeAsync(client, activeModel, TestContext.Current.CancellationToken);

        Assert.Equal(expected, ctx);
    }

    [Theory]
    [InlineData("\"context_length\":32768", "\"context_length\":0")]
    [InlineData("\"context_length\":32768,", "")]
    public async Task Zero_or_missing_context_size_is_unknown(string from, string to)
    {
        var client = Client(new StubHandler(LlamaSwapJson.Replace(from, to)));

        var ctx = await new LlamaSwap().GetCtxSizeAsync(client, "lfm2.5-8b-a1b-cpu", TestContext.Current.CancellationToken);

        Assert.Null(ctx);
    }

    [Fact]
    public async Task Get_backend_does_not_fetch_context_size_during_detection()
    {
        var handler = new StubHandler(LlamaSwapJson);
        var provider = Provider(handler, activeModel: "lfm2.5-8b-a1b-cpu");

        await provider.GetBackendAsync(TestContext.Current.CancellationToken);

        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public async Task Ollama_lists_models_with_capabilities()
    {
        var provider = Provider(Routes(("/api/tags", OllamaTagsJson)), type: "ollama");

        await provider.GetBackendAsync(TestContext.Current.CancellationToken);

        var models = provider.BackendData!.AppModels!;
        Assert.Equal(["qwen3:8b", "llava:latest", "old:latest"], models.Select(m => m.Id));
        Assert.True(models[0].Features.ToolCalling);
        Assert.True(models[0].Features.Thinking);
        Assert.False(models[0].InputSupport.Vision);
        Assert.True(models[1].InputSupport.Vision);
        Assert.False(models[1].Features.ToolCalling);
        Assert.Null(models[2].Features.ToolCalling);
        Assert.Null(models[2].InputSupport.Vision);
    }

    [Fact]
    public async Task Ollama_context_size_comes_from_running_models()
    {
        var client = Client(Routes(("/api/tags", OllamaTagsJson), ("/api/ps", OllamaPsJson)));

        var ctx = await new Ollama().GetCtxSizeAsync(client, "qwen3:8b", TestContext.Current.CancellationToken);

        Assert.Equal(8192, ctx);
    }

    [Fact]
    public async Task Ollama_model_not_running_has_unknown_context_size()
    {
        var client = Client(Routes(("/api/tags", OllamaTagsJson), ("/api/ps", OllamaPsJson)));

        var ctx = await new Ollama().GetCtxSizeAsync(client, "llava:latest", TestContext.Current.CancellationToken);

        Assert.Null(ctx);
    }

    [Fact]
    public async Task Generic_backend_lists_the_models_of_v1_models()
    {
        var handler = new StubHandler("""{"object":"list","data":[{"id":"m"}]}""");
        var provider = Provider(handler, type: "generic", activeModel: "m");

        await provider.GetBackendAsync(TestContext.Current.CancellationToken);

        Assert.Equal("m", Assert.Single(provider.BackendData!.AppModels!).Id);
        Assert.All(handler.Requests, uri => Assert.Equal("/v1/models", uri.AbsolutePath));
    }

    [Fact]
    public async Task Non_chat_model_types_are_not_listed()
    {
        var handler = new StubHandler("""{"object":"list","data":[{"id":"chat","model_type":"text"},{"id":"fast","model_type":"system-one"},{"id":"plain"},{"id":"rerank","model_type":"rerank"},{"id":"embed","model_type":"embedding"},{"id":"whisper","model_type":"Speech-To-Text"}]}""");
        var provider = Provider(handler, type: "generic");

        await provider.GetBackendAsync(TestContext.Current.CancellationToken);

        Assert.Equal(["chat", "fast", "plain"], provider.BackendData!.AppModels!.Select(m => m.Id));
    }

    [Fact]
    public async Task Generic_backend_reads_context_length_when_given()
    {
        var client = Client(new StubHandler("""{"object":"list","data":[{"id":"m","context_length":131072}]}"""));

        var ctx = await new GenericBackend().GetCtxSizeAsync(client, "m", TestContext.Current.CancellationToken);

        Assert.Equal(131072, ctx);
    }

    [Fact]
    public async Task Ollama_single_model_info_reads_capabilities_from_api_show()
    {
        var handler = new StubHandler((request, _) =>
        {
            if (request.Method == HttpMethod.Post && request.RequestUri!.AbsolutePath == "/api/show")
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"capabilities":["completion","tools","thinking","vision"]}""", Encoding.UTF8, "application/json")
                };
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        var info = await new Ollama().GetAppModelInfoAsync(Client(handler), "qwen3:8b", TestContext.Current.CancellationToken);

        Assert.Equal("qwen3:8b", info.Id);
        Assert.True(info.Features.ToolCalling);
        Assert.True(info.Features.Thinking);
        Assert.True(info.InputSupport.Vision);
        Assert.True(info.InputSupport.Text);
    }

    [Fact]
    public async Task Unreachable_server_gives_empty_backend_data()
    {
        var provider = Provider(new StubHandler((_, _) => throw new HttpRequestException("connection refused")), type: "llama-swap", activeModel: "m");

        var backend = await provider.GetBackendAsync(TestContext.Current.CancellationToken);

        Assert.Equal(BackendType.LlamaSwap, backend.Type);
        Assert.Null(provider.BackendData!.AppModels);
    }

    [Fact]
    public async Task Malformed_api_key_warns_instead_of_throwing()
    {
        string envName = $"SOLV_TEST_BAD_KEY_{Guid.NewGuid():N}";
        Environment.SetEnvironmentVariable(envName, "bad\r\nkey");
        try
        {
            var client = Client(new StubHandler("""{"object":"list","data":[{"id":"m"}]}"""));
            var provider = new BackendProvider(client, new HarnessSettings(), new Backends { Id = "local", Type = "generic", Endpoint = "http://host:11434", ApiKeyEnv = envName });

            var backend = await provider.GetBackendAsync(TestContext.Current.CancellationToken);

            Assert.Equal(BackendType.Generic, backend.Type);
            Assert.Null(client.DefaultRequestHeaders.Authorization);
            Assert.Contains(provider.Warnings, w => w.Message.Contains("invalid HTTP header characters", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            Environment.SetEnvironmentVariable(envName, null);
        }
    }
}
