using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.ExceptionServices;
using System.Text.Json;

namespace Plexon;

/// <summary>One event the reader found: its data, or the closing marker.</summary>
internal readonly record struct SseEvent(byte[]? Data, bool Done);

/// <summary>
/// Reads the server's event stream: <c>data:</c> lines (with or without a space after the colon),
/// events separated by a blank line, <c>:</c> comment lines as keep-alives, <c>data:[DONE]</c> at
/// the end of a stream that finished well. It sets no cap on a line, because one slice of a song is
/// a long base64 string.
/// </summary>
internal sealed class SseReader(Stream body)
{
    private static ReadOnlySpan<byte> DataPrefix => "data:"u8;
    private static ReadOnlySpan<byte> DoneMarker => "[DONE]"u8;

    private readonly byte[] _buf = new byte[64 * 1024];
    private int _start;
    private int _end;
    private bool _eof;

    /// <summary>
    /// Answers the data of the next event, or <see cref="SseEvent.Done"/> at the closing marker. An
    /// input that ends anywhere else throws <see cref="PlexonStreamCutException"/>. A failure of the
    /// body's own read is thrown as it is, for the stream to classify.
    /// </summary>
    internal async ValueTask<SseEvent> NextAsync(CancellationToken cancellationToken)
    {
        var data = new ArrayBufferWriter<byte>();
        var have = false;
        while (true)
        {
            var (line, whole) = await ReadLineAsync(cancellationToken).ConfigureAwait(false);
            var span = TrimLineEnd(line.WrittenSpan);
            if (!whole && span.Length > 0 && !IsDoneLine(span))
            {
                // The input stopped in the middle of a line: half an event.
                throw new PlexonStreamCutException();
            }
            if (span.Length > 0)
            {
                if (span[0] == (byte)':')
                {
                    // keep-alive
                }
                else if (span.StartsWith(DataPrefix))
                {
                    var v = span[DataPrefix.Length..];
                    if (v.Length > 0 && v[0] == (byte)' ')
                    {
                        v = v[1..];
                    }
                    if (have)
                    {
                        data.Write("\n"u8);
                    }
                    data.Write(v);
                    have = true;
                }
            }
            else if (whole && have)
            {
                break;
            }
            if (!whole)
            {
                if (!have)
                {
                    throw new PlexonStreamCutException();
                }
                break;
            }
        }
        return data.WrittenSpan.SequenceEqual(DoneMarker) ? new SseEvent(null, true) : new SseEvent(data.WrittenSpan.ToArray(), false);
    }

    /// <summary>
    /// Reads one line without its <c>\n</c>. <c>whole</c> is false when the input ended before a
    /// <c>\n</c>; the line then holds whatever came before the end, possibly nothing.
    /// </summary>
    private async ValueTask<(ArrayBufferWriter<byte> Line, bool Whole)> ReadLineAsync(CancellationToken cancellationToken)
    {
        var line = new ArrayBufferWriter<byte>();
        while (true)
        {
            var pending = _buf.AsSpan(_start, _end - _start);
            var nl = pending.IndexOf((byte)'\n');
            if (nl >= 0)
            {
                line.Write(pending[..nl]);
                _start += nl + 1;
                return (line, true);
            }
            line.Write(pending);
            _start = _end = 0;
            if (_eof)
            {
                return (line, false);
            }
            var n = await body.ReadAsync(_buf, cancellationToken).ConfigureAwait(false);
            if (n == 0)
            {
                _eof = true;
            }
            _end = n;
        }
    }

    private static ReadOnlySpan<byte> TrimLineEnd(ReadOnlySpan<byte> line)
    {
        var n = line.Length;
        while (n > 0 && line[n - 1] is (byte)'\r' or (byte)'\n')
        {
            n--;
        }
        return line[..n];
    }

    /// <summary>Reports the closing marker's line, with or without the space.</summary>
    private static bool IsDoneLine(ReadOnlySpan<byte> line)
    {
        if (!line.StartsWith(DataPrefix))
        {
            return false;
        }
        var rest = line[DataPrefix.Length..];
        if (rest.Length > 0 && rest[0] == (byte)' ')
        {
            rest = rest[1..];
        }
        return rest.SequenceEqual(DoneMarker);
    }
}

/// <summary>Turns one event, by its type and its raw JSON, into an event of the stream; false skips it.</summary>
internal delegate bool StreamDecoder<TEvent>(string type, byte[] data, [MaybeNullWhen(false)] out TEvent ev);

