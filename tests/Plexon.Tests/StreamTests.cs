using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using Plexon.Tests.Fake;
using static Plexon.Tests.ErrorTests;

namespace Plexon.Tests;

/// <summary>
/// The stream tests of Go's chat_test.go, through a tiny test event type: the chat stream is built
/// on this base by another part of the port.
/// </summary>
public class StreamTests
{
    private const string Route = "POST /api/v1/chat";

    // The events of the API page's "A streamed turn", with a keep-alive added.
    private static readonly string[] BakeryStream =
    [
        ": plexon-keepalive",
        """data:{"type":"reasoning","content":"","reasoning":"A short name.","is_done":false}""",
        """data:{"type":"content","content":"\"Crumb & K","is_done":false}""",
        """data: {"type":"content","content":"ettle\"","is_done":false}""",
        """data:{"type":"service_tier","content":"","service_tier":"premium"}""",
        "data:[DONE]",
    ];

    /// <summary>Keeps content events; drops every other type; a "boom" event does not decode.</summary>
    private static bool Decode(string type, byte[] data, [MaybeNullWhen(false)] out TestEvent ev)
    {
        var f = JsonSerializer.Deserialize(data, TestJsonContext.Default.TestFrame)!;
        if (type == "boom")
        {
            throw new JsonException("the boom event is broken");
        }
        if (type != "content")
        {
            ev = null;
            return false;
        }
        ev = new TestEvent(type, f.Content);
        return true;
    }

    private static async Task<PlexonStream<TestEvent>> Open(PlexonClient c, CancellationToken ct = default)
    {
        var body = PlexonRequest.JsonBody(Message.UserText("x"), PlexonJsonContext.Default.Message);
        var opening = await c.Account("a").OpenStreamAsync("/api/v1/chat", body, ct);
        return new PlexonStream<TestEvent>(opening, Decode);
    }

    private static async Task<(List<string> Texts, Exception? Error)> Collect(PlexonStream<TestEvent> s, CancellationToken ct = default)
    {
        var texts = new List<string>();
        try
        {
            await foreach (var ev in s.WithCancellation(ct))
            {
                texts.Add(ev.Text);
            }
        }
        catch (Exception e)
        {
            return (texts, e);
        }
        return (texts, null);
    }

    [Fact]
    public async Task StreamGathersTheTurn()
    {
        using var fs = new FakeServer();
        fs.On(Route, FakeServer.Stream(BakeryStream));
        using var c = fs.NewClient(CompanyKey);
        await using var s = await Open(c);

        Assert.True(s.IsEventStream);
        Assert.Equal(["alpha", "beta"], s.Marketplaces!);
        var (texts, err) = await Collect(s);
        Assert.Null(err);
        Assert.Equal(["\"Crumb & K", "ettle\""], texts);

        var req = fs.Last();
        Assert.Equal("POST", req.Method);
        Assert.Equal("text/event-stream, application/json", req.Header("Accept"));
        Assert.Equal("application/json", req.Header("Content-Type"));
        Assert.Equal("a", req.Header("X-Plexon-Handle"));
        Assert.Equal("Bearer " + CompanyKey, req.Header("Authorization"));
        Assert.Equal("""{"role":"user","content":"x"}""", req.BodyText);
    }

    // A decoder that throws something other than JsonException stops the stream like any failure,
    // and the caller gets that exception as it was thrown.
    [Fact]
    public async Task ADecoderThatThrowsLeavesTheStreamFailedAndReleased()
    {
        using var fs = new FakeServer();
        fs.On(Route, FakeServer.Stream(BakeryStream));
        using var c = fs.NewClient(CompanyKey);
        var opening = await c.Account("a").OpenStreamAsync("/api/v1/chat", null, default);
        var thrown = new InvalidOperationException("the decoder failed");
        await using var s = new PlexonStream<TestEvent>(opening, (string type, byte[] data, [MaybeNullWhen(false)] out TestEvent ev) => throw thrown);

        var e = await Assert.ThrowsAsync<InvalidOperationException>(async () => await s.MoveNextAsync(default));
        Assert.Same(thrown, e);
        Assert.Same(thrown, s.Failure);
        Assert.Same(thrown, await Assert.ThrowsAsync<InvalidOperationException>(async () => await s.MoveNextAsync(default)));
        await Assert.ThrowsAsync<ObjectDisposedException>(() => s.Body.ReadAsync(new byte[1]).AsTask());
    }

