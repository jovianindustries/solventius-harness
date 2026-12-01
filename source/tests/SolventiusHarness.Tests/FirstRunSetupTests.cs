using System.Net;
using System.Net.Sockets;

using SolventiusHarness.Core;

namespace SolventiusHarness.Tests;

public class FirstRunSetupTests : IDisposable
{
    private const string ClaudeModels = """{"data":[{"id":"claude-opus-5-5","display_name":"Claude Opus 5.5","max_input_tokens":1000000,"max_tokens":128000}],"has_more":false}""";

    private readonly FakeModelServer _server = new();
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"solv-setup-{Guid.NewGuid():N}");
    private readonly FakeUi _ui = new();
    private readonly HarnessSettings _settings = new() { UserSettings = new UserSettings { Backends = [] } };

    private string CredentialsPath => Path.Combine(_folder, Credentials.FileName);
    private int ServerPort => new Uri(_server.Endpoint).Port;
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _server.Dispose();
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, true);
        }
    }

    private static int ClosedPort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private FirstRunSetup Setup(int[]? ports = null, Func<Uri, HttpClient>? createClient = null)
    {
        return new FirstRunSetup(_settings, _ui)
        {
            CredentialsPath = CredentialsPath,
            LocalHost = "localhost",
            Ports = ports ?? [ClosedPort()],
            ProbeTimeout = TimeSpan.FromSeconds(3),
            TestTimeout = TimeSpan.FromSeconds(5),
            CreateClient = createClient
        };
    }

    private void ServeModels(params string[] ids)
    {
        var models = string.Join(",", ids.Select(id => $"{{\"id\":\"{id}\",\"owned_by\":\"vllm\",\"max_model_len\":1000}}"));
        _server.ModelsJson = $"{{\"object\":\"list\",\"data\":[{models}]}}";
    }

    private void Answer(params string?[] answers)
    {
        foreach (var answer in answers)
        {
            _ui.Answers.Enqueue(answer);
        }
    }

    [Fact]
    public async Task Local_server_found_on_a_standard_port_is_added_with_its_only_model()
    {
        ServeModels("srv");
        Answer("1", "1", "n");

        bool changed = await Setup(ports: [ServerPort]).RunAsync(null, Ct);

        Assert.True(changed);
        var backend = Assert.Single(_settings.UserSettings.Backends!);
        Assert.Equal($"http://localhost:{ServerPort}/", backend.Endpoint);
        Assert.Equal("local", backend.Id);
        Assert.Equal("srv", _settings.AppState.ActiveModel);
    }

    [Fact]
    public async Task No_local_server_found_asks_for_an_address_and_tests_it()
    {
        ServeModels("srv");
        Answer($"localhost:{ServerPort}");

        bool changed = await Setup().RunAsync("local", Ct);

        Assert.True(changed);
        Assert.Contains("No model server answered", _ui.Asks[0]);
        Assert.Equal($"http://localhost:{ServerPort}/", Assert.Single(_settings.UserSettings.Backends!).Endpoint);
        Assert.DoesNotContain(_ui.Asks, a => a.Contains("Add another"));
    }

    [Fact]
    public async Task Address_that_does_not_answer_is_asked_again_with_the_reason_and_can_be_skipped()
    {
        Answer($"127.0.0.1:{ClosedPort()}", "");

        bool changed = await Setup().RunAsync("local", Ct);

        Assert.False(changed);
        Assert.Contains("did not work", _ui.Asks[1]);
        Assert.Empty(_settings.UserSettings.Backends!);
    }

    [Fact]
    public async Task Text_that_is_not_an_address_is_asked_again()
    {
        Answer("http://", "");

        bool changed = await Setup().RunAsync("local", Ct);

        Assert.False(changed);
        Assert.Contains("is not an address", _ui.Asks[1]);
    }

    [Fact]
    public async Task Empty_menu_answer_skips_and_changes_nothing()
    {
        Answer("");

        Assert.False(await Setup().RunAsync(null, Ct));
        Assert.Empty(_settings.UserSettings.Backends!);
    }

    [Fact]
    public async Task Menu_answer_that_is_not_in_the_list_is_asked_again()
    {
        Answer("7", "");

        await Setup().RunAsync(null, Ct);

        Assert.Contains("not in the list", _ui.Asks[1]);
    }

    [Fact]
    public async Task Model_is_picked_by_number_or_by_part_of_its_name()
    {
        ServeModels("alpha", "beta", "gamma");
        Answer($"localhost:{ServerPort}", "2");
        await Setup().RunAsync("local", Ct);
        Assert.Equal("beta", _settings.AppState.ActiveModel);

        Answer($"localhost:{ServerPort}", "gam");
        await Setup().RunAsync("local", Ct);
        Assert.Equal("gamma", _settings.AppState.ActiveModel);
    }

    [Fact]
    public async Task Rerun_replaces_the_backend_with_the_same_endpoint_and_keeps_the_others()
    {
        ServeModels("srv");
        _settings.UserSettings.Backends = [new Backends { Id = "home", Endpoint = "http://home:1/" }, new Backends { Id = "mine", Endpoint = $"http://localhost:{ServerPort}/", CompactAt = 7 }];
        _settings.UserSettings.SystemPrompt = "keep me";
        Answer($"localhost:{ServerPort}");

        await Setup().RunAsync("local", Ct);

        Assert.Equal(["home", "mine"], _settings.UserSettings.Backends!.Select(b => b.Id));
        Assert.Equal(7, _settings.UserSettings.Backends![1].CompactAt);
        Assert.Equal("keep me", _settings.UserSettings.SystemPrompt);
    }

    [Fact]
    public async Task Cloud_key_is_asked_masked_tested_and_saved_in_the_credentials_file()
    {
        string variable = $"SOLV_TEST_KEY_{Guid.NewGuid():N}";
        _settings.UserSettings.Backends = [new Backends { Id = "claude", Endpoint = "https://api.anthropic.com/", ApiKeyEnv = variable }];
        var handler = new KeyHandler("good-key-123", ClaudeModels);
        Answer("good-key-123");

        bool changed = await Setup(createClient: uri => new HttpClient(handler) { BaseAddress = uri }).RunAsync("claude", Ct);

        Assert.True(changed);
        Assert.Single(_ui.SecretAsks);
        Assert.Equal("good-key-123", Credentials.Read(CredentialsPath, "claude"));
        Assert.Equal(variable, Assert.Single(_settings.UserSettings.Backends!).ApiKeyEnv);
        Assert.Equal("claude-opus-5-5", _settings.AppState.ActiveModel);
        Assert.Equal("[hidden]", Secrets.Hide("good-key-123"));
    }

    [Fact]
    public async Task Rejected_key_is_asked_again_and_skipping_keeps_the_previous_key()
    {
        string variable = $"SOLV_TEST_KEY_{Guid.NewGuid():N}";
        _settings.UserSettings.Backends = [new Backends { Id = "claude", Endpoint = "https://api.anthropic.com/", ApiKeyEnv = variable }];
        Credentials.Save(CredentialsPath, "claude", "previous-key");
        var handler = new KeyHandler("never-matches", ClaudeModels);
        Answer("wrong-key-123", "");

        bool changed = await Setup(createClient: uri => new HttpClient(handler) { BaseAddress = uri }).RunAsync("claude", Ct);

        Assert.False(changed);
        Assert.Equal(2, _ui.SecretAsks.Count);
        Assert.Equal("previous-key", Credentials.Read(CredentialsPath, "claude"));
    }

    [Fact]
    public async Task Cancelled_setup_restores_the_backends_and_the_model()
    {
        ServeModels("alpha", "beta");
        _settings.UserSettings.Backends = [new Backends { Id = "home", Endpoint = "http://home:1/" }];
        _settings.AppState.ActiveModel = "old";
        _ui.CancelOnAsk = "Pick the model";
        Answer($"localhost:{ServerPort}");

        await Assert.ThrowsAsync<OperationCanceledException>(() => Setup().RunAsync("local", Ct));

        Assert.Equal(["home"], _settings.UserSettings.Backends!.Select(b => b.Id));
        Assert.Equal("old", _settings.AppState.ActiveModel);
    }

    [Fact]
    public async Task Skipping_the_cloud_key_at_once_does_not_write_the_credentials_file()
    {
        string variable = $"SOLV_TEST_KEY_{Guid.NewGuid():N}";
        _settings.UserSettings.Backends = [new Backends { Id = "claude", Endpoint = "https://api.anthropic.com/", ApiKeyEnv = variable }];
        Answer("");

        bool changed = await Setup().RunAsync("claude", Ct);

        Assert.False(changed);
        Assert.False(File.Exists(CredentialsPath));
    }

    [Fact]
    public async Task Cloud_backend_with_an_empty_id_gets_the_provider_id()
    {
        string variable = $"SOLV_TEST_KEY_{Guid.NewGuid():N}";
        _settings.UserSettings.Backends = [new Backends { Id = " ", Endpoint = "https://api.anthropic.com/", ApiKeyEnv = variable }];
        var handler = new KeyHandler("good-key-123", ClaudeModels);
        Answer("good-key-123");

        await Setup(createClient: uri => new HttpClient(handler) { BaseAddress = uri }).RunAsync("claude", Ct);

        Assert.Equal("claude", Assert.Single(_settings.UserSettings.Backends!).Id);
        Assert.Equal("good-key-123", Credentials.Read(CredentialsPath, "claude"));
    }

    [Fact]
    public async Task Key_already_in_the_environment_is_used_without_asking()
    {
        string variable = $"SOLV_TEST_KEY_{Guid.NewGuid():N}";
        Environment.SetEnvironmentVariable(variable, "env-key-123");
        try
        {
            _settings.UserSettings.Backends = [new Backends { Id = "claude", Endpoint = "https://api.anthropic.com/", ApiKeyEnv = variable }];
            var handler = new KeyHandler("env-key-123", ClaudeModels);

            bool changed = await Setup(createClient: uri => new HttpClient(handler) { BaseAddress = uri }).RunAsync("claude", Ct);

            Assert.True(changed);
            Assert.Empty(_ui.SecretAsks);
            Assert.Null(Credentials.Read(CredentialsPath, "claude"));
        }
        finally
        {
            Environment.SetEnvironmentVariable(variable, null);
        }
    }

    [Fact]
    public async Task Working_key_command_is_used_without_asking_for_a_key()
    {
        string key = $"cmd-key-{Guid.NewGuid():N}";
        _settings.UserSettings.Backends = [new Backends { Id = "claude", Endpoint = "https://api.anthropic.com/", ApiKeyEnv = $"SOLV_TEST_KEY_{Guid.NewGuid():N}", KeyCommand = $"echo {key}" }];
        var handler = new KeyHandler(key, ClaudeModels);

        bool changed = await Setup(createClient: uri => new HttpClient(handler) { BaseAddress = uri }).RunAsync("claude", Ct);

        Assert.True(changed);
        Assert.Empty(_ui.SecretAsks);
        Assert.Equal($"echo {key}", Assert.Single(_settings.UserSettings.Backends!).KeyCommand);
    }

    private FirstRunSetup SearchSetup(HttpStatusCode status = HttpStatusCode.OK, string body = """{"results":[{"title":"t","url":"https://example.org","content":"c"}]}""")
    {
        var client = new HttpClient(new FixedHandler(status, body));
        return new FirstRunSetup(_settings, _ui) { CredentialsPath = CredentialsPath, SearchClient = client, TestTimeout = TimeSpan.FromSeconds(5) };
    }

    [Fact]
    public async Task Preferences_are_asked_and_saved()
    {
        Answer("y", "n", "yes");

        bool changed = await Setup().RunAsync("preferences", Ct);

        Assert.True(changed);
        Assert.True(_settings.UserSettings.EnableLogging);
        Assert.False(_settings.UserSettings.ShowToolResponse);
        Assert.True(_settings.UserSettings.ShowReasoning);
        Assert.Contains("plain text", _ui.Asks[0]);
        Assert.Contains(_ui.Infos, i => i.Contains("next start"));
    }

    [Fact]
    public async Task Empty_answers_keep_the_current_preferences()
    {
        _settings.UserSettings.ShowToolResponse = true;
        Answer("", "", "");

        bool changed = await Setup().RunAsync("preferences", Ct);

        Assert.False(changed);
        Assert.True(_settings.UserSettings.ShowToolResponse);
        Assert.EndsWith("[Y/n]", _ui.Asks[1]);
        Assert.EndsWith("[y/N]", _ui.Asks[0]);
    }

    [Fact]
    public async Task Answer_that_is_not_yes_or_no_is_asked_again()
    {
        Answer("maybe", "y", "", "");

        await Setup().RunAsync("preferences", Ct);

        Assert.StartsWith("Type y or n.", _ui.Asks[1]);
        Assert.True(_settings.UserSettings.EnableLogging);
    }

    [Fact]
    public async Task Search_server_is_picked_tested_and_made_the_default()
    {
        Answer("y", "2", "localhost:8888", "");

        bool changed = await SearchSetup().RunAsync("search", Ct);

        Assert.True(changed);
        var provider = Assert.Single(_settings.UserSettings.SearchProviders!, p => p.Id == "searxng");
        Assert.Equal("http://localhost:8888", provider.Endpoint);
        Assert.Equal("searxng", _settings.UserSettings.ActiveSearchProvider);
        Assert.Contains(_ui.Asks, a => a.Contains("default search provider"));
    }

    [Fact]
    public async Task Only_search_server_becomes_the_default_without_asking()
    {
        _settings.UserSettings.SearchProviders = [];
        Answer("y", "searxng", "localhost:8888");

        await SearchSetup().RunAsync("search", Ct);

        Assert.Equal("searxng", _settings.UserSettings.ActiveSearchProvider);
        Assert.DoesNotContain(_ui.Asks, a => a.Contains("default search provider"));
    }

    [Fact]
    public async Task Search_server_that_fails_the_test_is_asked_again_and_can_be_skipped()
    {
        _settings.UserSettings.SearchProviders = [];
        Answer("y", "2", "localhost:8888", "");

        bool changed = await SearchSetup(HttpStatusCode.InternalServerError, "<html>down</html>").RunAsync("search", Ct);

        Assert.False(changed);
        Assert.Contains("did not work", _ui.Asks[3]);
        Assert.Empty(_settings.UserSettings.SearchProviders!);
    }

    [Fact]
    public async Task No_search_server_changes_nothing()
    {
        Answer("");

        Assert.False(await SearchSetup().RunAsync("search", Ct));
    }

    [Fact]
    public async Task First_start_asks_preferences_and_search_after_the_model()
    {
        ServeModels("srv");
        Answer("1", "1", "n", "", "", "", "");

        bool changed = await Setup(ports: [ServerPort]).RunAsync(null, Ct, firstStart: true);

        Assert.True(changed);
        Assert.Contains("Which model server", _ui.Asks[0]);
        Assert.DoesNotContain("preferences", _ui.Asks[0]);
        Assert.Contains(_ui.Asks, a => a.Contains("Save a log"));
        Assert.Contains("web search server", _ui.Asks[^1]);
        Assert.DoesNotContain(_ui.Infos, i => i.Contains("next start"));
    }

    [Fact]
    public async Task Skipped_first_start_asks_nothing_more()
    {
        Answer("");

        Assert.False(await Setup().RunAsync(null, Ct, firstStart: true));
        Assert.Single(_ui.Asks);
    }

    [Fact]
    public async Task Menu_after_the_first_start_offers_preferences_and_search()
    {
        Answer("");

        await Setup().RunAsync(null, Ct);

        Assert.Contains("What do you want to set up?", _ui.Asks[0]);
        Assert.Contains("preferences", _ui.Asks[0]);
        Assert.Contains("search", _ui.Asks[0]);
    }

    private sealed class FixedHandler(HttpStatusCode status, string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body) });
        }
    }

    [Theory]
    [InlineData("localhost:8080", "http://localhost:8080/")]
    [InlineData("192.168.1.20", "http://192.168.1.20/")]
    [InlineData("https://host/v1", "https://host/v1/")]
    [InlineData(" http://host:1/ ", "http://host:1/")]
    [InlineData("", null)]
    [InlineData("ftp://host", null)]
    [InlineData("http://", null)]
    public void Address_is_normalized(string typed, string? expected)
    {
        Assert.Equal(expected, FirstRunSetup.NormalizeAddress(typed));
    }

    private sealed class KeyHandler(string goodKey, string models) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            bool ok = request.Headers.TryGetValues("x-api-key", out var keys) && keys.Contains(goodKey);
            return Task.FromResult(new HttpResponseMessage(ok ? HttpStatusCode.OK : HttpStatusCode.Unauthorized)
            {
                Content = new StringContent(ok ? models : """{"type":"error","error":{"type":"authentication_error","message":"invalid x-api-key"}}""")
            });
        }
    }
}
