using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

using SolventiusHarness.Core;
using SolventiusHarness.Tools;

namespace SolventiusHarness.Backend;

public enum BackendType
{
    None,
    Generic,
    Anthropic,
    Gemini,
    OpenAi,
    Llamacpp,
    LlamaSwap,
    LmStudio,
    Ninfer,
    Ollama,
    Vllm
}

public record ServerModelDataSet
{
    public List<ServerModelData>? Data { get; set; }
}

public record ServerModelData
{
    public string? Id { get; set; }
    public string? OwnedBy { get; set; }
    public string? ModelType { get; set; }
    public int? ContextLength { get; set; }
    public int? MaxModelLen { get; set; }
    public ServerModelMeta? Meta { get; set; }
    public ServerModelCapabilities? Capabilities { get; set; }
    public ServerModelArchitecture? Architecture { get; set; }
}

public record ServerModelMeta
{
    public int? NCtx { get; set; }
}

public record ServerModelCapabilities
{
    public bool? FunctionCalling { get; set; }
    public bool? Vision { get; set; }
}

public record ServerModelArchitecture
{
    public List<string>? InputModalities { get; set; }
    public List<string>? OutputModalities { get; set; }
}

public class BackendProvider
{
    public const string ValidTypes = "generic (or openai-compatible), llama.cpp, llama-swap, lmstudio, ninfer, ollama, vllm, gemini, anthropic, openai (api.openai.com only)";

    private readonly HttpClient _httpClient;
    private readonly Backends _backend;

    public BackendProvider(HttpClient httpClient, HarnessSettings settings, Backends backend)
    {
        _httpClient = httpClient;
        _backend = backend;
    }

    public static readonly TimeSpan KeyCommandTimeout = TimeSpan.FromSeconds(15);

    public string CredentialsPath { get; init; } = Credentials.DefaultPath;
    public BackendData? BackendData { get; private set; }
    public List<Warning> Warnings { get; } = [];
    public bool ApiKeyMissing { get; private set; }

    private static readonly Lock _keyCommandLock = new();
    private static readonly Dictionary<string, string> _keyCommandKeys = [];
    private bool _keyLoaded;
    private string? _apiKey;

    public async Task LoadApiKeyAsync(CancellationToken ct)
    {
        if (_keyLoaded)
        {
            return;
        }
        _apiKey = await ReadApiKeyAsync(ct);
        _keyLoaded = true;
        Secrets.Add(_apiKey);
        if (string.IsNullOrEmpty(_apiKey) && (!string.IsNullOrWhiteSpace(_backend.ApiKeyEnv) || !string.IsNullOrWhiteSpace(_backend.KeyCommand)))
        {
            ApiKeyMissing = true;
            Warnings.Add(Warning.ApiKeyMissing(_backend.Id, _backend.ApiKeyEnv));
        }
    }

    public async Task<IInferenceBackend> GetBackendAsync(CancellationToken ct)
    {
        await LoadApiKeyAsync(ct);
        string? apiKey = _apiKey;

        IInferenceBackend? backend = null;
        if (!string.IsNullOrWhiteSpace(_backend.Type))
        {
            if (TryParseType(_backend.Type, out BackendType type))
            {
                backend = Create(type, apiKey);
            }
            else
            {
                Warnings.Add(Warning.UnknownBackendType(_backend.Id, _backend.Type, ValidTypes));
            }
        }

        backend ??= DetectByHost(apiKey);
        if (backend is not (Gemini or Anthropic or OpenAi) && !string.IsNullOrEmpty(apiKey))
        {
            try
            {
                _httpClient.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", apiKey);
            }
            catch (FormatException)
            {
                Warnings.Add(Warning.ApiKeyInvalid(_backend.Id));
            }
        }
        backend ??= await DetectAsync(ct);
        BackendData = await GetBackendDataAsync(backend, ct);
        return backend;
    }

    private async Task<string?> ReadApiKeyAsync(CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(_backend.ApiKeyEnv) && ReadEnvironment(_backend.ApiKeyEnv) is { Length: > 0 } fromEnvironment)
        {
            return fromEnvironment;
        }

        if (!string.IsNullOrWhiteSpace(_backend.KeyCommand))
        {
            lock (_keyCommandLock)
            {
                if (_keyCommandKeys.TryGetValue(_backend.KeyCommand, out var cached))
                {
                    return cached;
                }
            }
            var (key, problem) = await RunKeyCommandAsync(_backend.KeyCommand, ct);
            if (!string.IsNullOrEmpty(key))
            {
                lock (_keyCommandLock)
                {
                    _keyCommandKeys[_backend.KeyCommand] = key;
                }
                return key;
            }
            Warnings.Add(Warning.KeyCommandFailed(_backend.Id, problem ?? "it printed nothing"));
        }

