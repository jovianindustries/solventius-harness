using System.Text.Json;

using SolventiusHarness.Tools;

namespace SolventiusHarness.Tests;

public class DescribeTests : IDisposable
{
    private readonly TestWorkspace _ws = new();

    public void Dispose()
    {
        _ws.Dispose();
    }

    private string? Describe(ITool tool, object args)
    {
        return tool.Describe(TestWorkspace.Args(args), _ws.Context);
    }

    [Fact]
    public void Create_file_shows_path_and_line_count()
    {
        Assert.Equal("create src/a.cs (3 lines)", Describe(new CreateFile(), new { path = "src/a.cs", content = "one\ntwo\nthree\n" }));
    }

    [Fact]
    public void Create_file_says_replace_for_an_existing_file()
    {
        _ws.Write("a.cs", "old");

        Assert.Equal("replace a.cs (2 lines)", Describe(new CreateFile(), new { path = "a.cs", content = "one\ntwo" }));
    }

    [Fact]
    public void Generate_image_shows_count_size_prompt_and_target()
    {
        _ws.Write("a.png", "old");

        Assert.Equal("generate 1 image with the image model (512x512)\n  a slime -> a.png (overwrites)", Describe(new GenerateImage(), new { prompt = "a slime", path = "a.png", size = "512x512" }));
    }

    [Fact]
    public void Edit_file_shows_old_and_new_line_counts()
    {
        Assert.Equal("edit a.cs (1 -> 2 lines)", Describe(new EditFile(), new { path = "a.cs", old_string = "x", new_string = "y\r\nz" }));
    }

    [Fact]
    public void Edit_file_describes_multi_edits_and_rejects_malformed()
    {
        Assert.Equal("edit a.cs (1 edit, 1 -> 1 lines)", Describe(new EditFile(), new
        {
            path = "a.cs",
            edits = new[] { new { old_string = "a", new_string = "b" } }
        }));
        Assert.Equal("edit a.cs (2 edits, 2 -> 3 lines)", Describe(new EditFile(), new
        {
            path = "a.cs",
            edits = new[]
            {
                new { old_string = "a", new_string = "b\nc" },
                new { old_string = "x", new_string = "y" }
            }
        }));
        Assert.Null(Describe(new EditFile(), new { path = "a.cs", edits = Array.Empty<object>() }));
    }

    [Fact]
    public void Run_shell_shows_command_and_default_timeout()
    {
        Assert.Equal("run: dir (timeout 120 s)", Describe(new RunShell(), new { command = "dir" }));
    }

    [Fact]
    public void Run_shell_shows_the_requested_timeout()
    {
        Assert.Equal("run: dir (timeout 300 s)", Describe(new RunShell(), new { command = "dir", timeout_seconds = 300 }));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public void Run_shell_falls_back_to_default_timeout_when_not_positive(int timeout)
    {
        Assert.Equal("run: dir (timeout 120 s)", Describe(new RunShell(), new { command = "dir", timeout_seconds = timeout }));
    }

    [Fact]
    public void Run_shell_accepts_timeout_as_text()
    {
        Assert.Equal("run: dir (timeout 300 s)", Describe(new RunShell(), new { command = "dir", timeout_seconds = "300" }));
    }

    [Fact]
    public void Run_shell_with_unreadable_timeout_has_no_description()
    {
        Assert.Null(Describe(new RunShell(), new { command = "dir", timeout_seconds = "abc" }));
    }

    [Fact]
    public void Delete_description_and_delete_agree_on_text_true()
    {
        _ws.Write("full/a.txt", "x");

        Assert.StartsWith("delete folder full and everything in it", Describe(new DeleteFileOrFolder(), new { path = "full", recursive = "true" }));
    }

    [Fact]
    public void Delete_file_shows_its_size()
    {
        _ws.Write("a.txt", "12345");

        Assert.Equal("delete file a.txt (5 B)", Describe(new DeleteFileOrFolder(), new { path = "a.txt" }));
    }

    [Fact]
    public void Delete_empty_folder_says_so()
    {
        Directory.CreateDirectory(_ws.PathOf("empty"));

        Assert.Equal("delete empty folder empty", Describe(new DeleteFileOrFolder(), new { path = "empty" }));
    }

    [Fact]
    public void Delete_recursive_counts_all_nested_files_and_bytes()
    {
        _ws.Write("full/a.txt", "12345");
        _ws.Write("full/sub/b.txt", "x");

        Assert.Equal("delete folder full and everything in it (2 files, 6 B)", Describe(new DeleteFileOrFolder(), new { path = "full", recursive = true }));
    }

    [Fact]
    public void Delete_non_recursive_warns_it_will_fail()
    {
        _ws.Write("full/a.txt", "12345");

        Assert.Contains("will fail without recursive", Describe(new DeleteFileOrFolder(), new { path = "full" }));
    }

    [Theory]
    [InlineData(1023, 1023, "B")]
    [InlineData(1536, 1.5, "KB")]
    [InlineData(3 * 1024 * 1024, 3, "MB")]
    public void Delete_formats_sizes_in_the_user_locale(int bytes, double value, string unit)
    {
        _ws.Write("f.bin", new string('x', bytes));

        Assert.Equal($"delete file f.bin ({value:0.#} {unit})", Describe(new DeleteFileOrFolder(), new { path = "f.bin" }));
    }

    [Fact]
    public void Delete_of_missing_path_has_no_description()
    {
        Assert.Null(Describe(new DeleteFileOrFolder(), new { path = "nope.txt" }));
    }

    [Fact]
    public void Delete_outside_the_workspace_has_no_description()
    {
        Assert.Null(Describe(new DeleteFileOrFolder(), new { path = _ws.WriteOutside("x") }));
    }

    public static TheoryData<ITool, string> MissingArguments => new()
    {
        { new CreateFile(), """{"content":"no path"}""" },
        { new EditFile(), """{"path":"a.cs"}""" },
        { new RunShell(), """{}""" },
        { new DeleteFileOrFolder(), """{}""" }
    };

    [Theory]
    [MemberData(nameof(MissingArguments))]
    public void Missing_arguments_give_no_description(ITool tool, string json)
    {
        Assert.Null(tool.Describe(JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json)!, _ws.Context));
    }

    public static TheoryData<ITool, string> WrongTypes => new()
    {
        { new CreateFile(), """{"path":5,"content":"x"}""" },
        { new CreateFile(), """{"path":"a.cs","content":5}""" },
        { new EditFile(), """{"path":5,"old_string":"a","new_string":"b"}""" },
        { new EditFile(), """{"path":"a.cs","old_string":5,"new_string":"b"}""" },
        { new RunShell(), """{"command":5}""" },
        { new DeleteFileOrFolder(), """{"path":5}""" }
    };

    [Theory]
    [MemberData(nameof(WrongTypes))]
    public void Wrong_argument_types_give_no_description_instead_of_throwing(ITool tool, string json)
    {
        Assert.Null(tool.Describe(JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json)!, _ws.Context));
    }

    [Fact]
    public void Read_only_tools_have_no_description()
    {
        Assert.Null(Describe(new ReadFile(), new { path = "a.cs" }));
    }
}
