namespace SolventiusHarness.Tests;

public class SelfTestTests
{
    [Fact]
    public async Task Every_selftest_check_passes_on_this_machine()
    {
        var (failed, report) = await SelfTest.RunAsync();

        Assert.True(failed == 0, report);
    }

    [Fact]
    public async Task Report_starts_with_the_environment_and_ends_with_the_count()
    {
        var (_, report) = await SelfTest.RunAsync();
        var lines = report.Split('\n');

        Assert.StartsWith("SolventiusHarness ", lines[0]);
        Assert.Matches(@"^\d+/\d+ passed", lines[^1]);
        Assert.DoesNotContain(lines, l => l.StartsWith("FAIL"));
    }

    [Fact]
    public async Task Selftest_leaves_no_temp_folders_behind()
    {
        var before = TempFolders();

        await SelfTest.RunAsync();

        var deadline = DateTime.UtcNow.AddSeconds(30);
        var left = TempFolders().Except(before).ToList();
        while (left.Count > 0 && DateTime.UtcNow < deadline)
        {
            await Task.Delay(200, TestContext.Current.CancellationToken);
            left = TempFolders().Except(before).ToList();
        }

        Assert.Empty(left);
    }

    private static string[] TempFolders()
    {
        return Directory.GetDirectories(Path.GetTempPath(), "harness-selftest-*");
    }
}
