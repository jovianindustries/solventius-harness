using System.Text;

namespace SolventiusHarness.Tools;

public static class SearchHttp
{
    public const string UserAgent = "SolventiusHarness";
    public const int MaxResponseBytes = 2 * 1024 * 1024;

    public static async Task<(string? Json, string? Error)> GetJsonAsync(HttpClient http, string url, CancellationToken ct)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
        {
            return (null, $"error: invalid search endpoint address: {url}");
        }
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.UserAgent.ParseAdd(UserAgent);
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!response.IsSuccessStatusCode)
            {
                return (null, $"error: search provider answered {(int)response.StatusCode} {response.ReasonPhrase}");
            }
            if (response.Content.Headers.ContentLength > MaxResponseBytes)
            {
                return (null, $"error: search provider response is larger than {MaxResponseBytes / (1024 * 1024)} MB");
            }
            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            using var memory = new MemoryStream();
            var buffer = new byte[16384];
            int read;
            while ((read = await stream.ReadAsync(buffer, ct)) > 0)
            {
                if (memory.Length + read > MaxResponseBytes)
                {
                    return (null, $"error: search provider response is larger than {MaxResponseBytes / (1024 * 1024)} MB");
                }
                memory.Write(buffer, 0, read);
            }
            return (Encoding.UTF8.GetString(memory.GetBuffer(), 0, (int)memory.Length), null);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return (null, "error: search provider did not answer in time");
        }
        catch (Exception e) when (e is HttpRequestException or IOException or InvalidOperationException or UriFormatException)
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
