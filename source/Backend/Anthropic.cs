using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

using SolventiusHarness.Core;

namespace SolventiusHarness.Backend;

public record AnthropicModelList
{
    public List<AnthropicModel>? Data { get; set; }
}

public record AnthropicModel
{
    public string? Id { get; set; }
    public int? MaxInputTokens { get; set; }
    public int? MaxTokens { get; set; }
    public JsonElement? Capabilities { get; set; }
}

public class Anthropic(string? apiKey) : IInferenceBackend
{
    public const string Host = "api.anthropic.com";
    public const string ApiVersion = "2023-06-01";
    public const int DefaultMaxTokens = 16000;
    private const string MessagesPath = "v1/messages";
    private const string ModelsPath = "v1/models";

    private readonly HashSet<string> _thinkingTypeRejected = [];

    public BackendType Type { get; } = BackendType.Anthropic;
    public string? ModelListError { get; private set; }

    private bool IsThinkingTypeRejected(string model)
    {
        lock (_thinkingTypeRejected)
        {
            return _thinkingTypeRejected.Contains(model);
        }
    }

    public async Task<int?> GetCtxSizeAsync(HttpClient httpClient, string id, CancellationToken ct)
    {
        var model = await BackendHttp.GetJsonAsync(httpClient, $"{ModelsPath}/{id}", Json.Api.AnthropicModel, ct, AddHeaders);
        return BackendHttp.Positive(model?.MaxInputTokens);
    }

    public async Task<AppModelInfo> GetAppModelInfoAsync(HttpClient httpClient, string id, CancellationToken ct)
    {
        var model = await BackendHttp.GetJsonAsync(httpClient, $"{ModelsPath}/{id}", Json.Api.AnthropicModel, ct, AddHeaders);
        return model?.Id != null ? ToAppModelInfo(model) : new AppModelInfo { Id = id };
    }

    public async Task<List<AppModelInfo>> GetAppModelInfoListAsync(HttpClient httpClient, CancellationToken ct)
    {
        ModelListError = null;
        var list = await BackendHttp.GetJsonAsync(httpClient, $"{ModelsPath}?limit=1000", Json.Api.AnthropicModelList, ct, AddHeaders, error => ModelListError = error);
        return list?.Data?
            .Where(m => !string.IsNullOrEmpty(m.Id))
            .Select(ToAppModelInfo)
            .ToList() ?? [];
    }

    public async Task<ChatResult> SendChatAsync(HttpClient httpClient, ChatRequest request, ModelThinking? thinking, CancellationToken ct, IChatStream? stream = null)
    {
        if (thinking?.Enabled != null && request.Model != null && IsThinkingTypeRejected(request.Model))
        {
            thinking = thinking with { Enabled = null };
        }

        var result = await SendOnceAsync(httpClient, request, thinking, ct, stream);
        if (result.Status == 400 && !result.ContextExceeded && thinking?.Enabled != null && result.Error?.Contains("thinking", StringComparison.OrdinalIgnoreCase) == true)
        {
            if (request.Model != null)
            {
                lock (_thinkingTypeRejected)
                {
                    _thinkingTypeRejected.Add(request.Model);
                }
            }
            (stream as ReplyStream)?.ResetStart();
            result = await SendOnceAsync(httpClient, request, thinking with { Enabled = null }, ct, stream);
            var notice = thinking.Enabled == false
                ? $"{request.Model} can't turn thinking off; using its default. Use /thinking low to make it think less."
                : $"{request.Model} does not accept /thinking on; using its default.";
            return result with { Notice = notice };
        }
        return result;
    }

    private Task<ChatResult> SendOnceAsync(HttpClient httpClient, ChatRequest request, ModelThinking? thinking, CancellationToken ct, IChatStream? stream)
    {
        return BackendHttp.PostChatAsync(httpClient, MessagesPath, () => Body(request, thinking, stream != null), ParseResponse, "Bad response (no content)", ct, AddHeaders, stream is null ? null : new AnthropicStream(stream));
    }

    private static string Body(ChatRequest request, ModelThinking? thinking, bool stream)
    {
        var body = BuildRequest(request, thinking);
        if (stream)
        {
            body["stream"] = true;
        }
        return body.ToJsonString();
    }

