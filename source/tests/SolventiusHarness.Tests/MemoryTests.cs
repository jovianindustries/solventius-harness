using SolventiusHarness.Core;
using SolventiusHarness.Tools;

namespace SolventiusHarness.Tests;

public class MemoryStoreTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "harness-tests", Guid.NewGuid().ToString("N"), "memory");

    public void Dispose()
    {
        var root = Path.GetDirectoryName(_folder)!;
        if (Directory.Exists(root))
        {
            Directory.Delete(root, true);
        }
    }

    private string Text(string file) => File.ReadAllText(Path.Combine(_folder, file)).Replace("\r\n", "\n");

    [Fact]
    public void Save_writes_the_index_and_a_detail_file()
    {
        var result = MemoryStore.Save(_folder, "RDC login", "Connect first, then sign in.", 1000);

        Assert.StartsWith("ok: saved memory \"RDC login\"", result);
        Assert.Equal("# Memories\n\n- [RDC login](memories-1.md)\n", Text(MemoryStore.IndexFile));
        Assert.Equal("## RDC login\nConnect first, then sign in.\n", Text("memories-1.md"));
        Assert.Equal([new MemoryEntry("RDC login", "memories-1.md")], MemoryStore.Index(_folder));
    }

    [Fact]
    public void An_update_that_makes_its_file_too_large_moves_the_memory_to_another_file()
    {
        MemoryStore.Save(_folder, "one", new string('a', 150), 60);
        MemoryStore.Save(_folder, "two", new string('b', 50), 60);

        MemoryStore.Save(_folder, "two", new string('c', 150), 60);

        Assert.All(Directory.GetFiles(_folder, "memories-*.md"), f => Assert.True(new FileInfo(f).Length <= 60 * MemoryStore.CharsPerToken));
        Assert.Contains(new string('c', 150), MemoryStore.Read(_folder, null, "two"));
        Assert.Contains(new string('a', 150), MemoryStore.Read(_folder, null, "one"));
    }

    [Fact]
    public void A_heading_line_inside_a_memory_does_not_start_a_new_section()
    {
        MemoryStore.Save(_folder, "notes", "first\n## not a title\nlast", 1000);

        Assert.Equal("## notes\nfirst\n\\## not a title\nlast\n", Text("memories-1.md"));
        MemoryStore.Forget(_folder, "notes");
        Assert.DoesNotContain("not a title", File.Exists(Path.Combine(_folder, "memories-1.md")) ? Text("memories-1.md") : "");
    }

    [Fact]
    public void Memories_share_a_file_until_it_is_full_then_a_new_file_starts()
    {
        var text = new string('a', 150);

        MemoryStore.Save(_folder, "one", text, 100);
        MemoryStore.Save(_folder, "two", text, 100);
        MemoryStore.Save(_folder, "three", text, 100);

        Assert.Equal(["memories-1.md", "memories-1.md", "memories-2.md"], MemoryStore.Index(_folder).Select(e => e.File));
        Assert.True(new FileInfo(Path.Combine(_folder, "memories-1.md")).Length <= 100 * MemoryStore.CharsPerToken);
    }

    [Fact]
    public void A_freed_file_is_used_again()
    {
        var text = new string('a', 150);
        MemoryStore.Save(_folder, "one", text, 100);
        MemoryStore.Save(_folder, "two", text, 100);
        MemoryStore.Save(_folder, "three", text, 100);
        MemoryStore.Forget(_folder, "one");

        MemoryStore.Save(_folder, "four", text, 100);

        Assert.Equal(["memories-1.md", "memories-2.md", "memories-1.md"], MemoryStore.Index(_folder).Select(e => e.File));
    }

    [Fact]
    public void A_memory_larger_than_one_file_is_refused()
    {
        var result = MemoryStore.Save(_folder, "big", new string('a', 1000), 100);

        Assert.StartsWith("error: the memory is too long", result);
        Assert.False(Directory.Exists(_folder));
    }

    [Fact]
    public void Saving_the_same_title_updates_the_memory_in_place()
    {
        MemoryStore.Save(_folder, "Editor", "Vim", 1000);
        MemoryStore.Save(_folder, "Shell", "pwsh", 1000);

        var result = MemoryStore.Save(_folder, "editor", "VS Code", 1000);

        Assert.StartsWith("ok: updated memory", result);
        Assert.Equal(["editor", "Shell"], MemoryStore.Index(_folder).Select(e => e.Title));
        Assert.Equal("## editor\nVS Code\n\n## Shell\npwsh\n", Text("memories-1.md"));
    }

    [Fact]
    public void Forget_removes_the_memory_and_deletes_an_empty_file()
    {
        MemoryStore.Save(_folder, "Editor", "Vim", 1000);
        MemoryStore.Save(_folder, "Shell", "pwsh", 1000);

        Assert.Equal("ok: forgot memory \"Editor\"", MemoryStore.Forget(_folder, "EDITOR"));
        Assert.Equal("## Shell\npwsh\n", Text("memories-1.md"));
        MemoryStore.Forget(_folder, "Shell");

        Assert.False(File.Exists(Path.Combine(_folder, "memories-1.md")));
        Assert.Empty(MemoryStore.Index(_folder));
        Assert.StartsWith("error: no memory titled", MemoryStore.Forget(_folder, "Shell"));
    }

    [Fact]
    public void Read_by_title_or_file_and_never_outside_the_folder()
    {
        MemoryStore.Save(_folder, "Editor", "Vim", 1000);

        Assert.EndsWith("## Editor\nVim", MemoryStore.Read(_folder, null, "editor"));
        Assert.EndsWith("## Editor\nVim", MemoryStore.Read(_folder, "memories-1.md", null));
        Assert.Contains("[Editor](memories-1.md)", MemoryStore.Read(_folder, MemoryStore.IndexFile, null));
        Assert.StartsWith("error: ../secret.txt is not a memory file", MemoryStore.Read(_folder, "../secret.txt", null));
        Assert.StartsWith("error: memories-9.md does not exist", MemoryStore.Read(_folder, "memories-9.md", null));
        Assert.StartsWith("error: no memory titled", MemoryStore.Read(_folder, null, "nope"));
    }

    [Fact]
    public void Index_text_lists_titles_only_and_is_cut_when_long()
    {
        MemoryStore.Save(_folder, "Editor", "Vim is the editor", 1000);
        Assert.Equal("- Editor (memories-1.md)", MemoryStore.IndexText(_folder));

        for (int i = 0; i < 80; i++)
        {
            MemoryStore.Save(_folder, $"A long memory title number {i} for the cut", "x", 1000);
        }

        var text = MemoryStore.IndexText(_folder);
        Assert.Contains("[index cut at", text);
        Assert.True(text.Length < MemoryStore.MaxIndexChars + 200);
    }

    [Fact]
    public void Index_of_a_missing_folder_is_empty()
    {
        Assert.Empty(MemoryStore.Index(_folder));
        Assert.Equal("", MemoryStore.IndexText(_folder));
    }

    [Theory]
    [InlineData("", "empty")]
    [InlineData("a\nb", "one line")]
    [InlineData("see [x]", "one line")]
    public void Bad_titles_are_refused(string title, string text)
    {
        Assert.Contains(text, MemoryStore.TitleError(title));
    }

    [Fact]
    public void A_long_title_is_refused()
    {
        Assert.Contains("longer than", MemoryStore.TitleError(new string('a', MemoryStore.MaxTitleChars + 1)));
        Assert.Null(MemoryStore.TitleError("Editor"));
    }
}

