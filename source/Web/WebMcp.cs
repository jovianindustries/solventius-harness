using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

using SolventiusHarness.Core;
using SolventiusHarness.Mcp;

namespace SolventiusHarness.Web;

public static partial class WebMcp
{
    private static readonly TimeSpan TestLimit = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan ApplyWait = TimeSpan.FromSeconds(15);

    public static string AddState(string settingsJson, McpManager? mcp)
    {
        if (mcp is null || JsonNode.Parse(settingsJson) is not JsonObject root)
        {
            return settingsJson;
        }
        root["mcp"] = State(mcp);
        return root.ToJsonString();
    }

    public static JsonObject State(McpManager mcp)
    {
        var servers = new JsonArray();
        foreach (var server in mcp.Servers)
        {
            var config = server.Config;
            string? tokenVar = TokenVariable(config);
            servers.Add((JsonNode)new JsonObject
            {
                ["name"] = server.Name,
                ["kind"] = string.IsNullOrWhiteSpace(config.Url) ? "command" : "url",
                ["url"] = config.Url ?? "",
                ["command"] = McpManager.JoinCommandLine(config.Command, config.Args),
                ["status"] = server.Status.ToString().ToLowerInvariant(),
                ["error"] = server.Error ?? "",
                ["info"] = server.ServerInfo ?? "",
                ["tools"] = server.Tools.Count,
                ["tool_names"] = new JsonArray([.. server.AllToolNames.Select(t => (JsonNode)t)]),
                ["enabled_tools"] = config.EnabledTools is { Count: > 0 } list ? new JsonArray([.. list.Select(t => (JsonNode)t)]) : null,
                ["read_only"] = config.ReadOnly,
                ["disabled"] = config.Disabled,
                ["token_var"] = tokenVar ?? "",
                ["token_header"] = config.Headers?.FirstOrDefault(h => h.Value.Contains("${")).Key ?? "",
            });
        }
        return new JsonObject { ["servers"] = servers, ["tool_count"] = mcp.Tools.Count, ["many_tools"] = McpManager.ManyTools };
    }

    public static string? TokenVariable(McpServerConfig config)
    {
        foreach (var value in (config.Headers?.Values.AsEnumerable() ?? []).Concat(config.Env?.Values.AsEnumerable() ?? []))
        {
            var match = VariablePattern().Match(value);
            if (match.Success)
            {
                return match.Groups[1].Value;
            }
        }
        return null;
    }

    public static (int Status, string Json) Post(McpManager? mcp, JsonElement body, Func<string?> save, string credentialsPath)
    {
        return PostAsync(mcp, body, save, credentialsPath, CancellationToken.None).GetAwaiter().GetResult();
    }

    public static Task<(int Status, string Json)> PostAsync(McpManager? mcp, JsonElement body, Func<string?> save, string credentialsPath, CancellationToken ct = default)
    {
        if (mcp is null)
        {
            return Task.FromResult((400, Error("MCP is not available in this session.")));
        }
        string action = Text(body, "action");
        return action switch
        {
            "test" => TestAsync(mcp, body, ct),
            "save" => SaveServerAsync(mcp, body, save, credentialsPath, ct),
            "remove" => RemoveAsync(mcp, body, save, ct),
            "retry" => RetryAsync(mcp, body, ct),
            _ => Task.FromResult((400, Error($"Unknown action '{action}'.")))
        };
    }

