using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

using SolventiusHarness.Backend;
using SolventiusHarness.Core;

namespace SolventiusHarness.Tools;

public partial class GenerateImage : ITool
{
    public const string Off = "off";
    public const string GenerationsPath = "v1/images/generations";
    public const string DefaultSize = "1024x1024";
    public const int MaxImages = 8;
    public const int MinSide = 256;
    public const int MaxSide = 2048;
    public const long MinTimeoutSeconds = 300;
    public const string ImagesFolder = "images";

    public Risk Risk { get; } = Risk.Write;
    public string Name => GenerateImageDefinition.Function!.Name!;
    public Tool Definition => GenerateImageDefinition;

    private static readonly Tool GenerateImageDefinition = new()
    {
        Type = "function",
        Function = new FunctionDefinition
        {
            Name = "generate_image",
            Description = "Generate images from text prompts with the image model, for example placeholder art, sprites, icons, textures or mockups. Short prompts are fine: the server makes them detailed. Each image is saved in .solv/images and shown to the user. Set path only when the user or the project instructions name a folder or file for the image; never pick a path yourself. Put all images of one request in one call: each call can unload the chat model when both share a GPU.",
            Parameters = JsonNode
        .Parse(
            """
                    {
                    "type": "object",
                    "properties": {
                        "images": {
                            "type": "array",
                            "description": "One item per image, at most 8",
                            "items": {
                                "type": "object",
                                "properties": {
                                    "prompt": {"type": "string", "description": "What the image shows"},
                                    "path":   {"type": "string", "description": "Optional. A .png path relative to the workspace root for a copy. Only when the user or the project instructions name it"}
                                },
                                "required": ["prompt"]
                            }
                        },
                        "size": {"type": "string", "description": "WIDTHxHEIGHT, default 1024x1024. Each side a multiple of 16, from 256 to 2048"}
                        },
                    "required": ["images"]
                    }
                    """
        )!
        .AsObject(),
        },
    };

