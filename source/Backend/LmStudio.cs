using SolventiusHarness.Core;

namespace SolventiusHarness.Backend;

public record LmStudioModelList
{
    public List<LmStudioModel>? Models { get; set; }
}

public record LmStudioModel
{
    public string? Key { get; set; }
    public string? Type { get; set; }
    public int? MaxContextLength { get; set; }
    public List<LmStudioInstance>? LoadedInstances { get; set; }
    public LmStudioCapabilities? Capabilities { get; set; }
}

public record LmStudioInstance
{
    public string? Id { get; set; }
    public LmStudioInstanceConfig? Config { get; set; }
}

public record LmStudioInstanceConfig
{
    public int? ContextLength { get; set; }
}

public record LmStudioCapabilities
{
    public bool? Vision { get; set; }
    public bool? TrainedForToolUse { get; set; }
    public LmStudioReasoning? Reasoning { get; set; }
}

public record LmStudioReasoning
{
    public List<string>? AllowedOptions { get; set; }
    public string? Default { get; set; }
}

public class LmStudio : IInferenceBackend
{
    internal const string ModelsPath = "api/v1/models";

    private static readonly string[] Switches = ["off", "on"];

    public BackendType Type { get; } = BackendType.LmStudio;
    public string? ModelListError { get; private set; }

    public async Task<int?> GetCtxSizeAsync(HttpClient httpClient, string id, CancellationToken ct)
    {
        var list = await GetModelsAsync(httpClient, ct);
        var model = list?.Models?.Find(m => m.Key == id);
        return BackendHttp.Positive(model?.LoadedInstances?.FirstOrDefault()?.Config?.ContextLength);
    }

    public async Task<AppModelInfo> GetAppModelInfoAsync(HttpClient httpClient, string id, CancellationToken ct)
    {
        var models = await GetAppModelInfoListAsync(httpClient, ct);
        return models.Find(m => m.Id == id) ?? new AppModelInfo { Id = id };
    }

    public async Task<List<AppModelInfo>> GetAppModelInfoListAsync(HttpClient httpClient, CancellationToken ct)
    {
        ModelListError = null;
        var list = await GetModelsAsync(httpClient, ct, error => ModelListError = error);
        return list?.Models?
            .Where(m => !string.IsNullOrEmpty(m.Key) && m.Type == "llm")
            .Select(ToAppModelInfo)
            .ToList() ?? [];
    }

    public Task<ChatResult> SendChatAsync(HttpClient httpClient, ChatRequest request, ModelThinking? thinking, CancellationToken ct, IChatStream? stream = null)
    {
        request.ChatTemplateKwargs = null;
        request.ReasoningEffort = thinking?.Enabled == false || string.IsNullOrEmpty(thinking?.Level) ? null : thinking.Level;
        return OpenAiChat.SendAsync(httpClient, OpenAiChat.LocalPath, request, ct, null, stream);
    }

    internal static Task<LmStudioModelList?> GetModelsAsync(HttpClient httpClient, CancellationToken ct, Action<string>? onError = null)
    {
        return BackendHttp.GetJsonAsync(httpClient, ModelsPath, Json.Api.LmStudioModelList, ct, onError: onError);
    }

    private static AppModelInfo ToAppModelInfo(LmStudioModel model)
    {
        var caps = model.Capabilities;
        var levels = caps?.Reasoning?.AllowedOptions?.Where(o => !Switches.Contains(o)).ToList();
        return new AppModelInfo
        {
            Id = model.Key,
            Features = new AppModelFeatures
            {
                ToolCalling = caps?.TrainedForToolUse,
                Thinking = caps is null ? null : caps.Reasoning != null,
                ThinkingLevels = levels?.Count > 0 ? levels : null,
            },
            InputSupport = new AppModelInputSupport
            {
                Text = true,
                Vision = caps?.Vision,
            },
            OutputSupport = new AppModelOutputSupport
            {
                Text = true,
            },
        };
    }
}
