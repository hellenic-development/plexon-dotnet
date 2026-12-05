using System.Diagnostics.CodeAnalysis;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Plexon;

/// <summary>The kind of a <see cref="ChatEvent"/>. Events of a kind the library does not know are dropped.</summary>
public enum ChatEventType
{
    /// <summary>The next piece of the reply, in <see cref="ChatEvent.Text"/>.</summary>
    Content,

    /// <summary>The next piece of the model's reasoning, in <see cref="ChatEvent.Text"/>.</summary>
    Reasoning,

    /// <summary>A piece of a tool call, in <see cref="ChatEvent.ToolCall"/>.</summary>
    ToolCall,

    /// <summary>
    /// The token counts, in <see cref="ChatEvent.Usage"/>, and <see cref="ChatEvent.Web"/> on a turn
    /// that asked for web tools. It can arrive more than once; the last one counts.
    /// </summary>
    Usage,

    /// <summary>The charge, in <see cref="ChatEvent.Metered"/>.</summary>
    Metered,

    /// <summary>One step on the web, in <see cref="ChatEvent.WebTool"/>, as it happens.</summary>
    WebTool,

    /// <summary>Pages found or read, in <see cref="ChatEvent.Sources"/>. An address is sent once per turn.</summary>
    Sources,

    /// <summary>One citation, in <see cref="ChatEvent.Citation"/>. It follows the text it supports.</summary>
    Citation,

    /// <summary>
    /// What a turn with <see cref="ChatRequest.Knowledge"/> found, in <see cref="ChatEvent.Knowledge"/>.
    /// It arrives once, before the first piece of the reply.
    /// </summary>
    Knowledge,
}

/// <summary>The wire names of the event types.</summary>
internal static class ChatEventTypes
{
    /// <summary>Reads an event's <c>type</c>; false for one the library does not deliver.</summary>
    internal static bool TryParse(string wire, out ChatEventType type)
    {
        (var ok, type) = wire switch
        {
            "content" => (true, ChatEventType.Content),
            "reasoning" => (true, ChatEventType.Reasoning),
            "tool_call" => (true, ChatEventType.ToolCall),
            "usage" => (true, ChatEventType.Usage),
            "metered" => (true, ChatEventType.Metered),
            "web_tool" => (true, ChatEventType.WebTool),
            "sources" => (true, ChatEventType.Sources),
            "citation" => (true, ChatEventType.Citation),
            "knowledge" => (true, ChatEventType.Knowledge),
            _ => (false, default),
        };
        return ok;
    }
}

/// <summary>One event of a streamed turn. Only the fields of its <see cref="Type"/> are set.</summary>
public sealed class ChatEvent
{
    /// <summary>What the event carries.</summary>
    public ChatEventType Type { get; init; }

    /// <summary>A piece of the reply or of the reasoning; empty on other events.</summary>
    public string Text { get; init; } = "";

    /// <summary>
    /// A piece of a tool call: its id and name, and the next piece of its arguments.
    /// <see cref="ChatStream.GetResponse"/> holds the whole calls.
    /// </summary>
    public ToolCallPiece? ToolCall { get; init; }

    /// <summary>The token counts, on a usage event.</summary>
    public Usage? Usage { get; init; }

    /// <summary>The web counts, on a usage event of a turn that asked for web tools.</summary>
    public WebUsage? Web { get; init; }

    /// <summary>The charge, on a metered event.</summary>
    public Metered? Metered { get; init; }

    /// <summary>The step, on a web tool event.</summary>
    public WebStep? WebTool { get; init; }

    /// <summary>The pages, on a sources event.</summary>
    public IReadOnlyList<Source>? Sources { get; init; }

    /// <summary>The citation, on a citation event.</summary>
    public Citation? Citation { get; init; }

    /// <summary>
    /// What the search found, on a knowledge event. Its lists cannot be edited, so it is the same
    /// value <see cref="ChatStream.GetResponse"/> answers.
    /// </summary>
    public KnowledgeUsage? Knowledge { get; init; }
}

