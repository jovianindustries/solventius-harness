namespace SolventiusHarness.Tools;

public static class SearchHttp
{
    public const string UserAgent = "SolventiusHarness";

    public static async Task<(string? Json, string? Error)> GetJsonAsync(HttpClient http, string url, CancellationToken ct)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.UserAgent.ParseAdd(UserAgent);
            using var response = await http.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
            {
                return (null, $"error: search provider answered {(int)response.StatusCode} {response.ReasonPhrase}");
            }
            return (await response.Content.ReadAsStringAsync(ct), null);
        }
        catch (HttpRequestException e)
        {
            return (null, $"error: search provider not reachable: {e.Message}");
        }
    }

    public static string Endpoint(string endpoint) => endpoint.TrimEnd('/');
}

public interface ISearchProvider
{
    public Task<string> GetResults(ToolContext context, string query, string endpoint, int maxResults, CancellationToken ct);
}