    public static JsonObject BuildRequest(ChatRequest request, ModelThinking? thinking)
    {
        var system = new List<string>();
        var messages = new JsonArray();
        string? lastRole = null;
        JsonArray? lastContent = null;

        foreach (var message in request.Messages ?? [])
        {
            if (message.Role == Role.System)
            {
                system.Add(message.Content ?? "");
                continue;
            }

            var role = message.Role == Role.Assistant ? Role.Assistant : Role.User;
            var blocks = ToBlocks(message);
            if (blocks.Count == 0)
            {
                continue;
            }

            if (role == lastRole && lastContent != null)
            {
                foreach (var block in blocks)
                {
                    lastContent.Add(block);
                }
                continue;
            }

            lastRole = role;
            lastContent = new JsonArray([.. blocks]);
            messages.Add((JsonNode)new JsonObject { ["role"] = role, ["content"] = lastContent });
        }

        var body = new JsonObject
        {
            ["model"] = request.Model,
            ["max_tokens"] = request.MaxTokens ?? DefaultMaxTokens,
            ["cache_control"] = new JsonObject { ["type"] = "ephemeral" },
            ["messages"] = messages,
        };
        if (system.Count > 0)
        {
            body["system"] = string.Join("\n\n", system);
        }

        if (request.Tools is { Count: > 0 })
        {
            var tools = new JsonArray();
            foreach (var tool in request.Tools)
            {
                tools.Add((JsonNode)new JsonObject
                {
                    ["name"] = tool.Function?.Name,
                    ["description"] = tool.Function?.Description,
                    ["input_schema"] = tool.Function?.Parameters?.DeepClone() ?? new JsonObject { ["type"] = "object" },
                });
            }
            body["tools"] = tools;
        }
        if (request.ToolChoice == "none" && request.Tools is { Count: > 0 })
        {
            body["tool_choice"] = new JsonObject { ["type"] = "none" };
        }

        if (thinking?.Enabled == true)
        {
            body["thinking"] = new JsonObject { ["type"] = "adaptive", ["display"] = "summarized" };
        }
        else if (thinking?.Enabled == false)
        {
            body["thinking"] = new JsonObject { ["type"] = "disabled" };
        }
        if (!string.IsNullOrEmpty(thinking?.Level))
        {
            body["output_config"] = new JsonObject { ["effort"] = thinking.Level };
        }

        return body;
    }

    public static ChatResponse? ParseResponse(string text)
    {
        var root = JsonNode.Parse(text);
        if (root?["content"] is not JsonArray content)
        {
            return null;
        }

        var reply = new StringBuilder();
        var reasoning = new StringBuilder();
        var thinkingBlocks = new List<JsonElement>();
        var toolCalls = new List<ToolCall>();
        foreach (var block in content)
        {
            switch ((string?)block?["type"])
            {
                case "text":
                    reply.Append((string?)block["text"]);
                    break;
                case "thinking":
                    reasoning.Append((string?)block["thinking"]);
                    using (var document = JsonDocument.Parse(block.ToJsonString()))
                    {
                        thinkingBlocks.Add(document.RootElement.Clone());
                    }
                    break;
                case "redacted_thinking":
                    using (var document = JsonDocument.Parse(block.ToJsonString()))
                    {
                        thinkingBlocks.Add(document.RootElement.Clone());
                    }
                    break;
                case "tool_use":
                    toolCalls.Add(new ToolCall
                    {
                        Id = (string?)block["id"],
                        Type = "function",
                        Function = new FunctionCall { Name = (string?)block["name"], Arguments = block["input"]?.ToJsonString() ?? "{}" },
                    });
                    break;
            }
        }

        var stopReason = (string?)root["stop_reason"];
        if (stopReason == "refusal" && reply.Length == 0)
        {
            reply.Append("(The model declined this request.)");
        }

        var usage = root["usage"];
        return new ChatResponse
        {
            Id = (string?)root["id"],
            Model = (string?)root["model"],
            Usage = usage is null ? null : new Usage
            {
                PromptTokens = ((int?)usage["input_tokens"] ?? 0) + ((int?)usage["cache_read_input_tokens"] ?? 0) + ((int?)usage["cache_creation_input_tokens"] ?? 0),
                CompletionTokens = (int?)usage["output_tokens"],
                PromptTokensDetails = new PromptTokensDetails { CachedTokens = (int?)usage["cache_read_input_tokens"] },
            },
            Choices =
            [
                new Choice
                {
                    Index = 0,
                    FinishReason = stopReason,
                    Message = new Message
                    {
                        Role = Role.Assistant,
                        Content = reply.ToString(),
                        ReasoningContent = reasoning.Length > 0 ? reasoning.ToString() : null,
                        ToolCalls = toolCalls.Count > 0 ? toolCalls : null,
                        ThinkingBlocks = thinkingBlocks.Count > 0 ? thinkingBlocks : null,
                    },
                },
            ],
        };
    }

