using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;

namespace Plexon.Tests.Fake;

/// <summary>One request the fake received.</summary>
internal sealed record RecordedRequest(string Method, Uri Uri, IReadOnlyDictionary<string, string[]> Headers, byte[] Body)
{
    /// <summary>The path, such as <c>/api/v1/balance</c>.</summary>
    public string Path => Uri.AbsolutePath;

    /// <summary>The raw query, without the leading <c>?</c>.</summary>
    public string Query => Uri.Query.TrimStart('?');

    /// <summary>The body as UTF-8 text.</summary>
    public string BodyText => Encoding.UTF8.GetString(Body);

    /// <summary>A header's values joined by ", ", or null when the request did not carry it.</summary>
    public string? Header(string name) => Headers.TryGetValue(name, out var v) ? string.Join(", ", v) : null;

    /// <summary>The body parsed as a JSON object. Fails the test when it is not one.</summary>
    public JsonElement Json()
    {
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(Body);
        }
        catch (JsonException e)
        {
            Assert.Fail($"request body is not JSON: {e.Message}\n{BodyText}");
            throw;
        }
        using (doc)
        {
            Assert.True(doc.RootElement.ValueKind == JsonValueKind.Object, $"request body is not a JSON object:\n{BodyText}");
            return doc.RootElement.Clone();
        }
    }
}

/// <summary>One scripted answer of a route.</summary>
internal delegate Task<HttpResponseMessage> Script(RecordedRequest request, CancellationToken cancellationToken);

/// <summary>
/// The writing end of a scripted body. Each write reaches the client at once, as a flushed chunk.
/// <see cref="Aborted"/> fires when the client gives up on the body: it disposed it, or a read of
/// it was cancelled (an idle timeout, a cancelled call).
/// </summary>
internal sealed class BodyWriter
{
    private readonly ChannelWriter<byte[]> _writer;

    internal BodyWriter(ChannelWriter<byte[]> writer, CancellationToken aborted)
    {
        _writer = writer;
        Aborted = aborted;
    }

    /// <summary>Fires when the client is gone.</summary>
    public CancellationToken Aborted { get; }

    /// <summary>Writes text as UTF-8.</summary>
    public ValueTask WriteAsync(string text) => _writer.WriteAsync(Encoding.UTF8.GetBytes(text));

    /// <summary>Writes raw bytes, such as half of a UTF-8 character.</summary>
    public ValueTask WriteAsync(byte[] bytes) => _writer.WriteAsync(bytes);

    /// <summary>Waits until the client is gone, or at most <paramref name="max"/>.</summary>
    public async Task StallAsync(TimeSpan max)
    {
        try
        {
            await Task.Delay(max, Aborted);
        }
        catch (OperationCanceledException)
        {
        }
    }
}

/// <summary>
/// A stand-in for the Plexon server in tests, the twin of plexon-go's internal/fakeserver. A test
/// scripts the answer of each route, keyed by <c>"METHOD /path"</c>, and reads back the requests
/// the client sent. A request to a route with no script fails the test when the fake is disposed.
/// </summary>
internal sealed class FakeServer : IDisposable
{
    /// <summary>The base URL every client of the fake is pointed at.</summary>
    public const string BaseUrl = "http://plexon.fake";

    private readonly object _mu = new();
    private readonly Dictionary<string, Queue<Script>> _routes = [];
    private readonly List<RecordedRequest> _requests = [];
    private readonly ConcurrentQueue<string> _unscripted = new();

    public FakeServer() => Handler = new FakeHandler(this);

    /// <summary>The message handler a client sends through.</summary>
    public HttpMessageHandler Handler { get; }

    /// <summary>
    /// A client of the fake with the key. Options other than the base URL and the handler are kept.
    /// </summary>
    public PlexonClient NewClient(string key, PlexonClientOptions? options = null)
    {
        options ??= new PlexonClientOptions();
        options.BaseUrl = BaseUrl;
        options.HttpMessageHandler = Handler;
        return new PlexonClient(key, options);
    }

