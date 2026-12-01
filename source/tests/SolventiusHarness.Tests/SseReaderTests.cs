using System.Text;

using SolventiusHarness.Backend;

namespace SolventiusHarness.Tests;

public class SseReaderTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<List<string>> ReadAsync(string text)
    {
        var events = new List<string>();
        await foreach (var data in SseReader.ReadEventsAsync(new MemoryStream(Encoding.UTF8.GetBytes(text)), Ct))
        {
            events.Add(data);
        }
        return events;
    }

    [Fact]
    public async Task One_event()
    {
        Assert.Equal(["{\"a\":1}"], await ReadAsync("event: message\ndata: {\"a\":1}\n\n"));
    }

    [Fact]
    public async Task Several_events_comments_and_other_fields()
    {
        var events = await ReadAsync(": keep-alive\nid: 1\ndata: one\n\nretry: 100\ndata:two\n\n");

        Assert.Equal(["one", "two"], events);
    }

    [Fact]
    public async Task Multi_line_data_is_joined_with_newlines_and_crlf_works()
    {
        Assert.Equal(["a\nb"], await ReadAsync("data: a\r\ndata: b\r\n\r\n"));
    }

    [Fact]
    public async Task Last_event_without_a_blank_line_still_counts()
    {
        Assert.Equal(["end"], await ReadAsync("data: end"));
    }

    private static async Task<List<SseEvent>> ReadNamedAsync(string text)
    {
        var events = new List<SseEvent>();
        await foreach (var item in SseReader.ReadAsync(new MemoryStream(Encoding.UTF8.GetBytes(text)), Ct))
        {
            events.Add(item);
        }
        return events;
    }

    [Fact]
    public async Task Event_names_are_kept_and_reset_after_each_event()
    {
        var events = await ReadNamedAsync("event: message_start\ndata: {}\n\ndata: plain\n\nevent: ping\r\ndata: x\r\n\r\n");

        Assert.Equal([new SseEvent("message_start", "{}"), new SseEvent(null, "plain"), new SseEvent("ping", "x")], events);
    }

    [Fact]
    public async Task Done_marker_and_keep_alive_comments()
    {
        var events = await ReadNamedAsync(": keep-alive\n\ndata: {\"a\":1}\n\n: ping\ndata: [DONE]\n\n");

        Assert.Equal(["{\"a\":1}", "[DONE]"], events.Select(e => e.Data));
    }

    [Fact]
    public async Task An_event_name_without_data_is_dropped()
    {
        Assert.Empty(await ReadNamedAsync("event: lonely\n\n"));
    }

    [Fact]
    public async Task A_line_split_across_reads_is_read_whole()
    {
        var stream = new SlowStream(Encoding.UTF8.GetBytes("data: {\"long\":\"value\"}\n\n"), 3);
        var events = new List<string>();
        await foreach (var data in SseReader.ReadEventsAsync(stream, Ct))
        {
            events.Add(data);
        }

        Assert.Equal(["{\"long\":\"value\"}"], events);
    }

    private sealed class SlowStream(byte[] data, int chunk) : MemoryStream(data)
    {
        public override int Read(byte[] buffer, int offset, int count) => base.Read(buffer, offset, Math.Min(count, chunk));
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => base.ReadAsync(buffer[..Math.Min(buffer.Length, chunk)], cancellationToken);
    }
}