    private static List<JsonNode> ToBlocks(Message message)
    {
        var blocks = new List<JsonNode>();
        if (message.Role == Role.Tool)
        {
            var result = new JsonObject { ["type"] = "tool_result", ["tool_use_id"] = message.ToolCallId };
            if (message.Images is { Count: > 0 } images)
            {
                var content = new JsonArray();
                if (!string.IsNullOrEmpty(message.Content))
                {
                    content.Add((JsonNode)new JsonObject { ["type"] = "text", ["text"] = message.Content });
                }
                foreach (var image in images)
                {
                    content.Add((JsonNode)new JsonObject
                    {
                        ["type"] = "image",
                        ["source"] = new JsonObject { ["type"] = "base64", ["media_type"] = image.MediaType, ["data"] = image.Base64 },
                    });
                }
                result["content"] = content;
            }
            else if (!string.IsNullOrEmpty(message.Content))
            {
                result["content"] = message.Content;
            }
            blocks.Add(result);
            return blocks;
        }

        foreach (var thinking in message.ThinkingBlocks ?? [])
        {
            blocks.Add(JsonNode.Parse(thinking.GetRawText())!);
        }
        foreach (var image in message.Images ?? [])
        {
            blocks.Add(new JsonObject
            {
                ["type"] = "image",
                ["source"] = new JsonObject { ["type"] = "base64", ["media_type"] = image.MediaType, ["data"] = image.Base64 },
            });
        }
        if (!string.IsNullOrEmpty(message.Content))
        {
            blocks.Add(new JsonObject { ["type"] = "text", ["text"] = message.Content });
        }
        foreach (var call in message.ToolCalls ?? [])
        {
            blocks.Add(new JsonObject
            {
                ["type"] = "tool_use",
                ["id"] = call.Id,
                ["name"] = call.Function?.Name,
                ["input"] = ParseArguments(call.Function?.Arguments),
            });
        }
        return blocks;
    }

    private static JsonNode ParseArguments(string? arguments)
    {
        try
        {
            return JsonNode.Parse(string.IsNullOrWhiteSpace(arguments) ? "{}" : arguments) as JsonObject ?? new JsonObject();
        }
        catch (JsonException)
        {
            return new JsonObject();
        }
    }

    private void AddHeaders(HttpRequestMessage message)
    {
        if (!string.IsNullOrEmpty(apiKey))
        {
            message.Headers.Add("x-api-key", apiKey);
        }
        message.Headers.Add("anthropic-version", ApiVersion);
    }

    private static AppModelInfo ToAppModelInfo(AnthropicModel model)
    {
        return new AppModelInfo
        {
            Id = model.Id,
            Features = new AppModelFeatures
            {
                ToolCalling = true,
                Thinking = Supported(model.Capabilities, "thinking"),
                ThinkingLevels = EffortLevels(model.Capabilities),
            },
            InputSupport = new AppModelInputSupport
            {
                Text = true,
                Vision = Supported(model.Capabilities, "image_input"),
                Documents = Supported(model.Capabilities, "pdf_input"),
            },
            OutputSupport = new AppModelOutputSupport { Text = true },
        };
    }

    private static List<string>? EffortLevels(JsonElement? capabilities)
    {
        if (capabilities is not { ValueKind: JsonValueKind.Object } caps
            || !caps.TryGetProperty("effort", out var effort)
            || effort.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var levels = new List<string>();
        foreach (var level in effort.EnumerateObject())
        {
            if (level.Value.ValueKind == JsonValueKind.Object
                && level.Value.TryGetProperty("supported", out var supported)
                && supported.ValueKind == JsonValueKind.True)
            {
                levels.Add(level.Name);
            }
        }
        return levels.Count > 0 ? levels : null;
    }

    private static bool? Supported(JsonElement? capabilities, string name)
    {
        if (capabilities is not { ValueKind: JsonValueKind.Object } caps
            || !caps.TryGetProperty(name, out var capability)
            || capability.ValueKind != JsonValueKind.Object
            || !capability.TryGetProperty("supported", out var supported)
            || supported.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
        {
            return null;
        }
        return supported.GetBoolean();
    }
}
