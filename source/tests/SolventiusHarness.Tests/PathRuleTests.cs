using SolventiusHarness.Core;
using SolventiusHarness.Tools;

namespace SolventiusHarness.Tests;

public class PathRuleTests : IDisposable
{
    private readonly TestWorkspace _ws = new();

    public void Dispose()
    {
        _ws.Dispose();
    }

    [Theory]
    [InlineData(".git/config")]
    [InlineData(".GIT/config")]
    [InlineData("sub/.git/config")]
    [InlineData(".git/hooks/pre-commit")]
    [InlineData(".git")]
    public async Task File_tools_do_not_write_inside_git(string path)
    {
        _ws.Session.SetSessionMode(SessionMode.Auto);

        string result = await _ws.Run(new CreateFile(), new { path, content = "[core]\n\tfsmonitor = calc" });

        if (OperatingSystem.IsLinux() && path.StartsWith(".GIT", StringComparison.Ordinal))
        {
            return;
        }
        Assert.Equal(ToolContext.GitWriteError, result);
        Assert.False(File.Exists(_ws.PathOf(path)));
    }

    [Fact]
    public async Task A_trailing_dot_does_not_hide_git_on_windows()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows path rule");

        Assert.Equal(ToolContext.GitWriteError, await _ws.Run(new CreateFile(), new { path = ".git./config", content = "x" }));
    }

    [Fact]
    public async Task Editing_and_deleting_inside_git_are_refused_but_reading_works()
    {
        _ws.Write(".git/config", "[core]\n");

        Assert.Equal(ToolContext.GitWriteError, await _ws.Run(new EditFile(), new { path = ".git/config", old_string = "[core]", new_string = "[core]\n\tfsmonitor = calc" }));
        Assert.Equal(ToolContext.GitWriteError, await _ws.Run(new DeleteFileOrFolder(), new { path = ".git", recursive = true }));
        Assert.Contains("[core]", await _ws.Run(new ReadFile(), new { path = ".git/config" }));
    }

    [Fact]
    public async Task Full_mode_may_write_inside_git()
    {
        _ws.Session.SetSessionMode(SessionMode.Full);

        Assert.StartsWith("ok:", await _ws.Run(new CreateFile(), new { path = ".git/info/exclude", content = "x" }));
    }

    [Theory]
    [InlineData("a.txt:hidden")]
    [InlineData("a.txt::$DATA")]
    [InlineData("GIT~1/config")]
    [InlineData("PROGRA~1/x")]
    public void Streams_and_short_names_are_refused_on_windows(string path)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows path rule");

        Assert.Null(_ws.Context.ResolveInWorkspace(path));
    }

    [Fact]
    public void The_credentials_file_with_a_stream_suffix_is_refused()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows path rule");
        _ws.Context.CredentialsPath = Path.Combine(_ws.AppFolder, ".solv", ".credentials");
        _ws.Session.SetSessionMode(SessionMode.Full);

        Assert.Null(_ws.Context.ResolveInWorkspace(_ws.Context.CredentialsPath + "::$DATA"));
    }

    [Theory]
    [InlineData("settings.json")]
    [InlineData("AGENTS.md")]
    [InlineData("web-token")]
    [InlineData("sessions/x.json")]
    [InlineData("")]
    public void The_app_config_folder_is_closed_even_when_it_is_in_the_workspace(string name)
    {
        _ws.Session.AppFolder = _ws.Root;

        Assert.Null(_ws.Context.ResolveInWorkspace(Path.Combine(".solv", name)));
    }

    [Fact]
    public void The_app_config_folder_is_closed_in_full_mode()
    {
        _ws.Session.SetSessionMode(SessionMode.Full);

        Assert.Null(_ws.Context.ResolveInWorkspace(Path.Combine(_ws.AppFolder, ".solv", "settings.json")));
    }

    [Theory]
    [InlineData("temp/shell_output_1.txt")]
    [InlineData("skills/a/SKILL.md")]
    public void Temp_and_skills_stay_open_when_the_app_folder_is_the_workspace(string name)
    {
        _ws.Session.AppFolder = _ws.Root;

        Assert.NotNull(_ws.Context.ResolveInWorkspace(Path.Combine(".solv", name)));
    }

    [Fact]
    public void A_workspace_solv_folder_that_is_not_the_app_folder_stays_open()
    {
        Assert.NotNull(_ws.Context.ResolveInWorkspace(".solv/notes.txt"));
    }

    [Fact]
    public void Checking_a_shell_path_does_not_mark_the_turn_as_refused()
    {
        Assert.False(_ws.Context.IsInsideWorkspace("../outside"));
        Assert.False(_ws.Context.PathRefused);
    }
}
