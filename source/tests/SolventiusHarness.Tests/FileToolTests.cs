using System.Text;

using SolventiusHarness.Core;
using SolventiusHarness.Tools;

namespace SolventiusHarness.Tests;

public class ReadFileTests : IDisposable
{
    private readonly TestWorkspace _ws = new();

    public void Dispose()
    {
        _ws.Dispose();
    }

    [Fact]
    public async Task Reads_the_whole_file()
    {
        _ws.Write("a.txt", "one\ntwo\nthree");

        Assert.Equal("one\ntwo\nthree", await _ws.Run(new ReadFile(), new { path = "a.txt" }));
    }

    [Fact]
    public async Task Refuses_binary_files()
    {
        File.WriteAllBytes(_ws.PathOf("a.bin"), [0x41, 0x00, 0x42]);

        Assert.Equal("error: a.bin is not a text file", await _ws.Run(new ReadFile(), new { path = "a.bin" }));
    }

    [Fact]
    public async Task Reads_utf16_files_and_keeps_empty_last_lines()
    {
        File.WriteAllBytes(_ws.PathOf("u.txt"), [0xFF, 0xFE, .. Encoding.Unicode.GetBytes("one\r\n\r\n")]);

        Assert.Equal("one\n", await _ws.Run(new ReadFile(), new { path = "u.txt" }));
    }

    [Fact]
    public async Task Reads_the_text_of_a_word_file_by_line_range()
    {
        var path = _ws.PathOf("a.docx");
        using (var zip = System.IO.Compression.ZipFile.Open(path, System.IO.Compression.ZipArchiveMode.Create))
        using (var writer = new StreamWriter(zip.CreateEntry("word/document.xml").Open()))
        {
            writer.Write("""<w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main"><w:body><w:p><w:r><w:t>one</w:t></w:r></w:p><w:p><w:r><w:t>two</w:t></w:r></w:p></w:body></w:document>""");
        }

        Assert.Equal("two", await _ws.Run(new ReadFile(), new { path = "a.docx", start_line = 2 }));
    }

    [Fact]
    public async Task Reads_a_line_range()
    {
        _ws.Write("a.txt", "one\ntwo\nthree\nfour");

        Assert.Equal("two\nthree", await _ws.Run(new ReadFile(), new { path = "a.txt", start_line = 2, end_line = 3 }));
    }

    [Fact]
    public async Task Refuses_paths_outside_the_workspace()
    {
        var outside = _ws.WriteOutside("TOP SECRET");

        var result = await _ws.Run(new ReadFile(), new { path = outside });

        Assert.StartsWith("error:", result);
        Assert.DoesNotContain("TOP SECRET", result);
    }

    [Fact]
    public async Task Missing_file_is_an_error_not_an_exception()
    {
        Assert.StartsWith("error:", await _ws.Run(new ReadFile(), new { path = "missing.txt" }));
    }

    [Fact]
    public async Task A_cancelled_read_stops_with_cancellation()
    {
        _ws.Write("a.txt", "text");
        using var stop = new CancellationTokenSource();
        stop.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new ReadFile().RunTool(TestWorkspace.Args(new { path = "a.txt" }), _ws.Context, stop.Token));
    }
}

public class CreateFileTests : IDisposable
{
    private readonly TestWorkspace _ws = new();

    public void Dispose()
    {
        _ws.Dispose();
    }

    [Fact]
    public async Task Creates_the_file_and_missing_folders()
    {
        var result = await _ws.Run(new CreateFile(), new { path = "src/game/main.js", content = "let a = 1;\nlet b = 2;" });

        Assert.StartsWith("ok:", result);
        Assert.Equal("let a = 1;\nlet b = 2;", _ws.Read("src/game/main.js"));
    }

