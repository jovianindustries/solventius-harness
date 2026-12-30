using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;

using SolventiusHarness.Backend;
using SolventiusHarness.Core;

namespace SolventiusHarness.Mcp;

public sealed class HttpTransport(HttpClient http, Uri url, IReadOnlyDictionary<string, string> headers, Action<string>? log) : IMcpTransport
{
    public const string SessionHeader = "Mcp-Session-Id";
    public const string VersionHeader = "MCP-Protocol-Version";

    private volatile string? _sessionId;
    private volatile bool _closed;

    public string? ProtocolVersion { get; set; }
    public bool IsOpen => !_closed;
    public string? SessionId => _sessionId;

    public async Task<JsonObject> RequestAsync(JsonObject message, CancellationToken ct)
    {
        string id = JsonRpc.IdKey(message) ?? throw new ArgumentException("request without id");
        using var response = await PostAsync(message, ct);
        try
        {
            return await ReadReplyAsync(response, id, ct);
        }
        catch (Exception e) when (e is IOException or HttpRequestException or ObjectDisposedException)
        {
            _closed = true;
            throw new McpTransportException($"the connection broke while reading the answer ({e.Message})", delivered: true, e);
        }
    }

    private async Task<JsonObject> ReadReplyAsync(HttpResponseMessage response, string id, CancellationToken ct)
    {
        await CheckStatusAsync(response, ct);
        var mediaType = response.Content.Headers.ContentType?.MediaType ?? "";
        if (mediaType.Equals("text/event-stream", StringComparison.OrdinalIgnoreCase))
        {
            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            await foreach (var data in SseReader.ReadEventsAsync(stream, ct))
            {
                if (JsonRpc.ParseObject(data) is not { } item)
                {
                    continue;
                }
                if (JsonRpc.IsResponse(item) && JsonRpc.IdKey(item) == id)
                {
                    return item;
                }
                await HandleOtherAsync(item, ct);
            }
            throw new McpTransportException("the server closed the event stream without an answer", delivered: true);
        }
        string body = await response.Content.ReadAsStringAsync(ct);
        JsonNode? parsed;
        try
        {
            parsed = JsonNode.Parse(body);
        }
        catch (System.Text.Json.JsonException)
        {
            throw new McpTransportException($"the answer is not JSON: {Secrets.Hide(Cut(body))}", delivered: true);
        }
        IEnumerable<JsonObject> items = parsed switch
        {
            JsonObject single => [single],
            JsonArray batch => batch.OfType<JsonObject>(),
            _ => []
        };
        foreach (var item in items)
        {
            if (JsonRpc.IsResponse(item) && JsonRpc.IdKey(item) == id)
            {
                return item;
            }
        }
        throw new McpTransportException($"the answer has no reply to request {id}: {Secrets.Hide(Cut(body))}", delivered: true);
    }

    public async Task NotifyAsync(JsonObject message, CancellationToken ct)
    {
        using var response = await PostAsync(message, ct);
        await CheckStatusAsync(response, ct);
    }

    private async Task HandleOtherAsync(JsonObject item, CancellationToken ct)
    {
        if (JsonRpc.IsServerRequest(item))
        {
            try
            {
                using var answer = await PostAsync(JsonRpc.AnswerServerRequest(item), ct, closeOnError: false);
            }
            catch (McpTransportException)
            {
            }
            return;
        }
        log?.Invoke($"MCP {url.Authority}: {Secrets.Hide(Cut(item.ToJsonString()))}");
    }

    private async Task<HttpResponseMessage> PostAsync(JsonObject message, CancellationToken ct, bool closeOnError = true)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(message.ToJsonString(), new UTF8Encoding(false), "application/json")
        };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        AddHeaders(request);
        try
        {
            return await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        }
        catch (HttpRequestException e)
        {
            if (closeOnError)
            {
                _closed = true;
            }
            bool refused = e.InnerException is SocketException { SocketErrorCode: SocketError.ConnectionRefused or SocketError.HostNotFound or SocketError.HostUnreachable or SocketError.NetworkUnreachable }
                || e.HttpRequestError is HttpRequestError.ConnectionError or HttpRequestError.NameResolutionError;
            throw new McpTransportException($"{url} does not answer ({e.Message})", delivered: !refused, e);
        }
    }

    private void AddHeaders(HttpRequestMessage request)
    {
        foreach (var (name, value) in headers)
        {
            request.Headers.TryAddWithoutValidation(name, value);
        }
        if (_sessionId != null)
        {
            request.Headers.TryAddWithoutValidation(SessionHeader, _sessionId);
        }
        if (ProtocolVersion != null)
        {
            request.Headers.TryAddWithoutValidation(VersionHeader, ProtocolVersion);
        }
    }

    private async Task CheckStatusAsync(HttpResponseMessage response, CancellationToken ct)
    {
        if (response.Headers.TryGetValues(SessionHeader, out var values) && values.FirstOrDefault() is { Length: > 0 } session)
        {
            _sessionId = session;
        }
        if (response.IsSuccessStatusCode)
        {
            return;
        }
        if (response.StatusCode == HttpStatusCode.NotFound && _sessionId != null)
        {
            _sessionId = null;
            _closed = true;
            throw new McpTransportException("the server no longer knows this session (did the app restart?)", delivered: false);
        }
        string body = "";
        try
        {
            body = await response.Content.ReadAsStringAsync(ct);
        }
        catch (Exception e) when (e is HttpRequestException or IOException)
        {
        }
        bool delivered = response.StatusCode is not (HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed or HttpStatusCode.UnsupportedMediaType);
        string hint = response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden ? " (the server wants a token: add it with /mcp add or in headers)" : "";
        throw new McpTransportException($"HTTP {(int)response.StatusCode} {response.ReasonPhrase}{hint}{(body.Length > 0 ? ": " + Secrets.Hide(Cut(body)) : "")}", delivered);
    }

    private static string Cut(string text)
    {
        text = text.Trim();
        return text.Length <= 300 ? text : text[..300] + "…";
    }

    public async ValueTask DisposeAsync()
    {
        _closed = true;
        if (_sessionId is null)
        {
            return;
        }
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(1));
            using var request = new HttpRequestMessage(HttpMethod.Delete, url);
            AddHeaders(request);
            using var response = await http.SendAsync(request, cts.Token);
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or ObjectDisposedException)
        {
        }
        _sessionId = null;
    }
}
