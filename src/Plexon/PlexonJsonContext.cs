using System.Buffers;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace Plexon;

/// <summary>
/// The one source-generated JSON context of the library. Every type that goes on or comes off the
/// wire is registered here, so nothing is (de)serialised by reflection and the library stays trim
/// and AOT safe. To add a type, add a <c>[JsonSerializable(typeof(T))]</c> line below and read it
/// back as <c>PlexonJsonContext.Default.T</c>.
/// </summary>
[JsonSourceGenerationOptions(
    GenerationMode = JsonSourceGenerationMode.Metadata,
    PropertyNameCaseInsensitive = false)]
// Account
[JsonSerializable(typeof(Balance))]
// Money
[JsonSerializable(typeof(Amount))]
[JsonSerializable(typeof(Usd))]
[JsonSerializable(typeof(Metered))]
// Messages
[JsonSerializable(typeof(Message))]
[JsonSerializable(typeof(Message[]))]
[JsonSerializable(typeof(Content))]
[JsonSerializable(typeof(ContentPart))]
[JsonSerializable(typeof(ContentPart[]))]
[JsonSerializable(typeof(ImageUrl))]
[JsonSerializable(typeof(Tool))]
[JsonSerializable(typeof(ToolCall))]
[JsonSerializable(typeof(FunctionCall))]
[JsonSerializable(typeof(SchemaProblem))]
// Chat
[JsonSerializable(typeof(ChatWire))]
[JsonSerializable(typeof(ChatResponse))]
[JsonSerializable(typeof(ChatFrame))]
[JsonSerializable(typeof(KnowledgeAskWire))]
[JsonSerializable(typeof(KnowledgeUsage))]
[JsonSerializable(typeof(KnowledgeUsagePassage))]
// Hosted tools
[JsonSerializable(typeof(RpcRequest))]
[JsonSerializable(typeof(RpcResponse))]
[JsonSerializable(typeof(ToolsListResult))]
[JsonSerializable(typeof(HostedTool))]
[JsonSerializable(typeof(ToolOutput))]
[JsonSerializable(typeof(OcrResult))]
// Company
[JsonSerializable(typeof(Company))]
[JsonSerializable(typeof(PoolTopUp))]
[JsonSerializable(typeof(LedgerWire))]
[JsonSerializable(typeof(PoolUsageWire))]
// Accounts
[JsonSerializable(typeof(CreatedAccount))]
[JsonSerializable(typeof(AccountsWire))]
[JsonSerializable(typeof(AccountDetail))]
[JsonSerializable(typeof(AccountTopUp))]
[JsonSerializable(typeof(AllTopUp))]
[JsonSerializable(typeof(KeysWire))]
[JsonSerializable(typeof(IssuedKey))]
[JsonSerializable(typeof(HistoryWire))]
// Desktop access
[JsonSerializable(typeof(DesktopAccess))]
[JsonSerializable(typeof(DesktopGroup))]
[JsonSerializable(typeof(MembersWire))]
// Pictures and clips
[JsonSerializable(typeof(ImageStart))]
[JsonSerializable(typeof(Image))]
[JsonSerializable(typeof(VideoStart))]
[JsonSerializable(typeof(VideoProgressWire))]
[JsonSerializable(typeof(Video))]
// Songs, speech, transcription
[JsonSerializable(typeof(MusicStart))]
[JsonSerializable(typeof(MusicInfo))]
[JsonSerializable(typeof(AudioFrame))]
[JsonSerializable(typeof(SpeechWire))]
[JsonSerializable(typeof(SpeechStart))]
[JsonSerializable(typeof(SpeechUsage))]
[JsonSerializable(typeof(VoicesWire))]
[JsonSerializable(typeof(Transcript))]
// Knowledge
[JsonSerializable(typeof(KnowledgeStore))]
[JsonSerializable(typeof(Knowledge))]
[JsonSerializable(typeof(KnowledgeDocument))]
[JsonSerializable(typeof(KnowledgeStoreDetail))]
[JsonSerializable(typeof(KnowledgeEmptiedWire))]
[JsonSerializable(typeof(OpenAiImportFailure))]
[JsonSerializable(typeof(OpenAiImportResult))]
[JsonSerializable(typeof(KnowledgeMetered))]
[JsonSerializable(typeof(KnowledgeHit))]
[JsonSerializable(typeof(KnowledgeSearchResult))]
[JsonSerializable(typeof(KnowledgePassage))]
[JsonSerializable(typeof(KnowledgeOutlineEntry))]
[JsonSerializable(typeof(KnowledgeDocumentEntry))]
[JsonSerializable(typeof(KnowledgeStoreEntry))]
[JsonSerializable(typeof(KnowledgeReadResult))]
// Raw JSON
[JsonSerializable(typeof(JsonElement))]
internal sealed partial class PlexonJsonContext : JsonSerializerContext
{
}

