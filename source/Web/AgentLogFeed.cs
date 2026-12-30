using System.Buffers;
using System.Text;
using System.Text.Json;

using SolventiusHarness.UI;

namespace SolventiusHarness.Web;

public sealed record AgentLogEntry(int Number, string Description, string Path);

public static class AgentLogFeed
{
    public const int MaxChunkBytes = 256 * 1024;

    public static (string Text, long Next)? Read(string path, long from, int maxBytes = MaxChunkBytes)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            long length = stream.Length;
            long start = from < 0 || from > length ? 0 : from;
            stream.Seek(start, SeekOrigin.Begin);
            var buffer = new byte[(int)Math.Min(maxBytes, Math.Max(0, length - start))];
            int read = 0;
            while (read < buffer.Length)
            {
                int got = stream.Read(buffer, read, buffer.Length - read);
                if (got == 0)
                {
                    break;
                }
                read += got;
            }
            int complete = CompleteLength(buffer.AsSpan(0, read));
            return (Encoding.UTF8.GetString(buffer, 0, complete), start + complete);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public static int CompleteLength(ReadOnlySpan<byte> bytes)
    {
        for (int back = 1; back <= Math.Min(4, bytes.Length); back++)
        {
            byte b = bytes[^back];
            if ((b & 0b1100_0000) == 0b1000_0000)
            {
                continue;
            }
            int needed = b < 0x80 ? 1 : (b & 0b1110_0000) == 0b1100_0000 ? 2 : (b & 0b1111_0000) == 0b1110_0000 ? 3 : (b & 0b1111_1000) == 0b1111_0000 ? 4 : 1;
            return needed > back ? bytes.Length - back : bytes.Length;
        }
        return bytes.Length;
    }

    public static string ChunkJson(string text, long next, bool running)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("text", text);
            writer.WriteNumber("next", next);
            writer.WriteBoolean("running", running);
            writer.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    public static string ListJson(IReadOnlyList<AgentLogEntry> logs, IReadOnlyList<AgentStatus> running)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteStartArray("logs");
            foreach (var log in logs)
            {
                var status = running.FirstOrDefault(a => a.Number == log.Number);
                writer.WriteStartObject();
                writer.WriteNumber("number", log.Number);
                writer.WriteString("task", log.Description);
                writer.WriteBoolean("running", status != null);
                writer.WriteString("tool", status?.CurrentTool);
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
            writer.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }
}
