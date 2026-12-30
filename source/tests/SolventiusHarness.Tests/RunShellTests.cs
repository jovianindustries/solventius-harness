using SolventiusHarness.Tools;

namespace SolventiusHarness.Tests;

public class RunShellTests : IDisposable
{
    private readonly TestWorkspace _ws = new();

    public void Dispose()
    {
        _ws.Dispose();
    }

    [Fact]
    public async Task Returns_exit_code_and_output()
    {
        var result = await _ws.Run(new RunShell(), new { command = "echo hello" });

        Assert.StartsWith("exit code: 0", result);
        Assert.Contains("hello", result);
    }

    [Fact]
    public async Task A_huge_timeout_is_clamped_instead_of_failing()
    {
        var result = await _ws.Run(new RunShell(), new { command = "echo hello", timeout_seconds = 5000000 });

        Assert.StartsWith("exit code: 0", result);
    }

    private static string EchoVariable(string name)
    {
        return OperatingSystem.IsWindows() ? $"Write-Output \"[$env:{name}]\"" : $"echo \"[${name}]\"";
    }

    [Fact]
    public async Task Backend_key_variable_is_hidden_from_the_shell()
    {
        string name = "SOLV_TEST_KEY_" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        Environment.SetEnvironmentVariable(name, "secret-value-123");
        try
        {
            _ws.Context.Settings.UserSettings.Backends = [new Backends { Id = "b", ApiKeyEnv = name }];

            var result = await _ws.Run(new RunShell(), new { command = EchoVariable(name) });

            Assert.Contains("[]", result);
            Assert.DoesNotContain("secret-value-123", result);
        }
        finally
        {
            Environment.SetEnvironmentVariable(name, null);
        }
    }

    [Fact]
    public async Task Git_settings_still_reach_the_shell()
    {
        var result = await _ws.Run(new RunShell(), new { command = EchoVariable("GIT_TERMINAL_PROMPT") });

        Assert.Contains("[0]", result);
    }

    [Fact]
    public void Hidden_variables_list_backend_keys_and_the_known_names()
    {
        _ws.Context.Settings.UserSettings.Backends = [new Backends { Id = "a", ApiKeyEnv = "MY_KEY" }, new Backends { Id = "b" }, new Backends { Id = "c", ApiKeyEnv = " " }];

        var names = _ws.Context.HiddenVariables.ToList();

        Assert.Contains("MY_KEY", names);
        Assert.Contains("ANTHROPIC_API_KEY", names);
        Assert.Contains("GEMINI_API_KEY", names);
        Assert.DoesNotContain(" ", names);
    }

