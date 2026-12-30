using SolventiusHarness.UI.LineEditor;

namespace SolventiusHarness.Tests;

public sealed class FileAttachmentsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "solv-attach-" + Guid.NewGuid().ToString("N"));

    public FileAttachmentsTests()
    {
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        Directory.Delete(_dir, true);
    }

    private string WriteFile(string name, string text)
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllText(path, text);
        return path;
    }

    [Fact]
    public void Read_returns_text_with_unix_line_ends_without_bom_and_last_new_line()
    {
        var path = Path.Combine(_dir, "a.cs");
        File.WriteAllBytes(path, [0xEF, 0xBB, 0xBF, .. "int a;\r\nint b;\r\n"u8.ToArray()]);

        Assert.Equal(("int a;\nint b;", null), FileAttachments.Read(path));
    }

    [Fact]
    public void Read_refuses_binary_too_large_and_missing_files()
    {
        var binary = Path.Combine(_dir, "a.bin");
        File.WriteAllBytes(binary, [0x41, 0x00, 0x42]);
        var large = WriteFile("c.txt", new string('x', FileAttachments.MaxBytes + 1));

        Assert.Equal("a.bin is not a text file", FileAttachments.Read(binary).Error);
        Assert.Equal("c.txt is larger than 256 KB", FileAttachments.Read(large).Error);
        Assert.Equal("d.txt not found", FileAttachments.Read(Path.Combine(_dir, "d.txt")).Error);
    }

    [Fact]
    public void Block_uses_the_extension_and_a_longer_fence_when_the_text_has_one()
    {
        Assert.Equal("a.cs:\n```cs\nint a;\n```", FileAttachments.Block("a.cs", "int a;"));
        Assert.Equal("Dockerfile:\n```text\nFROM x\n```", FileAttachments.Block("Dockerfile", "FROM x"));
        Assert.Equal("r.md:\n````md\n```cs\nx\n```\n````", FileAttachments.Block("r.md", "```cs\nx\n```"));
    }

    [Fact]
    public void Paths_are_found_bare_quoted_and_with_the_powershell_call_operator()
    {
        var a = WriteFile("a.cs", "a");
        var b = WriteFile("b c.md", "b");

        Assert.Equal([a], FileAttachments.PathsIn(a));
        Assert.Equal([a, b], FileAttachments.PathsIn($"{a} \"{b}\""));
        Assert.Equal([b], FileAttachments.PathsIn($"& '{b}'"));
        Assert.Equal([a], FileAttachments.PathsIn(new Uri(a).AbsoluteUri));
    }

    [Theory]
    [InlineData("")]
    [InlineData("hello world")]
    [InlineData("a.cs")]
    public void Plain_text_and_relative_names_are_not_paths(string pasted)
    {
        Assert.Null(FileAttachments.PathsIn(pasted));
    }

    [Fact]
    public void A_paste_with_a_missing_file_or_an_image_is_not_a_drop()
    {
        var a = WriteFile("a.cs", "a");
        var image = WriteFile("p.png", "x");

        Assert.Null(FileAttachments.PathsIn($"{a} {Path.Combine(_dir, "gone.cs")}"));
        Assert.Null(FileAttachments.PathsIn(image));
        Assert.Null(FileAttachments.PathsIn($"see {a}"));
    }

    [Fact]
    public void Expand_replaces_tokens_with_the_name_and_adds_the_blocks_at_the_end()
    {
        var files = new FileAttachments();
        var (token, error) = files.Add(WriteFile("a.cs", "int a;\nint b;"));

        Assert.Null(error);
        Assert.Equal("[a.cs · 2 lines]", token);
        Assert.Equal("explain a.cs\n\na.cs:\n```cs\nint a;\nint b;\n```", files.Expand($"explain {token}"));
        Assert.Equal("a.cs:\n```cs\nint a;\nint b;\n```", files.Expand(token + " "));
        Assert.Equal("no files here", files.Expand("no files here"));
    }

    [Fact]
    public void Two_different_files_with_the_same_name_get_different_tokens()
    {
        var files = new FileAttachments();
        Directory.CreateDirectory(Path.Combine(_dir, "x"));
        var first = files.Add(WriteFile("a.cs", "one")).Token;
        var again = files.Add(Path.Combine(_dir, "a.cs")).Token;
        var other = files.Add(WriteFile(Path.Combine("x", "a.cs"), "two")).Token;

        Assert.Equal("[a.cs · 1 line]", first);
        Assert.Equal(first, again);
        Assert.Equal("[a.cs · 1 line #2]", other);
        Assert.Contains("```cs\ntwo\n```", files.Expand(other!));
    }

    [Fact]
    public void Shorten_keeps_the_first_lines_of_long_blocks()
    {
        var body = string.Join("\n", Enumerable.Range(1, 20).Select(i => $"line{i}"));
        var shown = FileAttachments.Shorten($"look\n\na.cs:\n```cs\n{body}\n```\nend");

        var lines = shown.Split('\n');
        Assert.Equal("```cs", lines[3]);
        Assert.Equal("line12", lines[15]);
        Assert.Equal("… 8 more lines", lines[16]);
        Assert.Equal("```", lines[17]);
        Assert.Equal("end", lines[18]);
    }

    [Fact]
    public void Shorten_leaves_short_blocks_open_fences_and_plain_text_alone()
    {
        var text = "a\n```cs\nint a;\n```\n```\nnot closed";
        Assert.Equal(text, FileAttachments.Shorten(text));
    }

    [Fact]
    public void Shorten_does_not_close_a_long_fence_on_a_shorter_one()
    {
        var inner = string.Join("\n", Enumerable.Range(1, 14).Select(i => $"x{i}"));
        var shown = FileAttachments.Shorten($"````md\n```cs\n{inner}\n```\n````");

        Assert.EndsWith("x11\n… 4 more lines\n````", shown);
    }
}

