using System.Text;
using System.Text.Json;

namespace Plexon;

/// <summary>How a <see cref="ResponseFormat"/>'s schema travels to the model.</summary>
public enum Delivery
{
    /// <summary>
    /// The default: the answer tool where it was measured to work, the format everywhere else. That
    /// is the tool on <see cref="Model.Default"/> and <see cref="Model.Code"/> in <see cref="Mode.Ask"/>,
    /// on a call that asks for no web tools, with a schema that can travel as a tool; the format on
    /// any other model name, on a summarizer call, beside web tools (the server refuses tools beside
    /// them), and for a schema whose top level is not an object and that holds a <c>$ref</c>.
    /// </summary>
    Auto,

    /// <summary>
    /// Sends the schema as the answer tool (<see cref="ResponseFormat.AnswerToolName"/>), last in the
    /// request's tools, and asks the model to call it. A schema whose top level is not an object
    /// travels inside a wrapper object with one member, <c>answer</c>; one that also holds a
    /// <c>$ref</c> cannot, and is refused before sending.
    /// </summary>
    Tool,

    /// <summary>
    /// Sends the schema as <c>response_format</c>, <see cref="ResponseFormat.Strict"/> included. A
    /// conversation that sends calls with and without a format can set it: the answer tool changes
    /// the tools array, so such calls share no cached prefix.
    /// </summary>
    Format,
}

/// <summary>
/// What the read of a reply needs to know about the format a request sent: the format, whether it
/// went out as the answer tool, whether the schema went inside the wrapper, and the compiled schema
/// (null with <see cref="ResponseFormat.SkipCheck"/>). It is the port of Go's <c>answerSpec</c> in
/// answertool.go. <see cref="For"/> builds it where the request body is built, and <see cref="Read"/>
/// is the one read that <see cref="Account.ChatAsync"/> and <see cref="ChatStream.CollectAsync"/> share.
/// </summary>
internal sealed class AnswerSpec
{
    private const string AnswerToolDescription = "Submits your final answer. Call it once, with the whole answer as its arguments.";

    /// <summary>
    /// Rides in the request's instructions whenever the answer tool is sent, after the caller's own
    /// and a blank line. The backing model does not always honor a forced tool choice while it is
    /// thinking, and then answers in prose: replaying recorded requests on 2026-12-11, 33 of 196
    /// forced calls came back as text without this sentence and 0 of 216 with it. It is constant
    /// text, so a caller's cached prefix stays stable.
    /// </summary>
    private const string AnswerToolInstruction = "Hand in your final answer by calling the submit_answer tool, with the whole answer as its arguments. Never write the final answer as text.";

    /// <summary>The instructions a request that sends the answer tool carries: the caller's, then the answer tool's sentence.</summary>
    internal static string WithAnswerInstruction(string? instructions) =>
        string.IsNullOrEmpty(instructions) ? AnswerToolInstruction : instructions + "\n\n" + AnswerToolInstruction;

    /// <summary>
    /// The nesting Go's encoding/json reads before it gives up. The answer's arguments and the
    /// wrapper are parsed to this depth, so a deep document is read here as Go reads it.
    /// </summary>
    private const int GoMaxDepth = 10000;

    private static readonly JsonDocumentOptions DeepDocument = new() { MaxDepth = GoMaxDepth };

    private AnswerSpec(ResponseFormat format, bool tool, bool wrapped, CompiledSchema? check)
    {
        Format = format;
        Tool = tool;
        Wrapped = wrapped;
        Check = check;
    }

    /// <summary>The request's format.</summary>
    internal ResponseFormat Format { get; }

    /// <summary>The format went out as the answer tool, not as <c>response_format</c>.</summary>
    internal bool Tool { get; }

    /// <summary>The schema went inside the wrapper (its top level is not an object).</summary>
    internal bool Wrapped { get; }

    /// <summary>The compiled schema, null with <see cref="ResponseFormat.SkipCheck"/>.</summary>
    internal CompiledSchema? Check { get; }

