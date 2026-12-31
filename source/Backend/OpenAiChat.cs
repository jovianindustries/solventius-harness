using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

using SolventiusHarness.Core;

namespace SolventiusHarness.Backend;

internal static class OpenAiChat
{
    internal const string LocalPath = "v1/chat/completions";

    internal static Task<ChatResult> SendLocalAsync(HttpClient httpClient, ChatRequest request, ModelThinking? thinking, CancellationToken ct, IChatStream? stream = null)
    {
        var local = request with
        {
            ReasoningEffort = null,
            ChatTemplateKwargs = thinking is null ? null : new ChatTemplateKwargs { EnableThinking = thinking.Enabled, ReasoningEffort = thinking.Enabled == false ? "off" : thinking.Level },
        };
        return SendAsync(httpClient, LocalPath, local, ct, null, stream);
    }

    internal static void DropNullExtras(ChatRequest request)
    {
        foreach (Message message in request.Messages ?? [])
        {
            if (message.Extra is null)
            {
                continue;
            }

            foreach (string key in message.Extra.Where(e => e.Value.ValueKind == JsonValueKind.Null).Select(e => e.Key).ToList())
            {
                message.Extra.Remove(key);
            }
        }
    }

    internal static string BuildBody(ChatRequest request)
    {
        if (request.Messages?.Any(m => m.Images?.Count > 0) != true)
        {
            return JsonSerializer.Serialize(request, Json.Api.ChatRequest);
        }

        JsonNode root = JsonSerializer.SerializeToNode(request, Json.Api.ChatRequest)!;
        JsonArray messages = root["messages"]!.AsArray();
        var nodes = messages.ToList();
        messages.Clear();
        var toolImages = new List<ImagePart>();
        for (int i = 0; i < nodes.Count; i++)
        {
            var message = request.Messages[i];
            if (message.Role != Role.Tool && toolImages.Count > 0)
            {
                messages.Add((JsonNode)new JsonObject { ["role"] = Role.User, ["content"] = Parts(ToolImagesText, toolImages) });
                toolImages.Clear();
            }
            if (message.Images is { Count: > 0 } images)
            {
                if (message.Role == Role.Tool)
                {
                    toolImages.AddRange(images);
                }
                else
                {
                    nodes[i]!["content"] = Parts(message.Content, images);
                }
            }
            messages.Add(nodes[i]);
        }
        if (toolImages.Count > 0)
        {
            messages.Add((JsonNode)new JsonObject { ["role"] = Role.User, ["content"] = Parts(ToolImagesText, toolImages) });
        }
        return root.ToJsonString(Json.Api.Options);
    }

    internal const string ToolImagesText = "The images returned by the tool calls above:";

    private static JsonArray Parts(string? text, IEnumerable<ImagePart> images)
    {
        var parts = new JsonArray();
        if (!string.IsNullOrEmpty(text))
        {
            parts.Add((JsonNode)new JsonObject { ["type"] = "text", ["text"] = text });
        }
        foreach (ImagePart image in images)
        {
            parts.Add((JsonNode)new JsonObject
            {
                ["type"] = "image_url",
                ["image_url"] = new JsonObject { ["url"] = image.DataUrl }
            });
        }
        return parts;
    }

    private static readonly HashSet<(string BaseAddress, string Model)> StreamOptionsRejected = [];

    internal static async Task<ChatResult> SendAsync(HttpClient httpClient, string path, ChatRequest request, CancellationToken ct, Action<HttpRequestMessage>? configure = null, IChatStream? stream = null)
    {
        if (stream is null)
        {
            return await PostAsync(httpClient, path, request with { Stream = null, StreamOptions = null }, ct, configure, null);
        }

        var key = (httpClient.BaseAddress?.AbsoluteUri ?? "", request.Model ?? "");
        bool withUsage;
        lock (StreamOptionsRejected)
        {
            withUsage = !StreamOptionsRejected.Contains(key);
        }
        var streamed = request with { Stream = true, StreamOptions = withUsage ? new StreamOptions { IncludeUsage = true } : null };
        ChatResult result = await PostAsync(httpClient, path, streamed, ct, configure, new OpenAiStream(stream));
        if (withUsage && result.Status is 400 or 422 && !result.ContextExceeded && result.Error?.Contains("stream_options", StringComparison.OrdinalIgnoreCase) == true)
        {
            lock (StreamOptionsRejected)
            {
                StreamOptionsRejected.Add(key);
            }
            (stream as ReplyStream)?.ResetStart();
            result = await PostAsync(httpClient, path, streamed with { StreamOptions = null }, ct, configure, new OpenAiStream(stream));
        }
        return result;
    }

    private static Task<ChatResult> PostAsync(HttpClient httpClient, string path, ChatRequest request, CancellationToken ct, Action<HttpRequestMessage>? configure, IStreamAssembler? stream)
    {
        return BackendHttp.PostChatAsync(httpClient, path, () =>
        {
            DropNullExtras(request);
            return BuildBody(request);
        }, text => JsonSerializer.Deserialize(text, Json.Api.ChatResponse), "Bad response (no choices/message)", ct, configure, stream);
    }
}
