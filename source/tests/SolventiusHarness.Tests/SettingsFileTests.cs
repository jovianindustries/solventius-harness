using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

using SolventiusHarness.Core;

namespace SolventiusHarness.Tests;

public class SettingsFileTests : IDisposable
{
    private static string ExamplePath([CallerFilePath] string source = "")
    {
        return Path.GetFullPath(Path.Combine(Path.GetDirectoryName(source)!, "..", "..", "docs", "settings.example.jsonc"));
    }

    private static string MergedJson(string known, string ours, string disk)
    {
        return SettingsFile.Merge(JsonNode.Parse(known), JsonNode.Parse(ours), JsonNode.Parse(disk))!.ToJsonString();
    }

    [Fact]
    public void Save_keeps_a_change_another_instance_made_to_a_key_this_one_did_not_touch()
    {
        string known = """{"user_settings":{"thinking":"low","mcp_servers":{"a":{"command":"x"}}},"app_state":{"active_model":"m1"}}""";
        string ours = """{"user_settings":{"thinking":"high","mcp_servers":{"a":{"command":"x"}}},"app_state":{"active_model":"m1"}}""";
        string disk = """{"user_settings":{"thinking":"low","mcp_servers":{"a":{"command":"x"},"b":{"command":"y"}}},"app_state":{"active_model":"m2"}}""";

        Assert.Equal("""{"user_settings":{"thinking":"high","mcp_servers":{"a":{"command":"x"},"b":{"command":"y"}}},"app_state":{"active_model":"m2"}}""", MergedJson(known, ours, disk));
    }

    [Fact]
    public void Save_follows_a_delete_by_another_instance_and_ours_wins_a_conflict()
    {
        string known = """{"servers":{"a":1,"b":2},"model":"m1"}""";
        string ours = """{"servers":{"a":1,"b":2},"model":"m3"}""";
        string disk = """{"servers":{"a":1},"model":"m2"}""";

        Assert.Equal("""{"servers":{"a":1},"model":"m3"}""", MergedJson(known, ours, disk));
    }

