using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

using SolventiusHarness.Core;
using SolventiusHarness.UI;

using static System.Runtime.InteropServices.JavaScript.JSType;

using Error = SolventiusHarness.Core.Error;

namespace SolventiusHarness.Logger;

public class Logger : ILogger, IDisposable
{
    public const string LogExtension = ".log";
    public const string TranscriptExtension = ".transcript.txt";

    private static readonly Regex UrlToken = new(@"([?&]t=)[^\s&#""'<>)]+");

    private readonly Lock _lock = new();
    private StreamWriter? _log;
    private StreamWriter? _transcript;

    public bool IsLogEnabled { get; set; } = false;
    public Func<DateTime> Clock { get; set; } = () => DateTime.Now;

    public string? Open(string folder, string sessionId)
    {
        string name = $"session-{Clock():yyyyMMdd-HHmmss}-{SafeSessionId(sessionId)}";
        string logPath = Path.Combine(folder, name + LogExtension);
        StreamWriter? log = null;
        try
        {
            Directory.CreateDirectory(folder);
            log = OpenFile(logPath);
            var transcript = OpenFile(Path.Combine(folder, name + TranscriptExtension));
            lock (_lock)
            {
                DisposeWriter(ref _log);
                DisposeWriter(ref _transcript);
                _log = log;
                _transcript = transcript;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            if (log != null)
            {
                log.Dispose();
                RemoveIfClosed(logPath);
            }
            return e.Message;
        }

        string about = $"Solventius Harness {AppVersion.Text} on {RuntimeInformation.OSDescription} ({RuntimeInformation.OSArchitecture})";
        LogInfo(about);
        LogTranscript("harness", about);
        return null;
    }

    internal static string SafeSessionId(string? sessionId)
    {
        var chars = (sessionId ?? "").Where(char.IsAsciiLetterOrDigit).Take(8).ToArray();
        return chars.Length > 0 ? new string(chars) : "session";
    }

    public void LogError(Error e)
    {
        WriteLog("ERROR", e.Message);
    }

    public void LogError(string s)
    {
        WriteLog("ERROR", s);
    }

    public void LogException(Exception e)
    {
        WriteLog("ERROR", e.ToString());
    }

    public void LogInfo(Info i)
    {
        WriteLog("INFO", i.Message);
    }

    public void LogInfo(string s)
    {
        WriteLog("INFO", s);
    }

    public void LogWarning(Warning w)
    {
        WriteLog("WARN", w.Message);
    }

    public void LogWarning(string s)
    {
        WriteLog("WARN", s);
    }

    public void LogTranscript(string kind, string text)
    {
        if (!IsLogEnabled)
        {
            return;
        }

        lock (_lock)
        {
            Write(ref _transcript, $"[{DateTime.Now:HH:mm:ss}] {kind}\n{HideTokens(text)}\n");
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _log?.Dispose();
            _transcript?.Dispose();
            _log = null;
            _transcript = null;
        }
    }

    private void WriteLog(string level, string text)
    {
        if (!IsLogEnabled)
        {
            return;
        }

        lock (_lock)
        {
            Write(ref _log, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {level} {HideTokens(text)}");
        }
    }

    private static void Write(ref StreamWriter? writer, string line)
    {
        try
        {
            writer?.WriteLine(line);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ObjectDisposedException)
        {
            DisposeWriter(ref writer);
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

    private static StreamWriter OpenFile(string path)
    {
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.Read };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }
        return new StreamWriter(path, new UTF8Encoding(false), options) { AutoFlush = true, NewLine = "\n" };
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
            var old = Directory.GetFiles(folder, "session-*" + LogExtension)
                .Concat(Directory.GetFiles(folder, "session-*" + TranscriptExtension))
                .Where(file => File.GetLastWriteTimeUtc(file) < cutoff);
            foreach (string file in old)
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

    internal static string HideTokens(string? text)
    {
        return Secrets.Hide(UrlToken.Replace(text ?? "", "$1[hidden]"));
    }
}
