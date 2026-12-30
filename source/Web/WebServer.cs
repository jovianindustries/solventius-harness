using System.Buffers;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

using SolventiusHarness.Core;
using SolventiusHarness.UI;
using SolventiusHarness.UI.LineEditor;

namespace SolventiusHarness.Web;

public record WebModel(string Id, string Group);

public record WebMode(string Name, string Description);

public record WebState(IReadOnlyList<WebModel> Models, string? ActiveModel, IReadOnlyList<WebMode> Modes, string Mode, string? Workspace, string Version, string? Thinking = null);

public sealed class WebServer : IDisposable
{
    public const string CookiePrefix = "solv_";
    public const int CookieDays = 30;
    public const int MaxBodyBytes = 1024 * 1024;
    private const int AttemptCount = 10;
    private static readonly TimeSpan PingInterval = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan QuitDelay = TimeSpan.FromMilliseconds(300);
    private static readonly TimeSpan IoTimeout = TimeSpan.FromSeconds(30);

    private readonly WebUi _ui;
    private readonly Func<WebState> _state;
    private readonly string _token;
    private readonly Func<string, Completion?>? _complete;
    private readonly Action? _quit;
    private int _quitting;
    private readonly CancellationTokenSource _stop = new();
    private HttpListener? _listener;
    private Task? _loop;

