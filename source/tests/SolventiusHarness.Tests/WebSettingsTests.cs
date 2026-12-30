using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

using SolventiusHarness.Backend;
using SolventiusHarness.Core;
using SolventiusHarness.Web;

namespace SolventiusHarness.Tests;

public class WebSettingsTests
{
    private readonly HarnessSettings _settings = new();

    private WebSettingsContext Context()
    {
        return new WebSettingsContext(_settings, [("Auto", "Auto: does it"), ("Manual", "Manual: asks")], ["qwen", "gemma"]);
    }

    private static JsonElement Json(string json)
    {
        return JsonDocument.Parse(json).RootElement.Clone();
    }

    [Fact]
    public void Every_user_setting_is_in_the_window_or_listed_as_file_only()
    {
        var shown = WebSettings.Fields.Select(f => f.Key)
            .Concat(WebSettings.FileOnly.Select(k => k.Split(':')[0]))
            .Concat(["user_models", "backends", "search_providers", "mcp_servers"])
            .ToHashSet();

        var missing = typeof(UserSettings).GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Select(p => JsonNamingPolicy.SnakeCaseLower.ConvertName(p.Name))
            .Where(name => !shown.Contains(name))
            .ToList();

        Assert.Empty(missing);
    }

    [Fact]
    public void Field_keys_are_real_settings_and_defaults_match_a_new_settings_object()
    {
        var names = typeof(UserSettings).GetProperties().Select(p => JsonNamingPolicy.SnakeCaseLower.ConvertName(p.Name)).ToHashSet();
        var fresh = new UserSettings();

        foreach (var field in WebSettings.Fields)
        {
            Assert.Contains(field.Key, names);
            Assert.Equal(field.Default, field.Get(fresh));
        }
    }

    [Fact]
    public void Key_command_and_the_web_address_are_never_editable()
    {
        var keys = WebSettings.Fields.Select(f => f.Key).ToList();

        Assert.DoesNotContain("key_command", keys);
        Assert.DoesNotContain("web_bind", keys);
        Assert.DoesNotContain("web_port", keys);
    }

    [Fact]
    public void Apply_sets_valid_values()
    {
        var errors = WebSettings.Apply(Context(), Json("""{"show_reasoning":true,"web_idle_minutes":5,"system_prompt":"a\r\nb","default_session_mode":"Manual","classifier_model":"gemma"}"""));

        Assert.Empty(errors);
        var s = _settings.UserSettings;
        Assert.True(s.ShowReasoning);
        Assert.Equal(5, s.WebIdleMinutes);
        Assert.Equal("a\nb", s.SystemPrompt);
        Assert.Equal("Manual", s.DefaultSessionMode);
        Assert.Equal("gemma", s.ClassifierModel);
    }

    [Fact]
    public void One_bad_value_changes_nothing()
    {
        var errors = WebSettings.Apply(Context(), Json("""{"show_reasoning":true,"web_idle_minutes":5000}"""));

        Assert.Equal("must be from 0 to 1440", errors["web_idle_minutes"]);
        Assert.False(_settings.UserSettings.ShowReasoning);
        Assert.Equal(30, _settings.UserSettings.WebIdleMinutes);
    }

    [Theory]
    [InlineData("""{"web_port":9000}""", "web_port", "only in settings.json")]
    [InlineData("""{"key_command":"x"}""", "key_command", "only in settings.json")]
    [InlineData("""{"nonsense":1}""", "nonsense", "unknown setting")]
    [InlineData("""{"sub_agents":false}""", "sub_agents", "changes at once with /sub-agents")]
    [InlineData("""{"show_reasoning":"yes"}""", "show_reasoning", "must be on or off")]
    [InlineData("""{"web_idle_minutes":1.5}""", "web_idle_minutes", "must be a whole number")]
    [InlineData("""{"classifier_model":"llama"}""", "classifier_model", "pick one from the list")]
    [InlineData("""{"default_session_mode":"Yolo"}""", "default_session_mode", "pick one from the list")]
    [InlineData("""{"system_prompt":5}""", "system_prompt", "must be text")]
    public void Apply_refuses_what_it_must_not_change(string json, string key, string message)
    {
        var errors = WebSettings.Apply(Context(), Json(json));

        Assert.Equal(message, errors[key]);
    }

    [Fact]
    public void Apply_needs_an_object()
    {
        Assert.NotEmpty(WebSettings.Apply(Context(), default));
    }

