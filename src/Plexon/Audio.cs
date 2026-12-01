using System.Diagnostics.CodeAnalysis;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Plexon;

/// <summary>The format of a song.</summary>
public sealed record AudioOptions
{
    /// <summary><c>mp3</c> (the default) or <c>wav</c>.</summary>
    public string? Format { get; init; }

    /// <summary>16000, 24000, 32000 or 44100 (the default).</summary>
    public int SampleRate { get; init; }

    /// <summary>32000, 64000, 128000 or 256000 (the default).</summary>
    public int Bitrate { get; init; }
}

/// <summary>Asks for one song. At least one of <see cref="Style"/> and <see cref="Lyrics"/> is needed.</summary>
public sealed record MusicRequest
{
    /// <summary>Describes the music, up to 2,000 characters.</summary>
    public string? Style { get; init; }

    /// <summary>Up to 3,500 characters, with <c>[verse]</c>, <c>[chorus]</c> and <c>[bridge]</c> tags.</summary>
    public string? Lyrics { get; init; }

    /// <summary>Makes a song with no voice. It needs <see cref="Style"/> and cannot go with a reference.</summary>
    public bool Instrumental { get; init; }

    /// <summary>An https link to a recording to cover.</summary>
    public string? ReferenceUrl { get; init; }

    /// <summary>A recording as plain base64, not a data URI, up to 20 MB.</summary>
    public string? ReferenceBase64 { get; init; }

    /// <summary>Sings with the account's cloned voice. It needs <see cref="Lyrics"/>.</summary>
    public bool UseMyVoice { get; init; }

    /// <summary>The format of the song, or null for the defaults.</summary>
    public AudioOptions? Audio { get; init; }

    internal HttpContent ToBody() => PlexonJson.Body(w =>
    {
        w.WriteStartObject();
        MediaJson.WriteString(w, "style", Style);
        MediaJson.WriteString(w, "lyrics", Lyrics);
        MediaJson.WriteBool(w, "instrumental", Instrumental);
        MediaJson.WriteString(w, "reference_url", ReferenceUrl);
        MediaJson.WriteString(w, "reference_base64", ReferenceBase64);
        MediaJson.WriteBool(w, "use_my_voice", UseMyVoice);
        if (Audio is { } a)
        {
            w.WriteStartObject("audio");
            MediaJson.WriteString(w, "format", a.Format);
            MediaJson.WriteInt(w, "sample_rate", a.SampleRate);
            MediaJson.WriteInt(w, "bitrate", a.Bitrate);
            w.WriteEndObject();
        }
        w.WriteEndObject();
    });
}

/// <summary>Describes a finished song.</summary>
public record MusicInfo
{
    /// <summary>The song's format: <c>mp3</c> or <c>wav</c>.</summary>
    [JsonPropertyName("format")]
    public string Format { get; init; } = "";

    /// <summary>How long the song plays.</summary>
    [JsonIgnore]
    public TimeSpan Duration { get; init; }

    /// <summary>The song's length on the wire, in milliseconds.</summary>
    [JsonInclude]
    [JsonPropertyName("duration_ms")]
    internal long DurationMs
    {
        get => Duration.Ticks / TimeSpan.TicksPerMillisecond;
        init => Duration = TimeSpan.FromTicks(value * TimeSpan.TicksPerMillisecond);
    }

    /// <summary>The sample rate, in samples a second.</summary>
    [JsonPropertyName("sample_rate")]
    public int SampleRate { get; init; }

    /// <summary>The bitrate, in bits a second.</summary>
    [JsonPropertyName("bitrate")]
    public int Bitrate { get; init; }

    /// <summary>How many channels the song has.</summary>
    [JsonPropertyName("channels")]
    public int Channels { get; init; }

    /// <summary>The size of the whole file, in bytes.</summary>
    [JsonPropertyName("size_bytes")]
    public int SizeBytes { get; init; }

    /// <summary>The charge.</summary>
    [JsonPropertyName("metered")]
    public Metered? Metered { get; init; }
}

