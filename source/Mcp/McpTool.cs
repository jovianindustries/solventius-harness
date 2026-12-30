using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

using SolventiusHarness.Core;
using SolventiusHarness.Tools;

namespace SolventiusHarness.Mcp;

public sealed class McpTool : ITool
{
    public const int MaxNameLength = 64;
    private const int DescribeArgsChars = 800;

    private readonly McpManager _manager;

    public McpTool(McpManager manager, string server, JsonObject definition, bool readOnlySetting)
    {
        _manager = manager;
        Server = server;
        ToolName = JsonRpc.Text(definition["name"]) ?? "";
        Name = SafeName(server, ToolName);
        bool readOnlyHint = JsonRpc.Bool((definition["annotations"] as JsonObject)?["readOnlyHint"]) == true;
        ReadOnlySetting = readOnlySetting;
        Risk = readOnlySetting || readOnlyHint ? Risk.ReadOnly : Risk.Destructive;
        var schema = definition["inputSchema"] is JsonObject input ? (JsonObject)input.DeepClone() : new JsonObject { ["type"] = "object" };
        schema.Remove("$schema");
        if (!schema.ContainsKey("type"))
        {
            schema["type"] = "object";
        }
        string description = JsonRpc.Text(definition["description"])?.Trim() ?? "";
        Definition = new Tool
        {
            Type = "function",
            Function = new FunctionDefinition
            {
                Name = Name,
                Description = $"[MCP server {server}] {(description.Length > 0 ? description : ToolName)}",
                Parameters = schema
            }
        };
        Signature = $"{Name}|{Risk}|{Definition.Function.Description}|{schema.ToJsonString()}";
    }

    public string Server { get; }
    public string ToolName { get; }
    public string Name { get; }
    public bool ReadOnlySetting { get; }
    public Risk Risk { get; }
    public Tool Definition { get; }
    public string Signature { get; }

    public static string SafeName(string server, string tool)
    {
        var name = new StringBuilder();
        foreach (char c in $"{server}__{tool}")
        {
            name.Append(char.IsAsciiLetterOrDigit(c) || c is '_' or '-' ? c : '_');
        }
        return name.Length <= MaxNameLength ? name.ToString() : name.ToString(0, MaxNameLength);
    }

    public string? Describe(Dictionary<string, JsonElement> args, ToolContext context)
    {
        string text = ArgumentsJson(args);
        if (text.Length > DescribeArgsChars)
        {
            text = text[..DescribeArgsChars] + "…";
        }
        return $"MCP tool {ToolName} from the {Server} server (it is not limited to the workspace)\n{text}";
    }

    public Task<string> RunTool(Dictionary<string, JsonElement> args, ToolContext ctx, CancellationToken ct)
    {
        var arguments = JsonNode.Parse(ArgumentsJson(args)) as JsonObject ?? new JsonObject();
        return _manager.CallToolAsync(Server, ToolName, arguments, ctx.ReadFileMaxChars, ct, ctx.ResultImages);
    }

    private static string ArgumentsJson(Dictionary<string, JsonElement> args)
    {
        return JsonSerializer.Serialize(args, Json.Api.DictionaryStringJsonElement);
    }
}

public static class McpResult
{
    public static string Format(JsonObject result, int maxChars, List<ImagePart>? images = null, string source = "tool")
    {
        var parts = new List<string>();
        if (result["content"] is JsonArray content)
        {
            foreach (var part in content.OfType<JsonObject>())
            {
                string? type = JsonRpc.Text(part["type"]);
                parts.Add(type switch
                {
                    "text" => JsonRpc.Text(part["text"]) ?? "",
                    "image" => Image(part, images, source),
                    "audio" => $"[audio omitted: {JsonRpc.Text(part["mimeType"]) ?? "audio"}]",
                    "resource" => JsonRpc.Text((part["resource"] as JsonObject)?["text"]) ?? $"[resource {JsonRpc.Text((part["resource"] as JsonObject)?["uri"]) ?? ""}]",
                    "resource_link" => $"[link: {JsonRpc.Text(part["uri"]) ?? ""}]",
                    _ => $"[{type ?? "unknown"} part omitted]"
                });
            }
        }
        string text = string.Join("\n", parts.Where(p => p.Length > 0));
        if (text.Length == 0 && result["structuredContent"] is JsonNode structured)
        {
            text = structured.ToJsonString();
        }
        if (text.Length > maxChars)
        {
            text = $"{text[..maxChars]}\n[cut: {maxChars} of {text.Length} characters shown]";
        }
        if (JsonRpc.Bool(result["isError"]) == true)
        {
            return text.Length > 0 ? $"error: {text}" : "error: the tool failed without a message";
        }
        return text.Length > 0 ? text : "ok: the tool ran (no output)";
    }

    private static string Image(JsonObject part, List<ImagePart>? images, string source)
    {
        string mime = JsonRpc.Text(part["mimeType"]) ?? "image";
        if (images == null || JsonRpc.Text(part["data"]) is not { Length: > 0 } data)
        {
            return $"[image omitted: {mime}]";
        }
        byte[] bytes;
        try
        {
            bytes = Convert.FromBase64String(data);
        }
        catch (FormatException)
        {
            return $"[image omitted: {mime}, the data is not valid base64]";
        }
        if (bytes.Length > ImageAttachment.MaxBytes)
        {
            return $"[image omitted: {mime}, larger than {ImageAttachment.MaxBytes / (1024 * 1024)} MB]";
        }
        if (images.Count >= ImageAttachment.MaxImages)
        {
            return $"[image omitted: {mime}, more than {ImageAttachment.MaxImages} images in one result]";
        }
        var image = ImageAttachment.FromBytes(bytes, $"{source} image {images.Count + 1}");
        if (image == null)
        {
            return $"[image omitted: {mime}, not a png, jpg, webp or gif]";
        }
        images.Add(image);
        return $"[image {images.Count}: {image.Width}x{image.Height} {image.MediaType}, attached]";
    }
}
