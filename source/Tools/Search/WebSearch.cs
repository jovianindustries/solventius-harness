using System.Text.Json;
using System.Text.Json.Nodes;

using SolventiusHarness.Core;

namespace SolventiusHarness.Tools;

public class WebSearch() : ITool
{
    public Risk Risk { get; } = Risk.ReadOnly;
    public string Name => WebSearchDefinition.Function!.Name!;
    public Tool Definition => WebSearchDefinition;

    private static readonly Tool WebSearchDefinition = new()
    {
        Type = "function",
        Function = new()
        {
            Name = "web_search",
            Description = "Search the web. Returns titles, URLs and snippets.",
            Parameters = JsonNode
        .Parse(
            """
                    {
                    "type": "object",
                    "properties": {
                        "query":       { "type": "string",  "description": "What to search for" },
                        "max_results": { "type": "integer", "description": "1 to 10, default 5" }
                    },
                    "required": ["query"]
                    }
                    """
        )!
        .AsObject(),
        },
    };

    public static SearchProviderData? ActiveProvider(HarnessSettings? settings)
    {
        var providers = settings?.UserSettings.SearchProviders;
        return providers?.FirstOrDefault(p => string.Equals(settings!.UserSettings.ActiveSearchProvider, p.Id, StringComparison.OrdinalIgnoreCase))
            ?? providers?.FirstOrDefault();
    }

    public static bool IsConfigured(HarnessSettings? settings)
    {
        return ActiveProvider(settings) is { } provider
            && !string.IsNullOrEmpty(provider.Endpoint)
            && provider.Id?.ToLowerInvariant() is "searxng" or "4get";
    }

    public async Task<string> RunTool(Dictionary<string, JsonElement> args, ToolContext context, CancellationToken ct)
    {
        var toolArgs = new ToolArgs(args);
        string query = toolArgs.String("query");
        int max = toolArgs.Int("max_results", 5);
        if (toolArgs.Error is { } error)
        {
            return error;
        }
        if (string.IsNullOrWhiteSpace(query))
        {
            return "error: query must not be empty";
        }
        max = Math.Clamp(max, 1, 10);

        SearchProviderData? searchProviderData = ActiveProvider(context.Settings);
        if (searchProviderData == null)
        {
            return "error: no search provider available";
        }
        ISearchProvider? provider = searchProviderData.Id?.ToLowerInvariant() switch
        {
            "searxng" => new SearchProvider_SearXNG(),
            "4get" => new SearchProvider_Forget(),
            _ => null
        };
        if (provider == null)
        {
            return $"error: unknown provider {searchProviderData.Id}. Valid options are 'searxng' and '4get'";
        }
        if (string.IsNullOrEmpty(searchProviderData.Endpoint))
        {
            return $"error: search provider '{searchProviderData.Id}' has no endpoint";
        }
        return await provider.GetResults(context, query, searchProviderData.Endpoint, max, ct);
    }
}