    /// <summary>
    /// The spec of a request's format, and the request's format put on the body by its delivery: Go's
    /// <c>answerWire</c>. The format's own tests (name, object, compile, the delivery value) ran in its
    /// factory; the two refusals of the answer tool run here, a schema that cannot travel as a tool
    /// first, then a caller's tool with the answer tool's name.
    /// </summary>
    /// <returns>
    /// The spec, and with the tool delivery the tools and the <c>tool_choice</c> to send in place of
    /// the caller's (a new list: the caller's own is never changed). With the format delivery the
    /// tools are null and the caller's go on the wire as they are.
    /// </returns>
    /// <exception cref="ArgumentException">One of the two refusals of the answer tool.</exception>
    internal static (AnswerSpec Spec, IReadOnlyList<Tool>? Tools, string? ToolChoice) For(ChatRequest r, ResponseFormat f, string paramName)
    {
        var check = f.SkipCheck ? null : f.Compiled();
        var (tool, wrapped, refused) = DeliveryOf(r, f);
        if (refused)
        {
            throw new ArgumentException($"{ResponseFormat.InvalidSentence}: a schema whose top level is not an object and that holds a $ref cannot travel as the answer tool; use the format delivery", paramName);
        }
        var spec = new AnswerSpec(f, tool, wrapped, check);
        if (!tool)
        {
            return (spec, null, null);
        }
        var callers = r.Tools ?? [];
        foreach (var t in callers)
        {
            if (t.Name == ResponseFormat.AnswerToolName)
            {
                throw new ArgumentException($"{ResponseFormat.InvalidSentence}: a tool is named \"{ResponseFormat.AnswerToolName}\", the name of the answer tool; rename it or use the format delivery", paramName);
            }
        }
        // A new list: the caller's own is never changed or appended to.
        var tools = new List<Tool>(callers.Count + 1);
        tools.AddRange(callers);
        tools.Add(new Tool { Name = ResponseFormat.AnswerToolName, Description = AnswerToolDescription, InputSchema = wrapped ? WrapSchema(f.Schema) : f.Schema });
        return (spec, tools, AnswerToolChoice(callers.Count > 0, r.ToolChoice));
    }

    /// <summary>
    /// How <paramref name="f"/> travels on <paramref name="r"/> (the contract's 3.1): Go's
    /// <c>answerDelivery</c>. Tool is the answer tool; wrapped a schema whose top level is not an
    /// object (reported under any delivery but the format); refused a <see cref="Delivery.Tool"/>
    /// schema that cannot travel as a tool. <see cref="For"/> and the held form of a repair both ask
    /// it, so the two never disagree on which delivery a call got.
    /// </summary>
    internal static (bool Tool, bool Wrapped, bool Refused) DeliveryOf(ChatRequest r, ResponseFormat f)
    {
        if (f.Delivery == Delivery.Format)
        {
            return (false, false, false);
        }
        var wrapped = !RootTypeIsObject(f.Schema);
        var travels = !wrapped || !HoldsRef(f.Schema);
        if (f.Delivery == Delivery.Tool)
        {
            return (travels, wrapped, !travels);
        }
        return (travels && AutoPicksTheTool(r), wrapped, false);
    }

    /// <summary>
    /// The calls <see cref="Delivery.Auto"/> sends as the tool, the schema aside: the two models
    /// measured with it, a question (not a summarizer call), and no web tools, which the server
    /// refuses beside tools.
    /// </summary>
    private static bool AutoPicksTheTool(ChatRequest r)
    {
        var model = string.IsNullOrEmpty(r.Model) ? Model.Default : r.Model;
        if (model is not (Model.Default or Model.Code))
        {
            return false;
        }
        var mode = string.IsNullOrEmpty(r.Mode) ? Mode.Ask : r.Mode;
        return mode == Mode.Ask && r.WebTools is not { Asks: true };
    }

    /// <summary>
    /// The <c>tool_choice</c> sent beside the answer tool. With no tools of the caller's only the
    /// answer can be called. Beside them, a free choice becomes <c>required</c> so the model calls a
    /// tool or answers through the answer tool, and <c>none</c> (the last pass of a loop) leaves only
    /// the answer. A tool's name is that call.
    /// </summary>
    private static string AnswerToolChoice(bool callerTools, string? choice)
    {
        if (!callerTools)
        {
            return ResponseFormat.AnswerToolName;
        }
        return choice switch
        {
            null or "" or ToolChoice.Auto or ToolChoice.Required => ToolChoice.Required,
            ToolChoice.None => ResponseFormat.AnswerToolName,
            _ => choice,
        };
    }

