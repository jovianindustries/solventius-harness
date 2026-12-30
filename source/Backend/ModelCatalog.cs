using SolventiusHarness.Core;

namespace SolventiusHarness.Backend;

public class ConnectedBackend
{
    public required Backends Settings { get; init; }
    public required HttpClient HttpClient { get; init; }
    public required IInferenceBackend Inference { get; init; }

    public string Label => string.IsNullOrEmpty(Settings.Id) ? Inference.Type.ToString() : $"{Settings.Id} ({Inference.Type})";
    public string? CostPage => Settings.CostPage is null ? BackendProvider.DefaultCostPage(Inference.Type) : Settings.CostPage.Trim() is { Length: > 0 } page ? page : null;
}

public class CatalogModel
{
    public required string Id { get; init; }
    public ConnectedBackend? Backend { get; init; }
    public ModelConfig? UserModel { get; init; }
    public AppModelInfo? Info { get; init; }

    public string? Endpoint => Backend?.Settings.Endpoint ?? UserModel?.Endpoint;

    public bool SameMachineAs(CatalogModel other)
    {
        if (Backend?.Inference.IsCloudApi == true || other.Backend?.Inference.IsCloudApi == true)
        {
            return false;
        }
        return Uri.TryCreate(Endpoint, UriKind.Absolute, out Uri? first)
            && Uri.TryCreate(other.Endpoint, UriKind.Absolute, out Uri? second)
            && string.Equals(first.Host, second.Host, StringComparison.OrdinalIgnoreCase);
    }
}

public enum ContextSource
{
    Settings,
    Server,
    Backend,
    Default
}

public record ContextResolution(int Size, ContextSource Source, int? Configured, int? Detected)
{
    public string Label => $"{Size} ({Source.ToString().ToLowerInvariant()})";
}

public class ModelCatalog
{
    public const int DefaultContextSize = 262144;
    public const int LargeContextSize = 1000000;
    public const int MaxListedModels = 30;

    private readonly HarnessSettings _settings;
    private readonly Func<Uri, HttpClient> _createClient;

    public ModelCatalog(HarnessSettings settings, Func<Uri, HttpClient>? createClient = null)
    {
        _settings = settings;
        _createClient = createClient ?? (uri => CreateClient(uri, settings.UserSettings.RequestTimeout));
        Models = Merge([], []);
        ImageModels = [];
    }

    public static HttpClient CreateClient(Uri baseAddress, long timeoutSeconds)
    {
        return new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { BaseAddress = ApiRoot(baseAddress), Timeout = TimeSpan.FromSeconds(timeoutSeconds) };
    }

    public static Uri ApiRoot(Uri endpoint)
    {
        var path = endpoint.AbsolutePath.TrimEnd('/');
        if (path.EndsWith("/v1", StringComparison.OrdinalIgnoreCase))
        {
            path = path[..^"v1".Length];
        }
        else
        {
            path += "/";
        }
        return path == endpoint.AbsolutePath ? endpoint : new UriBuilder(endpoint) { Path = path }.Uri;
    }

    public static HttpClient? ClientFor(string? endpoint, long timeoutSeconds)
    {
        return Uri.TryCreate(endpoint, UriKind.Absolute, out Uri? uri) && uri.Scheme is "http" or "https" ? CreateClient(uri, timeoutSeconds) : null;
    }

    public TimeSpan DetectionTimeout { get; init; } = TimeSpan.FromSeconds(5);
    public string CredentialsPath { get; init; } = Credentials.DefaultPath;
    public List<ConnectedBackend> Backends { get; } = [];
    public List<CatalogModel> Models { get; private set; }
    public List<CatalogModel> ImageModels { get; private set; }

    public static bool IsImageOnly(AppModelInfo info)
    {
        return info.OutputSupport.ImageGeneration == true && info.OutputSupport.Text != true;
    }

    public CatalogModel? Find(string? id)
    {
        return Models.Find(m => m.Id == id);
    }