/// <summary>Runs once after the closing marker and may answer one last event.</summary>
internal delegate bool StreamAtEnd<TEvent>([MaybeNullWhen(false)] out TEvent ev);

/// <summary>
/// An event stream that has opened: the response with its headers, its body, and the cancellation
/// source that tears the request down. A <see cref="PlexonStream{TEvent}"/> takes it over.
/// </summary>
internal sealed record StreamOpening(
    string Path,
    HttpResponseMessage Response,
    Stream Body,
    CancellationTokenSource Cancel,
    CancellationToken CallToken,
    TimeSpan IdleTimeout,
    long MaxJsonBody);

/// <summary>
/// A call that answers in events. Read it with <c>await foreach</c>, and dispose it:
/// <code>
/// await using var stream = await account.ChatStreamAsync(request);
/// await foreach (var ev in stream) { ... }
/// </code>
/// A failure is thrown out of the loop: a <see cref="PlexonException"/> the server sent,
/// a <see cref="PlexonStreamCutException"/> (a lost connection included), a
/// <see cref="PlexonIdleTimeoutException"/>, an <see cref="OperationCanceledException"/> when you
/// cancelled, or a <see cref="JsonException"/> about an event that could not be read. Reading again
/// after a failure throws it again. The stream is closed when the loop ends, early or not.
/// <para>
/// Closing a stream that is still running does not stop a paid call on the server: it is finished
/// and charged. A stream is not safe for concurrent use.
/// </para>
/// </summary>
/// <typeparam name="TEvent">The kind of event the call answers.</typeparam>
public class PlexonStream<TEvent> : IAsyncEnumerable<TEvent>, IAsyncDisposable
{
    private readonly StreamOpening _opening;
    private readonly IdleBody _body;
    private readonly SseReader _sse;
    private readonly Queue<TEvent> _queue = new();
    private ExceptionDispatchInfo? _failure;
    private bool _done;
    private bool _complete;
    private bool _released;

    /// <summary>Takes over an opened stream. <paramref name="decode"/> may instead be set later.</summary>
    internal PlexonStream(StreamOpening opening, StreamDecoder<TEvent>? decode = null)
    {
        _opening = opening;
        Decode = decode;
        Marketplaces = PlexonClient.Marketplaces(opening.Response.Headers);
        _body = new IdleBody(opening.Body, opening.IdleTimeout, opening.Cancel);
        _sse = new SseReader(_body);
    }

    /// <summary>
    /// The marketplaces the call was served with, from the X-Plexon-Marketplaces header: null when
    /// the server sent none, empty when it sent an empty one.
    /// </summary>
    public IReadOnlyList<string>? Marketplaces { get; }

    /// <summary>Turns one event into a <typeparamref name="TEvent"/>; it answers false for an event of no use.</summary>
    internal StreamDecoder<TEvent>? Decode { get; set; }

    /// <summary>When set, runs once after the closing marker and may answer one last event.</summary>
    internal StreamAtEnd<TEvent>? AtEnd { get; set; }

