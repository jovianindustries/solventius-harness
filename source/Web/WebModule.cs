using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;

using SolventiusHarness.Backend;
using SolventiusHarness.Core;
using SolventiusHarness.Tools;
using SolventiusHarness.UI;

namespace SolventiusHarness.Web;

public sealed class WebModule
{
    public const string Command = "web";
    public const string Argument = "--web";
    public const string HelpCategory = "web";
    public const string TokenFile = "web-token";

    private readonly HarnessSettings _settings;
    private readonly SessionData _sessionData;
    private readonly ModelCatalog _catalog;
    private readonly CommandHandler _commandHandler;
    private WebServer? _server;
    private string? _startError;
    private string? _sessionId;
    private MirrorUi? _mirror;
    private Logger.ILogger? _log;
    private Timer? _idleTimer;
    private string[] _args = [];
    private bool _restartNeeded;
    private int _restarting;
    private readonly SemaphoreSlim _settingsGate = new(1, 1);
    private readonly object _fileContextLock = new();
    private HttpClient? _fileHttp;
    private ToolContext? _fileContext;
    private Mcp.McpManager? _mcp;
    private static readonly TimeSpan RestartQuitDelay = TimeSpan.FromMilliseconds(300);

    public WebModule(HarnessSettings settings, SessionData sessionData, ModelCatalog catalog, CommandHandler commandHandler)
    {
        _settings = settings;
        _sessionData = sessionData;
        _catalog = catalog;
        _commandHandler = commandHandler;
        _commandHandler.AddCommand(Command, Run, "/web [start|open] - Show the web UI address, start the web UI now, or start it and open it in the browser",
            _ => [new("start", "start the web UI now"), new("open", "start it and open it in the browser")]);
        _commandHandler.AddArgumentCategory(HelpCategory, "Show a session as a web page in the browser");
        _commandHandler.AddArgument(Argument, _ => string.Empty, "--web - Also show this session as a web page, for a browser on this computer, the LAN or Tailscale (settings web_bind, web_port; /web shows the address)", false, HelpCategory);
        _commandHandler.AddArgument(WebSessions.WebOnlyArgument, _ => string.Empty, "--web-only - Start the session hidden in the background and open it in the browser (stop it with the Quit button or --kill)", false, HelpCategory);
        _commandHandler.AddArgument(WebSessions.ListArgument, _ => string.Empty, "--list-sessions - List the running web sessions with their id and address, then exit", false, HelpCategory);
        _commandHandler.AddArgument(WebSessions.KillArgument, _ => string.Empty, "--kill <id> - Stop the web session with this id (see --list-sessions), then exit", true, HelpCategory);
    }

    public WebServer? Server => _server;

    public static IUserInterface Attach(string[] args, IUserInterface ui, Func<UI.LineEditor.LineEditor?> editor, HarnessSettings settings, SessionData sessionData, ModelCatalog catalog, CommandHandler commandHandler, Logger.ILogger? log = null, Mcp.McpManager? mcp = null)
    {
        var module = new WebModule(settings, sessionData, catalog, commandHandler);
        module._mcp = mcp;
        var web = new WebUi();
        var mirror = new MirrorUi(ui, web, editor, () => module._server?.IsRunning == true);
        module._mirror = mirror;
        module._log = log;
        module._args = args;
        if (args.Contains(Argument))
        {
            mirror.AfterWelcome = () => module.Start(mirror);
        }
        AppDomain.CurrentDomain.ProcessExit += (_, _) => module.Stop();
        commandHandler.BeforeRestart = module.Stop;
        commandHandler.AfterExit = module.Stop;
        commandHandler.RestartArguments = restartArgs => WithWebArgument(restartArgs, module._server?.IsRunning == true);
        if (module.CanRestart)
        {
            commandHandler.RestartOverride = () => module.Restart(fromCommand: true);
        }
        return mirror;
    }

    public static IReadOnlyList<string> WithWebArgument(IReadOnlyList<string> args, bool webRunning)
    {
        return webRunning && !args.Contains(Argument) ? [.. args, Argument] : args;
    }