    [Fact]
    public async Task Writes_utf8_without_bom()
    {
        await _ws.Run(new CreateFile(), new { path = "a.txt", content = "ăîșț" });

        var bytes = File.ReadAllBytes(_ws.PathOf("a.txt"));
        Assert.False(bytes is [0xEF, 0xBB, 0xBF, ..]);
        Assert.Equal("ăîșț", Encoding.UTF8.GetString(bytes));
    }

    [Fact]
    public async Task Writes_lf_line_endings_even_when_given_crlf()
    {
        await _ws.Run(new CreateFile(), new { path = "a.txt", content = "one\r\ntwo\r\n" });

        Assert.Equal("one\ntwo\n", File.ReadAllText(_ws.PathOf("a.txt")));
    }

    [Fact]
    public async Task Empty_content_creates_an_empty_file()
    {
        await _ws.Run(new CreateFile(), new { path = "empty.txt", content = "" });

        Assert.Equal("", _ws.Read("empty.txt"));
    }

    [Fact]
    public async Task Replaces_an_existing_file()
    {
        _ws.Write("a.txt", "one\ntwo\nthree");

        var result = await _ws.Run(new CreateFile(), new { path = "a.txt", content = "new" });

        Assert.Equal("ok: replaced a.txt (3 -> 1 lines)", result);
        Assert.Equal("new", _ws.Read("a.txt"));
    }

    [Fact]
    public async Task Refuses_a_folder()
    {
        Directory.CreateDirectory(_ws.PathOf("dir"));

        var result = await _ws.Run(new CreateFile(), new { path = "dir", content = "x" });

        Assert.Equal("error: dir is a folder", result);
        Assert.True(Directory.Exists(_ws.PathOf("dir")));
    }

    [Fact]
    public async Task Refuses_paths_outside_the_workspace()
    {
        var name = $"escaped-{Guid.NewGuid():N}.txt";

        var result = await _ws.Run(new CreateFile(), new { path = $"../{name}", content = "x" });

        Assert.StartsWith("error:", result);
        Assert.False(File.Exists(Path.Combine(_ws.Root, "..", name)));
    }
}

public class EditFileTests : IDisposable
{
    private readonly TestWorkspace _ws = new();

    public void Dispose()
    {
        _ws.Dispose();
    }

    [Fact]
    public async Task Replaces_a_unique_match()
    {
        _ws.Write("a.cs", "int a = 1;\nint b = 2;\n");

        var result = await _ws.Run(new EditFile(), new { path = "a.cs", old_string = "int b = 2;", new_string = "int b = 3;" });

        Assert.StartsWith("ok:", result);
        Assert.Equal("int a = 1;\nint b = 3;\n", _ws.Read("a.cs"));
    }

    [Fact]
    public async Task Empty_new_string_deletes_the_match()
    {
        _ws.Write("a.cs", "keep\nremove me\nkeep");

        await _ws.Run(new EditFile(), new { path = "a.cs", old_string = "remove me\n", new_string = "" });

        Assert.Equal("keep\nkeep", _ws.Read("a.cs"));
    }

    [Fact]
    public async Task Not_found_leaves_the_file_unchanged()
    {
        _ws.Write("a.cs", "abc");

        var result = await _ws.Run(new EditFile(), new { path = "a.cs", old_string = "xyz", new_string = "q" });

        Assert.StartsWith("error:", result);
        Assert.Equal("abc", _ws.Read("a.cs"));
    }

    [Fact]
    public async Task Missing_file_is_an_error_not_an_exception()
    {
        Assert.StartsWith("error:", await _ws.Run(new EditFile(), new { path = "missing.cs", old_string = "a", new_string = "b" }));
    }

    [Fact]
    public async Task Multiple_matches_are_refused()
    {
        _ws.Write("a.cs", "x = 1;\nx = 1;\n");

        var result = await _ws.Run(new EditFile(), new { path = "a.cs", old_string = "x = 1;", new_string = "x = 2;" });

        Assert.StartsWith("error:", result);
        Assert.Contains("2", result);
        Assert.Equal("x = 1;\nx = 1;\n", _ws.Read("a.cs"));
    }

