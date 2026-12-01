using System.Net;
using System.Reflection;
using System.Text.Json;

using SolventiusHarness.Core;
using SolventiusHarness.Web;

namespace SolventiusHarness.Tests;

public class WebCommandsTests
{
    private static List<string> AllCommandNames()
    {
        return [.. typeof(Commands).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.IsLiteral && f.FieldType == typeof(string))
            .Select(f => (string)f.GetRawConstantValue()!)];
    }

    [Fact]
    public void Every_command_is_in_the_menu_or_excluded_with_a_reason()
    {
        var inMenu = WebCommands.All.Select(c => c.Command).ToHashSet();

        var missing = AllCommandNames().Where(n => !inMenu.Contains(n) && !WebCommands.Excluded.ContainsKey(n)).ToList();

        Assert.Empty(missing);
    }

    [Fact]
    public void No_command_is_both_in_the_menu_and_excluded()
    {
        Assert.DoesNotContain(WebCommands.All, c => WebCommands.Excluded.ContainsKey(c.Command));
    }

    [Fact]
    public void Menu_commands_and_labels_are_unique()
    {
        Assert.Equal(WebCommands.All.Count, WebCommands.All.Select(c => c.Command).Distinct().Count());
        Assert.Equal(WebCommands.All.Count, WebCommands.All.Select(c => c.Label).Distinct().Count());
    }

    [Fact]
    public void Every_pick_has_values_to_pick_from()
    {
        var specs = new CommandHandler(new HarnessSettings(), new SessionData()).CommandSpecs();

        var empty = WebCommands.All.Where(c => c.Input == WebInput.Pick && c.Choices is null && specs.Single(s => s.Name == c.Command).Values is null).ToList();

        Assert.Empty(empty);
    }

    [Fact]
    public void Text_and_pick_commands_have_a_prompt()
    {
        Assert.DoesNotContain(WebCommands.All, c => c.Input != WebInput.None && string.IsNullOrWhiteSpace(c.Prompt));
    }

    [Fact]
    public void Only_the_side_question_works_while_solv_works()
    {
        Assert.Equal([Commands.Btw], WebCommands.All.Where(c => c.WhileBusy).Select(c => c.Command));
    }

    [Fact]
    public void Json_has_the_commands_their_inputs_and_the_skills()
    {
        var json = JsonDocument.Parse(WebCommands.Json([("review", "Review the \"diff\"")])).RootElement;

        var commands = json.GetProperty("commands").EnumerateArray().ToList();
        Assert.Equal(WebCommands.All.Count, commands.Count);
        var update = commands.Single(c => c.GetProperty("command").GetString() == Commands.Update);
        Assert.Equal("pick", update.GetProperty("input").GetString());
        Assert.Equal(["", "nightly"], update.GetProperty("choices").EnumerateArray().Select(c => c.GetProperty("value").GetString()));
        Assert.False(string.IsNullOrEmpty(update.GetProperty("confirm").GetString()));
        var compact = commands.Single(c => c.GetProperty("command").GetString() == Commands.Compact);
        Assert.Equal("text", compact.GetProperty("input").GetString());
        Assert.True(compact.GetProperty("optional").GetBoolean());
        Assert.True(commands.Single(c => c.GetProperty("command").GetString() == Commands.SetWorkspace).GetProperty("free").GetBoolean());
        var skill = json.GetProperty("skills")[0];
        Assert.Equal("review", skill.GetProperty("name").GetString());
        Assert.Equal("Review the \"diff\"", skill.GetProperty("description").GetString());
    }
}

public class WebChoiceTests
{
    private static readonly IReadOnlyList<(string Label, string Description)> Options = [("Red", "warm"), ("Blue", "")];

    [Fact]
    public async Task A_choice_is_an_event_with_options_and_its_answer_names_the_label()
    {
        var ui = new WebUi();
        var ask = ui.AskChoiceAsync("Which colour?", Options, false, TestContext.Current.CancellationToken);

        var choice = WebEvents.Last(ui, "choice");
        Assert.Equal("Which colour?", choice.GetProperty("question").GetString());
        Assert.False(choice.GetProperty("multi").GetBoolean());
        Assert.Equal("skip", choice.GetProperty("skip").GetString());
        var options = choice.GetProperty("options");
        Assert.Equal("Red", options[0].GetProperty("label").GetString());
        Assert.Equal("warm", options[0].GetProperty("description").GetString());
        Assert.NotNull(ui.IdleSinceUtc);

        ui.PostInput("2");

        Assert.Equal("2", await ask);
        var done = WebEvents.Last(ui, "choice_done");
        Assert.Equal(choice.GetProperty("id").GetInt64(), done.GetProperty("id").GetInt64());
        Assert.Equal("Blue", done.GetProperty("answer").GetString());
        Assert.DoesNotContain("info", WebEvents.Types(ui));
    }