    [Fact]
    public async Task AtEndAnswersOneLastEvent()
    {
        using var fs = new FakeServer();
        fs.On(Route, FakeServer.Stream("""data:{"type":"content","content":"a"}""", "data:[DONE]"));
        using var c = fs.NewClient(CompanyKey);
        await using var s = await Open(c);
        var calls = 0;
        s.AtEnd = ([MaybeNullWhen(false)] out TestEvent ev) =>
        {
            calls++;
            ev = new TestEvent("content", "held back");
            return true;
        };
        var (texts, err) = await Collect(s);
        Assert.Null(err);
        Assert.Equal(["a", "held back"], texts);
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task QueuedEventsComeFirst()
    {
        using var fs = new FakeServer();
        fs.On(Route, FakeServer.Stream("""data:{"type":"content","content":"read"}""", "data:[DONE]"));
        using var c = fs.NewClient(CompanyKey);
        await using var s = await Open(c);
        s.Enqueue(new TestEvent("content", "queued"));
        var (texts, err) = await Collect(s);
        Assert.Null(err);
        Assert.Equal(["queued", "read"], texts);
    }

    // The path Go's ChatStream takes when a streamed call answers plain JSON.
    [Fact]
    public async Task APlainAnswerIsReadWholeAndQueued()
    {
        using var fs = new FakeServer();
        fs.On(Route, FakeServer.Json(200, """{"success":true,"response":"A summary."}""", "X-Plexon-Marketplaces: clinic"));
        using var c = fs.NewClient(CompanyKey);
        await using var s = await Open(c);

        Assert.False(s.IsEventStream);
        Assert.Equal(["clinic"], s.Marketplaces!);
        var whole = await s.ReadWholeBodyAsync(CancellationToken.None);
        using var doc = JsonDocument.Parse(whole);
        s.Enqueue(new TestEvent("content", doc.RootElement.GetProperty("response").GetString()!));
        s.MarkDone();
        var (texts, err) = await Collect(s);
        Assert.Null(err);
        Assert.Equal(["A summary."], texts);
    }

    [Fact]
    public async Task APlainAnswerOverTheCapIsRefused()
    {
        using var fs = new FakeServer();
        fs.On(Route, FakeServer.Json(200, """{"success":true,"response":"A summary."}"""));
        using var c = fs.NewClient(CompanyKey);
        c.MaxJsonBodyForTests = 5;
        await using var s = await Open(c);
        await Assert.ThrowsAsync<InvalidDataException>(() => s.ReadWholeBodyAsync(CancellationToken.None));
    }

    // Go's TestChatStreamErrorAfterItOpened.
    [Fact]
    public async Task StreamErrorAfterItOpened()
    {
        using var fs = new FakeServer();
        fs.On(Route, FakeServer.Stream(
            """data:{"type":"content","content":"Half an ans"}""",
            """data:{"type":"error","error":"The model stopped answering.","kind":"server_restarting","status":503,"retry_after":1,"is_done":true}"""));
        using var c = fs.NewClient(CompanyKey);
        await using var s = await Open(c);

        var (texts, err) = await Collect(s);
        Assert.Equal(["Half an ans"], texts);
        var pe = Assert.IsType<PlexonException>(err);
        Assert.Equal(ErrorKey.ServerRestarting, pe.Key);
        Assert.True(pe.InStream);
        Assert.Equal(503, pe.Status);
        Assert.Equal(TimeSpan.FromSeconds(1), pe.RetryAfter);
        Assert.Equal("The model stopped answering.", pe.Message);

        // The failure stays: reading again throws it again.
        var again = await Assert.ThrowsAsync<PlexonException>(async () => await s.MoveNextAsync(CancellationToken.None));
        Assert.Same(pe, again);
    }

    // Go's TestErrorsBeforeTheStream, its stream half.
    [Fact]
    public async Task ErrorsBeforeTheStream()
    {
        using var fs = new FakeServer();
        fs.On(Route, FakeServer.Error(402, "credits_exhausted", "Your credits and the company pool cannot pay for this call."));
        using var c = fs.NewClient(CompanyKey);
        var e = await Assert.ThrowsAsync<PlexonException>(() => Open(c));
        Assert.Equal(ErrorKey.CreditsExhausted, e.Key);
        Assert.Equal(402, e.Status);
        Assert.False(e.InStream);
        Assert.False(e.Retryable);
    }

    // Go's TestStreamCutWithoutDone.
    [Fact]
    public async Task StreamCutWithoutDone()
    {
        using var fs = new FakeServer();
        fs.On(Route, FakeServer.Stream("""data:{"type":"content","content":"Half"}"""));
        using var c = fs.NewClient(CompanyKey);
        await using var s = await Open(c);
        var (texts, err) = await Collect(s);
        Assert.Equal(["Half"], texts);
        var cut = Assert.IsType<PlexonStreamCutException>(err);
        Assert.Null(cut.InnerException);
    }

    // Go's TestStreamLostConnectionIsACut.
    [Fact]
    public async Task StreamLostConnectionIsACut()
    {
        using var fs = new FakeServer();
        fs.On(Route, FakeServer.StreamThenDrop("""data:{"type":"content","content":"Half"}"""));
        using var c = fs.NewClient(CompanyKey);
        await using var s = await Open(c);
        var (texts, err) = await Collect(s);
        Assert.Equal(["Half"], texts);
        var cut = Assert.IsType<PlexonStreamCutException>(err);
        Assert.IsAssignableFrom<IOException>(cut.InnerException);
    }

    // Go's TestStreamCutInTheMiddleOfALineIsACut.
    [Fact]
    public async Task StreamCutInTheMiddleOfALineIsACut()
    {
        using var fs = new FakeServer();
        fs.On(Route, FakeServer.Body(200, "text/event-stream", async w =>
            await w.WriteAsync("data:{\"type\":\"content\",\"content\":\"Hello\"}\n\ndata:{\"type\":\"content\",\"content\":\"wor")));
        using var c = fs.NewClient(CompanyKey);
        await using var s = await Open(c);
        var (texts, err) = await Collect(s);
        Assert.Equal(["Hello"], texts);
        Assert.IsType<PlexonStreamCutException>(err);
    }

    // Go's TestStreamIdleTimeout.
    [Fact]
    public async Task StreamIdleTimeout()
    {
        using var fs = new FakeServer();
        fs.On(Route, FakeServer.StreamThenStall("""data:{"type":"content","content":"Half"}"""));
        using var c = fs.NewClient(CompanyKey, new PlexonClientOptions { IdleTimeout = TimeSpan.FromMilliseconds(150) });
        await using var s = await Open(c);
        var start = Stopwatch.StartNew();
        var (texts, err) = await Collect(s);
        Assert.Equal(["Half"], texts);
        Assert.IsType<PlexonIdleTimeoutException>(err);
        Assert.True(start.Elapsed < TimeSpan.FromSeconds(3), $"the idle timeout took {start.Elapsed}");
    }

    // Go's TestIdleTimeoutIgnoresASlowReader: the idle timeout is about a silent server. A caller
    // that is slow between two reads, with events waiting for it, has not met a silent server.
    [Fact]
    public async Task IdleTimeoutIgnoresASlowReader()
    {
        using var fs = new FakeServer();
        fs.On(Route, FakeServer.Body(200, "text/event-stream", async w =>
        {
            for (var i = 0; i < 8; i++)
            {
                await w.WriteAsync("data:{\"type\":\"content\",\"content\":\"a\"}\n\n");
                await Task.Delay(100);
            }
            await w.WriteAsync("data:[DONE]\n\n");
        }));
        using var c = fs.NewClient(CompanyKey, new PlexonClientOptions { IdleTimeout = TimeSpan.FromMilliseconds(300) });
        await using var s = await Open(c);
        var n = 0;
        await foreach (var _ in s)
        {
            if (++n == 1)
            {
                await Task.Delay(700);
            }
        }
        Assert.Equal(8, n);
    }

    [Fact]
    public async Task ZeroIdleTimeoutTurnsTheCheckOff()
    {
        using var fs = new FakeServer();
        fs.On(Route, FakeServer.Body(200, "text/event-stream", async w =>
        {
            await Task.Delay(200);
            await w.WriteAsync("data:{\"type\":\"content\",\"content\":\"late\"}\n\ndata:[DONE]\n\n");
        }));
        using var c = fs.NewClient(CompanyKey, new PlexonClientOptions { IdleTimeout = TimeSpan.Zero });
        await using var s = await Open(c);
        var (texts, err) = await Collect(s);
        Assert.Null(err);
        Assert.Equal(["late"], texts);
    }

    // Go's TestStreamContextCancel: a cancelled call is a cancellation, never a cut.
    [Fact]
    public async Task StreamContextCancel()
    {
        using var fs = new FakeServer();
        fs.On(Route, FakeServer.StreamThenStall("""data:{"type":"content","content":"Half"}"""));
        using var c = fs.NewClient(CompanyKey);
        using var cts = new CancellationTokenSource();
        await using var s = await Open(c, cts.Token);
        Assert.True(await s.MoveNextAsync(CancellationToken.None));
        Assert.Equal("Half", s.Current.Text);
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await s.MoveNextAsync(CancellationToken.None));
    }