    [Fact]
    public async Task Overlapping_matches_count_as_multiple()
    {
        _ws.Write("a.txt", "aaa");

        var result = await _ws.Run(new EditFile(), new { path = "a.txt", old_string = "aa", new_string = "b" });

        Assert.StartsWith("error:", result);
    }

    [Fact]
    public async Task Empty_old_string_is_refused()
    {
        _ws.Write("a.cs", "abc");

        Assert.StartsWith("error:", await _ws.Run(new EditFile(), new { path = "a.cs", old_string = "", new_string = "x" }));
    }

    [Fact]
    public async Task Keeps_crlf_line_endings_when_the_model_sends_lf()
    {
        _ws.Write("a.cs", "one\r\ntwo\r\nthree\r\n");

        await _ws.Run(new EditFile(), new { path = "a.cs", old_string = "one\ntwo", new_string = "one\n2\nextra" });

        Assert.Equal("one\r\n2\r\nextra\r\nthree\r\n", _ws.Read("a.cs"));
    }

    [Fact]
    public async Task Refuses_a_file_that_is_not_utf8_and_leaves_it_unchanged()
    {
        byte[] original = [.. Encoding.ASCII.GetBytes("// "), 0xE3, .. Encoding.ASCII.GetBytes("\nint x = 1;\n")];
        File.WriteAllBytes(_ws.PathOf("a.cs"), original);

        var result = await _ws.Run(new EditFile(), new { path = "a.cs", old_string = "x = 1;", new_string = "x = 2;" });

        Assert.StartsWith("error: a.cs is not UTF-8", result);
        Assert.Equal(original, File.ReadAllBytes(_ws.PathOf("a.cs")));
    }

    [Fact]
    public async Task Edits_a_utf16_file_and_keeps_its_encoding()
    {
        File.WriteAllBytes(_ws.PathOf("u.txt"), [0xFF, 0xFE, .. Encoding.Unicode.GetBytes("one ă\r\ntwo\r\n")]);

        var result = await _ws.Run(new EditFile(), new { path = "u.txt", old_string = "two", new_string = "2" });

        Assert.StartsWith("ok:", result);
        Assert.Equal([0xFF, 0xFE, .. Encoding.Unicode.GetBytes("one ă\r\n2\r\n")], File.ReadAllBytes(_ws.PathOf("u.txt")));
    }