    public void Start(MirrorUi mirror)
    {
        if (_server != null)
        {
            return;
        }

        _mirror = mirror;
        if (StartServer() is { } error)
        {
            _log?.LogTranscript("error", error);
            mirror.Terminal.ShowError(error);
            return;
        }
        WebSessions.CloseStartLog();
        _log?.LogTranscript("info", Addresses());
        mirror.Terminal.ShowInfo(Addresses());
        if (_idleTimer != null)
        {
            mirror.Web.ShowInfo($"With no browser open for {_settings.UserSettings.WebIdleMinutes} minutes while solv waits for you, this session quits. Your conversation stays saved: solv --resume opens it again.");
        }
        if (_server!.Host != "localhost")
        {
            _log?.LogTranscript("warning", NetworkWarning);
            mirror.ShowWarning(NetworkWarning);
        }
    }

    private const string NetworkWarning = "The web UI is reachable from the network over plain HTTP. Anyone with the address and token can run commands on this computer.";

    private string? StartServer()
    {
        if (_mirror is null)
        {
            return "Web UI not available in this session.";
        }

        _startError = null;
        string token;
        try
        {
            token = LoadOrCreateToken(Path.Combine(_sessionData.AppFolder, _sessionData.ConfigFolder, TokenFile));
            Secrets.Add(token);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return _startError = $"Web UI not started: could not read or write the token file: {e.Message}";
        }

        var completer = new UI.LineEditor.CommandCompleter(_commandHandler.CommandSpecs);
        var server = new WebServer(_mirror.Web, State, token, completer.Complete, Quit)
        {
            AgentLogs = () => [.. (_commandHandler.AgentLogs?.Invoke() ?? []).Select(l => new AgentLogEntry(l.Number, l.Description, l.Path))],
            DismissAgentLog = number => _commandHandler.DismissAgentLog?.Invoke(number) == true,
            CommandsJson = CommandsJson,
            SettingsJson = SettingsJson,
            SettingsPostAsync = SettingsPostAsync,
            FileView = FileView,
            ImageView = ImageView
        };
        var error = server.Start(_settings.UserSettings.WebBind, _settings.UserSettings.WebPort, WebServer.Slug(_sessionData.WorkspaceRoot));
        if (error != null)
        {
            return _startError = $"Web UI not started: {error}";
        }

        _server = server;
        Register();
        if (_server != null && WebSessions.IsDetached && _settings.UserSettings.WebIdleMinutes > 0)
        {
            _idleTimer = new Timer(_ => CheckIdle(), null, IdleCheckInterval, IdleCheckInterval);
        }
        return _server is null ? _startError : null;
    }

    private static readonly TimeSpan IdleCheckInterval = TimeSpan.FromSeconds(30);

    private void CheckIdle()
    {
        int minutes = _settings.UserSettings.WebIdleMinutes;
        if (_mirror is null || !ShouldQuitIdle(_mirror.Web.IdleSinceUtc, minutes, _commandHandler.RunningAgents?.Invoke() ?? 0, _commandHandler.AgentResultsWaiting?.Invoke() == true, DateTime.UtcNow))
        {
            return;
        }
        _idleTimer?.Dispose();
        _log?.LogTranscript("info", $"No browser for {minutes} minutes: the web session quits. solv --resume opens it again.");
        Quit();
    }

    public static bool ShouldQuitIdle(DateTime? idleSinceUtc, int idleMinutes, int runningAgents, bool agentResultsWaiting, DateTime nowUtc)
    {
        return idleMinutes > 0 && idleSinceUtc is { } since && runningAgents == 0 && !agentResultsWaiting && nowUtc - since >= TimeSpan.FromMinutes(idleMinutes);
    }

    private WebSettingsContext SettingsContext()
    {
        return new WebSettingsContext(_settings,
            [.. _sessionData.SessionRiskSets.Where(s => s.SessionMode != SessionMode.Full).Select(s => (s.SessionMode.ToString(), $"{s.SessionMode}: {s.Description}"))],
            [.. _catalog.Models.Select(m => m.Id)]);
    }

    public bool CanRestart => WebSessions.IsDetached;

    private ToolContext FileContext()
    {
        lock (_fileContextLock)
        {
            if (_fileContext is null)
            {
                _fileHttp = new HttpClient();
                _fileContext = new ToolContext(_settings, _sessionData, _fileHttp);
            }
            return _fileContext;
        }
    }

    private (int Status, string Json) FileView(string link)
    {
        return WebFiles.Json(FileContext(), link);
    }

    private (int Status, string Type, byte[] Bytes) ImageView(string link)
    {
        return WebFiles.Image(FileContext(), link);
    }

