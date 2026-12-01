using SolventiusHarness.Core;

namespace SolventiusHarness.Backend;

public record OllamaVersion
{
    public string? Version { get; set; }
}

public record OllamaModelList
{
    public List<OllamaModel>? Models { get; set; }
}

public record OllamaModel
{
    public string? Name { get; set; }
    public string? Model { get; set; }
    public List<string>? Capabilities { get; set; }
    public int? ContextLength { get; set; }
}

public class Ollama : IInferenceBackend
{
    public BackendType Type { get; } = BackendType.Ollama;

    public async Task<int?> GetCtxSizeAsync(HttpClient httpClient, string id, CancellationToken ct)
    {
        var running = await BackendHttp.GetJsonAsync(httpClient, "api/ps", Json.Api.OllamaModelList, ct);
        var model = running?.Models?.Find(m => IdOf(m) == id);
        return BackendHttp.Positive(model?.ContextLength);
    }

    public async Task<AppModelInfo> GetAppModelInfoAsync(HttpClient httpClient, string id, CancellationToken ct)
    {
        var models = await GetAppModelInfoListAsync(httpClient, ct);
        return models.Find(m => m.Id == id) ?? new AppModelInfo { Id = id };
    }

    public async Task<List<AppModelInfo>> GetAppModelInfoListAsync(HttpClient httpClient, CancellationToken ct)
    {
        var tags = await BackendHttp.GetJsonAsync(httpClient, "api/tags", Json.Api.OllamaModelList, ct);
        return tags?.Models?
            .Where(m => !string.IsNullOrEmpty(IdOf(m)))
            .Select(ToCapabilities)
            .ToList() ?? [];
    }

    private static string? IdOf(OllamaModel model)
    {
        return string.IsNullOrEmpty(model.Model) ? model.Name : model.Model;
    }

    private static AppModelInfo ToCapabilities(OllamaModel model)
    {
        var caps = model.Capabilities;
        return new AppModelInfo
        {
            Id = IdOf(model),
            Features = new AppModelFeatures
            {
                ToolCalling = caps?.Contains("tools"),
                Thinking = caps?.Contains("thinking"),
            },
            InputSupport = new AppModelInputSupport
            {
                Text = caps?.Contains("completion"),
                Vision = caps?.Contains("vision"),
                Audio = caps?.Contains("audio"),
            },
            OutputSupport = new AppModelOutputSupport
            {
                Text = caps?.Contains("completion"),
                ImageGeneration = caps?.Contains("image"),
            },
        };
    }

    public Task<ChatResult> SendChatAsync(HttpClient httpClient, ChatRequest request, ModelThinking? thinking, CancellationToken ct, IChatStream? stream = null)
    {
        return OpenAiChat.SendLocalAsync(httpClient, request, thinking, ct, stream);
    }
}
