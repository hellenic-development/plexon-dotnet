using System.Text;

namespace Plexon.Tests;

public class SseReaderTests
{
    /// <summary>A body that hands out at most <c>chunk</c> bytes per read, to split lines anywhere.</summary>
    private sealed class TrickleStream(byte[] data, int chunk) : MemoryStream(data)
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            base.ReadAsync(buffer[..Math.Min(buffer.Length, chunk)], cancellationToken);
    }

    /// <summary>Reads every event of the input: its data, "[DONE]" for the marker, or "CUT" for a cut.</summary>
    private static async Task<List<string>> ReadAll(string input, int chunk)
    {
        var r = new SseReader(new TrickleStream(Encoding.UTF8.GetBytes(input), chunk));
        var got = new List<string>();
        while (true)
        {
            SseEvent ev;
            try
            {
                ev = await r.NextAsync(CancellationToken.None);
            }
            catch (PlexonStreamCutException e)
            {
                Assert.Null(e.InnerException);
                got.Add("CUT");
                return got;
            }
            if (ev.Done)
            {
                got.Add("[DONE]");
                return got;
            }
            got.Add(Encoding.UTF8.GetString(ev.Data!));
        }
    }

    public static TheoryData<string, string, string[]> Cases => new()
    {
        { "no space after data:", "data:{\"a\":1}\n\ndata:[DONE]\n\n", ["{\"a\":1}", "[DONE]"] },
        { "a space after data:", "data: {\"a\":1}\n\ndata: [DONE]\n\n", ["{\"a\":1}", "[DONE]"] },
        { "only one space is taken", "data:  x\n\ndata:[DONE]\n\n", [" x", "[DONE]"] },
        { "multi-line data", "data:a\ndata: b\ndata:c\n\ndata:[DONE]\n\n", ["a\nb\nc", "[DONE]"] },
        { "keep-alives", ": plexon-keepalive\n\ndata:x\n\n: plexon-keepalive\n\ndata:[DONE]\n\n", ["x", "[DONE]"] },
        { "a keep-alive inside an event", "data:a\n: ping\ndata:b\n\ndata:[DONE]\n\n", ["a\nb", "[DONE]"] },
        { "CRLF line ends", "data:x\r\n\r\ndata:[DONE]\r\n\r\n", ["x", "[DONE]"] },
        { "other fields are skipped", "event:message\nid:7\ndata:x\n\ndata:[DONE]\n\n", ["x", "[DONE]"] },
        { "blank lines between events", "\n\n\ndata:x\n\n\n\ndata:[DONE]\n\n", ["x", "[DONE]"] },
        { "[DONE] with no trailing newline", "data:x\n\ndata:[DONE]", ["x", "[DONE]"] },
        { "[DONE] with one trailing newline", "data:x\n\ndata:[DONE]\n", ["x", "[DONE]"] },
        { "[DONE] with a space and no newline", "data:x\n\ndata: [DONE]", ["x", "[DONE]"] },
        { "a cut in the middle of a line", "data:{\"content\":\"Hello\"}\n\ndata:{\"content\":\"wor", ["{\"content\":\"Hello\"}", "CUT"] },
        { "an end without [DONE]", "data:x\n\n", ["x", "CUT"] },
        { "an event whose blank line never came", "data:x\n", ["x", "CUT"] },
        { "an empty input", "", ["CUT"] },
        { "keep-alives only", ": plexon-keepalive\n\n", ["CUT"] },
        { "a half keep-alive", ": plexon-keep", ["CUT"] },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task ReadsTheServersEventStream(string name, string input, string[] want)
    {
        foreach (var chunk in new[] { 1, 3, 64 * 1024 })
        {
            var got = await ReadAll(input, chunk);
            Assert.True(want.SequenceEqual(got), $"{name}, {chunk} byte reads: got [{string.Join(" | ", got)}]");
        }
    }

    [Fact]
    public async Task ALineHasNoCap()
    {
        // One slice of a song is a long base64 string.
        var big = new string('A', 3 << 20);
        var got = await ReadAll("data:" + big + "\n\ndata:[DONE]\n\n", 64 * 1024);
        Assert.Equal(2, got.Count);
        Assert.Equal(big, got[0]);
    }

    [Fact]
    public async Task ATransportFailureIsThrownAsItIs()
    {
        var r = new SseReader(new FailingStream());
        await Assert.ThrowsAsync<IOException>(() => r.NextAsync(CancellationToken.None).AsTask());
    }

    private sealed class FailingStream : MemoryStream
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            ValueTask.FromException<int>(new IOException("reset"));
    }
}