    [Fact]
    public void Long_extra_instructions_are_refused()
    {
        var errors = WebSettings.Apply(Context(), Json(JsonSerializer.Serialize(new Dictionary<string, string> { ["system_prompt"] = new string('x', WebSettings.MaxTextChars + 1) })));

        Assert.Contains("system_prompt", errors.Keys);
    }

    [Fact]
    public void Classifier_options_are_session_model_off_and_every_model()
    {
        var field = WebSettings.Fields.Single(f => f.Key == "classifier_model");

        Assert.Equal(["", Classifier.Off, "qwen", "gemma"], WebSettings.Options(field, Context()).Select(o => o.Value));
    }

    [Fact]
    public void Search_options_are_the_providers()
    {
        _settings.UserSettings.SearchProviders = [new SearchProviderData { Id = "4get", Endpoint = "http://a" }];
        var field = WebSettings.Fields.Single(f => f.Key == "active_search_provider");

        Assert.Equal(["", "4get"], WebSettings.Options(field, Context()).Select(o => o.Value));
    }

    [Fact]
    public void Add_a_user_model_with_a_trailing_slash()
    {
        var error = WebSettings.EditUserModel(_settings, Json("""{"action":"add","model":{"id":" qwen ","endpoint":"http://localhost:8080","context_size":32768,"vision":true}}"""));

        Assert.Null(error);
        var model = Assert.Single(_settings.UserSettings.UserModels);
        Assert.Equal("qwen", model.Id);
        Assert.Equal("http://localhost:8080/", model.Endpoint);
        Assert.Equal(32768, model.ContextSize);
        Assert.True(model.Vision);
    }

    [Fact]
    public void Edit_keeps_the_file_only_fields()
    {
        _settings.UserSettings.UserModels.Add(new ModelConfig { Id = "a", Endpoint = "http://x/", MaxTokens = 4096, CompactAt = 80, ParallelToolCalls = false, Vision = true });

        var error = WebSettings.EditUserModel(_settings, Json("""{"action":"edit","index":0,"model":{"id":"b","endpoint":"http://y/","context_size":null}}"""));

        Assert.Null(error);
        var model = _settings.UserSettings.UserModels[0];
        Assert.Equal("b", model.Id);
        Assert.Equal("http://y/", model.Endpoint);
        Assert.Null(model.ContextSize);
        Assert.Null(model.Vision);
        Assert.Equal(4096, model.MaxTokens);
        Assert.Equal(80, model.CompactAt);
        Assert.False(model.ParallelToolCalls);
    }

    [Fact]
    public void Remove_a_user_model()
    {
        _settings.UserSettings.UserModels.Add(new ModelConfig { Id = "a", Endpoint = "http://x/" });

        Assert.Null(WebSettings.EditUserModel(_settings, Json("""{"action":"remove","index":0}""")));
        Assert.Empty(_settings.UserSettings.UserModels);
    }

    [Theory]
    [InlineData("""{"action":"add","model":{"id":"","endpoint":"http://x/"}}""", "name")]
    [InlineData("""{"action":"add","model":{"id":"a","endpoint":"ftp://x/"}}""", "http://")]
    [InlineData("""{"action":"add","model":{"id":"a","endpoint":"localhost:8080"}}""", "http://")]
    [InlineData("""{"action":"add","model":{"id":"a","endpoint":"http://x/","context_size":10}}""", "context size")]
    [InlineData("""{"action":"add","model":{"id":"a","endpoint":"http://x/","context_size":"big"}}""", "context size")]
    [InlineData("""{"action":"add","model":{"id":"dup","endpoint":"http://X/"}}""", "already")]
    [InlineData("""{"action":"edit","index":5,"model":{"id":"a","endpoint":"http://x/"}}""", "no such model")]
    [InlineData("""{"action":"remove"}""", "no such model")]
    [InlineData("""{"action":"rename","index":0}""", "unknown action")]
    [InlineData("""{"index":0}""", "action missing")]
    [InlineData("""{"action":"add"}""", "model missing")]
    public void User_model_mistakes_are_explained(string json, string part)
    {
        _settings.UserSettings.UserModels.Add(new ModelConfig { Id = "dup", Endpoint = "http://x/" });

        var error = WebSettings.EditUserModel(_settings, Json(json));

        Assert.Contains(part, error);
        Assert.Single(_settings.UserSettings.UserModels);
    }

