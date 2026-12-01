using System.Text.Json;
using System.Text.Json.Serialization;

namespace Plexon;

/// <summary>
/// Tells the model about the user's place and time. The model has no date unless you give one.
/// Empty values are left out of the request.
/// </summary>
public sealed record SystemInfo
{
    /// <summary>
    /// A date as <c>YYYY-MM-DD</c>. Keep it a date: a clock time would change the prompt on every
    /// call and lose the prompt cache.
    /// </summary>
    [JsonPropertyName("date_time")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DateTime { get; init => field = string.IsNullOrEmpty(value) ? null : value; }

    /// <summary>The user's language and region, such as <c>el-GR</c>.</summary>
    [JsonPropertyName("locale")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Locale { get; init => field = string.IsNullOrEmpty(value) ? null : value; }

    /// <summary>The user's time zone, such as <c>Europe/Athens</c>.</summary>
    [JsonPropertyName("timezone")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Timezone { get; init => field = string.IsNullOrEmpty(value) ? null : value; }
}

/// <summary>A worked example the model follows.</summary>
public sealed record Example
{
    /// <summary>What the user says.</summary>
    [JsonPropertyName("input")]
    public string Input { get; init; } = "";

    /// <summary>What the model should answer.</summary>
    [JsonPropertyName("output")]
    public string Output { get; init; } = "";

    /// <summary>An optional name for the example. Empty is left out.</summary>
    [JsonPropertyName("label")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Label { get; init => field = string.IsNullOrEmpty(value) ? null : value; }
}

/// <summary>
/// The web tools the model may use on a turn (<c>web_tools</c>). The model decides whether to use
/// them: a turn that asks may still answer from what it knows. A search answer usually cites its
/// sources, not always.
/// <para>
/// The server refuses with a validation error, before anything is spent, web tools sent with
/// <see cref="ChatRequest.Tools"/>, web tools on a <see cref="Mode.Summarizer"/> call, and
/// <see cref="Deep"/> without <see cref="Search"/>. <see cref="ChatRequest.ToolChoice"/> is ignored on a
/// call that asks for web tools.
/// </para>
/// <para>
/// A turn that asks is answered even when the model that serves it runs no web tools:
/// <see cref="WebUsage.Served"/> is then false and the counts are zero.
/// </para>
/// <para>
/// Turn <see cref="Search"/> and <see cref="ReadUrls"/> on together unless you have a reason not
/// to: with one alone, a question that needs the other is answered in words. On a turn that asks for
/// web tools, send the conversation as text only: with your own tool calls and their results in the
/// history the model searches less often. To reach the web beside tools of your own, offer the
/// hosted tools <c>plexon_web_search</c> and <c>plexon_read_url</c> instead.
/// </para>
/// <para>
/// <see cref="ChatResponse.ToMessage"/> carries the reply as plain text, with no sources or
/// citations. A later turn without web tools does not know an earlier one searched and may withdraw
/// that answer, so keep one setting per conversation. Calls with and without web tools are cached
/// apart. The README's "Searching the web" section lists the rest of what to know.
/// </para>
/// </summary>
public sealed record WebTools
{
    /// <summary>
    /// Lets the model run a search, done by a search service outside Plexon. A plain search is one
    /// search and adds about two seconds.
    /// </summary>
    [JsonPropertyName("search")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Search { get; init; }

    /// <summary>
    /// Reads the links in the last user message. One link per message is read reliably; with several
    /// only some are, and <see cref="WebUsage.Pages"/> and <see cref="ChatResponse.Sources"/> say which
    /// came through. A link that cannot be read is not an error: the model says so, and the attempt
    /// still counts in <see cref="WebUsage.Pages"/>.
    /// </summary>
    [JsonPropertyName("read_urls")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool ReadUrls { get; init; }

    /// <summary>
    /// Makes several searches, opens pages and finds text in them, in one turn. It took 6 to 41
    /// seconds when measured, and every result and opened page is read as input, so it reads more
    /// tokens than a plain search. It needs <see cref="Search"/>.
    /// </summary>
    [JsonPropertyName("deep")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Deep { get; init; }

    /// <summary>Reports whether the value asks for anything.</summary>
    internal bool Asks => Search || ReadUrls || Deep;
}

/// <summary>
/// Names the web tool a <see cref="WebStep"/> used. The server may add a name; an unknown one is
/// still delivered.
/// </summary>
public static class WebToolName
{
    /// <summary>
    /// The search tool: searches, and on a deep search the pages it opens and the text it finds in
    /// them.
    /// </summary>
    public const string Search = "web_search";

    /// <summary>Reads a link of the user's message.</summary>
    public const string ReadUrl = "read_url";
}

/// <summary>
/// What a <see cref="WebStep"/> did. The server may add an action; an unknown one is still
/// delivered.
/// </summary>
public static class WebAction
{
    /// <summary>One search. <see cref="WebStep.Query"/> holds it.</summary>
    public const string Search = "search";

    /// <summary>Opens a page. <see cref="WebStep.Url"/> holds it.</summary>
    public const string OpenPage = "open_page";

    /// <summary>
    /// Looks for a text in a page. <see cref="WebStep.Query"/> holds the text, and
    /// <see cref="WebStep.Url"/> the page when the server knows it.
    /// </summary>
    public const string FindInPage = "find_in_page";

    /// <summary>Reads a link of the user's message. <see cref="WebStep.Url"/> holds it.</summary>
    public const string ReadLink = "read_link";
}

/// <summary>One step the model took on the web, as it happens. A search step with three queries is three steps.</summary>
public sealed record WebStep
{
    /// <summary>The tool (<see cref="WebToolName"/>).</summary>
    [JsonPropertyName("tool")]
    public string Tool { get; init; } = "";

    /// <summary>What the step did (<see cref="WebAction"/>).</summary>
    [JsonPropertyName("action")]
    public string Action { get; init; } = "";

    /// <summary>The search, or the text looked for in a page. Null when none.</summary>
    [JsonPropertyName("query")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Query { get; init => field = string.IsNullOrEmpty(value) ? null : value; }

    /// <summary>The page opened or read. Null when none.</summary>
    [JsonPropertyName("url")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Url { get; init => field = string.IsNullOrEmpty(value) ? null : value; }
}

/// <summary>
/// A page the turn found or read. A page that was read or opened carries its link, with a title
/// when the page has one, and nothing else: a read page can arrive as a link alone.
/// </summary>
public sealed record Source
{
    /// <summary>The page's title, or null.</summary>
    [JsonPropertyName("title")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Title { get; init => field = string.IsNullOrEmpty(value) ? null : value; }

    /// <summary>The page's address. A <c>null</c> on the wire reads as empty.</summary>
    [JsonPropertyName("url")]
    public string Url { get; init => field = value ?? ""; } = "";

    /// <summary>The site's name, on a search result, or null.</summary>
    [JsonPropertyName("site_name")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SiteName { get; init => field = string.IsNullOrEmpty(value) ? null : value; }

    /// <summary>A piece of the page, on a search result, or null.</summary>
    [JsonPropertyName("snippet")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Snippet { get; init => field = string.IsNullOrEmpty(value) ? null : value; }
}

/// <summary>Ties a part of the reply to the page that supports it.</summary>
public sealed record Citation
{
    /// <summary>The page's address.</summary>
    [JsonPropertyName("url")]
    public string Url { get; init; } = "";

    /// <summary>The page's title, or null.</summary>
    [JsonPropertyName("title")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Title { get; init => field = string.IsNullOrEmpty(value) ? null : value; }

    /// <summary>The part of the reply the page supports. It can span several content events.</summary>
    [JsonPropertyName("cited_text")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? CitedText { get; init => field = string.IsNullOrEmpty(value) ? null : value; }
}

/// <summary>Counts what a turn did on the web. It is set only on a turn that asked for web tools.</summary>
public sealed record WebUsage
{
    /// <summary>The searches the turn ran.</summary>
    [JsonPropertyName("searches")]
    public int Searches { get; init; }

    /// <summary>The pages opened or read, a link that could not be read included.</summary>
    [JsonPropertyName("pages")]
    public int Pages { get; init; }

    /// <summary>
    /// False when the model that answered runs no web tools: the turn was answered without them, and
    /// the counts are zero.
    /// </summary>
    [JsonPropertyName("served")]
    public bool Served { get; init; }
}

/// <summary>The token count of a turn.</summary>
public sealed record Usage
{
    /// <summary>The tokens the model read.</summary>
    [JsonPropertyName("prompt_tokens")]
    public int PromptTokens { get; init; }

    /// <summary>The tokens the model wrote.</summary>
    [JsonPropertyName("completion_tokens")]
    public int CompletionTokens { get; init; }

    /// <summary>The two together.</summary>
    [JsonPropertyName("total_tokens")]
    public int TotalTokens { get; init; }

    /// <summary>The prompt's tokens broken down, or null.</summary>
    [JsonPropertyName("prompt_tokens_details")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public PromptTokensDetails? PromptTokensDetails { get; init; }

    /// <summary>
    /// The searches of a turn that asked for web tools, the same as <see cref="WebUsage.Searches"/>.
    /// </summary>
    [JsonPropertyName("web_search_requests")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int WebSearchRequests { get; init; }

    /// <summary>
    /// The pages of a turn that asked for web tools, the same as <see cref="WebUsage.Pages"/>.
    /// </summary>
    [JsonPropertyName("web_fetch_requests")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int WebFetchRequests { get; init; }
}

/// <summary>Breaks the prompt's tokens down.</summary>
public sealed record PromptTokensDetails
{
    /// <summary>The part of the prompt served from cache, which costs less.</summary>
    [JsonPropertyName("cached_tokens")]
    public int CachedTokens { get; init; }
}

/// <summary>
/// <para>
/// Asks for the answer as a JSON document that follows a JSON Schema (<c>response_format</c>). The
/// document is the ordinary reply, in <see cref="ChatResponse.Response"/> or in
/// <see cref="ChatEventType.Content"/> events on a stream. The library does not parse it and the
/// server does not check it against the schema, so parse it and check it yourself. On a call that
/// is not streamed the server takes off a leading <c>&lt;final&gt;</c> marker and a code fence
/// around the document; on a stream the text comes as the model writes it, so strip a fence
/// yourself.
/// </para>
/// <para>
/// The server serves a format when the model behind the call can follow one, and refuses it with
/// <see cref="ErrorKey.ResponseFormatUnsupported"/> (400) otherwise, before anything is spent, never
/// answering in free text. Some models follow a format alone and not beside
/// <see cref="ChatRequest.Tools"/>. The server also refuses, with <see cref="ErrorKey.ValidationError"/>,
/// a format sent with <see cref="ChatRequest.WebTools"/> or on a <see cref="Mode.Summarizer"/> call.
/// </para>
/// </summary>
public sealed class ResponseFormat
{
    private ResponseFormat(string name, JsonElement schema, bool strict)
    {
        Name = name;
        Schema = schema;
        Strict = strict;
    }

    /// <summary><c>json_schema</c>, the one kind there is.</summary>
    public string Type => "json_schema";

    /// <summary>The schema's name.</summary>
    public string Name { get; }

    /// <summary>The JSON Schema the answer should follow.</summary>
    public JsonElement Schema { get; }

    /// <summary>Whether the model must follow the schema exactly. It is always sent, true or false.</summary>
    public bool Strict { get; }

    /// <summary>
    /// Asks for an answer that follows <paramref name="schema"/>. A name or a schema the server would
    /// refuse is refused here, before any request is sent.
    /// </summary>
    /// <param name="name">The schema's name, such as <c>answer</c>: 1 to 64 ASCII letters, digits, <c>_</c> or <c>-</c>.</param>
    /// <param name="schema">A JSON Schema whose top level is an object. The format keeps its own copy.</param>
    /// <param name="strict">Whether the model must follow the schema exactly. True unless you say otherwise.</param>
    /// <exception cref="ArgumentException">The name is not 1 to 64 ASCII letters, digits, <c>_</c> or <c>-</c>, or the schema is not a JSON object.</exception>
    public static ResponseFormat JsonSchema(string name, JsonElement schema, bool strict = true)
    {
        if (!ValidSchemaName(name))
        {
            throw new ArgumentException(InvalidSentence, nameof(name));
        }
        if (schema.ValueKind != JsonValueKind.Object)
        {
            throw new ArgumentException(InvalidSentence, nameof(schema));
        }
        return new ResponseFormat(name, schema.Clone(), strict);
    }

    private const string InvalidSentence = "plexon: a response format needs a name of 1 to 64 ASCII letters, digits, _ or -, and a schema that is a JSON object";

    /// <summary>Go's <c>validSchemaName</c>: 1 to 64 ASCII letters, digits, <c>_</c> or <c>-</c>.</summary>
    private static bool ValidSchemaName(string? s)
    {
        if (string.IsNullOrEmpty(s) || s.Length > 64)
        {
            return false;
        }
        foreach (var c in s)
        {
            if (!(char.IsAsciiLetterOrDigit(c) || c == '_' || c == '-'))
            {
                return false;
            }
        }
        return true;
    }

    internal ResponseFormatWire ToWire() => new() { JsonSchema = new JsonSchemaWire { Name = Name, Schema = Schema, Strict = Strict } };
}

/// <summary>
/// One turn of a conversation. The server keeps no history, so <see cref="Messages"/> is the whole
/// conversation every time.
/// </summary>
public sealed class ChatRequest
{
    /// <summary>The whole conversation. A request needs at least one message.</summary>
    public IReadOnlyList<Message>? Messages { get; set; }

    /// <summary>The model (<see cref="Plexon.Model"/>). Null or empty means <see cref="Plexon.Model.Default"/>.</summary>
    public string? Model { get; set; }

    /// <summary>The kind of turn (<see cref="Plexon.Mode"/>). Null or empty means <see cref="Plexon.Mode.Ask"/>.</summary>
    public string? Mode { get; set; }

    /// <summary>Caps the reply, 1 to 128,000. Zero leaves the default.</summary>
    public int MaxTokens { get; set; }

    /// <summary>
    /// Optional: one stable id per conversation helps the prompt cache. It must not start with
    /// <c>invoke_</c>.
    /// </summary>
    public string? SessionId { get; set; }

    /// <summary>
    /// Your assistant's role, in place of Plexon's built-in one (<c>persona_system_prompt</c>).
    /// Plexon's own rules still follow it, so say what the assistant should call itself if that
    /// matters.
    /// </summary>
    public string? Persona { get; set; }

    /// <summary>Picks one of Plexon's built-in roles. <see cref="Persona"/> replaces it.</summary>
    public string? PersonaName { get; set; }

    /// <summary>Added after the role, as rules that also apply (<c>persona_overlay_prompt</c>).</summary>
    public string? PersonaRules { get; set; }

    /// <summary>
    /// Your standing instructions: facts, opening hours, house rules (<c>custom_system_prompts</c>).
    /// </summary>
    public string? Instructions { get; set; }

    /// <summary>
    /// Sends a much smaller built-in prompt, so a call costs less (<c>flags.disable_system_prompts</c>).
    /// <see cref="ResponseStyle"/>, <see cref="InputModality"/> and <see cref="Examples"/> do nothing
    /// with it.
    /// </summary>
    public bool SmallPrompt { get; set; }

    /// <summary>The user's place and time. The model has no date unless you give one.</summary>
    public SystemInfo? SystemInfo { get; set; }

    /// <summary>
    /// Your tools the model may call. The chat route never runs a tool: the call comes back in the
    /// answer, your server runs it, and the next call sends the result.
    /// </summary>
    public IReadOnlyList<Tool>? Tools { get; set; }

    /// <summary>
    /// <see cref="Plexon.ToolChoice.Auto"/>, <see cref="Plexon.ToolChoice.Required"/>,
    /// <see cref="Plexon.ToolChoice.None"/>, or the name of one of your tools. Send
    /// <see cref="Plexon.ToolChoice.Required"/> or a name on the first turn only.
    /// <see cref="Plexon.ToolChoice.None"/> keeps the tools in the request and forbids a call, for a
    /// last turn that must answer in words.
    /// </summary>
    public string? ToolChoice { get; set; }

    /// <summary>
    /// Lets the model look things up on the web for this turn. Null, or all false, asks for nothing.
    /// See <see cref="Plexon.WebTools"/> for what each costs.
    /// </summary>
    public WebTools? WebTools { get; set; }

    /// <summary><c>concise</c> or <c>detailed</c>.</summary>
    public string? ResponseStyle { get; set; }

    /// <summary><c>voice</c> for short replies that read well aloud.</summary>
    public string? InputModality { get; set; }

    /// <summary>Worked examples the model follows.</summary>
    public IReadOnlyList<Example>? Examples { get; set; }

    /// <summary>
    /// Asks for an answer in JSON that follows a schema (<see cref="Plexon.ResponseFormat.JsonSchema"/>).
    /// Null leaves it out. The document comes back as the ordinary reply and nobody checks it against
    /// the schema. See <see cref="Plexon.ResponseFormat"/> for when the server refuses one.
    /// </summary>
    public ResponseFormat? ResponseFormat { get; set; }

    /// <summary>The body the server reads, as Go's <c>chatWire</c> writes it.</summary>
    /// <exception cref="ArgumentException">The request has no messages, a null one, or a tool with no input schema.</exception>
    internal ChatWire ToWire(bool stream, string paramName)
    {
        if (Messages is not { Count: > 0 } messages)
        {
            throw new ArgumentException("plexon: a chat request needs at least one message", paramName);
        }
        foreach (var m in messages)
        {
            if (m is null)
            {
                throw new ArgumentException("plexon: a chat request holds a null message", paramName);
            }
        }
        foreach (var t in Tools ?? [])
        {
            if (t is null)
            {
                throw new ArgumentException("plexon: a chat request holds a null tool", paramName);
            }
            if (t.InputSchema.ValueKind == JsonValueKind.Undefined)
            {
                throw new ArgumentException($"plexon: the tool \"{t.Name}\" has no input schema: set Tool.InputSchema to a JSON Schema", paramName);
            }
        }
        return new ChatWire
        {
            Flags = new ChatWireFlags { Mode = Or(Mode, Plexon.Mode.Ask), DisableSystemPrompts = SmallPrompt },
            Messages = messages,
            Provider = new ChatWireProvider { Name = "plexon", Model = Or(Model, Plexon.Model.Default), MaxTokens = MaxTokens },
            Stream = stream,
            SessionId = NullIfEmpty(SessionId),
            PersonaSystemPrompt = NullIfEmpty(Persona),
            PersonaName = NullIfEmpty(PersonaName),
            PersonaOverlayPrompt = NullIfEmpty(PersonaRules),
            CustomSystemPrompts = NullIfEmpty(Instructions),
            SystemInfo = SystemInfo,
            McpTools = Tools is { Count: > 0 } ? Tools : null,
            ToolChoice = NullIfEmpty(ToolChoice),
            ResponseStyle = NullIfEmpty(ResponseStyle),
            InputModality = NullIfEmpty(InputModality),
            Examples = Examples is { Count: > 0 } ? Examples : null,
            WebTools = WebTools is { Asks: true } ? WebTools : null,
            ResponseFormat = ResponseFormat?.ToWire(),
        };
    }

    private static string Or(string? value, string fallback) => string.IsNullOrEmpty(value) ? fallback : value;

    private static string? NullIfEmpty(string? value) => string.IsNullOrEmpty(value) ? null : value;
}

/// <summary>The answer to a turn.</summary>
public sealed record ChatResponse
{
    /// <summary>The Plexon app's end-of-answer marker, which the library removes.</summary>
    internal const string FinalMarker = "<final>true</final>";

    private static readonly char[] Blank = [' ', '\t', '\r', '\n'];

    /// <summary>True on an answer.</summary>
    [JsonPropertyName("success")]
    public bool Success { get; init; }

    /// <summary>The reply, with the app's end-of-answer marker removed.</summary>
    [JsonPropertyName("response")]
    public string Response { get; init => field = value ?? ""; } = "";

    /// <summary>The model's reasoning, empty when it showed none.</summary>
    [JsonPropertyName("reasoning")]
    public string Reasoning { get; init => field = value ?? ""; } = "";

    /// <summary>The calls of your tools the model asks for, or null.</summary>
    [JsonPropertyName("tool_calls")]
    public IReadOnlyList<ToolCall>? ToolCalls { get; init; }

    /// <summary>The token counts, or null.</summary>
    [JsonPropertyName("usage")]
    public Usage? Usage { get; init; }

    /// <summary>
    /// The charge. It is null on a summarizer answer and on a stream that was cut before its last
    /// events.
    /// </summary>
    [JsonPropertyName("metered")]
    public Metered? Metered { get; init; }

    /// <summary>The model's reasoning items, opaque. When you keep them, send them back as received.</summary>
    [JsonPropertyName("reasoning_items")]
    public JsonElement? ReasoningItems { get; init; }

    /// <summary>
    /// How many tokens of conversation the model can read at once. Compare it with
    /// <see cref="Usage.PromptTokens"/> to know when to condense a long conversation
    /// (<see cref="Mode.Summarizer"/>) before it is refused.
    /// </summary>
    [JsonPropertyName("context_window")]
    public int ContextWindow { get; init; }

    /// <summary>
    /// The pages a turn with <see cref="WebTools"/> found or read, each address once, in the order
    /// they were first seen. Null on a turn without them.
    /// </summary>
    [JsonPropertyName("sources")]
    public IReadOnlyList<Source>? Sources { get; init; }

    /// <summary>Ties parts of the reply to their pages, in reply order. Null on a turn without them.</summary>
    [JsonPropertyName("citations")]
    public IReadOnlyList<Citation>? Citations { get; init; }

    /// <summary>
    /// Null on a turn that did not ask for web tools. After a stream that was cut it holds the counts
    /// of the last usage event that arrived, which for a turn cut early are the first event's zeros.
    /// </summary>
    [JsonPropertyName("web")]
    public WebUsage? Web { get; init; }

    /// <summary>
    /// The marketplaces the turn was served with, from the X-Plexon-Marketplaces header: null when
    /// the server sent none, empty when it sent an empty one.
    /// </summary>
    [JsonIgnore]
    public IReadOnlyList<string>? Marketplaces { get; init; }

    /// <summary>
    /// The assistant message to add to the conversation: the reply, with its tool calls and
    /// reasoning items as received.
    /// </summary>
    public Message ToMessage() => new()
    {
        Role = Role.Assistant,
        Content = Response,
        ToolCalls = ToolCalls is null ? null : [.. ToolCalls],
        ReasoningItems = ReasoningItems,
    };

    /// <summary>Removes the Plexon app's end-of-answer marker from the start of a reply.</summary>
    internal static string StripFinal(string s)
    {
        var t = s.TrimStart(Blank);
        return t.StartsWith(FinalMarker, StringComparison.Ordinal) ? t[FinalMarker.Length..].TrimStart(Blank) : s;
    }

    /// <summary>Trims the blanks the marker logic skips.</summary>
    internal static string TrimBlank(string s) => s.TrimStart(Blank);
}

/// <summary>The chat body, field for field Go's <c>chatWire</c>, each <c>omitempty</c> matched.</summary>
internal sealed class ChatWire
{
    [JsonPropertyName("flags")]
    public ChatWireFlags Flags { get; init; } = new();

    [JsonPropertyName("messages")]
    public IReadOnlyList<Message> Messages { get; init; } = [];

    [JsonPropertyName("provider")]
    public ChatWireProvider Provider { get; init; } = new();

    [JsonPropertyName("stream")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Stream { get; init; }

    [JsonPropertyName("session_id")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SessionId { get; init; }

    [JsonPropertyName("persona_system_prompt")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? PersonaSystemPrompt { get; init; }

    [JsonPropertyName("persona_name")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? PersonaName { get; init; }

    [JsonPropertyName("persona_overlay_prompt")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? PersonaOverlayPrompt { get; init; }

    [JsonPropertyName("custom_system_prompts")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? CustomSystemPrompts { get; init; }

    [JsonPropertyName("system_info")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SystemInfo? SystemInfo { get; init; }

    [JsonPropertyName("mcp_tools")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<Tool>? McpTools { get; init; }

    [JsonPropertyName("tool_choice")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ToolChoice { get; init; }

    [JsonPropertyName("response_style")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ResponseStyle { get; init; }

    [JsonPropertyName("input_modality")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? InputModality { get; init; }

    [JsonPropertyName("examples")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<Example>? Examples { get; init; }

    [JsonPropertyName("web_tools")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WebTools? WebTools { get; init; }

    [JsonPropertyName("response_format")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ResponseFormatWire? ResponseFormat { get; init; }
}

internal sealed class ChatWireFlags
{
    [JsonPropertyName("mode")]
    public string Mode { get; init; } = "";

    [JsonPropertyName("disable_system_prompts")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool DisableSystemPrompts { get; init; }
}

internal sealed class ChatWireProvider
{
    [JsonPropertyName("name")]
    public string Name { get; init; } = "";

    [JsonPropertyName("model")]
    public string Model { get; init; } = "";

    [JsonPropertyName("max_tokens")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int MaxTokens { get; init; }
}

/// <summary><c>{"type":"json_schema","json_schema":{"name":...,"schema":...,"strict":...}}</c>.</summary>
internal sealed class ResponseFormatWire
{
    [JsonPropertyName("type")]
    public string Type { get; init; } = "json_schema";

    [JsonPropertyName("json_schema")]
    public JsonSchemaWire JsonSchema { get; init; } = new();
}

internal sealed class JsonSchemaWire
{
    [JsonPropertyName("name")]
    public string Name { get; init; } = "";

    [JsonPropertyName("schema")]
    public JsonElement Schema { get; init; }

    [JsonPropertyName("strict")]
    public bool Strict { get; init; }
}

public sealed partial class Account
{
    private const string ChatPath = "/api/v1/chat";

    /// <summary>Sends one turn and waits for the whole answer.</summary>
    /// <param name="request">The turn. It needs at least one message.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <exception cref="ArgumentException">The request has no messages, or a tool has no input schema. Nothing was sent.</exception>
    /// <exception cref="PlexonException">The server refused the call.</exception>
    public async Task<ChatResponse> ChatAsync(ChatRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var wire = request.ToWire(stream: false, nameof(request));
        var call = new PlexonRequest(HttpMethod.Post, ChatPath) { Content = PlexonRequest.JsonBody(wire, PlexonJsonContext.Default.ChatWire) };
        var (resp, headers) = await CallAsync(call, PlexonJsonContext.Default.ChatResponse, cancellationToken).ConfigureAwait(false);
        return resp with { Response = ChatResponse.StripFinal(resp.Response), Marketplaces = PlexonClient.Marketplaces(headers) };
    }

    /// <summary>
    /// Sends one turn and answers its events as they arrive. Read the stream with
    /// <c>await foreach</c>, or call <see cref="ChatStream.CollectAsync"/>, and dispose it.
    /// <para>
    /// An error before the stream opens (no credits, a bad request) is thrown here. One after it
    /// opened is thrown out of the loop, and the charge of the part that was written may have arrived
    /// just before it.
    /// </para>
    /// </summary>
    /// <param name="request">The turn. It needs at least one message.</param>
    /// <param name="cancellationToken">Cancels the call, the stream's reads included.</param>
    /// <exception cref="ArgumentException">The request has no messages, or a tool has no input schema. Nothing was sent.</exception>
    /// <exception cref="PlexonException">The server refused the call before the stream opened.</exception>
    public async Task<ChatStream> ChatStreamAsync(ChatRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var wire = request.ToWire(stream: true, nameof(request));
        var opening = await OpenStreamAsync(ChatPath, PlexonRequest.JsonBody(wire, PlexonJsonContext.Default.ChatWire), cancellationToken).ConfigureAwait(false);
        var stream = new ChatStream(opening);
        if (!stream.IsEventStream)
        {
            // A summarizer turn answers whole even when a stream was asked for.
            try
            {
                await stream.ReadWholeAsync(cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                await stream.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }
        return stream;
    }
}
