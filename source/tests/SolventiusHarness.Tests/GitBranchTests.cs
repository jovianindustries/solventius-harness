using SolventiusHarness.Core;

namespace SolventiusHarness.Tests;

public sealed class GitBranchTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "solv-git-" + Guid.NewGuid().ToString("N"));
    private DateTime _now = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    public GitBranchTests()
    {
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, true);
        }
        catch (IOException)
        {
        }
    }

    private string Repo(string head)
    {
        Directory.CreateDirectory(Path.Combine(_root, ".git"));
        File.WriteAllText(Path.Combine(_root, ".git", "HEAD"), head);
        return _root;
    }

    [Theory]
    [InlineData("ref: refs/heads/main\n", "main")]
    [InlineData("ref: refs/heads/feature/ui-polish", "feature/ui-polish")]
    [InlineData("0123456789abcdef0123456789abcdef01234567\n", "0123456")]
    [InlineData("ref: refs/remotes/origin/x", "refs/remotes/origin/x")]
    [InlineData("garbage", null)]
    [InlineData("", null)]
    public void Read_parses_head(string head, string? expected)
    {
        Assert.Equal(expected, GitBranch.Read(head));
    }

    [Fact]
    public void Normal_repo_gives_the_branch()
    {
        Assert.Equal("main", new GitBranch().For(Repo("ref: refs/heads/main")));
    }

    [Fact]
    public void A_subfolder_finds_the_parent_git()
    {
        Repo("ref: refs/heads/dev");
        var sub = Directory.CreateDirectory(Path.Combine(_root, "src", "core")).FullName;

        Assert.Equal("dev", new GitBranch().For(sub));
    }

    [Fact]
    public void A_worktree_git_file_is_followed()
    {
        var gitDir = Directory.CreateDirectory(Path.Combine(_root, "main-repo", ".git", "worktrees", "wt")).FullName;
        File.WriteAllText(Path.Combine(gitDir, "HEAD"), "ref: refs/heads/wt-branch\n");
        var worktree = Directory.CreateDirectory(Path.Combine(_root, "wt")).FullName;
        File.WriteAllText(Path.Combine(worktree, ".git"), "gitdir: ../main-repo/.git/worktrees/wt\n");

        Assert.Equal("wt-branch", new GitBranch().For(worktree));
    }

    [Fact]
    public void No_repo_gives_null()
    {
        var dir = Directory.CreateDirectory(Path.Combine(_root, "plain")).FullName;
        Assert.Null(GitBranch.FindHead(dir) is { } head && head.StartsWith(_root, StringComparison.OrdinalIgnoreCase) ? head : null);
        Assert.Null(new GitBranch().For(null));
        Assert.Null(new GitBranch().For(""));
    }

    [Fact]
    public void A_branch_switch_shows_after_the_check_interval()
    {
        var repo = Repo("ref: refs/heads/main");
        var branch = new GitBranch(() => _now);
        Assert.Equal("main", branch.For(repo));

        File.WriteAllText(Path.Combine(_root, ".git", "HEAD"), "ref: refs/heads/other");
        File.SetLastWriteTimeUtc(Path.Combine(_root, ".git", "HEAD"), DateTime.UtcNow.AddMinutes(1));
        Assert.Equal("main", branch.For(repo));

        _now = _now.AddSeconds(2);
        Assert.Equal("other", branch.For(repo));
    }
}