        return Credentials.Read(CredentialsPath, _backend.Id);
    }

    public static async Task<(string? Key, string? Problem)> RunKeyCommandAsync(string command, CancellationToken ct)
    {
        var psi = Shell.Start(command, AppContext.BaseDirectory);
        using var process = new System.Diagnostics.Process { StartInfo = psi };
        try
        {
            if (!process.Start())
            {
                return (null, "the command could not be started");
            }
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return (null, e.Message);
        }

        process.StandardInput.Close();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(KeyCommandTimeout);
        var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
        var errors = process.StandardError.ReadToEndAsync(timeout.Token);
        string stdout;
        string stderr;
        try
        {
            await process.WaitForExitAsync(timeout.Token);
            stdout = await output;
            stderr = await errors;
        }
        catch (OperationCanceledException)
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
            {
            }
            ct.ThrowIfCancellationRequested();
            return (null, $"it did not finish within {(int)KeyCommandTimeout.TotalSeconds} s");
        }

        var key = stdout.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        if (process.ExitCode != 0)
        {
            var reason = stderr.Trim();
            return (null, $"exit code {process.ExitCode}{(reason.Length > 0 ? ": " + Secrets.Hide(reason) : "")}");
        }
        return (key, null);
    }

    public static string? ReadEnvironment(string name)
    {
        var value = Environment.GetEnvironmentVariable(name);
        if (string.IsNullOrEmpty(value) && OperatingSystem.IsWindows())
        {
            value = Environment.GetEnvironmentVariable(name, EnvironmentVariableTarget.User);
            if (string.IsNullOrEmpty(value))
            {
                value = Environment.GetEnvironmentVariable(name, EnvironmentVariableTarget.Machine);
            }
        }
        return value;
    }

    public static bool TryParseType(string? text, out BackendType type)
    {
        type = (text?.Trim().ToLowerInvariant().Replace("-", "").Replace(".", "")) switch
        {
            "generic" or "openaicompatible" => BackendType.Generic,
            "llamacpp" => BackendType.Llamacpp,
            "llamaswap" => BackendType.LlamaSwap,
            "lmstudio" => BackendType.LmStudio,
            "ninfer" => BackendType.Ninfer,
            "ollama" => BackendType.Ollama,
            "vllm" => BackendType.Vllm,
            "gemini" => BackendType.Gemini,
            "anthropic" => BackendType.Anthropic,
            "openai" => BackendType.OpenAi,
            _ => BackendType.None,
        };
        return type != BackendType.None;
    }

    public static string? DefaultCostPage(BackendType type)
    {
        return type switch
        {
            BackendType.Anthropic => "https://platform.claude.com/cost",
            BackendType.Gemini => "https://aistudio.google.com/billing",
            BackendType.OpenAi => "https://platform.openai.com/usage",
            _ => null,
        };
    }

    public static BackendType KnownType(Backends entry)
    {
        if (TryParseType(entry.Type, out var type))
        {
            return type;
        }
        var host = Uri.TryCreate(entry.Endpoint, UriKind.Absolute, out var uri) ? uri.Host : null;
        return string.Equals(host, Gemini.Host, StringComparison.OrdinalIgnoreCase) ? BackendType.Gemini
            : string.Equals(host, Anthropic.Host, StringComparison.OrdinalIgnoreCase) ? BackendType.Anthropic
            : string.Equals(host, OpenAi.Host, StringComparison.OrdinalIgnoreCase) ? BackendType.OpenAi
            : BackendType.None;
    }

    private static IInferenceBackend Create(BackendType type, string? apiKey)
    {
        return type switch
        {
            BackendType.Gemini => new Gemini(apiKey),
            BackendType.Anthropic => new Anthropic(apiKey),
            BackendType.OpenAi => new OpenAi(apiKey),
            BackendType.Llamacpp => new Llamacpp(),
            BackendType.LlamaSwap => new LlamaSwap(),
            BackendType.LmStudio => new LmStudio(),
            BackendType.Ninfer => new Ninfer(),
            BackendType.Ollama => new Ollama(),
            BackendType.Vllm => new Vllm(),
            _ => new GenericBackend(),
        };
    }

    private async Task<BackendData> GetBackendDataAsync(IInferenceBackend backend, CancellationToken ct)
    {
        var backendData = new BackendData();
        var modelList = await backend.GetAppModelInfoListAsync(_httpClient, ct);
        if (modelList.Count > 0)
        {
            backendData.AppModels = modelList;
        }

        return backendData;
    }

    private IInferenceBackend? DetectByHost(string? apiKey)
    {
        var host = _httpClient.BaseAddress?.Host;
        if (string.Equals(host, Gemini.Host, StringComparison.OrdinalIgnoreCase))
        {
            return new Gemini(apiKey);
        }
        if (string.Equals(host, Anthropic.Host, StringComparison.OrdinalIgnoreCase))
        {
            return new Anthropic(apiKey);
        }
        if (string.Equals(host, OpenAi.Host, StringComparison.OrdinalIgnoreCase))
        {
            return new OpenAi(apiKey);
        }
        return null;
    }

    private async Task<IInferenceBackend> DetectAsync(CancellationToken ct)
    {
        var dataSet = await BackendHttp.GetServerModelsAsync(_httpClient, ct);
        var ownedBy = dataSet?.Data?.FirstOrDefault()?.OwnedBy;
        if (string.Equals(ownedBy, "llama-swap", StringComparison.OrdinalIgnoreCase))
        {
            return new LlamaSwap();
        }
        if (string.Equals(ownedBy, "llamacpp", StringComparison.OrdinalIgnoreCase))
        {
            return new Llamacpp();
        }
        if (string.Equals(ownedBy, "ninfer", StringComparison.OrdinalIgnoreCase))
        {
            return new Ninfer();
        }
        if (string.Equals(ownedBy, "vllm", StringComparison.OrdinalIgnoreCase))
        {
            return new Vllm();
        }

        var lmStudio = await LmStudio.GetModelsAsync(_httpClient, ct);
        if (lmStudio?.Models?.Exists(m => !string.IsNullOrEmpty(m.Key)) == true)
        {
            return new LmStudio();
        }

        var ollama = await BackendHttp.GetJsonAsync(_httpClient, "api/version", Json.Api.OllamaVersion, ct);
        if (!string.IsNullOrEmpty(ollama?.Version))
        {
            return new Ollama();
        }

        return new GenericBackend();
    }
}