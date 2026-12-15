using System.Buffers.Binary;
using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace Plexon;

/// <summary>Helpers for the media calls: data URIs, streamed wav files, and the download of a finished picture or clip.</summary>
public static class Media
{
    /// <summary>
    /// Answers <paramref name="data"/> as a data URI of the given type, such as <c>image/jpeg</c>.
    /// Pictures in a chat message and the references of a picture or a clip take this form.
    /// </summary>
    /// <param name="mimeType">The type of the data, such as <c>image/png</c>.</param>
    /// <param name="data">The bytes.</param>
    public static string DataUri(string mimeType, ReadOnlySpan<byte> data) =>
        "data:" + mimeType + ";base64," + Convert.ToBase64String(data);

    /// <summary>
    /// Writes the real sizes into the header of a wav that was streamed, whose header holds
    /// placeholders. It changes <paramref name="wav"/> in place and answers false when the bytes are
    /// not a wav it understands.
    /// </summary>
    /// <param name="wav">The whole file.</param>
    public static bool FixWavHeader(Span<byte> wav)
    {
        if (wav.Length < 12 || !wav[..4].SequenceEqual("RIFF"u8) || !wav[8..12].SequenceEqual("WAVE"u8))
        {
            return false;
        }
        BinaryPrimitives.WriteUInt32LittleEndian(wav[4..8], (uint)(wav.Length - 8));
        // Long arithmetic: a chunk size is read as 32 bits unsigned and can run far past the end.
        for (long off = 12; off + 8 <= wav.Length;)
        {
            var at = (int)off;
            long size = BinaryPrimitives.ReadUInt32LittleEndian(wav[(at + 4)..(at + 8)]);
            if (wav[at..(at + 4)].SequenceEqual("data"u8))
            {
                BinaryPrimitives.WriteUInt32LittleEndian(wav[(at + 4)..(at + 8)], (uint)(wav.Length - at - 8));
                return true;
            }
            if (off + 8 + size > wav.Length)
            {
                return false;
            }
            off += 8 + size + (size % 2);
        }
        return false;
    }

    /// <summary>
    /// Copies a finished picture or clip from its temporary link to <paramref name="destination"/>,
    /// through a client the library keeps for this, which follows redirects and has no timeout of
    /// its own. The link is on a host outside Plexon and takes no key, so this sends none.
    /// It sets no size limit and no idle timeout, so a slow link holds the download until the token
    /// is cancelled.
    /// </summary>
    /// <param name="url">The link, such as <see cref="Image.Url"/>.</param>
    /// <param name="destination">Where the bytes go. It is not disposed.</param>
    /// <param name="cancellationToken">Cancels the download.</param>
    /// <returns>How many bytes were copied.</returns>
    /// <exception cref="ArgumentException">The link is not an absolute http or https address.</exception>
    /// <exception cref="HttpRequestException">The link answered a status other than 200, or could not be reached.</exception>
    public static Task<long> DownloadAsync(string url, Stream destination, CancellationToken cancellationToken = default) =>
        DownloadAsync(DownloadClient.Value, url, destination, cancellationToken);