/// <summary>One piece of a streamed tool call.</summary>
public sealed record ToolCallPiece
{
    /// <summary>The call's id. Some models leave it empty on a call's later pieces.</summary>
    public string Id { get; init; } = "";

    /// <summary>The tool's name.</summary>
    public string Name { get; init; } = "";

    /// <summary>The next piece of the call's JSON arguments.</summary>
    public string Args { get; init; } = "";
}

/// <summary>One event as the server writes it.</summary>
internal sealed class ChatFrame
{
    [JsonPropertyName("content")]
    public string? Content { get; init; }

    [JsonPropertyName("reasoning")]
    public string? Reasoning { get; init; }

    [JsonPropertyName("tool_id")]
    public string? ToolId { get; init; }

    [JsonPropertyName("name")]
    public string? Name { get; init; }

    [JsonPropertyName("args")]
    public string? Args { get; init; }

    [JsonPropertyName("usage")]
    public Usage? Usage { get; init; }

    [JsonPropertyName("metered")]
    public Metered? Metered { get; init; }

    [JsonPropertyName("reasoning_items")]
    public JsonElement? ReasoningItems { get; init; }

    [JsonPropertyName("context_window")]
    public int ContextWindow { get; init; }

    [JsonPropertyName("web")]
    public WebUsage? Web { get; init; }

    [JsonPropertyName("web_tool")]
    public WebStep? WebTool { get; init; }

    [JsonPropertyName("sources")]
    public List<Source>? Sources { get; init; }

    [JsonPropertyName("citation")]
    public Citation? Citation { get; init; }

    [JsonPropertyName("knowledge")]
    public KnowledgeUsage? Knowledge { get; init; }
}

/// <summary>
/// A streamed turn. While it is read it also gathers the whole answer, which
/// <see cref="GetResponse"/> answers at any point. Read it with <c>await foreach</c> or
/// <see cref="CollectAsync"/>, and dispose it. It is not safe for concurrent use.
/// </summary>
public sealed class ChatStream : PlexonStream<ChatEvent>
{
    private readonly StringBuilder _text = new();
    private readonly StringBuilder _reason = new();
    private readonly List<PendingCall> _calls = [];
    private readonly HashSet<string> _seen = new(StringComparer.Ordinal);
    private List<Source>? _sources;
    private List<Citation>? _citations;
    private bool _success = true;
    private Usage? _usage;
    private Metered? _metered;
    private JsonElement? _reasoningItems;
    private int _contextWindow;
    private WebUsage? _web;

    // _knowledge is the first knowledge event's usage, frozen: the event and every response share it.
    private KnowledgeUsage? _knowledge;

    // _started is false while the first pieces are held back to tell whether the reply opens with
    // the end-of-answer marker. _trimLead is set after a marker, until the reply's first visible
    // character.
    private bool _started;
    private bool _trimLead;

    // _format is the request's response format, null when it had none. _raw gathers the reply
    // exactly as it arrived, marker included, only when there is a format: CollectAsync reads the
    // document from it, so one marker is cut and never two.
    private readonly ResponseFormat? _format;
    private readonly StringBuilder? _raw;

    internal ChatStream(StreamOpening opening, ResponseFormat? format = null)
        : base(opening)
    {
        Decode = DecodeEvent;
        AtEnd = Flush;
        _format = format;
        _raw = format is null ? null : new StringBuilder();
    }

