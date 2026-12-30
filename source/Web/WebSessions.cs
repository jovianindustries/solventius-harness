using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

using SolventiusHarness.Core;

namespace SolventiusHarness.Web;

public static class WebSessions
{
    public const string WebOnlyArgument = "--web-only";
    public const string ListArgument = "--list-sessions";
    public const string KillArgument = "--kill";
    public const string DetachedVariable = "SOLV_DETACHED";
    private static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan QuitTimeout = TimeSpan.FromSeconds(3);
    private const int ExitWaitMs = 5000;
    private const int LogTailLines = 20;
    private static PosixSignalRegistration? _hangUp;

    public static bool IsDetached => Environment.GetEnvironmentVariable(DetachedVariable) == "1";

    public static string ConfigFolder()
    {
        var sessionData = new SessionData();
        return Path.Combine(sessionData.AppFolder, sessionData.ConfigFolder);
    }

    public static string RegistryFolder(string configFolder)
    {
        return Path.Combine(configFolder, SessionRegistry.FolderName);
    }

    public static string LogPath(string configFolder, int pid)
    {
        return Path.Combine(configFolder, "temp", $"web-{pid}.log");
    }

    public static async Task<int?> RunEarlyAsync(string[] args)
    {
        var configFolder = ConfigFolder();
        if (IsDetached)
        {
            RedirectToLog(LogPath(configFolder, Environment.ProcessId));
            if (!OperatingSystem.IsWindows())
            {
                _hangUp = PosixSignalRegistration.Create(PosixSignal.SIGHUP, context => context.Cancel = true);
            }
            return null;
        }

        if (args.Contains(ListArgument))
        {
            Console.OutputEncoding = Encoding.UTF8;
            Console.WriteLine(List(configFolder));
            return 0;
        }

        var kill = Array.IndexOf(args, KillArgument);
        if (kill >= 0)
        {
            Console.OutputEncoding = Encoding.UTF8;
            if (kill + 1 >= args.Length || string.IsNullOrWhiteSpace(args[kill + 1]))
            {
                Console.WriteLine($"Give the session id to stop: solv {KillArgument} <id> (run solv {ListArgument} to see them).");
                return 1;
            }
            var (code, text) = await KillAsync(configFolder, args[kill + 1]);
            Console.WriteLine(text);
            return code;
        }

        if (args.Contains(WebOnlyArgument))
        {
            Console.OutputEncoding = Encoding.UTF8;
            return await StartHiddenAsync(configFolder, args);
        }
        return null;
    }

    public static string List(string configFolder)
    {
        var sessions = SessionRegistry.ReadLive(RegistryFolder(configFolder));
        if (sessions.Count == 0)
        {
            return "No running web sessions.";
        }

        var token = ReadToken(configFolder);
        var text = new StringBuilder("Running web sessions:\n");
        foreach (var session in sessions)
        {
            text.Append($"  {session.Id}  {(session.Hidden ? "hidden  " : "terminal")}  started {session.Started.ToLocalTime():yyyy-MM-dd HH:mm}  {session.Workspace}\n");
            text.Append($"         {Link(session, token)}\n");
        }
        text.Append($"Stop one with: solv {KillArgument} <id>");
        return text.ToString();
    }

    public static string Link(WebSession session, string? token)
    {
        return token is null ? session.Url : $"{session.Url}?t={token}";
    }

