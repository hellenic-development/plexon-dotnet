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

/// <summary>Writes request bodies the way the Go library does.</summary>
internal static class PlexonJson
{
    private static readonly JsonWriterOptions WireWriter = new()
    {
        // Quotes as \" and other text as UTF-8, as Go writes them, not as " and \uXXXX: a
        // Greek prompt stays a third of the size. The body goes to the API, never into HTML.
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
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