    [Fact]
    public async Task Keeps_the_utf8_bom()
    {
        File.WriteAllText(_ws.PathOf("a.cs"), "class A {}", new UTF8Encoding(true));

        await _ws.Run(new EditFile(), new { path = "a.cs", old_string = "A", new_string = "B" });

        var bytes = File.ReadAllBytes(_ws.PathOf("a.cs"));
        Assert.True(bytes is [0xEF, 0xBB, 0xBF, ..]);
        Assert.Equal("class B {}", Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3));
    }

    [Fact]
    public async Task Refuses_paths_outside_the_workspace()
    {
        var outside = _ws.WriteOutside("original");

        var result = await _ws.Run(new EditFile(), new { path = outside, old_string = "original", new_string = "hacked" });

        Assert.StartsWith("error:", result);
        Assert.Equal("original", File.ReadAllText(_ws.PathOf(outside)));
    }

    [Fact]
    public async Task Applies_multiple_non_overlapping_edits_atomically()
    {
        _ws.Write("a.cs", "int a = 1;\nint b = 2;\nint c = 3;\n");

        var result = await _ws.Run(new EditFile(), new
        {
            path = "a.cs",
            edits = new[]
            {
                new { old_string = "int c = 3;", new_string = "int c = 30;" },
                new { old_string = "int a = 1;", new_string = "int a = 10;" }
            }
        });

        Assert.StartsWith("ok: applied 2 edits", result);
        Assert.Equal("int a = 10;\nint b = 2;\nint c = 30;\n", File.ReadAllText(_ws.PathOf("a.cs")));
    }

    [Fact]
    public async Task Multi_edit_leaves_file_unchanged_when_one_edit_is_missing()
    {
        _ws.Write("a.cs", "int a = 1;\nint b = 2;\n");

        var result = await _ws.Run(new EditFile(), new
        {
            path = "a.cs",
            edits = new[]
            {
                new { old_string = "int a = 1;", new_string = "int a = 10;" },
                new { old_string = "missing", new_string = "x" }
            }
        });

        Assert.StartsWith("error: edits[1].old_string not found", result);
        Assert.Equal("int a = 1;\nint b = 2;\n", File.ReadAllText(_ws.PathOf("a.cs")));
    }

    [Fact]
    public async Task Multi_edit_rejects_overlapping_edits()
    {
        _ws.Write("a.cs", "alpha beta gamma\n");

        var result = await _ws.Run(new EditFile(), new
        {
            path = "a.cs",
            edits = new[]
            {
                new { old_string = "alpha beta", new_string = "A" },
                new { old_string = "beta gamma", new_string = "B" }
            }
        });

        Assert.Contains("overlap", result);
        Assert.Equal("alpha beta gamma\n", File.ReadAllText(_ws.PathOf("a.cs")));
    }

    [Fact]
    public async Task Multi_edit_rejects_mixing_edits_and_old_string()
    {
        _ws.Write("a.cs", "hello\n");

        var result = await _ws.Run(new EditFile(), new
        {
            path = "a.cs",
            old_string = "hello",
            new_string = "hi",
            edits = new[] { new { old_string = "hello", new_string = "hi" } }
        });

        Assert.StartsWith("error:", result);
        Assert.Equal("hello\n", File.ReadAllText(_ws.PathOf("a.cs")));
    }

    [Fact]
    public async Task Preserves_mixed_line_endings_without_converting_untouched_lines()
    {
        string initial = "line1\nline2\nline3\r\nline4\n";
        File.WriteAllBytes(_ws.PathOf("mixed.txt"), Encoding.UTF8.GetBytes(initial));

        var result = await _ws.Run(new EditFile(), new { path = "mixed.txt", old_string = "line1\nline2", new_string = "first\nsecond" });

        Assert.StartsWith("ok:", result);
        Assert.Equal("first\nsecond\nline3\r\nline4\n", File.ReadAllText(_ws.PathOf("mixed.txt")));
    }
}

public class DeleteFileOrFolderTests : IDisposable
{
    private readonly TestWorkspace _ws = new();

    public void Dispose()
    {
        _ws.Dispose();
    }

    [Fact]
    public async Task Deletes_a_file()
    {
        _ws.Write("a.txt", "x");

        Assert.StartsWith("ok:", await _ws.Run(new DeleteFileOrFolder(), new { path = "a.txt" }));
        Assert.False(File.Exists(_ws.PathOf("a.txt")));
    }

    [Fact]
    public async Task Deletes_an_empty_folder()
    {
        Directory.CreateDirectory(_ws.PathOf("empty"));

        Assert.StartsWith("ok:", await _ws.Run(new DeleteFileOrFolder(), new { path = "empty" }));
        Assert.False(Directory.Exists(_ws.PathOf("empty")));
    }

    [Fact]
    public async Task Never_deletes_a_folder_with_content()
    {
        _ws.Write("full/keep.txt", "x");

        Assert.StartsWith("error:", await _ws.Run(new DeleteFileOrFolder(), new { path = "full" }));
        Assert.True(File.Exists(_ws.PathOf("full/keep.txt")));
    }

    [Fact]
    public async Task Recursive_deletes_a_folder_with_content()
    {
        _ws.Write("full/sub/keep.txt", "x");

        Assert.StartsWith("ok:", await _ws.Run(new DeleteFileOrFolder(), new { path = "full", recursive = true }));
        Assert.False(Directory.Exists(_ws.PathOf("full")));
    }

