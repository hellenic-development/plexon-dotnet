using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Plexon;

/// <summary>Asks for one picture.</summary>
public sealed record ImageRequest
{
    /// <summary>Describes the picture, 1 to 32,000 characters.</summary>
    public string Prompt { get; init; } = "";

    /// <summary>
    /// One of 1:1, 16:9, 9:16, 4:3, 3:4, 3:2, 2:3, 21:9. Empty leaves the choice to the model.
    /// </summary>
    public string? AspectRatio { get; init; }

    /// <summary><c>1K</c> (the default) or <c>2K</c>.</summary>
    public string? Resolution { get; init; }

    /// <summary>
    /// Up to 6 data URIs (<see cref="Media.DataUri"/>) of JPEG, PNG or WebP pictures, 10 MB each and
    /// 40 MB together. A link is refused.
    /// </summary>
    public IReadOnlyList<string>? ReferenceImages { get; init; }

    internal HttpContent ToBody() => PlexonJson.Body(w =>
    {
        w.WriteStartObject();
        w.WriteString("prompt", Prompt);
        MediaJson.WriteString(w, "aspect_ratio", AspectRatio);
        MediaJson.WriteString(w, "resolution", Resolution);
        MediaJson.WriteList(w, "reference_images", ReferenceImages);
        w.WriteEndObject();
    });
}

/// <summary>A finished picture.</summary>
public sealed record Image
{
    /// <summary>
    /// A temporary link on a host outside Plexon. Download the picture at once
    /// (<see cref="Media.DownloadAsync(string, Stream, CancellationToken)"/>).
    /// </summary>
    [JsonPropertyName("url")]
    public string Url { get; init; } = "";

    /// <summary>The prompt as the model read it.</summary>
    [JsonPropertyName("revised_prompt")]
    public string RevisedPrompt { get; init; } = "";

    /// <summary>The picture's size in pixels, such as <c>880x1184</c>.</summary>
    [JsonPropertyName("size")]
    public string Size { get; init; } = "";

    /// <summary>A sentence to pass on when the picture is not quite what was asked for, or empty.</summary>
    [JsonPropertyName("notice")]
    public string Notice { get; init; } = "";

    /// <summary>The charge.</summary>
    [JsonPropertyName("metered")]
    public Metered? Metered { get; init; }

    /// <summary>
    /// The marketplaces the call was served with, from the X-Plexon-Marketplaces header: null when
    /// the server sent none. Set by <see cref="Account.ImageAsync"/>; null on a stream's done event.
    /// </summary>
    [JsonIgnore]
    public IReadOnlyList<string>? Marketplaces { get; init; }
}

/// <summary>The first event of a picture.</summary>
public sealed record ImageStart
{
    /// <summary>The resolution the picture is made at.</summary>
    [JsonPropertyName("resolution")]
    public string Resolution { get; init; } = "";

    /// <summary>The aspect ratio the picture is made at.</summary>
    [JsonPropertyName("aspect_ratio")]
    public string AspectRatio { get; init; } = "";

    /// <summary>How many reference pictures were read.</summary>
    [JsonPropertyName("references")]
    public int References { get; init; }
}

/// <summary>One event of a picture: <see cref="Start"/> first, then <see cref="Done"/>. Exactly one is set.</summary>
public sealed record ImageEvent
{
    /// <summary>The start, on the first event.</summary>
    public ImageStart? Start { get; init; }

    /// <summary>The finished picture, on the last event.</summary>
    public Image? Done { get; init; }
}

/// <summary>Asks for one clip.</summary>
public sealed record VideoRequest
{
    /// <summary>Describes the clip, up to 7,000 characters. It is required unless <see cref="FirstFrame"/> is sent.</summary>
    public string? Prompt { get; init; }

    /// <summary>4 to 15 seconds. Zero leaves the default of 6.</summary>
    public int Duration { get; init; }

    /// <summary><c>768P</c> (the default) or <c>2K</c>.</summary>
    public string? Resolution { get; init; }

    /// <summary>One of 21:9, 16:9, 4:3, 1:1, 3:4, 9:16, adaptive.</summary>
    public string? AspectRatio { get; init; }

    /// <summary>The first frame: an https link or a data URI, 20 MB at most.</summary>
    public string? FirstFrame { get; init; }