    public (CatalogModel? Model, string? Error) Resolve(string? name)
    {
        string text = name?.Trim() ?? "";
        if (text.Length == 0)
        {
            return (null, "error: model name is empty.");
        }
        if (Find(text) is { } exact)
        {
            return (exact, null);
        }
        var sameName = Models.Where(m => string.Equals(m.Id, text, StringComparison.OrdinalIgnoreCase)).ToList();
        if (sameName.Count == 1)
        {
            return (sameName[0], null);
        }
        var partial = Models.Where(m => m.Id.Contains(text, StringComparison.OrdinalIgnoreCase)).ToList();
        if (partial.Count == 1)
        {
            return (partial[0], null);
        }
        return partial.Count > 1
            ? (null, $"error: model '{text}' matches more than one model: {ListIds(partial)}. Use the full id.")
            : (null, $"error: no model '{text}'. Available: {ListIds(Models)}.");
    }

    private static string ListIds(List<CatalogModel> models)
    {
        var ordered = models.OrderBy(m => m.Backend?.Inference.IsLocal == true ? 0 : 1).ToList();
        string ids = string.Join(", ", ordered.Take(MaxListedModels).Select(m => m.Id));
        return ordered.Count > MaxListedModels ? $"{ids} and {ordered.Count - MaxListedModels} more" : ids;
    }

    public async Task<ContextResolution> ResolveContextAsync(CatalogModel model, CancellationToken ct)
    {
        int? configured = model.UserModel?.ContextSize > 0 ? model.UserModel.ContextSize : null;
        int? detected = await GetDetectedContextSizeAsync(model, ct);
        int? backendSize = model.Backend?.Settings.ContextSize > 0 ? model.Backend.Settings.ContextSize : null;
        return configured != null ? new ContextResolution(configured.Value, ContextSource.Settings, configured, detected)
            : detected != null ? new ContextResolution(detected.Value, ContextSource.Server, configured, detected)
            : backendSize != null ? new ContextResolution(backendSize.Value, ContextSource.Backend, configured, detected)
            : new ContextResolution(CompactAt(model) > DefaultContextSize ? LargeContextSize : DefaultContextSize, ContextSource.Default, configured, detected);
    }

    private int CompactAt(CatalogModel model)
    {
        return model.UserModel?.CompactAt > 0 ? model.UserModel.CompactAt
            : model.Backend?.Settings.CompactAt > 0 ? model.Backend.Settings.CompactAt
            : _settings.UserSettings.CompactAt;
    }

    public async Task<List<Warning>> LoadAsync(CancellationToken ct)
    {
        var warnings = new List<Warning>();
        var entries = _settings.UserSettings.Backends ?? [];
        var results = await Task.WhenAll(entries.Select(entry => ConnectAsync(entry, ct)));

        Backends.Clear();
        var discovered = new List<(ConnectedBackend Backend, AppModelInfo Info)>();
        foreach (var (backend, models, backendWarnings) in results)
        {
            warnings.AddRange(backendWarnings);
            if (backend is null)
            {
                continue;
            }
            Backends.Add(backend);
            discovered.AddRange(models.Select(m => (backend, m)));
        }

        ImageModels = [.. discovered.Where(d => d.Info.Id != null && IsImageOnly(d.Info)).DistinctBy(d => d.Info.Id).Select(d => new CatalogModel { Id = d.Info.Id!, Backend = d.Backend, Info = d.Info })];
        Models = Merge([.. discovered.Where(d => !IsImageOnly(d.Info))], warnings);
        return warnings;
    }

    public void RefreshUserModels()
    {
        Models = Merge([.. Models.Where(m => m.Backend != null && m.Info != null).Select(m => (m.Backend!, m.Info!))], []);
    }

