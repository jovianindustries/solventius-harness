using System.Collections.Concurrent;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

using SolventiusHarness.Backend;
using SolventiusHarness.Core;
using SolventiusHarness.Logger;

namespace SolventiusHarness.Mcp;

public enum McpStatus
{
    Off,
    Connecting,
    Connected,
    Failed
}

public sealed class McpServerState(string name, McpServerConfig config)
{
    public string Name { get; } = name;
    public McpServerConfig Config { get; internal set; } = config;
    public McpStatus Status { get; internal set; } = config.Disabled ? McpStatus.Off : McpStatus.Connecting;
    public string? Error { get; internal set; }
    public string? ServerInfo { get; internal set; }
    public IReadOnlyList<McpTool> Tools { get; internal set; } = [];
    public IReadOnlyList<string> AllToolNames { get; internal set; } = [];
    internal McpClient? Client { get; set; }
    internal bool Dirty { get; set; }
    internal SemaphoreSlim Gate { get; } = new(1, 1);
    internal CancellationTokenSource? Stop { get; set; }
    public string Target => McpManager.TargetOf(Config);
}

public sealed partial class McpManager : IAsyncDisposable
{
    public const int ManyTools = 20;
    public static readonly TimeSpan StartWait = TimeSpan.FromSeconds(10);

    private readonly UserSettings _settings;
    private readonly ILogger? _log;
    private readonly Func<string> _workingDirectory;
    private readonly HttpClient _http = new(new SocketsHttpHandler { AllowAutoRedirect = false }) { Timeout = Timeout.InfiniteTimeSpan };
    private readonly Lock _lock = new();
    private readonly List<McpServerState> _servers = [];
    private readonly ConcurrentQueue<string> _notices = new();
    private IReadOnlyList<McpTool> _tools = [];
    private int _version;
    private volatile bool _disposed;

    public McpManager(UserSettings settings, ILogger? log = null, Func<string>? workingDirectory = null)
    {
        _settings = settings;
        _log = log;
        _workingDirectory = workingDirectory ?? (() => Environment.CurrentDirectory);
        SyncServers();
    }

    public Func<McpServerState, IMcpTransport>? TransportFactory { get; init; }
    public string CredentialsPath { get; init; } = Credentials.DefaultPath;
    public Func<IEnumerable<string>> HiddenVariables { get; init; } = () => Secrets.KnownKeyVariables;
    public TimeSpan CommandWait { get; init; } = StartWait;

    public IReadOnlyList<McpTool> Tools => Volatile.Read(ref _tools);
    public int Version => Volatile.Read(ref _version);

    public IReadOnlyList<McpServerState> Servers
    {
        get
        {
            lock (_lock)
            {
                return [.. _servers];
            }
        }
    }

