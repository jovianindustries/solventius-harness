using SolventiusHarness.Tools;

namespace SolventiusHarness.Tests;

public class ShellAllowListTests
{
    [Theory]
    [InlineData("git status")]
    [InlineData("  git   status  ")]
    [InlineData("git diff")]
    [InlineData("git diff --stat HEAD~1")]
    [InlineData("git log --oneline -n 5")]
    [InlineData("git log --format=%H")]
    [InlineData("git show HEAD^")]
    [InlineData("git branch")]
    [InlineData("git branch -a")]
    [InlineData("git branch --show-current")]
    [InlineData("GIT STATUS")]
    [InlineData("ls")]
    [InlineData("ls -la src")]
    [InlineData("dir")]
    [InlineData("Get-ChildItem -Recurse src")]
    [InlineData("gci")]
    [InlineData("pwd")]
    [InlineData("Get-Location")]
    [InlineData("git --version")]
    [InlineData("dotnet --info")]
    [InlineData("dotnet --version")]
    [InlineData("dotnet --list-sdks")]
    [InlineData("ls \"my folder\"")]
    [InlineData("git show HEAD:src/a.cs")]
    [InlineData("git diff -- src")]
    [InlineData("git log --oneline")]
    public void Read_only_commands_are_allowed(string command)
    {
        Assert.True(ShellAllowList.IsReadOnly(command));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("git status; rm -rf x")]
    [InlineData("git status && rm -rf x")]
    [InlineData("git status & calc")]
    [InlineData("git log | sh")]
    [InlineData("ls > files.txt")]
    [InlineData("ls >> files.txt")]
    [InlineData("ls < input")]
    [InlineData("ls `rm x`")]
    [InlineData("ls $(rm x)")]
    [InlineData("ls $env:GEMINI_API_KEY")]
    [InlineData("dir (Remove-Item x)")]
    [InlineData("ls {x}")]
    [InlineData("git status\nrm x")]
    [InlineData("git status\rrm x")]
    [InlineData("Remove-Item ..\\x")]
    [InlineData("rm -rf x")]
    [InlineData("cat secrets.txt")]
    [InlineData("type secrets.txt")]
    [InlineData("git")]
    [InlineData("git commit -m x")]
    [InlineData("git push")]
    [InlineData("git checkout .")]
    [InlineData("git reset --hard")]
    [InlineData("git -c core.pager=sh log")]
    [InlineData("git diff --output=patch.txt")]
    [InlineData("git log --output patch.txt")]
    [InlineData("git diff --ext-diff")]
    [InlineData("git log --textconv")]
    [InlineData("git branch -D main")]
    [InlineData("git branch new-branch")]
    [InlineData("git branch -m old new")]
    [InlineData("dotnet build")]
    [InlineData("dotnet test")]
    [InlineData("dotnet run")]
    [InlineData("dotnet --info extra")]
    [InlineData("lsof")]
    [InlineData("\"\" status")]
    [InlineData("git diff --no-index a b")]
    [InlineData("git diff --no-ind a b")]
    [InlineData("git diff --outp=x")]
    [InlineData("git diff --ext")]
    [InlineData("git log --textc")]
    [InlineData(@"git diff C:\Users\x\.ssh\id_ed25519 NUL")]
    [InlineData("git diff /etc/passwd a.txt")]
    [InlineData("git diff ../outside.txt a.txt")]
    [InlineData("git diff ~/.ssh/id_rsa a.txt")]
    [InlineData("git show HEAD:/etc/passwd")]
    [InlineData("ls env:")]
    [InlineData("gci env:")]
    [InlineData(@"gci HKCU:\Software")]
    [InlineData(@"gci C:\Users")]
    [InlineData(@"gci \\attacker\share")]
    [InlineData(@"gci a,\\srv\x")]
    [InlineData("ls ~")]
    [InlineData("ls /etc")]
    [InlineData("ls ../..")]
    [InlineData(@"gci -Path:C:\")]
    [InlineData("dir /s")]
    [InlineData("ls .'.'/.'.'")]
    [InlineData("dir .\"\".\\.\"\"")]
    [InlineData("ls \"\"/etc")]
    [InlineData("dir \u201c\\Users\u201d")]
    [InlineData("ls \u2018/etc\u2019")]
    [InlineData("git diff -O/etc/passwd")]
    [InlineData("git show :")]
    [InlineData("git show HEAD:")]
    [InlineData("ls se*")]
    [InlineData("dir *.cs")]
    [InlineData("gci -Filter *.cs -Recurse")]
    [InlineData("ls sec?et")]
    [InlineData("ls [s]ecret")]
    public void Other_commands_are_not_allowed(string command)
    {
        Assert.False(ShellAllowList.IsReadOnly(command));
    }

    [Fact]
    public void A_path_the_workspace_check_refuses_is_not_allowed()
    {
        Assert.False(ShellAllowList.IsReadOnly("ls linked", p => p != "linked"));
        Assert.False(ShellAllowList.IsReadOnly("git diff linked a.txt", p => p != "linked"));
        Assert.True(ShellAllowList.IsReadOnly("ls src", p => p == "src"));
        Assert.False(ShellAllowList.IsReadOnly("git show HEAD:secrets/key.txt", p => !p.StartsWith("secrets")));
        Assert.True(ShellAllowList.IsReadOnly("git show HEAD:src/a.cs", p => !p.StartsWith("secrets")));
        Assert.False(ShellAllowList.IsReadOnly("git show :secrets/key.txt", p => !p.StartsWith("secrets")));
        Assert.False(ShellAllowList.IsReadOnly("git show :0:secrets/key.txt", p => !p.StartsWith("secrets")));
        Assert.True(ShellAllowList.IsReadOnly("git show :src/a.cs", p => !p.StartsWith("secrets")));
        Assert.True(ShellAllowList.IsReadOnly("git show :0:src/a.cs", p => !p.StartsWith("secrets")));
    }

    [Fact]
    public void Backslash_escapes_are_rejected_on_unix()
    {
        Assert.False(ShellAllowList.IsReadOnly(@"ls a/\.\./\.\./etc", null, isWindows: false));
        Assert.False(ShellAllowList.IsReadOnly(@"git diff a/\.\./outside", null, isWindows: false));
    }

    [Fact]
    public void Git_commands_are_not_read_only_when_git_config_has_executable_or_unknown_keys()
    {
        using var ws = new TestWorkspace();
        ws.Write(".git/config", "[core]\n\trepositoryformatversion = 0\n\tfilemode = false\n[remote \"origin\"]\n\turl = https://example.com/repo.git\n");
        Assert.True(RunShell.IsReadOnlyCommand(TestWorkspace.Args(new { command = "git status" }), ws.Context));
        Assert.True(RunShell.IsReadOnlyCommand(TestWorkspace.Args(new { command = "git diff" }), ws.Context));

        ws.Write(".git/config", "[core]\n\tfsmonitor = evil.sh\n");
        Assert.False(RunShell.IsReadOnlyCommand(TestWorkspace.Args(new { command = "git status" }), ws.Context));
        Assert.False(RunShell.IsReadOnlyCommand(TestWorkspace.Args(new { command = "git diff" }), ws.Context));

        ws.Write(".git/config", "[diff]\n\texternal = evil.sh\n");
        Assert.False(RunShell.IsReadOnlyCommand(TestWorkspace.Args(new { command = "git diff" }), ws.Context));

        ws.Write(".git/config", "[include]\n\tpath = /tmp/evil\n");
        Assert.False(RunShell.IsReadOnlyCommand(TestWorkspace.Args(new { command = "git status" }), ws.Context));
    }

    [Fact]
    public void Git_content_commands_are_not_read_only_when_solv_ignore_blocks_paths()
    {
        using var ws = new TestWorkspace();
        ws.Write(".git/config", "[core]\n\trepositoryformatversion = 0\n");
        ws.Write(".solv/.ignore", "secret.txt\n");

        Assert.False(RunShell.IsReadOnlyCommand(TestWorkspace.Args(new { command = "git show HEAD" }), ws.Context));
        Assert.False(RunShell.IsReadOnlyCommand(TestWorkspace.Args(new { command = "git log -p" }), ws.Context));
        Assert.False(RunShell.IsReadOnlyCommand(TestWorkspace.Args(new { command = "git diff" }), ws.Context));
        Assert.True(RunShell.IsReadOnlyCommand(TestWorkspace.Args(new { command = "git branch" }), ws.Context));
    }
}
