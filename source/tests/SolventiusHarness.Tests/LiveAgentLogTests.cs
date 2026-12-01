using SolventiusHarness.Backend;
using SolventiusHarness.Core;
using SolventiusHarness.Logger;
using SolventiusHarness.UI;
using SolventiusHarness.UI.LineEditor;

namespace SolventiusHarness.Tests;

[Collection(nameof(SecretsCollection))]
public sealed class AgentLogTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "harness-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        Secrets.Clear();
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, true);
        }
    }

    private static string ReadShared(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    [Fact]
    public void Open_creates_a_file_per_agent_in_the_folder_with_its_title()
    {
        using var log = AgentLog.Open(_folder, "abcdef1234567890", 3, "sub-agent #3 (find X)", new DateTime(2026, 11, 19, 10, 20, 30))!;

        Assert.Equal(Path.Combine(_folder, "20261119-102030-abcdef12-agent-3" + AgentLog.Extension), log.Path);
        Assert.Contains("sub-agent #3\nsub-agent #3 (find X)", ReadShared(log.Path));
    }

    [Fact]
    public void Writes_are_readable_at_once_while_the_file_is_open()
    {
        using var log = AgentLog.Open(_folder, "s", 1, "t", DateTime.Now)!;

        log.Write("tool call read_file", "{\"path\":\"a.txt\"}");

        Assert.Contains("tool call read_file\n{\"path\":\"a.txt\"}", ReadShared(log.Path));
    }

    [Fact]
    public void Writes_hide_known_secrets()
    {
        Secrets.Add("sk-live-very-secret-value");
        using var log = AgentLog.Open(_folder, "s", 1, "t", DateTime.Now)!;

        log.Write("tool result run_shell", "key=sk-live-very-secret-value");

        Assert.DoesNotContain("sk-live-very-secret-value", ReadShared(log.Path));
    }

    [Fact]
    public void Write_after_dispose_does_nothing()
    {
        var log = AgentLog.Open(_folder, "s", 1, "t", DateTime.Now)!;
        log.Dispose();

        log.Write("info", "late");

        Assert.DoesNotContain("late", ReadShared(log.Path));
    }

    [Fact]
    public void Delete_removes_the_file_even_while_it_is_open()
    {
        using var log = AgentLog.Open(_folder, "s", 1, "t", DateTime.Now)!;

        AgentLog.Delete(log.Path);

        Assert.False(File.Exists(log.Path));
    }

    [Fact]
    public void Delete_of_a_missing_file_does_not_throw()
    {
        AgentLog.Delete(Path.Combine(_folder, "missing" + AgentLog.Extension));
    }

    [Fact]
    public void Open_returns_null_when_the_folder_cannot_be_made()
    {
        Directory.CreateDirectory(_folder);
        string file = Path.Combine(_folder, "a-file");
        File.WriteAllText(file, "");

        Assert.Null(AgentLog.Open(Path.Combine(file, "sub"), "s", 1, "t", DateTime.Now));
    }

    [Fact]
    public void Remove_older_than_deletes_only_old_agent_logs()
    {
        Directory.CreateDirectory(_folder);
        string old = Path.Combine(_folder, "old" + AgentLog.Extension);
        string fresh = Path.Combine(_folder, "fresh" + AgentLog.Extension);
        string other = Path.Combine(_folder, "other.txt");
        foreach (string file in new[] { old, fresh, other })
        {
            File.WriteAllText(file, "x");
        }
        File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddDays(-10));
        File.SetLastWriteTimeUtc(other, DateTime.UtcNow.AddDays(-10));

        AgentLog.RemoveOlderThan(_folder, 5);

        Assert.False(File.Exists(old));
        Assert.True(File.Exists(fresh));
        Assert.True(File.Exists(other));
    }

    [Fact]
    public void Folder_is_logs_agents_in_the_config_folder()
    {
        Assert.Equal(Path.Combine("c", ".solv", "logs", "agents"), AgentLog.FolderIn(Path.Combine("c", ".solv")));
    }

    [Fact]
    public void Background_ui_writes_tool_calls_results_and_messages_to_the_live_log()
    {
        using var log = AgentLog.Open(_folder, "s", 1, "t", DateTime.Now)!;
        var ui = new BackgroundUi(new Logger.Logger(), "sub-agent #1 (t)", log);

        ui.ShowToolCall("t › grep", "{\"pattern\":\"X\"}");
        ui.ShowToolResult("t › grep", "a.cs:1: X", ResultView.Summary);
        ui.ShowInfo("an info");
        ui.ShowWarning("a warning");
        ui.ShowError("an error");

        string text = ReadShared(log.Path);
        Assert.Contains("tool call t › grep\n{\"pattern\":\"X\"}", text);
        Assert.Contains("tool result t › grep\na.cs:1: X", text);
        Assert.Contains("info\nan info", text);
        Assert.Contains("warning\na warning", text);
        Assert.Contains("error\nan error", text);
    }

    [Fact]
    public void Background_ui_without_a_live_log_still_works()
    {
        var ui = new BackgroundUi(new Logger.Logger(), "sub-agent #1 (t)");

        ui.ShowToolCall("grep", "{}");
        ui.ShowToolResult("grep", "x", ResultView.Summary);
    }

    [Fact]
    public void Cut_keeps_short_results_and_cuts_long_ones()
    {
        string shortText = string.Join('\n', Enumerable.Range(1, BackgroundUi.LiveResultLines));
        string longText = string.Join('\n', Enumerable.Range(1, BackgroundUi.LiveResultLines + 5));

        Assert.Equal(shortText, BackgroundUi.Cut(shortText));
        string cut = BackgroundUi.Cut(longText);
        Assert.EndsWith($"\n{BackgroundUi.LiveResultLines}\n… (5 more lines)", cut);
        Assert.DoesNotContain($"\n{BackgroundUi.LiveResultLines + 1}\n", cut);
    }
}