/// <summary>A finished song with its audio.</summary>
public sealed record Song : MusicInfo
{
    internal Song(MusicInfo info, byte[] audio, IReadOnlyList<string>? marketplaces)
        : base(info)
    {
        Audio = audio;
        Marketplaces = marketplaces;
    }

    /// <summary>The whole file. A wav's header already holds the real sizes.</summary>
    public byte[] Audio { get; init; }

    /// <summary>
    /// The marketplaces the call was served with, from the X-Plexon-Marketplaces header: null when
    /// the server sent none.
    /// </summary>
    public IReadOnlyList<string>? Marketplaces { get; init; }
}

/// <summary>One piece of a streamed recording. Slices are numbered from 1 and are joined in that order.</summary>
public sealed record AudioSlice
{
    /// <summary>The slice's number, from 1.</summary>
    public int Seq { get; init; }

    /// <summary>The slice's bytes.</summary>
    public byte[] Data { get; init; } = [];
}

/// <summary>The first event of a song.</summary>
public sealed record MusicStart
{
    /// <summary>The song's format.</summary>
    [JsonPropertyName("format")]
    public string Format { get; init; } = "";

    /// <summary>Set when the song covers a reference.</summary>
    [JsonPropertyName("cover")]
    public bool Cover { get; init; }
}

/// <summary>
/// One event of a song: <see cref="Start"/>, the <see cref="Audio"/> slices, then <see cref="Done"/>.
/// Exactly one is set.
/// </summary>
public sealed record MusicEvent
{
    /// <summary>The start, on the first event.</summary>
    public MusicStart? Start { get; init; }

    /// <summary>One slice of the audio.</summary>
    public AudioSlice? Audio { get; init; }

    /// <summary>What the finished song is, on the last event.</summary>
    public MusicInfo? Done { get; init; }
}

/// <summary>Asks for a text to be read aloud.</summary>
public sealed record SpeechRequest
{
    /// <summary>1 to 5,000 characters.</summary>
    public string Text { get; init; } = "";

    /// <summary>An id from <see cref="Account.GetVoicesAsync"/>. Empty is the default voice.</summary>
    public string? Voice { get; init; }

    /// <summary>0.5 to 2. Zero leaves the default of 1.</summary>
    public double Speed { get; init; }

    /// <summary>-12 to 12.</summary>
    public int Pitch { get; init; }

    /// <summary>One of happy, sad, angry, fearful, disgusted, surprised, calm, fluent, whisper.</summary>
    public string? Emotion { get; init; }

    /// <summary><c>mp3</c> (the default), <c>wav</c>, <c>pcm</c> or <c>flac</c>.</summary>
    public string? Format { get; init; }

    /// <summary><c>standard</c> (the default) or <c>hd</c>.</summary>
    public string? Quality { get; init; }

    internal HttpContent ToBody(bool stream) => PlexonJson.Body(w =>
    {
        w.WriteStartObject();
        w.WriteString("text", Text);
        MediaJson.WriteString(w, "voice", Voice);
        if (Speed != 0)
        {
            w.WriteNumber("speed", Speed);
        }
        MediaJson.WriteInt(w, "pitch", Pitch);
        MediaJson.WriteString(w, "emotion", Emotion);
        MediaJson.WriteString(w, "format", Format);
        MediaJson.WriteString(w, "quality", Quality);
        MediaJson.WriteBool(w, "stream", stream);
        w.WriteEndObject();
    });
}

/// <summary>A finished reading.</summary>
public sealed record Speech
{
    /// <summary>The voice that read it.</summary>
    public string Voice { get; init; } = "";

    /// <summary>The audio's format.</summary>
    public string Format { get; init; } = "";

    /// <summary>How many characters were read, which the call is charged by.</summary>
    public int Characters { get; init; }

    /// <summary>The charge.</summary>
    public Metered? Metered { get; init; }

    /// <summary>The whole file.</summary>
    public byte[] Audio { get; init; } = [];

    /// <summary>
    /// The marketplaces the call was served with, from the X-Plexon-Marketplaces header: null when
    /// the server sent none.
    /// </summary>
    public IReadOnlyList<string>? Marketplaces { get; init; }
}