    [Fact]
    public async Task Recursive_false_keeps_a_folder_with_content()
    {
        _ws.Write("full/keep.txt", "x");

        Assert.StartsWith("error:", await _ws.Run(new DeleteFileOrFolder(), new { path = "full", recursive = false }));
        Assert.True(File.Exists(_ws.PathOf("full/keep.txt")));
    }

    [Fact]
    public async Task Recursive_as_text_true_is_accepted()
    {
        _ws.Write("full/keep.txt", "x");

        Assert.StartsWith("ok:", await _ws.Run(new DeleteFileOrFolder(), new { path = "full", recursive = "true" }));
        Assert.False(Directory.Exists(_ws.PathOf("full")));
    }

    [Theory]
    [InlineData(1)]
    [InlineData("yes")]
    public async Task Unclear_recursive_is_an_error_and_deletes_nothing(object recursive)
    {
        _ws.Write("full/keep.txt", "x");

        Assert.Equal("error: recursive must be true or false", await _ws.Run(new DeleteFileOrFolder(), new { path = "full", recursive }));
        Assert.True(File.Exists(_ws.PathOf("full/keep.txt")));
    }

    [Fact]
    public async Task Missing_path_is_an_error()
    {
        Assert.StartsWith("error:", await _ws.Run(new DeleteFileOrFolder(), new { path = "nope.txt" }));
    }

    [Fact]
    public async Task Refuses_paths_outside_the_workspace()
    {
        var outside = _ws.WriteOutside("keep me");

        Assert.StartsWith("error:", await _ws.Run(new DeleteFileOrFolder(), new { path = outside }));
        Assert.True(File.Exists(_ws.PathOf(outside)));
    }

    [Theory]
    [InlineData(".")]
    [InlineData("")]
    [InlineData("src/..")]
    public async Task Never_deletes_the_workspace_itself(string path)
    {
        _ws.Write("keep.txt", "x");

        Assert.StartsWith("error:", await _ws.Run(new DeleteFileOrFolder(), new { path, recursive = true }));
        Assert.True(File.Exists(_ws.PathOf("keep.txt")));
    }

    [Fact]
    public async Task Never_deletes_the_workspace_when_root_was_given_with_trailing_slash()
    {
        _ws.Write("keep.txt", "x");
        _ws.Session.WorkspaceRoot = _ws.Root + Path.DirectorySeparatorChar;

        Assert.StartsWith("error:", await _ws.Run(new DeleteFileOrFolder(), new { path = ".", recursive = true }));
        Assert.True(File.Exists(_ws.PathOf("keep.txt")));
    }

    [Fact]
    public async Task Never_deletes_the_workspace_when_named_in_other_case()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows() || OperatingSystem.IsMacOS(), "case-insensitive file systems only");
        _ws.Write("keep.txt", "x");
        var otherCase = "../" + Path.GetFileName(_ws.Root).ToUpperInvariant();

        Assert.StartsWith("error:", await _ws.Run(new DeleteFileOrFolder(), new { path = otherCase, recursive = true }));
        Assert.True(File.Exists(_ws.PathOf("keep.txt")));
    }

    [Fact]
    public async Task Never_deletes_the_workspace_parent()
    {
        Assert.StartsWith("error:", await _ws.Run(new DeleteFileOrFolder(), new { path = ".." }));
        Assert.True(Directory.Exists(_ws.Root));
    }
}

public class ListDirectoryTests : IDisposable
{
    private readonly TestWorkspace _ws = new();

    public void Dispose()
    {
        _ws.Dispose();
    }

    [Fact]
    public async Task Lists_sorted_with_folders_marked()
    {
        _ws.Write("b.txt", "");
        _ws.Write("A.txt", "");
        Directory.CreateDirectory(_ws.PathOf("src"));

        Assert.Equal("A.txt\nb.txt\nsrc/", await _ws.Run(new ListDirectory(), new { path = "." }));
    }

