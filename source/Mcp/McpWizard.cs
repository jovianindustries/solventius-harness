using SolventiusHarness.Backend;
using SolventiusHarness.Core;
using SolventiusHarness.UI;

namespace SolventiusHarness.Mcp;

public sealed class McpWizard(McpManager mcp, IUserInterface ui)
{
    public const int MaxPickList = 60;

    public string CredentialsPath { get; init; } = Credentials.DefaultPath;
    public Func<string, string?> ReadEnvironment { get; init; } = BackendProvider.ReadEnvironment;

    private static readonly (string Label, string Description)[] KindChoices =
    [
        ("An app on this computer", "An app with a built-in MCP server (Unity, Figma, Blender…). You need its address, for example http://localhost:3845/mcp"),
        ("A program solv starts", "For example npx -y @playwright/mcp@latest (needs Node or Python on this computer)")
    ];

    private static readonly (string Label, string Description)[] TokenChoices =
    [
        ("No token", "Most apps on this computer need none"),
        ("It needs a token or API key", "Saved in .solv/.credentials, never in settings.json")
    ];

    private static readonly (string Label, string Description)[] RiskChoices =
    [
        ("Its tools can change things", "solv asks before each call in Manual and Edit mode (recommended)"),
        ("Its tools only read", "Never asks. Plan mode allows them too")
    ];

    public async Task<string?> RunAsync(CancellationToken ct)
    {
        var kind = Choice(await ui.AskChoiceAsync("What do you want to connect?", KindChoices, false, ct), KindChoices);
        if (kind < 0)
        {
            return Stopped();
        }
        bool http = kind == 0;
        var config = new McpServerConfig();
        string suggestion;
        if (http)
        {
            if (await AskUrlAsync(ct) is not { } url)
            {
                return Stopped();
            }
            config.Url = url;
            suggestion = SuggestName(new Uri(url).Host == "localhost" || new Uri(url).Host == "127.0.0.1" ? $"app-{new Uri(url).Port}" : new Uri(url).Host.Split('.')[0]);
        }
        else
        {
            var line = (await ui.AskAsync("The command that starts the server, with its arguments.\nFor example: npx -y @playwright/mcp@latest\nEmpty stops.", ct))?.Trim();
            var parts = McpManager.SplitCommandLine(line ?? "");
            if (parts.Count == 0)
            {
                return Stopped();
            }
            config.Command = parts[0];
            config.Args = parts.Count > 1 ? parts[1..] : null;
            suggestion = SuggestName(CommandName(parts));
        }

        if (await AskNameAsync(suggestion, ct) is not { } name)
        {
            return Stopped();
        }

        string? secretName = null;
        string? secretValue = null;
        var token = Choice(await ui.AskChoiceAsync("Does the server need a token or API key?", TokenChoices, false, ct), TokenChoices);
        if (token < 0)
        {
            return Stopped();
        }
        if (token == 1)
        {
            string fallback = $"MCP_{name.ToUpperInvariant().Replace('-', '_')}_TOKEN";
            var typed = (await ui.AskAsync($"Name of the environment variable that holds it. Empty = {fallback}.", ct))?.Trim();
            if (typed is null)
            {
                return Stopped();
            }
            secretName = typed.Length == 0 ? fallback : typed;
            if (!System.Text.RegularExpressions.Regex.IsMatch(secretName, "^[A-Za-z_][A-Za-z0-9_]*$"))
            {
                ui.ShowError($"'{secretName}' is not a variable name (letters, digits and _).");
                return Stopped();
            }
            if (!string.IsNullOrEmpty(ReadEnvironment(secretName)))
            {
                ui.ShowInfo($"{secretName} is set in your environment. solv uses it.");
            }
            else
            {
                secretValue = (await ui.AskSecretAsync($"Paste the token. solv saves it in .solv/.credentials as {secretName}. Empty stops.", ct))?.Trim();
                if (string.IsNullOrEmpty(secretValue))
                {
                    return Stopped();
                }
                Secrets.Add(secretValue);
            }
            if (http)
            {
                var header = (await ui.AskAsync("Header for the token. Empty = Authorization (sent as \"Bearer <token>\").", ct))?.Trim();
                if (header is null)
                {
                    return Stopped();
                }
                config.Headers = header.Length == 0 || header.Equals("Authorization", StringComparison.OrdinalIgnoreCase)
                    ? new() { ["Authorization"] = $"Bearer ${{{secretName}}}" }
                    : new() { [header] = $"${{{secretName}}}" };
            }
            else
            {
                config.Env = new() { [secretName] = $"${{{secretName}}}" };
            }
        }

        ui.ShowInfo($"Testing {McpManager.TargetOf(config)}…");
        var (ok, message, tools) = await mcp.TestAsync(name, WithSecret(config, secretName, secretValue), ct);
        if (ok)
        {
            ui.ShowInfo(message);
        }
        else
        {
            ui.ShowWarning(message);
            if (!IsYes(await ui.AskAsync("Save it anyway? solv tries again at the next start and with /mcp retry. [y/N]", ct)))
            {
                return Stopped();
            }
        }

        if (ok && tools.Count > 0)
        {
            if (await AskToolsAsync(tools, ct) is not { } chosen)
            {
                return Stopped();
            }
            config.EnabledTools = chosen.Count == tools.Count ? null : chosen;
        }

        var risk = Choice(await ui.AskChoiceAsync("Can its tools change things (files, scenes, designs)?", RiskChoices, false, ct), RiskChoices);
        if (risk < 0)
        {
            return Stopped();
        }
        config.ReadOnly = risk == 1;

        string tools_ = config.EnabledTools is { } list ? $"{list.Count} of {tools.Count} tools" : ok ? $"all {tools.Count} tools" : "all tools";
        string summary = $"{name}: {McpManager.TargetOf(config)}\n{tools_}, {(config.ReadOnly ? "read-only (never asks)" : "asks before each call in Manual and Edit mode")}{(secretName is null ? "" : $", token from {secretName}")}";
        if (!IsYes(await ui.AskAsync($"{summary}\nSave? [Y/n]", ct), true))
        {
            return Stopped();
        }
        if (secretValue != null && secretName != null)
        {
            Credentials.Save(CredentialsPath, secretName, secretValue);
        }
        mcp.EditSettings(servers =>
        {
            if (servers.Keys.FirstOrDefault(k => k.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } key)
            {
                servers.Remove(key);
            }
            servers[name] = config;
        });
        return name;
    }