public class LogViewerTests
{
    [Fact]
    public void Windows_command_opens_powershell_in_a_new_window_following_the_file()
    {
        var start = LogViewer.WindowsCommand(@"C:\solv\.solv\logs\agents\it's.agent.log", "solv sub-agent #1");

        Assert.Equal("powershell.exe", start.FileName);
        Assert.True(start.UseShellExecute);
        Assert.Contains("-NoExit", start.Arguments);
        Assert.Contains(@"Get-Content -LiteralPath 'C:\solv\.solv\logs\agents\it''s.agent.log' -Wait -Tail 200", start.Arguments);
        Assert.Contains("WindowTitle = 'solv sub-agent #1'", start.Arguments);
    }

    [Fact]
    public void Mac_command_runs_tail_in_terminal()
    {
        var start = LogViewer.MacCommand("/Users/me/.solv/logs/agents/a b.agent.log");

        Assert.Equal("osascript", start.FileName);
        Assert.False(start.UseShellExecute);
        Assert.Equal("-e", start.ArgumentList[0]);
        Assert.Equal("tell application \"Terminal\" to do script \"tail -n 200 -f '/Users/me/.solv/logs/agents/a b.agent.log'\"", start.ArgumentList[1]);
        Assert.Equal("tell application \"Terminal\" to activate", start.ArgumentList[3]);
    }

    [Theory]
    [InlineData("x-terminal-emulator", "-e")]
    [InlineData("gnome-terminal", "--")]
    [InlineData("xfce4-terminal", "-x")]
    [InlineData("konsole", "-e")]
    [InlineData("xterm", "-e")]
    public void Linux_command_uses_the_first_terminal_found(string terminal, string flag)
    {
        var start = LogViewer.LinuxCommand("/home/me/a.agent.log", name => name == terminal)!;

        Assert.Equal(terminal, start.FileName);
        Assert.Equal([flag, "tail", "-n", "200", "-f", "/home/me/a.agent.log"], start.ArgumentList);
    }

    [Fact]
    public void Linux_command_prefers_the_system_default_terminal()
    {
        var start = LogViewer.LinuxCommand("/a.agent.log", _ => true)!;

        Assert.Equal("x-terminal-emulator", start.FileName);
    }

    [Fact]
    public void Linux_wezterm_and_kitty_get_their_own_arguments()
    {
        Assert.Equal(["start", "--", "tail", "-n", "200", "-f", "/a"], LogViewer.LinuxCommand("/a", n => n == "wezterm")!.ArgumentList);
        Assert.Equal(["tail", "-n", "200", "-f", "/a"], LogViewer.LinuxCommand("/a", n => n == "kitty")!.ArgumentList);
    }

    [Fact]
    public void Linux_without_a_known_terminal_gives_no_command()
    {
        Assert.Null(LogViewer.LinuxCommand("/a.agent.log", _ => false));
    }