    public string Host { get; private set; } = "";
    public int Port { get; private set; }
    public string Path { get; private set; } = "";
    public bool IsRunning => _listener?.IsListening == true;
    public Func<IReadOnlyList<AgentLogEntry>>? AgentLogs { get; init; }
    public Func<int, bool>? DismissAgentLog { get; init; }
    public Func<string>? CommandsJson { get; init; }
    public Func<string>? SettingsJson { get; init; }
    public Func<string, (int Status, string Json)>? FileView { get; init; }
    public Func<string, (int Status, string Type, byte[] Bytes)>? ImageView { get; init; }
    public Func<string, JsonElement, (int Status, string Json)>? SettingsPost { get; init; }
    public Func<string, JsonElement, CancellationToken, Task<(int Status, string Json)>>? SettingsPostAsync { get; init; }
    public string CookieName => $"{CookiePrefix}{Port}";
    public string CookieValue => Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(_token), Encoding.UTF8.GetBytes($"{Port}{Path}"))).ToLowerInvariant();

    public WebServer(WebUi ui, Func<WebState> state, string token, Func<string, Completion?>? complete = null, Action? quit = null)
    {
        _ui = ui;
        _state = state;
        _token = token;
        _complete = complete;
        _quit = quit;
    }

    public static string ListenHost(string bind)
    {
        return bind.Trim() switch
        {
            "" or "127.0.0.1" or "localhost" or "::1" => "localhost",
            "0.0.0.0" or "*" or "+" or "::" => "+",
            var other => other
        };
    }

    public static string Slug(string? workspace)
    {
        var name = System.IO.Path.GetFileName(workspace?.TrimEnd('/', '\\') ?? "") ?? "";
        var slug = new StringBuilder();
        foreach (var c in name.ToLowerInvariant())
        {
            if (c is >= 'a' and <= 'z' or >= '0' and <= '9')
            {
                slug.Append(c);
            }
            else if (slug.Length > 0 && slug[^1] != '-')
            {
                slug.Append('-');
            }
        }
        var text = slug.ToString().Trim('-');
        if (text.Length > 40)
        {
            text = text[..40].Trim('-');
        }
        return text.Length == 0 ? "solv" : text;
    }

    public string? Start(string bind, int port, string slug)
    {
        if (port is < 1 or > 65535)
        {
            return $"Port {port} is out of range (1-65535). Set another web_port in settings.json.";
        }
        var host = ListenHost(bind);
        string? lastError = null;
        for (int attempt = 0; attempt < AttemptCount; attempt++)
        {
            var (tryPort, tryPath) = OperatingSystem.IsWindows()
                ? (port, attempt == 0 ? slug : $"{slug}-{attempt + 1}")
                : (port + attempt, slug);
            if (tryPort > 65535)
            {
                lastError = $"port {tryPort} is out of range";
                break;
            }
            var listener = new HttpListener();
            try
            {
                listener.Prefixes.Add($"http://{host}:{tryPort}/{tryPath}/");
                listener.Start();
            }
            catch (Exception e) when (e is ArgumentException or UriFormatException)
            {
                listener.Close();
                return $"Invalid web_bind or web_port ({bind}:{tryPort}): {e.Message}";
            }
            catch (HttpListenerException e)
            {
                listener.Close();
                if (OperatingSystem.IsWindows() && e.ErrorCode == 5)
                {
                    return $"Windows refused to listen on http://{host}:{tryPort}/ (access denied). Run once, as administrator: netsh http add urlacl url=http://{host}:{tryPort}/ user={Environment.UserDomainName}\\{Environment.UserName}";
                }
                if (OperatingSystem.IsWindows() && e.ErrorCode == 32)
                {
                    return $"Port {tryPort} is used by another program. Set another web_port in settings.json.";
                }
                lastError = e.Message;
                continue;
            }

            _listener = listener;
            Host = host;
            Port = tryPort;
            Path = $"/{tryPath}/";
            _loop = Task.Run(ServeAsync);
            return null;
        }
        return $"Could not start the web server on port {port}: {lastError}";
    }

    public IReadOnlyList<string> Urls()
    {
        if (!IsRunning)
        {
            return [];
        }

        var hosts = new List<string> { "localhost" };
        if (Host == "+")
        {
            hosts.AddRange(LocalAddresses());
        }
        else if (Host != "localhost")
        {
            hosts = [Host];
        }
        return hosts.Select(h => $"http://{h}:{Port}{Path}?t={_token}").ToList();
    }

    private static IEnumerable<string> LocalAddresses()
    {
        try
        {
            return System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == System.Net.NetworkInformation.OperationalStatus.Up)
                .SelectMany(n => n.GetIPProperties().UnicastAddresses)
                .Select(a => a.Address)
                .Where(a => a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && !IPAddress.IsLoopback(a))
                .Select(a => a.ToString())
                .Distinct()
                .ToList();
        }
        catch (System.Net.NetworkInformation.NetworkInformationException)
        {
            return [];
        }
    }

    private async Task ServeAsync()
    {
        while (_listener?.IsListening == true)
        {
            HttpListenerContext context;
            try
            {
                context = await _listener.GetContextAsync();
            }
            catch (Exception e) when (e is HttpListenerException or ObjectDisposedException or InvalidOperationException or ArgumentException)
            {
                return;
            }
            _ = Task.Run(() => HandleAsync(context));
        }
    }

    private async Task HandleAsync(HttpListenerContext context)
    {
        var request = context.Request;
        var response = context.Response;
        try
        {
            if (Host == "localhost" && request.RemoteEndPoint is { } remote && !IPAddress.IsLoopback(remote.Address))
            {
                await TextAsync(response, 403, "Only this computer can open this address.");
                return;
            }
            var path = request.Url?.AbsolutePath ?? "/";
            if (path.Length + 1 == Path.Length && Path.StartsWith(path, StringComparison.Ordinal))
            {
                Redirect(response, Path + (request.Url?.Query ?? ""));
                return;
            }
            if (!path.StartsWith(Path, StringComparison.Ordinal))
            {
                await TextAsync(response, 404, "Not found.");
                return;
            }
            var route = path[Path.Length..];

            if (!OriginAllowed(request))
            {
                await TextAsync(response, 403, "Cross-site request refused.");
                return;
            }

            var queryToken = request.QueryString["t"];
            if (route.Length == 0 && request.HttpMethod == "GET" && queryToken != null && TokenMatches(queryToken))
            {
                response.AppendHeader("Set-Cookie", $"{CookieName}={CookieValue}; Path={Path}; Max-Age={CookieDays * 24 * 3600}; HttpOnly; SameSite=Strict");
                Redirect(response, Path);
                return;
            }
            if (!TokenMatches(queryToken) && !Matches(request.Cookies[CookieName]?.Value, CookieValue))
            {
                await TextAsync(response, 401, "Not signed in. Open the address with the token: type /web in the terminal to see it.");
                return;
            }

            switch (request.HttpMethod, route)
            {
                case ("GET", ""):
                    await FileAsync(response, "index.html");
                    break;
                case ("GET", _) when PageFiles.ContainsKey(route) && route != "index.html":
                    await FileAsync(response, route);
                    break;
                case ("GET", "api/state"):
                    await JsonAsync(response, 200, StateJson(_state()));
                    break;
                case ("GET", "api/complete"):
                    await JsonAsync(response, 200, CompleteJson(_complete?.Invoke(request.QueryString["text"] ?? "")));
                    break;
                case ("GET", "api/events"):
                    await EventsAsync(request, response);
                    break;
                case ("POST", "api/input"):
                    await InputAsync(request, response);
                    break;
                case ("POST", "api/image"):
                    await ImageAsync(request, response);
                    break;
                case ("POST", "api/confirm"):
                    await ConfirmAsync(request, response);
                    break;
                case ("POST", "api/secret"):
                    await SecretAsync(request, response);
                    break;
                case ("POST", "api/stop"):
                    _ui.PostStop();
                    await JsonAsync(response, 200, "{\"ok\":true}");
                    break;
                case ("GET", "api/commands"):
                    await JsonAsync(response, 200, CommandsJson?.Invoke() ?? WebCommands.Json([]));
                    break;
                case ("GET", "api/file") when FileView != null:
                    var (fileStatus, fileJson) = FileView(request.QueryString["path"] ?? "");
                    await JsonAsync(response, fileStatus, fileJson);
                    break;
                case ("GET", "api/image") when ImageView != null:
                    var (imageStatus, imageType, imageBytes) = ImageView(request.QueryString["path"] ?? "");
                    response.StatusCode = imageStatus;
                    response.ContentType = imageType;
                    response.AppendHeader("Cache-Control", "no-store");
                    response.AppendHeader("X-Content-Type-Options", "nosniff");
                    await response.OutputStream.WriteAsync(imageBytes);
                    break;
                case ("GET", "api/settings") when SettingsJson != null:
                    await JsonAsync(response, 200, SettingsJson());
                    break;
                case ("POST", "api/settings" or "api/user-models" or "api/backends" or "api/restart" or "api/mcp") when SettingsPostAsync != null || SettingsPost != null:
                    await HandleSettingsPostAsync(route, request, response);
                    break;
                case ("GET", "api/agent-logs"):
                    await JsonAsync(response, 200, AgentLogFeed.ListJson(AgentLogs?.Invoke() ?? [], _ui.Agents));
                    break;
                case ("GET", "api/agent-log"):
                    await AgentLogAsync(request, response);
                    break;
                case ("POST", "api/agent-stop"):
                    await AgentStopAsync(request, response);
                    break;
                case ("POST", "api/agent-dismiss"):
                    await AgentDismissAsync(request, response);
                    break;
                case ("POST", "api/quit") when _quit != null:
                    await QuitAsync(response);
                    break;
                default:
                    await TextAsync(response, 404, "Not found.");
                    break;
            }
        }
        catch (Exception e) when (e is HttpListenerException or ObjectDisposedException or InvalidOperationException or IOException or OperationCanceledException)
        {
            try
            {
                response.StatusCode = 500;
            }
            catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException or InvalidOperationException)
            {
            }
        }
        catch (Exception)
        {
            try
            {
                await TextAsync(response, 500, "Internal server error.");
            }
            catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException or InvalidOperationException or IOException)
            {
            }
        }
        finally
        {
            try
            {
                response.Close();
            }
            catch (Exception e) when (e is HttpListenerException or ObjectDisposedException or InvalidOperationException)
            {
            }
        }
    }

    private bool TokenMatches(string? value)
    {
        return Matches(value, _token);
    }

    private static bool Matches(string? value, string expected)
    {
        if (string.IsNullOrEmpty(value))
        {
            return false;
        }
        return CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(value), Encoding.UTF8.GetBytes(expected));
    }

    public static long AfterSeq(string? lastEventId, string instance)
    {
        var parts = lastEventId?.Split('.');
        return parts is [var id, var seq] && id == instance && long.TryParse(seq, out var after) ? after : 0;
    }

    private static bool OriginAllowed(HttpListenerRequest request)
    {
        var origin = request.Headers["Origin"];
        if (string.IsNullOrEmpty(origin))
        {
            return true;
        }
        return Uri.TryCreate(origin, UriKind.Absolute, out var uri)
            && string.Equals(uri.Authority, request.Headers["Host"], StringComparison.OrdinalIgnoreCase);
    }

    private static void Redirect(HttpListenerResponse response, string location)
    {
        response.StatusCode = 302;
        response.AppendHeader("Referrer-Policy", "no-referrer");
        response.RedirectLocation = location;
    }

    public static readonly IReadOnlyDictionary<string, string> PageFiles = new Dictionary<string, string>
    {
        ["index.html"] = "text/html; charset=utf-8",
        ["style.css"] = "text/css; charset=utf-8",
        ["app.js"] = "text/javascript; charset=utf-8",
        ["markdown.js"] = "text/javascript; charset=utf-8",
        ["chat.js"] = "text/javascript; charset=utf-8",
        ["menu.js"] = "text/javascript; charset=utf-8",
        ["settings.js"] = "text/javascript; charset=utf-8",
        ["agents.js"] = "text/javascript; charset=utf-8",
        ["input.js"] = "text/javascript; charset=utf-8",
        ["files.js"] = "text/javascript; charset=utf-8",
        ["main.js"] = "text/javascript; charset=utf-8",
        ["favicon.svg"] = "image/svg+xml",
    };

    public static Stream? PageFile(string name) => Assembly.GetExecutingAssembly().GetManifestResourceStream($"SolventiusHarness.Web.{name}");

    private static async Task FileAsync(HttpListenerResponse response, string name)
    {
        await using var page = PageFile(name);
        if (page is null)
        {
            await TextAsync(response, 500, "The page is missing from this build.");
            return;
        }
        response.StatusCode = 200;
        response.ContentType = PageFiles[name];
        response.AppendHeader("Cache-Control", "no-store");
        response.AppendHeader("X-Content-Type-Options", "nosniff");
        response.AppendHeader("X-Frame-Options", "DENY");
        response.AppendHeader("Referrer-Policy", "no-referrer");
        response.AppendHeader("Content-Security-Policy", "default-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data: blob:; frame-ancestors 'none'");
        await page.CopyToAsync(response.OutputStream);
    }

    private async Task EventsAsync(HttpListenerRequest request, HttpListenerResponse response)
    {
        var after = AfterSeq(request.Headers["Last-Event-ID"] ?? request.QueryString["after"], _ui.Instance);
        response.StatusCode = 200;
        response.ContentType = "text/event-stream; charset=utf-8";
        response.AppendHeader("Cache-Control", "no-store");
        response.SendChunked = true;

        var (backlog, live, subscription) = _ui.Subscribe(after);
        using (subscription)
        {
            var output = response.OutputStream;
            await WriteEventAsync(output, "retry: 2000\n\n");
            foreach (var (seq, json) in backlog)
            {
                await WriteEventAsync(output, $"id: {_ui.Instance}.{seq}\ndata: {json}\n\n");
            }
            await FlushEventAsync(output);

            while (!_stop.IsCancellationRequested)
            {
                using var wait = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
                wait.CancelAfter(PingInterval);
                try
                {
                    if (!await live.WaitToReadAsync(wait.Token))
                    {
                        return;
                    }
                    while (live.TryRead(out var next))
                    {
                        await WriteEventAsync(output, $"id: {_ui.Instance}.{next.Seq}\ndata: {next.Json}\n\n");
                    }
                }
                catch (OperationCanceledException) when (!_stop.IsCancellationRequested)
                {
                    await WriteEventAsync(output, ": ping\n\n");
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                await FlushEventAsync(output);
            }
        }
    }

    private async Task WriteEventAsync(Stream output, string text)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        cts.CancelAfter(IoTimeout);
        await output.WriteAsync(Encoding.UTF8.GetBytes(text), cts.Token);
    }

    private async Task FlushEventAsync(Stream output)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        cts.CancelAfter(IoTimeout);
        await output.FlushAsync(cts.Token);
    }

    private async Task InputAsync(HttpListenerRequest request, HttpListenerResponse response)
    {
        using var body = await ReadJsonAsync(request);
        if (body?.RootElement.ValueKind != JsonValueKind.Object
            || !body.RootElement.TryGetProperty("text", out var text)
            || text.ValueKind != JsonValueKind.String
            || string.IsNullOrWhiteSpace(text.GetString()))
        {
            await JsonAsync(response, 400, "{\"error\":\"text missing\"}");
            return;
        }
        _ui.PostInput(text.GetString()!.Replace("\r\n", "\n"));
        await JsonAsync(response, 200, "{\"ok\":true}");
    }

    private async Task QuitAsync(HttpListenerResponse response)
    {
        await JsonAsync(response, 200, "{\"ok\":true}");
        if (Interlocked.Exchange(ref _quitting, 1) == 1)
        {
            return;
        }
        _ui.ShowEnded();
        _ = Task.Run(async () =>
        {
            await Task.Delay(QuitDelay);
            _quit!();
        });
    }

    private async Task HandleSettingsPostAsync(string route, HttpListenerRequest request, HttpListenerResponse response)
    {
        using var body = await ReadJsonAsync(request);
        if (body is null)
        {
            await JsonAsync(response, 400, "{\"error\":\"body missing\"}");
            return;
        }
        var action = route["api/".Length..];
        var (status, json) = SettingsPostAsync != null
            ? await SettingsPostAsync(action, body.RootElement, _stop.Token)
            : SettingsPost!(action, body.RootElement);
        await JsonAsync(response, status, json);
    }

    private async Task AgentLogAsync(HttpListenerRequest request, HttpListenerResponse response)
    {
        if (!int.TryParse(request.QueryString["n"], out int number))
        {
            await JsonAsync(response, 400, "{\"error\":\"n missing\"}");
            return;
        }
        long.TryParse(request.QueryString["from"], out long from);
        var log = AgentLogs?.Invoke().FirstOrDefault(l => l.Number == number);
        if (log is null || AgentLogFeed.Read(log.Path, from) is not { } chunk)
        {
            await JsonAsync(response, 404, "{\"error\":\"no such log\"}");
            return;
        }
        await JsonAsync(response, 200, AgentLogFeed.ChunkJson(chunk.Text, chunk.Next, _ui.Agents.Any(a => a.Number == number)));
    }

    private async Task AgentStopAsync(HttpListenerRequest request, HttpListenerResponse response)
    {
        using var body = await ReadJsonAsync(request);
        if (body?.RootElement.ValueKind != JsonValueKind.Object
            || !body.RootElement.TryGetProperty("number", out var number) || number.ValueKind != JsonValueKind.Number || !number.TryGetInt32(out int agent))
        {
            await JsonAsync(response, 400, "{\"error\":\"number missing\"}");
            return;
        }
        bool running = _ui.Agents.Any(a => a.Number == agent);
        if (running)
        {
            _ui.PostStopAgent(agent);
        }
        await JsonAsync(response, running ? 200 : 409, running ? "{\"ok\":true}" : "{\"error\":\"not running\"}");
    }

    private async Task AgentDismissAsync(HttpListenerRequest request, HttpListenerResponse response)
    {
        using var body = await ReadJsonAsync(request);
        if (body?.RootElement.ValueKind != JsonValueKind.Object
            || !body.RootElement.TryGetProperty("number", out var number) || number.ValueKind != JsonValueKind.Number || !number.TryGetInt32(out int agent))
        {
            await JsonAsync(response, 400, "{\"error\":\"number missing\"}");
            return;
        }
        bool dismissed = DismissAgentLog?.Invoke(agent) == true;
        await JsonAsync(response, dismissed ? 200 : 409, dismissed ? "{\"ok\":true}" : "{\"error\":\"running or no such log\"}");
    }

    private async Task ConfirmAsync(HttpListenerRequest request, HttpListenerResponse response)
    {
        using var body = await ReadJsonAsync(request);
        if (body?.RootElement.ValueKind != JsonValueKind.Object
            || !body.RootElement.TryGetProperty("id", out var id) || id.ValueKind != JsonValueKind.Number || !id.TryGetInt64(out var confirmId)
            || !body.RootElement.TryGetProperty("allowed", out var allowed) || allowed.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
        {
            await JsonAsync(response, 400, "{\"error\":\"id or allowed missing\"}");
            return;
        }
        bool always = body.RootElement.TryGetProperty("always", out var alwaysFlag) && alwaysFlag.ValueKind == JsonValueKind.True;
        var answer = !allowed.GetBoolean() ? ConfirmAnswer.No : always ? ConfirmAnswer.Always : ConfirmAnswer.Yes;
        var answered = _ui.PostConfirm(confirmId, answer);
        await JsonAsync(response, answered ? 200 : 409, answered ? "{\"ok\":true}" : "{\"error\":\"no such confirm\"}");
    }

    private async Task SecretAsync(HttpListenerRequest request, HttpListenerResponse response)
    {
        using var body = await ReadJsonAsync(request);
        if (body?.RootElement.ValueKind != JsonValueKind.Object
            || !body.RootElement.TryGetProperty("id", out var id) || id.ValueKind != JsonValueKind.Number || !id.TryGetInt64(out var secretId)
            || !body.RootElement.TryGetProperty("text", out var text) || text.ValueKind != JsonValueKind.String)
        {
            await JsonAsync(response, 400, "{\"error\":\"id or text missing\"}");
            return;
        }
        var value = text.GetString()!.Trim();
        Secrets.Add(value);
        var answered = _ui.PostSecret(secretId, value);
        await JsonAsync(response, answered ? 200 : 409, answered ? "{\"ok\":true}" : "{\"error\":\"no such question\"}");
    }

    private static readonly Dictionary<string, string> ImageTypes = new()
    {
        ["image/png"] = ".png",
        ["image/jpeg"] = ".jpg",
        ["image/webp"] = ".webp",
        ["image/gif"] = ".gif",
    };

    private async Task ImageAsync(HttpListenerRequest request, HttpListenerResponse response)
    {
        var type = request.ContentType?.Split(';')[0].Trim().ToLowerInvariant() ?? "";
        if (!ImageTypes.TryGetValue(type, out var extension))
        {
            await JsonAsync(response, 415, "{\"error\":\"only png, jpeg, webp and gif images\"}");
            return;
        }
        if (request.ContentLength64 > ImageAttachment.MaxBytes)
        {
            await JsonAsync(response, 413, "{\"error\":\"image larger than 5 MB\"}");
            return;
        }
        using var memory = new MemoryStream();
        using var readTimeout = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        readTimeout.CancelAfter(IoTimeout);
        var buffer = new byte[81920];
        int read;
        while ((read = await request.InputStream.ReadAsync(buffer, readTimeout.Token)) > 0)
        {
            memory.Write(buffer, 0, read);
            if (memory.Length > ImageAttachment.MaxBytes)
            {
                await JsonAsync(response, 413, "{\"error\":\"image larger than 5 MB\"}");
                return;
            }
        }
        var bytes = memory.ToArray();
        if (bytes.Length == 0 || !MatchesImageMagic(type, bytes))
        {
            await JsonAsync(response, 415, "{\"error\":\"not a valid image\"}");
            return;
        }
        var (path, error) = ClipboardImage.SaveUpload(bytes, extension);
        if (path == null)
        {
            await JsonAsync(response, 500, FieldJson("error", error));
            return;
        }
        await JsonAsync(response, 200, FieldJson("path", path));
    }

    private static bool MatchesImageMagic(string type, ReadOnlySpan<byte> bytes)
    {
        return type switch
        {
            "image/png" => bytes.Length >= 8 && bytes[..8].SequenceEqual((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]),
            "image/jpeg" => bytes.Length >= 3 && bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF,
            "image/gif" => bytes.Length >= 6 && (bytes[..6].SequenceEqual("GIF87a"u8) || bytes[..6].SequenceEqual("GIF89a"u8)),
            "image/webp" => bytes.Length >= 12 && bytes[..4].SequenceEqual("RIFF"u8) && bytes[8..12].SequenceEqual("WEBP"u8),
            _ => false
        };
    }

    private async Task<JsonDocument?> ReadJsonAsync(HttpListenerRequest request)
    {
        if (request.ContentLength64 > MaxBodyBytes)
        {
            return null;
        }
        using var memory = new MemoryStream();
        using var readTimeout = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        readTimeout.CancelAfter(IoTimeout);
        var buffer = new byte[8192];
        int read;
        while ((read = await request.InputStream.ReadAsync(buffer, readTimeout.Token)) > 0)
        {
            memory.Write(buffer, 0, read);
            if (memory.Length > MaxBodyBytes)
            {
                return null;
            }
        }
        try
        {
            return JsonDocument.Parse(memory.ToArray());
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static string StateJson(WebState state)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteStartArray("models");
            foreach (var model in state.Models)
            {
                writer.WriteStartObject();
                writer.WriteString("id", model.Id);
                writer.WriteString("group", model.Group);
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
            writer.WriteString("active_model", state.ActiveModel);
            writer.WriteStartArray("modes");
            foreach (var mode in state.Modes)
            {
                writer.WriteStartObject();
                writer.WriteString("name", mode.Name);
                writer.WriteString("description", mode.Description);
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
            writer.WriteString("mode", state.Mode);
            writer.WriteString("thinking", state.Thinking);
            writer.WriteString("workspace", state.Workspace);
            writer.WriteString("version", state.Version);
            writer.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    public static string FieldJson(string name, string? value)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString(name, value);
            writer.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    public static string CompleteJson(Completion? completion)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteNumber("start", completion?.ReplaceStart ?? 0);
            writer.WriteStartArray("items");
            foreach (var item in completion?.Items ?? [])
            {
                writer.WriteStartObject();
                writer.WriteString("value", item.Value);
                writer.WriteString("hint", item.Hint);
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
            writer.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static async Task TextAsync(HttpListenerResponse response, int status, string text)
    {
        response.StatusCode = status;
        response.ContentType = "text/plain; charset=utf-8";
        await WriteAsync(response.OutputStream, text);
    }

    private static async Task JsonAsync(HttpListenerResponse response, int status, string json)
    {
        response.StatusCode = status;
        response.ContentType = "application/json; charset=utf-8";
        response.AppendHeader("Cache-Control", "no-store");
        await WriteAsync(response.OutputStream, json);
    }

    private static Task WriteAsync(Stream output, string text)
    {
        return output.WriteAsync(Encoding.UTF8.GetBytes(text)).AsTask();
    }

    public void Dispose()
    {
        try
        {
            _stop.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
        try
        {
            _listener?.Stop();
            _listener?.Close();
        }
        catch (Exception e) when (e is HttpListenerException or ObjectDisposedException)
        {
        }
        _loop?.Wait(TimeSpan.FromSeconds(2));
        _stop.Dispose();
    }
}
