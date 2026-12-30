using System.Net;
using System.Text;

using SolventiusHarness.Backend;
using SolventiusHarness.Core;

namespace SolventiusHarness.Tests;

public class ModelSettingsCommandTests
{
    private static readonly Func<string, bool> OnServer = id => id is "m" or "other";

    [Fact]
    public void Set_without_an_id_changes_the_current_model()
    {
        var models = new List<ModelConfig>();

        var (changed, message) = ModelSettingsCommand.Set(models, "m", OnServer, "context_size=131072 max_tokens=8192");

        Assert.True(changed);
        var entry = Assert.Single(models);
        Assert.Equal("m", entry.Id);
        Assert.Equal(131072, entry.ContextSize);
        Assert.Equal(8192, entry.MaxTokens);
        Assert.Contains("Saved for m: context_size=131072 max_tokens=8192", message);
    }

    [Fact]
    public void Set_with_an_id_changes_that_model_and_keeps_its_other_values()
    {
        var models = new List<ModelConfig> { new() { Id = "other", MaxTokens = 4096 } };

        var (changed, _) = ModelSettingsCommand.Set(models, "m", OnServer, "other vision=on stream=off compact_at=90000");

        Assert.True(changed);
        var entry = Assert.Single(models);
        Assert.Equal(4096, entry.MaxTokens);
        Assert.True(entry.Vision);
        Assert.False(entry.Stream);
        Assert.Equal(90000, entry.CompactAt);
    }

    [Fact]
    public void Defer_tools_above_0_is_kept_as_a_value_and_unset_removes_it()
    {
        var models = new List<ModelConfig> { new() { Id = "m", MaxTokens = 4096 } };

        var (changed, message) = ModelSettingsCommand.Set(models, "m", OnServer, "defer_tools_above=0");

        Assert.True(changed);
        Assert.Equal(0, models[0].DeferToolsAbove);
        Assert.Contains("defer_tools_above=0", message);

        ModelSettingsCommand.Unset(models, "m", OnServer, "defer_tools_above");

        Assert.Null(Assert.Single(models).DeferToolsAbove);
    }

    [Theory]
    [InlineData("defer_tools_above=-1", "defer_tools_above must be a whole number, 0 or more")]
    [InlineData("defer_tools_above=many", "defer_tools_above must be a whole number, 0 or more")]
    [InlineData("context_size=131072 max_tokens=abc", "max_tokens must be a whole number above 0")]
    [InlineData("context_size=0", "context_size must be a whole number above 0")]
    [InlineData("vision=maybe", "vision must be true or false")]
    [InlineData("endpoint=ftp://x/", "endpoint must be an http:// or https:// address")]
    [InlineData("colour=red", "Unknown field 'colour'")]
    [InlineData("m context_size", "'context_size' is not field=value")]
    public void Bad_input_changes_nothing(string text, string expected)
    {
        var models = new List<ModelConfig>();

        var (changed, message) = ModelSettingsCommand.Set(models, "m", OnServer, text);

        Assert.False(changed);
        Assert.Contains(expected, message);
        Assert.Empty(models);
    }

    [Fact]
    public void A_model_on_no_server_needs_an_endpoint()
    {
        var models = new List<ModelConfig>();

        var (refused, message) = ModelSettingsCommand.Set(models, "m", OnServer, "new-model context_size=8192");
        var (added, _) = ModelSettingsCommand.Set(models, "m", OnServer, "new-model endpoint=http://box:8080/v1 context_size=8192");

        Assert.False(refused);
        Assert.Contains("on no connected server", message);
        Assert.True(added);
        Assert.Equal("http://box:8080/v1", Assert.Single(models).Endpoint);
    }

    [Fact]
    public void No_current_model_and_no_id_asks_for_the_id()
    {
        var (changed, message) = ModelSettingsCommand.Set([], null, OnServer, "context_size=8192");

        Assert.False(changed);
        Assert.Contains("No model selected", message);
    }

