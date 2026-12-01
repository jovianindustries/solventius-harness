using System.Net;

using SolventiusHarness.Backend;
using SolventiusHarness.Core;

namespace SolventiusHarness.Tests;

public class BackendKeyTests : IDisposable
{
    private const string AnthropicEndpoint = "https://api.anthropic.com/";

    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"solv-keys-{Guid.NewGuid():N}");
    private readonly string _variable = $"SOLV_TEST_KEY_{Guid.NewGuid():N}";
    private readonly KeyCapture _handler = new();

    private string CredentialsPath => Path.Combine(_folder, Credentials.FileName);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        Environment.SetEnvironmentVariable(_variable, null);
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, true);
        }
    }

    private BackendProvider Provider(string? keyCommand = null)
    {
        var client = new HttpClient(_handler) { BaseAddress = new Uri(AnthropicEndpoint) };
        return new BackendProvider(client, new HarnessSettings(), new Backends { Id = "claude", ApiKeyEnv = _variable, KeyCommand = keyCommand })
        {
            CredentialsPath = CredentialsPath
        };
    }

    [Fact]
    public async Task Key_from_the_credentials_file_is_used_when_the_variable_is_not_set()
    {
        Credentials.Save(CredentialsPath, "claude", "file-key-123");
        var provider = Provider();

        await provider.GetBackendAsync(Ct);

        Assert.Equal("file-key-123", _handler.Keys.First());
        Assert.False(provider.ApiKeyMissing);
    }

    [Fact]
    public async Task Environment_variable_wins_over_the_credentials_file()
    {
        Environment.SetEnvironmentVariable(_variable, "env-key-123");
        Credentials.Save(CredentialsPath, "claude", "file-key-123");

        await Provider().GetBackendAsync(Ct);

        Assert.Equal("env-key-123", _handler.Keys.First());
    }

    [Fact]
    public async Task Key_command_output_is_used_before_the_file()
    {
        Credentials.Save(CredentialsPath, "claude", "file-key-123");

        await Provider(keyCommand: "echo cmd-key-123").GetBackendAsync(Ct);

        Assert.Equal("cmd-key-123", _handler.Keys.First());
    }

    [Fact]
    public async Task Failing_key_command_warns_and_falls_back_to_the_file()
    {
        Credentials.Save(CredentialsPath, "claude", "file-key-123");
        var provider = Provider(keyCommand: "exit 3");

        await provider.GetBackendAsync(Ct);

        Assert.Contains(provider.Warnings, w => w.Message.Contains("key_command failed") && w.Message.Contains("exit code 3"));
        Assert.Equal("file-key-123", _handler.Keys.First());
    }

    [Fact]
    public async Task Key_command_runs_once_per_session()
    {
        string counter = Path.Combine(_folder, "count.txt");
        Directory.CreateDirectory(_folder);
        string command = OperatingSystem.IsWindows()
            ? $"Add-Content -Path '{counter}' -Value x; Write-Output cached-key-123"
            : $"echo x >> '{counter}'; echo cached-key-123";

        await Provider(keyCommand: command).GetBackendAsync(Ct);
        await Provider(keyCommand: command).GetBackendAsync(Ct);

        Assert.Equal(["cached-key-123", "cached-key-123"], _handler.Keys.Take(2));
        Assert.Single(File.ReadAllLines(counter));
    }

    [Fact]
    public async Task Slow_key_command_does_not_count_against_the_detection_timeout()
    {
        string command = OperatingSystem.IsWindows()
            ? $"Start-Sleep -Seconds 2; Write-Output slow-key-{Guid.NewGuid():N}"
            : $"sleep 2; echo slow-key-{Guid.NewGuid():N}";
        var settings = new HarnessSettings { UserSettings = new UserSettings { Backends = [new Backends { Id = "claude", Endpoint = AnthropicEndpoint, ApiKeyEnv = _variable, KeyCommand = command }] } };
        var catalog = new ModelCatalog(settings, uri => new HttpClient(_handler) { BaseAddress = uri }) { DetectionTimeout = TimeSpan.FromSeconds(1), CredentialsPath = CredentialsPath };

        var warnings = await catalog.LoadAsync(Ct);

        Assert.DoesNotContain(warnings, w => w.Message.Contains("did not answer"));
        Assert.StartsWith("slow-key-", _handler.Keys.First());
    }

    [Fact]
    public async Task No_key_anywhere_warns_and_points_to_the_setup()
    {
        var provider = Provider();

        await provider.GetBackendAsync(Ct);

        Assert.True(provider.ApiKeyMissing);
        Assert.Contains(provider.Warnings, w => w.Message.Contains(_variable) && w.Message.Contains("/setup"));
    }

    [Fact]
    public async Task Loaded_key_is_registered_as_a_secret()
    {
        Credentials.Save(CredentialsPath, "claude", "file-key-registered-123");

        await Provider().GetBackendAsync(Ct);

        Assert.Equal("[hidden]", Secrets.Hide("file-key-registered-123"));
    }

    private sealed class KeyCapture : HttpMessageHandler
    {
        public List<string> Keys { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.Headers.TryGetValues("x-api-key", out var keys))
            {
                Keys.AddRange(keys);
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"data":[],"has_more":false}""") });
        }
    }
}
