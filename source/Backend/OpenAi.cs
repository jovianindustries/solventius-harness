using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

using SolventiusHarness.Core;

namespace SolventiusHarness.Backend;

public class OpenAi(string? apiKey) : IInferenceBackend
{
    public const string Host = "api.openai.com";
    private const string ResponsesPath = "/v1/responses";
    private const string ModelsPath = "/v1/models";
    private static readonly string[] ChatPrefixes = ["gpt-", "chatgpt-", "o1", "o3", "o4"];
    private static readonly string[] NonChatParts = ["audio", "realtime", "tts", "transcribe", "image", "search", "embedding", "instruct"];
    private static readonly string[] OSeriesLevels = ["low", "medium", "high"];
    private static readonly string[] Gpt5Levels = ["minimal", "low", "medium", "high"];
    private static readonly string[] Gpt5PointLevels = ["none", "low", "medium", "high", "xhigh"];

    private readonly Lock _summaryLock = new();
    private bool _summaryRejected;

    public BackendType Type { get; } = BackendType.OpenAi;
    public string? ModelListError { get; private set; }

    private bool SummaryRejected
    {
        get
        {
            lock (_summaryLock)
            {
                return _summaryRejected;
            }
        }
        set
        {
            lock (_summaryLock)
            {
                _summaryRejected = value;
            }
        }
    }

    public Task<int?> GetCtxSizeAsync(HttpClient httpClient, string id, CancellationToken ct)
    {
        return Task.FromResult(KnownContextSize(id));
    }

    public async Task<AppModelInfo> GetAppModelInfoAsync(HttpClient httpClient, string id, CancellationToken ct)
    {
        var models = await GetAppModelInfoListAsync(httpClient, ct);
        return models.Find(m => m.Id == id) ?? new AppModelInfo { Id = id };
    }

    public async Task<List<AppModelInfo>> GetAppModelInfoListAsync(HttpClient httpClient, CancellationToken ct)
    {
        ModelListError = null;
        var list = await BackendHttp.GetJsonAsync(httpClient, ModelsPath, Json.Api.ServerModelDataSet, ct, AddApiKey, error => ModelListError = error);
        return list?.Data?
            .Where(m => IsChatModel(m.Id))
            .Select(m => ToAppModelInfo(m.Id!))
            .ToList() ?? [];
    }

    public async Task<ChatResult> SendChatAsync(HttpClient httpClient, ChatRequest request, ModelThinking? thinking, CancellationToken ct, IChatStream? stream = null)
    {
        bool includeSummary = !SummaryRejected;
        var result = await SendOnceAsync(httpClient, request, thinking, includeSummary, ct, stream);
        if (includeSummary && result.Status == 400 && !result.ContextExceeded && result.Error?.Contains("summary", StringComparison.OrdinalIgnoreCase) == true)
        {
            SummaryRejected = true;
            (stream as ReplyStream)?.ResetStart();
            result = await SendOnceAsync(httpClient, request, thinking, false, ct, stream);
        }
        return result;
    }

    private Task<ChatResult> SendOnceAsync(HttpClient httpClient, ChatRequest request, ModelThinking? thinking, bool includeSummary, CancellationToken ct, IChatStream? stream)
    {
        return BackendHttp.PostChatAsync(httpClient, ResponsesPath, () =>
        {
            var json = BuildRequest(request, thinking, includeSummary);
            if (stream is not null)
            {
                json["stream"] = true;
            }
            return json.ToJsonString();
        }, ParseResponse, "Bad response (no output)", ct, AddApiKey, stream is null ? null : new OpenAiResponsesStream(stream));
    }

