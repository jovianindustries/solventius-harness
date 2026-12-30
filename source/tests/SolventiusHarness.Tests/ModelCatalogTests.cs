using System.Net;
using System.Text;

using SolventiusHarness.Backend;
using SolventiusHarness.Core;

namespace SolventiusHarness.Tests;

public class ModelCatalogTests
{
    private static string LlamaSwapModels(params (string Id, int Context)[] models)
    {
        var entries = models.Select(m => $$"""{"id":"{{m.Id}}","object":"model","owned_by":"llama-swap","context_length":{{m.Context}}}""");
        return $$"""{"object":"list","data":[{{string.Join(",", entries)}}]}""";
    }

    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        public static Handler Json(string body)
        {
            return new Handler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") }));
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            return respond(request, ct);
        }
    }

    private static ModelCatalog Catalog(HarnessSettings settings, Dictionary<string, HttpMessageHandler> handlers, TimeSpan? timeout = null)
    {
        return new ModelCatalog(settings, uri => new HttpClient(handlers[uri.Host]) { BaseAddress = uri })
        {
            DetectionTimeout = timeout ?? TimeSpan.FromSeconds(5)
        };
    }

    private static HarnessSettings Settings(List<Backends>? backends = null, List<ModelConfig>? userModels = null, string? activeModel = null)
    {
        return new HarnessSettings
        {
            UserSettings = new UserSettings { Backends = backends, UserModels = userModels ?? [] },
            AppState = new AppState { ActiveModel = activeModel }
        };
    }

    [Fact]
    public void Without_loading_the_models_are_the_user_models()
    {
        var catalog = new ModelCatalog(Settings(userModels: [new ModelConfig { Id = "a", Endpoint = "http://x/" }, new ModelConfig { Id = "b" }]));

        Assert.Equal(["a", "b"], catalog.Models.Select(m => m.Id));
        Assert.All(catalog.Models, m => Assert.Null(m.Backend));
        Assert.Equal("http://x/", catalog.Find("a")!.Endpoint);
    }

    [Fact]
    public async Task No_backends_keeps_the_user_models_and_warns_nothing()
    {
        var catalog = new ModelCatalog(Settings(userModels: [new ModelConfig { Id = "a" }]));

        var warnings = await catalog.LoadAsync(TestContext.Current.CancellationToken);

        Assert.Empty(warnings);
        Assert.Equal("a", Assert.Single(catalog.Models).Id);
    }

    [Fact]
    public async Task Server_models_come_first_then_user_only_models()
    {
        var settings = Settings(
            backends: [new Backends { Id = "home", Endpoint = "http://home:11434/" }],
            userModels: [new ModelConfig { Id = "cloud", Endpoint = "http://cloud/" }, new ModelConfig { Id = "qwen", ContextSize = 8192 }]);
        var catalog = Catalog(settings, new() { ["home"] = Handler.Json(LlamaSwapModels(("qwen", 65536), ("lfm", 32768))) });

        var warnings = await catalog.LoadAsync(TestContext.Current.CancellationToken);

        Assert.Empty(warnings);
        Assert.Equal(["qwen", "lfm", "cloud"], catalog.Models.Select(m => m.Id));
        var qwen = catalog.Find("qwen")!;
        Assert.Equal("home", qwen.Backend!.Settings.Id);
        Assert.Equal(8192, qwen.UserModel!.ContextSize);
        Assert.Equal("http://home:11434/", qwen.Endpoint);
        Assert.Null(catalog.Find("cloud")!.Backend);
        Assert.Equal("home (LlamaSwap)", qwen.Backend.Label);
    }

    [Fact]
    public async Task Model_completion_lists_providers_first_then_narrows_to_one()
    {
        var settings = Settings(backends:
        [
            new Backends { Id = "Local", Endpoint = "http://local/" },
            new Backends { Id = "Cloud", Endpoint = "http://cloud/" }
        ]);
        var catalog = Catalog(settings, new()
        {
            ["local"] = Handler.Json(LlamaSwapModels(("qwen", 1000), ("lfm", 1000))),
            ["cloud"] = Handler.Json(LlamaSwapModels(("gpt-5", 1000)))
        });
        await catalog.LoadAsync(TestContext.Current.CancellationToken);
        var values = new CommandHandler(settings, new SessionData(), catalog).CommandSpecs().Single(c => c.Name == Commands.ModelSelect).Values!;

        var providers = values("");
        var scoped = values("cloud ");
        var typed = values("q");

        Assert.Equal(["Local", "Cloud", "set", "unset"], providers.Select(i => i.Value));
        Assert.All(providers, i => Assert.True(i.Continues));
        Assert.Equal("gpt-5", Assert.Single(scoped).Value);
        Assert.Equal("Cloud gpt-5", scoped[0].Match);
        Assert.Contains(typed, i => i.Value == "qwen" && !i.Continues);
    }

    [Fact]
    public async Task Same_model_on_two_backends_first_backend_wins()
    {
        var settings = Settings(backends:
        [
            new Backends { Id = "first", Endpoint = "http://first/" },
            new Backends { Id = "second", Endpoint = "http://second/" }
        ]);
        var catalog = Catalog(settings, new()
        {
            ["first"] = Handler.Json(LlamaSwapModels(("qwen", 1000))),
            ["second"] = Handler.Json(LlamaSwapModels(("qwen", 2000), ("other", 3000)))
        });

        var warnings = await catalog.LoadAsync(TestContext.Current.CancellationToken);

        var warning = Assert.Single(warnings);
        Assert.Contains("'qwen'", warning.Message);
        Assert.Contains("'first'", warning.Message);
        Assert.Contains("'second'", warning.Message);
        Assert.Equal(["qwen", "other"], catalog.Models.Select(m => m.Id));
        Assert.Equal("first", catalog.Find("qwen")!.Backend!.Settings.Id);
        Assert.Equal(2, catalog.Backends.Count);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not a url")]
    [InlineData("localhost:8080")]
    [InlineData("ftp://host/")]
    public async Task Invalid_endpoint_is_skipped_with_a_warning(string? endpoint)
    {
        var catalog = new ModelCatalog(Settings(backends: [new Backends { Id = "broken", Endpoint = endpoint }]));

        var warnings = await catalog.LoadAsync(TestContext.Current.CancellationToken);

        Assert.Contains("broken", Assert.Single(warnings).Message);
        Assert.Empty(catalog.Backends);
    }

    [Fact]
    public async Task Unreachable_backend_warns_and_keeps_the_user_models()
    {
        var settings = Settings(backends: [new Backends { Id = "dead", Endpoint = "http://dead/" }], userModels: [new ModelConfig { Id = "cloud", Endpoint = "http://cloud/" }]);
        var catalog = Catalog(settings, new() { ["dead"] = new Handler((_, _) => throw new HttpRequestException("connection refused")) });

        var warnings = await catalog.LoadAsync(TestContext.Current.CancellationToken);

        Assert.Contains("dead", Assert.Single(warnings).Message);
        Assert.Equal("cloud", Assert.Single(catalog.Models).Id);
    }

    [Fact]
    public async Task Unreachable_backend_with_a_type_warns_that_it_lists_no_models()
    {
        var settings = Settings(backends: [new Backends { Id = "dead", Endpoint = "http://dead/", Type = "llama-swap" }]);
        var catalog = Catalog(settings, new() { ["dead"] = new Handler((_, _) => throw new HttpRequestException("connection refused")) });

        var warnings = await catalog.LoadAsync(TestContext.Current.CancellationToken);

        Assert.Contains("lists no models", Assert.Single(warnings).Message);
    }

    [Fact]
    public async Task Cloud_backend_without_models_says_why()
    {
        var settings = Settings(backends: [new Backends { Id = "bench", Endpoint = "https://api.openai.com/", Type = "openai" }]);
        var catalog = Catalog(settings, new()
        {
            ["api.openai.com"] = new Handler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.TooManyRequests)
            {
                Content = new StringContent("""{"error":{"code":"rate_limit_exceeded"}}""", Encoding.UTF8, "application/json")
            }))
        });

        var warnings = await catalog.LoadAsync(TestContext.Current.CancellationToken);

        var message = Assert.Single(warnings).Message;
        Assert.StartsWith("Backend 'bench' lists no models: HTTP 429: ", message);
        Assert.Contains("rate_limit_exceeded", message);
    }

    [Theory]
    [InlineData("https://runtime/openai/v1")]
    [InlineData("https://runtime/openai/")]
    [InlineData("https://RUNTIME/openai")]
    public async Task User_model_with_the_endpoint_of_a_backend_uses_that_backend(string userEndpoint)
    {
        var settings = Settings(
            backends: [new Backends { Id = "runtime", Endpoint = "https://runtime/openai/v1", Type = "generic" }],
            userModels: [new ModelConfig { Id = "ergo", Endpoint = userEndpoint }, new ModelConfig { Id = "other", Endpoint = "https://elsewhere/v1" }]);
        var catalog = Catalog(settings, new() { ["runtime"] = new Handler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound))) });

        await catalog.LoadAsync(TestContext.Current.CancellationToken);

        Assert.Equal("runtime", catalog.Find("ergo")!.Backend?.Settings.Id);
        Assert.Null(catalog.Find("other")!.Backend);
    }

    [Fact]
    public async Task Backend_without_a_model_list_that_serves_a_user_model_does_not_warn()
    {
        var settings = Settings(
            backends: [new Backends { Id = "runtime", Endpoint = "https://runtime/openai/v1", Type = "generic" }, new Backends { Id = "lonely", Endpoint = "https://lonely/v1", Type = "generic" }],
            userModels: [new ModelConfig { Id = "ergo", Endpoint = "https://runtime/openai/" }]);
        var notFound = new Handler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound)));
        var catalog = Catalog(settings, new() { ["runtime"] = notFound, ["lonely"] = notFound });

        var warnings = await catalog.LoadAsync(TestContext.Current.CancellationToken);

        Assert.StartsWith("Backend 'lonely' lists no models: HTTP 404", Assert.Single(warnings).Message);
    }

    [Fact]
    public async Task Backend_that_serves_a_user_model_still_warns_about_a_bad_key()
    {
        var settings = Settings(
            backends: [new Backends { Id = "runtime", Endpoint = "https://runtime/openai/v1", Type = "generic" }],
            userModels: [new ModelConfig { Id = "ergo", Endpoint = "https://runtime/openai/v1" }]);
        var catalog = Catalog(settings, new() { ["runtime"] = new Handler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized))) });

        var warnings = await catalog.LoadAsync(TestContext.Current.CancellationToken);

        Assert.StartsWith("Backend 'runtime' lists no models: HTTP 401", Assert.Single(warnings).Message);
    }

    [Theory]
    [InlineData(null, "generic", null)]
    [InlineData(null, "anthropic", "https://platform.claude.com/cost")]
    [InlineData("https://settings.example/billing", "generic", "https://settings.example/billing")]
    [InlineData("https://settings.example/billing", "anthropic", "https://settings.example/billing")]
    [InlineData("", "anthropic", null)]
    public async Task Cost_page_comes_from_the_settings_or_the_type(string? costPage, string type, string? expected)
    {
        var settings = Settings(backends: [new Backends { Id = "b", Endpoint = "https://b/v1", Type = type, CostPage = costPage }]);
        var catalog = Catalog(settings, new() { ["b"] = Handler.Json("""{"data":[]}""") });

        await catalog.LoadAsync(TestContext.Current.CancellationToken);

        Assert.Equal(expected, Assert.Single(catalog.Backends).CostPage);
    }

    [Fact]
    public async Task Generic_backend_without_models_says_why()
    {
        var settings = Settings(backends: [new Backends { Id = "bedrock", Endpoint = "https://mantle/v1", Type = "generic" }]);
        var catalog = Catalog(settings, new()
        {
            ["mantle"] = new Handler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized)
            {
                Content = new StringContent("""{"error":{"message":"Invalid bearer token"}}""", Encoding.UTF8, "application/json")
            }))
        });

        var warnings = await catalog.LoadAsync(TestContext.Current.CancellationToken);

        var message = Assert.Single(warnings).Message;
        Assert.StartsWith("Backend 'bedrock' lists no models: HTTP 401: ", message);
        Assert.Contains("Invalid bearer token", message);
    }

    [Fact]
    public async Task Generic_backend_with_an_unreadable_model_list_says_why()
    {
        var settings = Settings(backends: [new Backends { Id = "odd", Endpoint = "https://odd/v1", Type = "generic" }]);
        var catalog = Catalog(settings, new()
        {
            ["odd"] = new Handler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"data":[{"id":"m","context_length":"big"}]}""", Encoding.UTF8, "application/json")
            }))
        });

        var warnings = await catalog.LoadAsync(TestContext.Current.CancellationToken);

        Assert.StartsWith("Backend 'odd' lists no models: ", Assert.Single(warnings).Message);
    }

    [Fact]
    public async Task Generic_backend_with_an_empty_model_list_does_not_warn()
    {
        var settings = Settings(backends: [new Backends { Id = "empty", Endpoint = "https://empty/v1", Type = "generic" }]);
        var catalog = Catalog(settings, new()
        {
            ["empty"] = new Handler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"data":[]}""", Encoding.UTF8, "application/json")
            }))
        });

        var warnings = await catalog.LoadAsync(TestContext.Current.CancellationToken);

        Assert.Empty(warnings);
    }

    [Fact]
    public void No_models_warning_without_a_reason_keeps_the_old_text()
    {
        Assert.Equal("Backend 'x' lists no models (server down or empty).", Warning.BackendHasNoModels("x").Message);
        Assert.Equal("Backend 'x' lists no models (server down or empty).", Warning.BackendHasNoModels("x", " ").Message);
    }

    [Fact]
    public async Task Generic_type_without_models_does_not_warn()
    {
        var settings = Settings(backends: [new Backends { Id = "openai", Endpoint = "http://openai/", Type = "generic" }]);
        var catalog = Catalog(settings, new() { ["openai"] = Handler.Json("{}") });

        var warnings = await catalog.LoadAsync(TestContext.Current.CancellationToken);

        Assert.Empty(warnings);
        Assert.Single(catalog.Backends);
    }

    [Fact]
    public async Task Slow_backend_times_out_with_a_warning_and_the_others_still_load()
    {
        var settings = Settings(backends:
        [
            new Backends { Id = "slow", Endpoint = "http://slow/" },
            new Backends { Id = "fast", Endpoint = "http://fast/" }
        ]);
        var catalog = Catalog(settings, new()
        {
            ["slow"] = new Handler(async (_, ct) =>
            {
                await Task.Delay(Timeout.Infinite, ct);
                return new HttpResponseMessage(HttpStatusCode.OK);
            }),
            ["fast"] = Handler.Json(LlamaSwapModels(("qwen", 1000)))
        }, TimeSpan.FromMilliseconds(200));

        var warnings = await catalog.LoadAsync(TestContext.Current.CancellationToken);

        Assert.Contains("did not answer", Assert.Single(warnings).Message);
        Assert.Equal("qwen", Assert.Single(catalog.Models).Id);
    }

    [Fact]
    public async Task Unknown_type_warning_is_passed_on()
    {
        var settings = Settings(backends: [new Backends { Id = "home", Endpoint = "http://home/", Type = "lama-swop" }]);
        var catalog = Catalog(settings, new() { ["home"] = Handler.Json(LlamaSwapModels(("qwen", 1000))) });

        var warnings = await catalog.LoadAsync(TestContext.Current.CancellationToken);

        Assert.Contains("lama-swop", Assert.Single(warnings).Message);
        Assert.Equal("qwen", Assert.Single(catalog.Models).Id);
    }

    [Fact]
    public async Task Detected_context_size_is_asked_from_the_owning_backend()
    {
        var settings = Settings(backends: [new Backends { Id = "home", Endpoint = "http://home/" }], userModels: [new ModelConfig { Id = "cloud" }]);
        var catalog = Catalog(settings, new() { ["home"] = Handler.Json(LlamaSwapModels(("qwen", 65536))) });
        await catalog.LoadAsync(TestContext.Current.CancellationToken);

        Assert.Equal(65536, await catalog.GetDetectedContextSizeAsync(catalog.Find("qwen")!, TestContext.Current.CancellationToken));
        Assert.Null(await catalog.GetDetectedContextSizeAsync(catalog.Find("cloud")!, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Refresh_replaces_the_details_of_the_model()
    {
        string body = """{"object":"list","data":[{"id":"qwen","owned_by":"llama-swap"}]}""";
        var handler = new Handler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") }));
        var settings = Settings(backends: [new Backends { Id = "home", Endpoint = "http://home/" }]);
        var catalog = Catalog(settings, new() { ["home"] = handler });
        await catalog.LoadAsync(TestContext.Current.CancellationToken);
        Assert.Null(catalog.Find("qwen")!.Info!.InputSupport.Vision);

        body = """{"object":"list","data":[{"id":"qwen","owned_by":"llama-swap","capabilities":{"vision":true}}]}""";
        var refreshed = await catalog.RefreshAsync(catalog.Find("qwen")!, TestContext.Current.CancellationToken);

        Assert.True(refreshed.Info!.InputSupport.Vision);
        Assert.Same(refreshed, catalog.Find("qwen"));
    }

    [Fact]
    public async Task Refresh_keeps_the_old_details_when_the_server_does_not_answer()
    {
        bool answer = true;
        string body = """{"object":"list","data":[{"id":"qwen","owned_by":"llama-swap","capabilities":{"vision":true}}]}""";
        var handler = new Handler((_, _) => Task.FromResult(answer
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") }
            : new HttpResponseMessage(HttpStatusCode.InternalServerError)));
        var settings = Settings(backends: [new Backends { Id = "home", Endpoint = "http://home/" }]);
        var catalog = Catalog(settings, new() { ["home"] = handler });
        await catalog.LoadAsync(TestContext.Current.CancellationToken);

        answer = false;
        var refreshed = await catalog.RefreshAsync(catalog.Find("qwen")!, TestContext.Current.CancellationToken);

        Assert.True(refreshed.Info!.InputSupport.Vision);
    }

    [Fact]
    public async Task Refresh_leaves_a_user_only_model_alone()
    {
        var settings = Settings(userModels: [new ModelConfig { Id = "cloud" }]);
        var catalog = Catalog(settings, []);

        var model = catalog.Find("cloud")!;

        Assert.Same(model, await catalog.RefreshAsync(model, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Only_local_servers_count_as_local()
    {
        IInferenceBackend[] local = [new Llamacpp(), new LlamaSwap(), new LmStudio(), new Ninfer(), new Ollama(), new Vllm()];
        IInferenceBackend[] notLocal = [new Anthropic("k"), new Gemini("k"), new OpenAi("k"), new GenericBackend()];

        Assert.All(local, b => Assert.True(b.IsLocal));
        Assert.All(notLocal, b => Assert.False(b.IsLocal));
    }

    [Fact]
    public async Task User_cancel_is_not_swallowed()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var settings = Settings(backends: [new Backends { Id = "home", Endpoint = "http://home/" }]);
        var catalog = Catalog(settings, new() { ["home"] = Handler.Json(LlamaSwapModels(("qwen", 1000))) });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => catalog.LoadAsync(cts.Token));
    }

    [Fact]
    public async Task Missing_key_gives_only_the_key_warning()
    {
        var variable = $"SOLV_TEST_KEY_{Guid.NewGuid():N}";
        var settings = Settings(backends: [new Backends { Id = "claude", Endpoint = "http://claude/", Type = "anthropic", ApiKeyEnv = variable }]);
        var catalog = Catalog(settings, new() { ["claude"] = new Handler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized))) });

        var warnings = await catalog.LoadAsync(TestContext.Current.CancellationToken);

        Assert.Contains(variable, Assert.Single(warnings).Message);
    }

    private static ModelCatalog Named(params string[] ids)
    {
        return new ModelCatalog(Settings(userModels: [.. ids.Select(id => new ModelConfig { Id = id, Endpoint = "http://x/" })]));
    }

    [Fact]
    public void Resolve_finds_the_exact_id()
    {
        Assert.Equal("qwen-35b", Named("qwen-35b", "qwen-35b-big").Resolve("qwen-35b").Model!.Id);
    }

    [Fact]
    public void Resolve_ignores_case()
    {
        Assert.Equal("Qwen-35B", Named("Qwen-35B", "lfm").Resolve("qwen-35b").Model!.Id);
    }

    [Fact]
    public void Resolve_accepts_a_unique_part_of_the_id()
    {
        Assert.Equal("qwen3.6-35b-a3b-living-room", Named("qwen3.6-35b-a3b-living-room", "lfm2.5-8b").Resolve("35b-a3b").Model!.Id);
    }

    [Fact]
    public void Resolve_lists_every_match_when_a_part_fits_more_than_one()
    {
        var (model, error) = Named("qwen-small", "qwen-big", "lfm").Resolve("qwen");

        Assert.Null(model);
        Assert.Equal("error: model 'qwen' matches more than one model: qwen-small, qwen-big. Use the full id.", error);
    }

    [Fact]
    public void Resolve_lists_the_available_ids_when_nothing_matches()
    {
        var (model, error) = Named("a", "b").Resolve("zzz");

        Assert.Null(model);
        Assert.Equal("error: no model 'zzz'. Available: a, b.", error);
    }

    [Fact]
    public void Resolve_caps_a_long_list()
    {
        var ids = Enumerable.Range(0, ModelCatalog.MaxListedModels + 5).Select(i => $"m{i}").ToArray();

        var (_, error) = Named(ids).Resolve("zzz");

        Assert.EndsWith(" and 5 more.", error);
        Assert.DoesNotContain($"m{ModelCatalog.MaxListedModels}", error);
    }

    [Fact]
    public void Resolve_rejects_an_empty_name()
    {
        Assert.Equal("error: model name is empty.", Named("a").Resolve("  ").Error);
    }

    [Fact]
    public async Task Resolve_lists_local_models_first()
    {
        var settings = Settings([new Backends { Id = "home", Endpoint = "http://home/" }], [new ModelConfig { Id = "cloud-model", Endpoint = "http://cloud/" }]);
        var catalog = Catalog(settings, new() { ["home"] = Handler.Json(LlamaSwapModels(("local-model", 8192))) });
        await catalog.LoadAsync(TestContext.Current.CancellationToken);

        var (_, error) = catalog.Resolve("zzz");

        Assert.Equal("error: no model 'zzz'. Available: local-model, cloud-model.", error);
    }

    [Fact]
    public async Task Context_resolution_names_its_source()
    {
        var settings = Settings([new Backends { Id = "home", Endpoint = "http://home/" }], [new ModelConfig { Id = "set", ContextSize = 4096 }, new ModelConfig { Id = "plain", Endpoint = "http://x/" }]);
        var catalog = Catalog(settings, new() { ["home"] = Handler.Json(LlamaSwapModels(("srv", 65536), ("set", 32768))) });
        await catalog.LoadAsync(TestContext.Current.CancellationToken);
        var ct = TestContext.Current.CancellationToken;

        Assert.Equal("65536 (server)", (await catalog.ResolveContextAsync(catalog.Find("srv")!, ct)).Label);
        var configured = await catalog.ResolveContextAsync(catalog.Find("set")!, ct);
        Assert.Equal("4096 (settings)", configured.Label);
        Assert.Equal(32768, configured.Detected);
        Assert.Equal($"{ModelCatalog.DefaultContextSize} (default)", (await catalog.ResolveContextAsync(catalog.Find("plain")!, ct)).Label);
    }

    [Fact]
    public void Default_context_is_262k()
    {
        Assert.Equal(262144, ModelCatalog.DefaultContextSize);
    }

    [Theory]
    [InlineData(null, 0, 0, 0, "262144 (default)")]
    [InlineData(128000, 0, 0, 0, "128000 (backend)")]
    [InlineData(128000, 300000, 0, 0, "128000 (backend)")]
    [InlineData(null, 250000, 0, 0, "262144 (default)")]
    [InlineData(null, 300000, 0, 0, "1000000 (default)")]
    [InlineData(null, 0, 300000, 0, "1000000 (default)")]
    [InlineData(null, 0, 0, 300000, "1000000 (default)")]
    [InlineData(null, 300000, 0, 100000, "262144 (default)")]
    public async Task Unknown_context_comes_from_the_backend_or_compact_at(int? backendContext, int backendCompactAt, int globalCompactAt, int modelCompactAt, string expected)
    {
        var settings = Settings(
            [new Backends { Id = "b", Endpoint = "https://b/v1", Type = "generic", ContextSize = backendContext, CompactAt = backendCompactAt }],
            modelCompactAt > 0 ? [new ModelConfig { Id = "m", CompactAt = modelCompactAt }] : []);
        settings.UserSettings.CompactAt = globalCompactAt;
        var catalog = Catalog(settings, new() { ["b"] = Handler.Json("""{"data":[{"id":"m"}]}""") });
        await catalog.LoadAsync(TestContext.Current.CancellationToken);

        var context = await catalog.ResolveContextAsync(catalog.Find("m")!, TestContext.Current.CancellationToken);

        Assert.Equal(expected, context.Label);
    }

    [Fact]
    public async Task Server_context_wins_over_the_backend_context()
    {
        var settings = Settings([new Backends { Id = "home", Endpoint = "http://home/", ContextSize = 128000 }]);
        var catalog = Catalog(settings, new() { ["home"] = Handler.Json(LlamaSwapModels(("srv", 65536))) });
        await catalog.LoadAsync(TestContext.Current.CancellationToken);

        Assert.Equal("65536 (server)", (await catalog.ResolveContextAsync(catalog.Find("srv")!, TestContext.Current.CancellationToken)).Label);
    }

    private const string BergetModels = """{"object":"list","data":[{"id":"mistralai/Mistral-Small-3.2-24B-Instruct-2506","object":"model","created":1759276800000,"owned_by":"mistralai","name":"Mistral-Small-3.2-24B-Instruct-2506","pricing":{"currency":"EUR","input":0.3,"output":0.3,"unit":"x"},"capabilities":{"classification":false,"embeddings":false,"formatted_output":true,"function_calling":true,"json_mode":true,"streaming":true,"vision":false},"quantization":"BF16","aliases":["mistral"],"license":"Apache 2.0","lifecycle_state":"stable","lifecycle_status":"active","model_path":"m","model_size":24,"model_type":"text","parent":null,"permission":[],"root":"m","status":{"up":true,"latency":18,"tokens_per_second":29.2},"release_date":"2025-10-01"}]}""";

    [Theory]
    [InlineData("https://api.berget.ai/v1")]
    [InlineData("https://api.berget.ai/v1/")]
    [InlineData("https://api.berget.ai/")]
    public async Task Unknown_openai_style_server_lists_its_models_with_or_without_v1(string endpoint)
    {
        var requests = new List<Uri>();
        var handler = new Handler((r, _) =>
        {
            requests.Add(r.RequestUri!);
            return Task.FromResult(r.RequestUri!.AbsolutePath == "/v1/models"
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(BergetModels, Encoding.UTF8, "application/json") }
                : new HttpResponseMessage(HttpStatusCode.NotFound));
        });
        var settings = Settings(backends: [new Backends { Id = "Berget.ai", Endpoint = endpoint }]);
        var catalog = new ModelCatalog(settings, uri => new HttpClient(handler) { BaseAddress = uri }) { CredentialsPath = Path.Combine(Path.GetTempPath(), "none-" + Guid.NewGuid()) };

        var warnings = await catalog.LoadAsync(TestContext.Current.CancellationToken);

        Assert.Empty(warnings);
        var model = Assert.Single(catalog.Models);
        Assert.Equal("mistralai/Mistral-Small-3.2-24B-Instruct-2506", model.Id);
        Assert.Equal(BackendType.Generic, model.Backend!.Inference.Type);
        Assert.True(model.Info?.Features?.ToolCalling);
        Assert.DoesNotContain(requests, uri => uri.AbsolutePath.StartsWith("/v1/v1/"));
    }

    [Theory]
    [InlineData("https://api.berget.ai/v1", "https://api.berget.ai/")]
    [InlineData("https://api.berget.ai/v1/", "https://api.berget.ai/")]
    [InlineData("https://host/proxy/V1/", "https://host/proxy/")]
    [InlineData("http://localhost:11434/", "http://localhost:11434/")]
    [InlineData("https://generativelanguage.googleapis.com/v1beta/openai/", "https://generativelanguage.googleapis.com/v1beta/openai/")]
    [InlineData("https://generativelanguage.googleapis.com/v1beta/openai", "https://generativelanguage.googleapis.com/v1beta/openai/")]
    [InlineData("https://host/proxy/llm", "https://host/proxy/llm/")]
    [InlineData("https://host/v10/", "https://host/v10/")]
    public void Api_root_drops_a_trailing_v1(string endpoint, string expected)
    {
        Assert.Equal(expected, ModelCatalog.ApiRoot(new Uri(endpoint)).ToString());
    }

    [Fact]
    public async Task Local_backend_without_models_says_why()
    {
        var settings = Settings(backends: [new Backends { Id = "vllm", Endpoint = "http://vllm/", Type = "vllm" }]);
        var catalog = Catalog(settings, new()
        {
            ["vllm"] = new Handler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized)
            {
                Content = new StringContent("""{"error":"bad key"}""", Encoding.UTF8, "application/json")
            }))
        });

        var warnings = await catalog.LoadAsync(TestContext.Current.CancellationToken);

        var message = Assert.Single(warnings).Message;
        Assert.StartsWith("Backend 'vllm' lists no models: HTTP 401: ", message);
        Assert.Contains("bad key", message);
    }

    [Fact]
    public async Task Connection_reset_io_exception_during_model_list_does_not_crash_load()
    {
        var settings = Settings(backends: [new Backends { Id = "flaky", Endpoint = "http://flaky/", Type = "generic" }]);
        var catalog = Catalog(settings, new()
        {
            ["flaky"] = new Handler((_, _) => throw new IOException("connection reset by peer"))
        });

        var warnings = await catalog.LoadAsync(TestContext.Current.CancellationToken);

        Assert.Contains("connection reset by peer", Assert.Single(warnings).Message);
    }

    [Fact]
    public void Created_client_uses_the_api_root()
    {
        using var client = ModelCatalog.CreateClient(new Uri("https://api.openai.com/v1/"), 30);

        Assert.Equal("https://api.openai.com/", client.BaseAddress!.ToString());
    }
}