    [Fact]
    public void Remove_a_backend_by_index()
    {
        _settings.UserSettings.Backends = [new Backends { Id = "a" }, new Backends { Id = "b" }];

        Assert.Equal("no such server", WebSettings.RemoveBackend(_settings, Json("""{"index":2}""")));
        Assert.Null(WebSettings.RemoveBackend(_settings, Json("""{"index":0}""")));
        Assert.Equal("b", Assert.Single(_settings.UserSettings.Backends).Id);
    }

    [Theory]
    [InlineData("cmd", "KEY", "v", "s", "from a command (key_command)")]
    [InlineData(null, "KEY", "v", null, "from KEY")]
    [InlineData(null, "KEY", null, "s", "saved")]
    [InlineData(null, "KEY", null, null, "missing (KEY is not set)")]
    [InlineData(null, null, null, null, "none")]
    public void Key_status_never_shows_the_key(string? command, string? env, string? envValue, string? saved, string expected)
    {
        var backend = new Backends { Id = "claude", KeyCommand = command, ApiKeyEnv = env };

        Assert.Equal(expected, WebSettings.KeyStatus(backend, _ => envValue, _ => saved));
    }

    [Fact]
    public void Json_has_fields_models_and_servers_but_no_secrets()
    {
        _settings.UserSettings.Backends = [new Backends { Id = "claude", Endpoint = "https://api.anthropic.com/", ApiKeyEnv = "ANTHROPIC_API_KEY", KeyCommand = "op read secret-path" }];
        _settings.UserSettings.UserModels.Add(new ModelConfig { Id = "mine", Endpoint = "http://x/", ContextSize = 8192 });

        var text = WebSettings.Json(Context(), [], null, _ => "saved", canRestart: true, restartNeeded: false);
        var json = Json(text);

        Assert.DoesNotContain("secret-path", text);
        Assert.Equal(WebSettings.Fields.Count, json.GetProperty("fields").GetArrayLength());
        var idle = json.GetProperty("fields").EnumerateArray().Single(f => f.GetProperty("key").GetString() == "web_idle_minutes");
        Assert.Equal(30, idle.GetProperty("value").GetInt32());
        Assert.Equal(1440, idle.GetProperty("max").GetInt32());
        var mode = json.GetProperty("fields").EnumerateArray().Single(f => f.GetProperty("key").GetString() == "default_session_mode");
        Assert.Equal(["Auto", "Manual"], mode.GetProperty("options").EnumerateArray().Select(o => o.GetProperty("value").GetString()));
        var backend = json.GetProperty("backends")[0];
        Assert.Equal("saved", backend.GetProperty("key").GetString());
        Assert.True(backend.GetProperty("key_command").GetBoolean());
        Assert.Equal(8192, json.GetProperty("user_models")[0].GetProperty("context_size").GetInt32());
        Assert.True(json.GetProperty("can_restart").GetBoolean());
        Assert.Contains("key_command", json.GetProperty("file_only").EnumerateArray().Select(k => k.GetString()));
    }

    [Theory]
    [InlineData(new[] { "--web" }, "abc", new[] { "--web", "--resume", "abc" })]
    [InlineData(new[] { "--web", "--resume", "old" }, "abc", new[] { "--web", "--resume", "abc" })]
    [InlineData(new[] { "--resume", "--web" }, "abc", new[] { "--web", "--resume", "abc" })]
    [InlineData(new[] { "--continue", "--web", "--model", "3" }, "abc", new[] { "--web", "--resume", "abc" })]
    [InlineData(new[] { "--setup", "claude", "--workspace", "D:/x" }, "abc", new[] { "--workspace", "D:/x", "--resume", "abc" })]
    [InlineData(new[] { "--web-only", "--web" }, null, new[] { "--web" })]
    public void Restart_arguments_resume_this_session(string[] args, string? id, string[] expected)
    {
        Assert.Equal(expected, WebSettings.RestartArguments(args, id));
    }
}

