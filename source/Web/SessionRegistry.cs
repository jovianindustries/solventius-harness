using System.Buffers;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SolventiusHarness.Web;

public record WebSession(string Id, int Pid, DateTime Started, string Workspace, string Url, bool Hidden, long? BootTicks = null);

public static class SessionRegistry
{
    public const string FolderName = "sessions";
    public const string IdCharacters = "abcdefghjkmnpqrstuvwxyz23456789";
    public const int IdLength = 5;
    private static readonly TimeSpan StartTolerance = TimeSpan.FromSeconds(2);

    public static string NewId(string folder)
    {
        while (true)
        {
            var id = RandomNumberGenerator.GetString(IdCharacters, IdLength);
            if (!File.Exists(FilePath(folder, id)))
            {
                return id;
            }
        }
    }

    public static bool IsSafeId([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] string? id)
    {
        return !string.IsNullOrEmpty(id) && id.Length <= 64 && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');
    }

    public static string FilePath(string folder, string id)
    {
        return Path.Combine(folder, id + ".json");
    }

    public static DateTime CurrentStart()
    {
        using var process = Process.GetCurrentProcess();
        return process.StartTime.ToUniversalTime();
    }

    public static long? BootTicks(int pid)
    {
        if (!OperatingSystem.IsLinux())
        {
            return null;
        }
        try
        {
            var stat = File.ReadAllText($"/proc/{pid}/stat");
            var fields = stat[(stat.LastIndexOf(')') + 2)..].Split(' ');
            return fields.Length > 19 && long.TryParse(fields[19], CultureInfo.InvariantCulture, out var ticks) ? ticks : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    public static void Write(string folder, WebSession session)
    {
        Directory.CreateDirectory(folder);
        var path = FilePath(folder, session.Id);
        var temp = path + ".tmp";
        File.WriteAllText(temp, ToJson(session));
        File.Move(temp, path, true);
    }

    public static void Delete(string folder, string id)
    {
        if (!IsSafeId(id))
        {
            return;
        }
        try
        {
            File.Delete(FilePath(folder, id));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    public static List<WebSession> ReadLive(string folder)
    {
        var live = new List<WebSession>();
        if (!Directory.Exists(folder))
        {
            return live;
        }

        foreach (var path in Directory.GetFiles(folder, "*.json").Where(p => p.EndsWith(".json", StringComparison.OrdinalIgnoreCase)))
        {
            string text;
            try
            {
                text = File.ReadAllText(path);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                continue;
            }
            var session = FromJson(text);
            var alive = session == null ? (bool?)false : IsAlive(session);
            if (alive == true)
            {
                live.Add(session!);
            }
            else if (alive == false)
            {
                try
                {
                    File.Delete(path);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                }
            }
        }
        return live.OrderBy(s => s.Started).ToList();
    }

    public static bool? IsAlive(WebSession session)
    {
        Process process;
        try
        {
            process = Process.GetProcessById(session.Pid);
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException)
        {
            return false;
        }

        using (process)
        {
            return MatchesProcess(session, process);
        }
    }

    public static bool? MatchesProcess(WebSession session, Process process)
    {
        try
        {
            if (process.HasExited)
            {
                return false;
            }
            if (session.BootTicks is { } expected && BootTicks(session.Pid) is { } actual)
            {
                return expected == actual;
            }
            return (process.StartTime.ToUniversalTime() - session.Started).Duration() <= StartTolerance;
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        {
            return null;
        }
    }

    public static WebSession? Parse(string path)
    {
        try
        {
            return FromJson(File.ReadAllText(path));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public static WebSession? FromJson(string text)
    {
        try
        {
            using var document = JsonDocument.Parse(text);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return null;
            }
            var id = root.GetProperty("id").GetString();
            var started = root.GetProperty("started").GetString();
            var workspace = root.GetProperty("workspace").GetString();
            var url = root.GetProperty("url").GetString();
            if (!IsSafeId(id) || started is null || workspace is null || url is null
                || !DateTime.TryParse(started, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var startedAt))
            {
                return null;
            }
            long? bootTicks = root.TryGetProperty("boot_ticks", out var ticks) && ticks.ValueKind == JsonValueKind.Number ? ticks.GetInt64() : null;
            return new WebSession(id, root.GetProperty("pid").GetInt32(), startedAt.ToUniversalTime(), workspace, url, root.GetProperty("hidden").GetBoolean(), bootTicks);
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            return null;
        }
    }

    public static string ToJson(WebSession session)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            writer.WriteString("id", session.Id);
            writer.WriteNumber("pid", session.Pid);
            writer.WriteString("started", session.Started.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
            writer.WriteString("workspace", session.Workspace);
            writer.WriteString("url", session.Url);
            writer.WriteBoolean("hidden", session.Hidden);
            if (session.BootTicks is { } bootTicks)
            {
                writer.WriteNumber("boot_ticks", bootTicks);
            }
            writer.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }
}
