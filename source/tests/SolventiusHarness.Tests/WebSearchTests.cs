using System.Net;
using System.Text;

using SolventiusHarness.Core;
using SolventiusHarness.Tools;

namespace SolventiusHarness.Tests;

public class WebSearchTests
{
    private const string FourGetJson =
        """
        {"status":"ok","answer":[{"title":"Xyzzy","description":[{"type":"text","value":"magic word"}]}],
         "web":[{"title":"A","description":"first","url":"http://a","date":null,"sublink":[]},
                {"title":"B","description":"second","url":"http://b","date":null,"sublink":[]},
                {"title":"C","description":"third","url":"http://c","date":null,"sublink":[]}]}
        """;

    private const string SearXngJson =
        """
        {"query":"q","results":[{"title":"A","url":"http://a","content":"first","engine":"ddg"},
                                {"title":"B","url":"http://b","content":"second","engine":"ddg"}]}
        """;

    private sealed class StubHandler(string body, HttpStatusCode status = HttpStatusCode.OK) : HttpMessageHandler
    {
        public List<Uri> Requests { get; } = [];
        public List<HttpRequestMessage> Messages { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Messages.Add(request);
            Requests.Add(request.RequestUri!);
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
        }
    }

    private static HarnessSettings Settings(string? active, params (string Id, string? Endpoint)[] providers)
    {
        return new HarnessSettings
        {
            UserSettings = new UserSettings
            {
                ActiveSearchProvider = active,
                SearchProviders = [.. providers.Select(p => new SearchProviderData { Id = p.Id, Endpoint = p.Endpoint })]
            }
        };
    }

    private static async Task<(string Result, StubHandler Handler)> Search(HarnessSettings settings, string body, object? args = null)
    {
        var handler = new StubHandler(body);
        var context = new ToolContext(settings, new SessionData(), new HttpClient(handler));
        var result = await new WebSearch().RunTool(TestWorkspace.Args(args ?? new { query = "dotnet 10" }), context, TestContext.Current.CancellationToken);
        return (result, handler);
    }

    [Fact]
    public async Task FourGet_calls_the_web_api_with_the_query()
    {
        var (_, handler) = await Search(Settings("4get", ("4get", "http://host:8889")), FourGetJson);

        var uri = Assert.Single(handler.Requests);
        Assert.Equal("http://host:8889/api/v1/web", uri.GetLeftPart(UriPartial.Path));
        Assert.Contains("s=dotnet%2010", uri.Query);
    }

    [Fact]
    public async Task SearXng_calls_search_with_json_format()
    {
        var (_, handler) = await Search(Settings("searXNG", ("searXNG", "http://host:8888")), SearXngJson);

        var uri = Assert.Single(handler.Requests);
        Assert.Equal("http://host:8888/search", uri.GetLeftPart(UriPartial.Path));
        Assert.Contains("q=dotnet%2010", uri.Query);
        Assert.Contains("format=json", uri.Query);
    }

    [Theory]
    [InlineData("4get", "http://host:8889")]
    [InlineData("searXNG", "http://host:8888")]
    public async Task Search_requests_send_a_user_agent(string id, string endpoint)
    {
        var body = id.Equals("4get", StringComparison.OrdinalIgnoreCase) ? FourGetJson : SearXngJson;
        var (_, handler) = await Search(Settings(id, (id, endpoint)), body);

        var request = Assert.Single(handler.Messages);
        Assert.Contains(request.Headers.UserAgent, ua => ua.ToString() == SearchHttp.UserAgent);
    }

    [Fact]
    public async Task FourGet_lists_web_results_and_ignores_answers()
    {
        var (result, _) = await Search(Settings("4get", ("4get", "http://h")), FourGetJson);

        Assert.Equal("1. A\n   http://a\n   first\n\n2. B\n   http://b\n   second\n\n3. C\n   http://c\n   third", result);
        Assert.DoesNotContain("Xyzzy", result);
    }