    private string SettingsJson()
    {
        _settingsGate.Wait();
        try
        {
            return WebMcp.AddState(WebSettings.Json(SettingsContext(), _catalog.Models, _catalog.Find(_settings.AppState.ActiveModel)?.Id,
                b => WebSettings.KeyStatus(b, Environment.GetEnvironmentVariable, id => Credentials.Read(Credentials.DefaultPath, id)), CanRestart, _restartNeeded), _mcp);
        }
        finally
        {
            _settingsGate.Release();
        }
    }

    private async Task<(int Status, string Json)> SettingsPostAsync(string action, JsonElement body, CancellationToken ct)
    {
        if (action == "restart")
        {
            return Restart(fromCommand: false, delayQuit: true) is { } refused ? (409, WebServer.FieldJson("error", refused)) : (200, "{\"ok\":true}");
        }
        if (_mirror?.Web.ReadingInput != true)
        {
            return (409, WebServer.FieldJson("error", "Wait until solv finishes, or press Stop, then save the settings."));
        }
        await _settingsGate.WaitAsync(ct);
        try
        {
            if (_mirror?.Web.ReadingInput != true)
            {
                return (409, WebServer.FieldJson("error", "Wait until solv finishes, or press Stop, then save the settings."));
            }
            if (action == "mcp")
            {
                return await WebMcp.PostAsync(_mcp, body, SaveMcp, Credentials.DefaultPath, ct);
            }
            Action rollback;
            if (action == "settings")
            {
                var snapshot = WebSettings.Fields.Select(f => (Field: f, Value: f.Get(_settings.UserSettings))).ToList();
                var errors = WebSettings.Apply(SettingsContext(), body.ValueKind == JsonValueKind.Object && body.TryGetProperty("values", out var values) ? values : default);
                if (errors.Count > 0)
                {
                    return (400, ErrorsJson(errors));
                }
                rollback = () => snapshot.ForEach(s => s.Field.Set(_settings.UserSettings, s.Value));
            }
            else if (action == "user-models")
            {
                var snapshot = _settings.UserSettings.UserModels.Select(m => m with { }).ToList();
                if (WebSettings.EditUserModel(_settings, body) is { } error)
                {
                    return (400, WebServer.FieldJson("error", error));
                }
                rollback = () =>
                {
                    _settings.UserSettings.UserModels.Clear();
                    _settings.UserSettings.UserModels.AddRange(snapshot);
                };
            }
            else
            {
                var snapshot = _settings.UserSettings.Backends?.ToList();
                if (WebSettings.RemoveBackend(_settings, body) is { } error)
                {
                    return (400, WebServer.FieldJson("error", error));
                }
                rollback = () =>
                {
                    if (snapshot != null && _settings.UserSettings.Backends != null)
                    {
                        _settings.UserSettings.Backends.Clear();
                        _settings.UserSettings.Backends.AddRange(snapshot);
                    }
                };
            }
            if (Save() is { } saveError)
            {
                rollback();
                return (500, WebServer.FieldJson("error", saveError));
            }
            return (200, "{\"ok\":true,\"restart\":true}");
        }
        finally
        {
            _settingsGate.Release();
        }
    }

    private static string ErrorsJson(Dictionary<string, string> errors)
    {
        var buffer = new System.Buffers.ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteStartObject("errors");
            foreach (var (key, message) in errors)
            {
                writer.WriteString(key, message);
            }
            writer.WriteEndObject();
            writer.WriteEndObject();
        }
        return System.Text.Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private string? Save()
    {
        try
        {
            _commandHandler.SaveSettings?.Invoke();
            _restartNeeded = true;
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return $"Could not save settings.json: {e.Message}";
        }
    }

    private string? SaveMcp()
    {
        try
        {
            _commandHandler.SaveSettings?.Invoke();
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return $"Could not save settings.json: {e.Message}";
        }
    }

    public string? Restart(bool fromCommand = false, bool delayQuit = false)
    {
        if (!CanRestart)
        {
            return "Restart works for a session started with solv --web-only. Quit solv in the terminal and start it again.";
        }
        if ((_commandHandler.RunningAgents?.Invoke() ?? 0) > 0)
        {
            return "Wait until the sub-agents finish, or stop them in the Agents panel.";
        }
        if (!fromCommand && _mirror?.Web.ReadingInput != true)
        {
            return "Wait until solv finishes, or press Stop.";
        }
        if (Interlocked.Exchange(ref _restarting, 1) == 1)
        {
            return null;
        }
        _log?.LogTranscript("info", fromCommand ? "Restart with /restart." : "Restart from the browser.");
        _mirror?.Web.ShowInfo("Restarting solv…");
        if (delayQuit)
        {
            _ = Task.Run(async () =>
            {
                await Task.Delay(RestartQuitDelay);
                Quit();
            });
        }
        else
        {
            Quit();
        }
        return null;
    }