    [Fact]
    public async Task CancellingTheEnumerationIsACancellation()
    {
        using var fs = new FakeServer();
        fs.On(Route, FakeServer.StreamThenStall("""data:{"type":"content","content":"Half"}"""));
        using var c = fs.NewClient(CompanyKey);
        await using var s = await Open(c);
        using var cts = new CancellationTokenSource();
        var texts = new List<string>();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await foreach (var ev in s.WithCancellation(cts.Token))
            {
                texts.Add(ev.Text);
                cts.CancelAfter(50);
            }
        });
        Assert.Equal(["Half"], texts);
    }

    [Fact]
    public async Task AnEventThatIsNotJsonFailsTheStream()
    {
        using var fs = new FakeServer();
        fs.On(Route, FakeServer.Stream("data:not json", "data:[DONE]"));
        using var c = fs.NewClient(CompanyKey);
        await using var s = await Open(c);
        var (_, err) = await Collect(s);
        var je = Assert.IsType<JsonException>(err);
        Assert.StartsWith("plexon: an event that is not JSON", je.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnEventThatDoesNotDecodeFailsTheStream()
    {
        using var fs = new FakeServer();
        fs.On(Route, FakeServer.Stream("""data:{"type":"boom"}""", "data:[DONE]"));
        using var c = fs.NewClient(CompanyKey);
        await using var s = await Open(c);
        var (_, err) = await Collect(s);
        var je = Assert.IsType<JsonException>(err);
        Assert.StartsWith("plexon: decode boom event", je.Message, StringComparison.Ordinal);
        Assert.NotNull(je.InnerException);
    }

    [Fact]
    public async Task DisposingTheStreamClosesTheBody()
    {
        using var fs = new FakeServer();
        var aborted = new TaskCompletionSource();
        fs.On(Route, FakeServer.StreamWith(async w =>
        {
            await w.StallAsync(TimeSpan.FromSeconds(5));
            aborted.TrySetResult();
        }, """data:{"type":"content","content":"a"}""", """data:{"type":"content","content":"b"}"""));
        using var c = fs.NewClient(CompanyKey);
        var s = await Open(c);
        Assert.True(await s.MoveNextAsync(CancellationToken.None));
        await s.DisposeAsync();
        Assert.False(await s.MoveNextAsync(CancellationToken.None));
        await aborted.Task.WaitAsync(TimeSpan.FromSeconds(3));
        await s.DisposeAsync(); // twice is fine
    }

    // A cancel that lands as the idle timer fires is the caller's cancel, never an idle timeout.
    [Fact]
    public async Task ACancelOfTheReadThatLandsAsTheTimerFiresIsACancellation()
    {
        using var fs = new FakeServer();
        fs.On(Route, FakeServer.StreamThenStall("""data:{"type":"content","content":"Half"}"""));
        using var c = fs.NewClient(CompanyKey);
        await using var s = await Open(c);
        Assert.True(await s.MoveNextAsync(CancellationToken.None));
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        s.Body.Fire();
        Assert.True(s.Body.Fired);
        var e = await Assert.ThrowsAnyAsync<Exception>(async () => await s.MoveNextAsync(cts.Token));
        Assert.IsAssignableFrom<OperationCanceledException>(e);
    }

    [Fact]
    public async Task ACancelOfTheCallThatLandsAsTheTimerFiresIsACancellation()
    {
        using var fs = new FakeServer();
        fs.On(Route, FakeServer.StreamThenStall("""data:{"type":"content","content":"Half"}"""));
        using var c = fs.NewClient(CompanyKey);
        using var cts = new CancellationTokenSource();
        await using var s = await Open(c, cts.Token);
        Assert.True(await s.MoveNextAsync(CancellationToken.None));
        await cts.CancelAsync();
        s.Body.Fire();
        var e = await Assert.ThrowsAnyAsync<Exception>(async () => await s.MoveNextAsync(CancellationToken.None));
        Assert.IsAssignableFrom<OperationCanceledException>(e);
    }

    /// <summary>A body whose read never ends, whatever its token says.</summary>
    private sealed class NeverStream : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            new(new TaskCompletionSource<int>().Task);

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Flush()
        {
        }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    // A read that is still waiting when the body is disposed must not have its timer go off later.
    [Fact]
    public async Task DisposingTheBodyStopsItsIdleTimer()
    {
        using var cts = new CancellationTokenSource();
        var body = new IdleBody(new NeverStream(), TimeSpan.FromMilliseconds(50), cts);
        _ = body.ReadAsync(new byte[1]).AsTask(); // the timer is armed and the read never ends
        body.Dispose();
        await Task.Delay(400);
        Assert.False(body.Fired);
    }

    [Fact]
    public async Task EndingTheLoopClosesTheStream()
    {
        // As Go's All: the stream is closed when the loop ends, early or not.
        using var fs = new FakeServer();
        fs.On(Route, FakeServer.StreamThenStall("""data:{"type":"content","content":"a"}""", """data:{"type":"content","content":"b"}"""));
        using var c = fs.NewClient(CompanyKey);
        await using var s = await Open(c);
        await foreach (var _ in s)
        {
            break;
        }
        Assert.False(await s.MoveNextAsync(CancellationToken.None));
    }
}
