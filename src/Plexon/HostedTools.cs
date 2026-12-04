using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace Plexon;

/// <summary>
/// A tool Plexon runs for you. Offer it to the model in <see cref="ChatRequest.Tools"/>
/// (<see cref="ToTool"/>), beside tools of your own; when the model calls it, forward the call with
/// <see cref="Account.RunToolCallAsync"/>.
/// </summary>
public sealed record HostedTool
{
    /// <summary>The tool's name, such as <c>plexon_nutrition</c>.</summary>
    [JsonPropertyName("name")]
    public string Name { get; init; } = "";

    /// <summary>What the tool does, for the model.</summary>
    [JsonPropertyName("description")]
    public string Description { get; init; } = "";

    /// <summary>A JSON Schema of the arguments.</summary>
    [JsonPropertyName("inputSchema")]
    public JsonElement InputSchema { get; init; }

    /// <summary>A JSON Schema of <see cref="ToolOutput.StructuredContent"/>, or null.</summary>
    [JsonPropertyName("outputSchema")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public JsonElement? OutputSchema { get; init; }

    /// <summary>Answers the tool in the shape a chat request takes.</summary>
    public Tool ToTool() => new() { Name = Name, Description = Description, InputSchema = InputSchema };
}

/// <summary>One part of a tool's answer.</summary>
public sealed record ToolContent
{
    /// <summary>The part's kind: <c>text</c> for a text.</summary>
    [JsonPropertyName("type")]
    public string Type { get; init; } = "";

    /// <summary>The text of a text part.</summary>
    [JsonPropertyName("text")]
    public string Text { get; init; } = "";
}

/// <summary>What a hosted tool answered.</summary>
public sealed record ToolOutput
{
    /// <summary>The parts of the answer.</summary>
    [JsonPropertyName("content")]
    public IReadOnlyList<ToolContent> Content { get; init => field = value ?? []; } = [];