    /// <summary>
    /// Copies a finished picture or clip from its temporary link to <paramref name="destination"/>,
    /// through your own client. The link is on a host outside Plexon and takes no key, so this sends
    /// none of its own; a header you put in the client's <see cref="HttpClient.DefaultRequestHeaders"/>
    /// still goes out.
    /// </summary>
    /// <param name="http">The client to send with. It is not disposed.</param>
    /// <param name="url">The link, such as <see cref="Image.Url"/>.</param>
    /// <param name="destination">Where the bytes go. It is not disposed.</param>
    /// <param name="cancellationToken">Cancels the download.</param>
    /// <returns>How many bytes were copied.</returns>
    /// <exception cref="ArgumentException">The link is not an absolute http or https address.</exception>
    /// <exception cref="HttpRequestException">The link answered a status other than 200, or could not be reached.</exception>
    public static async Task<long> DownloadAsync(HttpClient http, string url, Stream destination, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(destination);
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new ArgumentException("plexon: download: the link is not an absolute http or https address", nameof(url));
        }
        // Built here, apart from the client's own send: no Authorization, no X-Plexon-* header.
        using var req = new HttpRequestMessage(HttpMethod.Get, uri);
        using var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        if (resp.StatusCode != HttpStatusCode.OK)
        {
            var status = ((int)resp.StatusCode).ToString(CultureInfo.InvariantCulture);
            if (!string.IsNullOrEmpty(resp.ReasonPhrase))
            {
                status += " " + resp.ReasonPhrase;
            }
            throw new HttpRequestException("plexon: download: the link answered " + status, null, resp.StatusCode);
        }
        return await CopyBodyAsync(resp.Content, destination, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Copies the body of a response whose headers alone were read to <paramref name="destination"/>,
    /// one buffer at a time, so a large body is never held whole. It answers how many bytes it
    /// wrote. The destination is written from where it stands and is neither moved nor disposed. A
    /// read or a write that fails is thrown as it is, with the bytes before it already written.
    /// A <paramref name="tail"/> is shown each piece once it is written, for the caller that has to
    /// judge the body by how it ends.
    /// </summary>
    internal static async Task<long> CopyBodyAsync(HttpContent content, Stream destination, CancellationToken cancellationToken, ZipTail? tail = null)
    {
        var body = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await using (body.ConfigureAwait(false))
        {
            var buffer = new byte[81920];
            long total = 0;
            int n;
            while ((n = await body.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
            {
                await destination.WriteAsync(buffer.AsMemory(0, n), cancellationToken).ConfigureAwait(false);
                tail?.Add(buffer.AsSpan(0, n));
                total += n;
            }
            return total;
        }
    }

    /// <summary>
    /// The client of <see cref="DownloadAsync(string, Stream, CancellationToken)"/>: no timeout of its
    /// own (a clip can be large; bound the download with its token) and redirects followed, because
    /// the link is on a CDN. It is made on first use and kept for the life of the process.
    /// </summary>
    private static readonly Lazy<HttpClient> DownloadClient = new(() => new HttpClient(new SocketsHttpHandler
    {
        AllowAutoRedirect = true,
        AutomaticDecompression = DecompressionMethods.All,
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
    })
    {
        Timeout = Timeout.InfiniteTimeSpan,
    });
}

/// <summary>Writes the keys of a media body the way Go's <c>omitempty</c> does: an empty value is left out.</summary>
internal static class MediaJson
{
    /// <summary>Reads one event's JSON; the data <c>null</c> reads as an empty value, as Go reads it.</summary>
    internal static T Read<T>(byte[] data, JsonTypeInfo<T> typeInfo)
        where T : new() =>
        JsonSerializer.Deserialize(data, typeInfo) ?? new T();

    /// <summary>
    /// Reads a media stream to its end and disposes it, for the calls that wait: it keeps the last
    /// done event and hands every event to <paramref name="each"/> on the way. A stream that ended
    /// well with no done event throws <see cref="PlexonStreamCutException"/>.
    /// </summary>
    internal static async Task<(TDone Done, IReadOnlyList<string>? Marketplaces)> WaitAsync<TEvent, TDone>(
        PlexonStream<TEvent> stream, Func<TEvent, TDone?> done, Action<TEvent>? each, CancellationToken cancellationToken)
        where TDone : class
    {
        try
        {
            TDone? last = null;
            while (await stream.MoveNextAsync(cancellationToken).ConfigureAwait(false))
            {
                each?.Invoke(stream.Current);
                last = done(stream.Current) ?? last;
            }
            return (last ?? throw new PlexonStreamCutException(), stream.Marketplaces);
        }
        finally
        {
            await stream.DisposeAsync().ConfigureAwait(false);
        }
    }

    internal static void WriteString(Utf8JsonWriter w, string name, string? value)
    {
        if (!string.IsNullOrEmpty(value))
        {
            w.WriteString(name, value);
        }
    }

    internal static void WriteInt(Utf8JsonWriter w, string name, int value)
    {
        if (value != 0)
        {
            w.WriteNumber(name, value);
        }
    }

    internal static void WriteBool(Utf8JsonWriter w, string name, bool value)
    {
        if (value)
        {
            w.WriteBoolean(name, true);
        }
    }

    internal static void WriteList(Utf8JsonWriter w, string name, IReadOnlyList<string>? values)
    {
        if (values is not { Count: > 0 })
        {
            return;
        }
        w.WriteStartArray(name);
        foreach (var v in values)
        {
            w.WriteStringValue(v);
        }
        w.WriteEndArray();
    }
}