/// <summary>
/// Escapes a string the way Go's encoding/json does, so a request body is the Go library's byte for
/// byte: <c>"</c> and <c>\</c> with a backslash; <c>\b</c>, <c>\f</c>, <c>\n</c>, <c>\r</c>, <c>\t</c>
/// short; every other control character, <c>&lt;</c>, <c>&gt;</c>, <c>&amp;</c>, U+2028 and U+2029 as
/// <c>\u00xx</c> with lower-case hex; everything else (Greek, an emoji, DEL) as UTF-8.
/// .NET's own encoders differ: the default writes upper-case hex and escapes all non-ASCII, and the
/// relaxed one leaves <c>&lt;</c>, <c>&gt;</c>, <c>&amp;</c> as they are and still escapes characters
/// outside the Basic Multilingual Plane.
/// </summary>
internal sealed class GoJsonEncoder : JavaScriptEncoder
{
    internal static readonly GoJsonEncoder Instance = new();

    private GoJsonEncoder()
    {
    }

    /// <summary><c>\u2028</c> is the longest escape: six characters for one.</summary>
    public override int MaxOutputCharactersPerInputCharacter => 6;

    public override bool WillEncode(int unicodeScalar) =>
        unicodeScalar < 0x20 || unicodeScalar is '"' or '\\' or '<' or '>' or '&' or 0x2028 or 0x2029;

    public override unsafe int FindFirstCharacterToEncode(char* text, int textLength)
    {
        var s = new ReadOnlySpan<char>(text, textLength);
        for (var i = 0; i < s.Length; i++)
        {
            var c = s[i];
            if (char.IsHighSurrogate(c) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]))
            {
                i++;
                continue;
            }
            // A lone surrogate is handed to the encoder, as the built-in encoders do.
            if (char.IsSurrogate(c) || WillEncode(c))
            {
                return i;
            }
        }
        return -1;
    }

    public override unsafe bool TryEncodeUnicodeScalar(int unicodeScalar, char* buffer, int bufferLength, out int numberOfCharactersWritten)
    {
        var dest = new Span<char>(buffer, bufferLength);
        ReadOnlySpan<char> text = unicodeScalar switch
        {
            '"' => "\\\"",
            '\\' => "\\\\",
            '\b' => "\\b",
            '\f' => "\\f",
            '\n' => "\\n",
            '\r' => "\\r",
            '\t' => "\\t",
            _ => default,
        };
        if (text.IsEmpty && WillEncode(unicodeScalar))
        {
            const string hex = "0123456789abcdef";
            Span<char> u = ['\\', 'u', hex[(unicodeScalar >> 12) & 0xF], hex[(unicodeScalar >> 8) & 0xF], hex[(unicodeScalar >> 4) & 0xF], hex[unicodeScalar & 0xF]];
            return Write(u, dest, out numberOfCharactersWritten);
        }
        if (text.IsEmpty)
        {
            Span<char> raw = stackalloc char[2];
            var n = new Rune(unicodeScalar).EncodeToUtf16(raw);
            return Write(raw[..n], dest, out numberOfCharactersWritten);
        }
        return Write(text, dest, out numberOfCharactersWritten);
    }

    private static bool Write(ReadOnlySpan<char> text, Span<char> dest, out int written)
    {
        if (!text.TryCopyTo(dest))
        {
            written = 0;
            return false;
        }
        written = text.Length;
        return true;
    }
}

/// <summary>Writes request bodies the way the Go library does.</summary>
internal static class PlexonJson
{
    private static readonly JsonWriterOptions WireWriter = new()
    {
        // Every string escaped as Go's encoding/json escapes it (GoJsonEncoder), so a body is the
        // Go library's byte for byte: a Greek prompt stays UTF-8 and a third of the size.
        Encoder = GoJsonEncoder.Instance,
    };

    /// <summary>Serialises a value to UTF-8 JSON for the wire.</summary>
    internal static byte[] ToUtf8<T>(T value, JsonTypeInfo<T> typeInfo)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer, WireWriter))
        {
            JsonSerializer.Serialize(writer, value, typeInfo);
        }
        return buffer.WrittenSpan.ToArray();
    }

    /// <summary>Serialises a value to a JSON string for the wire.</summary>
    internal static string ToText<T>(T value, JsonTypeInfo<T> typeInfo) => Encoding.UTF8.GetString(ToUtf8(value, typeInfo));

    /// <summary>
    /// Writes a JSON body by hand, for a body whose keys come and go (a key that is absent and a
    /// key that is null mean two things to the server), and answers it as <c>application/json</c>.
    /// </summary>
    internal static HttpContent Body(Action<Utf8JsonWriter> write)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer, WireWriter))
        {
            write(writer);
        }
        var content = new ByteArrayContent(buffer.WrittenSpan.ToArray());
        content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
        return content;
    }

    /// <summary>Writes a sum of money as a number of dollars with two decimals, or null.</summary>
    internal static void WriteUsd(Utf8JsonWriter writer, string name, Usd? value)
    {
        writer.WritePropertyName(name);
        if (value is { } v)
        {
            writer.WriteRawValue(v.ToString(), skipInputValidation: true);
        }
        else
        {
            writer.WriteNullValue();
        }
    }
}