    /// <summary>The last frame: an https link or a data URI, 20 MB at most.</summary>
    public string? LastFrame { get; init; }

    /// <summary>Up to 9 links or data URIs.</summary>
    public IReadOnlyList<string>? ReferenceImages { get; init; }

    /// <summary>Up to 3 data URIs of mp4 or quicktime, 15 seconds in total. A link is refused.</summary>
    public IReadOnlyList<string>? ReferenceVideos { get; init; }

    /// <summary>Up to 3 links or data URIs.</summary>
    public IReadOnlyList<string>? ReferenceAudio { get; init; }

    internal HttpContent ToBody() => PlexonJson.Body(w =>
    {
        w.WriteStartObject();
        MediaJson.WriteString(w, "prompt", Prompt);
        MediaJson.WriteInt(w, "duration", Duration);
        MediaJson.WriteString(w, "resolution", Resolution);
        MediaJson.WriteString(w, "aspect_ratio", AspectRatio);
        MediaJson.WriteString(w, "first_frame", FirstFrame);
        MediaJson.WriteString(w, "last_frame", LastFrame);
        MediaJson.WriteList(w, "reference_images", ReferenceImages);
        MediaJson.WriteList(w, "reference_videos", ReferenceVideos);
        MediaJson.WriteList(w, "reference_audio", ReferenceAudio);
        w.WriteEndObject();
    });
}

/// <summary>A finished clip.</summary>
public sealed record Video
{
    /// <summary>
    /// A temporary link on a host outside Plexon. Download the clip at once
    /// (<see cref="Media.DownloadAsync(string, Stream, CancellationToken)"/>).
    /// </summary>
    [JsonPropertyName("url")]
    public string Url { get; init; } = "";

    /// <summary>A still of the clip, when one was made.</summary>
    [JsonPropertyName("cover_url")]
    public string CoverUrl { get; init; } = "";

    /// <summary>The charge.</summary>
    [JsonPropertyName("metered")]
    public Metered? Metered { get; init; }

    /// <summary>
    /// The marketplaces the call was served with, from the X-Plexon-Marketplaces header: null when
    /// the server sent none. Set by <see cref="Account.VideoAsync"/>; null on a stream's done event.
    /// </summary>
    [JsonIgnore]
    public IReadOnlyList<string>? Marketplaces { get; init; }
}

/// <summary>The first event of a clip.</summary>
public sealed record VideoStart
{
    /// <summary>The clip's length in seconds.</summary>
    [JsonPropertyName("duration")]
    public int Duration { get; init; }

    /// <summary>The resolution the clip is made at.</summary>
    [JsonPropertyName("resolution")]
    public string Resolution { get; init; } = "";

    /// <summary>The aspect ratio the clip is made at.</summary>
    [JsonPropertyName("aspect_ratio")]
    public string AspectRatio { get; init; } = "";

    /// <summary>Set when the clip is paid from credits.</summary>
    [JsonPropertyName("on_credits")]
    public bool OnCredits { get; init; }
}

/// <summary>Arrives about every 10 seconds while a clip is made.</summary>
public sealed record VideoProgress
{
    /// <summary><c>Queued</c>, then <c>Processing</c>.</summary>
    public string Status { get; init; } = "";

    /// <summary>How long the clip has been in the works.</summary>
    public TimeSpan Elapsed { get; init; }
}

/// <summary>
/// One event of a clip: <see cref="Start"/>, some <see cref="Progress"/>, then <see cref="Done"/>.
/// Exactly one is set.
/// </summary>
public sealed record VideoEvent
{
    /// <summary>The start, on the first event.</summary>
    public VideoStart? Start { get; init; }

    /// <summary>The progress, on the events in between.</summary>
    public VideoProgress? Progress { get; init; }

    /// <summary>The finished clip, on the last event.</summary>
    public Video? Done { get; init; }
}

/// <summary><c>video_progress</c> as the server writes it.</summary>
internal sealed class VideoProgressWire
{
    [JsonPropertyName("status")]
    public string Status { get; init; } = "";

    [JsonPropertyName("elapsed_ms")]
    public long ElapsedMs { get; init; }
}

