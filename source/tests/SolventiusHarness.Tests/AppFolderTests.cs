using SolventiusHarness.Core;

namespace SolventiusHarness.Tests;

public sealed class AppFolderTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "harness-appfolder-" + Guid.NewGuid().ToString("N"));

    public AppFolderTests()
    {
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, true);
        }
    }

    [Fact]
    public void Writable_exe_folder_is_chosen()
    {
        string exe = Path.Combine(_dir, "exe");
        Directory.CreateDirectory(exe);

        Assert.Equal(exe, AppFolder.Choose(exe, Path.Combine(_dir, "home")));
        Assert.True(Directory.Exists(Path.Combine(exe, ".solv")));
    }

    [Fact]
    public void Write_test_leaves_no_file_behind()
    {
        Assert.True(AppFolder.CanWrite(_dir));

        Assert.Empty(Directory.GetFiles(Path.Combine(_dir, ".solv")));
    }

    [Fact]
    public void Exe_folder_that_cannot_be_written_falls_back_to_home()
    {
        string exe = Path.Combine(_dir, "exe");
        File.WriteAllText(exe, "a file where the folder should be");
        string home = Path.Combine(_dir, "home");

        Assert.False(AppFolder.CanWrite(exe));
        Assert.Equal(home, AppFolder.Choose(exe, home));
    }

    [Fact]
    public void Solv_name_that_is_a_file_falls_back_to_home()
    {
        string exe = Path.Combine(_dir, "exe");
        Directory.CreateDirectory(exe);
        File.WriteAllText(Path.Combine(exe, ".solv"), "a file where the folder should be");
        string home = Path.Combine(_dir, "home");

        Assert.Equal(home, AppFolder.Choose(exe, home));
    }

    [Fact]
    public void No_home_folder_keeps_the_exe_folder()
    {
        string exe = Path.Combine(_dir, "exe");
        File.WriteAllText(exe, "a file where the folder should be");

        Assert.Equal(exe, AppFolder.Choose(exe, ""));
    }

    [Fact]
    public void Current_is_the_exe_folder_or_the_home_folder()
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        Assert.True(AppFolder.Current == AppContext.BaseDirectory || AppFolder.Current == home);
        Assert.Equal(AppFolder.Current, new SessionData().AppFolder);
    }

    [Fact]
    public void Credentials_live_next_to_the_settings()
    {
        Assert.Equal(Path.GetDirectoryName(SettingsFile.DefaultPath), Path.GetDirectoryName(Credentials.DefaultPath));
    }
}
