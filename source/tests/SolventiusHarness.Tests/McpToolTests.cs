using System.Text.Json;
using System.Text.Json.Nodes;

using SolventiusHarness.Core;
using SolventiusHarness.Mcp;
using SolventiusHarness.Tools;

namespace SolventiusHarness.Tests;

public class McpToolTests
{
    private static McpTool Tool(JsonObject definition, bool readOnly = false, string server = "unity")
    {
        return new McpTool(new McpManager(new UserSettings()), server, definition, readOnly);
    }

    [Theory]
    [InlineData("unity", "read_scene", "unity__read_scene")]
    [InlineData("my app", "do.thing/now", "my_app__do_thing_now")]
    [InlineData("ünï", "t", "_n___t")]
    public void Names_are_server__tool_with_unsafe_characters_replaced(string server, string tool, string expected)
    {
        Assert.Equal(expected, McpTool.SafeName(server, tool));
    }

    [Fact]
    public void Long_names_are_cut_at_64_characters()
    {
        Assert.Equal(64, McpTool.SafeName("server", new string('x', 100)).Length);
    }

    [Fact]
    public void Risk_is_read_only_from_the_hint_or_the_setting_else_destructive()
    {
        Assert.Equal(Risk.ReadOnly, Tool(FakeMcpServer.Tool("a", readOnly: true)).Risk);
        Assert.Equal(Risk.ReadOnly, Tool(FakeMcpServer.Tool("a"), readOnly: true).Risk);
        Assert.Equal(Risk.Destructive, Tool(FakeMcpServer.Tool("a")).Risk);
    }

    [Fact]
    public void Definition_passes_the_schema_through_without_the_schema_keyword()
    {
        var tool = Tool(FakeMcpServer.Tool("make_cube", description: "Makes a cube"));

        Assert.Equal("unity__make_cube", tool.Definition.Function!.Name);
        Assert.Equal("[MCP server unity] Makes a cube", tool.Definition.Function.Description);
        var schema = tool.Definition.Function.Parameters!;
        Assert.False(schema.ContainsKey("$schema"));
        Assert.Equal("string", JsonRpc.Text(schema["properties"]!["x"]!["type"]));
    }

    private const string Png = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg==";

    [Fact]
    public void Images_are_collected_when_a_list_is_given()
    {
        var images = new List<ImagePart>();
        var result = Result($$"""{"content":[{"type":"image","mimeType":"image/png","data":"{{Png}}"},{"type":"image","mimeType":"image/png","data":"not base64!"},{"type":"image","mimeType":"image/png","data":"QUJD"}]}""");

        var text = McpResult.Format(result, 1000, images, "unity__shot");

        Assert.Equal("[image 1: 1x1 image/png, attached]\n[image omitted: image/png, the data is not valid base64]\n[image omitted: image/png, not a png, jpg, webp or gif]", text);
        var image = Assert.Single(images);
        Assert.Equal("unity__shot image 1", image.Name);
        Assert.Equal(Png, image.Base64);
        Assert.Equal((1, 1), (image.Width, image.Height));
    }

    [Fact]
    public void Without_a_list_images_stay_a_marker()
    {
        var result = Result($$"""{"content":[{"type":"image","mimeType":"image/png","data":"{{Png}}"}]}""");

        Assert.Equal("[image omitted: image/png]", McpResult.Format(result, 1000));
    }

    [Fact]
    public void Odd_annotations_and_resource_parts_do_not_throw()
    {
        var definition = FakeMcpServer.Tool("a");
        definition["annotations"] = "x";

        Assert.Equal(Risk.Destructive, Tool(definition).Risk);
        Assert.Equal("[resource ]", McpResult.Format(Result("""{"content":[{"type":"resource","resource":"oops"}]}"""), 100));
    }

    [Fact]
    public void A_tool_without_schema_gets_an_empty_object_schema()
    {
        var tool = Tool(new JsonObject { ["name"] = "ping" });

        Assert.Equal("""{"type":"object"}""", tool.Definition.Function!.Parameters!.ToJsonString());
        Assert.Equal("[MCP server unity] ping", tool.Definition.Function.Description);
    }

    [Fact]
    public void Describe_names_the_server_says_it_is_not_jailed_and_shows_arguments()
    {
        var tool = Tool(FakeMcpServer.Tool("make_cube"));
        var args = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>("""{"x":"big"}""")!;

        var text = tool.Describe(args, null!)!;

        Assert.Contains("make_cube", text);
        Assert.Contains("unity", text);
        Assert.Contains("not limited to the workspace", text);
        Assert.Contains("\"x\":\"big\"", text);
    }

    [Fact]
    public void Signature_changes_when_the_schema_changes()
    {
        var a = Tool(FakeMcpServer.Tool("t"));
        var changed = FakeMcpServer.Tool("t");
        changed["inputSchema"]!["properties"]!["y"] = new JsonObject { ["type"] = "number" };

        Assert.Equal(a.Signature, Tool(FakeMcpServer.Tool("t")).Signature);
        Assert.NotEqual(a.Signature, Tool(changed).Signature);
    }

    private static JsonObject Result(string json) => (JsonObject)JsonNode.Parse(json)!;

    [Fact]
    public void Text_parts_are_joined_and_other_parts_are_named()
    {
        var result = Result("""{"content":[{"type":"text","text":"one"},{"type":"image","data":"xx","mimeType":"image/png"},{"type":"resource","resource":{"uri":"file:///a","text":"inside"}},{"type":"resource_link","uri":"file:///b"},{"type":"text","text":"two"}]}""");

        Assert.Equal("one\n[image omitted: image/png]\ninside\n[link: file:///b]\ntwo", McpResult.Format(result, 1000));
    }

    [Fact]
    public void IsError_becomes_an_error_result()
    {
        Assert.Equal("error: no such object", McpResult.Format(Result("""{"isError":true,"content":[{"type":"text","text":"no such object"}]}"""), 1000));
        Assert.Equal("error: the tool failed without a message", McpResult.Format(Result("""{"isError":true}"""), 1000));
    }

    [Fact]
    public void Structured_content_is_used_when_there_is_no_text()
    {
        Assert.Equal("""{"count":3}""", McpResult.Format(Result("""{"content":[],"structuredContent":{"count":3}}"""), 1000));
    }

    [Fact]
    public void Empty_results_say_the_tool_ran()
    {
        Assert.StartsWith("ok:", McpResult.Format(Result("{}"), 1000));
    }

    [Fact]
    public void Long_results_are_cut_and_say_so()
    {
        var text = McpResult.Format(Result($$"""{"content":[{"type":"text","text":"{{new string('a', 50)}}"}]}"""), 10);

        Assert.Equal($"{new string('a', 10)}\n[cut: 10 of 50 characters shown]", text);
    }
}
