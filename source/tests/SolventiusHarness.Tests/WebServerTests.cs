using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;

using SolventiusHarness.Core;
using SolventiusHarness.Tools;
using SolventiusHarness.Web;

using SolventiusHarness.UI;

namespace SolventiusHarness.Tests;

public sealed class WebServerTests : IDisposable
{
    private const string Token = "0123456789abcdef0123456789abcdef";
    private readonly WebUi _ui = new();
    private readonly WebServer _server;
    private readonly HttpClient _http = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false }) { Timeout = TimeSpan.FromSeconds(10) };
    private readonly string _root;

    public WebServerTests()
    {
        var completer = new UI.LineEditor.CommandCompleter(() =>
        [
            new CommandSpec("help", "show help"),
            new CommandSpec("session-mode", "set the mode", _ => [new CompletionItem("Auto", "does everything"), new CompletionItem("Ask", "asks first")])
        ]);
        _server = new WebServer(_ui, State, Token, completer.Complete);
        string? error = "not started";
        for (int attempt = 0; attempt < 10 && error != null; attempt++)
        {
            error = _server.Start("127.0.0.1", FreePort(), "test-ws");
        }
        Assert.Null(error);
        _root = $"http://localhost:{_server.Port}{_server.Path}";
    }

    public void Dispose()
    {
        _http.Dispose();
        _server.Dispose();
    }

    public static int FreePort()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return port;
    }

    private static WebState State()
    {
        return new WebState([new WebModel("qwen", "llama.cpp")], "qwen", [new WebMode("Auto", "does everything")], "Auto", "D:/work/app", "1.0", "think: high");
    }

    private HttpRequestMessage Signed(HttpMethod method, string route, string? json = null)
    {
        var request = new HttpRequestMessage(method, _root + route);
        request.Headers.Add("Cookie", $"{_server.CookieName}={_server.CookieValue}");
        if (json != null)
        {
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        }
        return request;
    }

    [Fact]
    public async Task Without_the_token_every_route_answers_401()
    {
        using var page = await _http.GetAsync(_root, TestContext.Current.CancellationToken);
        using var state = await _http.GetAsync(_root + "api/state", TestContext.Current.CancellationToken);
        using var wrong = await _http.GetAsync(_root + "?t=wrong", TestContext.Current.CancellationToken);
        using var script = await _http.GetAsync(_root + "app.js", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, script.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, page.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, state.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
    }

    [Fact]
    public async Task The_token_in_the_url_sets_a_strict_cookie_and_redirects_to_the_clean_url()
    {
        using var response = await _http.GetAsync($"{_root}?t={Token}", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal(_server.Path, response.Headers.Location?.OriginalString);
        var cookie = Assert.Single(response.Headers.GetValues("Set-Cookie"));
        Assert.Contains($"{_server.CookieName}={_server.CookieValue}", cookie);
        Assert.DoesNotContain(Token, cookie);
        Assert.Contains($"Path={_server.Path};", cookie);
        Assert.Contains($"Max-Age={WebServer.CookieDays * 24 * 3600}", cookie);
        Assert.Contains("HttpOnly", cookie);
        Assert.Contains("SameSite=Strict", cookie);
    }

    [Fact]
    public async Task With_the_cookie_the_page_is_served()
    {
        using var response = await _http.SendAsync(Signed(HttpMethod.Get, ""), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/html", response.Content.Headers.ContentType?.MediaType);
        Assert.Contains("Solventius Harness", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task The_page_allows_image_thumbnails_from_blob_urls()
    {
        using var response = await _http.SendAsync(Signed(HttpMethod.Get, ""), TestContext.Current.CancellationToken);

        var policy = Assert.Single(response.Headers.GetValues("Content-Security-Policy"));
        Assert.Matches(@"img-src [^;]*\bblob:", policy);
    }

    [Fact]
    public async Task The_page_cannot_be_framed_by_another_site()
    {
        using var response = await _http.SendAsync(Signed(HttpMethod.Get, ""), TestContext.Current.CancellationToken);

        Assert.Contains("frame-ancestors 'none'", Assert.Single(response.Headers.GetValues("Content-Security-Policy")));
        Assert.Equal("DENY", Assert.Single(response.Headers.GetValues("X-Frame-Options")));
    }

    [Fact]
    public async Task Every_page_file_is_served_with_its_type_and_the_page_loads_it()
    {
        using var page = await _http.SendAsync(Signed(HttpMethod.Get, ""), TestContext.Current.CancellationToken);
        var html = await page.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        foreach (var (name, type) in WebServer.PageFiles.Where(f => f.Key != "index.html"))
        {
            using var response = await _http.SendAsync(Signed(HttpMethod.Get, name), TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(type.Split(';')[0], response.Content.Headers.ContentType?.MediaType);
            Assert.NotEmpty(await response.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken));
            Assert.Contains($"\"{name}\"", html);
        }
    }

    [Fact]
    public async Task Other_files_and_the_page_by_name_are_not_served()
    {
        using var unknown = await _http.SendAsync(Signed(HttpMethod.Get, "secret.js"), TestContext.Current.CancellationToken);
        using var parent = await _http.SendAsync(Signed(HttpMethod.Get, "../app.js"), TestContext.Current.CancellationToken);
        using var byName = await _http.SendAsync(Signed(HttpMethod.Get, "index.html"), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.NotEqual(HttpStatusCode.OK, parent.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, byName.StatusCode);
    }

    [Fact]
    public void Every_file_in_the_web_folder_is_a_page_file()
    {
        var folder = WebFolder();
        var onDisk = Directory.GetFiles(folder).Select(Path.GetFileName).Where(n => n!.EndsWith(".js") || n.EndsWith(".css") || n.EndsWith(".html"));
        var icon = Path.Combine(folder, "..", "Icons", "favicon.svg");

        Assert.True(File.Exists(icon));
        Assert.Equal(onDisk.Append("favicon.svg").Order(), WebServer.PageFiles.Keys.Order());
    }

    [Fact]
    public async Task The_page_runs_no_inline_scripts()
    {
        using var response = await _http.SendAsync(Signed(HttpMethod.Get, ""), TestContext.Current.CancellationToken);
        var policy = Assert.Single(response.Headers.GetValues("Content-Security-Policy"));
        var html = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        Assert.Matches(@"script-src 'self';", policy);
        Assert.DoesNotMatch(@"<script>", html);
        Assert.DoesNotMatch(@"<style>", html);
    }

    private static string WebFolder([CallerFilePath] string source = "")
    {
        return Path.GetFullPath(Path.Combine(Path.GetDirectoryName(source)!, "..", "..", "Web"));
    }

    [Fact]
    public async Task The_path_without_the_last_slash_redirects()
    {
        using var response = await _http.GetAsync(_root.TrimEnd('/'), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal(_server.Path, response.Headers.Location?.OriginalString);
    }

    [Fact]
    public async Task The_redirect_to_the_last_slash_keeps_the_token()
    {
        using var response = await _http.GetAsync($"{_root.TrimEnd('/')}?t={Token}", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal($"{_server.Path}?t={Token}", response.Headers.Location?.OriginalString);
    }

    [Fact]
    public async Task A_cookie_with_the_raw_token_is_refused()
    {
        var request = new HttpRequestMessage(HttpMethod.Get, _root + "api/state");
        request.Headers.Add("Cookie", $"{_server.CookieName}={Token}");

        using var response = await _http.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public void The_cookie_value_depends_on_the_port_and_the_path_and_is_not_the_token()
    {
        using var other = new WebServer(new WebUi(), State, Token);
        string? error = "not started";
        for (int attempt = 0; attempt < 10 && error != null; attempt++)
        {
            error = other.Start("127.0.0.1", FreePort(), "other-ws");
        }
        Assert.Null(error);

        Assert.NotEqual(_server.CookieValue, other.CookieValue);
        Assert.NotEqual(_server.CookieName, other.CookieName);
        Assert.DoesNotContain(Token, _server.CookieValue);
        Assert.StartsWith(WebServer.CookiePrefix, _server.CookieName);
    }

    [Fact]
    public async Task A_post_with_an_origin_on_another_localhost_port_is_refused()
    {
        var request = Signed(HttpMethod.Post, "api/input", """{"text":"rm -rf"}""");
        request.Headers.Add("Origin", $"http://localhost:{_server.Port + 1}");

        using var response = await _http.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Theory]
    [InlineData("abcd.7", "abcd", 7)]
    [InlineData("other.7", "abcd", 0)]
    [InlineData("7", "abcd", 0)]
    [InlineData("abcd.x", "abcd", 0)]
    [InlineData(null, "abcd", 0)]
    public void The_last_event_id_counts_only_for_the_same_instance(string? lastEventId, string instance, long expected)
    {
        Assert.Equal(expected, WebServer.AfterSeq(lastEventId, instance));
    }

    [Fact]
    public async Task Events_of_an_older_instance_replay_from_the_start()
    {
        _ui.ShowInfo("first");
        _ui.ShowInfo("second");
        var request = Signed(HttpMethod.Get, "api/events");
        request.Headers.Add("Last-Event-ID", "0000dead.800");

        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, TestContext.Current.CancellationToken);
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(TestContext.Current.CancellationToken));
        var id = "";
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (await reader.ReadLineAsync(timeout.Token) is { } line)
        {
            if (line.StartsWith("id: ", StringComparison.Ordinal))
            {
                id = line[4..];
                break;
            }
        }

        Assert.Equal($"{_ui.Instance}.1", id);
        Assert.Contains("\"first\"", await ReadEventAsync(reader));
    }

    [Fact]
    public async Task Unknown_routes_answer_404()
    {
        using var response = await _http.SendAsync(Signed(HttpMethod.Get, "api/nothing"), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task A_post_from_another_site_is_refused()
    {
        var request = Signed(HttpMethod.Post, "api/input", """{"text":"rm -rf"}""");
        request.Headers.Add("Origin", "http://evil.example");

        using var response = await _http.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task A_post_from_the_page_itself_is_accepted()
    {
        var request = Signed(HttpMethod.Post, "api/input", """{"text":"hi"}""");
        request.Headers.Add("Origin", $"http://localhost:{_server.Port}");
        var read = _ui.ReadInputAsync(SessionMode.Edit, TestContext.Current.CancellationToken);

        using var response = await _http.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("hi", await read);
    }

    [Fact]
    public async Task Posted_input_reaches_the_ui_with_unix_line_ends()
    {
        var read = _ui.ReadInputAsync(SessionMode.Edit, TestContext.Current.CancellationToken);

        using var response = await _http.SendAsync(Signed(HttpMethod.Post, "api/input", """{"text":"one\r\ntwo"}"""), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("one\ntwo", await read);
    }

    [Theory]
    [InlineData("""{"text":""}""")]
    [InlineData("""{"other":1}""")]
    [InlineData("not json")]
    public async Task Bad_input_bodies_answer_400(string body)
    {
        using var response = await _http.SendAsync(Signed(HttpMethod.Post, "api/input", body), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Confirm_with_an_id_that_is_not_a_number_is_a_bad_request()
    {
        var confirm = _ui.ConfirmAsync("delete a", Risk.Destructive, TestContext.Current.CancellationToken);
        var id = WebEvents.Last(_ui, "confirm").GetProperty("id").GetInt64();

        using var response = await _http.SendAsync(Signed(HttpMethod.Post, "api/confirm", $$"""{"id":"{{id}}","allowed":true}"""), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.False(confirm.IsCompleted);
        _ui.PostConfirm(id, ConfirmAnswer.No);
        await confirm;
    }

    [Fact]
    public async Task Confirm_answers_the_open_prompt_and_rejects_an_unknown_id()
    {
        var confirm = _ui.ConfirmAsync("delete a", Risk.Destructive, TestContext.Current.CancellationToken);
        var id = WebEvents.Last(_ui, "confirm").GetProperty("id").GetInt64();

        using var wrong = await _http.SendAsync(Signed(HttpMethod.Post, "api/confirm", $$"""{"id":{{id + 5}},"allowed":true}"""), TestContext.Current.CancellationToken);
        using var right = await _http.SendAsync(Signed(HttpMethod.Post, "api/confirm", $$"""{"id":{{id}},"allowed":true}"""), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Conflict, wrong.StatusCode);
        Assert.Equal(HttpStatusCode.OK, right.StatusCode);
        Assert.Equal(ConfirmAnswer.Yes, await confirm);
    }

    [Theory]
    [InlineData("\"allowed\":true,\"always\":true", ConfirmAnswer.Always)]
    [InlineData("\"allowed\":true,\"always\":false", ConfirmAnswer.Yes)]
    [InlineData("\"allowed\":false,\"always\":true", ConfirmAnswer.No)]
    public async Task Confirm_with_always_allows_for_the_session(string fields, ConfirmAnswer expected)
    {
        var confirm = _ui.ConfirmAsync("delete a", Risk.Destructive, TestContext.Current.CancellationToken);
        var id = WebEvents.Last(_ui, "confirm").GetProperty("id").GetInt64();

        using var response = await _http.SendAsync(Signed(HttpMethod.Post, "api/confirm", $$"""{"id":{{id}},{{fields}}}"""), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(expected, await confirm);
        var done = WebEvents.Last(_ui, "confirm_done");
        Assert.Equal(expected != ConfirmAnswer.No, done.GetProperty("allowed").GetBoolean());
        Assert.Equal(expected == ConfirmAnswer.Always, done.GetProperty("always").GetBoolean());
    }

    [Fact]
    public async Task Secret_answers_the_open_question_and_rejects_an_unknown_id()
    {
        var secret = _ui.AskSecretAsync("Paste your key", TestContext.Current.CancellationToken);
        var id = WebEvents.Last(_ui, "secret").GetProperty("id").GetInt64();

        using var wrong = await _http.SendAsync(Signed(HttpMethod.Post, "api/secret", $$"""{"id":{{id + 5}},"text":"x"}"""), TestContext.Current.CancellationToken);
        using var right = await _http.SendAsync(Signed(HttpMethod.Post, "api/secret", $$"""{"id":{{id}},"text":" server-secret-123 "}"""), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Conflict, wrong.StatusCode);
        Assert.Equal(HttpStatusCode.OK, right.StatusCode);
        Assert.Equal("server-secret-123", await secret);
        Assert.Equal("[hidden]", Core.Secrets.Hide("server-secret-123"));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"id":1}""")]
    [InlineData("""{"text":"x"}""")]
    public async Task Bad_secret_bodies_answer_400(string body)
    {
        using var response = await _http.SendAsync(Signed(HttpMethod.Post, "api/secret", body), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Stop_cancels_the_turn()
    {
        var token = _ui.GetTurnToken();

        using var response = await _http.SendAsync(Signed(HttpMethod.Post, "api/stop", "{}"), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(token.IsCancellationRequested);
    }

    [Fact]
    public async Task State_lists_models_modes_and_the_workspace()
    {
        using var response = await _http.SendAsync(Signed(HttpMethod.Get, "api/state"), TestContext.Current.CancellationToken);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var root = json.RootElement;

        Assert.Equal("qwen", root.GetProperty("models")[0].GetProperty("id").GetString());
        Assert.Equal("llama.cpp", root.GetProperty("models")[0].GetProperty("group").GetString());
        Assert.Equal("qwen", root.GetProperty("active_model").GetString());
        Assert.Equal("Auto", root.GetProperty("mode").GetString());
        Assert.Equal("does everything", root.GetProperty("modes")[0].GetProperty("description").GetString());
        Assert.Equal("D:/work/app", root.GetProperty("workspace").GetString());
        Assert.Equal("think: high", root.GetProperty("thinking").GetString());
    }

    [Fact]
    public async Task Complete_lists_matching_commands_with_their_help()
    {
        using var response = await _http.SendAsync(Signed(HttpMethod.Get, "api/complete?text=%2Fhe"), TestContext.Current.CancellationToken);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var root = json.RootElement;

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(0, root.GetProperty("start").GetInt32());
        Assert.Equal("/help", root.GetProperty("items")[0].GetProperty("value").GetString());
        Assert.Equal("show help", root.GetProperty("items")[0].GetProperty("hint").GetString());
    }

    [Fact]
    public async Task Complete_lists_command_values_from_after_the_space()
    {
        using var response = await _http.SendAsync(Signed(HttpMethod.Get, "api/complete?text=%2Fsession-mode%20a"), TestContext.Current.CancellationToken);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var root = json.RootElement;

        Assert.Equal("/session-mode ".Length, root.GetProperty("start").GetInt32());
        Assert.Equal(2, root.GetProperty("items").GetArrayLength());
        Assert.Equal("Auto", root.GetProperty("items")[0].GetProperty("value").GetString());
    }

    [Theory]
    [InlineData("hello")]
    [InlineData("%2Fnothing")]
    [InlineData("")]
    public async Task Complete_answers_an_empty_list_for_plain_text_and_unknown_commands(string text)
    {
        using var response = await _http.SendAsync(Signed(HttpMethod.Get, "api/complete?text=" + text), TestContext.Current.CancellationToken);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(0, json.RootElement.GetProperty("items").GetArrayLength());
    }

    [Fact]
    public async Task Complete_needs_the_token()
    {
        using var response = await _http.GetAsync(_root + "api/complete?text=%2Fhe", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public void Complete_without_a_completer_answers_an_empty_list()
    {
        Assert.Equal("{\"start\":0,\"items\":[]}", WebServer.CompleteJson(null));
    }

    [Theory]
    [InlineData("C:\\temp\\a b.png")]
    [InlineData("/home/ana/\"quoted\".png")]
    [InlineData("D:\\imagini\\poză.png")]
    public void Field_json_keeps_the_value_after_parsing(string value)
    {
        using var json = System.Text.Json.JsonDocument.Parse(WebServer.FieldJson("path", value));

        Assert.Equal(value, json.RootElement.GetProperty("path").GetString());
    }

    [Fact]
    public void Field_json_writes_a_missing_value_as_null()
    {
        Assert.Equal("{\"error\":null}", WebServer.FieldJson("error", null));
    }

    [Fact]
    public async Task Events_replay_after_the_last_seen_id_then_stream_live()
    {
        _ui.ShowInfo("old");
        _ui.ShowInfo("seen");
        var request = Signed(HttpMethod.Get, "api/events");
        request.Headers.Add("Last-Event-ID", $"{_ui.Instance}.1");

        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, TestContext.Current.CancellationToken);
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(TestContext.Current.CancellationToken));
        var backlog = await ReadEventAsync(reader);
        _ui.ShowInfo("live");
        var live = await ReadEventAsync(reader);

        Assert.Equal("text/event-stream", response.Content.Headers.ContentType?.MediaType);
        Assert.Contains("\"seen\"", backlog);
        Assert.Contains("\"live\"", live);
    }

    private static async Task<string> ReadEventAsync(StreamReader reader)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (await reader.ReadLineAsync(timeout.Token) is { } line)
        {
            if (line.StartsWith("data: ", StringComparison.Ordinal))
            {
                return line;
            }
        }
        return "";
    }

    [Fact]
    public void A_second_instance_gets_its_own_address()
    {
        using var second = new WebServer(new WebUi(), State, Token);

        Assert.Null(second.Start("127.0.0.1", _server.Port, "test-ws"));

        if (OperatingSystem.IsWindows())
        {
            Assert.Equal(_server.Port, second.Port);
            Assert.Equal("/test-ws-2/", second.Path);
        }
        else
        {
            Assert.NotEqual(_server.Port, second.Port);
            Assert.Equal("/test-ws/", second.Path);
        }
    }

    [Fact]
    public async Task Quit_needs_the_token_runs_the_callback_once_and_sends_ended()
    {
        var quits = 0;
        var ui = new WebUi();
        using var server = new WebServer(ui, State, Token, null, () => Interlocked.Increment(ref quits));
        string? error = "not started";
        for (int attempt = 0; attempt < 10 && error != null; attempt++)
        {
            error = server.Start("127.0.0.1", FreePort(), "quit-ws");
        }
        Assert.Null(error);
        var root = $"http://localhost:{server.Port}{server.Path}";
        var ct = TestContext.Current.CancellationToken;

        using var anonymous = await _http.PostAsync(root + "api/quit", new StringContent(""), ct);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);

        for (int i = 0; i < 2; i++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, root + "api/quit") { Content = new StringContent("") };
            request.Headers.Add("Cookie", $"{server.CookieName}={server.CookieValue}");
            using var response = await _http.SendAsync(request, ct);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        for (int wait = 0; wait < 50 && Volatile.Read(ref quits) == 0; wait++)
        {
            await Task.Delay(50, ct);
        }
        await Task.Delay(400, ct);
        Assert.Equal(1, quits);
        Assert.Single(WebEvents.Types(ui), t => t == "ended");
    }

    [Fact]
    public async Task Quit_is_not_found_without_a_quit_callback()
    {
        using var response = await _http.SendAsync(Signed(HttpMethod.Post, "api/quit", "{}"), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public void Urls_carry_the_token_and_start_with_localhost()
    {
        var url = Assert.Single(_server.Urls());

        Assert.Equal($"http://localhost:{_server.Port}/test-ws/?t={Token}", url);
    }

    [Theory]
    [InlineData("D:/repos/solventius-harness", "solventius-harness")]
    [InlineData("/home/me/My Project!/", "my-project")]
    [InlineData("/", "solv")]
    [InlineData(null, "solv")]
    [InlineData("/x/Ăbc  Def", "bc-def")]
    public void Slug_is_the_folder_name_in_lower_case_letters_digits_and_dashes(string? workspace, string expected)
    {
        Assert.Equal(expected, WebServer.Slug(workspace));
    }

    [Theory]
    [InlineData("127.0.0.1", "localhost")]
    [InlineData("", "localhost")]
    [InlineData("0.0.0.0", "+")]
    [InlineData("*", "+")]
    [InlineData("192.168.1.20", "192.168.1.20")]
    public void Bind_setting_maps_to_the_listener_host(string bind, string expected)
    {
        Assert.Equal(expected, WebServer.ListenHost(bind));
    }

    private static byte[] TinyPng() => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, .. "IHDR"u8.ToArray(), 0, 0, 0, 2, 0, 0, 0, 3, 8, 6, 0, 0, 0];

    private HttpRequestMessage ImageRequest(string contentType, byte[] body, bool signed = true)
    {
        var request = signed ? Signed(HttpMethod.Post, "api/image") : new HttpRequestMessage(HttpMethod.Post, _root + "api/image");
        request.Content = new ByteArrayContent(body);
        request.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(contentType);
        return request;
    }

    [Fact]
    public async Task An_uploaded_image_is_saved_and_its_path_is_returned()
    {
        using var response = await _http.SendAsync(ImageRequest("image/png", TinyPng()), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var path = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).RootElement.GetProperty("path").GetString()!;
        try
        {
            Assert.StartsWith(UI.LineEditor.ClipboardImage.Folder, path);
            Assert.EndsWith(".png", path);
            var result = ImageAttachment.Parse($"look \"{path}\"", Path.GetTempPath(), Path.GetTempPath());
            Assert.Equal((2, 3), (result.Images.Single().Width, result.Images.Single().Height));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task An_upload_that_is_not_an_image_type_is_refused()
    {
        using var response = await _http.SendAsync(ImageRequest("application/pdf", TinyPng()), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.UnsupportedMediaType, response.StatusCode);
    }

    [Fact]
    public async Task An_upload_over_five_megabytes_is_refused()
    {
        using var response = await _http.SendAsync(ImageRequest("image/png", new byte[5 * 1024 * 1024 + 1]), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
    }

    [Fact]
    public async Task An_upload_without_the_token_is_refused()
    {
        using var response = await _http.SendAsync(ImageRequest("image/png", TinyPng(), signed: false), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public void Saved_images_are_in_a_folder_only_the_user_can_open()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Unix file modes only");
            return;
        }

        var (path, _) = UI.LineEditor.ClipboardImage.SaveUpload(TinyPng(), ".png");
        File.Delete(path!);

        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(UI.LineEditor.ClipboardImage.Folder));
    }
}

[Collection(nameof(ExitCodeCollection))]
public sealed class WebModuleTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "solv-web-" + Guid.NewGuid().ToString("N"));
    private readonly HarnessSettings _settings = new();
    private readonly SessionData _session = new();
    private readonly CommandHandler _handler;
    private readonly List<string> _opened = [];

    public WebModuleTests()
    {
        Environment.ExitCode = 0;
        _session.AppFolder = _dir;
        _session.WorkspaceRoot = Path.Combine(_dir, "My App");
        _settings.UserSettings.WebPort = WebServerTests.FreePort();
        _handler = new CommandHandler(_settings, _session)
        {
            OpenUrl = url =>
            {
                _opened.Add(url);
                return true;
            }
        };
    }

    public void Dispose()
    {
        Environment.ExitCode = 0;
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, true);
        }
    }

    [Fact]
    public void Start_with_the_argument_records_the_address_in_the_transcript_without_the_token()
    {
        string folder = Path.Combine(_dir, "logs");
        var log = new Logger.Logger { IsLogEnabled = true };
        log.Open(folder, "id");
        _settings.UserSettings.WebPort = WebServerTests.FreePort();
        var mirror = WebModule.Attach(["--web"], new FakeUi(), () => null, _settings, _session, new Backend.ModelCatalog(_settings), _handler, log);

        mirror.ShowWelcome("m", "e", "w", SessionMode.Auto);
        string token = File.ReadAllText(Path.Combine(_dir, ".solv", WebModule.TokenFile)).Trim();
        log.Dispose();

        string transcript = File.ReadAllText(Directory.GetFiles(folder, "*" + Logger.Logger.TranscriptExtension).Single());
        Assert.Contains("?t=[hidden]", transcript);
        Assert.DoesNotContain(token, transcript);
    }

    [Fact]
    public void Without_the_argument_the_server_stays_off_and_web_says_how_to_start_it()
    {
        var ui = new FakeUi();

        var result = WebModule.Attach([], ui, () => null, _settings, _session, new Backend.ModelCatalog(_settings), _handler);

        var mirror = Assert.IsType<MirrorUi>(result);
        Assert.Same(ui, mirror.Terminal);
        mirror.ShowWelcome("m", "e", "w", SessionMode.Auto);
        Assert.Empty(ui.Infos);
        var off = _handler.ExecuteCommand("/web");
        Assert.Contains("/web start", off);
        Assert.Contains("--web", off);
        Assert.Empty(SessionRegistry.ReadLive(WebSessions.RegistryFolder(Path.Combine(_dir, ".solv"))));
    }

    [Theory]
    [InlineData("/web start", false)]
    [InlineData("/web open", true)]
    public void Web_start_and_open_start_the_server_later(string command, bool opens)
    {
        WebModule.Attach([], new FakeUi(), () => null, _settings, _session, new Backend.ModelCatalog(_settings), _handler);

        var text = _handler.ExecuteCommand(command);
        for (int attempt = 0; attempt < 10 && text.StartsWith("Web UI not started"); attempt++)
        {
            _settings.UserSettings.WebPort = WebServerTests.FreePort();
            text = _handler.ExecuteCommand(command);
        }

        var session = Assert.Single(SessionRegistry.ReadLive(WebSessions.RegistryFolder(Path.Combine(_dir, ".solv"))));
        try
        {
            var token = File.ReadAllText(Path.Combine(_dir, ".solv", WebModule.TokenFile)).Trim();
            var expected = $"http://localhost:{_settings.UserSettings.WebPort}/my-app/?t={token}";
            Assert.Contains(expected, text);
            Assert.Contains($"Session id: {session.Id}", text);
            Assert.Equal(opens, text.Contains("Opened"));
            Assert.Equal(opens ? [expected] : [], _opened);
            Assert.Contains(expected, _handler.ExecuteCommand("/web start"));
            Assert.Single(SessionRegistry.ReadLive(WebSessions.RegistryFolder(Path.Combine(_dir, ".solv"))));
        }
        finally
        {
            SessionRegistry.Delete(WebSessions.RegistryFolder(Path.Combine(_dir, ".solv")), session.Id);
        }
    }

    [Fact]
    public void With_the_argument_the_ui_is_mirrored_and_the_argument_is_accepted()
    {
        var result = WebModule.Attach(["--web"], new FakeUi(), () => null, _settings, _session, new Backend.ModelCatalog(_settings), _handler);
        _handler.ExecuteArguments(["--web"], out var start);

        Assert.IsType<MirrorUi>(result);
        Assert.True(start);
        Assert.Equal(0, Environment.ExitCode);
    }

    [Fact]
    public void Starting_shows_the_address_and_web_open_opens_it()
    {
        var module = new WebModule(_settings, _session, new Backend.ModelCatalog(_settings), _handler);
        var terminal = new FakeUi();
        var mirror = new MirrorUi(terminal, new WebUi(), () => null, () => true);
        try
        {
            module.Start(mirror);
            for (int attempt = 0; attempt < 10 && module.Server == null; attempt++)
            {
                terminal.Errors.Clear();
                _settings.UserSettings.WebPort = WebServerTests.FreePort();
                module.Start(mirror);
            }
            Assert.Empty(terminal.Errors);

            var token = File.ReadAllText(Path.Combine(_dir, ".solv", WebModule.TokenFile)).Trim();
            var expected = $"http://localhost:{_settings.UserSettings.WebPort}/my-app/?t={token}";
            Assert.Contains(terminal.Infos, i => i.Contains(expected));
            Assert.Empty(terminal.Warnings);
            Assert.Contains(expected, _handler.ExecuteCommand("/web"));
            Assert.Contains("Opened", _handler.ExecuteCommand("/web open"));
            Assert.Equal([expected], _opened);
            Assert.StartsWith("Unknown option", _handler.ExecuteCommand("/web close"));
            Assert.Contains(expected, _handler.ExecuteCommand("/web start"));

            var session = Assert.Single(SessionRegistry.ReadLive(WebSessions.RegistryFolder(Path.Combine(_dir, ".solv"))));
            Assert.Equal(Environment.ProcessId, session.Pid);
            Assert.Equal($"http://localhost:{_settings.UserSettings.WebPort}/my-app/", session.Url);
            Assert.Contains($"Session id: {session.Id}", _handler.ExecuteCommand("/web"));
        }
        finally
        {
            module.Server?.Dispose();
        }
    }

    [Fact]
    public void The_session_arguments_are_in_the_help()
    {
        WebModule.Attach([], new FakeUi(), () => null, _settings, _session, new Backend.ModelCatalog(_settings), _handler);

        var help = _handler.ExecuteArguments(["--help", WebModule.HelpCategory], out var start);

        Assert.False(start);
        Assert.Contains("--web-only", help);
        Assert.Contains("--list-sessions", help);
        Assert.Contains("--kill <id>", help);
        Assert.Contains($"  {WebModule.HelpCategory} - ", _handler.ExecuteArguments(["--help"], out _));
    }

    [Fact]
    public void The_token_is_created_once_and_reused()
    {
        var path = Path.Combine(_dir, ".solv", WebModule.TokenFile);

        var first = WebModule.LoadOrCreateToken(path);
        var second = WebModule.LoadOrCreateToken(path);

        Assert.Equal(32, first.Length);
        Assert.Equal(first, second);
    }

    [Fact]
    public void A_too_short_token_file_is_replaced()
    {
        var path = Path.Combine(_dir, ".solv", WebModule.TokenFile);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "abc");

        Assert.Equal(32, WebModule.LoadOrCreateToken(path).Length);
    }

    [Fact]
    public async Task The_selftest_check_passes()
    {
        await WebModule.SelfTestAsync();
    }

    [Fact]
    public void Invalid_port_or_bind_returns_error_instead_of_throwing()
    {
        using var server = new WebServer(new WebUi(), () => new WebState([], null, [], "", null, "1.0"), "0123456789abcdef0123456789abcdef");

        Assert.NotNull(server.Start("127.0.0.1", 0, "ws"));
        Assert.NotNull(server.Start("127.0.0.1", 70000, "ws"));
        Assert.NotNull(server.Start("http://127.0.0.1", WebServerTests.FreePort(), "ws"));
    }

    [Fact]
    public async Task Empty_or_spoofed_image_upload_is_refused_and_pages_send_no_referrer()
    {
        const string token = "0123456789abcdef0123456789abcdef";
        using var server = new WebServer(new WebUi(), () => new WebState([], null, [], "", null, "1.0"), token)
        {
            SettingsPostAsync = (_, _, _) => throw new InvalidOperationException("boom")
        };
        string? error = "not started";
        for (int attempt = 0; attempt < 10 && error != null; attempt++)
        {
            error = server.Start("127.0.0.1", WebServerTests.FreePort(), "hardening-ws");
        }
        Assert.Null(error);
        var root = $"http://localhost:{server.Port}{server.Path}";
        var ct = TestContext.Current.CancellationToken;
        using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });

        using var redirect = await http.GetAsync($"{root}?t={token}", ct);
        Assert.Equal("no-referrer", Assert.Single(redirect.Headers.GetValues("Referrer-Policy")));

        using var pageReq = new HttpRequestMessage(HttpMethod.Get, root);
        pageReq.Headers.Add("Cookie", $"{server.CookieName}={server.CookieValue}");
        using var page = await http.SendAsync(pageReq, ct);
        Assert.Equal("no-referrer", Assert.Single(page.Headers.GetValues("Referrer-Policy")));

        using var emptyReq = new HttpRequestMessage(HttpMethod.Post, root + "api/image") { Content = new ByteArrayContent([]) };
        emptyReq.Headers.Add("Cookie", $"{server.CookieName}={server.CookieValue}");
        emptyReq.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/png");
        using var emptyResp = await http.SendAsync(emptyReq, ct);
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, emptyResp.StatusCode);

        using var fakeReq = new HttpRequestMessage(HttpMethod.Post, root + "api/image") { Content = new ByteArrayContent("not a png"u8.ToArray()) };
        fakeReq.Headers.Add("Cookie", $"{server.CookieName}={server.CookieValue}");
        fakeReq.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/png");
        using var fakeResp = await http.SendAsync(fakeReq, ct);
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, fakeResp.StatusCode);

        using var crashReq = new HttpRequestMessage(HttpMethod.Post, root + "api/settings") { Content = new StringContent("{}", Encoding.UTF8, "application/json") };
        crashReq.Headers.Add("Cookie", $"{server.CookieName}={server.CookieValue}");
        using var crashResp = await http.SendAsync(crashReq, ct);
        Assert.Equal(HttpStatusCode.InternalServerError, crashResp.StatusCode);
    }
}
