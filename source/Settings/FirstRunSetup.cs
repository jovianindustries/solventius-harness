using SolventiusHarness.Backend;
using SolventiusHarness.Core;
using SolventiusHarness.UI;

namespace SolventiusHarness;

public class FirstRunSetup(HarnessSettings settings, IUserInterface ui)
{
    public const string Local = "local";
    public static readonly int[] LocalPorts = [11434, 8080, 1234];
    public const int MaxListedModels = 30;

    private record Cloud(string Id, string Name, string Endpoint, string KeyVariable, string KeyUrl, string? Note);

    private static readonly Cloud[] Clouds =
    [
        new("gemini", "Gemini", "https://generativelanguage.googleapis.com/v1beta/openai/", "GEMINI_API_KEY", "https://aistudio.google.com/apikey",
            "Gemini's free tier may use your prompts and files to improve Google's products. Don't use it on private code."),
        new("claude", "Claude", "https://api.anthropic.com/", "ANTHROPIC_API_KEY", "https://platform.claude.com/settings/keys", null),
        new("openai", "OpenAI", "https://api.openai.com/v1/", "OPENAI_API_KEY", "https://platform.openai.com/api-keys", null)
    ];

    public static readonly IReadOnlyList<(string Id, string Description)> Providers =
    [
        (Local, "a model server on this computer or your network (llama.cpp, Ollama, LM Studio, vLLM…)"),
        .. Clouds.Select(c => (c.Id, $"{c.Name} API, needs an API key"))
    ];

    public const string Preferences = "preferences";
    public const string Search = "search";

    public static readonly IReadOnlyList<(string Id, string Description)> Targets =
    [
        .. Providers,
        (Preferences, "session logs, full tool results and the model's reasoning on screen"),
        (Search, "a web search server for the model's web_search tool (4get or SearXNG)")
    ];

    private static readonly (string Id, string Name)[] SearchTypes = [("4get", "4get"), ("searxng", "SearXNG")];

    private readonly Dictionary<Backends, List<string>> _models = [];

    public string CredentialsPath { get; init; } = Credentials.DefaultPath;
    public Func<Uri, HttpClient>? CreateClient { get; init; }
    public HttpClient? SearchClient { get; init; }
    public string LocalHost { get; init; } = "localhost";
    public int[] Ports { get; init; } = LocalPorts;
    public TimeSpan ProbeTimeout { get; init; } = TimeSpan.FromSeconds(2);
    public TimeSpan TestTimeout { get; init; } = TimeSpan.FromSeconds(15);