    [Theory]
    [InlineData("4get")]
    [InlineData("searXNG")]
    public async Task A_server_error_is_reported_with_its_status(string provider)
    {
        var handler = new StubHandler("<html>busy</html>", HttpStatusCode.ServiceUnavailable);
        var context = new ToolContext(Settings(provider, (provider, "http://h/")), new SessionData(), new HttpClient(handler));

        var result = await new WebSearch().RunTool(TestWorkspace.Args(new { query = "q" }), context, TestContext.Current.CancellationToken);

        Assert.StartsWith("error: search provider answered 503", result);
        Assert.StartsWith("http://h/", handler.Requests[0].ToString());
        Assert.DoesNotContain("//api", handler.Requests[0].ToString());
        Assert.DoesNotContain("//search", handler.Requests[0].ToString());
    }

    [Theory]
    [InlineData("4get")]
    [InlineData("searXNG")]
    public async Task An_answer_that_is_not_json_is_an_error(string provider)
    {
        var (result, _) = await Search(Settings(provider, (provider, "http://h")), "<html>login</html>");

        Assert.StartsWith("error: the search provider did not answer with JSON", result);
    }

    [Fact]
    public async Task SearXng_lists_results()
    {
        var (result, _) = await Search(Settings("searXNG", ("searXNG", "http://h")), SearXngJson);

        Assert.Equal("1. A\n   http://a\n   first\n\n2. B\n   http://b\n   second", result);
    }

    [Theory]
    [InlineData(2, 2)]
    [InlineData(0, 1)]
    [InlineData(-5, 1)]
    [InlineData(50, 3)]
    public async Task Max_results_is_clamped_to_1_to_10(int max, int expected)
    {
        var (result, _) = await Search(Settings("4get", ("4get", "http://h")), FourGetJson, new { query = "q", max_results = max });

        Assert.Equal(expected, result.Split("\n\n").Length);
    }

    [Theory]
    [InlineData("4get", """{"status":"ok","answer":[],"web":[]}""")]
    [InlineData("4get", """{"status":"ok"}""")]
    [InlineData("searXNG", """{"results":[]}""")]
    [InlineData("searXNG", """{}""")]
    public async Task Empty_results_say_no_results(string id, string body)
    {
        var (result, _) = await Search(Settings(id, (id, "http://h")), body);

        Assert.Equal("no results", result);
    }

    [Fact]
    public async Task FourGet_status_other_than_ok_is_an_error()
    {
        var (result, _) = await Search(Settings("4get", ("4get", "http://h")), """{"status":"Rate limited by DuckDuckGo"}""");

        Assert.Equal("error: search failed: Rate limited by DuckDuckGo", result);
    }

    [Fact]
    public async Task Active_provider_is_picked_from_the_list()
    {
        var (_, handler) = await Search(Settings("searXNG", ("4get", "http://four"), ("searXNG", "http://xng")), SearXngJson);

        Assert.Equal("xng", Assert.Single(handler.Requests).Host);
    }

    [Theory]
    [InlineData("searxng", "SEARXNG")]
    [InlineData("SearXNG", "searxng")]
    [InlineData("4GET", "4get")]
    public async Task Ids_ignore_case(string id, string active)
    {
        var body = id.Equals("4get", StringComparison.OrdinalIgnoreCase) ? FourGetJson : SearXngJson;

        var (result, handler) = await Search(Settings(active, ("other", "http://other"), (id, "http://picked")), body);

        Assert.Equal("picked", Assert.Single(handler.Requests).Host);
        Assert.StartsWith("1. A", result);
    }

    [Theory]
    [InlineData("typo")]
    [InlineData(null)]
    public async Task Unknown_or_missing_active_provider_falls_back_to_the_first(string? active)
    {
        var (result, handler) = await Search(Settings(active, ("4get", "http://four"), ("searXNG", "http://xng")), FourGetJson);

        Assert.Equal("four", Assert.Single(handler.Requests).Host);
        Assert.StartsWith("1. A", result);
    }

    [Fact]
    public void Default_settings_use_a_local_4get_server()
    {
        var settings = new UserSettings();

        Assert.Equal("", settings.ActiveSearchProvider);
        var provider = Assert.Single(settings.SearchProviders!);
        Assert.Equal("4get", provider.Id);
        Assert.Equal("http://localhost:8888", provider.Endpoint);
    }