    public static string? ReadToken(string configFolder)
    {
        try
        {
            var path = Path.Combine(configFolder, WebModule.TokenFile);
            var token = File.Exists(path) ? File.ReadAllText(path).Trim() : "";
            return token.Length >= 32 ? token : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public static async Task<(int Code, string Text)> KillAsync(string configFolder, string id)
    {
        var folder = RegistryFolder(configFolder);
        var session = SessionRegistry.ReadLive(folder).FirstOrDefault(s => s.Id.Equals(id.Trim(), StringComparison.OrdinalIgnoreCase));
        if (session is null)
        {
            return (1, $"No running web session with id {id}. Run solv {ListArgument} to see them.");
        }

        await RequestQuitAsync(session, ReadToken(configFolder));
        Process process;
        try
        {
            process = Process.GetProcessById(session.Pid);
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException)
        {
            SessionRegistry.Delete(folder, session.Id);
            return (0, $"Stopped {session.Id} ({session.Workspace}).");
        }

        using (process)
        {
            var matches = SessionRegistry.MatchesProcess(session, process);
            if (matches == false)
            {
                SessionRegistry.Delete(folder, session.Id);
                return (0, $"Stopped {session.Id} ({session.Workspace}).");
            }
            if (matches is null)
            {
                return (1, $"Could not stop {session.Id}: could not verify process {session.Pid}.");
            }
            if (!IsSolvProcess(process))
            {
                SessionRegistry.Delete(folder, session.Id);
                return (1, $"Did not stop {session.Id}: process {session.Pid} is not solv. Removed the stale entry.");
            }
            if (process.WaitForExit(ExitWaitMs))
            {
                SessionRegistry.Delete(folder, session.Id);
                return (0, $"Stopped {session.Id} ({session.Workspace}).");
            }
            matches = SessionRegistry.MatchesProcess(session, process);
            if (matches == false)
            {
                SessionRegistry.Delete(folder, session.Id);
                return (0, $"Stopped {session.Id} ({session.Workspace}).");
            }
            if (matches is null)
            {
                return (1, $"Could not stop {session.Id}: could not verify process {session.Pid}.");
            }

            try
            {
                process.Kill(true);
                process.WaitForExit(ExitWaitMs);
            }
            catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
            {
                return (1, $"Could not stop {session.Id} ({session.Workspace}): {e.Message}");
            }
            SessionRegistry.Delete(folder, session.Id);
            return (0, $"Killed {session.Id} ({session.Workspace}): it did not answer.");
        }
    }

    public static bool IsThisMachine(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
        {
            return false;
        }
        if (uri.IsLoopback)
        {
            return true;
        }
        if (!System.Net.IPAddress.TryParse(uri.IdnHost, out var address))
        {
            return false;
        }
        try
        {
            if (System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()
                .SelectMany(n => n.GetIPProperties().UnicastAddresses)
                .Any(a => a.Address.Equals(address)))
            {
                return true;
            }
        }
        catch (System.Net.NetworkInformation.NetworkInformationException)
        {
        }
        try
        {
            return System.Net.Dns.GetHostAddresses(System.Net.Dns.GetHostName()).Contains(address);
        }
        catch (System.Net.Sockets.SocketException)
        {
            return false;
        }
    }

    public static Func<Process, bool> IsSolvProcess { get; set; } = IsSolv;

    private static bool IsSolv(Process process)
    {
        try
        {
            using var self = Process.GetCurrentProcess();
            return process.ProcessName.Equals(self.ProcessName, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception e) when (e is InvalidOperationException or NotSupportedException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    private static async Task RequestQuitAsync(WebSession session, string? token)
    {
        if (token is null || !IsThisMachine(session.Url))
        {
            return;
        }

        try
        {
            using var http = new HttpClient(new HttpClientHandler { UseCookies = false, AllowAutoRedirect = false }) { Timeout = QuitTimeout };
            using var request = new HttpRequestMessage(HttpMethod.Post, $"{session.Url}api/quit?t={Uri.EscapeDataString(token)}");
            using var response = await http.SendAsync(request);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or UriFormatException or InvalidOperationException)
        {
        }
    }

    public static List<string> ChildArguments(string[] args)
    {
        var child = args.Where(a => a != WebOnlyArgument).ToList();
        if (!child.Contains(WebModule.Argument))
        {
            child.Add(WebModule.Argument);
        }
        return child;
    }

    public static ProcessStartInfo ChildStartInfo(string[] args)
    {
        var path = Environment.ProcessPath ?? throw new InvalidOperationException("the path of this program is unknown");
        var start = new ProcessStartInfo(path)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = Directory.GetCurrentDirectory()
        };
        if (Path.GetFileNameWithoutExtension(path).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
        {
            start.ArgumentList.Add(Environment.GetCommandLineArgs()[0]);
        }
        foreach (var arg in ChildArguments(args))
        {
            start.ArgumentList.Add(arg);
        }
        start.Environment[DetachedVariable] = "1";
        foreach (var name in start.Environment.Keys.Where(k => k.StartsWith("HERDR_", StringComparison.OrdinalIgnoreCase)).ToList())
        {
            start.Environment.Remove(name);
        }
        return start;
    }

    private static async Task<int> StartHiddenAsync(string configFolder, string[] args)
    {
        DeleteOldLogs(configFolder);
        Process? child;
        try
        {
            child = Process.Start(ChildStartInfo(args));
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or PlatformNotSupportedException)
        {
            Console.WriteLine($"Could not start the hidden session: {e.Message}");
            return 1;
        }
        if (child is null)
        {
            Console.WriteLine("Could not start the hidden session.");
            return 1;
        }

        using (child)
        {
            child.StandardInput.Close();
            child.StandardOutput.Close();
            child.StandardError.Close();

            var folder = RegistryFolder(configFolder);
            var deadline = DateTime.UtcNow + StartTimeout;
            Console.WriteLine("Starting a hidden web session...");
            while (DateTime.UtcNow < deadline)
            {
                if (child.HasExited)
                {
                    var log = LogPath(configFolder, child.Id);
                    Console.WriteLine($"The hidden session stopped while starting (exit code {child.ExitCode}).");
                    Console.WriteLine(LogTail(log));
                    TryDelete(log);
                    return 1;
                }

                var session = SessionRegistry.ReadLive(folder).FirstOrDefault(s => s.Pid == child.Id);
                if (session != null)
                {
                    var link = Link(session, ReadToken(configFolder));
                    var opened = Browser.TryOpen(link);
                    Console.WriteLine($"Session {session.Id} runs in the background: {session.Workspace}");
                    Console.WriteLine(opened ? $"Opened {link}" : $"Open {link}");
                    Console.WriteLine($"Stop it with the Quit button in the page, or: solv {KillArgument} {session.Id}");
                    return 0;
                }
                await Task.Delay(PollInterval);
            }
            Console.WriteLine($"Still starting. Run solv {ListArgument} in a moment.");
            return 0;
        }
    }

    private static TextWriter? _startLog;
    private static string? _startLogPath;

    public static void CloseStartLog()
    {
        if (_startLog is not { } writer)
        {
            return;
        }
        Console.SetOut(TextWriter.Null);
        Console.SetError(TextWriter.Null);
        writer.Dispose();
        _startLog = null;
        TryDelete(_startLogPath!);
    }

    private static void RedirectToLog(string path)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var writer = TextWriter.Synchronized(new StreamWriter(OwnerOnly.Create(path), new UTF8Encoding(false)) { AutoFlush = true });
            Console.SetOut(writer);
            Console.SetError(writer);
            _startLog = writer;
            _startLogPath = path;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Console.SetOut(TextWriter.Null);
            Console.SetError(TextWriter.Null);
        }
        Console.SetIn(TextReader.Null);
    }

    public static string LogTail(string path)
    {
        try
        {
            var lines = File.ReadAllLines(path).Where(l => l.Trim().Length > 0).ToList();
            return lines.Count == 0 ? "(the log is empty)" : string.Join("\n", lines.TakeLast(LogTailLines));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return "(no log)";
        }
    }

    private static void DeleteOldLogs(string configFolder)
    {
        var folder = Path.GetDirectoryName(LogPath(configFolder, 0))!;
        if (!Directory.Exists(folder))
        {
            return;
        }

        foreach (var path in Directory.GetFiles(folder, "web-*.log"))
        {
            var name = Path.GetFileNameWithoutExtension(path);
            if (int.TryParse(name["web-".Length..], out var pid) && !IsRunning(pid))
            {
                TryDelete(path);
            }
        }
    }

    private static bool IsRunning(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException)
        {
            return false;
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    public static Task SelfTestAsync()
    {
        var start = ChildStartInfo([]);
        if (!File.Exists(start.FileName))
        {
            throw new InvalidOperationException($"the program path {start.FileName} does not exist");
        }
        if (!start.ArgumentList.Contains(WebModule.Argument) || start.Environment[DetachedVariable] != "1")
        {
            throw new InvalidOperationException("the hidden session would start without --web");
        }
        return Task.CompletedTask;
    }
}
