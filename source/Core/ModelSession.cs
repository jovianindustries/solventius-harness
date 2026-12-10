using SolventiusHarness.Backend;
using SolventiusHarness.Logger;
using SolventiusHarness.UI;

namespace SolventiusHarness.Core;

public sealed class ModelSession(HarnessSettings settings, ModelCatalog catalog, IUserInterface ui, ILogger log)
{
    public const string PendingContextLabel = "known after the first message";
    private const string NoModel = "___";
    private bool _ownsHttp;
    private bool _stale;
    private readonly List<HttpClient> _retired = [];

    public Func<bool>? InUse { get; set; }
    public HttpClient? Http { get; private set; }
    public IInferenceBackend Inference { get; private set; } = new GenericBackend();
    public int ContextSize { get; private set; }
    public string? ContextLabel { get; private set; }
    public string? Model { get; private set; } = NoModel;
    public bool LoadPending { get; private set; }
    public bool Changed => _stale || settings.AppState.ActiveModel != Model;
    public bool DetailsPending => LoadPending || Changed;
    public CatalogModel? Active => catalog.Find(settings.AppState.ActiveModel);
    public ModelThinking? Thinking => ThinkingFor(settings.AppState.ActiveModel);
    public string? WelcomeContext => Changed ? null : ContextLabel;

    public void Reload()
    {
        _stale = true;
    }

    public ModelThinking? ThinkingFor(string? model)
    {
        if (model is null || !settings.AppState.ModelThinking.TryGetValue(model, out var thinking))
        {
            return null;
        }
        return thinking.Enabled is null && thinking.Level is null ? null : thinking;
    }

    public async Task<bool> ApplyAsync(CatalogModel model, List<Message>? history, CancellationToken ct, bool loaded = false)
    {
        HttpClient? httpClient = model.Backend?.HttpClient;
        bool ownsHttpClient = false;
        if (httpClient == null)
        {
            httpClient = ModelCatalog.ClientFor(model.UserModel?.Endpoint, settings.UserSettings.RequestTimeout);
            ownsHttpClient = httpClient != null;
        }
        if (httpClient == null)
        {
            ReportError(Error.ModelEnpointNotConfigured.Message);
            return false;
        }

        ContextResolution context = await catalog.ResolveContextAsync(model, ct);
        if (context.Configured != null && context.Detected != null && context.Configured != context.Detected)
        {
            ui.ShowWarning(Warning.ContextSizeMismatch(model.Id, context.Configured.Value, context.Detected.Value).Message);
        }
        int contextSize = context.Size;
        LoadPending = !loaded && context.Detected == null && model.Backend?.Inference.IsLocal == true;
        ContextLabel = LoadPending && context.Source == ContextSource.Default ? PendingContextLabel : context.Label;

        int? maxTokens = model.UserModel?.MaxTokens;
        if (contextSize <= maxTokens)
        {
            maxTokens = null;
            if (!LoadPending)
            {
                ReportError(Error.MaxTokensLargerThanContext.Message);
            }
        }

        if (Model != NoModel && Model != model.Id)
        {
            ClearReasoning(history);
        }
        Model = model.Id;
        _stale = false;
        ContextSize = contextSize;
        settings.AppState.ActiveModelConfig = new ModelConfig
        {
            Id = model.Id,
            Endpoint = model.Endpoint,
            ContextSize = contextSize,
            MaxTokens = maxTokens,
            CompactAt = model.UserModel?.CompactAt > 0 ? model.UserModel.CompactAt : model.Backend?.Settings.CompactAt ?? 0,
            Vision = model.UserModel?.Vision ?? model.Info?.InputSupport.Vision,
            ParallelToolCalls = model.UserModel?.ParallelToolCalls,
            Stream = model.UserModel?.Stream,
            DeferToolsAbove = model.UserModel?.DeferToolsAbove ?? model.Backend?.Settings.DeferToolsAbove
        };

        if (_ownsHttp && Http != null)
        {
            _retired.Add(Http);
        }
        if (InUse?.Invoke() != true)
        {
            _retired.ForEach(client => client.Dispose());
            _retired.Clear();
        }
        Http = httpClient;
        _ownsHttp = ownsHttpClient;
        Inference = model.Backend?.Inference ?? new GenericBackend();
        return true;
    }

    public static void ClearReasoning(IEnumerable<Message>? messages)
    {
        foreach (Message message in messages ?? [])
        {
            message.ReasoningContent = null;
            message.ThinkingBlocks = null;
            message.ResponseItems = null;
        }
    }

    private void ReportError(string message)
    {
        ui.ShowError(message);
        log.LogError(message);
    }
}
