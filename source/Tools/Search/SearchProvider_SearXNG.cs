using System.Text.Json;

namespace SolventiusHarness.Tools;

public class SearchProvider_SearXNG : ISearchProvider
{
    public record SearchResultXNG(string? Title, string? Url, string? Content);
    public record SearchResponseXNG(List<SearchResultXNG>? Results);
    public async Task<string> GetResults(ToolContext context, string query, string endpoint, int maxResults, CancellationToken ct)
    {
        var searXNG = $"{SearchHttp.Endpoint(endpoint)}/search?q={Uri.EscapeDataString(query)}&format=json";
        var (json, error) = await SearchHttp.GetJsonAsync(context.HttpClient, searXNG, ct);
        if (json is null)
        {
            return error!;
        }
        List<SearchResultXNG> results;
        try
        {
            results = JsonSerializer.Deserialize(json, Json.Api.SearchResponseXNG)?.Results?.Where(r => r != null).ToList() ?? [];
        }
        catch (JsonException)
        {
            return "error: the search provider did not answer with JSON (is format=json enabled in its settings?)";
        }
        if (results.Count == 0)
        {
            return "no results";
        }
        return string.Join(
            "\n\n",
            results
                .Take(maxResults)
                .Select((r, i) => $"{i + 1}. {r.Title}\n   {r.Url}\n   {r.Content}")
        );
    }
}