    [Fact]
    public void Set_without_fields_shows_the_current_values()
    {
        var models = new List<ModelConfig> { new() { Id = "m", ContextSize = 32768 } };

        var (changed, message) = ModelSettingsCommand.Set(models, "m", OnServer, "");

        Assert.False(changed);
        Assert.StartsWith("m: context_size=32768\n", message);
    }

    [Fact]
    public void Unset_a_field_keeps_the_others()
    {
        var models = new List<ModelConfig> { new() { Id = "m", ContextSize = 32768, MaxTokens = 4096 } };

        var (changed, _) = ModelSettingsCommand.Unset(models, "m", OnServer, "max_tokens");

        Assert.True(changed);
        var entry = Assert.Single(models);
        Assert.Null(entry.MaxTokens);
        Assert.Equal(32768, entry.ContextSize);
    }

    [Theory]
    [InlineData("")]
    [InlineData("m")]
    [InlineData("context_size")]
    public void Unset_of_everything_removes_the_entry(string text)
    {
        var models = new List<ModelConfig> { new() { Id = "m", ContextSize = 32768 } };

        var (changed, message) = ModelSettingsCommand.Unset(models, "m", OnServer, text);

        Assert.True(changed);
        Assert.Empty(models);
        Assert.Contains("Removed the user_models settings of m.", message);
    }

    [Fact]
    public void Unset_of_a_model_on_no_server_says_it_leaves_the_list()
    {
        var models = new List<ModelConfig> { new() { Id = "box", Endpoint = "http://box/" } };

        var (_, message) = ModelSettingsCommand.Unset(models, "m", OnServer, "box");

        Assert.Contains("leaves the model list", message);
    }

    [Fact]
    public void Unset_without_settings_changes_nothing()
    {
        var (changed, message) = ModelSettingsCommand.Unset([], "m", OnServer, "");

        Assert.False(changed);
        Assert.Equal("m has no user_models settings.", message);
    }

    private const string ModelsJson = """{"object":"list","data":[{"id":"m","owned_by":"mistralai"},{"id":"other","owned_by":"mistralai"}]}""";