    public async Task<int?> GetDetectedContextSizeAsync(CatalogModel model, CancellationToken ct)
    {
        if (model.Backend is null)
        {
            return null;
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(DetectionTimeout);
        try
        {
            return await model.Backend.Inference.GetCtxSizeAsync(model.Backend.HttpClient, model.Id, timeout.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return null;
        }
    }

    public async Task<CatalogModel> RefreshAsync(CatalogModel model, CancellationToken ct)
    {
        if (model.Backend is null)
        {
            return model;
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(DetectionTimeout);
        List<AppModelInfo> infos;
        try
        {
            infos = await model.Backend.Inference.GetAppModelInfoListAsync(model.Backend.HttpClient, timeout.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return model;
        }

        AppModelInfo? info = infos.Find(m => m.Id == model.Id);
        int index = Models.IndexOf(model);
        if (info is null || index < 0)
        {
            return model;
        }

        var refreshed = new CatalogModel { Id = model.Id, Backend = model.Backend, UserModel = model.UserModel, Info = info };
        Models[index] = refreshed;
        return refreshed;
    }

    private async Task<(ConnectedBackend? Backend, List<AppModelInfo> Models, List<Warning> Warnings)> ConnectAsync(Backends entry, CancellationToken ct)
    {
        var name = string.IsNullOrEmpty(entry.Id) ? entry.Endpoint : entry.Id;
        if (!Uri.TryCreate(entry.Endpoint, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
        {
            return (null, [], [Warning.BackendEndpointInvalid(name)]);
        }

        var httpClient = _createClient(ApiRoot(uri));
        var provider = new BackendProvider(httpClient, _settings, entry) { CredentialsPath = CredentialsPath };
        await provider.LoadApiKeyAsync(ct);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(DetectionTimeout);
        IInferenceBackend inference;
        try
        {
            inference = await provider.GetBackendAsync(timeout.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            httpClient.Dispose();
            return (null, [], [.. provider.Warnings, Warning.BackendNotAnswering(name, (int)DetectionTimeout.TotalSeconds)]);
        }

        var models = provider.BackendData?.AppModels ?? [];
        var warnings = new List<Warning>(provider.Warnings);
        if (models.Count == 0 && !provider.ApiKeyMissing)
        {
            if (inference.Type != BackendType.Generic)
            {
                warnings.Add(Warning.BackendHasNoModels(name, inference.ModelListError));
            }
            else if (string.IsNullOrWhiteSpace(entry.Type))
            {
                warnings.Add(Warning.BackendNotDetected(name));
            }
            else if (inference.ModelListError is { } error && !(error.StartsWith("HTTP 404") && HasUserModels(entry)))
            {
                warnings.Add(Warning.BackendHasNoModels(name, error));
            }
        }

        return (new ConnectedBackend { Settings = entry, HttpClient = httpClient, Inference = inference }, models, warnings);
    }

    private List<CatalogModel> Merge(List<(ConnectedBackend Backend, AppModelInfo Info)> discovered, List<Warning> warnings)
    {
        var userModels = _settings.UserSettings.UserModels;
        var models = new List<CatalogModel>();
        foreach (var (backend, info) in discovered)
        {
            if (info.Id is null)
            {
                continue;
            }
            var kept = models.Find(m => m.Id == info.Id);
            if (kept != null)
            {
                if (kept.Backend != null && kept.Backend != backend)
                {
                    warnings.Add(Warning.DuplicateModelId(info.Id, kept.Backend.Settings.Id, backend.Settings.Id));
                }
                continue;
            }
            models.Add(new CatalogModel { Id = info.Id, Backend = backend, Info = info, UserModel = userModels.Find(u => u.Id == info.Id) });
        }

        foreach (var userModel in userModels)
        {
            if (userModel.Id is null || models.Exists(m => m.Id == userModel.Id))
            {
                continue;
            }
            var backend = Backends.Find(b => SameEndpoint(b.Settings.Endpoint, userModel.Endpoint));
            models.Add(new CatalogModel { Id = userModel.Id, Backend = backend, UserModel = userModel });
        }

        return models;
    }

    private bool HasUserModels(Backends entry)
    {
        return _settings.UserSettings.UserModels.Exists(u => u.Id != null && SameEndpoint(entry.Endpoint, u.Endpoint));
    }

    private static bool SameEndpoint(string? first, string? second)
    {
        return Uri.TryCreate(first, UriKind.Absolute, out Uri? a)
            && Uri.TryCreate(second, UriKind.Absolute, out Uri? b)
            && string.Equals(ApiRoot(a).AbsoluteUri.TrimEnd('/'), ApiRoot(b).AbsoluteUri.TrimEnd('/'), StringComparison.OrdinalIgnoreCase);
    }
}
