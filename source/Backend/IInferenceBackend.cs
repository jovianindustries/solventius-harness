using SolventiusHarness.Core;

namespace SolventiusHarness.Backend;

public interface IInferenceBackend
{
    BackendType Type { get; }
    string? CostPage => Type switch
    {
        BackendType.Anthropic => "https://platform.claude.com/cost",
        BackendType.Gemini => "https://aistudio.google.com/billing",
        BackendType.OpenAi => "https://platform.openai.com/usage",
        _ => null,
    };
    string? ModelListError => null;
    bool IsLocal =>Type is BackendType.Llamacpp or BackendType.LlamaSwap or BackendType.LmStudio or BackendType.Ninfer or BackendType.Ollama or BackendType.Vllm;
    Task<int?> GetCtxSizeAsync(HttpClient httpClient, string id, CancellationToken ct);
    Task<List<AppModelInfo>> GetAppModelInfoListAsync(HttpClient httpClient, CancellationToken ct);
    Task<AppModelInfo> GetAppModelInfoAsync(HttpClient httpClient, string id, CancellationToken ct);
    Task<ChatResult> SendChatAsync(HttpClient httpClient, ChatRequest request, ModelThinking? thinking, CancellationToken ct, IChatStream? stream = null);
}

public record ChatResult(ChatResponse? Response, string? Error = null, int? Status = null, Exception? Exception = null, string? Notice = null, bool ContextExceeded = false, TimeSpan? RetryAfter = null);

public class BackendData
{
    public List<AppModelInfo>? AppModels { get; set; }
    public int? ActiveModelCtxSize { get; set; }
}

public class AppModelInfo
{
    public string? Id { get; set; }
    public AppModelFeatures Features { get; set; } = new AppModelFeatures();
    public AppModelInputSupport InputSupport { get; set; } = new AppModelInputSupport();
    public AppModelOutputSupport OutputSupport { get; set; } = new AppModelOutputSupport();
}

public class AppModelFeatures
{
    public bool? ToolCalling { get; set; }
    public bool? Thinking { get; set; }
    public List<string>? ThinkingLevels { get; set; }
}
public class AppModelInputSupport
{
    public bool? Text { get; set; }
    public bool? Vision { get; set; }
    public bool? Audio { get; set; }
    public bool? Video { get; set; }
    public bool? Documents { get; set; }
}

public class AppModelOutputSupport
{
    public bool? Text { get; set; }
    public bool? ImageGeneration { get; set; }
    public bool? Audio { get; set; }
}