public sealed partial class Account
{
    /// <summary>Starts a picture and answers its events. Read the stream and dispose it.</summary>
    /// <param name="request">The picture.</param>
    /// <param name="cancellationToken">Cancels the call, the stream's reads included.</param>
    /// <exception cref="PlexonException">The server refused the call before the stream opened.</exception>
    public async Task<PlexonStream<ImageEvent>> ImageStreamAsync(ImageRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var opening = await OpenStreamAsync("/api/v1/image", request.ToBody(), cancellationToken).ConfigureAwait(false);
        return new PlexonStream<ImageEvent>(opening, DecodeImage);
    }

    private static bool DecodeImage(string type, byte[] data, [MaybeNullWhen(false)] out ImageEvent ev)
    {
        ev = type switch
        {
            "image_start" => new ImageEvent { Start = MediaJson.Read(data, PlexonJsonContext.Default.ImageStart) },
            "image_done" => new ImageEvent { Done = MediaJson.Read(data, PlexonJsonContext.Default.Image) },
            _ => null,
        };
        return ev is not null;
    }

    /// <summary>
    /// Makes a picture and waits for it. A picture is priced before it starts, and the call is never
    /// retried: an error after the stream opened may still have been charged.
    /// </summary>
    /// <param name="request">The picture.</param>
    /// <param name="cancellationToken">Cancels the wait. The picture may still be made and charged.</param>
    /// <exception cref="PlexonException">The server refused the call, or failed it in the stream.</exception>
    /// <exception cref="PlexonStreamCutException">The stream ended before the picture was done.</exception>
    public async Task<Image> ImageAsync(ImageRequest request, CancellationToken cancellationToken = default)
    {
        var stream = await ImageStreamAsync(request, cancellationToken).ConfigureAwait(false);
        var (done, marketplaces) = await MediaJson.WaitAsync(stream, ev => ev.Done, null, cancellationToken).ConfigureAwait(false);
        return done with { Marketplaces = marketplaces };
    }

    /// <summary>Starts a clip and answers its events. Read the stream and dispose it.</summary>
    /// <param name="request">The clip.</param>
    /// <param name="cancellationToken">Cancels the call, the stream's reads included.</param>
    /// <exception cref="PlexonException">The server refused the call before the stream opened.</exception>
    public async Task<PlexonStream<VideoEvent>> VideoStreamAsync(VideoRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var opening = await OpenStreamAsync("/api/v1/video", request.ToBody(), cancellationToken).ConfigureAwait(false);
        return new PlexonStream<VideoEvent>(opening, DecodeVideo);
    }

    private static bool DecodeVideo(string type, byte[] data, [MaybeNullWhen(false)] out VideoEvent ev)
    {
        switch (type)
        {
            case "video_start":
                ev = new VideoEvent { Start = MediaJson.Read(data, PlexonJsonContext.Default.VideoStart) };
                return true;
            case "video_progress":
                var p = MediaJson.Read(data, PlexonJsonContext.Default.VideoProgressWire);
                ev = new VideoEvent { Progress = new VideoProgress { Status = p.Status, Elapsed = TimeSpan.FromTicks(p.ElapsedMs * TimeSpan.TicksPerMillisecond) } };
                return true;
            case "video_done":
                ev = new VideoEvent { Done = MediaJson.Read(data, PlexonJsonContext.Default.Video) };
                return true;
            default:
                ev = null;
                return false;
        }
    }

    /// <summary>
    /// Makes a clip and waits for it, which takes minutes. Bound the wait with the cancellation token,
    /// never with an HTTP client timeout. A clip is priced before it starts and is finished and
    /// charged even if you stop waiting.
    /// </summary>
    /// <param name="request">The clip.</param>
    /// <param name="cancellationToken">Cancels the wait. The clip is still made and charged.</param>
    /// <exception cref="PlexonException">The server refused the call, or failed it in the stream.</exception>
    /// <exception cref="PlexonStreamCutException">The stream ended before the clip was done.</exception>
    public async Task<Video> VideoAsync(VideoRequest request, CancellationToken cancellationToken = default)
    {
        var stream = await VideoStreamAsync(request, cancellationToken).ConfigureAwait(false);
        var (done, marketplaces) = await MediaJson.WaitAsync(stream, ev => ev.Done, null, cancellationToken).ConfigureAwait(false);
        return done with { Marketplaces = marketplaces };
    }
}
