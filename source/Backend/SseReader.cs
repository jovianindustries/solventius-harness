using System.Runtime.CompilerServices;
using System.Text;

namespace SolventiusHarness.Backend;

public record SseEvent(string? Name, string Data);

public static class SseReader
{
    public static async IAsyncEnumerable<string> ReadEventsAsync(Stream stream, [EnumeratorCancellation] CancellationToken ct)
    {
        await foreach (var item in ReadAsync(stream, ct))
        {
            yield return item.Data;
        }
    }

    public static async IAsyncEnumerable<SseEvent> ReadAsync(Stream stream, [EnumeratorCancellation] CancellationToken ct)
    {
        using var reader = new StreamReader(stream, new UTF8Encoding(false));
        var data = new StringBuilder();
        bool hasData = false;
        string? name = null;
        while (await reader.ReadLineAsync(ct) is { } line)
        {
            if (line.Length == 0)
            {
                if (hasData)
                {
                    yield return new SseEvent(name, data.ToString());
                }
                data.Clear();
                hasData = false;
                name = null;
                continue;
            }
            if (line[0] == ':')
            {
                continue;
            }
            int colon = line.IndexOf(':');
            string field = colon < 0 ? line : line[..colon];
            string value = colon < 0 ? "" : line[(colon + 1)..];
            if (value.StartsWith(' '))
            {
                value = value[1..];
            }
            if (field == "event")
            {
                name = value.Length > 0 ? value : null;
                continue;
            }
            if (field != "data")
            {
                continue;
            }
            if (hasData)
            {
                data.Append('\n');
            }
            data.Append(value);
            hasData = true;
        }
        if (hasData)
        {
            yield return new SseEvent(name, data.ToString());
        }
    }
}