/// <summary>A whole reading as the server writes it.</summary>
internal sealed class SpeechWire
{
    [JsonPropertyName("voice")]
    public string Voice { get; init; } = "";

    [JsonPropertyName("format")]
    public string Format { get; init; } = "";

    [JsonPropertyName("characters")]
    public int Characters { get; init; }

    [JsonPropertyName("metered")]
    public Metered? Metered { get; init; }

    [JsonPropertyName("audio_base64")]
    public string AudioBase64 { get; init => field = value ?? ""; } = "";
}

/// <summary>The first event of a streamed reading.</summary>
public sealed record SpeechStart
{
    /// <summary>The voice that reads.</summary>
    [JsonPropertyName("voice")]
    public string Voice { get; init; } = "";

    /// <summary>The audio's format.</summary>
    [JsonPropertyName("format")]
    public string Format { get; init; } = "";

    /// <summary>The sample rate, in samples a second.</summary>
    [JsonPropertyName("sample_rate")]
    public int SampleRate { get; init; }

    /// <summary>How many channels the audio has.</summary>
    [JsonPropertyName("channels")]
    public int Channels { get; init; }
}

/// <summary>The last event of a streamed reading.</summary>
public sealed record SpeechUsage
{
    /// <summary>How many characters were read, which the call is charged by.</summary>
    [JsonPropertyName("characters")]
    public int Characters { get; init; }

    /// <summary>The charge.</summary>
    [JsonPropertyName("metered")]
    public Metered? Metered { get; init; }
}

/// <summary>
/// One event of a streamed reading: <see cref="Start"/>, the <see cref="Audio"/> slices, then
/// <see cref="Usage"/>. Exactly one is set.
/// </summary>
public sealed record SpeechEvent
{
    /// <summary>The start, on the first event.</summary>
    public SpeechStart? Start { get; init; }

    /// <summary>One slice of the audio.</summary>
    public AudioSlice? Audio { get; init; }

    /// <summary>The count and the charge, on the last event.</summary>
    public SpeechUsage? Usage { get; init; }
}

/// <summary>A voice a reading can use.</summary>
public sealed record Voice
{
    /// <summary>The voice's id, for <see cref="SpeechRequest.Voice"/>.</summary>
    [JsonPropertyName("id")]
    public string Id { get; init; } = "";

    /// <summary>The voice's name.</summary>
    [JsonPropertyName("name")]
    public string Name { get; init; } = "";

    /// <summary>The voice's gender, or empty.</summary>
    [JsonPropertyName("gender")]
    public string Gender { get; init; } = "";

    /// <summary>How the voice sounds, or empty.</summary>
    [JsonPropertyName("style")]
    public string Style { get; init; } = "";

    /// <summary>Marks the voice used when none is named.</summary>
    [JsonPropertyName("default")]
    public bool Default { get; init; }

    /// <summary>Marks the account's own cloned voice.</summary>
    [JsonPropertyName("cloned")]
    public bool Cloned { get; init; }
}

/// <summary><c>{"voices":[...]}</c>.</summary>
internal sealed class VoicesWire
{
    [JsonPropertyName("voices")]
    public List<Voice>? Voices { get; init; }
}

/// <summary>A recording to turn into text.</summary>
public sealed record TranscribeRequest
{
    /// <summary>
    /// The recording, up to 32 MB and about 8 minutes. It is read from where it stands to its end,
    /// and the library does not dispose it.
    /// </summary>
    public Stream? File { get; init; }

    /// <summary>
    /// The recording's name. It must end in the recording's extension, because the server reads the
    /// type from it: .wav, .mp3, .m4a, .flac, .ogg, .oga, .opus, .aac, .aiff or .aif. Only its last
    /// part is sent, never the folders before it.
    /// </summary>
    public string Filename { get; init; } = "";

    /// <summary>An optional hint, such as <c>en</c> or <c>el</c>.</summary>
    public string? Language { get; init; }
}

/// <summary>The text of a recording.</summary>
public sealed record Transcript
{
    /// <summary>The text. It may be empty: a recording with no speech is not an error.</summary>
    [JsonPropertyName("text")]
    public string Text { get; init; } = "";

