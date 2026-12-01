using System.Text.Json;
using System.Text.Json.Nodes;

using SolventiusHarness.Tools;

namespace SolventiusHarness.Tests;

public class ToolArgsTests
{
    private static ToolArgs Parse(string json)
    {
        return new ToolArgs(JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json)!);
    }

    [Fact]
    public void Has_is_true_only_for_present_values_that_are_not_null()
    {
        var args = Parse("""{"a":"x","b":null}""");

        Assert.True(args.Has("a"));
        Assert.False(args.Has("b"));
        Assert.False(args.Has("c"));
        Assert.Null(args.Error);
    }

    [Fact]
    public void Present_values_are_read()
    {
        var args = Parse("""{"s":"text","i":7,"b":true}""");

        Assert.Equal("text", args.String("s"));
        Assert.Equal(7, args.Int("i", 0));
        Assert.True(args.Bool("b", false));
        Assert.Null(args.Error);
    }

    [Fact]
    public void Missing_optional_values_use_the_fallback()
    {
        var args = Parse("{}");

        Assert.Equal(".", args.OptionalString("s", "."));
        Assert.Equal(5, args.Int("i", 5));
        Assert.True(args.Bool("b", true));
        Assert.Null(args.Error);
    }

    [Fact]
    public void Json_null_counts_as_missing()
    {
        var args = Parse("""{"s":null,"i":null,"b":null}""");

        Assert.Equal(".", args.OptionalString("s", "."));
        Assert.Equal(5, args.Int("i", 5));
        Assert.False(args.Bool("b", false));
        Assert.Null(args.Error);
    }

    [Fact]
    public void Missing_required_string_is_an_error()
    {
        var args = Parse("{}");

        args.String("path");

        Assert.Equal("error: path is required", args.Error);
    }

    [Theory]
    [InlineData("\"5\"", 5)]
    [InlineData("\" 12 \"", 12)]
    [InlineData("-3", -3)]
    public void Numbers_given_as_text_are_accepted(string json, int expected)
    {
        Assert.Equal(expected, Parse($$"""{"i":{{json}}}""").Int("i", 0));
    }

    [Theory]
    [InlineData("\"true\"", true)]
    [InlineData("\"False\"", false)]
    [InlineData("\"TRUE\"", true)]
    public void Booleans_given_as_text_are_accepted(string json, bool expected)
    {
        Assert.Equal(expected, Parse($$"""{"b":{{json}}}""").Bool("b", !expected));
    }

    [Theory]
    [InlineData("""{"x":5}""", "error: x must be a string")]
    [InlineData("""{"x":[1]}""", "error: x must be a string")]
    public void Wrong_string_types_are_errors(string json, string expected)
    {
        var args = Parse(json);

        args.String("x");

        Assert.Equal(expected, args.Error);
    }

    [Theory]
    [InlineData("\"abc\"")]
    [InlineData("1.5")]
    [InlineData("true")]
    [InlineData("99999999999")]
    public void Unreadable_numbers_are_errors(string json)
    {
        var args = Parse($$"""{"i":{{json}}}""");

        Assert.Equal(4, args.Int("i", 4));
        Assert.Equal("error: i must be a whole number", args.Error);
    }

    [Theory]
    [InlineData("1")]
    [InlineData("\"yes\"")]
    [InlineData("\"\"")]
    public void Unclear_booleans_are_errors(string json)
    {
        var args = Parse($$"""{"b":{{json}}}""");

        Assert.False(args.Bool("b", false));
        Assert.Equal("error: b must be true or false", args.Error);
    }

    [Fact]
    public void The_first_error_wins()
    {
        var args = Parse("""{"a":1,"b":"x"}""");

        args.String("a");
        args.Int("b", 0);

        Assert.Equal("error: a must be a string", args.Error);
    }
}

public class MalformedToolArgumentsTests : IDisposable
{
    private readonly TestWorkspace _ws = new();

    public void Dispose()
    {
        _ws.Dispose();
    }