    public McpServerState? Find(string name)
    {
        lock (_lock)
        {
            return _servers.FirstOrDefault(s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        }
    }

    public void EditSettings(Action<Dictionary<string, McpServerConfig>> edit)
    {
        lock (_lock)
        {
            edit(_settings.McpServers);
        }
    }

    public string? FindKey(string name)
    {
        lock (_lock)
        {
            return _settings.McpServers.Keys.FirstOrDefault(k => k.Equals(name, StringComparison.OrdinalIgnoreCase));
        }
    }

    public IReadOnlyList<string> TakeNotices()
    {
        var notices = new List<string>();
        while (_notices.TryDequeue(out var notice))
        {
            notices.Add(notice);
        }
        return notices;
    }

    public void Notify(string notice)
    {
        _notices.Enqueue(notice);
    }

    public async Task<List<string>> StartAsync(TimeSpan wait, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var warnings = new List<string>();
        SyncServers();
        var targets = Servers.Where(s => !s.Config.Disabled).ToList();
        if (targets.Count == 0)
        {
            return warnings;
        }
        var tasks = targets.Select(s => (Server: s, Task: ConnectAsync(s, null, ct))).ToList();
        var all = Task.WhenAll(tasks.Select(t => t.Task));
        await Task.WhenAny(all, Task.Delay(wait, ct));
        if (ct.IsCancellationRequested)
        {
            await Task.WhenAny(all, Task.Delay(TimeSpan.FromSeconds(2)));
            ct.ThrowIfCancellationRequested();
        }
        foreach (var (server, task) in tasks)
        {
            if (!task.IsCompleted)
            {
                warnings.Add($"MCP server {server.Name} is still connecting. Its tools come with your next message when it is ready.");
                _ = task.ContinueWith(t =>
                {
                    if (t.IsCompletedSuccessfully && t.Result is { } error)
                    {
                        _notices.Enqueue(error);
                    }
                    else if (t.IsCompletedSuccessfully && server.Status == McpStatus.Connected)
                    {
                        _notices.Enqueue($"MCP server {server.Name} connected: {server.Tools.Count} tool(s).");
                    }
                }, TaskScheduler.Default);
            }
            else if (task.IsCompletedSuccessfully && task.Result is { } error)
            {
                warnings.Add(error);
            }
        }
        if (ManyToolsWarning() is { } many)
        {
            warnings.Add(many);
        }
        return warnings;
    }

    public string? ManyToolsWarning()
    {
        int count = Tools.Count;
        return count > ManyTools
            ? $"MCP servers add {count} tools. Small models choose badly from many tools: keep only the ones you need with enabled_tools (/mcp add, or the MCP tab in the web UI settings)."
            : null;
    }

    public async Task<string?> ConnectAsync(McpServerState server, McpClient? broken, CancellationToken ct)
    {
        await server.Gate.WaitAsync(ct);
        McpClient? client = null;
        CancellationTokenSource? stop = null;
        try
        {
            McpClient? old;
            lock (_lock)
            {
                if (_disposed || !_servers.Contains(server))
                {
                    return null;
                }
                if (server.Client is { IsOpen: true } current && current != broken && !server.Dirty)
                {
                    return null;
                }
                old = server.Client;
                server.Client = null;
                server.Dirty = false;
            }
            if (old != null)
            {
                await old.DisposeAsync();
            }
            if (server.Config.Disabled)
            {
                server.Status = McpStatus.Off;
                server.Error = null;
                server.Tools = [];
                server.AllToolNames = [];
                UpdateTools();
                return null;
            }
            stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
            lock (_lock)
            {
                if (_disposed || !_servers.Contains(server))
                {
                    return null;
                }
                server.Status = McpStatus.Connecting;
                server.Stop = stop;
            }
            var limit = TimeoutOf(server.Config);
            client = new McpClient(CreateTransport(server), limit);
            using var timer = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
            timer.CancelAfter(limit);
            await client.InitializeAsync(timer.Token);
            var definitions = await client.ListToolsAsync(timer.Token);
            var tools = BuildTools(server, definitions);
            bool attached;
            lock (_lock)
            {
                attached = !_disposed && _servers.Contains(server) && !server.Dirty && !server.Config.Disabled;
                if (attached)
                {
                    server.Client = client;
                    client = null;
                    server.ServerInfo = server.Client.ServerName is { } info ? $"{info} {server.Client.ServerVersion}".Trim() : null;
                    server.AllToolNames = [.. definitions.Select(d => JsonRpc.Text(d["name"])!)];
                    server.Tools = tools;
                    server.Status = McpStatus.Connected;
                    server.Error = null;
                }
            }
            if (!attached)
            {
                await client!.DisposeAsync();
                client = null;
                return null;
            }
            _log?.LogInfo($"MCP server {server.Name} connected ({server.ServerInfo ?? "no name"}, protocol {server.Client!.ProtocolVersion}): {server.AllToolNames.Count} tool(s), {server.Tools.Count} enabled");
            UpdateTools();
            return null;
        }
        catch (OperationCanceledException) when (stop is { IsCancellationRequested: true } && !ct.IsCancellationRequested)
        {
            _log?.LogInfo($"MCP server {server.Name}: connecting stopped, its settings changed");
            return null;
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            server.Status = McpStatus.Failed;
            server.Error = Friendly(server, e);
            _log?.LogInfo(server.Error);
            UpdateTools();
            return server.Error;
        }
        finally
        {
            try
            {
                if (client != null)
                {
                    await client.DisposeAsync();
                }
            }
            finally
            {
                if (stop != null)
                {
                    lock (_lock)
                    {
                        if (server.Stop == stop)
                        {
                            server.Stop = null;
                        }
                    }
                    stop.Dispose();
                }
                server.Gate.Release();
            }
        }
    }

    private static void StopConnecting(List<CancellationTokenSource> stops)
    {
        foreach (var stop in stops)
        {
            try
            {
                stop.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        }
    }

    public async Task<string> CallToolAsync(string serverName, string tool, JsonObject arguments, int maxChars, CancellationToken ct, List<ImagePart>? images = null)
    {
        if (Find(serverName) is not { } server)
        {
            return $"error: the MCP server {serverName} was removed. Do not call its tools again.";
        }
        if (server.Config.Disabled)
        {
            return $"error: the user turned the MCP server {serverName} off. Do not call its tools again.";
        }
        McpClient? broken = null;
        for (int attempt = 0; ; attempt++)
        {
            var client = server.Client;
            if (client is null || !client.IsOpen || client == broken)
            {
                _log?.LogInfo($"MCP server {serverName} is not connected; reconnecting for {tool}");
                if (await ConnectAsync(server, client ?? broken, ct) is { } error)
                {
                    return $"error: {error} Tell the user; they can fix it and type /mcp retry.";
                }
                client = server.Client;
                if (client is null)
                {
                    return $"error: the MCP server {serverName} is not connected. Tell the user; they can type /mcp retry.";
                }
            }
            try
            {
                var result = await client.CallToolAsync(tool, arguments, ct);
                if (server.Client == client && server.Status != McpStatus.Connected)
                {
                    server.Status = McpStatus.Connected;
                    server.Error = null;
                }
                return McpResult.Format(result, maxChars, images, McpTool.SafeName(serverName, tool));
            }
            catch (McpTransportException e) when (!e.Delivered && attempt == 0)
            {
                _log?.LogInfo($"MCP server {serverName} lost the connection before {tool} ran ({e.Message}); reconnecting and trying once more");
                MarkBroken(server, client, e);
                broken = client;
            }
            catch (McpTransportException e)
            {
                MarkBroken(server, client, e);
                return e.Delivered
                    ? $"error: the MCP server {serverName} failed during the call: {e.Message}. The action may or may not have happened; check before you call it again."
                    : $"error: the MCP server {serverName} is not reachable: {e.Message}. Tell the user; they can fix it and type /mcp retry.";
            }
            catch (McpException e)
            {
                return $"error: {e.Message}";
            }
        }
    }

    private void MarkBroken(McpServerState server, McpClient client, Exception e)
    {
        if (server.Client != client || client.IsOpen)
        {
            return;
        }
        server.Error = Friendly(server, e);
        server.Status = McpStatus.Failed;
    }

    public async Task<string> RetryAsync(string? name, CancellationToken ct)
    {
        await ApplySettingsAsync(ct);
        var targets = name is null or "" ? Servers.Where(s => !s.Config.Disabled).ToList() : Find(name) is { } one ? [one] : null;
        if (targets is null)
        {
            return $"No MCP server is called {name}. {ServerNames()}";
        }
        if (targets.Count == 0)
        {
            return "No MCP server to connect. Add one with /mcp add.";
        }
        var stops = new List<CancellationTokenSource>();
        lock (_lock)
        {
            foreach (var server in targets)
            {
                server.Dirty = true;
                if (server.Stop is { } stop)
                {
                    stops.Add(stop);
                }
            }
        }
        StopConnecting(stops);
        await Task.WhenAll(targets.Select(s => ConnectAsync(s, null, ct)));
        var text = new StringBuilder();
        foreach (var server in targets)
        {
            text.AppendLine(server.Status == McpStatus.Connected
                ? $"{server.Name}: connected, {server.Tools.Count} tool(s)."
                : $"{server.Name}: {server.Error ?? server.Status.ToString()}");
        }
        if (ManyToolsWarning() is { } many)
        {
            text.AppendLine(many);
        }
        return text.ToString().TrimEnd();
    }

    public async Task ApplySettingsAsync(CancellationToken ct)
    {
        foreach (var client in SyncServers())
        {
            await client.DisposeAsync();
        }
        UpdateTools();
        var dirty = Servers.Where(s => s.Dirty).ToList();
        await Task.WhenAll(dirty.Select(s => ConnectAsync(s, null, ct)));
        UpdateTools();
    }

    public async Task<(bool Ok, string Message, IReadOnlyList<string> Tools)> TestAsync(string name, McpServerConfig config, CancellationToken ct, IReadOnlyDictionary<string, string>? secretOverrides = null)
    {
        var server = new McpServerState(name, config with { Disabled = false });
        McpClient? client = null;
        try
        {
            var limit = TimeoutOf(config);
            client = new McpClient(CreateTransport(server, secretOverrides), limit);
            using var timer = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timer.CancelAfter(limit);
            await client.InitializeAsync(timer.Token);
            var tools = (await client.ListToolsAsync(timer.Token)).Select(d => JsonRpc.Text(d["name"])!).ToList();
            string info = client.ServerName is { } serverName ? $" ({serverName} {client.ServerVersion})".Replace(" )", ")") : "";
            return (true, $"Connected{info}: {tools.Count} tool(s).", tools);
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return (false, Friendly(server, e), []);
        }
        finally
        {
            if (client != null)
            {
                await client.DisposeAsync();
            }
        }
    }

    public string Describe()
    {
        var servers = Servers;
        if (servers.Count == 0)
        {
            return "No MCP servers. /mcp add connects one: an app on this computer (Unity, Figma, Blender…) or a program like an npx package.";
        }
        var text = new StringBuilder("MCP servers:\n");
        foreach (var server in servers)
        {
            string status = server.Status switch
            {
                McpStatus.Off => "off",
                McpStatus.Connecting => "connecting…",
                McpStatus.Connected => $"connected, {ToolCount(server)}",
                _ => $"not connected: {server.Error}"
            };
            text.AppendLine($"  {server.Name} ({server.Target}): {status}{(server.Config.ReadOnly ? ", read-only" : "")}");
        }
        text.Append("/mcp add · /mcp retry [name] · /mcp remove <name> · /mcp disable|enable <name> · /mcp tools <name>");
        return text.ToString();
    }

    public string DescribeTools(string name)
    {
        if (Find(name) is not { } server)
        {
            return $"No MCP server is called {name}. {ServerNames()}";
        }
        if (server.AllToolNames.Count == 0)
        {
            return $"{server.Name} has no known tools{(server.Status == McpStatus.Connected ? "" : " (not connected)")}.";
        }
        var enabled = server.Tools.Select(t => t.ToolName).ToHashSet();
        var lines = server.AllToolNames.Select(t => $"  {(enabled.Contains(t) ? "✓" : "·")} {t}");
        return $"{server.Name} tools (✓ = the model sees it):\n{string.Join("\n", lines)}";
    }

    private static string ToolCount(McpServerState server)
    {
        return server.Tools.Count == server.AllToolNames.Count
            ? $"{server.Tools.Count} tool(s)"
            : $"{server.Tools.Count} of {server.AllToolNames.Count} tool(s)";
    }

    private string ServerNames()
    {
        var names = Servers.Select(s => s.Name).ToList();
        return names.Count == 0 ? "There are none yet." : $"Servers: {string.Join(", ", names)}.";
    }

    private List<McpClient> SyncServers()
    {
        var removedClients = new List<McpClient>();
        var stops = new List<CancellationTokenSource>();
        lock (_lock)
        {
            foreach (var removed in _servers.Where(s => !_settings.McpServers.ContainsKey(s.Name)))
            {
                if (removed.Stop is { } stop)
                {
                    stops.Add(stop);
                }
                if (removed.Client is { } client)
                {
                    removed.Client = null;
                    removedClients.Add(client);
                }
            }
            var ordered = new List<McpServerState>();
            foreach (var (name, config) in _settings.McpServers)
            {
                var existing = _servers.FirstOrDefault(s => s.Name == name);
                if (existing is null)
                {
                    ordered.Add(new McpServerState(name, config) { Dirty = true });
                    continue;
                }
                if (!ReferenceEquals(existing.Config, config))
                {
                    existing.Config = config;
                    existing.Dirty = true;
                    existing.Tools = [];
                    if (config.Disabled)
                    {
                        existing.AllToolNames = [];
                    }
                    if (existing.Stop is { } stop)
                    {
                        stops.Add(stop);
                    }
                }
                ordered.Add(existing);
            }
            _servers.Clear();
            _servers.AddRange(ordered);
        }
        StopConnecting(stops);
        return removedClients;
    }

    private List<McpTool> BuildTools(McpServerState server, List<JsonObject> definitions)
    {
        var enabled = server.Config.EnabledTools is { Count: > 0 } list ? list.ToHashSet(StringComparer.OrdinalIgnoreCase) : null;
        return [.. definitions
            .Where(d => enabled is null || enabled.Contains(JsonRpc.Text(d["name"])!))
            .Select(d => new McpTool(this, server.Name, d, server.Config.ReadOnly))];
    }

    private void UpdateTools()
    {
        lock (_lock)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            var list = new List<McpTool>();
            foreach (var server in _servers.Where(s => !s.Config.Disabled))
            {
                foreach (var tool in server.Tools)
                {
                    if (names.Add(tool.Name))
                    {
                        list.Add(tool);
                    }
                    else
                    {
                        _log?.LogInfo($"MCP tool {tool.ToolName} of {server.Name} skipped: the name {tool.Name} is taken");
                    }
                }
            }
            var current = Tools;
            if (list.Count == current.Count && list.Zip(current).All(p => p.First.Signature == p.Second.Signature))
            {
                return;
            }
            Volatile.Write(ref _tools, list);
            Interlocked.Increment(ref _version);
        }
    }

    private IMcpTransport CreateTransport(McpServerState server, IReadOnlyDictionary<string, string>? overrides = null)
    {
        if (TransportFactory is { } factory)
        {
            return factory(server);
        }
        var config = server.Config;
        if (!string.IsNullOrWhiteSpace(config.Url))
        {
            string address = Expand(config.Url.Trim(), secret: false, overrides);
            if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
            {
                throw new McpException($"'{config.Url}' is not an http or https address");
            }
            var headers = (config.Headers ?? []).ToDictionary(h => h.Key, h => Expand(h.Value, secret: true, overrides));
            return new HttpTransport(_http, uri, headers, Log);
        }
        if (!string.IsNullOrWhiteSpace(config.Command))
        {
            var env = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
            foreach (var hidden in HiddenVariables())
            {
                env[hidden] = null;
            }
            foreach (var (key, value) in config.Env ?? [])
            {
                env[key] = Expand(value, secret: true, overrides);
            }
            var args = (config.Args ?? []).Select(a => Expand(a, secret: false, overrides)).ToList();
            return StdioTransport.Start(Expand(config.Command.Trim(), secret: false, overrides), args, env, _workingDirectory(), Log);
        }
        throw new McpException($"the MCP server {server.Name} needs a url or a command in settings.json");
    }

    private void Log(string text)
    {
        _log?.LogInfo(text);
    }

    public string Expand(string value, bool secret = true, IReadOnlyDictionary<string, string>? overrides = null)
    {
        return VariablePattern().Replace(value, match =>
        {
            string name = match.Groups[1].Value;
            string? resolved = overrides != null && overrides.TryGetValue(name, out var over) ? over : BackendProvider.ReadEnvironment(name);
            if (string.IsNullOrEmpty(resolved))
            {
                resolved = Credentials.Read(CredentialsPath, name);
            }
            if (string.IsNullOrEmpty(resolved))
            {
                throw new McpException($"the variable {name} is not set (environment variable or a token saved with /mcp add)");
            }
            if (secret)
            {
                Secrets.Add(resolved);
            }
            return resolved;
        });
    }

    [GeneratedRegex(@"\$\{([A-Za-z_][A-Za-z0-9_]*)\}")]
    private static partial Regex VariablePattern();

    private static TimeSpan TimeoutOf(McpServerConfig config)
    {
        return TimeSpan.FromSeconds(Math.Clamp(config.TimeoutSeconds <= 0 ? 120 : config.TimeoutSeconds, 5, 3600));
    }

    private static string Friendly(McpServerState server, Exception e)
    {
        string detail = e is OperationCanceledException ? $"no answer within {TimeoutOf(server.Config).TotalSeconds:0} s" : e.Message;
        detail = Secrets.Hide(detail).TrimEnd('.');
        if (!string.IsNullOrWhiteSpace(server.Config.Url))
        {
            return e is McpTransportException { Delivered: false } || e is OperationCanceledException
                ? $"MCP server {server.Name} not reachable at {server.Config.Url}: {detail}. Is the app open?"
                : $"MCP server {server.Name}: {detail}.";
        }
        return server.Status == McpStatus.Connected
            ? $"MCP server {server.Name}: {detail}."
            : $"MCP server {server.Name} did not start: {detail}.";
    }

    public static string TargetOf(McpServerConfig config)
    {
        if (!string.IsNullOrWhiteSpace(config.Url))
        {
            return config.Url.Trim();
        }
        return JoinCommandLine(config.Command, config.Args);
    }

    public static string JoinCommandLine(string? command, IEnumerable<string>? args)
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(command))
        {
            parts.Add(command.Trim());
        }
        parts.AddRange(args ?? []);
        return string.Join(" ", parts.Select(QuoteCommandPart));
    }

    private static string QuoteCommandPart(string part)
    {
        if (part.Length > 0 && !part.Any(char.IsWhiteSpace) && !part.Contains('"') && !part.Contains('\''))
        {
            return part;
        }
        var quoted = new StringBuilder(part.Length + 4);
        quoted.Append('"');
        int slashes = 0;
        foreach (char c in part)
        {
            if (c == '\\')
            {
                slashes++;
                continue;
            }
            if (c == '"')
            {
                quoted.Append('\\', slashes * 2 + 1).Append('"');
                slashes = 0;
                continue;
            }
            if (slashes > 0)
            {
                quoted.Append('\\', slashes);
                slashes = 0;
            }
            quoted.Append(c);
        }
        if (slashes > 0)
        {
            quoted.Append('\\', slashes * 2);
        }
        quoted.Append('"');
        return quoted.ToString();
    }

    public static List<string> SplitCommandLine(string text)
    {
        var parts = new List<string>();
        var current = new StringBuilder();
        bool inPart = false;
        char quote = '\0';
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (quote != '\0')
            {
                if (c == '\\' && quote == '"')
                {
                    int slashes = 0;
                    while (i + slashes < text.Length && text[i + slashes] == '\\')
                    {
                        slashes++;
                    }
                    if (i + slashes < text.Length && text[i + slashes] == '"')
                    {
                        current.Append('\\', slashes / 2);
                        if (slashes % 2 == 1)
                        {
                            current.Append('"');
                        }
                        else
                        {
                            quote = '\0';
                        }
                        i += slashes;
                        continue;
                    }
                    current.Append('\\', slashes);
                    i += slashes - 1;
                    continue;
                }
                if (c == quote)
                {
                    quote = '\0';
                }
                else
                {
                    current.Append(c);
                }
                continue;
            }
            if (c is '"' or '\'')
            {
                quote = c;
                inPart = true;
            }
            else if (char.IsWhiteSpace(c))
            {
                if (inPart)
                {
                    parts.Add(current.ToString());
                    current.Clear();
                    inPart = false;
                }
            }
            else
            {
                current.Append(c);
                inPart = true;
            }
        }
        if (inPart)
        {
            parts.Add(current.ToString());
        }
        return parts;
    }

    public static string? CheckName(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return "The name is empty.";
        }
        if (name.Length > 30)
        {
            return "Use at most 30 characters.";
        }
        if (!name.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-'))
        {
            return "Use only letters, digits, - and _.";
        }
        return null;
    }

    public async ValueTask DisposeAsync()
    {
        var stops = new List<CancellationTokenSource>();
        var clients = new List<McpClient>();
        lock (_lock)
        {
            _disposed = true;
            foreach (var server in _servers)
            {
                if (server.Stop is { } stop)
                {
                    stops.Add(stop);
                }
                if (server.Client is { } client)
                {
                    server.Client = null;
                    clients.Add(client);
                }
            }
        }
        StopConnecting(stops);
        foreach (var client in clients)
        {
            try
            {
                await client.DisposeAsync();
            }
            catch (Exception e) when (e is InvalidOperationException or IOException)
            {
            }
        }
        _http.Dispose();
    }
}