    [Fact]
    public void Follow_command_names_the_file_for_this_system()
    {
        string command = LogViewer.FollowCommand("/x/a.agent.log");

        Assert.Contains("/x/a.agent.log", command);
        Assert.Contains(OperatingSystem.IsWindows() ? "Get-Content" : "tail -n 200 -f", command);
    }

    [Fact]
    public void PowerShell_quote_doubles_ascii_and_unicode_single_quotes()
    {
        Assert.Equal("a''b\u2018\u2018c\u2019\u2019d\u201A\u201Ae\u201B\u201Bf", LogViewer.PowerShellQuote("a'b\u2018c\u2019d\u201Ae\u201Bf"));
    }

    [Fact]
    public void Windows_command_escapes_double_quotes_in_the_script()
    {
        var start = LogViewer.WindowsCommand(@"C:\logs\a.agent.log", "say \"hi\"");

        Assert.Contains("say \\\"hi\\\"", start.Arguments);
        Assert.EndsWith("-Tail 200\"", start.Arguments);
    }
}

public class BackgroundAgentLogTests
{
    private readonly HarnessSettings _settings = new() { UserSettings = new UserSettings { ClassifierModel = "small" } };
    private readonly BackgroundAgents _agents;
    private readonly List<(string Path, string Title)> _opened = [];
    private bool _viewerWorks = true;

    public BackgroundAgentLogTests()
    {
        var classifier = new Classifier(new ModelCatalog(_settings), _settings.UserSettings, new SessionUsage(), new Logger.Logger());
        _agents = new BackgroundAgents(new FakeUi(), classifier, CancellationToken.None)
        {
            OpenViewer = (path, title) =>
            {
                _opened.Add((path, title));
                return _viewerWorks;
            }
        };
    }

    private static SubAgent Agent()
    {
        var target = new SubAgentTarget("m", new HttpClient(), new GenericBackend(), 8192, null);
        return new SubAgent("task", target, [], (_, _) => Task.FromResult("ok"), new FakeUi(), new SessionUsage());
    }

    private static Task<string> Never(CancellationToken _) => new TaskCompletionSource<string>().Task;

    [Fact]
    public void Open_log_opens_the_viewer_with_the_agents_file()
    {
        _agents.Start("find X", Agent(), false, Never, logPath: "/logs/a1.agent.log");

        Assert.True(_agents.TryOpenLog(1, out string message));

        Assert.Equal([("/logs/a1.agent.log", "solv sub-agent #1")], _opened);
        Assert.Equal("Opened the live log of sub-agent #1 in a new window.", message);
    }

    [Fact]
    public void Open_log_of_an_unknown_agent_says_so_and_opens_nothing()
    {
        Assert.False(_agents.TryOpenLog(4, out string message));

        Assert.Empty(_opened);
        Assert.Contains("Sub-agent #4 has no live log", message);
    }

    [Fact]
    public void Open_log_without_a_window_gives_the_follow_command()
    {
        _viewerWorks = false;
        _agents.Start("find X", Agent(), false, Never, logPath: "/logs/a1.agent.log");

        Assert.False(_agents.TryOpenLog(1, out string message));

        Assert.Contains("Could not open a new window", message);
        Assert.Contains(LogViewer.FollowCommand("/logs/a1.agent.log"), message);
    }

    [Fact]
    public async Task Log_of_a_finished_agent_can_still_be_opened()
    {
        _agents.Start("quick", Agent(), false, _ => Task.FromResult("done"), logPath: "/logs/q.agent.log");
        await _agents.WaitForResultAsync(TestContext.Current.CancellationToken);

        Assert.True(_agents.TryOpenLog(1, out _));
        Assert.Equal("/logs/q.agent.log", _opened.Single().Path);
    }

    [Fact]
    public void Agent_without_a_log_path_has_no_log()
    {
        _agents.Start("find X", Agent(), false, Never);

        Assert.False(_agents.TryOpenLog(1, out _));
        Assert.Equal("No sub-agent has a live log in this conversation.", _agents.DescribeLogs());
    }

    [Fact]
    public async Task Logs_list_keeps_finished_agents_and_clears_on_stop_all()
    {
        _agents.Start("quick", Agent(), false, _ => Task.FromResult("done"), logPath: "/logs/q.agent.log");
        _agents.Start("find X", Agent(), false, Never);
        await _agents.WaitForResultAsync(TestContext.Current.CancellationToken);

        Assert.Equal([(1, "quick", "/logs/q.agent.log")], _agents.Logs);

        _agents.StopAll();
        Assert.Empty(_agents.Logs);
    }