    public static bool IsTarget(string? id)
    {
        return Targets.Any(p => p.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
    }

    public static string TargetsHelp()
    {
        return string.Join("\n", Targets.Select(t => $"    {t.Id,-11} - {t.Description}"));
    }

    public async Task<bool> RunAsync(string? target, CancellationToken ct, bool firstStart = false)
    {
        var user = settings.UserSettings;
        var backends = user.Backends?.ToList();
        var searchProviders = user.SearchProviders?.ToList();
        var (searchProvider, model, logging, tools, reasoning) = (user.ActiveSearchProvider, settings.AppState.ActiveModel, user.EnableLogging, user.ShowToolResponse, user.ShowReasoning);
        try
        {
            return await RunStepsAsync(target, ct, firstStart);
        }
        catch
        {
            user.Backends = backends;
            user.SearchProviders = searchProviders;
            user.ActiveSearchProvider = searchProvider;
            settings.AppState.ActiveModel = model;
            user.EnableLogging = logging;
            user.ShowToolResponse = tools;
            user.ShowReasoning = reasoning;
            throw;
        }
    }

    private async Task<bool> RunStepsAsync(string? target, CancellationToken ct, bool firstStart)
    {
        bool changed = false;
        var added = new List<Backends>();
        while (true)
        {
            string? choice = target?.ToLowerInvariant() ?? await PickTargetAsync(firstStart ? Providers : Targets, firstStart, ct);
            if (choice is null)
            {
                break;
            }

            if (choice == Preferences)
            {
                changed |= await AskPreferencesAsync(firstStart, ct);
            }
            else if (choice == Search)
            {
                changed |= await AskSearchAsync(ct);
            }
            else if ((choice == Local ? await SetUpLocalAsync(ct) : await SetUpCloudAsync(Clouds.First(c => c.Id == choice), ct)) is { } backend)
            {
                Upsert(backend);
                added.Add(backend);
            }
            if (target is not null || !IsYes(await ui.AskAsync(firstStart ? "Add another server? [y/N]" : "Set up something else? [y/N]", ct)))
            {
                break;
            }
        }

        if (added.Count > 0)
        {
            await PickModelAsync(added, ct);
            changed = true;
            if (firstStart)
            {
                await AskPreferencesAsync(firstStart, ct);
                await AskSearchAsync(ct);
            }
        }
        if (!changed)
        {
            ui.ShowInfo("Setup skipped. Nothing was changed.");
        }
        return changed;
    }

    private async Task<string?> PickTargetAsync(IReadOnlyList<(string Id, string Description)> targets, bool firstStart, CancellationToken ct)
    {
        var lines = targets.Select((p, i) => $"{i + 1}. {p.Id} - {p.Description}");
        var title = firstStart ? "Which model server do you want to use?" : "What do you want to set up?";
        var question = $"{title}\n{string.Join("\n", lines)}\nType a number or a name. Empty skips.";
        while (true)
        {
            var answer = (await ui.AskAsync(question, ct))?.Trim();
            if (string.IsNullOrEmpty(answer))
            {
                return null;
            }
            if (int.TryParse(answer, out int number) && number >= 1 && number <= targets.Count)
            {
                return targets[number - 1].Id;
            }
            if (targets.Any(t => t.Id.Equals(answer, StringComparison.OrdinalIgnoreCase)))
            {
                return answer.ToLowerInvariant();
            }
            question = $"'{answer}' is not in the list. Type 1 to {targets.Count}, a name, or empty to skip.";
        }
    }

    private async Task<bool> AskPreferencesAsync(bool firstStart, CancellationToken ct)
    {
        var user = settings.UserSettings;
        bool logging = await AskYesNoAsync($"Save a log of each session? The log holds your prompts and file contents in plain text, in {Path.Combine(AppFolder.Current, AppFolder.ConfigFolder, "logs")}.", user.EnableLogging, ct);
        bool tools = await AskYesNoAsync("Show the full result of each tool in the chat? No shows one summary line per tool.", user.ShowToolResponse, ct);
        bool reasoning = await AskYesNoAsync("Show the model's reasoning (thinking) text? No shows one collapsed line.", user.ShowReasoning, ct);

        bool changed = logging != user.EnableLogging || tools != user.ShowToolResponse || reasoning != user.ShowReasoning;
        if (!firstStart && logging != user.EnableLogging)
        {
            ui.ShowInfo("The logging change applies from the next start.");
        }
        user.EnableLogging = logging;
        user.ShowToolResponse = tools;
        user.ShowReasoning = reasoning;
        return changed;
    }

    private async Task<bool> AskSearchAsync(CancellationToken ct)
    {
        if (!await AskYesNoAsync("Do you have a web search server (4get or SearXNG)? The model uses it to search the web.", false, ct))
        {
            return false;
        }

        var lines = SearchTypes.Select((t, i) => $"{i + 1}. {t.Name}");
        var question = $"Which one?\n{string.Join("\n", lines)}\nType a number or a name. Empty skips.";
        (string Id, string Name)? type = null;
        while (type is null)
        {
            var answer = (await ui.AskAsync(question, ct))?.Trim();
            if (string.IsNullOrEmpty(answer))
            {
                return false;
            }
            if (int.TryParse(answer, out int number) && number >= 1 && number <= SearchTypes.Length)
            {
                type = SearchTypes[number - 1];
            }
            else if (SearchTypes.FirstOrDefault(t => t.Id.Equals(answer, StringComparison.OrdinalIgnoreCase)) is { Id: not null } named)
            {
                type = named;
            }
            else
            {
                question = $"'{answer}' is not in the list. Type 1 to {SearchTypes.Length}, a name, or empty to skip.";
            }
        }

        var (id, name) = type.Value;
        var typed = await ui.AskAsync($"Address of your {name} server (for example localhost:8888). Empty skips.", ct);
        while (!string.IsNullOrWhiteSpace(typed))
        {
            if (NormalizeAddress(typed)?.TrimEnd('/') is not { } endpoint)
            {
                typed = await ui.AskAsync($"'{typed.Trim()}' is not an address. Type it again (host, host:port or a full URL). Empty skips.", ct);
                continue;
            }

            ui.ShowInfo($"Testing {endpoint} with one search…");
            if (await TestSearchAsync(id, endpoint, ct) is { } problem)
            {
                typed = await ui.AskAsync($"{endpoint} did not work: {problem}\nType the address again. Empty skips.", ct);
                continue;
            }

            var providers = settings.UserSettings.SearchProviders ??= [];
            providers.RemoveAll(p => id.Equals(p.Id, StringComparison.OrdinalIgnoreCase));
            providers.Add(new SearchProviderData { Id = id, Endpoint = endpoint });
            ui.ShowInfo($"{name} works.");
            if (providers.Count == 1 || await AskYesNoAsync($"Use {name} as the default search provider?", true, ct))
            {
                settings.UserSettings.ActiveSearchProvider = id;
            }
            return true;
        }
        return false;
    }

    private async Task<string?> TestSearchAsync(string id, string endpoint, CancellationToken ct)
    {
        using var ownClient = SearchClient is null ? new HttpClient { Timeout = TestTimeout } : null;
        var context = new Tools.ToolContext(settings, new SessionData(), SearchClient ?? ownClient!);
        Tools.ISearchProvider provider = id == "searxng" ? new Tools.SearchProvider_SearXNG() : new Tools.SearchProvider_Forget();
        try
        {
            var result = await provider.GetResults(context, "test", endpoint, 1, ct);
            return result.StartsWith("error", StringComparison.OrdinalIgnoreCase) ? result : null;
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return e.Message;
        }
    }

    private async Task<bool> AskYesNoAsync(string question, bool current, CancellationToken ct)
    {
        var prompt = $"{question} {(current ? "[Y/n]" : "[y/N]")}";
        while (true)
        {
            var answer = (await ui.AskAsync(prompt, ct))?.Trim().ToLowerInvariant();
            if (string.IsNullOrEmpty(answer))
            {
                return current;
            }
            if (answer is "y" or "yes")
            {
                return true;
            }
            if (answer is "n" or "no")
            {
                return false;
            }
            prompt = $"Type y or n. {question} {(current ? "[Y/n]" : "[y/N]")}";
        }
    }

    private async Task<Backends?> SetUpLocalAsync(CancellationToken ct)
    {
        ui.ShowInfo($"Looking for a model server on {LocalHost}, ports {string.Join(", ", Ports)}…");
        var probes = await Task.WhenAll(Ports.Select(async port =>
        {
            var entry = LocalEntry($"http://{LocalHost}:{port}/");
            return (Entry: entry, Result: await TestAsync(entry, ProbeTimeout, ct));
        }));
        var found = probes.Where(p => p.Result.Models.Count > 0).ToList();
        if (found.Count == 0)
        {
            var typed = await ui.AskAsync($"No model server answered on ports {string.Join(", ", Ports)}. Type its address (for example 192.168.1.20:8080). Empty skips.", ct);
            return await TryAddressesAsync(typed, ct);
        }

        var lines = found.Select((f, i) => $"{i + 1}. {f.Entry.Endpoint} - {f.Result.Type}, {Count(f.Result.Models.Count)}");
        var answer = (await ui.AskAsync($"Found:\n{string.Join("\n", lines)}\nType a number, or another address. Empty skips.", ct))?.Trim();
        if (int.TryParse(answer, out int number) && number >= 1 && number <= found.Count)
        {
            var (entry, result) = found[number - 1];
            _models[entry] = result.Models;
            return entry;
        }
        return await TryAddressesAsync(answer, ct);
    }

    private async Task<Backends?> TryAddressesAsync(string? typed, CancellationToken ct)
    {
        while (!string.IsNullOrWhiteSpace(typed))
        {
            if (NormalizeAddress(typed) is not { } endpoint)
            {
                typed = await ui.AskAsync($"'{typed.Trim()}' is not an address. Type it again (host, host:port or a full URL). Empty skips.", ct);
                continue;
            }

            var entry = LocalEntry(endpoint);
            ui.ShowInfo($"Testing {endpoint}…");
            var result = await TestAsync(entry, TestTimeout, ct);
            if (result.Models.Count > 0)
            {
                ui.ShowInfo($"Found {result.Type}, {Count(result.Models.Count)}.");
                _models[entry] = result.Models;
                return entry;
            }
            typed = await ui.AskAsync($"{endpoint} did not work: {result.Problem}\nType the address again. Empty skips.", ct);
        }
        return null;
    }

    private async Task<Backends?> SetUpCloudAsync(Cloud cloud, CancellationToken ct)
    {
        var existing = Find(cloud.Endpoint);
        var entry = new Backends
        {
            Id = string.IsNullOrWhiteSpace(existing?.Id) ? cloud.Id : existing.Id,
            Endpoint = cloud.Endpoint,
            ApiKeyEnv = existing?.ApiKeyEnv ?? cloud.KeyVariable,
            KeyCommand = existing?.KeyCommand,
            Type = existing?.Type,
            CompactAt = existing?.CompactAt is > 0 ? existing.CompactAt : 150000
        };

        if (!string.IsNullOrWhiteSpace(entry.ApiKeyEnv) && BackendProvider.ReadEnvironment(entry.ApiKeyEnv) is { Length: > 0 })
        {
            ui.ShowInfo($"Using the key in the environment variable {entry.ApiKeyEnv}. Testing {cloud.Name}…");
            var fromEnvironment = await TestAsync(entry, TestTimeout, ct);
            if (fromEnvironment.Models.Count > 0)
            {
                ui.ShowInfo($"{cloud.Name} works, {Count(fromEnvironment.Models.Count)}.");
                _models[entry] = fromEnvironment.Models;
                return entry;
            }
            ui.ShowWarning($"The key in {entry.ApiKeyEnv} did not work: {fromEnvironment.Problem}\nThe environment variable wins over a saved key. Fix it or remove it, then run the setup again.");
            return null;
        }

        if (!string.IsNullOrWhiteSpace(entry.KeyCommand))
        {
            ui.ShowInfo($"Using the key from key_command. Testing {cloud.Name}…");
            var fromCommand = await TestAsync(entry, TestTimeout, ct);
            if (fromCommand.Models.Count > 0)
            {
                ui.ShowInfo($"{cloud.Name} works, {Count(fromCommand.Models.Count)}.");
                _models[entry] = fromCommand.Models;
                return entry;
            }
            ui.ShowWarning($"The key from key_command did not work: {fromCommand.Problem}\nkey_command wins over a saved key. Fix it or remove it from settings.json, then run the setup again.");
            return null;
        }

        ui.ShowInfo($"Get a {cloud.Name} API key at {cloud.KeyUrl}{(cloud.Note is null ? "" : "\n" + cloud.Note)}\nThe key is saved in {CredentialsPath}, readable only by you. It is never written to settings.json.");
        string? previous = Credentials.Read(CredentialsPath, entry.Id);
        bool keyChanged = false;
        while (true)
        {
            var key = (await ui.AskSecretAsync($"Paste your {cloud.Name} API key. Empty skips.", ct))?.Trim();
            if (string.IsNullOrEmpty(key))
            {
                if (keyChanged)
                {
                    Credentials.Save(CredentialsPath, entry.Id!, previous);
                }
                return null;
            }

            keyChanged = true;
            Secrets.Add(key);
            Credentials.Save(CredentialsPath, entry.Id!, key);
            ui.ShowInfo($"Testing {cloud.Name}…");
            (List<string> Models, string? Type, string? Problem) result;
            try
            {
                result = await TestAsync(entry, TestTimeout, ct);
            }
            catch (OperationCanceledException)
            {
                Credentials.Save(CredentialsPath, entry.Id!, previous);
                throw;
            }
            if (result.Models.Count > 0)
            {
                ui.ShowInfo($"{cloud.Name} works, {Count(result.Models.Count)}. Key saved.");
                _models[entry] = result.Models;
                return entry;
            }
            Credentials.Save(CredentialsPath, entry.Id!, previous);
            ui.ShowWarning($"{cloud.Name} did not accept the key: {result.Problem}{(previous is null ? "" : " The previous key is kept.")}");
        }
    }

    private async Task PickModelAsync(List<Backends> added, CancellationToken ct)
    {
        var all = added.SelectMany(b => _models.GetValueOrDefault(b) ?? []).Distinct().ToList();
        if (all.Count == 1)
        {
            settings.AppState.ActiveModel = all[0];
            ui.ShowInfo($"Model: {all[0]}");
            return;
        }

        var shown = all;
        string intro = "Pick the model to use.";
        while (shown.Count > 0)
        {
            var listed = shown.Take(MaxListedModels).Select((m, i) => $"{i + 1}. {m}");
            var more = shown.Count > MaxListedModels ? $"\n…and {shown.Count - MaxListedModels} more. Type part of a name to filter." : "";
            var answer = (await ui.AskAsync($"{intro}\n{string.Join("\n", listed)}{more}\nType a number or part of a name. Empty keeps {settings.AppState.ActiveModel ?? "no model"}.", ct))?.Trim();
            if (string.IsNullOrEmpty(answer))
            {
                return;
            }
            if (int.TryParse(answer, out int number) && number >= 1 && number <= Math.Min(shown.Count, MaxListedModels))
            {
                settings.AppState.ActiveModel = shown[number - 1];
                ui.ShowInfo($"Model: {shown[number - 1]}");
                return;
            }

            var matches = all.Where(m => m.Contains(answer, StringComparison.OrdinalIgnoreCase)).ToList();
            if (matches.Count == 1)
            {
                settings.AppState.ActiveModel = matches[0];
                ui.ShowInfo($"Model: {matches[0]}");
                return;
            }
            intro = matches.Count == 0 ? $"No model matches '{answer}'." : $"Models with '{answer}':";
            shown = matches.Count == 0 ? all : matches;
        }
    }

    private async Task<(List<string> Models, string? Type, string? Problem)> TestAsync(Backends entry, TimeSpan timeout, CancellationToken ct)
    {
        var probe = new HarnessSettings { UserSettings = new UserSettings { Backends = [entry], RequestTimeout = settings.UserSettings.RequestTimeout } };
        var catalog = new ModelCatalog(probe, CreateClient) { DetectionTimeout = timeout, CredentialsPath = CredentialsPath };
        try
        {
            var warnings = await catalog.LoadAsync(ct);
            var models = catalog.Models.Where(m => m.Backend is not null).Select(m => m.Id).ToList();
            if (models.Count > 0)
            {
                return (models, catalog.Backends[0].Inference.Type.ToString(), null);
            }
            return ([], null, warnings.Count > 0 ? string.Join(" ", warnings.Select(w => w.Message)) : "it answered, but listed no models.");
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return ([], null, Secrets.Hide(e.Message));
        }
        finally
        {
            foreach (var backend in catalog.Backends)
            {
                backend.HttpClient.Dispose();
            }
        }
    }

    private Backends LocalEntry(string endpoint)
    {
        if (Find(endpoint) is { } existing)
        {
            return existing with { };
        }

        var backends = settings.UserSettings.Backends ?? [];
        string id = Local;
        if (backends.Any(b => id.Equals(b.Id, StringComparison.OrdinalIgnoreCase)))
        {
            id = $"{Local}-{new Uri(endpoint).Port}";
        }
        int suffix = 2;
        string baseId = id;
        while (backends.Any(b => id.Equals(b.Id, StringComparison.OrdinalIgnoreCase)))
        {
            id = $"{baseId}-{suffix++}";
        }
        return new Backends { Id = id, Endpoint = endpoint };
    }

    private Backends? Find(string endpoint)
    {
        return settings.UserSettings.Backends?.Find(b => SameEndpoint(b.Endpoint, endpoint));
    }

    private void Upsert(Backends backend)
    {
        var backends = settings.UserSettings.Backends ??= [];
        backends.RemoveAll(b => SameEndpoint(b.Endpoint, backend.Endpoint) || (b.Id ?? "").Equals(backend.Id, StringComparison.OrdinalIgnoreCase));
        backends.Add(backend);
    }

    private static bool SameEndpoint(string? a, string? b)
    {
        return a is not null && b is not null && a.TrimEnd('/').Equals(b.TrimEnd('/'), StringComparison.OrdinalIgnoreCase);
    }

    public static string? NormalizeAddress(string? text)
    {
        var trimmed = text?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return null;
        }
        if (!trimmed.Contains("://"))
        {
            trimmed = "http://" + trimmed;
        }
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") || string.IsNullOrEmpty(uri.Host))
        {
            return null;
        }
        var result = uri.GetLeftPart(UriPartial.Path);
        return result.EndsWith('/') ? result : result + "/";
    }

    private static string Count(int models)
    {
        return models == 1 ? "1 model" : $"{models} models";
    }

    private static bool IsYes(string? answer)
    {
        return answer?.Trim().ToLowerInvariant() is "y" or "yes";
    }
}
