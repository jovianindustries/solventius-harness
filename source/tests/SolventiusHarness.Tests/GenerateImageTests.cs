using System.Text.Json;

using SolventiusHarness.Backend;
using SolventiusHarness.Core;
using SolventiusHarness.Tools;
using SolventiusHarness.Web;

namespace SolventiusHarness.Tests;

public class GenerateImageTests : IDisposable
{
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3, 4];

    private const string ModelsJson = """
        {"object":"list","data":[
          {"id":"qwen","owned_by":"llama-swap","architecture":{"input_modalities":["text"],"output_modalities":["text"]}},
          {"id":"flux","owned_by":"llama-swap","architecture":{"input_modalities":["text","image"],"output_modalities":["image"]},"capabilities":{"image_generation":true}}
        ]}
        """;

    private readonly TestWorkspace _ws = new();
    private readonly FakeModelServer _server = new() { ModelsJson = ModelsJson };
    private readonly FakeUi _ui = new();

    public void Dispose()
    {
        _server.Dispose();
        _ws.Dispose();
    }

    private static string ImageReply(byte[] bytes)
    {
        return $$"""{"created":1,"data":[{"b64_json":"{{Convert.ToBase64String(bytes)}}"}]}""";
    }

    private async Task<(ToolContext Context, ModelCatalog Catalog)> Connect(string imageModel = "")
    {
        var settings = new HarnessSettings
        {
            UserSettings = new UserSettings
            {
                Backends = [new Backends { Id = "home", Endpoint = _server.Endpoint, Type = "llama-swap" }],
                ImageModel = imageModel
            }
        };
        var catalog = new ModelCatalog(settings);
        await catalog.LoadAsync(TestContext.Current.CancellationToken);
        return (new ToolContext(settings, _ws.Session, new HttpClient(), _ui) { Catalog = catalog }, catalog);
    }

    private static Task<string> Run(ToolContext context, object args)
    {
        return new GenerateImage().RunTool(TestWorkspace.Args(args), context, TestContext.Current.CancellationToken);
    }

    private static HarnessSettings WithImageModel(string value)
    {
        return new HarnessSettings { UserSettings = new UserSettings { ImageModel = value } };
    }

    [Theory]
    [InlineData("1024x1024", 1024, 1024)]
    [InlineData("512X768", 512, 768)]
    [InlineData(" 256 x 2048 ", 256, 2048)]
    public void Valid_sizes_parse(string size, int width, int height)
    {
        Assert.Equal((width, height), GenerateImage.ParseSize(size));
    }

    [Theory]
    [InlineData("")]
    [InlineData("1024")]
    [InlineData("100x100")]
    [InlineData("4096x1024")]
    [InlineData("1000x1000")]
    [InlineData("big")]
    public void Bad_sizes_are_refused(string size)
    {
        Assert.Null(GenerateImage.ParseSize(size));
    }

    [Fact]
    public void A_png_in_b64_json_is_read()
    {
        var (bytes, error) = GenerateImage.ParseResponse(ImageReply(Png));

        Assert.Null(error);
        Assert.Equal(Png, bytes);
    }

    [Theory]
    [InlineData("""{"data":[]}""", "sent no image")]
    [InlineData("""{"data":[{"url":"http://x/a.png"}]}""", "no b64_json")]
    [InlineData("""{"data":[{"b64_json":"/9j/4AAQSkZJRgABAQ=="}]}""", "did not send a PNG")]
    [InlineData("not json", "bad answer")]
    [InlineData("""{"data":[{"b64_json":"%%%"}]}""", "bad answer")]
    public void A_bad_answer_is_an_error(string body, string expected)
    {
        var (bytes, error) = GenerateImage.ParseResponse(body);

        Assert.Null(bytes);
        Assert.StartsWith("error: ", error);
        Assert.Contains(expected, error);
    }

    [Fact]
    public async Task Image_only_models_are_kept_apart_from_chat_models()
    {
        var (_, catalog) = await Connect();

        Assert.Equal(["qwen"], catalog.Models.Select(m => m.Id));
        Assert.Equal(["flux"], catalog.ImageModels.Select(m => m.Id));
        Assert.NotNull(catalog.Resolve("flux").Error);
    }

    [Fact]
    public async Task Empty_setting_uses_the_first_image_model()
    {
        var (context, catalog) = await Connect();

        Assert.Equal("flux", GenerateImage.FindModel(context.Settings, catalog).Model?.Id);
        Assert.True(GenerateImage.IsAvailable(context.Settings, catalog));
    }

    [Fact]
    public async Task A_named_model_is_used_even_when_its_server_lists_no_image_output()
    {
        var (context, catalog) = await Connect("qwen");

        Assert.Equal("qwen", GenerateImage.FindModel(context.Settings, catalog).Model?.Id);
    }

    [Fact]
    public async Task An_unknown_named_model_is_an_error_that_lists_the_image_models()
    {
        var (context, catalog) = await Connect("nope");

        var (model, error) = GenerateImage.FindModel(context.Settings, catalog);

        Assert.Null(model);
        Assert.Contains("'nope'", error);
        Assert.Contains("flux", error);
        Assert.True(GenerateImage.IsAvailable(context.Settings, catalog));
    }

    [Theory]
    [InlineData("off")]
    [InlineData("OFF")]
    public void Off_hides_the_tool(string value)
    {
        var settings = WithImageModel(value);

        Assert.False(GenerateImage.IsAvailable(settings, new ModelCatalog(settings)));
        Assert.Contains("off", GenerateImage.FindModel(settings, new ModelCatalog(settings)).Error);
    }

    [Fact]
    public void No_image_model_and_no_setting_hides_the_tool()
    {
        var settings = WithImageModel("");

        Assert.False(GenerateImage.IsAvailable(settings, new ModelCatalog(settings)));
        Assert.StartsWith("error: no image model", GenerateImage.FindModel(settings, new ModelCatalog(settings)).Error);
    }

    [Fact]
    public async Task Images_are_saved_in_the_images_folder_and_shown()
    {
        var (context, _) = await Connect();
        _server.ReplyRaw(ImageReply(Png)).ReplyRaw(ImageReply(Png));

        string result = await Run(context, new { images = new[] { new { prompt = "a slime" }, new { prompt = "a bat" } }, size = "512x512" });

        Assert.StartsWith("ok: 2 of 2 images saved with flux (512x512)", result);
        var files = Directory.GetFiles(_ws.PathOf(Path.Combine(".solv", "images")), "*.png");
        Assert.Equal(2, files.Length);
        Assert.All(files, f => Assert.Equal(Png, File.ReadAllBytes(f)));
        Assert.Equal(2, _ui.Infos.Count(i => i.StartsWith("Image saved: ", StringComparison.Ordinal)));
        var request = _server.Requests[0];
        Assert.Equal("flux", (string?)request["model"]);
        Assert.Equal("a slime", (string?)request["prompt"]);
        Assert.Equal("512x512", (string?)request["size"]);
        Assert.Equal("b64_json", (string?)request["response_format"]);
        Assert.Equal(1, (int?)request["n"]);
    }

    [Fact]
    public async Task A_path_also_writes_a_copy_and_overwrites()
    {
        var (context, _) = await Connect();
        _ws.Write("Assets/Placeholders/slime.png", "old");
        _server.ReplyRaw(ImageReply(Png));

        string result = await Run(context, new { images = new[] { new { prompt = "a slime", path = "Assets/Placeholders/slime.png" } } });

        Assert.Contains("(copy: Assets/Placeholders/slime.png)", result);
        Assert.Equal(Png, File.ReadAllBytes(_ws.PathOf("Assets/Placeholders/slime.png")));
        Assert.Equal("1024x1024", (string?)_server.Requests[0]["size"]);
    }

    [Fact]
    public async Task A_single_prompt_without_images_works()
    {
        var (context, _) = await Connect();
        _server.ReplyRaw(ImageReply(Png));

        string result = await Run(context, new { prompt = "a slime" });

        Assert.StartsWith("ok: 1 of 1 images", result);
    }

    [Theory]
    [InlineData("Assets/slime.jpg", "must end with .png")]
    [InlineData("../outside.png", "inside the workspace")]
    public async Task A_bad_path_is_refused_before_any_request(string path, string expected)
    {
        var (context, _) = await Connect();

        string result = await Run(context, new { images = new[] { new { prompt = "a slime", path } } });

        Assert.StartsWith("error: ", result);
        Assert.Contains(expected, result);
        Assert.Empty(_server.Requests);
    }

    [Fact]
    public async Task Bad_arguments_are_errors()
    {
        var (context, _) = await Connect();

        Assert.Equal("error: images is required", await Run(context, new { size = "512x512" }));
        Assert.StartsWith("error: size must be", await Run(context, new { images = new[] { new { prompt = "x" } }, size = "huge" }));
        Assert.Equal("error: each item of images needs a prompt", await Run(context, new { images = new[] { new { path = "a.png" } } }));
        Assert.StartsWith("error: images must have 1 to 8", await Run(context, new { images = Enumerable.Range(0, 9).Select(i => new { prompt = $"p{i}" }).ToArray() }));
        Assert.Empty(_server.Requests);
    }

    [Fact]
    public async Task A_server_error_saves_nothing()
    {
        var (context, _) = await Connect();
        _server.Fail(500, "out of memory");

        string result = await Run(context, new { images = new[] { new { prompt = "a slime" } } });

        Assert.StartsWith("error: no image was made with flux", result);
        Assert.Contains("answered 500: out of memory", result);
        Assert.False(Directory.Exists(_ws.PathOf(Path.Combine(".solv", "images"))) && Directory.GetFiles(_ws.PathOf(Path.Combine(".solv", "images"))).Length > 0);
    }

    [Fact]
    public async Task One_failed_image_does_not_stop_the_others()
    {
        var (context, _) = await Connect();
        _server.Fail(500, "boom").ReplyRaw(ImageReply(Png));

        string result = await Run(context, new { images = new[] { new { prompt = "one" }, new { prompt = "two" } } });

        Assert.StartsWith("ok: 1 of 2 images", result);
        Assert.Contains("- image 1: error: the image server answered 500", result);
    }

    [Fact]
    public async Task Off_refuses_at_run_time()
    {
        var (context, _) = await Connect("off");

        Assert.StartsWith("error: image generation is off", await Run(context, new { prompt = "a slime" }));
    }

    [Fact]
    public async Task Describe_lists_targets_and_marks_overwrites()
    {
        var (context, _) = await Connect();
        _ws.Write("a.png", "old");
        var args = TestWorkspace.Args(new { images = new[] { new { prompt = "one", path = "a.png" }, new { prompt = "two", path = "b.png" } } });
        var only = TestWorkspace.Args(new { prompt = "three" });

        string text = new GenerateImage().Describe(args, context)!;

        Assert.StartsWith("generate 2 images with flux (1024x1024)", text);
        Assert.Contains("one -> a.png (overwrites)", text);
        Assert.Contains("two -> b.png", text);
        Assert.DoesNotContain("b.png (overwrites)", text);
        Assert.Contains("three -> .solv/images only", new GenerateImage().Describe(only, context));
        Assert.Null(new GenerateImage().Describe(TestWorkspace.Args(new { size = "x" }), context));
    }

    [Fact]
    public void The_images_folder_is_open_when_the_workspace_is_the_app_folder()
    {
        _ws.Session.AppFolder = _ws.Root;

        Assert.NotNull(_ws.Context.ResolveInWorkspace(".solv/images/a.png"));
        Assert.Null(_ws.Context.ResolveInWorkspace(".solv/settings.json"));
    }

    [Fact]
    public void The_web_ui_serves_workspace_images_only()
    {
        _ws.Write(".solv/images/a.png", "png");
        _ws.Write("notes.txt", "text");

        var (status, type, bytes) = WebFiles.Image(_ws.Context, ".solv/images/a.png");
        Assert.Equal(200, status);
        Assert.Equal("image/png", type);
        Assert.Equal("png"u8.ToArray(), bytes);
        Assert.Equal(400, WebFiles.Image(_ws.Context, "notes.txt").Status);
        Assert.Equal(404, WebFiles.Image(_ws.Context, "missing.png").Status);
        Assert.Equal(404, WebFiles.Image(_ws.Context, "../x.png").Status);
    }

    [Fact]
    public void The_web_ui_refuses_an_image_larger_than_the_cap()
    {
        string path = _ws.Write("big.png", "");
        using (var file = new FileStream(path, FileMode.Open, FileAccess.Write))
        {
            file.SetLength(WebFiles.MaxImageBytes + 1);
        }

        Assert.Equal(413, WebFiles.Image(_ws.Context, "big.png").Status);
    }

    [Fact]
    public void The_tool_definition_is_valid_json_schema_shape()
    {
        var parameters = JsonDocument.Parse(new GenerateImage().Definition.Function!.Parameters!.ToJsonString()).RootElement;

        Assert.Equal("generate_image", new GenerateImage().Name);
        Assert.Equal("array", parameters.GetProperty("properties").GetProperty("images").GetProperty("type").GetString());
    }
}