public sealed class FileDropTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "solv-drop-" + Guid.NewGuid().ToString("N"));
    private readonly LineEditor _editor = new(new FakeTerminal(), new InputHistory(), () => new FooterStatus("green", [("Auto", "green")]));

    public FileDropTests()
    {
        Directory.CreateDirectory(_dir);
        _editor.Start(readKeys: false);
    }

    public void Dispose()
    {
        _editor.Dispose();
        Directory.Delete(_dir, true);
    }

    private void Paste(string text)
    {
        foreach (var c in text)
        {
            _editor.HandleKey(Keys.Char(c), pasting: true);
        }
    }

    private void Type(string text)
    {
        foreach (var c in text)
        {
            _editor.HandleKey(Keys.Char(c));
        }
    }

    [Fact]
    public async Task A_dropped_file_becomes_a_token_and_is_sent_whole()
    {
        var path = Path.Combine(_dir, "notes.md");
        File.WriteAllText(path, "# Title\nbody");
        var read = _editor.ReadAsync(TestContext.Current.CancellationToken);

        Type("summarize ");
        Paste(path);
        Type("please");

        Assert.Equal("summarize [notes.md · 2 lines] please", _editor.Text);
        _editor.HandleKey(Keys.Enter);
        Assert.Equal("summarize notes.md please\n\nnotes.md:\n```md\n# Title\nbody\n```", await read);
    }

    [Fact]
    public async Task Enter_right_after_a_drop_sends_the_file()
    {
        var path = Path.Combine(_dir, "a.cs");
        File.WriteAllText(path, "int a;");
        var read = _editor.ReadAsync(TestContext.Current.CancellationToken);

        Paste($"\"{path}\"");
        _editor.HandleKey(Keys.Enter);

        Assert.Equal("a.cs:\n```cs\nint a;\n```", await read);
    }

    [Fact]
    public void Pasted_text_that_is_not_a_path_stays_as_it_is()
    {
        Paste("hello world");
        Type("!");

        Assert.Equal("hello world!", _editor.Text);
    }

    [Fact]
    public void A_dropped_binary_file_keeps_the_path()
    {
        var path = Path.Combine(_dir, "a.bin");
        File.WriteAllBytes(path, [0x41, 0x00]);

        Paste(path);
        Type("!");

        Assert.Equal(path + "!", _editor.Text);
    }

    [Fact]
    public async Task A_queued_message_with_a_token_is_expanded_when_read()
    {
        var path = Path.Combine(_dir, "a.txt");
        File.WriteAllText(path, "x");

        Paste(path);
        _editor.HandleKey(Keys.Enter);

        Assert.Equal(["[a.txt · 1 line] "], _editor.Queued);
        Assert.Equal("a.txt:\n```txt\nx\n```", await _editor.ReadAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public void PathsIn_handles_doubled_quotes_escaped_spaces_and_rejects_drive_relative()
    {
        var quoteFile = Path.Combine(_dir, "it's.txt");
        var spaceFile = Path.Combine(_dir, "my file.txt");
        File.WriteAllText(quoteFile, "q");
        File.WriteAllText(spaceFile, "s");

        Assert.Equal([quoteFile], FileAttachments.PathsIn($"'{quoteFile.Replace("'", "''")}'"));
        Assert.Equal([spaceFile], FileAttachments.PathsIn(spaceFile.Replace(" ", "\\ ")));
        if (OperatingSystem.IsWindows())
        {
            Assert.Null(FileAttachments.PathsIn("\\Windows\\win.ini"));
        }
    }

    [Fact]
    public async Task Submitted_attachment_is_pruned_and_not_reexpanded_from_history()
    {
        var path = Path.Combine(_dir, "stale.txt");
        File.WriteAllText(path, "old content");
        var first = _editor.ReadAsync(TestContext.Current.CancellationToken);

        Paste(path);
        _editor.HandleKey(Keys.Enter);
        Assert.Contains("old content", await first);

        var second = _editor.ReadAsync(TestContext.Current.CancellationToken);
        _editor.HandleKey(Keys.Up);
        _editor.HandleKey(Keys.Enter);
        var replayed = await second;

        Assert.DoesNotContain("old content", replayed);
        Assert.Contains("[stale.txt · 1 line]", replayed);
    }
}