public class MemoryToolTests : IDisposable
{
    private readonly TestWorkspace _ws = new();

    public void Dispose()
    {
        _ws.Dispose();
        if (Directory.Exists(_ws.AppFolder))
        {
            Directory.Delete(_ws.AppFolder, true);
        }
    }

    [Fact]
    public async Task Global_goes_to_the_app_folder_and_workspace_to_the_workspace()
    {
        await _ws.Run(new Memory(), new { action = "save", scope = "global", title = "Editor", text = "VS Code" });
        await _ws.Run(new Memory(), new { action = "save", scope = "workspace", title = "RDC", text = "Connect first" });

        Assert.True(File.Exists(Path.Combine(_ws.AppFolder, ".solv", "memory", "MEMORY.md")));
        Assert.True(File.Exists(Path.Combine(_ws.Root, ".solv", "memory", "memories-1.md")));
        Assert.Equal("Editor", Assert.Single(MemoryStore.Index(MemoryStore.Folder(_ws.Session, MemoryScope.Global))).Title);
        Assert.Equal("RDC", Assert.Single(MemoryStore.Index(MemoryStore.Folder(_ws.Session, MemoryScope.Workspace))).Title);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("both")]
    public async Task Save_without_a_scope_tells_the_model_to_ask(string? scope)
    {
        var result = scope == null
            ? await _ws.Run(new Memory(), new { action = "save", title = "Editor", text = "VS Code" })
            : await _ws.Run(new Memory(), new { action = "save", scope, title = "Editor", text = "VS Code" });

        Assert.Equal(Memory.NoScopeError, result);
        Assert.False(Directory.Exists(MemoryStore.Folder(_ws.Session, MemoryScope.Global)));
        Assert.False(Directory.Exists(MemoryStore.Folder(_ws.Session, MemoryScope.Workspace)));
    }