    /// <summary>The measured length the call was charged by.</summary>
    [JsonIgnore]
    public TimeSpan Duration { get; init; }

    /// <summary>The length on the wire, in seconds.</summary>
    [JsonInclude]
    [JsonPropertyName("duration_seconds")]
    internal double DurationSeconds
    {
        get => Duration.TotalSeconds;
        // As Go's time.Duration(seconds * float64(time.Second)): the fraction past a tick is dropped.
        init => Duration = TimeSpan.FromTicks((long)(value * TimeSpan.TicksPerSecond));
    }

    /// <summary>The hint that was sent, or empty.</summary>
    [JsonPropertyName("language")]
    public string Language { get; init; } = "";

    /// <summary>The charge.</summary>
    [JsonPropertyName("metered")]
    public Metered? Metered { get; init; }

    /// <summary>
    /// The marketplaces the call was served with, from the X-Plexon-Marketplaces header: null when
    /// the server sent none.
    /// </summary>
    [JsonIgnore]
    public IReadOnlyList<string>? Marketplaces { get; init; }
}

/// <summary>One slice of audio as the server writes it.</summary>
internal sealed class AudioFrame
{
    [JsonPropertyName("seq")]
    public int Seq { get; init; }

    [JsonPropertyName("audio_base64")]
    public string AudioBase64 { get; init => field = value ?? ""; } = "";

    /// <summary>
    /// Reads one audio event into a slice. Base64 that does not decode is a
    /// <see cref="JsonException"/> that names the slice's number, so the stream reports it as an
    /// event it could not read.
    /// </summary>
    internal static AudioSlice Slice(byte[] data)
    {
        var f = MediaJson.Read(data, PlexonJsonContext.Default.AudioFrame);
        try
        {
            return new AudioSlice { Seq = f.Seq, Data = Convert.FromBase64String(f.AudioBase64) };
        }
        catch (FormatException e)
        {
            throw new JsonException($"audio slice {f.Seq}: {e.Message}", e);
        }
    }
}

public sealed partial class Account
{
    /// <summary>
    /// Starts a song and answers its events. The audio of a streamed wav carries placeholder sizes in
    /// its header: <see cref="MusicAsync"/> fixes them, and so does <see cref="Media.FixWavHeader"/> on
    /// the joined file.
    /// </summary>
    /// <param name="request">The song.</param>
    /// <param name="cancellationToken">Cancels the call, the stream's reads included.</param>
    /// <exception cref="PlexonException">The server refused the call before the stream opened.</exception>
    public async Task<PlexonStream<MusicEvent>> MusicStreamAsync(MusicRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var opening = await OpenStreamAsync("/api/v1/music", request.ToBody(), cancellationToken).ConfigureAwait(false);
        return new PlexonStream<MusicEvent>(opening, DecodeMusic);
    }

    private static bool DecodeMusic(string type, byte[] data, [MaybeNullWhen(false)] out MusicEvent ev)
    {
        ev = type switch
        {
            "music_start" => new MusicEvent { Start = MediaJson.Read(data, PlexonJsonContext.Default.MusicStart) },
            "music_audio" => new MusicEvent { Audio = AudioFrame.Slice(data) },
            "music_done" => new MusicEvent { Done = MediaJson.Read(data, PlexonJsonContext.Default.MusicInfo) },
            _ => null,
        };
        return ev is not null;
    }

    /// <summary>
    /// Makes a song and waits for it, which takes about as long as the song plays. A song is priced
    /// before it starts and is never retried.
    /// </summary>
    /// <param name="request">The song.</param>
    /// <param name="cancellationToken">Cancels the wait. The song may still be made and charged.</param>
    /// <exception cref="PlexonException">The server refused the call, or failed it in the stream.</exception>
    /// <exception cref="PlexonStreamCutException">The stream ended before the song was done.</exception>
    public async Task<Song> MusicAsync(MusicRequest request, CancellationToken cancellationToken = default)
    {
        var stream = await MusicStreamAsync(request, cancellationToken).ConfigureAwait(false);
        var parts = new List<AudioSlice>();
        var (info, marketplaces) = await MediaJson.WaitAsync(stream, ev => ev.Done, ev =>
        {
            if (ev.Audio is { } a)
            {
                parts.Add(a);
            }
        }, cancellationToken).ConfigureAwait(false);
        var audio = JoinSlices(parts);
        if (info.Format == "wav")
        {
            Media.FixWavHeader(audio);
        }
        return new Song(info, audio, marketplaces);
    }