    public static bool IsAvailable(HarnessSettings settings, ModelCatalog? catalog)
    {
        string setting = settings.UserSettings.ImageModel.Trim();
        if (setting.Equals(Off, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        return setting.Length > 0 || catalog?.ImageModels.Count > 0;
    }

    public static (CatalogModel? Model, string? Error) FindModel(HarnessSettings settings, ModelCatalog? catalog)
    {
        string setting = settings.UserSettings.ImageModel.Trim();
        if (setting.Equals(Off, StringComparison.OrdinalIgnoreCase))
        {
            return (null, "error: image generation is off (image_model in settings.json). Tell the user.");
        }
        if (catalog is null)
        {
            return (null, "error: image generation is not available here.");
        }
        if (setting.Length == 0)
        {
            return catalog.ImageModels.Count > 0
                ? (catalog.ImageModels[0], null)
                : (null, "error: no image model was found on the servers in settings.json. Tell the user to set image_model.");
        }
        var model = catalog.ImageModels.Find(m => m.Id == setting) ?? catalog.Find(setting);
        if (model is null)
        {
            string found = catalog.ImageModels.Count > 0 ? $" Image models found: {string.Join(", ", catalog.ImageModels.Select(m => m.Id))}." : "";
            return (null, $"error: the image model '{setting}' (image_model in settings.json) was not found.{found} Tell the user.");
        }
        if (model.Backend is null)
        {
            return (null, $"error: the image model '{setting}' has no server in backends. Tell the user.");
        }
        return (model, null);
    }

    public static (int Width, int Height)? ParseSize(string size)
    {
        var match = SizePattern().Match(size.Trim());
        if (!match.Success)
        {
            return null;
        }
        int width = int.Parse(match.Groups[1].Value);
        int height = int.Parse(match.Groups[2].Value);
        bool valid(int side) => side is >= MinSide and <= MaxSide && side % 16 == 0;
        return valid(width) && valid(height) ? (width, height) : null;
    }

    public async Task<string> RunTool(Dictionary<string, JsonElement> args, ToolContext context, CancellationToken ct)
    {
        var (items, size, error) = ReadArgs(args);
        if (error != null)
        {
            return error;
        }
        if (context.SessionData.WorkspaceRoot is not { } root)
        {
            return "error: no workspace is open";
        }

        var copies = new List<string?>();
        foreach (var item in items)
        {
            if (item.Path is null)
            {
                copies.Add(null);
                continue;
            }
            if (!item.Path.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
            {
                return $"error: path {item.Path} must end with .png (the image model makes PNG files)";
            }
            if (context.ResolveInWorkspace(item.Path) is not { } full)
            {
                return context.RefusalError;
            }
            if (context.RefuseGitWrite(full) is { } gitError)
            {
                return gitError;
            }
            if (Directory.Exists(full))
            {
                return $"error: {item.Path} is a folder; give a file name ending with .png";
            }
            copies.Add(full);
        }

        var (model, modelError) = FindModel(context.Settings, context.Catalog);
        if (model?.Backend is not { } backend)
        {
            return modelError ?? "error: no image model";
        }

        using var client = ModelCatalog.CreateClient(backend.HttpClient.BaseAddress!, Math.Max(context.Settings.UserSettings.RequestTimeout, MinTimeoutSeconds));
        client.DefaultRequestHeaders.Authorization = backend.HttpClient.DefaultRequestHeaders.Authorization;

        var lines = new List<string>();
        int saved = 0;
        for (int i = 0; i < items.Count; i++)
        {
            var (bytes, requestError) = await RequestAsync(client, model.Id, items[i].Prompt, size, ct);
            if (bytes is null)
            {
                lines.Add($"- image {i + 1}: {requestError}");
                continue;
            }
            if (SaveInImages(root, context.SessionData.ConfigFolder, bytes) is not { } relPath)
            {
                lines.Add($"- image {i + 1}: error: could not write to {context.SessionData.ConfigFolder}/{ImagesFolder}");
                continue;
            }
            saved++;
            string line = $"- {relPath}";
            if (copies[i] is { } copy)
            {
                line += await WriteCopyAsync(copy, items[i].Path!, bytes, context, ct);
            }
            lines.Add(line);
            context.Ui?.ShowImage(relPath, Path.GetFullPath(Path.Combine(root, relPath)));
        }

        string head = saved > 0 ? $"ok: {saved} of {items.Count} images saved with {model.Id} ({size}). The user sees them." : $"error: no image was made with {model.Id}";
        return head + "\n" + string.Join("\n", lines);
    }

    public string? Describe(Dictionary<string, JsonElement> args, ToolContext context)
    {
        var (items, size, error) = ReadArgs(args);
        if (error != null)
        {
            return null;
        }
        string model = FindModel(context.Settings, context.Catalog).Model?.Id ?? "the image model";
        var text = new StringBuilder($"generate {items.Count} image{(items.Count == 1 ? "" : "s")} with {model} ({size})");
        foreach (var item in items)
        {
            string prompt = item.Prompt.ReplaceLineEndings(" ");
            text.Append($"\n  {(prompt.Length > 80 ? prompt[..77] + "..." : prompt)}");
            if (item.Path is null)
            {
                text.Append($" -> {context.SessionData.ConfigFolder}/{ImagesFolder} only");
                continue;
            }
            bool exists = context.ResolveInWorkspace(item.Path) is { } full && File.Exists(full);
            text.Append($" -> {item.Path}{(exists ? " (overwrites)" : "")}");
        }
        return text.ToString();
    }

    private static (List<(string Prompt, string? Path)> Items, string Size, string? Error) ReadArgs(Dictionary<string, JsonElement> args)
    {
        var toolArgs = new ToolArgs(args);
        string size = toolArgs.OptionalString("size", DefaultSize).Trim();
        bool singlePrompt = !toolArgs.Has("images") && toolArgs.Has("prompt");
        List<JsonElement> elements = singlePrompt ? [] : toolArgs.Array("images");
        string single = singlePrompt ? toolArgs.String("prompt") : "";
        string? singlePath = singlePrompt ? toolArgs.OptionalString("path", "").Trim() : "";
        if (toolArgs.Error is { } error)
        {
            return ([], size, error);
        }
        if (ParseSize(size) is not (int width, int height))
        {
            return ([], size, $"error: size must be WIDTHxHEIGHT, each side a multiple of 16 from {MinSide} to {MaxSide}, for example {DefaultSize}");
        }
        size = $"{width}x{height}";

        var items = new List<(string Prompt, string? Path)>();
        if (!string.IsNullOrWhiteSpace(single))
        {
            items.Add((single, singlePath.Length > 0 ? singlePath : null));
        }
        foreach (var element in elements)
        {
            if (element.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(element.GetString()))
            {
                items.Add((element.GetString()!, null));
                continue;
            }
            if (element.ValueKind != JsonValueKind.Object
                || !element.TryGetProperty("prompt", out var prompt)
                || prompt.ValueKind != JsonValueKind.String
                || string.IsNullOrWhiteSpace(prompt.GetString()))
            {
                return ([], size, "error: each item of images needs a prompt");
            }
            string? path = element.TryGetProperty("path", out var p) && p.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(p.GetString()) ? p.GetString()!.Trim() : null;
            items.Add((prompt.GetString()!, path));
        }
        if (items.Count is 0 or > MaxImages)
        {
            return ([], size, $"error: images must have 1 to {MaxImages} items");
        }
        return (items, size, null);
    }

    private const int MaxResponseBytes = 32 * 1024 * 1024;

    public static async Task<(byte[]? Bytes, string? Error)> RequestAsync(HttpClient client, string model, string prompt, string size, CancellationToken ct)
    {
        var body = new JsonObject
        {
            ["model"] = model,
            ["prompt"] = prompt,
            ["size"] = size,
            ["n"] = 1,
            ["response_format"] = "b64_json"
        };
        string text;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, GenerationsPath)
            {
                Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json")
            };
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            if (await ReadLimitedStringAsync(response, MaxResponseBytes, ct) is not { } read)
            {
                return (null, $"error: the image server response is larger than {MaxResponseBytes / (1024 * 1024)} MB");
            }
            text = read;
            if (!response.IsSuccessStatusCode)
            {
                return (null, $"error: the image server answered {(int)response.StatusCode}: {Short(text)}");
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return (null, "error: the image server did not answer in time. Raise request_timeout in settings.json if it needs longer.");
        }
        catch (Exception e) when (e is HttpRequestException or IOException)
        {
            return (null, $"error: the image request failed: {e.Message}");
        }
        return ParseResponse(text);
    }

    private static async Task<string?> ReadLimitedStringAsync(HttpResponseMessage response, int maxBytes, CancellationToken ct)
    {
        if (response.Content.Headers.ContentLength > maxBytes)
        {
            return null;
        }
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var memory = new MemoryStream();
        var buffer = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(buffer, ct)) > 0)
        {
            if (memory.Length + read > maxBytes)
            {
                return null;
            }
            memory.Write(buffer, 0, read);
        }
        return Encoding.UTF8.GetString(memory.GetBuffer(), 0, (int)memory.Length);
    }