    private sealed class ModelsHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(ModelsJson, Encoding.UTF8, "application/json") });
        }
    }

    private static async Task<(HarnessSettings Settings, ModelCatalog Catalog, CommandHandler Handler)> Handler()
    {
        var settings = new HarnessSettings
        {
            UserSettings = new UserSettings { Backends = [new Backends { Id = "berget", Endpoint = "https://api.berget.ai/v1", Type = "generic" }] },
            AppState = new AppState { ActiveModel = "m" }
        };
        var catalog = new ModelCatalog(settings, uri => new HttpClient(new ModelsHandler()) { BaseAddress = uri }) { CredentialsPath = Path.Combine(Path.GetTempPath(), "none-" + Guid.NewGuid()) };
        await catalog.LoadAsync(TestContext.Current.CancellationToken);
        return (settings, catalog, new CommandHandler(settings, new SessionData(), catalog));
    }

    [Fact]
    public async Task Model_set_saves_and_the_current_model_uses_the_new_context_size()
    {
        var (settings, catalog, handler) = await Handler();
        int saved = 0, changed = 0;
        handler.SaveSettings = () => saved++;
        handler.ModelSettingsChanged = () => changed++;

        var result = handler.ExecuteCommand("/model set context_size=131072");

        Assert.Contains("Saved for m: context_size=131072", result);
        Assert.Equal(1, saved);
        Assert.Equal(1, changed);
        Assert.Equal(131072, Assert.Single(settings.UserSettings.UserModels).ContextSize);
        var context = await catalog.ResolveContextAsync(catalog.Find("m")!, TestContext.Current.CancellationToken);
        Assert.Equal("131072 (settings)", context.Label);
        Assert.Equal(["m", "other"], catalog.Models.Select(m => m.Id));
    }

    [Fact]
    public async Task Model_set_with_bad_input_does_not_save()
    {
        var (_, _, handler) = await Handler();
        int saved = 0, changed = 0;
        handler.SaveSettings = () => saved++;
        handler.ModelSettingsChanged = () => changed++;

        handler.ExecuteCommand("/model set context_size=lots");

        Assert.Equal(0, saved);
        Assert.Equal(0, changed);
    }

    [Fact]
    public async Task Model_unset_takes_the_value_out_of_the_catalog()
    {
        var (_, catalog, handler) = await Handler();
        handler.ExecuteCommand("/model set other max_tokens=4096");

        handler.ExecuteCommand("/model unset other");

        Assert.Null(catalog.Find("other")!.UserModel);
    }

    private static IReadOnlyList<CompletionItem> Values(CommandHandler handler, string partial)
    {
        return handler.CommandSpecs().Single(s => s.Name == Commands.ModelSelect).Values!(partial);
    }

    [Fact]
    public async Task Model_completion_offers_set_and_unset()
    {
        var (_, _, handler) = await Handler();

        var values = Values(handler, "").Select(v => v.Value).ToList();

        Assert.Contains("set", values);
        Assert.Contains("unset", values);
    }

    [Fact]
    public async Task Set_completion_puts_the_current_model_first_then_its_fields()
    {
        var (settings, _, handler) = await Handler();
        settings.UserSettings.UserModels.Add(new ModelConfig { Id = "m", ContextSize = 32768 });

        var values = Values(handler, "set ");

        Assert.Equal("set m", values[0].Value);
        Assert.True(values[0].Continues);
        Assert.Contains(values, v => v.Value == "set context_size=32768" && v.Hint == "now 32768");
        Assert.Contains(values, v => v.Value == "set max_tokens=" && v.Hint == "not set");
        Assert.Contains(values, v => v.Value == "set other" && v.Continues);
    }

    [Fact]
    public async Task Set_completion_after_the_id_skips_fields_already_typed()
    {
        var (_, _, handler) = await Handler();

        var values = Values(handler, "set other context_size=8192 ").Select(v => v.Value).ToList();

        Assert.DoesNotContain(values, v => v["set other context_size=8192 ".Length..].Contains("context_size"));
        Assert.Contains("set other context_size=8192 max_tokens=", values);
    }

    [Fact]
    public async Task Unset_completion_lists_only_models_and_fields_with_settings()
    {
        var (settings, _, handler) = await Handler();
        settings.UserSettings.UserModels.Add(new ModelConfig { Id = "other", MaxTokens = 4096 });

        var ids = Values(handler, "unset ").Select(v => v.Value).ToList();
        var fields = Values(handler, "unset other ").Select(v => v.Value).ToList();

        Assert.Contains("unset other", ids);
        Assert.DoesNotContain("unset m", ids);
        Assert.Equal(["unset other max_tokens"], fields);
    }

    [Fact]
    public void Unset_endpoint_refused_when_off_server_entry_still_has_other_settings()
    {
        var models = new List<ModelConfig> { new() { Id = "ext", Endpoint = "http://localhost:8080/v1", ContextSize = 8192 } };

        var (changed, message) = ModelSettingsCommand.Unset(models, "ext", _ => false, "ext endpoint");

        Assert.False(changed);
        Assert.Contains("endpoint cannot be unset", message);
        Assert.Equal("http://localhost:8080/v1", models[0].Endpoint);
    }

    [Fact]
    public void Set_compact_at_zero_does_not_leave_an_empty_stub()
    {
        var models = new List<ModelConfig>();

        var (changedNew, _) = ModelSettingsCommand.Set(models, "m", OnServer, "compact_at=0");
        Assert.False(changedNew);
        Assert.Empty(models);

        models.Add(new ModelConfig { Id = "m", CompactAt = 16000 });
        var (changedExisting, message) = ModelSettingsCommand.Set(models, "m", OnServer, "compact_at=0");
        Assert.True(changedExisting);
        Assert.Contains("Removed", message);
        Assert.Empty(models);
    }
}