    private void StartRestarted()
    {
        var id = _sessionData.SessionId;
        var saved = id != null && File.Exists(_sessionData.History?.PathOf(id) ?? "");
        try
        {
            using var child = Process.Start(WebSessions.ChildStartInfo([.. WebSettings.RestartArguments(_args, saved ? id : null, _sessionData.WorkspaceRoot)]));
            if (child != null)
            {
                child.StandardInput.Close();
                child.StandardOutput.Close();
                child.StandardError.Close();
            }
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or PlatformNotSupportedException or IOException)
        {
            Console.Error.WriteLine($"Restart failed: {e.Message}");
        }
    }

    private string CommandsJson()
    {
        return WebCommands.Json(_sessionData.Skills.All.Where(s => !_commandHandler.IsCommand(s.Name)).Select(s => (s.Name, s.Description)));
    }

    private string RegistryFolder()
    {
        return WebSessions.RegistryFolder(Path.Combine(_sessionData.AppFolder, _sessionData.ConfigFolder));
    }

    private void Register()
    {
        var folder = RegistryFolder();
        try
        {
            var id = SessionRegistry.NewId(folder);
            SessionRegistry.Write(folder, new WebSession(id, Environment.ProcessId, SessionRegistry.CurrentStart(), _sessionData.WorkspaceRoot ?? "", _server!.Urls()[0].Split('?')[0], WebSessions.IsDetached, SessionRegistry.BootTicks(Environment.ProcessId)));
            _sessionId = id;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _server!.Dispose();
            _server = null;
            _startError = $"Web UI not started: could not write the session file: {e.Message}";
        }
    }

    private void Stop()
    {
        Interlocked.Exchange(ref _idleTimer, null)?.Dispose();
        if (Interlocked.Exchange(ref _sessionId, null) is { } id)
        {
            SessionRegistry.Delete(RegistryFolder(), id);
        }
        Interlocked.Exchange(ref _server, null)?.Dispose();
        lock (_fileContextLock)
        {
            _fileHttp?.Dispose();
            _fileHttp = null;
            _fileContext = null;
        }
        if (Interlocked.Exchange(ref _restarting, 0) == 1)
        {
            StartRestarted();
        }
    }

    private void Quit()
    {
        _sessionData.RequestQuit();
    }