    /// <summary>
    /// Answers what the stream has gathered so far: the reply, the tool calls rebuilt from their
    /// pieces, the usage and the charge, and on a turn with web tools the sources, the citations and
    /// the last usage event's web counts, and on a turn with <see cref="ChatRequest.Knowledge"/> what
    /// the search found. After a stream that failed it holds the part that arrived; see
    /// <see cref="ChatResponse.Web"/> for what its counts are then. Each call builds a new value,
    /// with lists that cannot be edited, so nothing you do to it changes what the stream gathers.
    /// <para>
    /// The reply is the text as it arrived, with only the end-of-answer marker cut, even on a turn
    /// with a <see cref="ChatRequest.ResponseFormat"/>: it does not take off a code fence and does
    /// not check the document. <see cref="CollectAsync"/> does, and its verdict is the one to trust:
    /// <see cref="ChatResponse.CheckFormat"/> on what this method answers reads the text again, after
    /// the marker was already cut.
    /// </para>
    /// </summary>
    public ChatResponse GetResponse()
    {
        var text = _text.ToString();
        if (!_started)
        {
            // Only a prefix of the marker ever arrived: it was the whole reply.
            text = ChatResponse.StripFinal(text);
        }
        return new ChatResponse
        {
            Success = _success,
            Response = text,
            Reasoning = _reason.ToString(),
            ToolCalls = _calls.Count == 0 ? null : [.. _calls.Select(c => c.ToToolCall())],
            Usage = _usage,
            Metered = _metered,
            ReasoningItems = _reasoningItems,
            ContextWindow = _contextWindow,
            Sources = _sources is null ? null : [.. _sources],
            Citations = _citations is null ? null : [.. _citations],
            Web = _web,
            Knowledge = _knowledge,
            Marketplaces = Marketplaces,
        };
    }

