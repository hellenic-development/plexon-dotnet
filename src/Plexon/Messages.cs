using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace Plexon;

/// <summary>The names of Plexon's chat models. The server may add more; a field that holds one is a string.</summary>
public static class Model
{
    /// <summary>The general model, used when none is named.</summary>
    public const string Default = "plexon-1.0";

    /// <summary>The coding model.</summary>
    public const string Code = "plexon-1.0-code";

    /// <summary>
    /// The clinical model. It answers only when Plexon has turned it on for your company; otherwise
    /// the call is refused with <see cref="ErrorKey.ClinicalModelNotEnabled"/> (403) before anything
    /// is spent.
    /// </summary>
    public const string Clinical = "plexon-1.0-clinical";

    /// <summary>
    /// Makes one picture from the conversation, charged as a picture and answered as Markdown.
    /// </summary>
    public const string Image = "plexon-1.0-image";
}

/// <summary>What kind of turn a chat call is.</summary>
public static class Mode
{
    /// <summary>A question and its answer. It is the default.</summary>
    public const string Ask = "ask";

    /// <summary>
    /// Condenses the conversation it is sent. It always answers whole, never as a stream, and carries
    /// no cost on the answer.
    /// </summary>
    public const string Summarizer = "summarizer";
}

/// <summary>The roles of a message.</summary>
public static class Role
{
    /// <summary>A message from the person.</summary>
    public const string User = "user";

    /// <summary>A message from the model.</summary>
    public const string Assistant = "assistant";

    /// <summary>A tool's result given back to the model (<see cref="Message.ToolResult"/>).</summary>
    public const string Tool = "tool";

    /// <summary>
    /// Standing instructions. The server moves a system message into the custom instructions; the
    /// request's persona and instructions are the usual place for them.
    /// </summary>
    public const string System = "system";
}

/// <summary>Values of a chat request's tool choice. A tool's own name is also a value.</summary>
public static class ToolChoice
{
    /// <summary>The model decides whether to call a tool.</summary>
    public const string Auto = "auto";

    /// <summary>The model must call a tool.</summary>
    public const string Required = "required";

    /// <summary>
    /// The model calls none of the tools: it answers in words. Your tools can stay in the request,
    /// so the last pass of a tool loop needs no new tool list.
    /// </summary>
    public const string None = "none";
}

/// <summary>
/// What a message says: a text, or a list of parts when it also carries pictures. It is written as a
/// JSON string, or as a list when it has parts, and reads a string, a list of parts, or null. A
/// string converts to it.
/// </summary>
[JsonConverter(typeof(ContentJsonConverter))]
public readonly struct Content : IEquatable<Content>
{
    private readonly string? _text;
    private readonly ContentPart[]? _parts;

    /// <summary>Makes a content of text.</summary>
    public Content(string text) => _text = string.IsNullOrEmpty(text) ? null : text;

    private Content(ContentPart[] parts) => _parts = parts.Length == 0 ? null : parts;

    /// <summary>Makes a content of text and pictures.</summary>
    public static Content FromParts(params ContentPart[] parts) => new((ContentPart[])(parts ?? []).Clone());

    /// <summary>Makes a content of text.</summary>
    public static implicit operator Content(string text) => new(text);

    /// <summary>The text, empty when the content has parts or nothing.</summary>
    public string Text => _text ?? "";

    /// <summary>The parts, or null when the content is a plain text.</summary>
    public IReadOnlyList<ContentPart>? Parts => _parts;

    /// <summary>True for an empty content, which is left out of a request.</summary>
    public bool IsEmpty => _text is null && _parts is null;

    /// <summary>The text, with the text parts joined when there are parts.</summary>
    public override string ToString()
    {
        if (_parts is null)
        {
            return Text;
        }
        var b = new StringBuilder();
        foreach (var p in _parts)
        {
            b.Append(p.Text);
        }
        return b.ToString();
    }

    /// <summary>Two contents are equal when they hold the same text, or equal parts in the same order.</summary>
    public bool Equals(Content other) =>
        _text == other._text && (_parts ?? []).AsSpan().SequenceEqual(other._parts ?? []);

    /// <inheritdoc/>
    public override bool Equals(object? obj) => obj is Content c && Equals(c);

    /// <inheritdoc/>
    public override int GetHashCode()
    {
        var h = new HashCode();
        h.Add(_text);
        foreach (var p in _parts ?? [])
        {
            h.Add(p);
        }
        return h.ToHashCode();
    }

    /// <summary>Compares two contents.</summary>
    public static bool operator ==(Content left, Content right) => left.Equals(right);

    /// <summary>Compares two contents.</summary>
    public static bool operator !=(Content left, Content right) => !left.Equals(right);
}