    /// <summary>
    /// A schema whose root member <c>type</c> is exactly the string <c>object</c>; the last one
    /// counts when the name is repeated, as Go reads it. Anything else (no type, a list of types,
    /// another name) travels inside the wrapper.
    /// </summary>
    internal static bool RootTypeIsObject(JsonElement schema)
    {
        JsonElement? type = null;
        foreach (var p in schema.EnumerateObject())
        {
            if (p.NameEquals("type"))
            {
                type = p.Value;
            }
        }
        return type is { ValueKind: JsonValueKind.String } t && t.ValueEquals("object");
    }

    /// <summary>
    /// A schema where some object, at any depth, has a member named <c>$ref</c>. It is lexical on
    /// purpose, as the Go library reads it: a pointer such as <c>#/$defs/row</c> would point elsewhere
    /// once the schema sits under the wrapper's <c>answer</c>. The walk keeps its own stack, so no
    /// depth stops it.
    /// </summary>
    internal static bool HoldsRef(JsonElement schema)
    {
        var stack = new Stack<JsonElement>();
        stack.Push(schema);
        while (stack.TryPop(out var e))
        {
            switch (e.ValueKind)
            {
                case JsonValueKind.Object:
                    foreach (var p in e.EnumerateObject())
                    {
                        if (p.NameEquals("$ref"))
                        {
                            return true;
                        }
                        stack.Push(p.Value);
                    }
                    break;
                case JsonValueKind.Array:
                    foreach (var item in e.EnumerateArray())
                    {
                        stack.Push(item);
                    }
                    break;
            }
        }
        return false;
    }

    /// <summary>
    /// The wrapper around a schema, byte for byte as the contract writes it, the schema inside
    /// written exactly as the format delivery writes it.
    /// </summary>
    internal static JsonElement WrapSchema(JsonElement schema)
    {
        var inner = PlexonJson.ToUtf8(schema, PlexonJsonContext.Default.JsonElement);
        var head = """{"type":"object","required":["answer"],"additionalProperties":false,"properties":{"answer":"""u8;
        var b = new byte[head.Length + inner.Length + 2];
        head.CopyTo(b);
        inner.CopyTo(b.AsSpan(head.Length));
        b[^2] = (byte)'}';
        b[^1] = (byte)'}';
        using var doc = JsonDocument.Parse(b, DeepDocument);
        return doc.RootElement.Clone();
    }

    /// <summary>
    /// Reads a reply: the one read Chat and Collect share. <paramref name="reply"/> holds the reply as
    /// received (its text with any marker, every tool call). With no format (a null
    /// <paramref name="spec"/>) only the end-of-answer marker is cut.
    /// <para>
    /// With the tool delivery a reply that calls one of the caller's tools is returned as those calls
    /// and its text, answer calls dropped, and is never checked: inside a tool loop that is the next
    /// step, not an answer. A reply with answer calls and no other is the first one's arguments, the
    /// rest dropped; a reply with no call at all is its text. Either is then read like a text answer
    /// (marker, one fence), checked and mended unless SkipCheck. Wrapped arguments that are not JSON
    /// first try <see cref="UnwrapEdges"/>. With the format delivery the text is read as a document,
    /// and a reply that calls a tool and writes no text is not checked.
    /// </para>
    /// </summary>
    /// <exception cref="PlexonSchemaMismatchException">
    /// The answer misses and no mend made it match. Its problems are those of the text as read, and
    /// its <see cref="PlexonSchemaMismatchException.Response"/> holds that text, with no mends.
    /// </exception>
    internal static ChatResponse Read(AnswerSpec? spec, ChatResponse reply)
    {
        if (spec is null)
        {
            return reply with { Response = ChatResponse.StripFinal(reply.Response) };
        }
        ChatResponse resp;
        // rescue marks wrapped arguments that are not JSON: the edges mend may still find the
        // wrapper in them (see UnwrapEdges).
        var rescue = false;
        if (spec.Tool)
        {
            ToolCall? answer = null;
            List<ToolCall>? others = null;
            foreach (var c in reply.ToolCalls ?? [])
            {
                if (c.Function.Name != ResponseFormat.AnswerToolName)
                {
                    (others ??= []).Add(c);
                }
                else
                {
                    answer ??= c;
                }
            }
            if (others is not null)
            {
                return reply with { ToolCalls = others, Response = ChatResponse.StripFinal(reply.Response) };
            }
            if (answer is not null)
            {
                var (doc, unwrapped) = spec.AnswerText(answer.Function.Arguments);
                resp = reply with { ToolCalls = null, Response = doc, AnswerCall = answer, Unwrapped = unwrapped, DocumentRead = true };
                rescue = spec.Wrapped && !unwrapped && !IsJson(doc);
            }
            else
            {
                resp = reply with { ToolCalls = null, Response = SchemaDocument.Read(reply.Response), DocumentRead = true };
            }
        }
        else
        {
            resp = reply with { Response = SchemaDocument.Read(reply.Response), DocumentRead = true };
        }
        if (spec.Check is null || resp.ToolCallOnly)
        {
            return resp;
        }
        if (rescue)
        {
            var (doc, mends, found, ok) = spec.UnwrapEdges(resp.Response);
            if (ok)
            {
                return resp with { Response = doc, Mends = mends, Unwrapped = true };
            }
            if (found)
            {
                // The wrapper was there and its answer misses: the mends must not run on the
                // arguments as a whole, or a schema that allows an object could accept the wrapper
                // itself.
                throw new PlexonSchemaMismatchException(resp, spec.Check.Check(resp.Response));
            }
        }
        var (text, accepted, problems) = spec.Check.CheckMended(resp.Response);
        if (problems.Count > 0)
        {
            throw new PlexonSchemaMismatchException(resp, problems);
        }
        return accepted.Length == 0 ? resp : resp with { Response = text, Mends = accepted };
    }

