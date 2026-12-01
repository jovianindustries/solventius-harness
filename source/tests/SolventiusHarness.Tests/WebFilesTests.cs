using System.Text.Json;

using SolventiusHarness.Web;

namespace SolventiusHarness.Tests;

public class WebFilesTests : IDisposable
{
    private readonly TestWorkspace _ws = new();

    public void Dispose()
    {
        _ws.Dispose();
    }

    private static JsonElement Parse(string json) => JsonDocument.Parse(json).RootElement;

    [Theory]
    [InlineData("file:///d:/work/piktiv-info.md", "d:/work/piktiv-info.md")]
    [InlineData("file:///home/me/a%20b.md", "/home/me/a b.md")]
    [InlineData("file://d:/x.md", "d:/x.md")]
    [InlineData("docs/a.md", "docs/a.md")]
    [InlineData("  docs/a.md#part  ", "docs/a.md")]
    [InlineData(@"d:\work\a.md", @"d:\work\a.md")]
    public void Path_of_a_link(string link, string path)
    {
        Assert.Equal(path, WebFiles.PathOf(link));
    }

    [Fact]
    public void A_workspace_file_with_a_hash_in_its_name_keeps_the_hash()
    {
        _ws.Write("docs/a#b.md", "x");

        Assert.Equal("docs/a#b.md", WebFiles.PathOf("docs/a#b.md", _ws.Context));
        Assert.Equal("docs/c.md", WebFiles.PathOf("docs/c.md#part", _ws.Context));
    }

    [Fact]
    public void A_path_outside_the_workspace_is_cut_at_the_hash_without_a_lookup()
    {
        Assert.Equal(@"\\host\share\a", WebFiles.PathOf(@"\\host\share\a#x", _ws.Context));
    }

    [Fact]
    public void A_workspace_file_is_shown_with_its_name_and_type()
    {
        _ws.Write("docs/notes.md", "# Title\nbody");

        var (status, json) = WebFiles.Json(_ws.Context, "docs/notes.md");

        Assert.Equal(200, status);
        var file = Parse(json);
        Assert.Equal("docs/notes.md", file.GetProperty("path").GetString());
        Assert.Equal("notes.md", file.GetProperty("name").GetString());
        Assert.Equal("md", file.GetProperty("language").GetString());
        Assert.Equal("# Title\nbody", file.GetProperty("text").GetString());
        Assert.False(file.GetProperty("truncated").GetBoolean());
    }

    [Fact]
    public void A_file_link_with_the_full_path_works()
    {
        var full = _ws.Write("a.txt", "hello");

        var (status, json) = WebFiles.Json(_ws.Context, new Uri(full).AbsoluteUri);

        Assert.Equal(200, status);
        Assert.Equal("hello", Parse(json).GetProperty("text").GetString());
    }

    [Fact]
    public void A_file_outside_the_workspace_is_refused()
    {
        var outside = _ws.WriteOutside("secret");

        var (status, json) = WebFiles.Json(_ws.Context, outside);

        Assert.Equal(403, status);
        Assert.Contains("inside the workspace", Parse(json).GetProperty("error").GetString());
        Assert.DoesNotContain("secret", json);
    }

    [Fact]
    public void A_parent_path_is_refused()
    {
        var (status, _) = WebFiles.Json(_ws.Context, "../../../Windows/win.ini");

        Assert.Equal(403, status);
    }

    [Fact]
    public void A_file_blocked_in_the_ignore_list_is_refused()
    {
        _ws.Write(".solv/.ignore", "secret/\n");
        _ws.Write("secret/key.txt", "hidden");

        var (status, json) = WebFiles.Json(_ws.Context, "secret/key.txt");

        Assert.Equal(403, status);
        Assert.Contains(".solv/.ignore", Parse(json).GetProperty("error").GetString());
        Assert.DoesNotContain("hidden", json);
    }

    [Fact]
    public void Missing_files_folders_and_empty_names_have_their_own_answer()
    {
        _ws.Write("docs/a.md", "x");

        Assert.Equal(404, WebFiles.Json(_ws.Context, "nope.md").Status);
        Assert.Equal(400, WebFiles.Json(_ws.Context, "docs").Status);
        Assert.Equal(400, WebFiles.Json(_ws.Context, " ").Status);
    }

    [Fact]
    public void A_binary_file_is_not_shown()
    {
        File.WriteAllBytes(_ws.PathOf("a.bin"), [0x41, 0x00, 0x42]);

        var (status, json) = WebFiles.Json(_ws.Context, "a.bin");

        Assert.Equal(415, status);
        Assert.True(Parse(json).TryGetProperty("error", out _));
    }

    [Fact]
    public void A_large_file_is_cut()
    {
        _ws.Write("big.txt", new string('x', WebFiles.MaxChars + 10));

        var file = Parse(WebFiles.Json(_ws.Context, "big.txt").Json);

        Assert.Equal(WebFiles.MaxChars, file.GetProperty("text").GetString()!.Length);
        Assert.True(file.GetProperty("truncated").GetBoolean());
    }
}

public sealed class WebFilesServerTests : IDisposable
{
    private const string Token = "0123456789abcdef0123456789abcdef";
    private readonly WebServer _server;
    private readonly HttpClient _http = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false }) { Timeout = TimeSpan.FromSeconds(10) };
    private readonly string _root;
    private readonly List<string> _asked = [];

    public WebFilesServerTests()
    {
        _server = new WebServer(new WebUi(), () => new WebState([], null, [], "", null, "1.0"), Token)
        {
            FileView = path =>
            {
                _asked.Add(path);
                return (404, "{\"error\":\"The file does not exist.\"}");
            }
        };
        string? error = "not started";
        for (int attempt = 0; attempt < 10 && error != null; attempt++)
        {
            error = _server.Start("127.0.0.1", WebServerTests.FreePort(), "files-ws");
        }
        Assert.Null(error);
        _root = $"http://localhost:{_server.Port}{_server.Path}";
    }

    public void Dispose()
    {
        _http.Dispose();
        _server.Dispose();
    }

    [Fact]
    public async Task The_file_route_needs_the_token()
    {
        using var response = await _http.GetAsync(_root + "api/file?path=a.md", TestContext.Current.CancellationToken);

        Assert.Equal(System.Net.HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Empty(_asked);
    }

    [Fact]
    public async Task The_file_route_passes_the_path_and_the_answer()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, _root + "api/file?path=" + Uri.EscapeDataString("file:///d:/work/a b.md"));
        request.Headers.Add("Cookie", $"{_server.CookieName}={_server.CookieValue}");

        using var response = await _http.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(System.Net.HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("file:///d:/work/a b.md", Assert.Single(_asked));
        Assert.Contains("does not exist", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }
}