    public static string LoadOrCreateToken(string path)
    {
        if (ToolContext.IsLink(path))
        {
            throw new IOException("token file cannot be a link");
        }
        if (File.Exists(path))
        {
            var existing = File.ReadAllText(path).Trim();
            if (existing.Length >= 32)
            {
                OwnerOnly.Restrict(path);
                return existing;
            }
        }
        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (!File.Exists(path))
        {
            try
            {
                var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.Read };
                if (!OperatingSystem.IsWindows())
                {
                    options.UnixCreateMode = OwnerOnly.Mode;
                }
                using (var writer = new StreamWriter(new FileStream(path, options)))
                {
                    writer.Write(token);
                }
                OwnerOnly.Restrict(path);
                return token;
            }
            catch (IOException) when (File.Exists(path))
            {
                var existing = File.ReadAllText(path).Trim();
                if (existing.Length >= 32)
                {
                    OwnerOnly.Restrict(path);
                    return existing;
                }
            }
        }
        using (var writer = new StreamWriter(OwnerOnly.Create(path)))
        {
            writer.Write(token);
        }
        OwnerOnly.Restrict(path);
        return token;
    }

    private string Run(string command)
    {
        var parts = command.Split(' ', 2, StringSplitOptions.TrimEntries);
        var option = parts.Length > 1 ? parts[1].ToLowerInvariant() : "";
        if (option is not ("" or "start" or "open"))
        {
            return $"Unknown option: {parts[1]}. Use /web, /web start or /web open.";
        }

        var started = "";
        if (_server is not { IsRunning: true })
        {
            if (option.Length == 0)
            {
                return _startError ?? $"The web UI is off. Start it with /web start, or start solv with {Argument}.";
            }
            if (StartServer() is { } error)
            {
                return error;
            }
            started = Addresses() + (_server!.Host != "localhost" ? $"\n{NetworkWarning}" : "");
        }

        if (option == "open")
        {
            var url = _server!.Urls()[0];
            var opened = _commandHandler.OpenUrl?.Invoke(url) == true ? $"Opened {url} in your browser." : $"Could not open a browser. Open {url}";
            return started.Length > 0 ? $"{started}\n{opened}" : opened;
        }
        return started.Length > 0 ? started : Addresses();
    }

    private string Addresses()
    {
        var text = "Web UI:\n" + string.Join("\n", _server!.Urls().Select(u => $"  {u}"));
        return _sessionId is null ? text : $"{text}\nSession id: {_sessionId} (solv {WebSessions.KillArgument} {_sessionId} stops it)";
    }

    public static async Task SelfTestAsync()
    {
        const string token = "selftest0123456789abcdef0123456789";
        using var server = new WebServer(new WebUi(), () => new WebState([], null, [], "", null, AppVersion.Text), token);
        string? error = null;
        for (int attempt = 0; attempt < 5 && !server.IsRunning; attempt++)
        {
            var probe = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
            probe.Start();
            var port = ((System.Net.IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            error = server.Start("127.0.0.1", port, "selftest");
        }
        if (!server.IsRunning)
        {
            throw new InvalidOperationException(error ?? "the web server did not start");
        }

        using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false }) { Timeout = TimeSpan.FromSeconds(10) };
        var root = $"http://localhost:{server.Port}{server.Path}";
        using var signIn = await http.GetAsync($"{root}?t={token}");
        if ((int)signIn.StatusCode != 302 || !signIn.Headers.TryGetValues("Set-Cookie", out _))
        {
            throw new InvalidOperationException($"sign-in with the token answered {(int)signIn.StatusCode}, expected 302 with a cookie");
        }

        using var pageRequest = new HttpRequestMessage(HttpMethod.Get, root);
        pageRequest.Headers.Add("Cookie", $"{server.CookieName}={server.CookieValue}");
        using var page = await http.SendAsync(pageRequest);
        var html = await page.Content.ReadAsStringAsync();
        if ((int)page.StatusCode != 200 || !html.Contains("Solventius Harness"))
        {
            throw new InvalidOperationException($"the page answered {(int)page.StatusCode}; the embedded index.html is missing or broken");
        }

        foreach (var name in WebServer.PageFiles.Keys)
        {
            using var fileRequest = new HttpRequestMessage(HttpMethod.Get, name == "index.html" ? root : root + name);
            fileRequest.Headers.Add("Cookie", $"{server.CookieName}={server.CookieValue}");
            using var file = await http.SendAsync(fileRequest);
            if ((int)file.StatusCode != 200 || (await file.Content.ReadAsByteArrayAsync()).Length == 0)
            {
                throw new InvalidOperationException($"{name} answered {(int)file.StatusCode}; it is missing from this build");
            }
        }

        using var anonymous = await http.GetAsync($"{root}api/state");
        if ((int)anonymous.StatusCode != 401)
        {
            throw new InvalidOperationException($"a request without the token answered {(int)anonymous.StatusCode}, expected 401");
        }

        var upload = WebServer.FieldJson("path", "C:\\a \"b\"\\c.png");
        if (upload != "{\"path\":\"C:\\\\a \\u0022b\\u0022\\\\c.png\"}")
        {
            throw new InvalidOperationException($"the image upload reply is wrong: {upload}");
        }
    }

    public WebState State()
    {
        return new WebState(
            _catalog.Models.Select(m => new WebModel(m.Id, m.Backend?.Label ?? "user_models")).ToList(),
            _catalog.Find(_settings.AppState.ActiveModel)?.Id,
            _sessionData.SessionRiskSets.Select(s => new WebMode(s.SessionMode.ToString(), s.Description)).ToList(),
            _sessionData.GetCurrentSessionRiskSet?.SessionMode.ToString() ?? "",
            _sessionData.WorkspaceRoot,
            AppVersion.Text,
            _settings.AppState.ActiveModel is { } model ? ModelThinking.Label(_settings.AppState.ModelThinking.GetValueOrDefault(model)) : null);
    }
}
