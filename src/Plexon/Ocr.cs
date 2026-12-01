using System.Buffers;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Plexon;

/// <summary>Names the file <see cref="Account.OcrAsync"/> reads. Set File or Url, not both.</summary>
public sealed record OcrRequest
{
    /// <summary>
    /// The file's bytes: a PDF, a Word or PowerPoint file, or a picture (PNG, JPEG, WebP, GIF, BMP,
    /// TIFF), at most <see cref="Account.MaxOcrFileBytes"/>. The format is read from the content.
    /// </summary>
    public ReadOnlyMemory<byte> File { get; init; }

    /// <summary>The file's name, such as <c>scan.pdf</c>. Optional.</summary>
    public string? FileName { get; init; }

    /// <summary>
    /// The file's address instead of its bytes. It must be on the public web and answer a plain GET
    /// with no sign-in, so a signed link from your storage works and a link behind a login does not.
    /// The file may be up to 100 MB and must download within 90 seconds.
    /// </summary>
    public string? Url { get; init; }

    /// <summary>
    /// The most characters of text to return for the whole document, 1,000 to 2,000,000. Null is
    /// the server's default, 200,000. It bounds the answer, not the charge.
    /// </summary>
    public int? MaxChars { get; init; }
}

/// <summary>The text of one page.</summary>
public sealed record OcrPage
{
    /// <summary>The page's number in the file, starting at 1.</summary>
    [JsonPropertyName("page")]
    public int Page { get; init; }

    /// <summary>The page's text.</summary>
    [JsonPropertyName("text")]
    public string Text { get; init; } = "";

    /// <summary>True when this page's text is not whole.</summary>
    [JsonPropertyName("truncated")]
    public bool Truncated { get; init; }
}

/// <summary>The text of a document.</summary>
public sealed record OcrResult
{
    /// <summary>
    /// How many pages were read, and charged. It can be more than the count of
    /// <see cref="Pages"/>: pages past <see cref="OcrRequest.MaxChars"/> are left out of the answer.
    /// </summary>
    [JsonPropertyName("page_count")]
    public int PageCount { get; init; }

    /// <summary>The pages in order.</summary>
    [JsonPropertyName("pages")]
    public IReadOnlyList<OcrPage> Pages { get; init => field = value ?? []; } = [];

    /// <summary>True when <see cref="OcrRequest.MaxChars"/> cut the answer.</summary>
    [JsonPropertyName("truncated")]
    public bool Truncated { get; init; }

    /// <summary>The length of the whole text in characters. Set only when the answer was cut.</summary>
    [JsonPropertyName("total_chars")]
    public int TotalChars { get; init; }

    /// <summary>The pages' text in order, a blank line between two pages.</summary>
    [JsonIgnore]
    public string Text => string.Join("\n\n", Pages.Select(p => p.Text));
}

/// <summary>
/// A hosted tool saying it could not do what was asked: a file it cannot read, an address it cannot
/// reach, arguments it does not take. <see cref="Exception.Message"/> is the tool's own sentence.
/// Nothing was charged for the call.
/// <para>
/// The call reached the tool and the tool answered, so <see cref="PlexonException.Status"/> is 200
/// and <see cref="PlexonException.Key"/> is empty. A refusal before the tool ran (no credits, a
/// rate limit) and a failure of the tool on the server are a plain <see cref="PlexonException"/>.
/// </para>
/// </summary>
public sealed class PlexonToolException : PlexonException
{
    /// <summary>Makes the error of <paramref name="tool"/> with the tool's sentence.</summary>
    public PlexonToolException(string tool, string message)
        : base(200, "", message)
    {
        Tool = tool ?? "";
    }

    /// <summary>The tool's name, such as <c>plexon_ocr</c>.</summary>
    public string Tool { get; }
}

public sealed partial class Account
{
    /// <summary>
    /// The name of the hosted tool that reads the text of a document or a picture.
    /// <see cref="OcrAsync"/> calls it for you; the name is for offering the tool to a model, or for
    /// <see cref="CallHostedToolAsync"/>.
    /// </summary>
    public const string OcrTool = "plexon_ocr";

    /// <summary>
    /// The largest file <see cref="OcrRequest.File"/> may hold, 45 MB. A larger file, up to 100 MB,
    /// goes by address in <see cref="OcrRequest.Url"/>.
    /// </summary>
    public const int MaxOcrFileBytes = 45 << 20;

