using SolventiusHarness.Core;
using SolventiusHarness.Tools;
using SolventiusHarness.UI.LineEditor;

namespace SolventiusHarness.Tests;

public class IgnoreFilesTests : IDisposable
{
    private readonly TestWorkspace _ws = new();

    public void Dispose()
    {
        _ws.Dispose();
    }

    private WorkspaceIgnores Ignores => WorkspaceIgnores.For(_ws.Root, _ws.AppFolder);

    private void WriteApp(string relPath, string content)
    {
        string full = Path.Combine(_ws.AppFolder, relPath);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);
    }

    [Fact]
    public void A_block_file_that_cannot_be_read_blocks_everything_until_it_can()
    {
        _ws.Write(".solv/.ignore", "secret.txt\n");
        using (new FileStream(_ws.PathOf(".solv/.ignore"), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.True(Ignores.IsBlocked("open.txt", false));
        }

        Assert.False(Ignores.IsBlocked("open.txt", false));
        Assert.True(Ignores.IsBlocked("secret.txt", false));
    }

    [Fact]
    public void A_file_inside_a_skipped_folder_is_skipped()
    {
        _ws.Write(".gitignore", "build/\n");

        Assert.True(Ignores.IsSkipped("build/sub/deep", true));
        Assert.False(Ignores.IsSkipped("src/sub", true));
    }

    [Fact]
    public void Blocks_path_sees_through_a_long_path_prefix()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows path prefix");
        _ws.Write(".solv/.ignore", "secret.txt\n");
        _ws.Write("secret.txt", "x");

        Assert.True(WorkspaceIgnores.BlocksPath(_ws.Root, @"\\?\" + _ws.PathOf("secret.txt")));
        Assert.False(WorkspaceIgnores.BlocksPath(_ws.Root, @"\\?\" + _ws.PathOf("open.txt")));
    }

    [Fact]
    public void Without_an_ignore_file_the_built_in_list_applies()
    {
        Assert.True(Ignores.UsesFallback);
        Assert.True(Ignores.IsSkipped("bin", true));
        Assert.True(Ignores.IsSkipped("src/node_modules", true));
    }

    [Fact]
    public void A_gitignore_replaces_the_built_in_list()
    {
        _ws.Write(".gitignore", "Library/\n");

        Assert.False(Ignores.UsesFallback);
        Assert.True(Ignores.IsSkipped("Library", true));
        Assert.False(Ignores.IsSkipped("bin", true));
    }

    [Theory]
    [InlineData(".git")]
    [InlineData(".hg")]
    [InlineData(".svn")]
    [InlineData(".plastic")]
    [InlineData(".solv")]
    public void Vcs_and_solv_folders_are_always_skipped(string name)
    {
        _ws.Write(".gitignore", "Library/\n");

        Assert.True(Ignores.IsSkipped(name, true));
        Assert.True(Ignores.IsSkipped($"sub/{name}", true));
    }

    [Theory]
    [InlineData("ignore.conf", "Library\n")]
    [InlineData(".p4ignore", "Library/\n")]
    [InlineData(".tfignore", "\\Library\n")]
    [InlineData(".hgignore", "^Library$\n")]
    [InlineData(".bzrignore", "Library\n")]
    [InlineData(".fossil-settings/ignore-glob", "Library\n")]
    [InlineData(".ignore", "Library/\n")]
    [InlineData(".rgignore", "Library/\n")]
    public void Every_known_ignore_file_is_read(string file, string content)
    {
        _ws.Write(file, content);

        Assert.True(Ignores.IsSkipped("Library", true));
    }

    [Fact]
    public void An_edited_ignore_file_is_read_again()
    {
        string file = _ws.Write(".gitignore", "a/\n");
        Assert.True(Ignores.IsSkipped("a", true));

        File.WriteAllText(file, "b/\n");
        File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddMinutes(1));

        Assert.False(Ignores.IsSkipped("a", true));
        Assert.True(Ignores.IsSkipped("b", true));
    }

    [Fact]
    public void Block_lists_from_the_app_and_the_workspace_both_apply()
    {
        WriteApp(".solv/.ignore", "global-secret/\n");
        _ws.Write(".solv/.ignore", "local-secret/\n");

        Assert.True(Ignores.IsBlocked("global-secret/a.txt", false));
        Assert.True(Ignores.IsBlocked("x/local-secret", true));
        Assert.False(Ignores.IsBlocked("src/a.txt", false));
    }

    [Fact]
    public async Task Grep_skips_a_gitignored_folder_and_names_it()
    {
        _ws.Write(".gitignore", "Library/\n");
        _ws.Write("Assets/a.cs", "needle");
        _ws.Write("Library/b.cs", "needle");

        string result = await _ws.Run(new Grep(), new { pattern = "needle" });

        Assert.Equal("Assets/a.cs:1: needle\n(skipped ignored folders: Library. Give one as path to search it)", result);
    }

    [Fact]
    public async Task Grep_searches_an_ignored_folder_given_as_path()
    {
        _ws.Write(".gitignore", "Library/\n");
        _ws.Write("Library/b.cs", "needle");

        Assert.Equal("Library/b.cs:1: needle", await _ws.Run(new Grep(), new { pattern = "needle", path = "Library" }));
    }

    [Fact]
    public async Task Grep_skips_ignored_files()
    {
        _ws.Write(".gitignore", "*.log\n");
        _ws.Write("a.txt", "needle");
        _ws.Write("b.log", "needle");

        Assert.Equal("a.txt:1: needle", await _ws.Run(new Grep(), new { pattern = "needle" }));
    }

    [Fact]
    public async Task Negation_brings_a_folder_back()
    {
        _ws.Write(".gitignore", "gen*/\n!gen-keep/\n");
        _ws.Write("gen-out/a.txt", "needle");
        _ws.Write("gen-keep/a.txt", "needle");

        string result = await _ws.Run(new Grep(), new { pattern = "needle" });

        Assert.StartsWith("gen-keep/a.txt:1: needle", result);
        Assert.DoesNotContain("gen-out/a.txt", result);
    }

    [Fact]
    public async Task Glob_walks_only_the_fixed_prefix_and_reaches_into_an_ignored_folder()
    {
        _ws.Write(".gitignore", "Library/\n");
        _ws.Write("Assets/x/a.asmdef", "");
        _ws.Write("Library/b.dll", "");

        Assert.Equal("Assets/x/a.asmdef", await _ws.Run(new Glob(), new { pattern = "Assets/**/*.asmdef" }));
        Assert.Equal("Library/b.dll", await _ws.Run(new Glob(), new { pattern = "Library/*.dll" }));
    }

    [Fact]
    public async Task Glob_parent_folder_pattern_does_not_leave_the_workspace()
    {
        _ws.WriteOutside("x");

        Assert.Equal("no matches", await _ws.Run(new Glob(), new { pattern = "../*" }));
    }

    [Fact]
    public async Task List_dir_marks_gitignored_folders_as_skipped()
    {
        _ws.Write(".gitignore", "Library/\n");
        _ws.Write("Library/a.txt", "");
        _ws.Write("bin/a.txt", "");

        string result = await _ws.Run(new ListDirectory(), new { path = "." });

        Assert.Contains("Library/ (skipped)", result);
        Assert.Contains("bin/\n", result + "\n");
        Assert.DoesNotContain("bin/ (skipped)", result);
    }

    [Fact]
    public async Task Blocked_path_is_refused_for_reads_and_writes()
    {
        _ws.Write(".solv/.ignore", "secret/\n");
        _ws.Write("secret/a.txt", "hidden");

        Assert.Equal(ToolContext.BlockedError, await _ws.Run(new ReadFile(), new { path = "secret/a.txt" }));
        Assert.Equal(ToolContext.BlockedError, await _ws.Run(new CreateFile(), new { path = "secret/b.txt", content = "x" }));
        Assert.Equal(ToolContext.BlockedError, await _ws.Run(new EditFile(), new { path = "secret/a.txt", old_string = "hidden", new_string = "x" }));
        Assert.Equal("hidden", _ws.Read("secret/a.txt"));
        Assert.False(File.Exists(_ws.PathOf("secret/b.txt")));
        Assert.True(_ws.Context.PathRefused);
    }

    [Fact]
    public async Task Workspace_block_list_cannot_unblock_the_app_block_list()
    {
        WriteApp(".solv/.ignore", "*.pem\n");
        _ws.Write(".solv/.ignore", "!*.pem\n");
        _ws.Write("certs/key.pem", "hidden");

        Assert.Equal(ToolContext.BlockedError, await _ws.Run(new ReadFile(), new { path = "certs/key.pem" }));
    }

    [Fact]
    public async Task Each_block_list_keeps_its_own_exceptions()
    {
        WriteApp(".solv/.ignore", "*.pem\n!public.pem\n");
        _ws.Write("public.pem", "open");

        Assert.Equal("open", await _ws.Run(new ReadFile(), new { path = "public.pem" }));
    }

    [Fact]
    public async Task Recursive_delete_refuses_a_folder_that_holds_the_block_list()
    {
        _ws.Write(".solv/.ignore", "secret/\n");

        string result = await _ws.Run(new DeleteFileOrFolder(), new { path = ".solv", recursive = true });

        Assert.StartsWith("error: the folder holds a path that file tools may not delete", result);
        Assert.True(File.Exists(_ws.PathOf(".solv/.ignore")));
    }

    [Fact]
    public async Task Recursive_delete_refuses_a_folder_that_holds_a_blocked_path()
    {
        _ws.Write(".solv/.ignore", "src/secrets/\n");
        _ws.Write("src/secrets/key.txt", "hidden");
        _ws.Write("src/a.cs", "x");

        string result = await _ws.Run(new DeleteFileOrFolder(), new { path = "src", recursive = true });

        Assert.StartsWith("error: the folder holds a path that file tools may not delete", result);
        Assert.DoesNotContain("key.txt", result);
        Assert.True(File.Exists(_ws.PathOf("src/secrets/key.txt")));
    }

    [Fact]
    public async Task Recursive_delete_refuses_a_folder_that_holds_a_git_folder()
    {
        _ws.Write("lib/.git/HEAD", "ref");

        string result = await _ws.Run(new DeleteFileOrFolder(), new { path = "lib", recursive = true });

        Assert.StartsWith("error: the folder holds a path that file tools may not delete", result);
        Assert.True(File.Exists(_ws.PathOf("lib/.git/HEAD")));
    }

    [Fact]
    public async Task Full_mode_device_and_share_spellings_of_a_blocked_path_are_refused()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows path spellings");
        _ws.Session.SetSessionMode(SessionMode.Full);
        _ws.Write(".solv/.ignore", "secret/\n");
        string full = Path.GetFullPath(_ws.Write("secret/a.txt", "hidden"));
        string share = $@"\\localhost\{full[0]}$\{full[3..]}";

        Assert.Equal(ToolContext.BlockedError, await _ws.Run(new ReadFile(), new { path = @"\\?\" + full }));
        Assert.Equal(ToolContext.BlockedError, await _ws.Run(new ReadFile(), new { path = share }));
        Assert.Equal(ToolContext.BlockedError, await _ws.Run(new ReadFile(), new { path = @"\\?\" + full.Replace(@"\secret\", @"\x\..\secret\") }));
    }

    [Theory]
    [InlineData(@"\\?\D:\a\b", @"D:\a\b")]
    [InlineData(@"\\.\D:\a", @"D:\a")]
    [InlineData(@"\\?\UNC\server\share\a", @"\\server\share\a")]
    [InlineData(@"\\localhost\d$\a\b", @"d:\a\b")]
    [InlineData(@"\\127.0.0.1\C$\x", @"C:\x")]
    [InlineData(@"\\server\share\a", @"\\server\share\a")]
    [InlineData(@"\\?\GLOBALROOT\Device\x", null)]
    public void Canonical_path_maps_windows_spellings(string path, string? expected)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows path spellings");

        Assert.Equal(expected, ToolContext.CanonicalPath(path));
    }

    [Fact]
    public void A_pasted_path_in_a_blocked_folder_is_blocked()
    {
        _ws.Write(".solv/.ignore", "contracts/\n");
        string blocked = _ws.Write("contracts/nda.txt", "secret");
        string open = _ws.Write("notes.txt", "fine");

        Assert.True(WorkspaceIgnores.BlocksPath(_ws.Root, blocked));
        Assert.True(WorkspaceIgnores.BlocksPath(_ws.Root, _ws.PathOf(".solv/.ignore")));
        Assert.False(WorkspaceIgnores.BlocksPath(_ws.Root, open));
    }

    [Fact]
    public async Task App_block_list_refuses_a_file()
    {
        WriteApp(".solv/.ignore", "private.txt\n");
        _ws.Write("private.txt", "hidden");

        Assert.Equal(ToolContext.BlockedError, await _ws.Run(new ReadFile(), new { path = "private.txt" }));
    }

    [Fact]
    public async Task Blocked_paths_are_hidden_from_search_and_listing_and_not_named()
    {
        _ws.Write(".solv/.ignore", "secret/\n");
        _ws.Write("secret/a.txt", "needle");
        _ws.Write("a.txt", "needle");

        Assert.Equal("a.txt:1: needle", await _ws.Run(new Grep(), new { pattern = "needle" }));
        Assert.Equal(ToolContext.BlockedError, await _ws.Run(new Glob(), new { pattern = "*.txt", path = "secret" }));
        Assert.Equal("no matches", await _ws.Run(new Glob(), new { pattern = "secret/*.txt" }));
        Assert.DoesNotContain("secret", await _ws.Run(new ListDirectory(), new { path = "." }));
    }

    [Fact]
    public async Task The_workspace_block_list_itself_cannot_be_read_or_changed()
    {
        _ws.Write(".solv/.ignore", "secret/\n");

        Assert.Equal(ToolContext.BlockedError, await _ws.Run(new ReadFile(), new { path = ".solv/.ignore" }));
        Assert.Equal(ToolContext.BlockedError, await _ws.Run(new CreateFile(), new { path = ".solv/.ignore", content = "" }));
        Assert.Equal("secret/\n", _ws.Read(".solv/.ignore"));
    }

    [Fact]
    public void Inside_check_keeps_the_last_blocked_state()
    {
        _ws.Write(".solv/.ignore", "secret/\n");
        _ws.Write("secret/a.txt", "");
        Assert.Null(_ws.Context.ResolveInWorkspace("secret"));

        Assert.True(_ws.Context.IsInsideWorkspace("src"));

        Assert.True(_ws.Context.LastPathBlocked);
    }

    [Fact]
    public void Outside_path_still_gets_the_outside_error()
    {
        Assert.Null(_ws.Context.ResolveInWorkspace("../x"));

        Assert.Equal(ToolContext.OutsideWorkspaceError, _ws.Context.RefusalError);
    }

    [Fact]
    public void Completion_hides_ignored_folders_and_blocked_entries()
    {
        _ws.Write(".gitignore", "Library/\n");
        _ws.Write(".solv/.ignore", "secret.txt\n");
        _ws.Write("Library/a.txt", "");
        _ws.Write("secret.txt", "");
        _ws.Write("src/a.cs", "");

        var items = CommandCompleter.Files(_ws.Root, "").Select(i => i.Value).ToList();

        Assert.Contains("@src/", items);
        Assert.DoesNotContain("@Library/", items);
        Assert.DoesNotContain("@secret.txt", items);
    }

    [Fact]
    public async Task List_dir_marks_folders_skipped_by_a_subfolder_ignore_file()
    {
        _ws.Write("game/.gitignore", "/Library/\n");
        _ws.Write("game/Library/a.txt", "");
        _ws.Write("game/Assets/a.cs", "");

        string result = await _ws.Run(new ListDirectory(), new { path = "game" });

        Assert.Contains("game/Library/ (skipped)", result);
        Assert.DoesNotContain("game/Assets/ (skipped)", result);
    }

    [Fact]
    public void Completion_hides_folders_skipped_by_a_subfolder_ignore_file()
    {
        _ws.Write("game/.gitignore", "/Library/\n");
        _ws.Write("game/Library/a.txt", "");
        _ws.Write("game/Assets/a.cs", "");

        var items = CommandCompleter.Files(_ws.Root, "game/").Select(i => i.Value).ToList();

        Assert.Contains("@game/Assets/", items);
        Assert.DoesNotContain("@game/Library/", items);
    }

    [Fact]
    public void A_subfolder_negation_undoes_a_rule_from_a_higher_folder()
    {
        _ws.Write(".gitignore", "*.log\nbuild/\n");
        _ws.Write("game/.gitignore", "!keep.log\n!build/\n");

        Assert.True(Ignores.IsSkipped("game/other.log", false));
        Assert.False(Ignores.IsSkipped("game/keep.log", false));
        Assert.False(Ignores.IsSkipped("game/build", true));
        Assert.True(Ignores.IsSkipped("build", true));
    }

    [Fact]
    public async Task Grep_finds_a_file_that_a_subfolder_negation_brings_back()
    {
        _ws.Write(".gitignore", "*.log\n");
        _ws.Write("game/.gitignore", "!keep.log\n");
        _ws.Write("game/keep.log", "needle");
        _ws.Write("game/other.log", "needle");

        string result = await _ws.Run(new Grep(), new { pattern = "needle" });

        Assert.Contains("keep.log", result);
        Assert.DoesNotContain("other.log", result);
    }
}