    /// <summary>
    /// Whether the answer is an event stream. Chat answers plain JSON to a streamed request in some
    /// modes: read it with <see cref="ReadWholeBodyAsync"/>, <see cref="Enqueue"/> its events, then
    /// <see cref="MarkDone"/>.
    /// </summary>
    internal bool IsEventStream =>
        _opening.Response.Content.Headers.ContentType?.MediaType?.StartsWith("text/event-stream", StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>
    /// The HTTP response, for its headers. Not named <c>Response</c>, so it is never confused with
    /// the answer a derived stream gathers (<see cref="ChatStream.GetResponse"/>).
    /// </summary>
    internal HttpResponseMessage HttpResponse => _opening.Response;

    /// <summary>The event the last successful <see cref="MoveNextAsync"/> read.</summary>
    internal TEvent Current { get; private set; } = default!;

    /// <summary>The failure that stopped the stream, or null.</summary>
    internal Exception? Failure => _failure?.SourceException;

    /// <summary>
    /// Whether the answer ended whole: the closing marker was read, or <see cref="MarkDone"/> ran.
    /// A stream the caller disposed early is done but not complete.
    /// </summary>
    internal bool Complete => _complete;

    /// <summary>The body under its idle timer. A test fires the timer by hand.</summary>
    internal IdleBody Body => _body;

    /// <summary>Adds an event that is delivered before anything still to be read.</summary>
    internal void Enqueue(TEvent ev) => _queue.Enqueue(ev);

    /// <summary>Marks the stream finished (after the queue drains) and releases the body.</summary>
    internal void MarkDone()
    {
        _done = true;
        _complete = true;
        Release();
    }

    /// <summary>
    /// Reads the whole body of an answer that is not an event stream, under the same idle timeout and
    /// cancellation as the events, and at most the cap on a plain answer.
    /// </summary>
    internal async Task<byte[]> ReadWholeBodyAsync(CancellationToken cancellationToken)
    {
        using var reg = Link(cancellationToken);
        var max = _opening.MaxJsonBody;
        using var ms = new MemoryStream();
        var buf = new byte[64 * 1024];
        try
        {
            while (true)
            {
                var n = await _body.ReadAsync(buf, CancellationToken.None).ConfigureAwait(false);
                if (n == 0)
                {
                    return ms.ToArray();
                }
                ms.Write(buf, 0, n);
                if (ms.Length > max)
                {
                    throw new InvalidDataException(string.Create(CultureInfo.InvariantCulture, $"plexon: read {_opening.Path}: the answer is larger than {max} bytes"));
                }
            }
        }
        catch (Exception e) when (e is not InvalidDataException)
        {
            throw Fail(e, cancellationToken);
        }
    }

    /// <summary>
    /// Reads the next event into <see cref="Current"/>. It answers false at the end of the stream and
    /// throws the failure that stopped it, every time it is called after one.
    /// </summary>
    internal async ValueTask<bool> MoveNextAsync(CancellationToken cancellationToken)
    {
        if (_queue.TryDequeue(out var queued))
        {
            Current = queued;
            return true;
        }
        _failure?.Throw();
        if (_done)
        {
            return false;
        }
        using var reg = Link(cancellationToken);
        while (true)
        {
            SseEvent ev;
            try
            {
                ev = await _sse.NextAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception e)
            {
                throw Fail(e, cancellationToken);
            }
            if (ev.Done)
            {
                _done = true;
                _complete = true;
                Release();
                if (AtEnd is { } atEnd && atEnd(out var last))
                {
                    Current = last;
                    return true;
                }
                return false;
            }
            var data = ev.Data!;
            string type;
            try
            {
                type = ReadType(data);
            }
            catch (JsonException e)
            {
                throw Fail(new JsonException("plexon: an event that is not JSON: " + e.Message, e), cancellationToken);
            }
            if (type == "error")
            {
                throw Fail(PlexonErrors.FromEvent(data), cancellationToken);
            }
            var decode = Decode ?? throw new InvalidOperationException("plexon: the stream has no decoder");
            bool ok;
            TEvent? next;
            try
            {
                ok = decode(type, data, out next);
            }
            catch (Exception e)
            {
                // Any failure of the decoder stops the stream; only a JSON one is reworded.
                throw Fail(e is JsonException ? new JsonException($"plexon: decode {type} event: {e.Message}", e) : e, cancellationToken);
            }
            if (ok)
            {
                Current = next!;
                return true;
            }
        }
    }

    /// <summary>
    /// Classifies what stopped the stream, keeps it, releases the body and answers it for throwing:
    /// the server's error as it is; a cancellation by the caller; the idle timeout; a transport
    /// failure as a cut around it. The caller's cancellation is checked before the timer, so a cancel
    /// that lands as the timer fires is reported as the cancel it is.
    /// </summary>
    private Exception Fail(Exception e, CancellationToken moveToken)
    {
        Exception err = e switch
        {
            PlexonException => e,
            _ when _opening.CallToken.IsCancellationRequested => new OperationCanceledException("plexon: the call was cancelled", e, _opening.CallToken),
            _ when moveToken.IsCancellationRequested => new OperationCanceledException("plexon: the call was cancelled", e, moveToken),
            _ when _body.Fired => new PlexonIdleTimeoutException(),
            PlexonStreamCutException or JsonException => e,
            IOException or HttpRequestException or OperationCanceledException or ObjectDisposedException => new PlexonStreamCutException(e),
            _ => e,
        };
        _failure = ExceptionDispatchInfo.Capture(err);
        Release();
        return err;
    }

    /// <summary>Lets a token of one read tear the request down, as the call's own token does.</summary>
    private CancellationTokenRegistration Link(CancellationToken cancellationToken) =>
        cancellationToken.CanBeCanceled
            ? cancellationToken.UnsafeRegister(static s => ((IdleBody)s!).CancelRequest(), _body)
            : default;

    /// <summary>Answers the <c>type</c> of an event: the data must be a JSON object, or null.</summary>
    private static string ReadType(byte[] data)
    {
        var r = new Utf8JsonReader(data);
        if (!r.Read())
        {
            throw new JsonException("empty data");
        }
        var type = "";
        if (r.TokenType == JsonTokenType.Null)
        {
            // As Go reads a null into a struct: no fields.
        }
        else if (r.TokenType != JsonTokenType.StartObject)
        {
            throw new JsonException("the data is not a JSON object");
        }
        else
        {
            while (r.Read() && r.TokenType == JsonTokenType.PropertyName)
            {
                var isType = r.ValueTextEquals("type"u8);
                r.Read();
                if (isType)
                {
                    type = r.TokenType switch
                    {
                        JsonTokenType.String => r.GetString()!,
                        JsonTokenType.Null => "",
                        _ => throw new JsonException("the type is not a string"),
                    };
                }
                r.Skip();
            }
        }
        // Read to the end, so that trailing garbage is refused as Go refuses it.
        while (r.Read())
        {
        }
        return type;
    }

    /// <summary>
    /// Answers the events. The token cancels the read that waits; the stream is then gone. The stream
    /// is closed when the loop ends.
    /// </summary>
    public IAsyncEnumerator<TEvent> GetAsyncEnumerator(CancellationToken cancellationToken = default) =>
        new Enumerator(this, cancellationToken);

    /// <summary>
    /// Ends the call and releases the connection. It does not stop a paid call on the server: it is
    /// finished and charged. To stop a read that is waiting in another task, cancel its token instead.
    /// </summary>
    public ValueTask DisposeAsync()
    {
        _done = true;
        Release();
        GC.SuppressFinalize(this);
        return ValueTask.CompletedTask;
    }

    private void Release()
    {
        if (_released)
        {
            return;
        }
        _released = true;
        _body.Dispose();
        _opening.Response.Dispose();
        _opening.Cancel.Dispose();
    }

    private sealed class Enumerator(PlexonStream<TEvent> stream, CancellationToken cancellationToken) : IAsyncEnumerator<TEvent>
    {
        public TEvent Current => stream.Current;

        public ValueTask<bool> MoveNextAsync() => stream.MoveNextAsync(cancellationToken);

        public ValueTask DisposeAsync() => stream.DisposeAsync();
    }
}

/// <summary>
/// A response body that gives up when a read has waited for the idle timeout with nothing arriving.
/// Giving up cancels the request, and the failed read is then reported as
/// <see cref="PlexonIdleTimeoutException"/> by the stream.
/// <para>
/// The clock runs only while a read is waiting. Time the caller spends between two reads, with
/// events already there for it, is not the server's silence.
/// </para>
/// </summary>
internal sealed class IdleBody : Stream
{
    private readonly Stream _inner;
    private readonly TimeSpan _idle;
    private readonly CancellationTokenSource _cancel;
    private readonly Timer? _timer;
    private volatile bool _fired;
    private bool _disposed;