    /// <summary>
    /// Reads the text of a document or a picture: a scanned PDF, a photo of a page, a screenshot, a
    /// Word or PowerPoint file, up to 1,000 pages.
    /// <para>
    /// It costs 0.036 credits for each page that was read, 36 credits for 1,000 pages, also for the
    /// pages <see cref="OcrRequest.MaxChars"/> leaves out of the answer. A file that could not be
    /// read, a download that failed and a call Plexon refused cost nothing. The answer does not
    /// carry the cost: it is one row of the account's history, with the task <c>ocr</c> and a note
    /// that says how many pages. Pay as you go accounts only.
    /// </para>
    /// <para>
    /// A long file can take three minutes to read, and up to 350 seconds with a slow download in
    /// front, so do not cancel sooner. A call you cancel still runs to its end on Plexon and is
    /// charged for the pages it read.
    /// </para>
    /// <para>
    /// The file goes to a text recognition service outside Plexon, and Plexon keeps no copy of it
    /// or of the text. The text is what was on the page: treat it as you treat what a customer
    /// writes, since a document can hold words meant to steer a model.
    /// </para>
    /// </summary>
    /// <param name="request">The file, by its bytes or by its address.</param>
    /// <param name="cancellationToken">Cancels the wait. The call still runs to its end on Plexon.</param>
    /// <exception cref="ArgumentException">
    /// The request holds neither a file nor an address, or both, or a file over
    /// <see cref="MaxOcrFileBytes"/>. Nothing was sent.
    /// </exception>
    /// <exception cref="PlexonToolException">
    /// The tool could not read the file (damaged, protected by a password, too many pages, not a
    /// format it takes, an address that is not public). The message is the tool's sentence.
    /// </exception>
    /// <exception cref="PlexonException">
    /// The call was refused before the tool ran, with the key
    /// <see cref="ErrorKey.FeatureNotIncluded"/> (403), <see cref="ErrorKey.CreditsExhausted"/> (402),
    /// <see cref="ErrorKey.CreditsInUse"/> (429), <see cref="ErrorKey.CreditsUnavailable"/> (503),
    /// <see cref="ErrorKey.RateLimited"/> (429, also when the server is reading too many large files
    /// at once: wait as <see cref="PlexonException.RetryAfter"/> says) or <c>request_too_large</c>
    /// (413); or the tool failed on the server.
    /// </exception>
    public async Task<OcrResult> OcrAsync(OcrRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var url = request.Url?.Trim() ?? "";
        var hasFile = !request.File.IsEmpty;
        if (!hasFile && url.Length == 0)
        {
            throw new ArgumentException("plexon: OCR needs a File or a Url", nameof(request));
        }
        if (hasFile && url.Length != 0)
        {
            throw new ArgumentException("plexon: OCR takes a File or a Url, not both", nameof(request));
        }
        if (request.File.Length > MaxOcrFileBytes)
        {
            throw new ArgumentException($"plexon: the file is {request.File.Length} bytes, over the {MaxOcrFileBytes} a call can carry; send its address in Url instead", nameof(request));
        }

        var output = await CallHostedToolAsync(OcrTool, OcrArguments(request, url), cancellationToken).ConfigureAwait(false);
        if (output.IsError)
        {
            throw new PlexonToolException(OcrTool, output.Text);
        }
        if (output.StructuredContent is not { ValueKind: JsonValueKind.Object } structured)
        {
            throw new JsonException($"plexon: decode {OcrTool} result: the answer has no structured content");
        }
        OcrResult? result;
        try
        {
            result = structured.Deserialize(PlexonJsonContext.Default.OcrResult);
        }
        catch (JsonException e)
        {
            throw new JsonException($"plexon: decode {OcrTool} result: {e.Message}", e);
        }
        return result ?? throw new JsonException($"plexon: decode {OcrTool} result: the result is null");
    }

    /// <summary>
    /// The tool's arguments as a JSON object, the file as standard base64. Written by hand so the
    /// bytes are encoded once, straight into the buffer the request is made from.
    /// </summary>
    private static JsonElement OcrArguments(OcrRequest request, string url)
    {
        var buffer = new ArrayBufferWriter<byte>(request.File.Length / 3 * 4 + 256);
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            if (!request.File.IsEmpty)
            {
                w.WriteBase64String("file", request.File.Span);
            }
            if (!string.IsNullOrEmpty(request.FileName))
            {
                w.WriteString("filename", request.FileName);
            }
            if (url.Length != 0)
            {
                w.WriteString("url", url);
            }
            if (request.MaxChars is { } max)
            {
                w.WriteNumber("max_chars", max);
            }
            w.WriteEndObject();
        }
        using var doc = JsonDocument.Parse(buffer.WrittenMemory);
        return doc.RootElement.Clone();
    }
}