    [Fact]
    public async Task Save_does_not_undo_a_change_another_instance_made_on_disk()
    {
        string path = Path.Combine(Path.GetTempPath(), "harness-tests", $"settings-{Guid.NewGuid():N}.json");
        try
        {
            var (settings, _, _) = await SettingsFile.LoadOrCreateAsync(path);
            var other = JsonNode.Parse(await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken))!;
            other["user_settings"]!["system_prompt"] = "from the other instance";
            await File.WriteAllTextAsync(path, other.ToJsonString(), TestContext.Current.CancellationToken);
            settings!.AppState.ActiveModel = "mine";

            await SettingsFile.SaveAsync(settings, path);

            var saved = JsonNode.Parse(await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken))!;
            Assert.Equal("from the other instance", (string?)saved["user_settings"]!["system_prompt"]);
            Assert.Equal("mine", (string?)saved["app_state"]!["active_model"]);
            Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(path)!, Path.GetFileName(path) + ".*.tmp"));
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static JsonNode ExampleJson()
    {
        return JsonNode.Parse(File.ReadAllText(ExamplePath()), documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip })!;
    }

    private static void CollectKeys(JsonNode? node, HashSet<string> keys)
    {
        if (node is JsonObject obj)
        {
            foreach (var (key, value) in obj)
            {
                keys.Add(key);
                CollectKeys(value, keys);
            }
        }
        else if (node is JsonArray array)
        {
            foreach (JsonNode? item in array)
            {
                CollectKeys(item, keys);
            }
        }
    }

    [Theory]
    [InlineData(typeof(HarnessSettings))]
    [InlineData(typeof(UserSettings))]
    [InlineData(typeof(AppState))]
    [InlineData(typeof(ModelThinking))]
    [InlineData(typeof(ModelConfig))]
    [InlineData(typeof(SearchProviderData))]
    [InlineData(typeof(Backends))]
    public void Example_file_shows_every_setting(Type type)
    {
        var keys = new HashSet<string>();
        CollectKeys(ExampleJson(), keys);

        var settings = type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.CanWrite && p.Name != "EqualityContract" && p.GetCustomAttribute<JsonIgnoreAttribute>() is null)
            .Select(p => JsonNamingPolicy.SnakeCaseLower.ConvertName(p.Name));

        Assert.All(settings, s => Assert.Contains(s, keys));
    }

    [Fact]
    public async Task Example_file_without_its_comments_loads_as_settings()
    {
        await File.WriteAllTextAsync(SettingsPath, ExampleJson().ToJsonString(), TestContext.Current.CancellationToken);

        var (settings, created, error) = await SettingsFile.LoadOrCreateAsync(SettingsPath);

        Assert.False(created);
        Assert.Equal(Error.None, error);
        Assert.Equal(6, settings!.UserSettings.Backends!.Count);
        Assert.Equal(2, settings.UserSettings.UserModels.Count);
        Assert.Equal(2, settings.UserSettings.SearchProviders!.Count);
        Assert.Equal(2, settings.AppState.ModelThinking.Count);
        Assert.All(settings.UserSettings.Backends, b => Assert.True(BackendTypeIsValid(b.Type)));
    }

    private static bool BackendTypeIsValid(string? type)
    {
        return type is null || Backend.BackendProvider.TryParseType(type, out _);
    }

    [Fact]
    public async Task Example_file_with_its_comments_does_not_load_as_settings()
    {
        File.Copy(ExamplePath(), SettingsPath);

        var (settings, _, error) = await SettingsFile.LoadOrCreateAsync(SettingsPath);

        Assert.Null(settings);
        Assert.NotEqual(Error.None, error);
    }

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "harness-tests", Guid.NewGuid().ToString("N"));
    private string SettingsPath => Path.Combine(_dir, "settings.json");

    public SettingsFileTests()
    {
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        Directory.Delete(_dir, true);
    }

    [Fact]
    public async Task First_start_creates_an_empty_skills_folder_next_to_the_settings()
    {
        await SettingsFile.LoadOrCreateAsync(SettingsPath);

        Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(_dir, "skills")));
    }

    [Fact]
    public async Task New_settings_have_the_cost_pages_of_the_cloud_backends()
    {
        var (settings, _, _) = await SettingsFile.LoadOrCreateAsync(SettingsPath);

        var pages = settings!.UserSettings.Backends!.ToDictionary(b => b.Id!, b => b.CostPage);
        Assert.Null(pages["Local"]);
        Assert.Equal("https://aistudio.google.com/billing", pages["gemini"]);
        Assert.Equal("https://platform.claude.com/cost", pages["claude"]);
        Assert.Equal("https://platform.openai.com/usage", pages["openai"]);
        Assert.Contains("\"cost_page\": \"https://platform.claude.com/cost\"", await File.ReadAllTextAsync(SettingsPath, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Reading_adds_missing_cost_pages_and_keeps_the_users_own()
    {
        await File.WriteAllTextAsync(SettingsPath, """
            {"user_settings":{"backends":[
              {"id":"claude","endpoint":"https://api.anthropic.com/"},
              {"id":"gem","endpoint":"https://proxy/","type":"gemini"},
              {"id":"mine","endpoint":"https://api.openai.com/v1/","cost_page":"https://billing.example/"},
              {"id":"none","endpoint":"https://api.anthropic.com/","cost_page":""},
              {"id":"bedrock","endpoint":"https://bedrock/v1","type":"generic"}]}}
            """, TestContext.Current.CancellationToken);

        var (settings, _, _) = await SettingsFile.LoadOrCreateAsync(SettingsPath);

        var pages = settings!.UserSettings.Backends!.ToDictionary(b => b.Id!, b => b.CostPage);
        Assert.Equal("https://platform.claude.com/cost", pages["claude"]);
        Assert.Equal("https://aistudio.google.com/billing", pages["gem"]);
        Assert.Equal("https://billing.example/", pages["mine"]);
        Assert.Equal("", pages["none"]);
        Assert.Null(pages["bedrock"]);
        var (reread, _, _) = await SettingsFile.LoadOrCreateAsync(SettingsPath);
        Assert.Equal("https://platform.claude.com/cost", reread!.UserSettings.Backends![0].CostPage);
    }

    [Fact]
    public async Task Null_sections_load_as_empty_defaults()
    {
        await File.WriteAllTextAsync(SettingsPath, """{"user_settings":{"user_models":null,"mcp_servers":null},"app_state":null}""", TestContext.Current.CancellationToken);

        var (settings, created, error) = await SettingsFile.LoadOrCreateAsync(SettingsPath);

        Assert.Equal(Error.None, error);
        Assert.False(created);
        Assert.Empty(settings!.UserSettings.UserModels);
        Assert.Empty(settings.UserSettings.McpServers);
        Assert.Empty(settings.AppState.ModelThinking);
        Assert.Empty(settings.AppState.ModelAutoCompact);
    }

    [Fact]
    public async Task Null_model_maps_in_app_state_load_as_empty()
    {
        await File.WriteAllTextAsync(SettingsPath, """{"user_settings":{},"app_state":{"model_thinking":null,"model_auto_compact":null}}""", TestContext.Current.CancellationToken);

        var (settings, _, _) = await SettingsFile.LoadOrCreateAsync(SettingsPath);

        Assert.Empty(settings!.AppState.ModelThinking);
        Assert.Equal(settings.UserSettings.AutoCompact, settings.AutoCompactFor("m"));
    }

    [Fact]
    public async Task A_file_named_skills_does_not_stop_the_first_start()
    {
        await File.WriteAllTextAsync(Path.Combine(_dir, "skills"), "x", TestContext.Current.CancellationToken);

        var (settings, created, error) = await SettingsFile.LoadOrCreateAsync(SettingsPath);

        Assert.NotNull(settings);
        Assert.True(created);
        Assert.Equal(Error.None, error);
    }

    [Fact]
    public async Task Existing_settings_do_not_bring_the_skills_folder_back()
    {
        await SettingsFile.SaveAsync(new HarnessSettings(), SettingsPath);

        await SettingsFile.LoadOrCreateAsync(SettingsPath);

        Assert.False(Directory.Exists(Path.Combine(_dir, "skills")));
    }

    [Fact]
    public async Task Missing_file_is_created_with_defaults()
    {
        var (settings, created, error) = await SettingsFile.LoadOrCreateAsync(SettingsPath);

        Assert.True(created);
        Assert.Equal(Error.None, error);
        Assert.NotNull(settings);
        Assert.True(File.Exists(SettingsPath));
    }

    [Fact]
    public async Task Created_file_has_a_local_backend_and_the_cloud_backends_with_compact_at()
    {
        var (settings, _, _) = await SettingsFile.LoadOrCreateAsync(SettingsPath);

        var all = settings!.UserSettings.Backends!;
        Assert.Equal(["Local", "gemini", "claude", "openai"], all.Select(b => b.Id));
        Assert.Equal("http://localhost:11434/", all[0].Endpoint);
        Assert.True(string.IsNullOrEmpty(all[0].ApiKeyEnv));
        var backends = all.Skip(1).ToList();
        Assert.All(backends, b => Assert.Equal(150000, b.CompactAt));
        Assert.All(backends, b => Assert.False(string.IsNullOrEmpty(b.ApiKeyEnv)));
        Assert.Contains("\"compact_at\": 150000", await File.ReadAllTextAsync(SettingsPath, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Created_file_loads_back_without_being_recreated()
    {
        await SettingsFile.LoadOrCreateAsync(SettingsPath);

        var (settings, created, error) = await SettingsFile.LoadOrCreateAsync(SettingsPath);

        Assert.False(created);
        Assert.Equal(Error.None, error);
        Assert.NotNull(settings);
    }

    [Fact]
    public async Task Web_settings_default_to_localhost_8787_and_load_from_snake_case()
    {
        Assert.Equal("127.0.0.1", new UserSettings().WebBind);
        Assert.Equal(8787, new UserSettings().WebPort);

        await File.WriteAllTextAsync(SettingsPath, """{"user_settings":{"web_bind":"0.0.0.0","web_port":9000}}""", TestContext.Current.CancellationToken);
        var (settings, _, _) = await SettingsFile.LoadOrCreateAsync(SettingsPath);

        Assert.Equal("0.0.0.0", settings!.UserSettings.WebBind);
        Assert.Equal(9000, settings.UserSettings.WebPort);
    }

    [Fact]
    public async Task Memory_defaults_to_on_with_1000_token_files_and_loads_from_snake_case()
    {
        Assert.True(new UserSettings().Memory);
        Assert.Equal(1000, new UserSettings().MemoryFileTokens);

        await File.WriteAllTextAsync(SettingsPath, """{"user_settings":{"memory":false,"memory_file_tokens":250}}""", TestContext.Current.CancellationToken);
        var (settings, _, _) = await SettingsFile.LoadOrCreateAsync(SettingsPath);

        Assert.False(settings!.UserSettings.Memory);
        Assert.Equal(250, settings.UserSettings.MemoryFileTokens);
    }

    [Fact]
    public async Task Web_idle_minutes_defaults_to_30_and_loads_from_snake_case()
    {
        Assert.Equal(30, new UserSettings().WebIdleMinutes);

        await File.WriteAllTextAsync(SettingsPath, """{"user_settings":{"web_idle_minutes":0}}""", TestContext.Current.CancellationToken);
        var (settings, _, _) = await SettingsFile.LoadOrCreateAsync(SettingsPath);

        Assert.Equal(0, settings!.UserSettings.WebIdleMinutes);
    }

    [Fact]
    public async Task Cleanup_period_defaults_to_30_days_and_loads_from_snake_case()
    {
        Assert.Equal(30, new UserSettings().CleanupPeriodDays);

        await File.WriteAllTextAsync(SettingsPath, """{"user_settings":{"cleanup_period_days":0}}""", TestContext.Current.CancellationToken);
        var (settings, _, _) = await SettingsFile.LoadOrCreateAsync(SettingsPath);

        Assert.Equal(0, settings!.UserSettings.CleanupPeriodDays);
    }

    [Fact]
    public async Task Context_use_note_defaults_to_off_and_loads_from_snake_case()
    {
        Assert.False(new UserSettings().ContextUseNote);

        await File.WriteAllTextAsync(SettingsPath, """{"user_settings":{"context_use_note":true}}""", TestContext.Current.CancellationToken);
        var (settings, _, _) = await SettingsFile.LoadOrCreateAsync(SettingsPath);

        Assert.True(settings!.UserSettings.ContextUseNote);
    }

    [Fact]
    public async Task Defer_tools_above_defaults_to_10_and_loads_from_snake_case()
    {
        Assert.Equal(10, new UserSettings().DeferToolsAbove);

        await File.WriteAllTextAsync(SettingsPath, """{"user_settings":{"defer_tools_above":0}}""", TestContext.Current.CancellationToken);
        var (settings, _, _) = await SettingsFile.LoadOrCreateAsync(SettingsPath);

        Assert.Equal(0, settings!.UserSettings.DeferToolsAbove);
    }

    [Fact]
    public async Task Defer_tools_above_of_a_backend_and_a_model_load_and_stay_unset_when_missing()
    {
        await File.WriteAllTextAsync(SettingsPath, """
            {"user_settings":{
              "backends":[{"id":"g","endpoint":"https://g/","defer_tools_above":0},{"id":"l","endpoint":"http://l/"}],
              "user_models":[{"id":"m","defer_tools_above":25},{"id":"n"}]}}
            """, TestContext.Current.CancellationToken);
        var (settings, _, _) = await SettingsFile.LoadOrCreateAsync(SettingsPath);

        Assert.Equal(0, settings!.UserSettings.Backends![0].DeferToolsAbove);
        Assert.Null(settings.UserSettings.Backends[1].DeferToolsAbove);
        Assert.Equal(25, settings.UserSettings.UserModels[0].DeferToolsAbove);
        Assert.Null(settings.UserSettings.UserModels[1].DeferToolsAbove);
    }

    [Fact]
    public async Task Concurrent_models_of_a_backend_defaults_to_false_and_loads_from_snake_case()
    {
        Assert.False(new Backends().ConcurrentModels);

        await File.WriteAllTextAsync(SettingsPath, """
            {"user_settings":{"backends":[
              {"id":"multi","endpoint":"http://localhost:11434/","concurrent_models":true},
              {"id":"single","endpoint":"http://localhost:8080/"}]}}
            """, TestContext.Current.CancellationToken);
        var (settings, _, _) = await SettingsFile.LoadOrCreateAsync(SettingsPath);

        Assert.True(settings!.UserSettings.Backends![0].ConcurrentModels);
        Assert.False(settings.UserSettings.Backends[1].ConcurrentModels);
    }

    [Fact]
    public async Task Private_defaults_to_false_and_loads_from_snake_case()
    {
        Assert.False(new UserSettings().Private);

        await File.WriteAllTextAsync(SettingsPath, """{"user_settings":{"private":true}}""", TestContext.Current.CancellationToken);
        var (settings, _, _) = await SettingsFile.LoadOrCreateAsync(SettingsPath);

        Assert.True(settings!.UserSettings.Private);
    }

    [Fact]
    public async Task Save_sessions_defaults_to_true_and_loads_from_snake_case()
    {
        Assert.True(new UserSettings().SaveSessions);

        await File.WriteAllTextAsync(SettingsPath, """{"user_settings":{"save_sessions":false}}""", TestContext.Current.CancellationToken);
        var (settings, _, _) = await SettingsFile.LoadOrCreateAsync(SettingsPath);

        Assert.False(settings!.UserSettings.SaveSessions);
    }

    [Fact]
    public async Task Default_session_mode_defaults_to_auto_and_loads_from_snake_case()
    {
        Assert.Equal("Auto", new UserSettings().DefaultSessionMode);

        await File.WriteAllTextAsync(SettingsPath, """{"user_settings":{"default_session_mode":"Plan"}}""", TestContext.Current.CancellationToken);
        var (settings, _, _) = await SettingsFile.LoadOrCreateAsync(SettingsPath);

        Assert.Equal("Plan", settings!.UserSettings.DefaultSessionMode);
    }

    [Fact]
    public async Task Classifier_model_defaults_to_empty_and_loads_from_snake_case()
    {
        Assert.Equal("", new UserSettings().ClassifierModel);

        await File.WriteAllTextAsync(SettingsPath, """{"user_settings":{"classifier_model":"big"}}""", TestContext.Current.CancellationToken);
        var (settings, _, _) = await SettingsFile.LoadOrCreateAsync(SettingsPath);

        Assert.Equal("big", settings!.UserSettings.ClassifierModel);
    }

    [Fact]
    public async Task The_old_shell_judge_model_key_still_loads()
    {
        Assert.Null(new UserSettings().ShellJudgeModel);

        await File.WriteAllTextAsync(SettingsPath, """{"user_settings":{"shell_judge_model":"big"}}""", TestContext.Current.CancellationToken);
        var (settings, _, _) = await SettingsFile.LoadOrCreateAsync(SettingsPath);

        Assert.Equal("big", settings!.UserSettings.ShellJudgeModel);
        Assert.Equal("", settings.UserSettings.ClassifierModel);
    }

    [Fact]
    public async Task Notify_after_seconds_defaults_to_30_and_loads_from_snake_case()
    {
        Assert.Equal(30, new UserSettings().NotifyAfterSeconds);

        await File.WriteAllTextAsync(SettingsPath, """{"user_settings":{"notify_after_seconds":0}}""", TestContext.Current.CancellationToken);
        var (settings, _, _) = await SettingsFile.LoadOrCreateAsync(SettingsPath);

        Assert.Equal(0, settings!.UserSettings.NotifyAfterSeconds);
    }

    [Fact]
    public async Task Created_file_holds_no_api_key()
    {
        await SettingsFile.LoadOrCreateAsync(SettingsPath);

        Assert.DoesNotContain("\"api_key\"", await File.ReadAllTextAsync(SettingsPath, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Existing_file_is_loaded()
    {
        await File.WriteAllTextAsync(SettingsPath, """{"user_settings":{"default_model":"m1","user_models":[{"id":"m1","endpoint":"http://localhost:8080/"}]},"app_state": { "active_model": "m1"}}""", TestContext.Current.CancellationToken);

        var (settings, created, error) = await SettingsFile.LoadOrCreateAsync(SettingsPath);

        Assert.False(created);
        Assert.Equal(Error.None, error);
        Assert.Equal("m1", settings!.AppState!.ActiveModel);
        Assert.Equal("m1", Assert.Single(settings.UserSettings.UserModels).Id);
    }

    [Fact]
    public async Task Search_providers_are_loaded()
    {
        await File.WriteAllTextAsync(SettingsPath, """
            {"user_settings":{"active_search_provider":"searXNG","search_providers":[
              {"id":"4get","endpoint":"http://host:8889"},
              {"id":"searXNG","endpoint":"http://host:8888"}]}}
            """, TestContext.Current.CancellationToken);

        var (settings, _, error) = await SettingsFile.LoadOrCreateAsync(SettingsPath);

        Assert.Equal(Error.None, error);
        Assert.Equal("searXNG", settings!.UserSettings!.ActiveSearchProvider);
        Assert.Collection(settings.UserSettings.SearchProviders!,
            p => { Assert.Equal("4get", p.Id); Assert.Equal("http://host:8889", p.Endpoint); },
            p => { Assert.Equal("searXNG", p.Id); Assert.Equal("http://host:8888", p.Endpoint); });
    }

    [Fact]
    public async Task Empty_search_providers_stay_empty()
    {
        await File.WriteAllTextAsync(SettingsPath, """{"user_settings":{"search_providers":[]}}""", TestContext.Current.CancellationToken);

        var (settings, _, error) = await SettingsFile.LoadOrCreateAsync(SettingsPath);

        Assert.Equal(Error.None, error);
        Assert.Empty(settings!.UserSettings.SearchProviders!);
        Assert.False(SolventiusHarness.Tools.WebSearch.IsConfigured(settings));
    }

    [Fact]
    public async Task Keys_left_out_of_the_file_keep_their_defaults()
    {
        await File.WriteAllTextAsync(SettingsPath, """{"user_settings":{"user_models":[{"id":"m1","endpoint":"http://localhost:8080/"}]}}""", TestContext.Current.CancellationToken);

        var (settings, _, error) = await SettingsFile.LoadOrCreateAsync(SettingsPath);

        Assert.Equal(Error.None, error);
        Assert.Equal(new UserSettings().RequestTimeout, settings!.UserSettings!.RequestTimeout);
        Assert.Equal(new UserSettings().SystemPrompt, settings.UserSettings.SystemPrompt);
        Assert.Equal(new ModelConfig().ContextSize, settings.UserSettings.UserModels.Single().ContextSize);
    }

    [Theory]
    [InlineData("", null)]
    [InlineData(",\"vision\":true", true)]
    [InlineData(",\"vision\":false", false)]
    public async Task Vision_of_a_model_is_read_as_true_false_or_null(string field, bool? expected)
    {
        await File.WriteAllTextAsync(SettingsPath, "{\"user_settings\":{\"user_models\":[{\"id\":\"m1\",\"endpoint\":\"http://localhost:8080/\"" + field + "}]}}", TestContext.Current.CancellationToken);

        var (settings, _, error) = await SettingsFile.LoadOrCreateAsync(SettingsPath);

        Assert.Equal(Error.None, error);
        Assert.Equal(expected, settings!.UserSettings!.UserModels.Single().Vision);
    }

    [Theory]
    [InlineData("", null)]
    [InlineData(",\"parallel_tool_calls\":true", true)]
    [InlineData(",\"parallel_tool_calls\":false", false)]
    public async Task Parallel_tool_calls_of_a_model_is_read_as_true_false_or_null(string field, bool? expected)
    {
        await File.WriteAllTextAsync(SettingsPath, "{\"user_settings\":{\"user_models\":[{\"id\":\"m1\",\"endpoint\":\"http://localhost:8080/\"" + field + "}]}}", TestContext.Current.CancellationToken);

        var (settings, _, error) = await SettingsFile.LoadOrCreateAsync(SettingsPath);

        Assert.Equal(Error.None, error);
        Assert.Equal(expected, settings!.UserSettings!.UserModels.Single().ParallelToolCalls);
    }

    [Fact]
    public async Task Batch_tool_calls_defaults_to_true_and_loads_from_snake_case()
    {
        Assert.True(new UserSettings().BatchToolCalls);

        await File.WriteAllTextAsync(SettingsPath, """{"user_settings":{"batch_tool_calls":false}}""", TestContext.Current.CancellationToken);
        var (settings, _, _) = await SettingsFile.LoadOrCreateAsync(SettingsPath);

        Assert.False(settings!.UserSettings.BatchToolCalls);
    }

    [Fact]
    public async Task Stream_defaults_to_true_and_loads_from_snake_case()
    {
        Assert.True(new UserSettings().Stream);

        await File.WriteAllTextAsync(SettingsPath, """{"user_settings":{"stream":false}}""", TestContext.Current.CancellationToken);
        var (settings, _, _) = await SettingsFile.LoadOrCreateAsync(SettingsPath);

        Assert.False(settings!.UserSettings.Stream);
    }

    [Theory]
    [InlineData("", null)]
    [InlineData(",\"stream\":true", true)]
    [InlineData(",\"stream\":false", false)]
    public async Task Stream_of_a_model_is_read_as_true_false_or_null(string field, bool? expected)
    {
        await File.WriteAllTextAsync(SettingsPath, "{\"user_settings\":{\"user_models\":[{\"id\":\"m1\",\"endpoint\":\"http://localhost:8080/\"" + field + "}]}}", TestContext.Current.CancellationToken);

        var (settings, _, error) = await SettingsFile.LoadOrCreateAsync(SettingsPath);

        Assert.Equal(Error.None, error);
        Assert.Equal(expected, settings!.UserSettings!.UserModels.Single().Stream);
    }

    [Fact]
    public async Task Sub_agents_defaults_to_true_and_loads_from_snake_case()
    {
        Assert.True(new UserSettings().SubAgents);

        await File.WriteAllTextAsync(SettingsPath, """{"user_settings":{"sub_agents":false}}""", TestContext.Current.CancellationToken);
        var (settings, _, _) = await SettingsFile.LoadOrCreateAsync(SettingsPath);

        Assert.False(settings!.UserSettings.SubAgents);
    }

    [Fact]
    public async Task Old_flat_file_is_moved_to_old_and_a_new_one_is_created()
    {
        const string old = """{"default_model":"m1","models":[{"id":"m1"}]}""";
        await File.WriteAllTextAsync(SettingsPath, old, TestContext.Current.CancellationToken);

        var (settings, created, error) = await SettingsFile.LoadOrCreateAsync(SettingsPath);

        Assert.True(created);
        Assert.Equal(Error.None, error);
        Assert.NotNull(settings);
        Assert.Equal(old, await File.ReadAllTextAsync(SettingsPath + ".old", TestContext.Current.CancellationToken));
        Assert.True(File.Exists(SettingsPath));
    }

    [Fact]
    public async Task Created_default_file_is_not_treated_as_old_on_the_next_start()
    {
        const string old = """{"default_model":"m1","models":[{"id":"m1"}]}""";
        await File.WriteAllTextAsync(SettingsPath, old, TestContext.Current.CancellationToken);
        await SettingsFile.LoadOrCreateAsync(SettingsPath);

        var (settings, created, error) = await SettingsFile.LoadOrCreateAsync(SettingsPath);

        Assert.False(created);
        Assert.Equal(Error.None, error);
        Assert.NotNull(settings);
        Assert.Equal(old, await File.ReadAllTextAsync(SettingsPath + ".old", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Fresh_default_file_loads_with_user_settings()
    {
        await SettingsFile.LoadOrCreateAsync(SettingsPath);

        var (settings, created, error) = await SettingsFile.LoadOrCreateAsync(SettingsPath);

        Assert.False(created);
        Assert.Equal(Error.None, error);
        Assert.NotNull(settings?.UserSettings);
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("null")]
    [InlineData("")]
    public async Task Invalid_file_is_an_error_and_is_left_untouched(string content)
    {
        await File.WriteAllTextAsync(SettingsPath, content, TestContext.Current.CancellationToken);

        var (settings, created, error) = await SettingsFile.LoadOrCreateAsync(SettingsPath);

        Assert.Null(settings);
        Assert.False(created);
        Assert.NotEqual(Error.None, error);
        Assert.Contains(SettingsPath, error.Message);
        Assert.Equal(content, await File.ReadAllTextAsync(SettingsPath, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Unwritable_location_is_an_error_not_a_crash()
    {
        var blocker = Path.Combine(_dir, "a-file");
        await File.WriteAllTextAsync(blocker, "not a folder", TestContext.Current.CancellationToken);
        var path = Path.Combine(blocker, "settings.json");

        var (settings, created, error) = await SettingsFile.LoadOrCreateAsync(path);

        Assert.Null(settings);
        Assert.False(created);
        Assert.NotEqual(Error.None, error);
    }

    [Fact]
    public async Task Save_overwrites_and_leaves_no_temp_file()
    {
        await SettingsFile.LoadOrCreateAsync(SettingsPath);

        await SettingsFile.SaveAsync(new HarnessSettings { UserSettings = new UserSettings(), AppState = new AppState { ActiveModel = "changed" } }, SettingsPath);

        var (settings, _, _) = await SettingsFile.LoadOrCreateAsync(SettingsPath);
        Assert.Equal("changed", settings?.AppState.ActiveModel);
        Assert.False(File.Exists(SettingsPath + ".tmp"));
    }

    [Theory]
    [InlineData(null, null, "think: default")]
    [InlineData(false, null, "think: off")]
    [InlineData(false, "high", "think: off")]
    [InlineData(true, null, "think: on")]
    [InlineData(true, "low", "think: low")]
    [InlineData(null, "xhigh", "think: xhigh")]
    public void Model_thinking_label_names_what_the_harness_sends(bool? enabled, string? level, string label)
    {
        Assert.Equal(label, ModelThinking.Label(enabled is null && level is null ? null : new ModelThinking { Enabled = enabled, Level = level }));
    }

    [Fact]
    public void Model_thinking_label_for_an_empty_entry_is_default()
    {
        Assert.Equal("think: default", ModelThinking.Label(new ModelThinking()));
    }

    [Fact]
    public async Task Model_thinking_survives_save_and_load()
    {
        var settings = new HarnessSettings();
        settings.AppState.ModelThinking["qwen"] = new ModelThinking { Enabled = false, Level = "low" };
        settings.AppState.ModelThinking["lfm"] = new ModelThinking { Level = "xhigh" };

        await SettingsFile.SaveAsync(settings, SettingsPath);
        var (loaded, _, error) = await SettingsFile.LoadOrCreateAsync(SettingsPath);

        Assert.Equal(Error.None, error);
        Assert.Contains("\"model_thinking\"", await File.ReadAllTextAsync(SettingsPath, TestContext.Current.CancellationToken));
        Assert.Equal(new ModelThinking { Enabled = false, Level = "low" }, loaded!.AppState.ModelThinking["qwen"]);
        Assert.Equal(new ModelThinking { Level = "xhigh" }, loaded.AppState.ModelThinking["lfm"]);
    }

    [Fact]
    public async Task Missing_folder_is_created_with_the_default_file()
    {
        var path = Path.Combine(_dir, ".solv", "settings.json");

        var (settings, created, error) = await SettingsFile.LoadOrCreateAsync(path);

        Assert.Equal(Error.None, error);
        Assert.True(created);
        Assert.NotNull(settings);
        Assert.True(File.Exists(path));
    }

    [Fact]
    public void Default_path_is_in_the_solv_folder_of_the_app_folder()
    {
        Assert.Equal(Path.Combine(AppFolder.Current, ".solv", "settings.json"), SettingsFile.DefaultPath);
    }
}