    public static JsonObject BuildRequest(ChatRequest request, ModelThinking? thinking, bool includeSummary = false)
    {
        var instructions = new List<string>();
        var input = new JsonArray();

        foreach (var message in request.Messages ?? [])
        {
            if (message.Role == Role.System)
            {
                instructions.Add(message.Content ?? "");
                continue;
            }

            if (message.Role == Role.Tool)
            {
                if (message.Images is { Count: > 0 } toolImages)
                {
                    var outputParts = new JsonArray();
                    if (!string.IsNullOrEmpty(message.Content))
                    {
                        outputParts.Add((JsonNode)new JsonObject { ["type"] = "input_text", ["text"] = message.Content });
                    }
                    foreach (var image in toolImages)
                    {
                        outputParts.Add((JsonNode)new JsonObject { ["type"] = "input_image", ["image_url"] = image.DataUrl });
                    }
                    input.Add((JsonNode)new JsonObject { ["type"] = "function_call_output", ["call_id"] = message.ToolCallId, ["output"] = outputParts });
                }
                else
                {
                    input.Add((JsonNode)new JsonObject { ["type"] = "function_call_output", ["call_id"] = message.ToolCallId, ["output"] = message.Content ?? "" });
                }
                continue;
            }

            if (message.Role != Role.Assistant)
            {
                if (message.Images is { Count: > 0 })
                {
                    var parts = new JsonArray();
                    if (!string.IsNullOrEmpty(message.Content))
                    {
                        parts.Add((JsonNode)new JsonObject { ["type"] = "input_text", ["text"] = message.Content });
                    }
                    foreach (var image in message.Images)
                    {
                        parts.Add((JsonNode)new JsonObject { ["type"] = "input_image", ["image_url"] = image.DataUrl });
                    }
                    input.Add((JsonNode)new JsonObject { ["role"] = Role.User, ["content"] = parts });
                    continue;
                }
                input.Add((JsonNode)new JsonObject { ["role"] = Role.User, ["content"] = message.Content ?? "" });
                continue;
            }

            if (message.ResponseItems is { Count: > 0 })
            {
                foreach (var item in message.ResponseItems)
                {
                    input.Add(JsonNode.Parse(item.GetRawText()));
                }
                continue;
            }

            if (!string.IsNullOrEmpty(message.Content))
            {
                input.Add((JsonNode)new JsonObject { ["role"] = Role.Assistant, ["content"] = message.Content });
            }
            foreach (var call in message.ToolCalls ?? [])
            {
                input.Add((JsonNode)new JsonObject
                {
                    ["type"] = "function_call",
                    ["call_id"] = call.Id,
                    ["name"] = call.Function?.Name,
                    ["arguments"] = string.IsNullOrWhiteSpace(call.Function?.Arguments) ? "{}" : call.Function.Arguments,
                });
            }
        }

        var body = new JsonObject
        {
            ["model"] = request.Model,
            ["input"] = input,
            ["store"] = false,
            ["include"] = new JsonArray("reasoning.encrypted_content"),
        };
        if (instructions.Count > 0)
        {
            body["instructions"] = string.Join("\n\n", instructions);
        }
        if (request.MaxTokens != null)
        {
            body["max_output_tokens"] = request.MaxTokens;
        }

        if (request.Tools is { Count: > 0 })
        {
            var tools = new JsonArray();
            foreach (var tool in request.Tools)
            {
                tools.Add((JsonNode)new JsonObject
                {
                    ["type"] = "function",
                    ["name"] = tool.Function?.Name,
                    ["description"] = tool.Function?.Description,
                    ["parameters"] = tool.Function?.Parameters?.DeepClone() ?? new JsonObject { ["type"] = "object" },
                    ["strict"] = false,
                });
            }
            body["tools"] = tools;
        }
        if (request.ToolChoice == "none")
        {
            body["tool_choice"] = "none";
        }

        var effort = Effort(request.Model, thinking);
        bool requestSummary = includeSummary && effort != "none" && thinking?.Enabled != false && KnownThinkingLevels(request.Model) != null;
        if (effort != null || requestSummary)
        {
            var reasoning = new JsonObject();
            if (effort != null)
            {
                reasoning["effort"] = effort;
            }
            if (requestSummary)
            {
                reasoning["summary"] = "auto";
            }
            body["reasoning"] = reasoning;
        }

        return body;
    }