    [Theory]
    [InlineData("bin")]
    [InlineData("Bin")]
    [InlineData("OBJ")]
    [InlineData("node_modules")]
    public async Task Ignored_folders_are_marked_skipped_in_any_case(string folder)
    {
        Directory.CreateDirectory(_ws.PathOf(folder));

        Assert.Equal($"{folder}/ (skipped)", await _ws.Run(new ListDirectory(), new { path = "." }));
    }

    [Fact]
    public async Task Paths_are_relative_to_the_workspace_with_forward_slashes()
    {
        _ws.Write("src/deep/a.cs", "");

        Assert.Equal("src/deep/a.cs", await _ws.Run(new ListDirectory(), new { path = "src/deep" }));
    }

    [Fact]
    public async Task Empty_folder_says_so()
    {
        Assert.Equal("(empty directory)", await _ws.Run(new ListDirectory(), new { path = "." }));
    }

    [Fact]
    public async Task Caps_at_200_entries()
    {
        for (var i = 0; i < 205; i++)
        {
            _ws.Write($"f{i:000}.txt", "");
        }

        var lines = (await _ws.Run(new ListDirectory(), new { path = "." })).Split('\n');

        Assert.Equal(201, lines.Length);
        Assert.Contains("5 more entries", lines[^1]);
    }

    [Fact]
    public async Task Refuses_paths_outside_the_workspace()
    {
        Assert.StartsWith("error:", await _ws.Run(new ListDirectory(), new { path = ".." }));
    }

    private static string NumberedLines(int count)
    {
        return string.Join("\n", Enumerable.Range(1, count).Select(i => $"line {i:D4}")) + "\n";
    }

    [Theory]
    [InlineData(16384, 819)]
    [InlineData(65536, 3276)]
    [InlineData(1000000, 6000)]
    public async Task Long_file_is_cut_with_a_note_scaled_to_the_context(int contextSize, int lastShown)
    {
        _ws.Context.Settings.AppState.ActiveModelConfig = new ModelConfig { ContextSize = contextSize };
        _ws.Write("big.txt", NumberedLines(7000));

        var result = await _ws.Run(new ReadFile(), new { path = "big.txt" });

        Assert.EndsWith($"\n[file has 7000 lines; showing 1-{lastShown}. Read on with start_line={lastShown + 1}]", result);
        Assert.Contains($"line {lastShown:D4}\n[", result);
    }

    [Fact]
    public async Task Reading_on_continues_after_the_note()
    {
        _ws.Context.Settings.AppState.ActiveModelConfig = new ModelConfig { ContextSize = 16384 };
        _ws.Write("big.txt", NumberedLines(2000));

        var result = await _ws.Run(new ReadFile(), new { path = "big.txt", start_line = 820 });

        Assert.StartsWith("line 0820\n", result);
        Assert.EndsWith("showing 820-1638. Read on with start_line=1639]", result);
    }

    [Fact]
    public async Task Single_line_over_the_cap_is_cut_with_a_note()
    {
        _ws.Context.Settings.AppState.ActiveModelConfig = new ModelConfig { ContextSize = 16384 };
        _ws.Write("min.js", new string('x', 50000) + "\nsecond\n");

        var result = await _ws.Run(new ReadFile(), new { path = "min.js" });

        Assert.StartsWith(new string('x', 8192) + "\n[", result);
        Assert.EndsWith("[line 1 has 50000 chars; showing the first 8192. File has 2 lines. Read on with start_line=2]", result);
    }

    [Fact]
    public async Task Last_line_over_the_cap_has_no_read_on_hint()
    {
        _ws.Context.Settings.AppState.ActiveModelConfig = new ModelConfig { ContextSize = 16384 };
        _ws.Write("one.json", new string('y', 50000));

        var result = await _ws.Run(new ReadFile(), new { path = "one.json" });

        Assert.EndsWith("[line 1 has 50000 chars; showing the first 8192. File has 1 lines.]", result);
    }

