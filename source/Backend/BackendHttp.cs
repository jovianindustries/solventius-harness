using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

using SolventiusHarness.Core;

namespace SolventiusHarness.Backend;

internal static class BackendHttp
{
    private static readonly string[] NonChatTypes = ["embedding", "embeddings", "rerank", "reranker", "speech-to-text", "text-to-speech", "transcription", "tts", "stt", "audio", "image", "text-to-image", "moderation"];

    internal const string TimedOut ="Request timed out. Raise request_timeout in settings.json if the model needs longer.";

    internal static async Task<ChatResult> PostChatAsync(HttpClient httpClient, string path, Func<string> body, Func<string, ChatResponse?> parse, string badResponse, CancellationToken ct, Action<HttpRequestMessage>? configure = null, IStreamAssembler? stream = null)
    {
        try
        {
            using var message = new HttpRequestMessage(HttpMethod.Post, path) { Content = new StringContent(body(), Encoding.UTF8, "application/json") };
            configure?.Invoke(message);
            var completion = stream is null ? HttpCompletionOption.ResponseContentRead : HttpCompletionOption.ResponseHeadersRead;
            using HttpResponseMessage resp = await httpClient.SendAsync(message, completion, ct);
            if (stream is not null && resp.IsSuccessStatusCode && IsEventStream(resp))
            {
                return await ReadStreamAsync(resp, stream, IdleTimeout(httpClient), badResponse, ct);
            }

            string text;
            if (stream is not null)
            {
                using var readCancel = CancellationTokenSource.CreateLinkedTokenSource(ct);
                readCancel.CancelAfter(IdleTimeout(httpClient));
                text = await resp.Content.ReadAsStringAsync(readCancel.Token);
            }
            else
            {
                text = await resp.Content.ReadAsStringAsync(ct);
            }
            if (!resp.IsSuccessStatusCode)
            {
                return RateLimit.Failure(resp, text);
            }

            return Checked(parse(text), $"{badResponse}: {text}", text);
        }
        catch (OperationCanceledException e) when (!ct.IsCancellationRequested)
        {
            return new ChatResult(null, TimedOut, null, e);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return new ChatResult(null, $"Request failed: {e.Message}", null, e);
        }
    }

    internal static bool IsEventStream(HttpResponseMessage resp)
    {
        return string.Equals(resp.Content.Headers.ContentType?.MediaType, "text/event-stream", StringComparison.OrdinalIgnoreCase);
    }

    internal static TimeSpan IdleTimeout(HttpClient httpClient)
    {
        return httpClient.Timeout == Timeout.InfiniteTimeSpan || httpClient.Timeout <= TimeSpan.Zero ? TimeSpan.FromSeconds(600) : httpClient.Timeout;
    }

    internal static async Task<ChatResult> ReadStreamAsync(HttpResponseMessage resp, IStreamAssembler stream, TimeSpan idle, string badResponse, CancellationToken ct)
    {
        using var idleCancel = CancellationTokenSource.CreateLinkedTokenSource(ct);
        idleCancel.CancelAfter(idle);
        try
        {
            await using Stream body = await resp.Content.ReadAsStreamAsync(idleCancel.Token);
            await foreach (var item in SseReader.ReadAsync(body, idleCancel.Token))
            {
                idleCancel.CancelAfter(idle);
                if (!stream.Add(item))
                {
                    break;
                }
            }
        }
        catch (OperationCanceledException e) when (!ct.IsCancellationRequested)
        {
            return new ChatResult(null, TimedOut, null, e);
        }
        if (stream.Error is { } error)
        {
            return new ChatResult(null, error, null, null, null, ContextLimit.IsExceeded(400, error));
        }
        return Checked(stream.Finish(), $"{badResponse} (the stream ended without an answer)", "(stream)");
    }

    internal static ChatResult Checked(ChatResponse? response, string badResponse, string text)
    {
        if (response?.Choices?.FirstOrDefault()?.Message is not { } reply)
        {
            return new ChatResult(null, badResponse);
        }

        var toolCalls = reply.ToolCalls ?? [];
        if (toolCalls.Any(c => string.IsNullOrEmpty(c?.Function?.Name)))
        {
            return new ChatResult(null, $"Bad response (tool call without a name): {text}");
        }
        foreach (ToolCall call in toolCalls)
        {
            if (string.IsNullOrWhiteSpace(call.Function!.Arguments))
            {
                call.Function.Arguments = "{}";
            }
        }

        return new ChatResult(response);
    }

    internal const int ErrorExcerptLength = 200;

    internal static Task<T?> GetJsonAsync<T>(HttpClient httpClient, string path, JsonTypeInfo<T> typeInfo, CancellationToken ct, Action<HttpRequestMessage>? configure = null, Action<string>? onError = null)
    {
        return SendJsonAsync(httpClient, HttpMethod.Get, path, null, typeInfo, ct, configure, onError);
    }

