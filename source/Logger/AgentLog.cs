using System.Text;

using SolventiusHarness.Tools;

namespace SolventiusHarness.Logger;

public sealed class AgentLog : IDisposable
{
    public const string Extension = ".agent.log";

    private readonly Lock _lock = new();
    private StreamWriter? _writer;

    private AgentLog(string path, StreamWriter writer)
    {
        Path = path;
        _writer = writer;
    }

    public string Path { get; }

    public static string FolderIn(string configFolder)
    {
        return System.IO.Path.Combine(configFolder, "logs", "agents");
    }

    public static AgentLog? Open(string folder, string sessionId, int number, string description, DateTime now)
    {
        string safeId = Logger.SafeSessionId(sessionId);
        string stem = $"{now:yyyyMMdd-HHmmss}-{safeId}-agent-{number}";
        try
        {
            Directory.CreateDirectory(folder);
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.ReadWrite | FileShare.Delete };
            if (!OperatingSystem.IsWindows())
            {
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            }
            for (int attempt = 1; attempt <= 100; attempt++)
            {
                string name = attempt == 1 ? $"{stem}{Extension}" : $"{stem}-{attempt}{Extension}";
                string path = System.IO.Path.Combine(folder, name);
                if (ToolContext.IsLink(path))
                {
                    continue;
                }
                try
                {
                    var writer = new StreamWriter(path, new UTF8Encoding(false), options) { AutoFlush = true, NewLine = "\n" };
                    var log = new AgentLog(path, writer);
                    log.Write($"sub-agent #{number}", description);
                    return log;
                }
                catch (IOException) when (File.Exists(path) || ToolContext.IsLink(path))
                {
                }
            }
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    public void Write(string kind, string text)
    {
        lock (_lock)
        {
            try
            {
                _writer?.WriteLine($"[{DateTime.Now:HH:mm:ss}] {kind}\n{Logger.HideTokens(text)}\n");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ObjectDisposedException)
            {
                DisposeWriter(ref _writer);
            }
        }
    }

    private static void DisposeWriter(ref StreamWriter? writer)
    {
        var old = writer;
        writer = null;
        try
        {
            old?.Dispose();
        }
        catch
        {
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _writer?.Dispose();
            _writer = null;
        }
    }

    public static void Delete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    public static void RemoveOlderThan(string folder, int days, DateTime? nowUtc = null)
    {
        if (days <= 0 || !Directory.Exists(folder))
        {
            return;
        }
        var cutoff = (nowUtc ?? DateTime.UtcNow) - TimeSpan.FromDays(days);
        try
        {
            foreach (string file in Directory.GetFiles(folder, "*" + Extension).Where(f => File.GetLastWriteTimeUtc(f) < cutoff))
            {
                RemoveIfClosed(file);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static void RemoveIfClosed(string file)
    {
        try
        {
            using (new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
            }
            File.Delete(file);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }
}