    /// <summary>Joins audio slices in the order of their numbers.</summary>
    private static byte[] JoinSlices(List<AudioSlice> parts)
    {
        // OrderBy is a stable sort: two slices with one number keep the order they arrived in.
        var slices = parts.OrderBy(s => s.Seq).ToList();
        var n = 0;
        foreach (var s in slices)
        {
            n += s.Data.Length;
        }
        var out_ = new byte[n];
        var at = 0;
        foreach (var s in slices)
        {
            s.Data.CopyTo(out_, at);
            at += s.Data.Length;
        }
        return out_;
    }

    /// <summary>Reads a text aloud and answers the whole recording.</summary>
    /// <param name="request">The text and how to read it.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <exception cref="PlexonException">The server refused the call.</exception>
    /// <exception cref="JsonException">The answer's audio is not base64.</exception>
    public async Task<Speech> SpeakAsync(SpeechRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var call = new PlexonRequest(HttpMethod.Post, "/api/v1/tts") { Content = request.ToBody(stream: false) };
        var (wire, headers) = await CallAsync(call, PlexonJsonContext.Default.SpeechWire, cancellationToken).ConfigureAwait(false);
        byte[] audio;
        try
        {
            audio = Convert.FromBase64String(wire.AudioBase64);
        }
        catch (FormatException e)
        {
            throw new JsonException("plexon: decode speech audio: " + e.Message, e);
        }
        return new Speech
        {
            Voice = wire.Voice,
            Format = wire.Format,
            Characters = wire.Characters,
            Metered = wire.Metered,
            Audio = audio,
            Marketplaces = PlexonClient.Marketplaces(headers),
        };
    }

    /// <summary>
    /// Reads a text aloud and answers the audio in slices, to play while it is made. With the
    /// <c>pcm</c> format (16-bit signed little-endian mono, no header) every slice this stream answers
    /// holds whole samples: the server may cut one in the middle of a sample, and the odd byte is
    /// carried over to the next.
    /// </summary>
    /// <param name="request">The text and how to read it.</param>
    /// <param name="cancellationToken">Cancels the call, the stream's reads included.</param>
    /// <exception cref="PlexonException">The server refused the call before the stream opened.</exception>
    public async Task<PlexonStream<SpeechEvent>> SpeakStreamAsync(SpeechRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var pcm = request.Format == "pcm";
        var opening = await OpenStreamAsync("/api/v1/tts", request.ToBody(stream: true), cancellationToken).ConfigureAwait(false);
        // The odd byte of a pcm slice waits here for the next one. It belongs to this stream alone.
        byte? carry = null;
        return new PlexonStream<SpeechEvent>(opening, (string type, byte[] data, [MaybeNullWhen(false)] out SpeechEvent ev) =>
        {
            ev = null;
            switch (type)
            {
                case "tts_start":
                    ev = new SpeechEvent { Start = MediaJson.Read(data, PlexonJsonContext.Default.SpeechStart) };
                    return true;
                case "tts_audio":
                    var slice = AudioFrame.Slice(data);
                    if (pcm)
                    {
                        var buf = slice.Data;
                        if (carry is { } c)
                        {
                            buf = [c, .. buf];
                            carry = null;
                        }
                        if (buf.Length % 2 == 1)
                        {
                            carry = buf[^1];
                            buf = buf[..^1];
                        }
                        if (buf.Length == 0)
                        {
                            return false;
                        }
                        slice = slice with { Data = buf };
                    }
                    ev = new SpeechEvent { Audio = slice };
                    return true;
                case "tts_usage":
                    ev = new SpeechEvent { Usage = MediaJson.Read(data, PlexonJsonContext.Default.SpeechUsage) };
                    return true;
                default:
                    return false;
            }
        });
    }

