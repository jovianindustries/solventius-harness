using SolventiusHarness.Core;

namespace SolventiusHarness.Tests;

public sealed class ImageAttachmentTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "solv-img-" + Guid.NewGuid().ToString("N"));
    private readonly string _work;
    private readonly string _home;
    private readonly string _outside;

    public ImageAttachmentTests()
    {
        _work = Path.Combine(_root, "work");
        _home = Path.Combine(_root, "home");
        _outside = Path.Combine(_root, "outside");
        Directory.CreateDirectory(_work);
        Directory.CreateDirectory(_home);
        Directory.CreateDirectory(_outside);
    }

    public void Dispose()
    {
        Directory.Delete(_root, true);
    }

    private static byte[] Be32(int value) => [(byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value];

    private static byte[] Le16(int value) => [(byte)value, (byte)(value >> 8)];

    private static byte[] Le24(int value) => [(byte)value, (byte)(value >> 8), (byte)(value >> 16)];

    private static byte[] Png(int width, int height)
    {
        return [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, .. "IHDR"u8.ToArray(), .. Be32(width), .. Be32(height), 8, 6, 0, 0, 0];
    }

    private static byte[] Jpeg(int width, int height)
    {
        return [0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, .. "JFIF\0"u8.ToArray(), 1, 1, 0, 0, 1, 0, 1, 0, 0, 0xFF, 0xC0, 0x00, 0x11, 8, (byte)(height >> 8), (byte)height, (byte)(width >> 8), (byte)width, 3, 1, 0x22, 0, 2, 0x11, 1, 3, 0x11, 1];
    }

    private static byte[] Gif(int width, int height)
    {
        return [.. "GIF89a"u8.ToArray(), .. Le16(width), .. Le16(height), 0, 0, 0];
    }

    private static byte[] WebpExtended(int width, int height)
    {
        return [.. "RIFF"u8.ToArray(), 0x1E, 0, 0, 0, .. "WEBP"u8.ToArray(), .. "VP8X"u8.ToArray(), 10, 0, 0, 0, 0, 0, 0, 0, .. Le24(width - 1), .. Le24(height - 1)];
    }

    private static byte[] WebpLossy(int width, int height)
    {
        return [.. "RIFF"u8.ToArray(), 0x1E, 0, 0, 0, .. "WEBP"u8.ToArray(), .. "VP8 "u8.ToArray(), 10, 0, 0, 0, 0x10, 0x02, 0x00, 0x9D, 0x01, 0x2A, .. Le16(width), .. Le16(height)];
    }

    private static byte[] WebpLossless(int width, int height)
    {
        int bits = (width - 1) | ((height - 1) << 14);
        return [.. "RIFF"u8.ToArray(), 0x1E, 0, 0, 0, .. "WEBP"u8.ToArray(), .. "VP8L"u8.ToArray(), 5, 0, 0, 0, 0x2F, (byte)bits, (byte)(bits >> 8), (byte)(bits >> 16), (byte)(bits >> 24)];
    }

    private string Write(string folder, string name, byte[] bytes)
    {
        var directory = Path.Combine(_root, folder);
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private ImageAttachmentResult Parse(string text) => ImageAttachment.Parse(text, _work, _home);

    [Fact]
    public void An_image_blocked_by_the_ignore_file_is_not_attached()
    {
        Write(_work, "secret.png", Png(10, 10));
        Directory.CreateDirectory(Path.Combine(_work, ".solv"));
        File.WriteAllText(Path.Combine(_work, ".solv", ".ignore"), "secret.png\n");

        var result = Parse("look at secret.png");

        Assert.Empty(result.Images);
        Assert.Contains(result.Errors, e => e.Contains("blocked by .solv/.ignore"));
    }

    [Fact]
    public void Text_without_a_path_gives_no_images_and_no_errors()
    {
        var result = Parse("explain this function and fix the bug");

        Assert.Empty(result.Images);
        Assert.Empty(result.Errors);
    }

    [Fact]
    public void Png_is_read_with_type_name_size_and_dimensions()
    {
        var bytes = Png(640, 480);
        var path = Write("work", "a.png", bytes);

        var image = Assert.Single(Parse($"look at \"{path}\"").Images);

        Assert.Equal("image/png", image.MediaType);
        Assert.Equal("a.png", image.Name);
        Assert.Equal(bytes.Length, image.Bytes);
        Assert.Equal(640, image.Width);
        Assert.Equal(480, image.Height);
        Assert.Equal(Convert.ToBase64String(bytes), image.Base64);
    }

    [Fact]
    public void Jpeg_dimensions_come_from_the_frame_header_after_other_segments()
    {
        var path = Write("work", "a.jpg", Jpeg(1920, 1080));

        var image = Assert.Single(Parse($"\"{path}\"").Images);

        Assert.Equal("image/jpeg", image.MediaType);
        Assert.Equal(1920, image.Width);
        Assert.Equal(1080, image.Height);
    }

    [Fact]
    public void Gif_dimensions_are_read()
    {
        var path = Write("work", "a.gif", Gif(320, 200));

        var image = Assert.Single(Parse($"\"{path}\"").Images);

        Assert.Equal("image/gif", image.MediaType);
        Assert.Equal(320, image.Width);
        Assert.Equal(200, image.Height);
    }

    [Theory]
    [InlineData("extended")]
    [InlineData("lossy")]
    [InlineData("lossless")]
    public void Webp_dimensions_are_read_for_every_variant(string variant)
    {
        var bytes = variant switch
        {
            "extended" => WebpExtended(800, 600),
            "lossy" => WebpLossy(800, 600),
            _ => WebpLossless(800, 600)
        };
        var path = Write("work", "a.webp", bytes);

        var image = Assert.Single(Parse($"\"{path}\"").Images);

        Assert.Equal("image/webp", image.MediaType);
        Assert.Equal(800, image.Width);
        Assert.Equal(600, image.Height);
    }

    [Fact]
    public void Magic_bytes_decide_the_type_not_the_extension()
    {
        var path = Write("work", "really-png.jpg", Png(10, 10));

        var image = Assert.Single(Parse($"\"{path}\"").Images);

        Assert.Equal("image/png", image.MediaType);
    }

    [Fact]
    public void Image_extension_with_other_content_gives_an_error_and_no_image()
    {
        var path = Write("work", "fake.png", "just text"u8.ToArray());

        var result = Parse($"\"{path}\"");

        Assert.Empty(result.Images);
        var error = Assert.Single(result.Errors);
        Assert.Contains("fake.png", error);
    }

    [Fact]
    public void Quoted_path_with_spaces_is_found()
    {
        var path = Write("work/with space", "a.png", Png(1, 1));

        Assert.Single(Parse($"see \"{path}\" please").Images);
    }

    [Fact]
    public void Single_quoted_path_is_found()
    {
        var path = Write("work/with space", "a.png", Png(1, 1));

        Assert.Single(Parse($"see '{path}' please").Images);
    }

    [Fact]
    public void Powershell_drop_form_is_found()
    {
        var path = Write("work/with space", "a.png", Png(1, 1));

        Assert.Single(Parse($"& '{path}'").Images);
    }

    [Fact]
    public void File_uri_is_found()
    {
        var path = Write("work/with space", "a.png", Png(1, 1));

        Assert.Single(Parse($"look {new Uri(path).AbsoluteUri}").Images);
    }

    [Fact]
    public void Backslash_escaped_spaces_are_found_on_unix()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "backslash is the path separator on Windows");
        var path = Write("work/with space", "a.png", Png(1, 1));

        Assert.Single(Parse($"look {path.Replace(" ", "\\ ")}").Images);
    }

    [Fact]
    public void Unquoted_token_that_ends_in_an_image_extension_is_found()
    {
        var path = Write("work", "a.png", Png(1, 1));

        Assert.Single(Parse($"describe {path} in detail").Images);
    }

    [Fact]
    public void Relative_path_resolves_against_the_workspace()
    {
        Write("work/shots", "a.png", Png(1, 1));

        var image = Assert.Single(Parse($"look at \"shots{Path.DirectorySeparatorChar}a.png\"").Images);

        Assert.Equal("a.png", image.Name);
    }

    [Fact]
    public void Tilde_path_resolves_against_the_home_folder()
    {
        Write("home/pics", "a.png", Png(1, 1));

        var image = Assert.Single(Parse("look at \"~/pics/a.png\"").Images);

        Assert.Equal("a.png", image.Name);
    }

    [Fact]
    public void Path_outside_the_workspace_is_allowed()
    {
        var path = Write("outside", "a.png", Png(1, 1));

        Assert.Single(Parse($"\"{path}\"").Images);
    }

    [Fact]
    public void Non_image_file_is_ignored_without_an_error()
    {
        var path = Write("work", "notes.txt", "hello"u8.ToArray());

        var result = Parse($"\"{path}\"");

        Assert.Empty(result.Images);
        Assert.Empty(result.Errors);
    }

    [Fact]
    public void Missing_quoted_path_gives_an_error()
    {
        var result = Parse($"\"{Path.Combine(_work, "gone.png")}\"");

        Assert.Empty(result.Images);
        var error = Assert.Single(result.Errors);
        Assert.Contains("gone.png", error);
    }

    [Fact]
    public void Missing_absolute_path_gives_an_error()
    {
        var result = Parse($"look at {Path.Combine(_work, "gone.png")}");

        Assert.Empty(result.Images);
        Assert.Single(result.Errors);
    }

    [Fact]
    public void Missing_plain_word_that_looks_like_a_file_name_is_ignored()
    {
        var result = Parse("the logo.png file was never created");

        Assert.Empty(result.Images);
        Assert.Empty(result.Errors);
    }

    [Fact]
    public void File_over_five_megabytes_gives_an_error_and_no_image()
    {
        var bytes = new byte[5 * 1024 * 1024 + 1];
        Png(100, 100).CopyTo(bytes, 0);
        var path = Write("work", "big.png", bytes);

        var result = Parse($"\"{path}\"");

        Assert.Empty(result.Images);
        var error = Assert.Single(result.Errors);
        Assert.Contains("big.png", error);
    }

    [Fact]
    public void File_of_exactly_five_megabytes_is_accepted()
    {
        var bytes = new byte[5 * 1024 * 1024];
        Png(100, 100).CopyTo(bytes, 0);
        var path = Write("work", "edge.png", bytes);

        Assert.Single(Parse($"\"{path}\"").Images);
    }

    [Fact]
    public void Paths_inside_an_attached_file_block_are_ignored()
    {
        var inside = Write("work", "inside.png", Png(1, 1));
        var typed = Write("work", "typed.png", Png(1, 1));
        var block = UI.LineEditor.FileAttachments.Block("page.html", $"<img src=\"logo.png\">\nsrc = \"{inside}\"\n\"missing.png\"");

        var result = Parse($"\"{typed}\" check this\n\n{block}");

        Assert.Equal("typed.png", Assert.Single(result.Images).Name);
        Assert.Empty(result.Errors);
    }

    [Fact]
    public void A_fence_that_is_not_closed_does_not_hide_the_rest_of_the_message()
    {
        var path = Write("work", "a.png", Png(1, 1));

        Assert.Single(Parse($"```\n\"{path}\"").Images);
    }

    [Theory]
    [InlineData("/tmp/shot.png what is this", true)]
    [InlineData("/tmp/my\\ shot.JPG", true)]
    [InlineData("/tmp/shot.png, and this", true)]
    [InlineData("/model a.png", false)]
    [InlineData("/help", false)]
    [InlineData("/compact keep logo.png", false)]
    public void Only_an_image_path_as_the_first_word_counts(string text, bool expected)
    {
        Assert.Equal(expected, ImageAttachment.StartsWithImagePath(text));
    }

    [Fact]
    public void Unquoted_absolute_path_with_spaces_is_attached()
    {
        var path = Write("my pics/screen shots", "shot 2026 10 12.png", Png(10, 20));

        var result = Parse(path);

        Assert.Equal("shot 2026 10 12.png", Assert.Single(result.Images).Name);
        Assert.Empty(result.Errors);
    }

    [Fact]
    public void Unquoted_path_with_spaces_works_inside_a_sentence()
    {
        var path = Write("my pics", "a shot.png", Png(10, 20));

        var result = Parse($"what is in ({path}), please explain");

        Assert.Equal("a shot.png", Assert.Single(result.Images).Name);
        Assert.Empty(result.Errors);
    }

    [Fact]
    public void Unquoted_home_path_with_spaces_is_attached()
    {
        Write("home/my pics", "a shot.png", Png(10, 20));

        var result = Parse("look at ~/my pics/a shot.png now");

        Assert.Equal("a shot.png", Assert.Single(result.Images).Name);
    }

    [Fact]
    public void Two_unquoted_paths_with_spaces_are_both_attached()
    {
        var first = Write("my pics", "a shot.png", Png(10, 20));
        var second = Write("my pics", "b shot.png", Png(10, 20));

        var result = Parse($"compare {first} and {second}");

        Assert.Equal(["a shot.png", "b shot.png"], result.Images.Select(i => i.Name));
    }

    [Fact]
    public void Unquoted_path_with_spaces_that_does_not_exist_says_to_use_quotes()
    {
        var path = Path.Combine(_outside, "no such folder", "a shot.png");

        var result = Parse($"look at {path}");

        Assert.Empty(result.Images);
        Assert.Contains("in quotes", Assert.Single(result.Errors));
    }

    [Fact]
    public void A_slash_word_before_an_image_name_gives_no_error()
    {
        var result = Parse("use the /model command for the logo.png file");

        Assert.Empty(result.Images);
        Assert.Empty(result.Errors);
    }

    [Fact]
    public void A_real_folder_and_a_plain_image_name_later_do_not_hide_a_quoted_image()
    {
        var quoted = Write("outside", "a b.png", Png(10, 20));

        var result = Parse($"in {_outside} open \"{quoted}\"");

        Assert.Equal("a b.png", Assert.Single(result.Images).Name);
        Assert.Empty(result.Errors);
    }

    [Fact]
    public void A_path_with_spaces_on_the_next_line_is_not_joined_across_lines()
    {
        var path = Write("my pics", "a shot.png", Png(10, 20));
        var folder = Path.GetDirectoryName(path)!;

        var result = Parse($"{folder}\n{Path.GetFileName(path)}");

        Assert.Empty(result.Images);
    }

    [Fact]
    public void Unquoted_path_with_spaces_at_the_start_is_not_a_slash_command()
    {
        var path = Write("my pics", "a shot.png", Png(10, 20));

        Assert.True(ImageAttachment.StartsWithImagePath($"{path} what is this"));
    }

    [Fact]
    public void Same_file_twice_is_attached_once()
    {
        var path = Write("work", "a.png", Png(1, 1));

        Assert.Single(Parse($"\"{path}\" and again \"{path}\"").Images);
    }

    [Fact]
    public void Same_file_by_absolute_and_relative_path_is_attached_once()
    {
        var path = Write("work", "a.png", Png(1, 1));

        Assert.Single(Parse($"\"{path}\" and \"a.png\"").Images);
    }

    [Fact]
    public void More_than_five_images_keeps_the_first_five_and_reports_the_rest()
    {
        var text = string.Join(" ", Enumerable.Range(1, 6).Select(i => $"\"{Write("work", $"{i}.png", Png(i, i))}\""));

        var result = Parse(text);

        Assert.Equal(5, result.Images.Count);
        Assert.Equal(Enumerable.Range(1, 5).Select(i => $"{i}.png"), result.Images.Select(i => i.Name));
        Assert.Single(result.Errors);
    }

    [Fact]
    public void One_bad_file_does_not_stop_the_good_ones()
    {
        var good = Write("work", "good.png", Png(2, 2));
        var bad = Write("work", "bad.png", "text"u8.ToArray());

        var result = Parse($"\"{bad}\" \"{good}\"");

        Assert.Equal("good.png", Assert.Single(result.Images).Name);
        Assert.Single(result.Errors);
    }

    [Fact]
    public void Tool_images_respect_the_history_image_count_cap()
    {
        var ui = new FakeUi();
        var turnImages = new TurnImages(new SessionData(), new AppState(), ui);
        var history = new List<Message>();
        var incoming = Enumerable.Range(1, ImageAttachment.MaxHistoryImages + 3)
            .Select(i => new ImagePart { Name = $"{i}.png", MediaType = "image/png", Base64 = "AA==", Width = 10, Height = 10, Bytes = 100 })
            .ToList();

        var fitting = turnImages.FitToolImages(incoming, history);

        Assert.Equal(ImageAttachment.MaxHistoryImages, fitting.Count);
        Assert.Equal(3, ui.Errors.Count);
    }

    [Fact]
    public void Oversized_incoming_image_does_not_prune_older_images()
    {
        var ui = new FakeUi();
        var turnImages = new TurnImages(new SessionData(), new AppState(), ui);
        var existing = new ImagePart { Name = "old.png", MediaType = "image/png", Base64 = "AA==", Width = 10, Height = 10, Bytes = 100 };
        var history = new List<Message> { new() { Role = Role.User, Content = "old", Images = [existing] } };
        var oversized = new ImagePart { Name = "huge.png", MediaType = "image/png", Base64 = "AA==", Width = 10, Height = 10, Bytes = ImageAttachment.MaxTotalBytes + 1 };

        var fitting = turnImages.FitToolImages([oversized], history);

        Assert.Empty(fitting);
        Assert.Single(history[0].Images!);
        Assert.Equal("old.png", history[0].Images![0].Name);
        Assert.Single(ui.Errors);
    }
}