    public static (byte[]? Bytes, string? Error) ParseResponse(string text)
    {
        try
        {
            using var doc = JsonDocument.Parse(text);
            if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array || data.GetArrayLength() == 0)
            {
                return (null, $"error: the image server sent no image: {Short(text)}");
            }
            if (!data[0].TryGetProperty("b64_json", out var b64) || b64.ValueKind != JsonValueKind.String)
            {
                return (null, "error: the image server sent no b64_json image data");
            }
            byte[] bytes = Convert.FromBase64String(b64.GetString()!);
            return IsPng(bytes) ? (bytes, null) : (null, "error: the image server did not send a PNG");
        }
        catch (Exception e) when (e is JsonException or FormatException)
        {
            return (null, $"error: the image server sent a bad answer: {Short(text)}");
        }
    }

    public static bool IsPng(byte[] bytes)
    {
        return bytes.Length > 8 && bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47;
    }

    public static string? SaveInImages(string root, string configFolder, byte[] bytes)
    {
        string config = Path.Combine(root, configFolder);
        string dir = Path.Combine(config, ImagesFolder);
        if (ToolContext.IsLink(config) || ToolContext.IsLink(dir))
        {
            return null;
        }
        try
        {
            Directory.CreateDirectory(dir);
            string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            for (int number = 1; ; number++)
            {
                string name = $"{stamp}-{number}.png";
                string path = Path.Combine(dir, name);
                if (File.Exists(path) || ToolContext.IsLink(path))
                {
                    continue;
                }
                FileStream stream;
                try
                {
                    stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
                }
                catch (IOException) when (File.Exists(path))
                {
                    continue;
                }
                using (stream)
                {
                    stream.Write(bytes);
                }
                return $"{configFolder}/{ImagesFolder}/{name}";
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static async Task<string> WriteCopyAsync(string full, string relPath, byte[] bytes, ToolContext context, CancellationToken ct)
    {
        try
        {
            using var fileLock = await context.SessionData.FileLocks.AcquireAsync(full, ct);
            var dir = Path.GetDirectoryName(full);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }
            await File.WriteAllBytesAsync(full, bytes, ct);
            return $" (copy: {relPath})";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return $" (copy to {relPath} failed: {e.Message})";
        }
    }

    private static string Short(string text)
    {
        string flat = text.ReplaceLineEndings(" ").Trim();
        return flat.Length > 300 ? flat[..300] + "..." : flat;
    }

    [GeneratedRegex(@"^(\d{2,4})\s*[xX]\s*(\d{2,4})$")]
    private static partial Regex SizePattern();
}