/// <summary>Reads and writes a <see cref="Content"/>: a string, a list of parts, or null.</summary>
internal sealed class ContentJsonConverter : JsonConverter<Content>
{
    public override bool HandleNull => true;

    public override Content Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        reader.TokenType switch
        {
            JsonTokenType.Null => default,
            JsonTokenType.String => new Content(reader.GetString()!),
            JsonTokenType.StartArray => Content.FromParts(JsonSerializer.Deserialize(ref reader, PlexonJsonContext.Default.ContentPartArray) ?? []),
            _ => throw new JsonException("plexon: a message's content must be a string, a list of parts, or null"),
        };

    public override void Write(Utf8JsonWriter writer, Content value, JsonSerializerOptions options)
    {
        if (value.Parts is { Count: > 0 } parts)
        {
            JsonSerializer.Serialize(writer, (ContentPart[])[.. parts], PlexonJsonContext.Default.ContentPartArray);
            return;
        }
        writer.WriteStringValue(value.Text);
    }
}

/// <summary>One part of a message that mixes text and pictures.</summary>
public sealed record ContentPart
{
    /// <summary><c>text</c> or <c>image_url</c>.</summary>
    [JsonPropertyName("type")]
    public string Type { get; init; } = "";

    /// <summary>The text of a text part.</summary>
    [JsonPropertyName("text")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Text { get; init => field = string.IsNullOrEmpty(value) ? null : value; }

    /// <summary>The picture of an image part.</summary>
    [JsonPropertyName("image_url")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ImageUrl? ImageUrl { get; init; }

    /// <summary>A text part.</summary>
    public static ContentPart TextPart(string text) => new() { Type = "text", Text = text };

    /// <summary>A picture part from a data URI or an https link.</summary>
    public static ContentPart ImagePart(string url) => new() { Type = "image_url", ImageUrl = new ImageUrl { Url = url } };
}

/// <summary>A picture in a message: a data URI or an https link, as JPEG, PNG, GIF or WebP.</summary>
public sealed record ImageUrl
{
    /// <summary>The data URI or the link.</summary>
    [JsonPropertyName("url")]
    public string Url { get; init; } = "";
}

/// <summary>One entry of a conversation.</summary>
public sealed record Message
{
    /// <summary>Who says it (<see cref="Plexon.Role"/>).</summary>
    [JsonPropertyName("role")]
    public string Role { get; init; } = "";

    /// <summary>What the message says. An empty content is left out of the request.</summary>
    [JsonPropertyName("content")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public Content Content { get; init; }

    /// <summary>The tool's name, on a tool message. Empty is null.</summary>
    [JsonPropertyName("name")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Name { get; init => field = string.IsNullOrEmpty(value) ? null : value; }

    /// <summary>
    /// The calls of an earlier answer, sent back as received on the assistant message that made them.
    /// An empty list is null.
    /// </summary>
    [JsonPropertyName("tool_calls")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<ToolCall>? ToolCalls { get; init => field = value is { Count: 0 } ? null : value; }

    /// <summary>The id of the call a tool message answers. Empty is null.</summary>
    [JsonPropertyName("tool_call_id")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ToolCallId { get; init => field = string.IsNullOrEmpty(value) ? null : value; }

    /// <summary>The model's reasoning, optional. Empty is null.</summary>
    [JsonPropertyName("reasoning")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Reasoning { get; init => field = string.IsNullOrEmpty(value) ? null : value; }

    /// <summary>The model's reasoning items, optional. When you keep them, send them back as received.</summary>
    [JsonPropertyName("reasoning_items")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public JsonElement? ReasoningItems { get; init; }

    /// <summary>A user message.</summary>
    public static Message UserText(string text) => new() { Role = Plexon.Role.User, Content = text };

    /// <summary>A user message of text and pictures.</summary>
    public static Message UserParts(params ContentPart[] parts) => new() { Role = Plexon.Role.User, Content = Content.FromParts(parts) };

    /// <summary>An assistant message.</summary>
    public static Message AssistantText(string text) => new() { Role = Plexon.Role.Assistant, Content = text };

    /// <summary>The message that gives a tool's result back to the model.</summary>
    public static Message ToolResult(ToolCall call, string result)
    {
        ArgumentNullException.ThrowIfNull(call);
        return new() { Role = Plexon.Role.Tool, ToolCallId = call.Id, Name = call.Function.Name, Content = result };
    }
}

/// <summary>
/// A tool of yours the model may call. The chat route never runs a tool: the call comes back in the
/// answer, your server runs it, and the next call sends the result (<see cref="Message.ToolResult"/>).
/// </summary>
public sealed record Tool
{
    /// <summary>The tool's name.</summary>
    [JsonPropertyName("name")]
    public string Name { get; init; } = "";

    /// <summary>What the tool does, for the model.</summary>
    [JsonPropertyName("description")]
    public string Description { get; init; } = "";

    /// <summary>
    /// A JSON Schema of the arguments. A tool whose schema cannot be read is dropped by the server
    /// without a word. A chat call refuses a tool whose schema was never set, before anything is sent.
    /// </summary>
    [JsonPropertyName("inputSchema")]
    public JsonElement InputSchema { get; init; }
}

/// <summary>The model asking for a tool.</summary>
public sealed record ToolCall
{
    /// <summary>The call's id, which the tool result names.</summary>
    [JsonPropertyName("id")]
    public string Id { get; init; } = "";

    /// <summary><c>function</c>.</summary>
    [JsonPropertyName("type")]
    public string Type { get; init; } = "";

    /// <summary>The tool's name and arguments. A <c>null</c> on the wire reads as an empty one, as Go reads it.</summary>
    [JsonPropertyName("function")]
    public FunctionCall Function { get; init => field = value ?? new(); } = new();

    /// <summary>Reads the call's arguments. No arguments read as an empty object.</summary>
    /// <param name="typeInfo">The type's JSON metadata, from your own <c>JsonSerializerContext</c>.</param>
    /// <exception cref="JsonException">The arguments are not a JSON document of that type.</exception>
    public T? DecodeArguments<T>(JsonTypeInfo<T> typeInfo) =>
        JsonSerializer.Deserialize(ArgumentsOrEmpty(), typeInfo);

    /// <summary>The call's arguments as a parsed JSON value. No arguments read as an empty object.</summary>
    /// <exception cref="JsonException">The arguments are not a JSON document.</exception>
    public JsonElement GetArguments()
    {
        using var doc = JsonDocument.Parse(ArgumentsOrEmpty());
        return doc.RootElement.Clone();
    }

    /// <summary>
    /// Checks the call's arguments against <paramref name="tool"/>'s <see cref="Tool.InputSchema"/>.
    /// Arguments that are empty, or hold only space, tab, CR and LF, are read as <c>{}</c>. That is
    /// narrower than <see cref="DecodeArguments{T}"/>, which reads arguments of any white space as
    /// <c>{}</c>. No marker or code fence is taken off. Nothing calls it for you, and a tool whose schema it cannot read is
    /// still sent with a chat call.
    /// </summary>
    /// <param name="tool">The tool the call names.</param>
    /// <exception cref="PlexonSchemaMismatchException">The arguments do not match; its <see cref="PlexonSchemaMismatchException.Response"/> is null.</exception>
    /// <exception cref="PlexonUnsupportedSchemaException">The check cannot read the tool's schema, or the schema is not a JSON object.</exception>
    public void CheckArguments(Tool tool)
    {
        ArgumentNullException.ThrowIfNull(tool);
        CompiledSchema schema;
        try
        {
            if (tool.InputSchema.ValueKind != JsonValueKind.Object)
            {
                throw SchemaRefusedException.NotSchema("");
            }
            schema = CompiledSchema.Compile(tool.InputSchema);
        }
        catch (SchemaRefusedException e)
        {
            throw PlexonUnsupportedSchemaException.ForTool(tool.Name, e.Message);
        }
        var args = SchemaDocument.TrimAscii(Function.Arguments);
        if (schema.Check(args.Length == 0 ? "{}" : args) is { Count: > 0 } problems)
        {
            throw new PlexonSchemaMismatchException(null, problems);
        }
    }

    private string ArgumentsOrEmpty() =>
        string.IsNullOrWhiteSpace(Function.Arguments) ? "{}" : Function.Arguments;
}

/// <summary>Names the tool and carries its arguments.</summary>
public sealed record FunctionCall
{
    /// <summary>The tool's name. A <c>null</c> on the wire reads as empty.</summary>
    [JsonPropertyName("name")]
    public string Name { get; init => field = value ?? ""; } = "";

    /// <summary>The arguments: a JSON document in a string, not an object. A <c>null</c> on the wire reads as empty.</summary>
    [JsonPropertyName("arguments")]
    public string Arguments { get; init => field = value ?? ""; } = "";
}