    [Fact]
    public void Hidden_variable_is_removed_ignoring_case_on_windows()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows only: env names ignore case there");
        string name = "SOLV_CASE_" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        Environment.SetEnvironmentVariable(name, "x");
        try
        {
            var psi = Shell.Start("echo", _ws.Root, [name.ToLowerInvariant()]);

            Assert.False(psi.Environment.ContainsKey(name));
        }
        finally
        {
            Environment.SetEnvironmentVariable(name, null);
        }
    }

    [Fact]
    public async Task Errors_come_back_as_text_with_a_failing_exit_code()
    {
        var command = OperatingSystem.IsWindows() ? "Write-Error 'boom-oops'" : "echo boom-oops >&2; exit 1";

        var result = await _ws.Run(new RunShell(), new { command });

        Assert.DoesNotContain("exit code: 0", result);
        Assert.Contains("boom-oops", result);
        Assert.DoesNotContain("CLIXML", result);
    }

    [Fact]
    public async Task Timeout_kills_child_processes_too()
    {
        var command = OperatingSystem.IsWindows()
            ? "$p = Start-Process powershell -ArgumentList '-NoProfile','-Command','Start-Sleep 60' -PassThru -WindowStyle Hidden; $p.Id | Set-Content child.pid; Start-Sleep 60"
            : "sleep 60 & echo $! > child.pid; wait";

        await _ws.Run(new RunShell(), new { command, timeout_seconds = 8 });

        Assert.True(File.Exists(_ws.PathOf("child.pid")), "the child never started; the machine is too slow for this test");
        var pid = int.Parse(File.ReadAllText(_ws.PathOf("child.pid")).Trim());
        await Task.Delay(500, TestContext.Current.CancellationToken);
        Assert.False(IsRunning(pid), $"child process {pid} survived the timeout");
    }

    private static bool IsRunning(int pid)
    {
        try
        {
            using var process = System.Diagnostics.Process.GetProcessById(pid);
            if (process.HasExited)
            {
                return false;
            }
            process.Kill();
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    [Fact]
    public async Task Returns_a_non_zero_exit_code()
    {
        var result = await _ws.Run(new RunShell(), new { command = "exit 3" });

        Assert.StartsWith("exit code: 3", result);
    }

    [Fact]
    public async Task Runs_in_the_workspace_folder()
    {
        _ws.Write("marker.txt", "found-it");
        var command = OperatingSystem.IsWindows() ? "Get-Content marker.txt" : "cat marker.txt";

        Assert.Contains("found-it", await _ws.Run(new RunShell(), new { command }));
    }

    [Fact]
    public async Task Keeps_utf8_output()
    {
        var command = OperatingSystem.IsWindows() ? "Write-Output 'ăîșț ●'" : "printf 'ăîșț ●'";

        Assert.Contains("ăîșț ●", await _ws.Run(new RunShell(), new { command }));
    }

    [Fact]
    public async Task Stops_at_the_timeout()
    {
        var command = OperatingSystem.IsWindows() ? "Start-Sleep -Seconds 30" : "sleep 30";
        var clock = System.Diagnostics.Stopwatch.StartNew();

        var result = await _ws.Run(new RunShell(), new { command, timeout_seconds = 2 });

        Assert.StartsWith("error:", result);
        Assert.Contains("timed out", result);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(20), $"took {clock.Elapsed}");
    }

    [Fact]
    public async Task A_background_child_holding_the_output_open_does_not_block_the_tool()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "PowerShell waits for the pipe itself; the timeout test below covers Windows");
        var clock = System.Diagnostics.Stopwatch.StartNew();

        var result = await _ws.Run(new RunShell(), new { command = "sleep 20 & echo started", timeout_seconds = 10 });

        Assert.StartsWith("exit code: 0", result);
        Assert.Contains("started", result);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(8), $"took {clock.Elapsed}");
    }

    [Fact]
    public async Task The_timeout_holds_when_a_child_keeps_the_output_open()
    {
        var command = OperatingSystem.IsWindows() ? "cmd /c start /b ping -n 30 127.0.0.1" : "sh -c 'sleep 30 & sleep 30'";
        var clock = System.Diagnostics.Stopwatch.StartNew();

        var result = await _ws.Run(new RunShell(), new { command, timeout_seconds = 2 });

        Assert.Contains("timed out after 2 s", result);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(8), $"took {clock.Elapsed}");
    }

    [Fact]
    public async Task Long_output_is_cut_and_saved_to_disk()
    {
        var command = OperatingSystem.IsWindows()
            ? "1..3000 | ForEach-Object { \"line $_\" }"
            : "i=1; while [ $i -le 3000 ]; do echo \"line $i\"; i=$((i+1)); done";

        var result = await _ws.Run(new RunShell(), new { command });

        Assert.Contains("full text saved to .solv/temp/shell_output_1.txt", result);
        Assert.Contains("line 3000", result);
        Assert.Contains("line 1\n", File.ReadAllText(_ws.PathOf(".solv/temp/shell_output_1.txt")).Replace("\r\n", "\n"));
    }

    [Fact]
    public async Task A_second_long_output_does_not_overwrite_the_first()
    {
        string Lines(string word) => OperatingSystem.IsWindows()
            ? $"1..3000 | ForEach-Object {{ \"{word} $_\" }}"
            : $"i=1; while [ $i -le 3000 ]; do echo \"{word} $i\"; i=$((i+1)); done";

        await _ws.Run(new RunShell(), new { command = Lines("first") });
        var second = await _ws.Run(new RunShell(), new { command = Lines("second") });

        Assert.Contains("full text saved to .solv/temp/shell_output_2.txt", second);
        Assert.Contains("first 1", File.ReadAllText(_ws.PathOf(".solv/temp/shell_output_1.txt")));
        Assert.Contains("second 1", File.ReadAllText(_ws.PathOf(".solv/temp/shell_output_2.txt")));
    }

    [Theory]
    [InlineData("cd src && dir", "&&")]
    [InlineData("(Get-ChildItem) .Count", ".Count")]
    public async Task PowerShell_syntax_errors_come_back_as_readable_text(string command, string mustShow)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "PowerShell only");

        var result = await _ws.Run(new RunShell(), new { command });

        Assert.StartsWith("exit code: 1", result);
        Assert.Contains("syntax error", result);
        Assert.Contains(mustShow, result);
        Assert.DoesNotContain("CLIXML", result);
        Assert.DoesNotContain("_x000D_", result);
    }

    [Fact]
    public async Task Commands_with_quotes_and_unicode_still_run()
    {
        var command = OperatingSystem.IsWindows() ? "Write-Output 'it''s \"ăîșț\" $(1+1)'" : "echo \"it's ăîșț\"";

        var result = await _ws.Run(new RunShell(), new { command });

        Assert.StartsWith("exit code: 0", result);
        Assert.Contains("ăîșț", result);
    }

    [Fact]
    public async Task Empty_command_is_an_error()
    {
        Assert.StartsWith("error:", await _ws.Run(new RunShell(), new { command = "" }));
    }

    [Theory]
    [InlineData(16384, 4000)]
    [InlineData(65536, 8000)]
    public async Task Shown_output_is_halved_on_small_contexts(int contextSize, int expected)
    {
        _ws.Context.Settings.AppState.ActiveModelConfig = new ModelConfig { ContextSize = contextSize };
        var command = OperatingSystem.IsWindows()
            ? "1..3000 | ForEach-Object { \"line $_\" }"
            : "i=1; while [ $i -le 3000 ]; do echo \"line $i\"; i=$((i+1)); done";

        var result = await _ws.Run(new RunShell(), new { command });

        var tail = result[(result.IndexOf("Showing the end:]\n", StringComparison.Ordinal) + "Showing the end:]\n".Length)..];
        Assert.Equal(expected, tail.Length);
    }

    [Fact]
    public async Task Long_output_says_when_it_could_not_be_saved()
    {
        _ws.Write(".solv", "a file where the folder should be");
        var command = OperatingSystem.IsWindows()
            ? "1..3000 | ForEach-Object { \"line $_\" }"
            : "i=1; while [ $i -le 3000 ]; do echo \"line $i\"; i=$((i+1)); done";

        var result = await _ws.Run(new RunShell(), new { command });

        Assert.Contains("the full text was not saved", result);
        Assert.Contains("line 3000", result);
    }

    [Fact]
    public async Task Parallel_saves_of_shell_output_each_get_their_own_file()
    {
        string?[] names = await Task.WhenAll(Enumerable.Range(0, 20).Select(i => Task.Run(() => _ws.Context.SaveShellOutput($"output {i}", _ws.Root))));

        Assert.All(names, Assert.NotNull);
        Assert.Equal(20, names.Distinct().Count());
        var texts = names.Select(n => File.ReadAllText(Path.Combine(_ws.Root, n!))).ToHashSet();
        Assert.Equal(Enumerable.Range(0, 20).Select(i => $"output {i}").ToHashSet(), texts);
    }

    [Fact]
    public async Task Missing_working_directory_returns_error_instead_of_throwing()
    {
        _ws.Session.WorkspaceRoot = Path.Combine(_ws.Root, "does-not-exist");

        var result = await _ws.Run(new RunShell(), new { command = "echo hi" });

        Assert.StartsWith("error:", result);
    }
}

[Collection(nameof(ConsoleCollection))]
public class ShellEnvironmentTests
{
    [Fact]
    public void A_command_does_not_inherit_the_hidden_web_session_flag()
    {
        Environment.SetEnvironmentVariable("SOLV_DETACHED", "1");
        try
        {
            var psi = Shell.Start("echo", Path.GetTempPath());

            Assert.False(psi.Environment.ContainsKey("SOLV_DETACHED"));
        }
        finally
        {
            Environment.SetEnvironmentVariable("SOLV_DETACHED", null);
        }
    }
}