    /// <summary>
    /// The document of an answer call's arguments: read like a text answer, then, when the request
    /// sent the wrapper, the value of its <c>answer</c> member exactly as the model wrote it.
    /// Arguments with no such member are the document as they are. <c>Unwrapped</c> says which.
    /// </summary>
    internal (string Document, bool Unwrapped) AnswerText(string args)
    {
        var doc = SchemaDocument.Read(args);
        if (Wrapped && AnswerMember(doc) is { } v)
        {
            return (v, true);
        }
        return (doc, false);
    }

    /// <summary>
    /// Rescues wrapped arguments that are not JSON, read like a text answer. The edges mend runs on
    /// the arguments themselves; when its result is an object with an <c>answer</c> member, that
    /// member's value as written is the candidate, and it goes through the check and the mends like
    /// any answer. <c>Found</c> says the member was there; <c>Ok</c> says the candidate matched, and
    /// the mends are then the edges mend and whatever the candidate needed after it.
    /// <para>
    /// Running the mends on the arguments as a whole would be wrong: the edges mend could hand back
    /// the wrapper itself, which a schema with no root type accepts, and a cut-short wrapper would be
    /// checked as the wrapper and miss.
    /// </para>
    /// </summary>
    private (string Document, Mend[] Mends, bool Found, bool Ok) UnwrapEdges(string args)
    {
        if (CompiledSchema.MendEdges(args) is not { } e || AnswerMember(e) is not { } v)
        {
            return ("", CompiledSchema.NoMends, false, false);
        }
        var (doc, more, problems) = Check!.CheckMended(v);
        if (problems.Count > 0)
        {
            return ("", CompiledSchema.NoMends, true, false);
        }
        return (doc, [new Mend(MendKind.Edges, 1), .. more], true, true);
    }

    /// <summary>
    /// The value of the <c>answer</c> member of a JSON object, as written, white space trimmed; the
    /// last one when the name is repeated, as Go reads it. Null when the text is not a JSON object or
    /// has no such member.
    /// </summary>
    private static string? AnswerMember(string text)
    {
        JsonDocument doc;
        try
        {
            // The same bytes IsJson reads: a lone surrogate becomes U+FFFD instead of an ArgumentException.
            doc = JsonDocument.Parse(Encoding.UTF8.GetBytes(text), DeepDocument);
        }
        catch (JsonException)
        {
            return null;
        }
        using (doc)
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("answer", out var v))
            {
                return null;
            }
            return SchemaDocument.TrimAscii(v.GetRawText());
        }
    }

    /// <summary>Go's <c>json.Valid</c>: the text is one JSON value, white space around it allowed.</summary>
    private static bool IsJson(string text)
    {
        var reader = new Utf8JsonReader(Encoding.UTF8.GetBytes(text), new JsonReaderOptions { MaxDepth = GoMaxDepth });
        try
        {
            while (reader.Read())
            {
            }
            return reader.BytesConsumed > 0 && reader.TokenType != JsonTokenType.None;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
