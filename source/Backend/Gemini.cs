using System.Net.Http.Headers;
using System.Text.Json.Serialization;

using SolventiusHarness.Core;

namespace SolventiusHarness.Backend;

public record GeminiModelList
{
    [JsonPropertyName("models")]
    public List<GeminiModel>? Models { get; set; }
}

public record GeminiModel
{
    [JsonPropertyName("name")]
    public string? Name { get; set; }
    [JsonPropertyName("inputTokenLimit")]
    public int? InputTokenLimit { get; set; }
    [JsonPropertyName("outputTokenLimit")]
    public int? OutputTokenLimit { get; set; }
    [JsonPropertyName("supportedGenerationMethods")]
    public List<string>? SupportedGenerationMethods { get; set; }
    [JsonPropertyName("thinking")]
    public bool? Thinking { get; set; }
}

public class Gemini(string? apiKey) : IInferenceBackend
{
    public const string Host = "generativelanguage.googleapis.com";
    private const string ModelsPath = "/v1beta/models";
    private const string ChatPath = "chat/completions";
    private const string NamePrefix = "models/";
    private static readonly string[] ThinkingLevels = ["minimal", "low", "medium", "high"];

    private readonly HashSet<string> _thinkingOffRejected = [];

    public BackendType Type { get; } = BackendType.Gemini;
    public string? ModelListError { get; private set; }

    private bool IsThinkingOffRejected(string model)
    {
        lock (_thinkingOffRejected)
        {
            return _thinkingOffRejected.Contains(model);
        }
    }

    public async Task<int?> GetCtxSizeAsync(HttpClient httpClient, string id, CancellationToken ct)
    {
        var model = await BackendHttp.GetJsonAsync(httpClient, $"{ModelsPath}/{id}", Json.Api.GeminiModel, ct, AddApiKey);
        return BackendHttp.Positive(model?.InputTokenLimit);
    }

    public async Task<AppModelInfo> GetAppModelInfoAsync(HttpClient httpClient, string id, CancellationToken ct)
    {
        var models = await GetAppModelInfoListAsync(httpClient, ct);
        return models.Find(m => m.Id == id) ?? new AppModelInfo { Id = id };
    }

    public async Task<List<AppModelInfo>> GetAppModelInfoListAsync(HttpClient httpClient, CancellationToken ct)
    {
        ModelListError = null;
        var list = await BackendHttp.GetJsonAsync(httpClient, $"{ModelsPath}?pageSize=1000", Json.Api.GeminiModelList, ct, AddApiKey, error => ModelListError = error);
        return list?.Models?
            .Where(m => m.Name != null && m.SupportedGenerationMethods?.Contains("generateContent") == true)
            .Select(ToAppModelInfo)
            .ToList() ?? [];
    }

    public async Task<ChatResult> SendChatAsync(HttpClient httpClient, ChatRequest request, ModelThinking? thinking, CancellationToken ct, IChatStream? stream = null)
    {
        bool tryOff = thinking?.Enabled == false && (request.Model is null || !IsThinkingOffRejected(request.Model));
        string? effort = tryOff ? "none" : thinking?.Enabled == false ? null : thinking?.Level;
        var result = await SendOnceAsync(httpClient, request, effort, ct, stream);
        if (tryOff && result.Status == 400 && !result.ContextExceeded && result.Error != null &&
            (result.Error.Contains("reasoning_effort", StringComparison.OrdinalIgnoreCase) || result.Error.Contains("thinking", StringComparison.OrdinalIgnoreCase)))
        {
            if (request.Model != null)
            {
                lock (_thinkingOffRejected)
                {
                    _thinkingOffRejected.Add(request.Model);
                }
            }
            result = await SendOnceAsync(httpClient, request, null, ct, stream);
            return result with { Notice = $"{request.Model} can't turn thinking off; using its default. Use /thinking low to make it think less." };
        }
        return result;
    }

    private Task<ChatResult> SendOnceAsync(HttpClient httpClient, ChatRequest request, string? effort, CancellationToken ct, IChatStream? stream)
    {
        var outgoing = request with { ChatTemplateKwargs = null, ParallelToolCalls = null, ReasoningEffort = effort };
        return OpenAiChat.SendAsync(httpClient, ChatPath, outgoing, ct, message =>
        {
            if (!string.IsNullOrEmpty(apiKey))
            {
                message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
            }
        }, stream);
    }

    private void AddApiKey(HttpRequestMessage message)
    {
        if (!string.IsNullOrEmpty(apiKey))
        {
            message.Headers.Add("x-goog-api-key", apiKey);
        }
    }

    private static AppModelInfo ToAppModelInfo(GeminiModel model)
    {
        var id = model.Name!.StartsWith(NamePrefix, StringComparison.Ordinal) ? model.Name[NamePrefix.Length..] : model.Name;
        return new AppModelInfo
        {
            Id = id,
            Features = new AppModelFeatures { Thinking = model.Thinking, ThinkingLevels = model.Thinking == true ? [.. ThinkingLevels] : null },
            InputSupport = new AppModelInputSupport { Text = true },
            OutputSupport = new AppModelOutputSupport { Text = true },
        };
    }
}