    private static async Task<(int, string)> TestAsync(McpManager mcp, JsonElement body, CancellationToken ct)
    {
        var (config, name, problem, secret, secretName) = Read(mcp, body);
        if (problem != null)
        {
            return (400, Error(problem));
        }
        Dictionary<string, string>? overrides = null;
        if (secret != null && secretName != null)
        {
            Secrets.Add(secret);
            overrides = new Dictionary<string, string> { [secretName] = secret };
        }
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TestLimit);
        try
        {
            var (ok, message, tools) = await mcp.TestAsync(name!, config!, cts.Token, overrides);
            return (200, new JsonObject
            {
                ["ok"] = ok,
                ["message"] = message,
                ["tools"] = new JsonArray([.. tools.Select(t => (JsonNode)t)])
            }.ToJsonString());
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return (200, new JsonObject { ["ok"] = false, ["message"] = $"No answer within {TestLimit.TotalSeconds:0} s.", ["tools"] = new JsonArray() }.ToJsonString());
        }
    }

    private static async Task<(int, string)> SaveServerAsync(McpManager mcp, JsonElement body, Func<string?> save, string credentialsPath, CancellationToken ct)
    {
        var (config, name, problem, secret, secretName) = Read(mcp, body);
        if (problem != null)
        {
            return (400, Error(problem));
        }
        string original = Text(body, "original");
        if (original.Length == 0 || !original.Equals(name, StringComparison.OrdinalIgnoreCase))
        {
            if (mcp.FindKey(name!) != null)
            {
                return (400, Error($"A server called {name} exists. Pick another name."));
            }
        }
        if (secret != null && secretName != null)
        {
            try
            {
                Credentials.Save(credentialsPath, secretName, secret);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return (500, Error($"Could not save token: {e.Message}"));
            }
        }
        List<KeyValuePair<string, McpServerConfig>>? snapshot = null;
        mcp.EditSettings(servers =>
        {
            snapshot = [.. servers];
            var old = original.Length > 0 ? servers.Keys.FirstOrDefault(k => k.Equals(original, StringComparison.OrdinalIgnoreCase)) : null;
            if (old is null)
            {
                servers[name!] = config!;
                return;
            }
            var entries = servers.ToList();
            servers.Clear();
            foreach (var (key, value) in entries)
            {
                if (key == old)
                {
                    servers[name!] = config!;
                }
                else
                {
                    servers[key] = value;
                }
            }
        });
        if (save() is { } error)
        {
            if (snapshot != null)
            {
                mcp.EditSettings(servers =>
                {
                    servers.Clear();
                    foreach (var (key, value) in snapshot)
                    {
                        servers[key] = value;
                    }
                });
            }
            return (500, Error(error));
        }
        await ApplyBestEffortAsync(mcp, ct);
        return (200, "{\"ok\":true}");
    }

    private static async Task<(int, string)> RemoveAsync(McpManager mcp, JsonElement body, Func<string?> save, CancellationToken ct)
    {
        if (mcp.FindKey(Text(body, "name")) is not { } key)
        {
            return (400, Error("No such server."));
        }
        List<KeyValuePair<string, McpServerConfig>>? snapshot = null;
        mcp.EditSettings(servers =>
        {
            snapshot = [.. servers];
            servers.Remove(key);
        });
        if (save() is { } error)
        {
            if (snapshot != null)
            {
                mcp.EditSettings(servers =>
                {
                    servers.Clear();
                    foreach (var (k, value) in snapshot)
                    {
                        servers[k] = value;
                    }
                });
            }
            return (500, Error(error));
        }
        await ApplyBestEffortAsync(mcp, ct);
        return (200, "{\"ok\":true}");
    }

    private static async Task ApplyBestEffortAsync(McpManager mcp, CancellationToken ct)
    {
        try
        {
            await mcp.ApplySettingsAsync(CancellationToken.None).WaitAsync(ApplyWait, ct);
        }
        catch (TimeoutException)
        {
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
    }

    private static async Task<(int, string)> RetryAsync(McpManager mcp, JsonElement body, CancellationToken ct)
    {
        string message;
        try
        {
            message = await mcp.RetryAsync(Text(body, "name"), CancellationToken.None).WaitAsync(TestLimit, ct);
        }
        catch (TimeoutException)
        {
            message = "Still connecting. Look again in a moment.";
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            message = "Still connecting. Look again in a moment.";
        }
        return (200, new JsonObject { ["ok"] = true, ["message"] = message }.ToJsonString());
    }

    private static (McpServerConfig? Config, string? Name, string? Problem, string? Secret, string? SecretName) Read(McpManager mcp, JsonElement body)
    {
        string name = Text(body, "name").Trim();
        if (McpManager.CheckName(name) is { } badName)
        {
            return (null, null, badName, null, null);
        }
        McpServerConfig? existing = null;
        string originalName = Text(body, "original");
        if (originalName.Length > 0)
        {
            mcp.EditSettings(servers =>
            {
                if (servers.Keys.FirstOrDefault(k => k.Equals(originalName, StringComparison.OrdinalIgnoreCase)) is { } k)
                {
                    existing = servers[k];
                }
            });
        }
        var config = existing is null ? new McpServerConfig() : existing with { };
        if (Text(body, "kind") == "url")
        {
            if (McpWizard.NormalizeUrl(Text(body, "url")) is not { } url)
            {
                return (null, null, "Type the address, for example http://localhost:3845/mcp.", null, null);
            }
            config.Url = url;
            config.Command = null;
            config.Args = null;
        }
        else
        {
            var parts = McpManager.SplitCommandLine(Text(body, "command"));
            if (parts.Count == 0)
            {
                return (null, null, "Type the command that starts the server.", null, null);
            }
            config.Command = parts[0];
            config.Args = parts.Count > 1 ? parts[1..] : null;
            config.Url = null;
        }
        config.ReadOnly = Bool(body, "read_only");
        config.Disabled = Bool(body, "disabled");
        config.EnabledTools = body.TryGetProperty("enabled_tools", out var tools) && tools.ValueKind == JsonValueKind.Array
            ? [.. tools.EnumerateArray().Where(t => t.ValueKind == JsonValueKind.String).Select(t => t.GetString()!)]
            : null;
        if (config.EnabledTools is { Count: 0 })
        {
            config.EnabledTools = null;
        }
        string tokenVar = Text(body, "token_var").Trim();
        string secret = Text(body, "token_value").Trim();
        if (tokenVar.Length > 0)
        {
            if (!VariableName().IsMatch(tokenVar))
            {
                return (null, null, $"'{tokenVar}' is not a variable name (letters, digits and _).", null, null);
            }
            string placeholder = $"${{{tokenVar}}}";
            if (config.Url != null)
            {
                string header = Text(body, "token_header").Trim();
                if (header.Length > 0 && !HeaderName().IsMatch(header))
                {
                    return (null, null, $"'{header}' is not a valid HTTP header name.", null, null);
                }
                bool bearer = header.Length == 0 || header.Equals("Authorization", StringComparison.OrdinalIgnoreCase);
                var headers = config.Headers?.Where(h => !h.Value.Contains("${")).ToDictionary(h => h.Key, h => h.Value) ?? [];
                headers[bearer ? "Authorization" : header] = bearer ? $"Bearer {placeholder}" : placeholder;
                config.Headers = headers;
                config.Env = null;
            }
            else
            {
                var env = config.Env?.Where(e => !e.Value.Contains("${")).ToDictionary(e => e.Key, e => e.Value) ?? [];
                env[tokenVar] = placeholder;
                config.Env = env;
                config.Headers = null;
            }
        }
        else if (TokenVariable(config) != null)
        {
            config.Headers = config.Headers?.Where(h => !h.Value.Contains("${")).ToDictionary(h => h.Key, h => h.Value) is { Count: > 0 } keptHeaders ? keptHeaders : null;
            config.Env = config.Env?.Where(e => !e.Value.Contains("${")).ToDictionary(e => e.Key, e => e.Value) is { Count: > 0 } kept ? kept : null;
        }
        return (config, name, null, secret.Length > 0 && tokenVar.Length > 0 ? secret : null, tokenVar.Length > 0 ? tokenVar : null);
    }

    private static string Text(JsonElement body, string name)
    {
        return body.ValueKind == JsonValueKind.Object && body.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";
    }

    private static bool Bool(JsonElement body, string name)
    {
        return body.ValueKind == JsonValueKind.Object && body.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;
    }

    private static string Error(string message)
    {
        return new JsonObject { ["error"] = message }.ToJsonString();
    }

    [GeneratedRegex(@"\$\{([A-Za-z_][A-Za-z0-9_]*)\}")]
    private static partial Regex VariablePattern();

    [GeneratedRegex("^[A-Za-z_][A-Za-z0-9_]*$")]
    private static partial Regex VariableName();

    [GeneratedRegex("^[!#$%&'*+\\-.^_`|~0-9A-Za-z]+$")]
    private static partial Regex HeaderName();
}
