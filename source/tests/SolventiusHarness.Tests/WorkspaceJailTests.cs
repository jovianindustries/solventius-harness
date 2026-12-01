using SolventiusHarness.Core;
using SolventiusHarness.Tools;

namespace SolventiusHarness.Tests;

public class WorkspaceJailTests : IDisposable
{
    private readonly TestWorkspace _ws = new();

    public void Dispose()
    {
        _ws.Dispose();
    }

    [Theory]
    [InlineData(".", "")]
    [InlineData("a.txt", "a.txt")]
    [InlineData("src/deep/b.cs", "src/deep/b.cs")]
    [InlineData("src/../a.txt", "a.txt")]
    public void Paths_inside_the_workspace_resolve_to_the_full_path(string relPath, string expected)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(_ws.Root, expected)));

        Assert.Equal(full, _ws.Context.ResolveInWorkspace(relPath));
    }

    [Theory]
    [InlineData("..")]
    [InlineData("../outside.txt")]
    [InlineData("src/../../outside.txt")]
    public void Paths_escaping_with_dot_dot_are_rejected(string relPath)
    {
        Assert.Null(_ws.Context.ResolveInWorkspace(relPath));
    }

    [Fact]
    public void Absolute_path_outside_is_rejected()
    {
        var outside = Path.GetFullPath(Path.Combine(_ws.Root, "..", "other", "x.txt"));

        Assert.Null(_ws.Context.ResolveInWorkspace(outside));
    }

    [Fact]
    public void Sibling_folder_with_the_same_prefix_is_rejected()
    {
        var sibling = _ws.Root + "2" + Path.DirectorySeparatorChar + "x.txt";

        Assert.Null(_ws.Context.ResolveInWorkspace(sibling));
    }

    [Fact]
    public void Absolute_path_inside_is_allowed()
    {
        var inside = Path.Combine(_ws.Root, "a.txt");

        Assert.Equal(inside, _ws.Context.ResolveInWorkspace(inside));
    }

    [Fact]
    public void Drive_root_is_rejected()
    {
        var root = Path.GetPathRoot(_ws.Root)!;

        Assert.Null(_ws.Context.ResolveInWorkspace(root));
        Assert.Null(_ws.Context.ResolveInWorkspace(OperatingSystem.IsWindows() ? "\\" : "/"));
    }

    [Theory]
    [InlineData("/etc/passwd")]
    [InlineData("C:\\Windows\\System32\\drivers\\etc\\hosts")]
    [InlineData("~/.ssh/id_rsa")]
    public void System_files_are_rejected(string path)
    {
        var resolved = _ws.Context.ResolveInWorkspace(path);

        Assert.True(resolved is null || resolved.StartsWith(_ws.Root + Path.DirectorySeparatorChar), $"{path} resolved to {resolved}");
    }

    [Fact]
    public void Case_rules_follow_the_operating_system()
    {
        var otherCase = OtherCase(_ws.Root) + Path.DirectorySeparatorChar + "a.txt";

        var resolved = _ws.Context.ResolveInWorkspace(otherCase);

        if (OperatingSystem.IsLinux())
        {
            Assert.Null(resolved);
        }
        else
        {
            Assert.NotNull(resolved);
        }
    }

    [Fact]
    public void Symlinked_files_and_directories_are_rejected()
    {
        var outside = _ws.Root + "-outside";
        Directory.CreateDirectory(outside);
        try
        {
            var outsideFile = Path.Combine(outside, "secret.txt");
            File.WriteAllText(outsideFile, "secret");
            try
            {
                Directory.CreateSymbolicLink(Path.Combine(_ws.Root, "linked-dir"), outside);
                File.CreateSymbolicLink(Path.Combine(_ws.Root, "linked-file.txt"), outsideFile);
            }
            catch (Exception e) when (OperatingSystem.IsWindows() && e is (UnauthorizedAccessException or IOException or PlatformNotSupportedException))
            {
                Assert.Skip($"Symbolic links are unavailable: {e.Message}");
            }

            Assert.Null(_ws.Context.ResolveInWorkspace("linked-dir/secret.txt"));
            Assert.Null(_ws.Context.ResolveInWorkspace("linked-file.txt"));
            Assert.Null(_ws.Context.ResolveInWorkspace("linked-dir"));
        }
        finally
        {
            Directory.Delete(outside, true);
        }
    }

    [Fact]
    public void Dangling_symlink_is_rejected()
    {
        var target = _ws.Root + "-missing" + Path.DirectorySeparatorChar + "new.txt";
        try
        {
            File.CreateSymbolicLink(Path.Combine(_ws.Root, "dangling.txt"), target);
        }
        catch (Exception e) when (OperatingSystem.IsWindows() && e is (UnauthorizedAccessException or IOException or PlatformNotSupportedException))
        {
            Assert.Skip($"Symbolic links are unavailable: {e.Message}");
        }

        Assert.Null(_ws.Context.ResolveInWorkspace("dangling.txt"));
    }

    [Fact]
    public void Plain_files_and_missing_paths_are_not_links()
    {
        File.WriteAllText(Path.Combine(_ws.Root, "plain.txt"), "x");

        Assert.False(ToolContext.IsLink(Path.Combine(_ws.Root, "plain.txt")));
        Assert.False(ToolContext.IsLink(_ws.Root));
        Assert.False(ToolContext.IsLink(Path.Combine(_ws.Root, "missing.txt")));
        Assert.NotNull(_ws.Context.ResolveInWorkspace("new-folder/new.txt"));
    }

    [Fact]
    public async Task Grep_skips_symlinked_files()
    {
        var outsideFile = _ws.Root + "-secret.txt";
        File.WriteAllText(outsideFile, "needle outside");
        try
        {
            File.WriteAllText(Path.Combine(_ws.Root, "inside.txt"), "needle inside");
            try
            {
                File.CreateSymbolicLink(Path.Combine(_ws.Root, "linked-file.txt"), outsideFile);
            }
            catch (Exception e) when (OperatingSystem.IsWindows() && e is (UnauthorizedAccessException or IOException or PlatformNotSupportedException))
            {
                Assert.Skip($"Symbolic links are unavailable: {e.Message}");
            }

            var result = await _ws.Run(new Grep(), new { pattern = "needle" });

            Assert.Contains("inside.txt", result);
            Assert.DoesNotContain("outside", result);
        }
        finally
        {
            File.Delete(outsideFile);
        }
    }

    [Fact]
    public void Full_control_lifts_the_jail()
    {
        _ws.Session.SetSessionMode(SessionMode.Full);
        var outside = Path.GetFullPath(Path.Combine(_ws.Root, "..", "outside.txt"));

        Assert.Equal(outside, _ws.Context.ResolveInWorkspace("../outside.txt"));
    }

    [Fact]
    public async Task Workspace_root_cannot_be_deleted_even_with_other_case_in_full_mode()
    {
        _ws.Session.SetSessionMode(SessionMode.Full);

        var otherCaseRoot = OtherCase(_ws.Root);

        var result = await _ws.Run(new DeleteFileOrFolder(), new { path = otherCaseRoot, recursive = true });

        Assert.StartsWith("error: cannot delete the workspace root", result);
        Assert.True(Directory.Exists(_ws.Root));
    }

    [Theory]
    [InlineData("..")]
    [InlineData("../..")]
    public async Task Folders_that_contain_the_workspace_cannot_be_deleted_in_full_mode(string relPath)
    {
        var project = _ws.PathOf("project");
        Directory.CreateDirectory(project);
        _ws.Session.WorkspaceRoot = project;
        _ws.Session.SetSessionMode(SessionMode.Full);

        var result = await _ws.Run(new DeleteFileOrFolder(), new { path = relPath, recursive = true });

        Assert.StartsWith("error: cannot delete the workspace root or a folder that contains it", result);
        Assert.True(Directory.Exists(project));
    }

    [Fact]
    public async Task Sibling_folder_with_the_same_prefix_can_still_be_deleted_in_full_mode()
    {
        var project = _ws.PathOf("project");
        var sibling = _ws.PathOf("project2");
        Directory.CreateDirectory(project);
        Directory.CreateDirectory(sibling);
        _ws.Session.WorkspaceRoot = project;
        _ws.Session.SetSessionMode(SessionMode.Full);

        var result = await _ws.Run(new DeleteFileOrFolder(), new { path = "../project2", recursive = true });

        Assert.StartsWith("ok:", result);
        Assert.False(Directory.Exists(sibling));
        Assert.True(Directory.Exists(project));
    }

    [Theory]
    [InlineData(SessionMode.Manual)]
    [InlineData(SessionMode.Plan)]
    [InlineData(SessionMode.Edit)]
    [InlineData(SessionMode.Auto)]
    public void Every_other_mode_keeps_the_jail(SessionMode mode)
    {
        _ws.Session.SetSessionMode(mode);

        Assert.Null(_ws.Context.ResolveInWorkspace("../outside.txt"));
    }

    [Fact]
    public void Switching_back_from_full_control_restores_the_jail()
    {
        _ws.Session.SetSessionMode(SessionMode.Full);
        _ws.Session.SetSessionMode(SessionMode.Auto);

        Assert.Null(_ws.Context.ResolveInWorkspace("../outside.txt"));
    }

    private static string OtherCase(string path)
    {
        var chars = path.ToCharArray();
        int index = Array.FindLastIndex(chars, char.IsLetter);
        Assert.NotEqual(-1, index);
        chars[index] = char.IsUpper(chars[index]) ? char.ToLowerInvariant(chars[index]) : char.ToUpperInvariant(chars[index]);
        return new string(chars);
    }

    private static void LinkOrSkip(Action link)
    {
        try
        {
            link();
        }
        catch (Exception e) when (OperatingSystem.IsWindows() && e is UnauthorizedAccessException or IOException or PlatformNotSupportedException)
        {
            Assert.Skip($"Symbolic links are unavailable: {e.Message}");
        }
    }

    [Fact]
    public void Saved_output_is_refused_through_a_linked_config_folder()
    {
        string outside = Path.GetDirectoryName(Path.GetFullPath(_ws.PathOf(_ws.WriteOutside("x"))))!;
        LinkOrSkip(() => Directory.CreateSymbolicLink(_ws.PathOf(".solv"), outside));

        Assert.Null(_ws.Context.SaveShellOutput("page text", _ws.Root));
        Assert.Single(Directory.GetFileSystemEntries(outside));
    }

    [Fact]
    public void Saved_output_is_refused_through_a_linked_temp_folder()
    {
        string outside = Path.GetDirectoryName(Path.GetFullPath(_ws.PathOf(_ws.WriteOutside("x"))))!;
        Directory.CreateDirectory(_ws.PathOf(".solv"));
        LinkOrSkip(() => Directory.CreateSymbolicLink(_ws.PathOf(".solv/temp"), outside));

        Assert.Null(_ws.Context.SaveShellOutput("page text", _ws.Root));
        Assert.Single(Directory.GetFileSystemEntries(outside));
    }

    [Fact]
    public void Saved_output_does_not_write_through_a_dangling_link()
    {
        string outside = Path.GetDirectoryName(Path.GetFullPath(_ws.PathOf(_ws.WriteOutside("x"))))!;
        string target = Path.Combine(outside, "planted.txt");
        Directory.CreateDirectory(_ws.PathOf(".solv/temp"));
        LinkOrSkip(() => File.CreateSymbolicLink(_ws.PathOf(".solv/temp/shell_output_1.txt"), target));

        Assert.Equal(".solv/temp/shell_output_2.txt", _ws.Context.SaveShellOutput("page text", _ws.Root));
        Assert.False(File.Exists(target));
    }

    [Fact]
    public void Bad_paths_are_refused_and_do_not_throw()
    {
        Assert.Null(_ws.Context.ResolveInWorkspace("bad\0name"));
        Assert.Null(_ws.Context.ResolveInWorkspace(new string('a', 40000)));
        Assert.True(_ws.Context.PathRefused);
    }

    [Fact]
    public void Saved_output_returns_null_on_a_disk_error()
    {
        _ws.Write(".solv", "a file where the folder should be");

        Assert.Null(_ws.Context.SaveShellOutput("page text", _ws.Root));
    }
}
