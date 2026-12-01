using SolventiusHarness.Core;

namespace SolventiusHarness.Backend;

public class GenericBackend : IInferenceBackend
{
    public BackendType Type { get; } = BackendType.Generic;

    public async Task<int?> GetCtxSizeAsync(HttpClient httpClient, string id, CancellationToken ct)
    {
        var model = await BackendHttp.FindServerModelAsync(httpClient, id, ct);
        return BackendHttp.Positive(model?.ContextLength) ?? BackendHttp.Positive(model?.MaxModelLen);
    }

    public Task<AppModelInfo> GetAppModelInfoAsync(HttpClient httpClient, string id, CancellationToken ct)
    {
        return BackendHttp.GetAppModelInfoAsync(httpClient, id, ct);
    }

    public Task<List<AppModelInfo>> GetAppModelInfoListAsync(HttpClient httpClient, CancellationToken ct)
    {
        return BackendHttp.GetAppModelInfoListAsync(httpClient, ct);
    }

    public Task<ChatResult> SendChatAsync(HttpClient httpClient, ChatRequest request, ModelThinking? thinking, CancellationToken ct, IChatStream? stream = null)
    {
        return OpenAiChat.SendLocalAsync(httpClient, request, thinking, ct, stream);
    }
}