    [Fact]
    public async Task File_under_the_cap_has_no_note()
    {
        _ws.Write("small.txt", NumberedLines(10));

        var result = await _ws.Run(new ReadFile(), new { path = "small.txt" });

        Assert.DoesNotContain("Read on", result);
        Assert.EndsWith("line 0010", result);
    }
}

public class CredentialsFileToolTests : IDisposable
{
    private readonly TestWorkspace _ws = new();

    public void Dispose()
    {
        _ws.Dispose();
    }

    [Theory]
    [InlineData(SessionMode.Auto)]
    [InlineData(SessionMode.Full)]
    public async Task Credentials_file_cannot_be_read_by_the_file_tools(SessionMode mode)
    {
        _ws.Session.SetSessionMode(mode);
        _ws.Write(".solv/.credentials", "{\"claude\":\"secret-key-123\"}");
        _ws.Context.CredentialsPath = _ws.PathOf(".solv/.credentials");

        var result = await _ws.Run(new ReadFile(), new { path = ".solv/.credentials" });

        Assert.StartsWith("error:", result);
        Assert.DoesNotContain("secret-key-123", result);
    }

    [Fact]
    public async Task Read_past_the_end_says_so_instead_of_returning_nothing()
    {
        _ws.Write("a.txt", "one\ntwo");

        Assert.Equal("ok: a.txt has 2 lines; nothing at start_line 5", await _ws.Run(new ReadFile(), new { path = "a.txt", start_line = 5 }));
    }

    [Fact]
    public async Task Read_file_rejects_end_line_before_start_line()
    {
        _ws.Write("a.txt", "one\ntwo\nthree");

        var result = await _ws.Run(new ReadFile(), new { path = "a.txt", start_line = 3, end_line = 1 });

        Assert.StartsWith("error:", result);
    }

    [Fact]
    public async Task Edit_file_deletion_reports_zero_new_lines()
    {
        _ws.Write("a.txt", "one\ntwo\n");

        var result = await _ws.Run(new EditFile(), new { path = "a.txt", old_string = "one\n", new_string = "" });

        Assert.Equal("ok: replaced 1 lines with 0 lines in a.txt", result);
    }

    [Fact]
    public async Task Create_file_returns_error_when_parent_is_a_file()
    {
        _ws.Write("blocker", "x");

        var result = await _ws.Run(new CreateFile(), new { path = "blocker/child.txt", content = "hi" });

        Assert.StartsWith("error:", result);
    }

    [Fact]
    public async Task Recursive_delete_in_full_mode_refuses_folder_holding_protected_config()
    {
        _ws.Session.SetSessionMode(SessionMode.Full);
        string appDir = Path.Combine(Path.GetDirectoryName(_ws.Root)!, $"app-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.Combine(appDir, ".solv"));
        File.WriteAllText(Path.Combine(appDir, ".solv", "settings.json"), "{}");
        File.WriteAllText(Path.Combine(appDir, ".solv", ".credentials"), "{}");
        _ws.Session.AppFolder = appDir;
        _ws.Context.CredentialsPath = Path.Combine(appDir, ".solv", ".credentials");
        try
        {
            var result = await _ws.Run(new DeleteFileOrFolder(), new { path = appDir, recursive = true });

            Assert.StartsWith("error:", result);
            Assert.True(File.Exists(Path.Combine(appDir, ".solv", "settings.json")));
            Assert.True(File.Exists(Path.Combine(appDir, ".solv", ".credentials")));
        }
        finally
        {
            if (Directory.Exists(appDir))
            {
                Directory.Delete(appDir, true);
            }
        }
    }

    [Fact]
    public void Contains_workspace_root_handles_trailing_separator_and_extended_prefix()
    {
        _ws.Session.WorkspaceRoot = _ws.Root + Path.DirectorySeparatorChar;

        Assert.True(_ws.Context.ContainsWorkspaceRoot(_ws.Root));
        if (OperatingSystem.IsWindows())
        {
            Assert.True(_ws.Context.ContainsWorkspaceRoot(@"\\?\" + _ws.Root));
        }
    }
}
