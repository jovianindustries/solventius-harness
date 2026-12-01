using System.Text.Json;

using SolventiusHarness.Core;
using SolventiusHarness.Tools;
using SolventiusHarness.UI;

namespace SolventiusHarness.Tests;

public class ReportFindingsTests : IDisposable
{
    private readonly TestWorkspace _ws = new();
    private readonly FakeUi _ui = new();

    public void Dispose()
    {
        _ws.Dispose();
    }

    private Task<string> Report(string json, IUserInterface? ui = null)
    {
        var context = new ToolContext(new HarnessSettings(), _ws.Session, new HttpClient(), ui ?? _ui);
        var args = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json)!;
        return new ReportFindings().RunTool(args, context, TestContext.Current.CancellationToken);
    }

    private const string Two = """
        {"title":"Review of the diff","findings":[
          {"file":"Core/A.cs","line":12,"summary":"Null check is inverted.","failure_scenario":"name is null","severity":"important"},
          {"file":"Tools/B.cs","summary":"Lock is never released.","severity":"pre_existing"}]}
        """;

    [Fact]
    public async Task Findings_are_shown_as_one_table_in_the_given_order()
    {
        await Report(Two);

        var table = Assert.IsType<ReportTable>(Assert.Single(Assert.Single(_ui.Reports).Blocks));
        Assert.Equal("Review of the diff", table.Title);
        Assert.Equal(["#", "Location", "Severity", "Finding", "Fails when"], table.Headers);
        Assert.Equal(["1", "Core/A.cs:12", "important", "Null check is inverted.", "name is null"], table.Rows[0]);
        Assert.Equal(["2", "Tools/B.cs", "pre_existing", "Lock is never released.", ""], table.Rows[1]);
    }

    [Fact]
    public async Task The_result_keeps_the_findings_as_text_for_the_model()
    {
        string result = await Report(Two);

        Assert.StartsWith("ok: shown to the user as a table (2 finding(s)); do not repeat them as text", result);
        Assert.Contains("1. Core/A.cs:12 [important] Null check is inverted. Fails when: name is null", result);
        Assert.Contains("2. Tools/B.cs [pre_existing] Lock is never released.", result);
    }

    [Fact]
    public async Task Without_severities_the_severity_column_is_left_out()
    {
        await Report("""{"findings":[{"file":"a.cs","line":3,"summary":"Off by one."}]}""");

        var table = Assert.IsType<ReportTable>(Assert.Single(Assert.Single(_ui.Reports).Blocks));
        Assert.Equal("Findings", table.Title);
        Assert.Equal(["#", "Location", "Finding", "Fails when"], table.Headers);
    }

    [Fact]
    public async Task An_empty_list_reports_no_findings()
    {
        string result = await Report("""{"title":"Review","findings":[]}""");

        Assert.Equal("ok: shown to the user: no findings", result);
        var note = Assert.IsType<ReportNote>(Assert.Single(Assert.Single(_ui.Reports).Blocks));
        Assert.Equal("Review: no findings", note.Text);
    }

    [Theory]
    [InlineData("""{"findings":[{"summary":"no file"}]}""")]
    [InlineData("""{"findings":[{"file":"a.cs"}]}""")]
    [InlineData("""{"findings":[{"file":"a.cs","summary":"x","line":"12"}]}""")]
    [InlineData("""{"findings":[{"file":"a.cs","summary":"x","severity":"critical"}]}""")]
    [InlineData("""{"findings":["a.cs: bug"]}""")]
    public async Task A_bad_finding_is_an_error_and_shows_nothing(string json)
    {
        string result = await Report(json);

        Assert.StartsWith("error: finding 1 needs file and summary", result);
        Assert.Empty(_ui.Reports);
    }

    [Fact]
    public async Task Missing_or_wrong_findings_argument_is_an_error()
    {
        Assert.Equal("error: findings is required", await Report("{}"));
        Assert.Equal("error: findings must be an array", await Report("""{"findings":"none"}"""));
    }

    [Fact]
    public async Task More_than_50_findings_are_refused()
    {
        string many = string.Join(",", Enumerable.Range(1, 51).Select(i => $$"""{"file":"a.cs","line":{{i}},"summary":"x"}"""));

        Assert.Equal("error: at most 50 findings; keep the most severe", await Report($$"""{"findings":[{{many}}]}"""));
    }

    [Fact]
    public async Task Without_a_ui_the_result_still_carries_the_findings()
    {
        var context = new ToolContext(new HarnessSettings(), _ws.Session, new HttpClient(), null);
        var args = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(Two)!;

        string result = await new ReportFindings().RunTool(args, context, TestContext.Current.CancellationToken);

        Assert.Contains("1. Core/A.cs:12 [important]", result);
    }
}