    /// <summary>The answer as data, in the shape of the tool's output schema, or null.</summary>
    [JsonPropertyName("structuredContent")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public JsonElement? StructuredContent { get; init; }

    /// <summary>
    /// Marks an answer that says what was wrong with the call. It still goes back to the model,
    /// which can then correct itself.
    /// </summary>
    [JsonPropertyName("isError")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool IsError { get; init; }

    /// <summary>The text to give back to the model: the text parts, one per line.</summary>
    [JsonIgnore]
    public string Text
    {
        get
        {
            var b = new StringBuilder();
            var first = true;
            foreach (var c in Content)
            {
                if (c.Type != "text")
                {
                    continue;
                }
                if (!first)
                {
                    b.Append('\n');
                }
                b.Append(c.Text);
                first = false;
            }
            return b.ToString();
        }
    }
}

/// <summary>
/// The hosted tools list of one client, and the moment it stops being good. It is safe for
/// concurrent use, and every read hands out a copy of its own that cannot be edited.
/// </summary>
internal sealed class HostedToolsCache
{
    // object, not System.Threading.Lock: the library also targets net8.0.
    private readonly object _mu = new();
    private HostedTool[]? _tools;
    private DateTimeOffset _expires;

    /// <summary>Answers a copy of the list while it is still good at <paramref name="now"/>.</summary>
    internal bool TryGet(DateTimeOffset now, out IReadOnlyList<HostedTool> tools)
    {
        lock (_mu)
        {
            if (_tools is not null && now < _expires)
            {
                tools = [.. _tools];
                return true;
            }
        }
        tools = [];
        return false;
    }

    /// <summary>Keeps the list until <paramref name="expires"/> and answers a copy of it.</summary>
    internal IReadOnlyList<HostedTool> Set(HostedTool[] tools, DateTimeOffset expires)
    {
        lock (_mu)
        {
            _tools = tools;
            _expires = expires;
            return [.. tools];
        }
    }
}

/// <summary>A JSON-RPC request of the hosted tools route, field for field what Go writes.</summary>
internal sealed class RpcRequest
{
    [JsonPropertyName("jsonrpc")]
    public string JsonRpc { get; init; } = "2.0";

    [JsonPropertyName("id")]
    public long Id { get; init; }

    [JsonPropertyName("method")]
    public string Method { get; init; } = "";

    [JsonPropertyName("params")]
    public RpcParams Params { get; init; } = new();
}

/// <summary>
/// The params of a request, in the order Go writes them: Go sorts a map's keys, so <c>_meta</c>
/// comes before <c>arguments</c> and <c>name</c>.
/// </summary>
internal sealed class RpcParams
{
    [JsonPropertyName("_meta")]
    public RpcMeta Meta { get; init; } = new();

    [JsonPropertyName("arguments")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public JsonElement? Arguments { get; init; }

    [JsonPropertyName("name")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Name { get; init; }
}

/// <summary>The protocol's own params, the capabilities first as Go's sorted map writes them.</summary>
internal sealed class RpcMeta
{
    [JsonPropertyName("io.modelcontextprotocol/clientCapabilities")]
    public RpcEmpty ClientCapabilities { get; init; } = new();

    [JsonPropertyName("io.modelcontextprotocol/protocolVersion")]
    public string ProtocolVersion { get; init; } = Account.McpProtocolVersion;
}

/// <summary>Written as <c>{}</c>.</summary>
internal sealed class RpcEmpty
{
}

/// <summary>A JSON-RPC answer: a result, or an error.</summary>
internal sealed class RpcResponse
{
    [JsonPropertyName("result")]
    public JsonElement? Result { get; init; }

    [JsonPropertyName("error")]
    public RpcError? Error { get; init; }
}

internal sealed class RpcError
{
    [JsonPropertyName("code")]
    public int Code { get; init; }

    [JsonPropertyName("message")]
    public string Message { get; init; } = "";
}

/// <summary>The result of <c>tools/list</c>.</summary>
internal sealed class ToolsListResult
{
    [JsonPropertyName("tools")]
    public HostedTool[]? Tools { get; init; }

    [JsonPropertyName("ttlMs")]
    public long TtlMs { get; init; }
}

public sealed partial class Account
{
    /// <summary>The version of the Model Context Protocol the hosted tools route speaks.</summary>
    internal const string McpProtocolVersion = "2026-07-28";

    private const string McpPath = "/api/v1/mcp";

    /// <summary>The longest the list is kept, whatever the server says: a year.</summary>
    private const long MaxTtlMs = 365L * 24 * 60 * 60 * 1000;

    private static readonly JsonElement EmptyObject = ParseEmptyObject();

    private static long s_rpcId;

    /// <summary>
    /// Lists the tools Plexon runs. The list is the same for every account, and the client keeps it
    /// for as long as the server says it may (an hour), so calling this before every chat turn is
    /// one request an hour. Listing is free.
    /// <para>
    /// Among them: <c>plexon_nutrition</c>, a food lookup, and the 16 <c>medical_*</c> tools of
    /// Medical Reference, each charged for every call it served; two that reach the public web,
    /// <c>plexon_web_search</c> and <c>plexon_read_url</c>: a search is charged when it returns
    /// results, a read for each page it returns (<see cref="CallHostedToolAsync"/> says what);
    /// <c>plexon_ocr</c>, which reads the text of a document or a picture and is charged for each
    /// page it read (<see cref="OcrAsync"/> calls it with a file of yours); and
    /// <c>plexon_knowledge_search</c> and <c>plexon_knowledge_read</c>, which read your company's
    /// knowledge stores (<see cref="KnowledgeSearchAsync"/> and <see cref="KnowledgeReadAsync"/>
    /// call them). Offer only the ones you want the model to use.
    /// </para>
    /// <para>
    /// The request that fills the list is a POST, so with a handle nobody has used it creates that
    /// account, like any first call.
    /// </para>
    /// </summary>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>A copy of the list that cannot be edited.</returns>
    /// <exception cref="PlexonException">The server refused the call.</exception>
    public async Task<IReadOnlyList<HostedTool>> GetHostedToolsAsync(CancellationToken cancellationToken = default)
    {
        var cache = _client.HostedTools;
        if (cache.TryGet(_client.Time.GetUtcNow(), out var kept))
        {
            return kept;
        }
        var list = await RpcAsync("tools/list", null, null, PlexonJsonContext.Default.ToolsListResult, cancellationToken).ConfigureAwait(false);
        var ttl = Math.Clamp(list.TtlMs, 0, MaxTtlMs);
        return cache.Set(list.Tools ?? [], _client.Time.GetUtcNow().AddMilliseconds(ttl));
    }

    /// <summary>
    /// Runs a hosted tool.
    /// <para>
    /// <c>plexon_nutrition</c> and each <c>medical_*</c> tool of Medical Reference cost 0.1 credit
    /// for each call it served, a lookup that found nothing included. A call the tool turned away
    /// with a sentence, a source that was busy and a fault on the server cost nothing.
    /// </para>
    /// <para>
    /// A search of the web that returned results costs 0.12 credits. A read costs
    /// 0.12 credits for each page it returned. An empty search, a page that could not be read, and a
    /// call Plexon refused or could not run cost nothing. Two calls are charged though they may not
    /// help: a search that found only weak matches comes back with a note that says so, and a page
    /// too large to hand on is charged and says so in its entry. A read that fails as a whole after
    /// some of its pages were read is still charged for those pages. A call you cancel still runs to
    /// its end on Plexon and is charged for what it found, so give a read time to finish: a page can
    /// take up to 30 seconds. A search answers in about a second.
    /// </para>
    /// <para>
    /// <c>plexon_ocr</c> costs 0.036 credits for each page it read and can take minutes;
    /// <see cref="OcrAsync"/> says the rest and takes a file's bytes for you.
    /// </para>
    /// <para>
    /// The two knowledge tools cost 0.1 credit for each answer they served;
    /// <see cref="KnowledgeSearchAsync"/> says the rest.
    /// </para>
    /// <para>
    /// Each charge is one row of the account's history, with the task <c>nutrition</c>,
    /// <c>medical</c>, <c>web_search</c>, <c>read_url</c>, <c>ocr</c> or <c>knowledge</c>, which
    /// <see cref="PlexonClient.GetAccountHistoryAsync"/> reads. The answer does not carry the cost,
    /// except for the two knowledge tools: theirs says its fee in <c>metered</c>
    /// (<see cref="KnowledgeMetered"/>).
    /// </para>
    /// <para>
    /// A call of a charged tool can be refused before it runs, as a <see cref="PlexonException"/> with
    /// the key <see cref="ErrorKey.FeatureNotIncluded"/> (403), <see cref="ErrorKey.CreditsExhausted"/>
    /// (402), <see cref="ErrorKey.CreditsInUse"/> (429), <see cref="ErrorKey.CreditsUnavailable"/>
    /// (503) or <see cref="ErrorKey.RateLimited"/> (429). Nothing is charged then. A tool that failed
    /// on the server answers status 200 with <see cref="PlexonException.RpcCode"/> set, and the same
    /// call may be sent again shortly.
    /// </para>
    /// <para>
    /// What the web tools answer is text from the web. Treat it as you treat what a customer
    /// writes: it may say anything, including words meant to steer the model.
    /// </para>
    /// </summary>
    /// <param name="name">The tool's name, such as <c>plexon_nutrition</c>.</param>
    /// <param name="arguments">The tool's arguments, a JSON object. Null sends <c>{}</c>.</param>
    /// <param name="cancellationToken">Cancels the wait. The call still runs to its end on Plexon.</param>
    /// <exception cref="ArgumentException">
    /// The name is empty, longer than 128 characters, or holds anything but printable ASCII without
    /// spaces. Nothing was sent.
    /// </exception>
    /// <exception cref="PlexonException">The server refused the call, or the tool failed on the server.</exception>
    public Task<ToolOutput> CallHostedToolAsync(string name, JsonElement? arguments = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(name);
        CheckToolName(name, nameof(name));
        var args = arguments is { ValueKind: not JsonValueKind.Undefined } a ? a : EmptyObject;
        return RpcAsync("tools/call", name, args, PlexonJsonContext.Default.ToolOutput, cancellationToken);
    }

    /// <summary>
    /// Forwards a call the model made to the hosted tool it names and answers the tool message to
    /// add to the conversation. An answer marked as an error is still a message: it tells the model
    /// what to correct.
    /// <para>
    /// A refusal before the tool ran (the keys <see cref="CallHostedToolAsync"/> lists) is thrown as
    /// the <see cref="PlexonException"/>, never turned into a message, so a turn that ran out of
    /// credits stops instead of telling the model. The charge and the timing of the web tools are
    /// those of <see cref="CallHostedToolAsync"/>. A page's text comes back as input tokens of the
    /// next chat call, and of every later one that still carries the result, about one token for
    /// every two characters, so a read's <c>max_chars</c> is worth setting.
    /// </para>
    /// </summary>
    /// <param name="call">The call, as the model made it. Empty arguments are sent as <c>{}</c>.</param>
    /// <param name="cancellationToken">Cancels the wait. The call still runs to its end on Plexon.</param>
    /// <exception cref="ArgumentException">
    /// The call's arguments are not JSON, or its tool name is not 1 to 128 characters of printable
    /// ASCII without spaces. Nothing was sent.
    /// </exception>
    /// <exception cref="PlexonException">The server refused the call, or the tool failed on the server.</exception>
    public async Task<Message> RunToolCallAsync(ToolCall call, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(call);
        CheckToolName(call.Function.Name, nameof(call));
        var text = call.Function.Arguments;
        JsonElement args;
        if (string.IsNullOrWhiteSpace(text))
        {
            args = EmptyObject;
        }
        else
        {
            try
            {
                using var doc = JsonDocument.Parse(text);
                args = doc.RootElement.Clone();
            }
            catch (JsonException e)
            {
                throw new ArgumentException($"plexon: the arguments of tool call {call.Id} are not JSON", nameof(call), e);
            }
        }
        var output = await CallHostedToolAsync(call.Function.Name, args, cancellationToken).ConfigureAwait(false);
        return Message.ToolResult(call, output.Text);
    }

    /// <summary>
    /// Makes one call to the hosted tools route. The route never streams. A <c>tools/list</c> is
    /// free; a <c>tools/call</c> may be charged. The charge is a row of the account's history, and
    /// only the two knowledge tools also name it in the answer.
    /// </summary>
    private async Task<T> RpcAsync<T>(string method, string? tool, JsonElement? arguments, JsonTypeInfo<T> resultType, CancellationToken cancellationToken)
    {
        var body = new RpcRequest
        {
            Id = Interlocked.Increment(ref s_rpcId),
            Method = method,
            Params = new RpcParams { Arguments = arguments, Name = tool },
        };
        var request = new PlexonRequest(HttpMethod.Post, McpPath) { Content = PlexonRequest.JsonBody(body, PlexonJsonContext.Default.RpcRequest) };
        request.Headers["MCP-Protocol-Version"] = McpProtocolVersion;
        request.Headers["Mcp-Method"] = method;
        if (!string.IsNullOrEmpty(tool))
        {
            request.Headers["Mcp-Name"] = tool;
        }
        var (resp, _) = await CallAsync(request, PlexonJsonContext.Default.RpcResponse, cancellationToken).ConfigureAwait(false);
        if (resp.Error is { } error)
        {
            // A 200 with an error and no result: the tool failed on the server. The same call may
            // be sent again shortly.
            throw new PlexonException(200, "", error.Message) { RpcCode = error.Code };
        }
        if (resp.Result is not { ValueKind: not JsonValueKind.Null } result)
        {
            throw new JsonException($"plexon: decode {method} result: the answer has no result");
        }
        T? value;
        try
        {
            value = result.Deserialize(resultType);
        }
        catch (JsonException e)
        {
            throw new JsonException($"plexon: decode {method} result: {e.Message}", e);
        }
        return value ?? throw new JsonException($"plexon: decode {method} result: the result is null");
    }

    /// <summary>
    /// Refuses a tool name that is empty, longer than 128 characters, or holds anything but
    /// printable ASCII without spaces. The name goes into the Mcp-Name header, and a name the model
    /// made with a line break in it would put a header of its own on the wire.
    /// </summary>
    private static void CheckToolName(string name, string paramName)
    {
        var ok = name.Length is > 0 and <= 128;
        foreach (var c in name)
        {
            ok &= c is >= (char)0x21 and <= (char)0x7E;
        }
        if (!ok)
        {
            throw new ArgumentException("plexon: a tool name is 1 to 128 characters of printable ASCII without spaces", paramName);
        }
    }

    private static JsonElement ParseEmptyObject()
    {
        using var doc = JsonDocument.Parse("{}");
        return doc.RootElement.Clone();
    }
}