    [Fact]
    public void Describe_logs_lists_number_task_and_path()
    {
        _agents.Start("find X", Agent(), false, Never, logPath: "/logs/a1.agent.log");
        _agents.Start("sum tests", Agent(), false, Never, logPath: "/logs/a2.agent.log");

        string text = _agents.DescribeLogs();

        Assert.Contains("1. find X: /logs/a1.agent.log", text);
        Assert.Contains("2. sum tests: /logs/a2.agent.log", text);
        Assert.Contains("/agent-log <number>", text);
    }

    [Fact]
    public void Stop_all_forgets_the_numbers_but_delete_logs_still_removes_the_files()
    {
        string folder = Path.Combine(Path.GetTempPath(), "harness-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        string file = Path.Combine(folder, "a1" + AgentLog.Extension);
        File.WriteAllText(file, "x");
        _agents.Start("find X", Agent(), false, Never, logPath: file);

        _agents.StopAll();

        Assert.False(_agents.TryOpenLog(1, out _));
        Assert.True(File.Exists(file));
        _agents.DeleteLogs();
        Assert.False(File.Exists(file));
        Directory.Delete(folder, true);
    }
}

public class AgentLogKeyTests
{
    [Theory]
    [InlineData(ConsoleKey.D1, '1', false, true, false, 1)]
    [InlineData(ConsoleKey.D9, '9', false, true, false, 9)]
    [InlineData(ConsoleKey.D3, '\0', false, true, false, 3)]
    [InlineData((ConsoleKey)0, '2', false, true, false, 2)]
    [InlineData(ConsoleKey.D1, '!', true, true, false, null)]
    [InlineData((ConsoleKey)0, '!', false, true, false, null)]
    [InlineData(ConsoleKey.D1, '1', false, false, false, null)]
    [InlineData(ConsoleKey.D1, '1', false, true, true, null)]
    [InlineData(ConsoleKey.D0, '0', false, true, false, null)]
    public void Log_key_reads_alt_digits_and_the_unix_form(ConsoleKey key, char c, bool shift, bool alt, bool ctrl, int? expected)
    {
        Assert.Equal(expected, LineEditor.OpenAgentLogKey(new ConsoleKeyInfo(c, key, shift, alt, ctrl)));
    }
}

public sealed class AgentLogEditorTests : IDisposable
{
    private readonly FakeTerminal _terminal = new() { Width = 80 };
    private readonly LineEditor _editor;
    private readonly List<int> _opened = [];
    private readonly List<int> _stopped = [];

    public AgentLogEditorTests()
    {
        _editor = new LineEditor(_terminal, new InputHistory(), () => new FooterStatus("green", [("Auto", "green")]))
        {
            OpenAgentLog = _opened.Add,
            StopAgent = _stopped.Add
        };
        _editor.Start(readKeys: false);
    }

    public void Dispose()
    {
        _editor.Dispose();
    }

    [Fact]
    public void Alt_digit_opens_that_agents_log_and_types_nothing()
    {
        _editor.SetAgents([("1 · a", "grey", true), ("2 · b", "grey", true)], [1, 2]);

        _editor.HandleKey(new ConsoleKeyInfo('2', ConsoleKey.D2, false, true, false));

        Assert.Equal([2], _opened);
        Assert.Empty(_stopped);
        Assert.Equal("", _editor.Text);
    }

    [Fact]
    public void Alt_digit_of_an_agent_not_in_the_panel_opens_nothing()
    {
        _editor.SetAgents([("1 · a", "grey", true)], [1]);

        _editor.HandleKey(new ConsoleKeyInfo('3', ConsoleKey.D3, false, true, false));

        Assert.Empty(_opened);
    }

    [Fact]
    public void Alt_digit_without_agents_opens_nothing()
    {
        _editor.HandleKey(new ConsoleKeyInfo('1', ConsoleKey.D1, false, true, false));

        Assert.Empty(_opened);
    }

    [Fact]
    public void Alt_shift_digit_still_stops_and_does_not_open_the_log()
    {
        _editor.SetAgents([("1 · a", "grey", true)], [1]);

        _editor.HandleKey(new ConsoleKeyInfo('!', ConsoleKey.D1, true, true, false));

        Assert.Equal([1], _stopped);
        Assert.Empty(_opened);
    }
}
