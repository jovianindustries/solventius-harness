using System.Text.Json;
using System.Text.Json.Nodes;

using SolventiusHarness.Core;
using SolventiusHarness.Tools;

namespace SolventiusHarness.Tests;

public class ToolSearchTests : IDisposable
{
    private readonly TestWorkspace _ws = new();

    public void Dispose()
    {
        _ws.Dispose();
    }

    private sealed class Named(string name, string description) : ITool
    {
        public Risk Risk => Risk.ReadOnly;
        public string Name => name;
        public Tool Definition { get; } = new()
        {
            Type = "function",
            Function = new() { Name = name, Description = description, Parameters = JsonNode.Parse("""{"type":"object","properties":{"x":{"type":"string"}}}""")!.AsObject() }
        };

        public Task<string> RunTool(Dictionary<string, JsonElement> args, ToolContext context, CancellationToken ct)
        {
            return Task.FromResult("ok");
        }
    }

    private Task<string> Search(object args)
    {
        return _ws.Run(new ToolSearch(), args);
    }

    private void Candidates(params ITool[] tools)
    {
        _ws.Session.DeferredTools.Candidates = tools;
    }

    [Fact]
    public async Task Select_loads_the_named_tools_and_returns_names_without_duplicate_schemas()
    {
        Candidates(new Named("unity__paint", "Paint. More."), new Named("unity__move", "Move."));

        var result = await Search(new { query = "select:unity__paint, unity__paint, nope" });

        Assert.StartsWith("ok: loaded 1 tool(s): unity__paint; call them from your next step", result);
        Assert.DoesNotContain("Paint. More.", result);
        Assert.DoesNotContain("\"x\"", result);
        Assert.DoesNotContain("parameters:", result);
        Assert.Contains("not found: nope", result);
        Assert.True(_ws.Session.DeferredTools.IsLoaded("unity__paint"));
        Assert.False(_ws.Session.DeferredTools.IsLoaded("unity__move"));
        Assert.True(_ws.Session.DeferredTools.TakeChanged());
    }

    [Fact]
    public async Task Repeat_select_reports_already_loaded_tools_without_marking_changed()
    {
        Candidates(new Named("unity__paint", "Paint. More."), new Named("unity__move", "Move."));

        await Search(new { query = "select:unity__paint" });
        Assert.True(_ws.Session.DeferredTools.TakeChanged());

        var repeat = await Search(new { query = "select:unity__paint" });

        Assert.Equal("ok: already loaded: unity__paint; call them from your next step", repeat);
        Assert.False(_ws.Session.DeferredTools.TakeChanged());

        var mixed = await Search(new { query = "select:unity__paint, unity__move" });

        Assert.Equal("ok: loaded 1 tool(s): unity__move; already loaded: unity__paint; call them from your next step", mixed);
        Assert.True(_ws.Session.DeferredTools.TakeChanged());
    }

    [Fact]
    public async Task Keywords_rank_name_matches_above_description_matches()
    {
        Candidates(new Named("figma__export", "Exports a frame as an image."), new Named("figma__image_fill", "Fills a shape."), new Named("figma__other", "Nothing here."));

        var result = await Search(new { query = "image", max_results = 2 });

        Assert.True(result.IndexOf("figma__image_fill", StringComparison.Ordinal) < result.IndexOf("figma__export", StringComparison.Ordinal));
        Assert.DoesNotContain("figma__other", result);
    }

    [Fact]
    public async Task Nothing_found_loads_nothing()
    {
        Candidates(new Named("a__b", "B."));

        Assert.StartsWith("no tools match", await Search(new { query = "zebra" }));
        Assert.StartsWith("error: no loadable tool named zebra", await Search(new { query = "select:zebra" }));
        Assert.False(_ws.Session.DeferredTools.TakeChanged());
    }

    [Fact]
    public async Task Without_deferred_tools_it_says_everything_is_available()
    {
        Assert.StartsWith("error: there are no tools to load", await Search(new { query = "x" }));
    }

    [Fact]
    public void Description_lists_each_deferred_tool_with_its_first_sentence()
    {
        var definition = ToolSearch.DefinitionFor([new Named("a__one", "First sentence. Second sentence."), new Named("a__two", "Only.")]);

        Assert.Contains("\n- a__one: First sentence.\n- a__two: Only.", definition.Function!.Description);
    }

    [Fact]
    public void Clear_unloads_and_marks_a_change()
    {
        var state = new DeferredTools();
        state.Load(["a"]);
        state.TakeChanged();

        state.Clear();

        Assert.False(state.IsLoaded("a"));
        Assert.True(state.TakeChanged());
    }
}