    private async Task<string?> AskUrlAsync(CancellationToken ct)
    {
        var typed = await ui.AskAsync("The address of the app's MCP server (in the app's settings or docs).\nFor example http://localhost:3845/mcp\nEmpty stops.", ct);
        while (true)
        {
            if (string.IsNullOrWhiteSpace(typed))
            {
                return null;
            }
            if (NormalizeUrl(typed) is { } url)
            {
                return url;
            }
            typed = await ui.AskAsync($"'{typed.Trim()}' is not an address. Type it again, for example http://localhost:3845/mcp. Empty stops.", ct);
        }
    }

    public static string? NormalizeUrl(string text)
    {
        text = text.Trim();
        if (!text.Contains("://"))
        {
            text = "http://" + text;
        }
        return Uri.TryCreate(text, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" && uri.Host.Length > 0 ? uri.ToString() : null;
    }

    private async Task<string?> AskNameAsync(string suggestion, CancellationToken ct)
    {
        var typed = await ui.AskAsync($"A short name for it (letters, digits, - and _). The model sees it in the tool names. Empty = {suggestion}.", ct);
        while (true)
        {
            if (typed is null)
            {
                return null;
            }
            string name = typed.Trim().Length == 0 ? suggestion : typed.Trim();
            if (McpManager.CheckName(name) is { } problem)
            {
                typed = await ui.AskAsync($"{problem} Type another name. Empty = {suggestion}.", ct);
                continue;
            }
            if (mcp.FindKey(name) != null)
            {
                var answer = await ui.AskAsync($"A server called {name} exists. Replace it? [y/N] (or type another name)", ct);
                if (answer is null)
                {
                    return null;
                }
                if (IsYes(answer))
                {
                    return name;
                }
                typed = answer.Trim().Length == 0 || answer.Trim().Equals("n", StringComparison.OrdinalIgnoreCase) || answer.Trim().Equals("no", StringComparison.OrdinalIgnoreCase) ? "" : answer;
                if (typed.Length == 0)
                {
                    typed = await ui.AskAsync("Type another name.", ct);
                }
                continue;
            }
            return name;
        }
    }

    private async Task<List<string>?> AskToolsAsync(IReadOnlyList<string> tools, CancellationToken ct)
    {
        string many = tools.Count > McpManager.ManyTools ? $" Small models choose badly from many tools; keep the ones you need." : "";
        (string Label, string Description)[] choices =
        [
            ($"All {tools.Count} tools", ""),
            ("Pick the tools", tools.Count > MaxPickList ? $"Type their names; the first {MaxPickList} are listed" : "")
        ];
        var mode = Choice(await ui.AskChoiceAsync($"Which tools may the model use?{many}", choices, false, ct), choices);
        if (mode < 0)
        {
            return null;
        }
        if (mode == 0)
        {
            return [.. tools];
        }
        var options = tools.Take(MaxPickList).Select(t => (t, "")).ToList();
        var answer = await ui.AskChoiceAsync("Pick the tools (numbers like 1,3,4, or names).", options, true, ct);
        if (string.IsNullOrWhiteSpace(answer))
        {
            return null;
        }
        var chosen = new List<string>();
        foreach (var part in answer.Split([',', ' ', ';'], StringSplitOptions.RemoveEmptyEntries))
        {
            string? tool = int.TryParse(part, out int number) && number >= 1 && number <= options.Count
                ? options[number - 1].Item1
                : tools.FirstOrDefault(t => t.Equals(part, StringComparison.OrdinalIgnoreCase));
            if (tool != null && !chosen.Contains(tool))
            {
                chosen.Add(tool);
            }
        }
        if (chosen.Count == 0)
        {
            ui.ShowWarning("None of those are tools of this server.");
            return null;
        }
        return chosen;
    }

    private static McpServerConfig WithSecret(McpServerConfig config, string? name, string? value)
    {
        if (name is null || value is null)
        {
            return config;
        }
        string pattern = $"${{{name}}}";
        return config with
        {
            Headers = config.Headers?.ToDictionary(h => h.Key, h => h.Value.Replace(pattern, value)),
            Env = config.Env?.ToDictionary(e => e.Key, e => e.Value.Replace(pattern, value))
        };
    }

    public static int Choice(string? answer, IReadOnlyList<(string Label, string Description)> options)
    {
        answer = answer?.Trim();
        if (string.IsNullOrEmpty(answer))
        {
            return -1;
        }
        if (int.TryParse(answer, out int number) && number >= 1 && number <= options.Count)
        {
            return number - 1;
        }
        for (int i = 0; i < options.Count; i++)
        {
            if (options[i].Label.Equals(answer, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }
        return -1;
    }

    private static string CommandName(List<string> parts)
    {
        string first = Path.GetFileNameWithoutExtension(parts[0]);
        if (first is not ("npx" or "uvx" or "pnpm" or "bunx" or "docker" or "node" or "python" or "python3" or "uv" or "dnx"))
        {
            return first;
        }
        string package = parts.Skip(1).FirstOrDefault(p => !p.StartsWith('-')) ?? first;
        package = package.TrimStart('@');
        int at = package.IndexOf('@');
        if (at > 0)
        {
            package = package[..at];
        }
        var pieces = package.Split('/', StringSplitOptions.RemoveEmptyEntries);
        string name = pieces.Length > 0 ? CleanPackage(pieces[^1]) : "";
        if (name.Length == 0 && pieces.Length > 1)
        {
            name = CleanPackage(pieces[^2]);
        }
        return name.Length == 0 ? first : name;
    }

    private static string CleanPackage(string piece)
    {
        string name = Path.GetFileNameWithoutExtension(piece).ToLowerInvariant();
        foreach (var prefix in new[] { "mcp-server-", "server-mcp-", "mcp-", "server-" })
        {
            if (name.StartsWith(prefix, StringComparison.Ordinal))
            {
                name = name[prefix.Length..];
                break;
            }
        }
        foreach (var suffix in new[] { "-mcp-server", "-server-mcp", "-mcp", "-server" })
        {
            if (name.EndsWith(suffix, StringComparison.Ordinal))
            {
                name = name[..^suffix.Length];
                break;
            }
        }
        return name is "mcp" or "server" ? "" : name;
    }

    public static string SuggestName(string raw)
    {
        var name = new string([.. raw.Select(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' ? char.ToLowerInvariant(c) : '-')]).Trim('-');
        if (name.Length > 30)
        {
            name = name[..30].Trim('-');
        }
        return name.Length == 0 ? "server" : name;
    }

    private static bool IsYes(string? answer, bool emptyIsYes = false)
    {
        var text = answer?.Trim().ToLowerInvariant();
        return text is "y" or "yes" or "da" || emptyIsYes && text == "";
    }

    private string? Stopped()
    {
        ui.ShowInfo("MCP setup stopped. Nothing was saved.");
        return null;
    }
}