    public static ChatResponse? ParseResponse(string text)
    {
        var root = JsonNode.Parse(text);
        if (root?["output"] is not JsonArray output)
        {
            return null;
        }

        var reply = new StringBuilder();
        var reasoning = new StringBuilder();
        var items = new List<JsonElement>();
        var toolCalls = new List<ToolCall>();
        foreach (var item in output)
        {
            if (item is null)
            {
                continue;
            }
            using (var document = JsonDocument.Parse(item.ToJsonString()))
            {
                items.Add(document.RootElement.Clone());
            }
            switch ((string?)item["type"])
            {
                case "message":
                    foreach (var part in item["content"] as JsonArray ?? [])
                    {
                        switch ((string?)part?["type"])
                        {
                            case "output_text":
                                reply.Append((string?)part["text"]);
                                break;
                            case "refusal":
                                reply.Append($"(The model declined this request: {(string?)part["refusal"]})");
                                break;
                        }
                    }
                    break;
                case "reasoning":
                    foreach (var part in item["summary"] as JsonArray ?? [])
                    {
                        reasoning.Append((string?)part?["text"]);
                    }
                    break;
                case "function_call":
                    toolCalls.Add(new ToolCall
                    {
                        Id = (string?)item["call_id"],
                        Type = "function",
                        Function = new FunctionCall { Name = (string?)item["name"], Arguments = (string?)item["arguments"] ?? "{}" },
                    });
                    break;
            }
        }

        var finishReason = (string?)root["status"] == "incomplete"
            ? (string?)root["incomplete_details"]?["reason"] == "max_output_tokens" ? "length" : "incomplete"
            : toolCalls.Count > 0 ? "tool_calls" : "stop";

        var usage = root["usage"];
        return new ChatResponse
        {
            Id = (string?)root["id"],
            Model = (string?)root["model"],
            Usage = usage is null ? null : new Usage
            {
                PromptTokens = (int?)usage["input_tokens"],
                CompletionTokens = (int?)usage["output_tokens"],
                TotalTokens = (int?)usage["total_tokens"],
                PromptTokensDetails = new PromptTokensDetails { CachedTokens = (int?)usage["input_tokens_details"]?["cached_tokens"] },
            },
            Choices =
            [
                new Choice
                {
                    Index = 0,
                    FinishReason = finishReason,
                    Message = new Message
                    {
                        Role = Role.Assistant,
                        Content = reply.ToString(),
                        ReasoningContent = reasoning.Length > 0 ? reasoning.ToString() : null,
                        ToolCalls = toolCalls.Count > 0 ? toolCalls : null,
                        ResponseItems = items.Count > 0 ? items : null,
                    },
                },
            ],
        };
    }

    public static bool IsChatModel(string? id)
    {
        return !string.IsNullOrEmpty(id)
            && ChatPrefixes.Any(p => id.StartsWith(p, StringComparison.Ordinal))
            && !NonChatParts.Any(p => id.Contains(p, StringComparison.Ordinal));
    }

    public static int? KnownContextSize(string id)
    {
        if (id.StartsWith("gpt-6-luna", StringComparison.Ordinal))
        {
            return 1050000;
        }
        if (id.StartsWith("gpt-5", StringComparison.Ordinal))
        {
            return 272000;
        }
        if (id.StartsWith("gpt-4.1", StringComparison.Ordinal))
        {
            return 1047576;
        }
        if (id.StartsWith("gpt-4o", StringComparison.Ordinal))
        {
            return 128000;
        }
        if (id.StartsWith("o1", StringComparison.Ordinal) || id.StartsWith("o3", StringComparison.Ordinal) || id.StartsWith("o4", StringComparison.Ordinal))
        {
            return 200000;
        }
        return 272000;
    }

    public static List<string>? KnownThinkingLevels(string? id)
    {
        if (string.IsNullOrEmpty(id))
        {
            return null;
        }
        if (id.StartsWith("gpt-5.", StringComparison.Ordinal))
        {
            return [.. Gpt5PointLevels];
        }
        if (id == "gpt-5" || id.StartsWith("gpt-5-", StringComparison.Ordinal))
        {
            return [.. Gpt5Levels];
        }
        if (id.StartsWith("o1", StringComparison.Ordinal) || id.StartsWith("o3", StringComparison.Ordinal) || id.StartsWith("o4", StringComparison.Ordinal))
        {
            return [.. OSeriesLevels];
        }
        return null;
    }

    private static string? Effort(string? model, ModelThinking? thinking)
    {
        if (thinking?.Enabled == false)
        {
            var levels = KnownThinkingLevels(model);
            return levels?.Contains("none") == true ? "none"
                : levels?.Contains("minimal") == true ? "minimal"
                : null;
        }
        return string.IsNullOrEmpty(thinking?.Level) ? null : thinking.Level;
    }

    private void AddApiKey(HttpRequestMessage message)
    {
        if (!string.IsNullOrEmpty(apiKey))
        {
            message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        }
    }

    private static AppModelInfo ToAppModelInfo(string id)
    {
        var levels = KnownThinkingLevels(id);
        return new AppModelInfo
        {
            Id = id,
            Features = new AppModelFeatures { ToolCalling = true, Thinking = levels != null, ThinkingLevels = levels },
            InputSupport = new AppModelInputSupport { Text = true },
            OutputSupport = new AppModelOutputSupport { Text = true },
        };
    }
}