    private static readonly ITool[] AllTools = [.. ToolRegistry.All()];

    private static JsonObject Properties(ITool tool)
    {
        return tool.Definition.Function!.Parameters!["properties"]!.AsObject();
    }

    private static List<string> Required(ITool tool)
    {
        return tool.Definition.Function!.Parameters!["required"]!.AsArray().Select(n => (string)n!).ToList();
    }

    private static JsonNode ValidValue(string type)
    {
        return type switch
        {
            "integer" => 1,
            "boolean" => false,
            "array" => new JsonArray("a", "b"),
            _ => "x"
        };
    }

    private static JsonNode WrongValue(string type)
    {
        return type switch
        {
            "integer" => "abc",
            "boolean" => "maybe",
            _ => 5
        };
    }

    private static JsonObject ValidRequired(ITool tool, string? except = null)
    {
        var args = new JsonObject();
        foreach (var name in Required(tool).Where(n => n != except))
        {
            args[name] = ValidValue((string)Properties(tool)[name]!["type"]!);
        }
        return args;
    }

    public static TheoryData<string, string> RequiredArguments()
    {
        var data = new TheoryData<string, string>();
        foreach (var tool in AllTools)
        {
            foreach (var name in Required(tool))
            {
                data.Add(tool.Name, name);
            }
        }
        return data;
    }

    public static TheoryData<string, string> AllArguments()
    {
        var data = new TheoryData<string, string>();
        foreach (var tool in AllTools)
        {
            foreach (var (name, _) in Properties(tool))
            {
                data.Add(tool.Name, name);
            }
        }
        return data;
    }

    private Task<string> Run(string toolName, JsonObject args)
    {
        var tool = AllTools.Single(t => t.Name == toolName);
        var parsed = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(args.ToJsonString())!;
        return tool.RunTool(parsed, _ws.Context, TestContext.Current.CancellationToken);
    }

    [Theory]
    [MemberData(nameof(RequiredArguments))]
    public async Task Missing_required_argument_is_named_in_the_error(string toolName, string name)
    {
        var tool = AllTools.Single(t => t.Name == toolName);

        var result = await Run(toolName, ValidRequired(tool, except: name));

        Assert.Equal($"error: {name} is required", result);
    }

    [Theory]
    [MemberData(nameof(AllArguments))]
    public async Task Wrong_type_is_named_in_the_error(string toolName, string name)
    {
        var tool = AllTools.Single(t => t.Name == toolName);
        var args = ValidRequired(tool);
        args[name] = WrongValue((string)Properties(tool)[name]!["type"]!);

        var result = await Run(toolName, args);

        Assert.StartsWith($"error: {name} must be", result);
    }

    [Theory]
    [MemberData(nameof(AllArguments))]
    public void Describe_never_throws_on_a_wrong_type(string toolName, string name)
    {
        var tool = AllTools.Single(t => t.Name == toolName);
        var args = ValidRequired(tool);
        args[name] = WrongValue((string)Properties(tool)[name]!["type"]!);
        var parsed = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(args.ToJsonString())!;

        Assert.Null(tool.Describe(parsed, _ws.Context));
    }

    [Fact]
    public async Task Read_file_accepts_line_numbers_as_text()
    {
        _ws.Write("a.txt", "one\ntwo\nthree");

        Assert.Equal("two\nthree", await _ws.Run(new ReadFile(), new { path = "a.txt", start_line = "2", end_line = "3" }));
    }

    [Fact]
    public async Task Read_file_end_line_past_the_end_reads_to_the_end()
    {
        _ws.Write("a.txt", "one\ntwo");

        Assert.Equal("two", await _ws.Run(new ReadFile(), new { path = "a.txt", start_line = 2, end_line = 99 }));
    }

    [Fact]
    public async Task List_dir_of_a_missing_folder_is_an_error_not_an_exception()
    {
        Assert.Equal("error: folder is missing at nope", await _ws.Run(new ListDirectory(), new { path = "nope" }));
    }
}