    /// <summary>Lists the voices the account can use. It is free.</summary>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <exception cref="PlexonException">The server refused the call.</exception>
    public async Task<IReadOnlyList<Voice>> GetVoicesAsync(CancellationToken cancellationToken = default)
    {
        var (wire, _) = await CallAsync(new PlexonRequest(HttpMethod.Get, "/api/v1/tts/voices"), PlexonJsonContext.Default.VoicesWire, cancellationToken).ConfigureAwait(false);
        return (wire.Voices ?? []).AsReadOnly();
    }

    /// <summary>
    /// Turns a recording into text. It is charged after the call, by the recording's measured length.
    /// </summary>
    /// <param name="request">The recording and its name.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <exception cref="ArgumentException">
    /// The request has no file, or its name has no extension or holds a control character. Nothing was sent.
    /// </exception>
    /// <exception cref="PlexonException">The server refused the call.</exception>
    public async Task<Transcript> TranscribeAsync(TranscribeRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.File is null)
        {
            throw new ArgumentException("plexon: a transcription needs a File", nameof(request));
        }
        if (Path.GetExtension(request.Filename ?? "").Length == 0)
        {
            throw new ArgumentException("plexon: a transcription's Filename needs the recording's extension, such as .mp3", nameof(request));
        }
        // A control character in the name would leave the part with no name on the wire.
        var name = Path.GetFileName(request.Filename) ?? "";
        if (name.AsSpan().ContainsAnyInRange('\0', '\u001f') || name.Contains('\u007f', StringComparison.Ordinal))
        {
            throw new ArgumentException("plexon: a transcription's Filename cannot hold a control character", nameof(request));
        }
        // The parts are written as Go's mime/multipart writes them. .NET's own Add writes
        // name=file; filename=x.mp3; filename*=utf-8''x.mp3, refuses a quote in the name, and
        // encodes other text as =?utf-8?B?...?=, which a Go server reads literally.
        var form = new MultipartFormDataContent
        {
            HeaderEncodingSelector = static (_, _) => Encoding.UTF8,
        };
        var file = new UnownedStreamContent(request.File);
        file.Headers.TryAddWithoutValidation("Content-Disposition", $"form-data; name=\"file\"; filename=\"{EscapeQuotes(name)}\"");
        file.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        form.Add(file);
        if (!string.IsNullOrEmpty(request.Language))
        {
            var language = new ByteArrayContent(Encoding.UTF8.GetBytes(request.Language));
            language.Headers.TryAddWithoutValidation("Content-Disposition", "form-data; name=\"language\"");
            form.Add(language);
        }
        var call = new PlexonRequest(HttpMethod.Post, "/api/v1/transcribe") { Content = form };
        var (tr, headers) = await CallAsync(call, PlexonJsonContext.Default.Transcript, cancellationToken).ConfigureAwait(false);
        return tr with { Marketplaces = PlexonClient.Marketplaces(headers) };
    }

    /// <summary>Escapes a backslash and a quote as Go's mime/multipart does in a quoted file name.</summary>
    private static string EscapeQuotes(string s) => s.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal);
}

/// <summary>
/// The caller's recording as a body, read from where it stands. Unlike StreamContent it never
/// disposes the stream: the request's disposal would otherwise close a stream the caller owns.
/// </summary>
internal sealed class UnownedStreamContent(Stream stream) : HttpContent
{
    protected override Task SerializeToStreamAsync(Stream target, System.Net.TransportContext? context) =>
        stream.CopyToAsync(target);

    protected override Task SerializeToStreamAsync(Stream target, System.Net.TransportContext? context, CancellationToken cancellationToken) =>
        stream.CopyToAsync(target, cancellationToken);

    protected override bool TryComputeLength(out long length)
    {
        if (stream.CanSeek)
        {
            length = stream.Length - stream.Position;
            return true;
        }
        length = 0;
        return false;
    }
}