    [Fact]
    public async Task Multi_select_answers_list_every_label()
    {
        var ui = new WebUi();
        var ask = ui.AskChoiceAsync("Which?", Options, true, TestContext.Current.CancellationToken);
        Assert.True(WebEvents.Last(ui, "choice").GetProperty("multi").GetBoolean());

        ui.PostInput("1,2");

        Assert.Equal("1,2", await ask);
        Assert.Equal("Red, Blue", WebEvents.Last(ui, "choice_done").GetProperty("answer").GetString());
    }

    [Fact]
    public async Task A_message_typed_before_the_choice_is_not_its_answer()
    {
        var ui = new WebUi();
        ui.PostInput("queued message");
        var ask = ui.AskChoiceAsync("Which?", Options, false, TestContext.Current.CancellationToken);

        ui.PostInput("1");

        Assert.Equal("1", await ask);
        Assert.Equal(["queued message"], ui.TakeSteering(_ => true));
    }

    [Fact]
    public async Task A_cancelled_choice_is_closed_as_skipped()
    {
        var ui = new WebUi();
        using var stop = new CancellationTokenSource();
        var ask = ui.AskChoiceAsync("Which?", Options, false, stop.Token);

        stop.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ask);
        Assert.Equal("skipped", WebEvents.Last(ui, "choice_done").GetProperty("answer").GetString());
    }

    [Fact]
    public async Task Mirror_without_a_line_editor_asks_the_choice_in_the_browser()
    {
        var terminal = new FakeUi();
        var web = new WebUi();
        var mirror = new MirrorUi(terminal, web, () => null, () => true) { TerminalCanType = () => false };

        var ask = mirror.AskChoiceAsync("Which?", Options, false, TestContext.Current.CancellationToken);
        web.PostInput("1");

        Assert.Equal("1", await ask);
        Assert.Contains("choice", WebEvents.Types(web));
    }
}

public class WebReasoningProgressTests
{
    [Fact]
    public async Task Progress_reaches_live_browsers_but_not_the_backlog()
    {
        var ui = new WebUi();
        var (_, live, subscription) = ui.Subscribe(0);
        using (subscription)
        {
            ui.ShowReasoningProgress("checking\nthe tests");

            var next = await live.ReadAsync(TestContext.Current.CancellationToken);
            var e = JsonDocument.Parse(next.Json).RootElement;
            Assert.Equal("reasoning_progress", e.GetProperty("type").GetString());
            Assert.Equal("checking the tests", e.GetProperty("text").GetString());
        }
        Assert.Empty(WebEvents.All(ui));
    }

    [Fact]
    public void Progress_is_sent_at_most_every_quarter_second_but_an_empty_line_always_goes()
    {
        var ui = new WebUi();
        var (_, live, subscription) = ui.Subscribe(0);
        using (subscription)
        {
            ui.ShowReasoningProgress("one");
            ui.ShowReasoningProgress("two");
            ui.ShowReasoningProgress("");

            var texts = new List<string>();
            while (live.TryRead(out var next))
            {
                texts.Add(JsonDocument.Parse(next.Json).RootElement.GetProperty("text").GetString()!);
            }
            Assert.Equal(["one", ""], texts);
        }
    }

    [Fact]
    public void A_long_line_keeps_its_end()
    {
        var ui = new WebUi();
        var (_, live, subscription) = ui.Subscribe(0);
        using (subscription)
        {
            ui.ShowReasoningProgress(new string('a', 300) + "END");

            Assert.True(live.TryRead(out var next));
            var text = JsonDocument.Parse(next.Json).RootElement.GetProperty("text").GetString()!;
            Assert.Equal(200, text.Length);
            Assert.EndsWith("END", text);
        }
    }
}

public sealed class WebCommandsServerTests : IDisposable
{
    private const string Token = "0123456789abcdef0123456789abcdef";
    private readonly WebServer _server;
    private readonly HttpClient _http = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false }) { Timeout = TimeSpan.FromSeconds(10) };
    private readonly string _root;

    public WebCommandsServerTests()
    {
        _server = new WebServer(new WebUi(), () => new WebState([], null, [], "", null, "1.0"), Token) { CommandsJson = () => WebCommands.Json([("review", "r")]) };
        string? error = "not started";
        for (int attempt = 0; attempt < 10 && error != null; attempt++)
        {
            error = _server.Start("127.0.0.1", WebServerTests.FreePort(), "commands-ws");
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
    public async Task Commands_route_needs_the_token_and_returns_the_catalog()
    {
        using var anonymous = await _http.GetAsync(_root + "api/commands", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);

        using var request = new HttpRequestMessage(HttpMethod.Get, _root + "api/commands");
        request.Headers.Add("Cookie", $"{_server.CookieName}={_server.CookieValue}");
        using var response = await _http.SendAsync(request, TestContext.Current.CancellationToken);
        var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).RootElement;

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(WebCommands.All.Count, json.GetProperty("commands").GetArrayLength());
        Assert.Equal("review", json.GetProperty("skills")[0].GetProperty("name").GetString());
    }
}