    [Fact]
    public async Task Read_and_forget_need_a_scope_too()
    {
        Assert.StartsWith("error: scope must be global or workspace", await _ws.Run(new Memory(), new { action = "read", title = "x" }));
        Assert.StartsWith("error: scope must be global or workspace", await _ws.Run(new Memory(), new { action = "forget", title = "x" }));
    }

    [Fact]
    public async Task Save_read_and_forget_round_trip()
    {
        Assert.StartsWith("ok: saved", await _ws.Run(new Memory(), new { action = "save", scope = "workspace", title = "RDC", text = "Connect first" }));
        Assert.EndsWith("## RDC\nConnect first", await _ws.Run(new Memory(), new { action = "read", scope = "workspace", title = "RDC" }));
        Assert.StartsWith("ok: forgot", await _ws.Run(new Memory(), new { action = "forget", scope = "workspace", title = "RDC" }));
        Assert.StartsWith("error: no memory titled", await _ws.Run(new Memory(), new { action = "read", scope = "workspace", title = "RDC" }));
    }

    [Fact]
    public async Task Each_mistake_has_its_own_answer()
    {
        Assert.Equal("error: action must be save, read or forget", await _ws.Run(new Memory(), new { action = "list", scope = "global" }));
        Assert.StartsWith("error: text is empty", await _ws.Run(new Memory(), new { action = "save", scope = "global", title = "a", text = " " }));
        Assert.StartsWith("error: title is empty", await _ws.Run(new Memory(), new { action = "save", scope = "global", text = "x" }));
        Assert.StartsWith("error: give the title", await _ws.Run(new Memory(), new { action = "forget", scope = "global" }));
        Assert.StartsWith("error: give file", await _ws.Run(new Memory(), new { action = "read", scope = "global" }));
    }

    [Fact]
    public async Task The_file_size_comes_from_the_setting()
    {
        _ws.Context.Settings.UserSettings.MemoryFileTokens = 100;

        var result = await _ws.Run(new Memory(), new { action = "save", scope = "global", title = "big", text = new string('a', 1000) });

        Assert.StartsWith("error: the memory is too long", result);
    }

    [Theory]
    [InlineData("read", true)]
    [InlineData("save", false)]
    [InlineData("forget", false)]
    public void Only_read_is_read_only(string action, bool readOnly)
    {
        Assert.Equal(readOnly, Memory.IsReadOnly(TestWorkspace.Args(new { action, scope = "global" })));
    }

    [Fact]
    public void An_action_that_is_not_a_string_is_not_read_only()
    {
        Assert.False(Memory.IsReadOnly(TestWorkspace.Args(new { action = 1, scope = "global" })));
        Assert.False(Memory.IsReadOnly(TestWorkspace.Args(new { scope = "global" })));
    }

    [Fact]
    public void Describe_shows_scope_title_and_text()
    {
        var memory = new Memory();

        Assert.Equal("save a global memory: Editor\nVS Code", memory.Describe(TestWorkspace.Args(new { action = "save", scope = "global", title = "Editor", text = "VS Code" }), _ws.Context));
        Assert.Equal("forget the workspace memory: RDC", memory.Describe(TestWorkspace.Args(new { action = "forget", scope = "workspace", title = "RDC" }), _ws.Context));
        Assert.Equal("read global memory memories-1.md", memory.Describe(TestWorkspace.Args(new { action = "read", scope = "global", file = "memories-1.md" }), _ws.Context));
    }

    [Fact]
    public async Task Memory_tool_refuses_calls_when_memory_setting_is_off()
    {
        _ws.Context.Settings.UserSettings.Memory = false;

        string result = await _ws.Run(new Memory(), new { action = "save", scope = "workspace", title = "T", text = "Body" });

        Assert.StartsWith("error: memory is turned off", result);
        Assert.False(File.Exists(Path.Combine(MemoryStore.Folder(_ws.Session, MemoryScope.Workspace), MemoryStore.IndexFile)));
    }
}
