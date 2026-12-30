using System.Text.Json;

namespace SolventiusHarness.Tools;

public class SearchProvider_Forget : ISearchProvider
{
    public record SearchResult4get(string? Title, string? Url, string? Description);
    public record SearchResponse4get(string Status, List<SearchResult4get>? Web);
    public async Task<string> GetResults(ToolContext context, string query, string endpoint, int maxResults, CancellationToken ct)
    {
        var fourGet = $"{SearchHttp.Endpoint(endpoint)}/api/v1/web?s={Uri.EscapeDataString(query)}&format=json";
        var (json, error) = await SearchHttp.GetJsonAsync(context.HttpClient, fourGet, ct);
        if (json is null)
        {
            return error!;
        }
        SearchResponse4get? response;
        try
        {
            response = JsonSerializer.Deserialize(json, Json.Api.SearchResponse4get);
        }
        catch (JsonException)
        {
            return "error: the search provider did not answer with JSON";
        }
        if (response?.Status != "ok")
        {
            return $"error: search failed: {response?.Status}";
        }
        var results = response.Web?.Where(r => r != null).ToList() ?? [];
        if (results.Count == 0)
        {
            return "no results";
        }
        return string.Join(
            "\n\n",
            results
                .Take(maxResults)
                .Select((r, i) => $"{i + 1}. {r.Title}\n   {r.Url}\n   {r.Description}")
        );
    }
}
