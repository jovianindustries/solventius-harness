using System.Text.Json.Serialization;

namespace SolventiusHarness;

public record HarnessSettings
{
    public UserSettings UserSettings { get; set; } = new();
    public AppState AppState { get; set; } = new();

    public bool AutoCompactFor(string? model)
    {
        return model != null && AppState.ModelAutoCompact.TryGetValue(model, out var enabled) ? enabled : UserSettings.AutoCompact;
    }
}

public record AppState
{
    public string? ActiveModel { get; set; }
    [JsonIgnore]
    public ModelConfig? ActiveModelConfig { get; set; }
    public Dictionary<string, ModelThinking> ModelThinking { get; set; } = [];
    public Dictionary<string, bool> ModelAutoCompact { get; set; } = [];
}

public record ModelThinking
{
    public bool? Enabled { get; set; }
    public string? Level { get; set; }

    public static string Label(ModelThinking? thinking)
    {
        var value = thinking switch
        {
            { Enabled: false } => "off",
            { Level: { } level } => level,
            { Enabled: true } => "on",
            _ => "default"
        };
        return $"think: {value}";
    }
}

public record UserSettings
{
    public long RequestTimeout { get; set; } = 600;
    public List<ModelConfig> UserModels { get; set; } = [];
    public List<SearchProviderData>? SearchProviders { get; set; } =
    [
        new SearchProviderData()
        {
            Id = "4get",
            Endpoint = "http://localhost:8888"
        }

    ];
    public string? ActiveSearchProvider { get; set; } = "";
    public bool ShowReasoning { get; set; }
    public string SystemPrompt { get; set; } = "";
    public bool EnableLogging { get; set; }
    public bool ShowToolResponse { get; set; }
    public List<Backends>? Backends { get; set; }
    public int CompactAt { get; set; }
    public bool AutoCompact { get; set; } = true;
    public string WebBind { get; set; } = "127.0.0.1";
    public int WebPort { get; set; } = 8787;
    public int WebIdleMinutes { get; set; } = 30;
    public bool CheckForUpdates { get; set; } = true;
    public int CleanupPeriodDays { get; set; } = 30;
    public bool SaveSessions { get; set; } = true;
    public bool Private { get; set; }
    public string DefaultSessionMode { get; set; } = "Auto";
    public string ClassifierModel { get; set; } = "";
    public string? ShellJudgeModel { get; set; }
    public bool BatchToolCalls { get; set; } = true;
    public bool Stream { get; set; } = true;
    public bool ContextUseNote { get; set; }
    public int DeferToolsAbove { get; set; } = 10;
    public int NotifyAfterSeconds { get; set; } = 30;
    public bool SubAgents { get; set; } = true;
    public bool Memory { get; set; } = true;
    public int MemoryFileTokens { get; set; } = 1000;
    public string ImageModel { get; set; } = "";
    public Dictionary<string, McpServerConfig> McpServers { get; set; } = [];
}

public record McpServerConfig
{
    public string? Type { get; set; }
    public string? Url { get; set; }
    public Dictionary<string, string>? Headers { get; set; }
    public string? Command { get; set; }
    public List<string>? Args { get; set; }
    public Dictionary<string, string>? Env { get; set; }
    public List<string>? EnabledTools { get; set; }
    public bool ReadOnly { get; set; }
    public bool Disabled { get; set; }
    public int TimeoutSeconds { get; set; } = 120;
}

public record ModelConfig
{
    public string? Id { get; set; }
    public string? Endpoint { get; set; }
    public int? ContextSize { get; set; }
    public int? MaxTokens { get; set; }
    public int CompactAt { get; set; }
    public bool? Vision { get; set; }
    public bool? ParallelToolCalls { get; set; }
    public bool? Stream { get; set; }
    public int? DeferToolsAbove { get; set; }
}

public record SearchProviderData
{
    public string? Id { get; set; }
    public string? Endpoint { get; set; }
}

public record Backends
{
    public string? Id { get; set; }
    public string? ApiKeyEnv { get; set; }
    public string? KeyCommand { get; set; }
    public string? Endpoint { get; set; }
    public string? Type { get; set; }
    public int CompactAt { get; set; }
    public int? ContextSize { get; set; }
    public string? CostPage { get; set; }
    public int? DeferToolsAbove { get; set; }
    public bool ConcurrentModels { get; set; }
}