    [Fact]
    public async Task No_providers_is_an_error_without_a_request()
    {
        var (result, handler) = await Search(new HarnessSettings { UserSettings = new UserSettings { SearchProviders = null } }, FourGetJson);

        Assert.StartsWith("error:", result);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task Empty_provider_list_is_an_error_without_a_request()
    {
        var (result, handler) = await Search(Settings("4get"), FourGetJson);

        Assert.StartsWith("error:", result);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task Unknown_provider_id_is_an_error_naming_it()
    {
        var (result, handler) = await Search(Settings("bing", ("bing", "http://h")), FourGetJson);

        Assert.StartsWith("error:", result);
        Assert.Contains("bing", result);
        Assert.Empty(handler.Requests);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public async Task Missing_endpoint_is_an_error_without_a_request(string? endpoint)
    {
        var (result, handler) = await Search(Settings("4get", ("4get", endpoint)), FourGetJson);

        Assert.StartsWith("error:", result);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task Missing_query_is_an_error_without_a_request()
    {
        var (result, handler) = await Search(Settings("4get", ("4get", "http://h")), FourGetJson, new { max_results = 3 });

        Assert.StartsWith("error:", result);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task Malformed_endpoint_null_results_and_blank_query_return_errors_not_exceptions()
    {
        var (badUri, _) = await Search(Settings("searXNG", ("searXNG", "localhost:8880")), SearXngJson);
        Assert.StartsWith("error: invalid search endpoint", badUri);

        var (blank, _) = await Search(Settings("searXNG", ("searXNG", "http://h")), SearXngJson, new { query = "   " });
        Assert.Equal("error: query must not be empty", blank);

        var (nullsXng, _) = await Search(Settings("searXNG", ("searXNG", "http://h")), """{"results":[null,{"title":"A","url":"http://a","content":"ok"}]}""");
        Assert.Equal("1. A\n   http://a\n   ok", nullsXng);

        var (nulls4get, _) = await Search(Settings("4get", ("4get", "http://h")), """{"status":"ok","web":[null,{"title":"B","url":"http://b","description":"ok"}]}""");
        Assert.Equal("1. B\n   http://b\n   ok", nulls4get);
    }
}

public class WebSearchConfiguredTests
{
    private static HarnessSettings With(List<SearchProviderData>? providers, string? active = "")
    {
        return new HarnessSettings { UserSettings = new UserSettings { SearchProviders = providers, ActiveSearchProvider = active } };
    }

    [Fact]
    public void Default_settings_count_as_configured()
    {
        Assert.True(WebSearch.IsConfigured(new HarnessSettings()));
    }

    [Theory]
    [InlineData("4get", "http://localhost:8888")]
    [InlineData("searXNG", "http://search:8080")]
    [InlineData("SEARXNG", "http://search:8080")]
    public void Known_provider_with_an_endpoint_is_configured(string id, string endpoint)
    {
        Assert.True(WebSearch.IsConfigured(With([new SearchProviderData { Id = id, Endpoint = endpoint }])));
    }

    [Fact]
    public void Null_settings_are_not_configured()
    {
        Assert.False(WebSearch.IsConfigured(null));
    }

    [Fact]
    public void Empty_or_missing_list_is_not_configured()
    {
        Assert.False(WebSearch.IsConfigured(With([])));
        Assert.False(WebSearch.IsConfigured(With(null)));
    }

    [Theory]
    [InlineData("4get", "")]
    [InlineData("4get", null)]
    [InlineData("bing", "http://x")]
    [InlineData(null, "http://x")]
    public void Provider_without_endpoint_or_with_unknown_id_is_not_configured(string? id, string? endpoint)
    {
        Assert.False(WebSearch.IsConfigured(With([new SearchProviderData { Id = id, Endpoint = endpoint }])));
    }

    [Fact]
    public void Active_provider_wins_over_the_first()
    {
        var providers = new List<SearchProviderData> { new() { Id = "4get", Endpoint = "http://a" }, new() { Id = "searXNG", Endpoint = "" } };

        Assert.True(WebSearch.IsConfigured(With(providers, "")));
        Assert.False(WebSearch.IsConfigured(With(providers, "searxng")));
        Assert.Equal("4get", WebSearch.ActiveProvider(With(providers, "unknown"))!.Id);
    }
}