public sealed class WebSettingsServerTests : IDisposable
{
    private const string Token = "0123456789abcdef0123456789abcdef";
    private readonly WebServer _server;
    private readonly HttpClient _http = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false }) { Timeout = TimeSpan.FromSeconds(10) };
    private readonly string _root;
    private readonly List<(string Action, string Body)> _posts = [];

    public WebSettingsServerTests()
    {
        _server = new WebServer(new WebUi(), () => new WebState([], null, [], "", null, "1.0"), Token)
        {
            SettingsJson = () => "{\"fields\":[]}",
            SettingsPost = (action, body) =>
            {
                _posts.Add((action, body.GetRawText()));
                return action == "restart" ? (409, "{\"error\":\"busy\"}") : (200, "{\"ok\":true}");
            }
        };
        string? error = "not started";
        for (int attempt = 0; attempt < 10 && error != null; attempt++)
        {
            error = _server.Start("127.0.0.1", WebServerTests.FreePort(), "settings-ws");
        }
        Assert.Null(error);
        _root = $"http://localhost:{_server.Port}{_server.Path}";
    }

    public void Dispose()
    {
        _http.Dispose();
        _server.Dispose();
    }

    private Task<HttpResponseMessage> Send(HttpMethod method, string route, string? json = null, bool signed = true)
    {
        var request = new HttpRequestMessage(method, _root + route);
        if (signed)
        {
            request.Headers.Add("Cookie", $"{_server.CookieName}={_server.CookieValue}");
        }
        if (json != null)
        {
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        }
        return _http.SendAsync(request, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Settings_routes_need_the_token()
    {
        using var get = await Send(HttpMethod.Get, "api/settings", signed: false);
        using var post = await Send(HttpMethod.Post, "api/settings", "{}", signed: false);
        using var restart = await Send(HttpMethod.Post, "api/restart", "{}", signed: false);

        Assert.Equal(HttpStatusCode.Unauthorized, get.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, post.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, restart.StatusCode);
        Assert.Empty(_posts);
    }

    [Fact]
    public async Task Each_post_route_reaches_the_handler_with_its_action()
    {
        using var settings = await Send(HttpMethod.Post, "api/settings", """{"values":{"a":1}}""");
        using var models = await Send(HttpMethod.Post, "api/user-models", """{"action":"remove","index":0}""");
        using var backends = await Send(HttpMethod.Post, "api/backends", """{"index":0}""");
        using var restart = await Send(HttpMethod.Post, "api/restart", "{}");

        Assert.Equal(HttpStatusCode.OK, settings.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, restart.StatusCode);
        Assert.Equal(["settings", "user-models", "backends", "restart"], _posts.Select(p => p.Action));
        Assert.Contains("\"a\":1", _posts[0].Body);
    }

    [Fact]
    public async Task A_body_that_is_not_json_answers_400()
    {
        using var response = await Send(HttpMethod.Post, "api/settings", "not json");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(_posts);
    }

    [Fact]
    public async Task Get_returns_the_settings_json()
    {
        using var response = await Send(HttpMethod.Get, "api/settings");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("{\"fields\":[]}", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }
}

public sealed class WebModuleRestartTests
{
    [Fact]
    public void Restart_is_refused_outside_a_hidden_session()
    {
        var settings = new HarnessSettings();
        var session = new SessionData();
        var module = new WebModule(settings, session, new ModelCatalog(settings), new CommandHandler(settings, session));

        Assert.False(module.CanRestart);
        Assert.Contains("--web-only", module.Restart());
    }

    [Fact]
    public void Full_mode_is_excluded_from_default_session_mode_and_short_unknown_key_is_unknown()
    {
        var settings = new HarnessSettings();
        var ctx = new WebSettingsContext(settings, [("Auto", "Auto"), ("Full", "Full")], []);
        var field = WebSettings.Fields.Single(f => f.Key == "default_session_mode");

        Assert.DoesNotContain("Full", WebSettings.Options(field, ctx).Select(o => o.Value));
        var errors = WebSettings.Apply(ctx, JsonDocument.Parse("""{"default_session_mode":"Full","k":1}""").RootElement.Clone());
        Assert.Equal("pick one from the list", errors["default_session_mode"]);
        Assert.Equal("unknown setting", errors["k"]);
    }

    [Fact]
    public void EditUserModel_rejects_empty_host_and_duplicate_on_add_with_index()
    {
        var settings = new HarnessSettings();
        settings.UserSettings.UserModels.Add(new ModelConfig { Id = "dup", Endpoint = "http://x/" });

        Assert.Contains("http://", WebSettings.EditUserModel(settings, JsonDocument.Parse("""{"action":"add","model":{"id":"a","endpoint":"http:///"}}""").RootElement.Clone()));
        Assert.Contains("already", WebSettings.EditUserModel(settings, JsonDocument.Parse("""{"action":"add","index":0,"model":{"id":"dup","endpoint":"http://x/"}}""").RootElement.Clone()));
    }
}
