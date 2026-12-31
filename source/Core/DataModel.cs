using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace SolventiusHarness.Core;

public record Role(string Name)
{
    public static string System => "system";
    public static string User => "user";
    public static string Assistant => "assistant";
    public static string Tool => "tool";
}

public record ChatRequest
{
    public List<Message>? Messages { get; set; }
    public string? Model { get; set; }
    public int? MaxTokens { get; set; }
    public List<Tool>? Tools { get; set; }
    public string? ToolChoice { get; set; }
    public bool? ParallelToolCalls { get; set; }
    public ChatTemplateKwargs? ChatTemplateKwargs { get; set; }
    public string? ReasoningEffort { get; set; }
    public bool? Stream { get; set; }
    public StreamOptions? StreamOptions { get; set; }
}

public record ChatTemplateKwargs
{
    public bool? EnableThinking { get; set; }
    public string? ReasoningEffort { get; set; }
}

public record StreamOptions
{
    public bool? IncludeUsage { get; set; }
}

public record ChatResponse
{
    public string? Id { get; set; }
    public List<Choice>? Choices { get; set; }
    public long? Created { get; set; }
    public string? Model { get; set; }
    public string? SystemFingerprint { get; set; }
    public string? Object { get; set; }
    public Usage? Usage { get; set; }
    public Timings? Timings { get; set; }
}

public record Message
{
    [JsonExtensionData] //Any field not declared ends up in Extra and is written back out when you serialize
    public Dictionary<string, JsonElement>? Extra { get; set; }
    public string? Role { get; set; }
    public string? Content { get; set; }
    public string? ReasoningContent { get; set; }
    public IReadOnlyList<ToolCall>? ToolCalls { get; set; }
    public string? ToolCallId { get; set; }
    [JsonIgnore]
    public IReadOnlyList<JsonElement>? ThinkingBlocks { get; set; }
    [JsonIgnore]
    public IReadOnlyList<JsonElement>? ResponseItems { get; set; }
    [JsonIgnore]
    public IReadOnlyList<ImagePart>? Images { get; set; }
}

public record Choice
{
    public string? FinishReason { get; set; }
    public int? Index { get; set; }
    public Message? Message { get; set; }
}

public record Timings
{
    public int? CacheN { get; set; }
    public int? PromptN { get; set; }
    public double? PromptMs { get; set; }
    public double? PromptPerTokenMs { get; set; }
    public double? PromptPerSecond { get; set; }
    public int? PredictedN { get; set; }
    public double? PredictedMs { get; set; }
    public double? PredictedPerTokenMs { get; set; }
    public double? PredictedPerSecond { get; set; }
    public int? DraftN { get; set; }
    public int? DraftNAccepted { get; set; }
    [JsonIgnore]
    public double? TtftMs { get; set; }
}

public record Usage
{
    public int? CompletionTokens { get; set; }
    public int? PromptTokens { get; set; }
    public int? TotalTokens { get; set; }
    public PromptTokensDetails? PromptTokensDetails { get; set; }
}

public record PromptTokensDetails
{
    public int? CachedTokens { get; set; }
}

public record FunctionDefinition
{
    public string? Name { get; set; }
    public string? Description { get; set; }
    public JsonObject? Parameters { get; set; }
}

public record Tool
{
    public string? Type { get; set; }
    public FunctionDefinition? Function { get; set; }
}

public record ToolCall
{
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; set; }
    public string? Id { get; set; }
    public string? Type { get; set; }
    public FunctionCall? Function { get; set; }
}

public record FunctionCall
{
    public string? Name { get; set; }
    public string? Arguments { get; set; }
}

public record ImagePart
{
    public string? MediaType { get; set; }
    public string? Base64 { get; set; }
    public string DataUrl => field ??= $"data:{MediaType};base64,{Base64}";
    public string? Name { get; set; }
    public int Bytes { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }

}
