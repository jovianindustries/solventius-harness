using SolventiusHarness.Core;

namespace SolventiusHarness.Backend;

public class Vllm : IInferenceBackend
{
    public BackendType Type { get; } = BackendType.Vllm;
    public string? ModelListError { get; private set; }

    public async Task<int?> GetCtxSizeAsync(HttpClient httpClient, string id, CancellationToken ct)
    {
        var model = await BackendHttp.FindServerModelAsync(httpClient, id, ct);
        return BackendHttp.Positive(model?.MaxModelLen);
    }

    public Task<AppModelInfo> GetAppModelInfoAsync(HttpClient httpClient, string id, CancellationToken ct)
    {
        return BackendHttp.GetAppModelInfoAsync(httpClient, id, ct);
    }

    public Task<List<AppModelInfo>> GetAppModelInfoListAsync(HttpClient httpClient, CancellationToken ct)
    {
        ModelListError = null;
        return BackendHttp.GetAppModelInfoListAsync(httpClient, ct, error => ModelListError = error);
    }

    public Task<ChatResult> SendChatAsync(HttpClient httpClient, ChatRequest request, ModelThinking? thinking, CancellationToken ct, IChatStream? stream = null)
    {
        var outgoing = request with
        {
            ReasoningEffort = thinking?.Enabled == false ? "none" : string.IsNullOrEmpty(thinking?.Level) ? null : thinking.Level,
            ChatTemplateKwargs = thinking?.Enabled is { } enabled ? new ChatTemplateKwargs { EnableThinking = enabled } : null,
        };
        return OpenAiChat.SendAsync(httpClient, OpenAiChat.LocalPath, outgoing, ct, null, stream);
    }
}