    internal IdleBody(Stream inner, TimeSpan idle, CancellationTokenSource cancel)
    {
        _inner = inner;
        _idle = idle;
        _cancel = cancel;
        if (idle > TimeSpan.Zero)
        {
            _timer = new Timer(static s => ((IdleBody)s!).Fire(), this, Timeout.Infinite, Timeout.Infinite);
        }
    }

    /// <summary>True once the idle timeout gave up on a read.</summary>
    internal bool Fired => _fired;

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

    /// <summary>Reads under the request's own token; the caller's token is linked into it already.</summary>
    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _timer?.Change(_idle, Timeout.InfiniteTimeSpan);
        try
        {
            return await _inner.ReadAsync(buffer, _cancel.Token).ConfigureAwait(false);
        }
        finally
        {
            _timer?.Change(Timeout.Infinite, Timeout.Infinite);
        }
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override int Read(byte[] buffer, int offset, int count) =>
        ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

    public override void Flush()
    {
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_disposed)
        {
            _disposed = true;
            _timer?.Dispose();
            CancelRequest();
            _inner.Dispose();
        }
        base.Dispose(disposing);
    }

    /// <summary>Gives up on the waiting read: what the timer does. A test calls it by hand.</summary>
    internal void Fire()
    {
        _fired = true;
        CancelRequest();
    }

    internal void CancelRequest()
    {
        try
        {
            _cancel.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // The stream was already released.
        }
    }
}