    /// <summary>
    /// Reads the stream to its end and answers the whole turn, the same as
    /// <see cref="Account.ChatAsync"/> would. It disposes the stream. A failure is thrown, and
    /// <see cref="GetResponse"/> still answers the part that arrived.
    /// <para>
    /// On a turn with a <see cref="ChatRequest.ResponseFormat"/> that ended well, it reads the
    /// document out of the reply (marker and one code fence taken off) and, unless
    /// <see cref="ResponseFormat.SkipCheck"/> is set, checks it, as <see cref="Account.ChatAsync"/>
    /// does. After a stream that failed, the failure is thrown and nothing is checked. After a stream
    /// that was closed before the whole answer arrived (a loop left early, or the stream disposed), it answers what
    /// <see cref="GetResponse"/> answers, neither read nor checked. A turn the server answered as
    /// one body is whole before the first event, so it is read and checked even after a loop left
    /// early.
    /// </para>
    /// </summary>
    /// <param name="cancellationToken">Cancels the reads; the stream is then gone.</param>
    /// <exception cref="PlexonSchemaMismatchException">
    /// The answer does not match the format's schema. The call was served and charged, so the
    /// exception's <see cref="PlexonSchemaMismatchException.Response"/> holds the answer, its usage and
    /// its charge.
    /// </exception>
    public async Task<ChatResponse> CollectAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            while (await MoveNextAsync(cancellationToken).ConfigureAwait(false))
            {
            }
        }
        finally
        {
            await DisposeAsync().ConfigureAwait(false);
        }
        var resp = GetResponse();
        if (_format is null || !Complete)
        {
            // No format, or a stream closed before its end: the part that arrived, as it is.
            return resp;
        }
        resp = resp with { Response = SchemaDocument.Read(_raw!.ToString()), DocumentRead = true };
        if (!_format.SkipCheck)
        {
            resp.CheckAgainst(_format.Compiled());
        }
        return resp;
    }

    /// <summary>
    /// Reads an answer that came as one JSON body, gathers it, and queues its events: the knowledge
    /// usage, sources, the reply, each citation, the usage, the charge. Each event gets its own copy
    /// of a list; the knowledge usage is frozen once and shared.
    /// </summary>
    internal async Task ReadWholeAsync(CancellationToken cancellationToken)
    {
        var body = await ReadWholeBodyAsync(cancellationToken).ConfigureAwait(false);
        ChatResponse? whole;
        try
        {
            whole = JsonSerializer.Deserialize(body, PlexonJsonContext.Default.ChatResponse);
        }
        catch (JsonException e)
        {
            throw new JsonException("plexon: decode chat answer: " + e.Message, e);
        }
        if (whole is null)
        {
            throw new JsonException("plexon: decode chat answer: the answer is null");
        }
        _raw?.Append(whole.Response);
        var reply = ChatResponse.StripFinal(whole.Response);
        _success = whole.Success;
        _text.Append(reply);
        _reason.Append(whole.Reasoning);
        _started = true;
        foreach (var tc in whole.ToolCalls ?? [])
        {
            _calls.Add(new PendingCall(tc.Id, tc.Type, tc.Function.Name, tc.Function.Arguments));
        }
        _usage = whole.Usage;
        _metered = whole.Metered;
        _reasoningItems = whole.ReasoningItems;
        _contextWindow = whole.ContextWindow;
        _web = whole.Web;
        _sources = whole.Sources is null ? null : [.. whole.Sources];
        _citations = whole.Citations is null ? null : [.. whole.Citations];
        _knowledge = whole.Knowledge?.Frozen();

        if (_knowledge is not null)
        {
            Enqueue(new ChatEvent { Type = ChatEventType.Knowledge, Knowledge = _knowledge });
        }
        if (_sources is { Count: > 0 })
        {
            Enqueue(new ChatEvent { Type = ChatEventType.Sources, Sources = [.. _sources] });
        }
        if (reply.Length > 0)
        {
            Enqueue(new ChatEvent { Type = ChatEventType.Content, Text = reply });
        }
        foreach (var c in _citations ?? [])
        {
            Enqueue(new ChatEvent { Type = ChatEventType.Citation, Citation = c });
        }
        if (_usage is not null)
        {
            Enqueue(new ChatEvent { Type = ChatEventType.Usage, Usage = _usage, Web = _web });
        }
        if (_metered is not null)
        {
            Enqueue(new ChatEvent { Type = ChatEventType.Metered, Metered = _metered });
        }
        MarkDone();
    }

    /// <summary>Turns one event into a <see cref="ChatEvent"/> and adds it to the gathered answer.</summary>
    private bool DecodeEvent(string type, byte[] data, [MaybeNullWhen(false)] out ChatEvent ev)
    {
        ev = null;
        var f = JsonSerializer.Deserialize(data, PlexonJsonContext.Default.ChatFrame) ?? new ChatFrame();
        if (type == "reasoning_items")
        {
            _reasoningItems = f.ReasoningItems;
            return false;
        }
        if (!ChatEventTypes.TryParse(type, out var t))
        {
            return false;
        }
        switch (t)
        {
            case ChatEventType.Content:
                return Content(f.Content ?? "", out ev);
            case ChatEventType.Reasoning:
                {
                    var text = string.IsNullOrEmpty(f.Reasoning) ? f.Content ?? "" : f.Reasoning;
                    if (text.Length == 0)
                    {
                        return false;
                    }
                    _reason.Append(text);
                    ev = new ChatEvent { Type = t, Text = text };
                    return true;
                }
            case ChatEventType.ToolCall:
                {
                    var piece = new ToolCallPiece { Id = f.ToolId ?? "", Name = f.Name ?? "", Args = f.Args ?? "" };
                    AddToolPiece(piece);
                    ev = new ChatEvent { Type = t, ToolCall = piece };
                    return true;
                }
            case ChatEventType.Usage:
                if (f.Usage is null)
                {
                    return false;
                }
                _usage = f.Usage;
                if (f.ContextWindow > 0)
                {
                    _contextWindow = f.ContextWindow;
                }
                if (f.Web is not null)
                {
                    // The first usage event counts only the question: the last one holds the
                    // turn's searches and pages.
                    _web = f.Web;
                }
                ev = new ChatEvent { Type = t, Usage = f.Usage, Web = f.Web };
                return true;
            case ChatEventType.WebTool:
                if (f.WebTool is null)
                {
                    return false;
                }
                ev = new ChatEvent { Type = t, WebTool = f.WebTool };
                return true;
            case ChatEventType.Sources:
                if (f.Sources is not { Count: > 0 } sources)
                {
                    return false;
                }
                AddSources(sources);
                ev = new ChatEvent { Type = t, Sources = sources.AsReadOnly() };
                return true;
            case ChatEventType.Citation:
                if (f.Citation is null)
                {
                    return false;
                }
                (_citations ??= []).Add(f.Citation);
                ev = new ChatEvent { Type = t, Citation = f.Citation };
                return true;
            case ChatEventType.Knowledge:
                // Sent once per call; a later frame would not replace the usage the model was handed.
                if (f.Knowledge is null || _knowledge is not null)
                {
                    return false;
                }
                _knowledge = f.Knowledge.Frozen();
                ev = new ChatEvent { Type = t, Knowledge = _knowledge };
                return true;
            case ChatEventType.Metered:
                if (f.Metered is null)
                {
                    return false;
                }
                _metered = f.Metered;
                ev = new ChatEvent { Type = t, Metered = f.Metered };
                return true;
            default:
                return false;
        }
    }

    /// <summary>A piece of the reply, with the end-of-answer marker held back and removed.</summary>
    private bool Content(string text, [MaybeNullWhen(false)] out ChatEvent ev)
    {
        ev = null;
        _raw?.Append(text);
        const string marker = ChatResponse.FinalMarker;
        if (!_started)
        {
            // The marker, when a reply carries one, is at its very start. Hold back until enough
            // has arrived to tell.
            var held = _text.ToString() + text;
            _text.Clear();
            var trimmed = ChatResponse.TrimBlank(held);
            if (trimmed.Length < marker.Length && marker.StartsWith(trimmed, StringComparison.Ordinal))
            {
                _text.Append(held);
                return false;
            }
            _started = true;
            _trimLead = trimmed.StartsWith(marker, StringComparison.Ordinal);
            text = ChatResponse.StripFinal(held);
        }
        if (_trimLead)
        {
            // The marker may end one piece and the blank line after it open the next.
            text = ChatResponse.TrimBlank(text);
            if (text.Length > 0)
            {
                _trimLead = false;
            }
        }
        if (text.Length == 0)
        {
            return false;
        }
        _text.Append(text);
        ev = new ChatEvent { Type = ChatEventType.Content, Text = text };
        return true;
    }

    /// <summary>
    /// Runs when the stream ends well. A short reply that looks like the start of the marker was
    /// held back and is the whole reply: emit it now.
    /// </summary>
    private bool Flush([MaybeNullWhen(false)] out ChatEvent ev)
    {
        ev = null;
        if (_started)
        {
            return false;
        }
        _started = true;
        var text = ChatResponse.StripFinal(_text.ToString());
        _text.Clear();
        if (text.Length == 0)
        {
            return false;
        }
        _text.Append(text);
        ev = new ChatEvent { Type = ChatEventType.Content, Text = text };
        return true;
    }

    /// <summary>
    /// Gathers the sources whose address was not seen yet. The server already sends an address once
    /// per turn; this keeps the gathered answer right if it ever does not. A source with no address
    /// is kept as it is.
    /// </summary>
    private void AddSources(List<Source> sources)
    {
        foreach (var s in sources)
        {
            if (s.Url.Length > 0 && !_seen.Add(s.Url))
            {
                continue;
            }
            (_sources ??= []).Add(s);
        }
    }

    private void AddToolPiece(ToolCallPiece piece)
    {
        if (piece.Id.Length == 0 && _calls.Count > 0)
        {
            // Some models send a call's later pieces with no id: they belong to the call that is open.
            _calls[^1].Args.Append(piece.Args);
            return;
        }
        foreach (var c in _calls)
        {
            if (c.Id == piece.Id)
            {
                c.Args.Append(piece.Args);
                if (c.Name.Length == 0)
                {
                    c.Name = piece.Name;
                }
                return;
            }
        }
        _calls.Add(new PendingCall(piece.Id, "function", piece.Name, piece.Args));
    }

    /// <summary>A tool call being gathered from its pieces.</summary>
    private sealed class PendingCall(string id, string type, string name, string args)
    {
        public string Id { get; } = id;

        public string Type { get; } = type;

        public string Name { get; set; } = name;

        public StringBuilder Args { get; } = new(args);

        public ToolCall ToToolCall() => new() { Id = Id, Type = Type, Function = new FunctionCall { Name = Name, Arguments = Args.ToString() } };
    }
}