    internal static Task<T?> PostJsonAsync<T>(HttpClient httpClient, string path, string body, JsonTypeInfo<T> typeInfo, CancellationToken ct, Action<HttpRequestMessage>? configure = null, Action<string>? onError = null)
    {
        return SendJsonAsync(httpClient, HttpMethod.Post, path, body, typeInfo, ct, configure, onError);
    }

    private static async Task<T?> SendJsonAsync<T>(HttpClient httpClient, HttpMethod method, string path, string? body, JsonTypeInfo<T> typeInfo, CancellationToken ct, Action<HttpRequestMessage>? configure, Action<string>? onError)
    {
        var request = new HttpRequestMessage(method, path);
        if (body is not null)
        {
            request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        }
        configure?.Invoke(request);
        try
        {
            using (request)
            {
                using var resp = await httpClient.SendAsync(request, ct);
                if (!resp.IsSuccessStatusCode)
                {
                    if (onError is not null)
                    {
                        string errorBody = await resp.Content.ReadAsStringAsync(ct);
                        onError($"HTTP {(int)resp.StatusCode}{(string.IsNullOrWhiteSpace(errorBody) ? "" : $": {Excerpt(errorBody)}")}");
                    }
                    return default;
                }

                string text = await resp.Content.ReadAsStringAsync(ct);
                return JsonSerializer.Deserialize(text, typeInfo);
            }
        }
        catch (Exception e) when (!ct.IsCancellationRequested && e is HttpRequestException or IOException or JsonException or TaskCanceledException or InvalidOperationException)
        {
            onError?.Invoke(Excerpt(e.Message));
            return default;
        }
    }

    internal static string Excerpt(string text)
    {
        string flat = string.Join(' ', Secrets.Hide(text).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return flat.Length <= ErrorExcerptLength ? flat : flat[..ErrorExcerptLength] + "…";
    }

    internal static Task<ServerModelDataSet?> GetServerModelsAsync(HttpClient httpClient, CancellationToken ct, Action<string>? onError = null)
    {
        return GetJsonAsync(httpClient, "v1/models", Json.Api.ServerModelDataSet, ct, onError: onError);
    }

    internal static async Task<ServerModelData?> FindServerModelAsync(HttpClient httpClient, string id, CancellationToken ct)
    {
        var dataSet = await GetServerModelsAsync(httpClient, ct);
        return dataSet?.Data?.Find(m => m.Id == id);
    }

    internal static async Task<List<AppModelInfo>> GetAppModelInfoListAsync(HttpClient httpClient, CancellationToken ct, Action<string>? onError = null)
    {
        var dataSet = await GetServerModelsAsync(httpClient, ct, onError);
        return dataSet?.Data?
            .Where(m => !string.IsNullOrEmpty(m.Id) && !IsNonChatType(m.ModelType))
            .Select(ToAppModelInfo)
            .ToList() ?? [];
    }

    internal static bool IsNonChatType(string? modelType)
    {
        return !string.IsNullOrEmpty(modelType) && NonChatTypes.Contains(modelType.Trim().ToLowerInvariant());
    }

    internal static async Task<AppModelInfo> GetAppModelInfoAsync(HttpClient httpClient, string id, CancellationToken ct)
    {
        var model = await FindServerModelAsync(httpClient, id, ct);
        return model != null ? ToAppModelInfo(model) : new AppModelInfo { Id = id };
    }

    internal static AppModelInfo ToAppModelInfo(ServerModelData model)
    {
        var input = model.Architecture?.InputModalities;
        var output = model.Architecture?.OutputModalities;
        return new AppModelInfo
        {
            Id = model.Id,
            Features = new AppModelFeatures
            {
                ToolCalling = TrueOrNull(model.Capabilities?.FunctionCalling == true),
            },
            InputSupport = new AppModelInputSupport
            {
                Text = TrueOrNull(input?.Contains("text") == true),
                Vision = TrueOrNull(model.Capabilities?.Vision == true || input?.Contains("image") == true),
                Audio = TrueOrNull(input?.Contains("audio") == true),
                Video = TrueOrNull(input?.Contains("video") == true),
            },
            OutputSupport = new AppModelOutputSupport
            {
                Text = TrueOrNull(output?.Contains("text") == true),
                ImageGeneration = TrueOrNull(output?.Contains("image") == true),
                Audio = TrueOrNull(output?.Contains("audio") == true),
            },
        };
    }

    internal static int? Positive(int? value)
    {
        return value > 0 ? value : null;
    }

    internal static bool? TrueOrNull(bool value)
    {
        return value ? true : null;
    }
}