    /// <summary>Scripts a route. Several scripts answer in order, and the last one keeps answering.</summary>
    public void On(string route, params Script[] scripts)
    {
        lock (_mu)
        {
            if (!_routes.TryGetValue(route, out var q))
            {
                _routes[route] = q = new Queue<Script>();
            }
            foreach (var s in scripts)
            {
                q.Enqueue(s);
            }
        }
    }

    /// <summary>Every request received so far.</summary>
    public IReadOnlyList<RecordedRequest> Requests
    {
        get
        {
            lock (_mu)
            {
                return [.. _requests];
            }
        }
    }

    /// <summary>The newest request. Fails the test when there is none.</summary>
    public RecordedRequest Last()
    {
        var rs = Requests;
        Assert.True(rs.Count > 0, "fakeserver: no request was received");
        return rs[^1];
    }

    /// <summary>Fails the test when a request reached a route with no script.</summary>
    public void Dispose()
    {
        if (!_unscripted.IsEmpty)
        {
            Assert.Fail("fakeserver: no script for " + string.Join(", ", _unscripted));
        }
    }

    private async Task<HttpResponseMessage> ServeAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? [] : await request.Content.ReadAsByteArrayAsync(cancellationToken);
        var headers = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
        foreach (var h in request.Headers.NonValidated)
        {
            headers[h.Key] = [.. h.Value];
        }
        if (request.Content is not null)
        {
            foreach (var h in request.Content.Headers.NonValidated)
            {
                headers[h.Key] = [.. h.Value];
            }
        }
        var rec = new RecordedRequest(request.Method.Method, request.RequestUri!, headers, body);
        var key = rec.Method + " " + rec.Path;
        Script? script = null;
        lock (_mu)
        {
            _requests.Add(rec);
            if (_routes.TryGetValue(key, out var q) && q.Count > 0)
            {
                script = q.Count == 1 ? q.Peek() : q.Dequeue();
            }
        }
        if (script is null)
        {
            _unscripted.Enqueue(key);
            return Answer((HttpStatusCode)418, "text/plain", "no script", []);
        }
        return await script(rec, cancellationToken);
    }

    // Scripts.

    /// <summary>Answers a status and a JSON body, with optional <c>"Name: value"</c> headers.</summary>
    public static Script Json(int status, string body, params string[] headers) =>
        (_, _) => Task.FromResult(Answer((HttpStatusCode)status, "application/json", body, headers));

    /// <summary>Answers a status and a plain text body.</summary>
    public static Script Text(int status, string body) =>
        (_, _) => Task.FromResult(Answer((HttpStatusCode)status, "text/plain", body, []));

    /// <summary>Answers Plexon's error body.</summary>
    public static Script Error(int status, string key, string message, params string[] headers) =>
        ErrorWith(status, key, message, "{}", headers);

    /// <summary>
    /// Answers Plexon's error body with more fields beside the key, the message and the code, given as
    /// a JSON object such as <c>{"company_limit":"member"}</c>.
    /// </summary>
    public static Script ErrorWith(int status, string key, string message, string fieldsJson, params string[] headers)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            w.WriteString("error", key);
            w.WriteString("message", message);
            w.WriteNumber("code", status);
            using var fields = JsonDocument.Parse(fieldsJson);
            foreach (var p in fields.RootElement.EnumerateObject())
            {
                p.WriteTo(w);
            }
            w.WriteEndObject();
        }
        return Json(status, Encoding.UTF8.GetString(ms.ToArray()), headers);
    }

    /// <summary>
    /// Answers an event stream. Each line is written as it is given, with the blank line that ends an
    /// event after it: a <c>data:...</c> line, or a <c>: comment</c>. Nothing is added at the end, so a
    /// script that leaves out <c>data:[DONE]</c> is a stream that was cut. The answer carries
    /// <c>X-Plexon-Marketplaces: alpha,beta</c>.
    /// </summary>
    public static Script Stream(params string[] lines) => StreamWith(null, lines);

    /// <summary>An event stream that, after its lines, stays open and silent until the client gives up (at most 5 seconds).</summary>
    public static Script StreamThenStall(params string[] lines) =>
        StreamWith(w => w.StallAsync(TimeSpan.FromSeconds(5)), lines);

    /// <summary>An event stream whose connection is lost after its lines: the client's next read throws an <see cref="IOException"/>.</summary>
    public static Script StreamThenDrop(params string[] lines) =>
        StreamWith(_ => throw new IOException("fakeserver: the connection was dropped"), lines);

    /// <summary>An event stream with a hook that runs after the lines are written, such as a wait or a throw.</summary>
    public static Script StreamWith(Func<BodyWriter, Task>? after, params string[] lines) =>
        Body(200, "text/event-stream", async w =>
        {
            foreach (var l in lines)
            {
                await w.WriteAsync(l + "\n\n");
            }
            if (after is not null)
            {
                await after(w);
            }
        }, "Cache-Control: no-cache", "X-Plexon-Marketplaces: alpha,beta");

    /// <summary>
    /// Answers a body written as the client reads it. The writer may wait between writes. An exception
    /// it throws reaches the client as a lost connection (an <see cref="IOException"/> on its read).
    /// </summary>
    public static Script Body(int status, string contentType, Func<BodyWriter, Task> write, params string[] headers) =>
        (_, _) =>
        {
            var channel = Channel.CreateUnbounded<byte[]>();
            var aborted = new CancellationTokenSource();
            var writer = new BodyWriter(channel.Writer, aborted.Token);
            _ = Task.Run(async () =>
            {
                try
                {
                    await write(writer);
                    channel.Writer.TryComplete();
                }
                catch (Exception e)
                {
                    channel.Writer.TryComplete(e);
                }
            });
            var resp = new HttpResponseMessage((HttpStatusCode)status)
            {
                Content = new StreamContent(new ChannelStream(channel.Reader, aborted)),
            };
            resp.Content.Headers.ContentType = MediaTypeHeaderValue.Parse(contentType);
            SetHeaders(resp, headers);
            return Task.FromResult(resp);
        };

    private static HttpResponseMessage Answer(HttpStatusCode status, string contentType, string body, string[] headers)
    {
        var resp = new HttpResponseMessage(status) { Content = new ByteArrayContent(Encoding.UTF8.GetBytes(body)) };
        resp.Content.Headers.ContentType = MediaTypeHeaderValue.Parse(contentType);
        SetHeaders(resp, headers);
        return resp;
    }

    private static void SetHeaders(HttpResponseMessage resp, string[] headers)
    {
        foreach (var h in headers)
        {
            var i = h.IndexOf(':', StringComparison.Ordinal);
            if (i < 0)
            {
                continue;
            }
            var name = h[..i].Trim();
            var value = h[(i + 1)..].Trim();
            if (!resp.Headers.TryAddWithoutValidation(name, value))
            {
                resp.Content.Headers.TryAddWithoutValidation(name, value);
            }
        }
    }

    private sealed class FakeHandler(FakeServer server) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            server.ServeAsync(request, cancellationToken);
    }

    /// <summary>A response body fed by a channel, as a socket would feed it.</summary>
    private sealed class ChannelStream(ChannelReader<byte[]> reader, CancellationTokenSource aborted) : System.IO.Stream
    {
        private ReadOnlyMemory<byte> _left;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            while (_left.IsEmpty)
            {
                bool more;
                try
                {
                    more = await reader.WaitToReadAsync(cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    // A real connection is torn down when a read is cancelled.
                    await aborted.CancelAsync();
                    throw;
                }
                catch (Exception e)
                {
                    throw new IOException("fakeserver: the response ended prematurely", e);
                }
                if (!more)
                {
                    return 0;
                }
                if (reader.TryRead(out var chunk))
                {
                    _left = chunk;
                }
            }
            var n = Math.Min(buffer.Length, _left.Length);
            _left[..n].CopyTo(buffer);
            _left = _left[n..];
            return n;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override int Read(byte[] buffer, int offset, int count) =>
            ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                aborted.Cancel();
            }
            base.Dispose(disposing);
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
