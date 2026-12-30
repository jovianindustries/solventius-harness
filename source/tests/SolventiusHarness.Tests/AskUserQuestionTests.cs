using System.Text.Json;

using SolventiusHarness.Core;
using SolventiusHarness.Tools;

namespace SolventiusHarness.Tests;

public class AskUserQuestionTests : IDisposable
{
    private readonly TestWorkspace _ws = new();
    private readonly FakeUi _ui = new();

    public void Dispose()
    {
        _ws.Dispose();
    }

    private Task<string> Ask(string? answer, string json)
    {
        _ui.AskAnswer = answer;
        var context = new ToolContext(new HarnessSettings(), _ws.Session, new HttpClient(), _ui);
        var args = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json)!;
        return new AskUserQuestion().RunTool(args, context, TestContext.Current.CancellationToken);
    }

    private const string Two = """{"question":"Where?","options":[{"label":"Core","description":"main code"},{"label":"Tools"}]}""";
    private const string Multi = """{"question":"Which?","options":[{"label":"A"},{"label":"B"},{"label":"C"}],"multi_select":true}""";

    [Fact]
    public async Task The_user_sees_the_question_and_numbered_options()
    {
        await Ask("1", Two);

        var shown = Assert.Single(_ui.Asks);
        Assert.StartsWith("Where?\n\n1. Core - main code\n2. Tools\n", shown);
    }

    [Theory]
    [InlineData("1", "ok: user chose \"Core\"")]
    [InlineData(" 2 ", "ok: user chose \"Tools\"")]
    [InlineData("tools", "ok: user chose \"Tools\"")]
    [InlineData("3", "ok: user answered: 3")]
    [InlineData("0", "ok: user answered: 0")]
    [InlineData("1,2", "ok: user answered: 1,2")]
    [InlineData("put it in Web", "ok: user answered: put it in Web")]
    public async Task Single_choice_answers(string answer, string expected)
    {
        Assert.Equal(expected, await Ask(answer, Two));
    }

    [Theory]
    [InlineData("1,3", "ok: user chose \"A\", \"C\"")]
    [InlineData("1 3", "ok: user chose \"A\", \"C\"")]
    [InlineData("2, 2", "ok: user chose \"B\"")]
    [InlineData("b", "ok: user chose \"B\"")]
    [InlineData("1,9", "ok: user answered: 1,9")]
    public async Task Multi_select_answers(string answer, string expected)
    {
        Assert.Equal(expected, await Ask(answer, Multi));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task No_answer_is_cancelled(string? answer)
    {
        Assert.Equal("cancelled: user did not answer", await Ask(answer, Two));
    }

    [Theory]
    [InlineData("""{"question":"Q","options":[]}""")]
    [InlineData("""{"question":"Q","options":[{"label":"A"}]}""")]
    [InlineData("""{"question":"Q","options":[{"label":"A"},{"label":"B"},{"label":"C"},{"label":"D"},{"label":"E"}]}""")]
    public async Task Wrong_option_count_is_an_error_and_asks_nothing(string json)
    {
        Assert.Equal("error: options must have 2 to 4 items", await Ask("1", json));
        Assert.Empty(_ui.Asks);
    }

    [Theory]
    [InlineData("""{"question":"Q","options":[{"label":"A"},{"description":"no label"}]}""")]
    [InlineData("""{"question":"Q","options":[{"label":"A"},{"label":""}]}""")]
    [InlineData("""{"question":"Q","options":[{"label":"A"},5]}""")]
    public async Task Option_without_a_label_is_an_error(string json)
    {
        Assert.Equal("error: each option needs a label", await Ask("1", json));
    }

    [Fact]
    public async Task Plain_strings_are_accepted_as_options()
    {
        Assert.Equal("ok: user chose \"B\"", await Ask("2", """{"question":"Q","options":["A","B"]}"""));
    }

    [Fact]
    public async Task Empty_question_is_an_error()
    {
        Assert.Equal("error: question must not be empty", await Ask("1", """{"question":" ","options":["A","B"]}"""));
    }

    [Fact]
    public async Task Without_a_user_the_model_must_decide()
    {
        var result = await _ws.Run(new AskUserQuestion(), new { question = "Q", options = new[] { "A", "B" } });

        Assert.Equal("error: no user is present; decide yourself and say what you assumed", result);
    }

    [Theory]
    [InlineData("skip")]
    [InlineData(" SKIP ")]
    public async Task Typing_skip_skips_the_question(string answer)
    {
        Assert.Equal("cancelled: user did not answer", await Ask(answer, Two));
    }

    [Fact]
    public async Task Skip_is_a_normal_answer_when_an_option_has_that_name()
    {
        Assert.Equal("ok: user chose \"Skip\"", await Ask("skip", """{"question":"Next?","options":["Skip","Run"]}"""));
    }

    [Fact]
    public async Task Prompt_offers_skip_only_when_no_option_has_that_name()
    {
        await Ask("1", """{"question":"Next?","options":["Stop","Run"]}""");
        Assert.Contains("An empty reply or skip skips the question.", _ui.Asks[^1]);

        await Ask("1", """{"question":"Next?","options":["Skip","Run"]}""");
        Assert.Contains("An empty reply skips the question.", _ui.Asks[^1]);
    }

    [Fact]
    public async Task Control_sequences_in_question_and_options_are_made_visible()
    {
        var result = await Ask("1", """{"question":"Pick \u001b[31mnow","options":[{"label":"Go\u001b[2J","description":"desc\u0007"},{"label":"Stay"}]}""");

        Assert.DoesNotContain('\u001b', _ui.Asks[^1]);
        Assert.DoesNotContain('\u0007', _ui.Asks[^1]);
        Assert.Contains("␛[31mnow", _ui.Asks[^1]);
        Assert.Contains("Go␛[2J - desc␇", _ui.Asks[^1]);
        Assert.StartsWith("ok: user chose", result);
    }
}
