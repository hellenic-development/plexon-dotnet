using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Plexon;

namespace CompanyChat.Tests;

/// <summary>One request the fake Plexon received.</summary>
internal sealed record RecordedRequest(string Method, Uri Uri, IReadOnlyDictionary<string, string[]> Headers, byte[] Body)
{
    /// <summary>The path, such as <c>/api/v1/chat</c>.</summary>
    public string Path => Uri.AbsolutePath;

    /// <summary>The body as UTF-8 text.</summary>
    public string BodyText => Encoding.UTF8.GetString(Body);

    /// <summary>A header's values joined by ", ", or null when the request did not carry it.</summary>
    public string? Header(string name) => Headers.TryGetValue(name, out var v) ? string.Join(", ", v) : null;

    /// <summary>The body parsed as a JSON object. Fails the test when it is not one.</summary>
    public JsonElement Json()
    {
        using var doc = JsonDocument.Parse(Body);
        Assert.Equal(JsonValueKind.Object, doc.RootElement.ValueKind);
        return doc.RootElement.Clone();
    }
}

/// <summary>One scripted answer of a route.</summary>
internal delegate Task<HttpResponseMessage> Script(RecordedRequest request, CancellationToken cancellationToken);

/// <summary>
/// A stand-in for the Plexon server, the twin of plexon-go's internal/fakeserver and of the library
/// tests' FakeServer: routes keyed by <c>"METHOD /path"</c>, each with scripted answers, and every
/// request recorded. It sits behind an <see cref="HttpMessageHandler"/>, so nothing listens on a port.
/// </summary>
internal sealed class FakePlexon : IDisposable
{
    /// <summary>The base URL every client of the fake is pointed at.</summary>
    public const string BaseUrl = "http://plexon.fake";

    private readonly Lock _mu = new();
    private readonly Dictionary<string, Queue<Script>> _routes = [];
    private readonly List<RecordedRequest> _requests = [];
    private readonly ConcurrentQueue<string> _unscripted = new();

    public FakePlexon() => Handler = new FakeHandler(this);

    /// <summary>The message handler a client sends through.</summary>
    public HttpMessageHandler Handler { get; }

    /// <summary>A client of the fake with the key.</summary>
    public PlexonClient NewClient(string key) =>
        new(key, new PlexonClientOptions { BaseUrl = BaseUrl, HttpMessageHandler = Handler });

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

    /// <summary>Answers a status and a JSON body, with optional <c>"Name: value"</c> headers.</summary>
    public static Script Json(int status, string body, params string[] headers) =>
        (_, _) => Task.FromResult(Answer((HttpStatusCode)status, "application/json", body, headers));

    /// <summary>Answers a status and a plain text body.</summary>
    public static Script Text(int status, string body) =>
        (_, _) => Task.FromResult(Answer((HttpStatusCode)status, "text/plain", body, []));

    /// <summary>Answers Plexon's error body.</summary>
    public static Script Error(int status, string key, string message, params string[] headers)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            w.WriteString("error", key);
            w.WriteString("message", message);
            w.WriteNumber("code", status);
            w.WriteEndObject();
        }
        return Json(status, Encoding.UTF8.GetString(ms.ToArray()), headers);
    }

    /// <summary>
    /// Answers an event stream. Each line is written as it is given, with the blank line that ends an
    /// event after it. Nothing is added at the end, so a script that leaves out <c>data:[DONE]</c> is
    /// a stream that was cut.
    /// </summary>
    public static Script Stream(params string[] lines) => StreamWith(null, lines);

    /// <summary>
    /// An event stream that, after its lines, stays open and silent until the client is gone, as
    /// <c>fakeserver.StreamWith(func(r) { &lt;-r.Context().Done() })</c> does. It gives up after 30
    /// seconds, so a test that never stops it fails instead of hanging.
    /// </summary>
    public static Script StreamUntilGone(params string[] lines) =>
        StreamWith(async aborted =>
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(30), aborted);
            }
            catch (OperationCanceledException)
            {
            }
        }, lines);

    private static Script StreamWith(Func<CancellationToken, Task>? after, params string[] lines) =>
        (_, _) =>
        {
            var channel = Channel.CreateUnbounded<byte[]>();
            var aborted = new CancellationTokenSource();
            _ = Task.Run(async () =>
            {
                try
                {
                    foreach (var l in lines)
                    {
                        await channel.Writer.WriteAsync(Encoding.UTF8.GetBytes(l + "\n\n"));
                    }
                    if (after is not null)
                    {
                        await after(aborted.Token);
                    }
                    channel.Writer.TryComplete();
                }
                catch (Exception e)
                {
                    channel.Writer.TryComplete(e);
                }
            });
            var resp = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StreamContent(new ChannelStream(channel.Reader, aborted)),
            };
            resp.Content.Headers.ContentType = MediaTypeHeaderValue.Parse("text/event-stream");
            return Task.FromResult(resp);
        };

    private static HttpResponseMessage Answer(HttpStatusCode status, string contentType, string body, string[] headers)
    {
        var resp = new HttpResponseMessage(status) { Content = new ByteArrayContent(Encoding.UTF8.GetBytes(body)) };
        resp.Content.Headers.ContentType = MediaTypeHeaderValue.Parse(contentType);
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
        return resp;
    }

    private sealed class FakeHandler(FakePlexon server) : HttpMessageHandler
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
