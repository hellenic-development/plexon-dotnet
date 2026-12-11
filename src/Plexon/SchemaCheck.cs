using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;

namespace Plexon;

// This file holds the library's own check of a JSON document against the JSON Schema of a
// response format or a tool. It covers a fixed part of JSON Schema 2020-12: the keywords a
// response format needs. A schema that uses anything beyond that part is refused before the
// request is sent, so a check never passes a document by skipping a rule it cannot read.
//
// It is a port of the Go library's schemacheck.go, rule for rule. The shared vectors under
// tests/Plexon.Tests/testdata/schemacheck and testdata/schematexts hold both to the same answers,
// letter for letter. Where .NET and Go differ by default (UTF-16 against UTF-8 order, string
// length, white space, number precision, duplicate member names), the code below does what Go
// does, and says so where it happens.

/// <summary>A refusal: the schema cannot be compiled. Message is the refusal core text, letter for letter.</summary>
internal sealed class SchemaRefusedException(string text) : Exception(text)
{
    internal static SchemaRefusedException Keyword(string keyword, string ptr) =>
        new($"schema keyword \"{keyword}\" at {ptr} is not supported by the check");

    internal static SchemaRefusedException Malformed(string keyword, string ptr, string reason) =>
        new($"schema keyword \"{keyword}\" at {ptr} is malformed: {reason}");

    internal static SchemaRefusedException Ref(string reference, string ptr, string what) =>
        new($"schema $ref \"{reference}\" at {ptr} {what}");

    internal static SchemaRefusedException NotSchema(string ptr) =>
        new($"schema at {(ptr.Length == 0 ? "(root)" : ptr)} is not an object or a boolean");

    internal static SchemaRefusedException TooDeep() =>
        new($"schema is nested deeper than {CompiledSchema.MaxSchemaDepth.ToString(CultureInfo.InvariantCulture)} levels");

    /// <summary>
    /// The text of a walk that ran out of stack: a long chain of <c>$ref</c> recurses once per hop.
    /// Go's stack grows, so Go has no such text; .NET's does not, and a stack overflow kills the
    /// process, so every recursive walk here checks the stack first.
    /// </summary>
    internal const string ChainedTooDeepText = "schema references are chained too deep to check";
}

/// <summary>
/// A compiled JSON Schema. It is never changed after <see cref="Compile"/> returns, so one value
/// serves any number of concurrent checks.
/// </summary>
internal sealed partial class CompiledSchema
{
    /// <summary>Where the check stops counting.</summary>
    internal const int MaxProblems = 10;

    /// <summary>The deepest nesting of objects and arrays a document may have.</summary>
    internal const int MaxDepth = 64;

    /// <summary>
    /// The deepest nesting of objects and arrays a schema may have, the outermost one being level 1.
    /// The same limit as Go's, and the depth <see cref="JsonValue.SchemaOptions"/> reads.
    /// </summary>
    internal const int MaxSchemaDepth = 512;

    private readonly SchemaNode root;

    private CompiledSchema(SchemaNode root) => this.root = root;

    /// <summary>
    /// Compiles a schema. Throws <see cref="SchemaRefusedException"/> with the core text of the first
    /// refusal found, walking members in code point order of their names.
    /// </summary>
    internal static CompiledSchema Compile(JsonElement schema)
    {
        if (schema.ValueKind == JsonValueKind.Undefined)
        {
            throw SchemaRefusedException.NotSchema("");
        }
        // The schema is read again from its raw text, so it goes through the same decoding as a
        // document: a duplicate member name keeps its last value, as Go's map does, and every
        // number keeps its literal. The raw text keeps any comment or trailing comma the caller's
        // parse allowed, so the schema has its own lenient reader options; documents stay strict.
        // The depth is a property of the whole text, so it is refused before the parse and before
        // any keyword, as in Go. Comments are skipped by that count, as the parse skips them.
        var raw = schema.GetRawText();
        if (TooDeep(raw, MaxSchemaDepth, skipComments: true))
        {
            throw SchemaRefusedException.TooDeep();
        }
        if (!JsonValue.TryParse(raw, JsonValue.SchemaOptions, out var doc))
        {
            throw SchemaRefusedException.NotSchema("");
        }
        try
        {
            var c = new SchemaCompiler(doc);
            var root = c.CompileNode(doc, "");
            // Link every $ref. A target that the walk did not reach (a position inside a definition
            // that is not itself a schema keyword) is compiled here, which may add references of its
            // own, so the list can grow while it is walked.
            for (var i = 0; i < c.Pending.Count; i++)
            {
                var p = c.Pending[i];
                p.Node.Ref = c.CompileNode(p.Raw, p.Target);
            }
            c.FindLoop();
            return new CompiledSchema(root);
        }
        catch (InsufficientExecutionStackException)
        {
            throw new SchemaRefusedException(SchemaRefusedException.ChainedTooDeepText);
        }
    }

    /// <summary>
    /// Checks a document text that was already read by <see cref="SchemaDocument.Read"/>. Empty list
    /// on a match. At most ten problems. Safe for concurrent calls: a compiled schema is never changed.
    /// </summary>
    internal IReadOnlyList<SchemaProblem> Check(string text)
    {
        if (text.Length == 0)
        {
            return Whole("empty answer");
        }
        if (TooDeep(text, MaxDepth, skipComments: false))
        {
            return Whole("nested deeper than 64 levels");
        }
        if (!JsonValue.TryParse(text, out var doc))
        {
            return Whole("not a JSON document");
        }
        var r = new CheckRun(MaxProblems, []);
        try
        {
            r.Eval(root, doc, "", "");
        }
        catch (InsufficientExecutionStackException)
        {
            // The walk ran out of stack partway: the problems found so far are not the answer.
            return Whole(SchemaRefusedException.ChainedTooDeepText);
        }
        return r.Problems;

        static SchemaProblem[] Whole(string message) => [new SchemaProblem { Message = message }];
    }

    /// <summary>
    /// Scans the text, before any parse, for objects and arrays nested deeper than
    /// <paramref name="limit"/>. Brackets inside string literals do not count, nor, with
    /// <paramref name="skipComments"/>, inside a <c>//</c> or <c>/* */</c> comment (a schema's raw
    /// text keeps the comments the caller's parse skipped; a document allows none). The counter is
    /// not floored: stray closing brackets take it below zero, and it is compared as it stands.
    /// Every character the scan looks at is ASCII, so UTF-16 code units give what Go's bytes give.
    /// </summary>
    private static bool TooDeep(string text, int limit, bool skipComments)
    {
        int depth = 0, backslashes = 0;
        var inString = false;
        for (var i = 0; i < text.Length; i++)
        {
            var b = text[i];
            if (skipComments && !inString && b == '/' && i + 1 < text.Length)
            {
                if (text[i + 1] == '/')
                {
                    // The parser ends a line comment at a CR as well as at an LF.
                    var end = text.AsSpan(i + 2).IndexOfAny('\r', '\n');
                    i = end < 0 ? text.Length : i + 2 + end;
                    continue;
                }
                if (text[i + 1] == '*')
                {
                    var end = text.IndexOf("*/", i + 2, StringComparison.Ordinal);
                    i = end < 0 ? text.Length : end + 1;
                    continue;
                }
            }
            if (inString)
            {
                if (b == '\\')
                {
                    backslashes++;
                    continue;
                }
                if (b == '"' && backslashes % 2 == 0)
                {
                    inString = false;
                }
                backslashes = 0;
                continue;
            }
            switch (b)
            {
                case '"':
                    inString = true;
                    backslashes = 0;
                    break;
                case '{' or '[':
                    depth++;
                    if (depth > limit)
                    {
                        return true;
                    }
                    break;
                case '}' or ']':
                    depth--;
                    break;
            }
        }
        return false;
    }
}

/// <summary>Reads the JSON document out of an answer, and writes the repair message.</summary>
internal static class SchemaDocument
{
    private static readonly char[] AsciiSpace = [' ', '\t', '\r', '\n'];

    private static readonly string[] Markers = ["<final>true</final>", "<final>false</final>"];

    private const string Fence = "```";

    /// <summary>
    /// Takes the JSON document out of an answer: trims white space (space, tab, CR and LF only),
    /// cuts one leading <c>&lt;final&gt;</c> marker and takes off one Markdown code fence around the
    /// whole text. Anything else is left as it is.
    /// </summary>
    internal static string Read(string text)
    {
        var s = TrimAscii(text);
        foreach (var m in Markers)
        {
            if (s.StartsWith(m, StringComparison.Ordinal))
            {
                s = s[m.Length..];
                break;
            }
        }
        s = TrimAscii(s);
        return OneFencedBlock(s) is { } body ? TrimAscii(body) : s;
    }

    /// <summary>Trims space, tab, CR and LF from both ends, and nothing else.</summary>
    internal static string TrimAscii(string text) => text.Trim(AsciiSpace);

    /// <summary>
    /// The body of <paramref name="s"/> when it is exactly one fenced block: three backticks, an
    /// opening line of at most one word, a body without three backticks in a row, three backticks.
    /// Null otherwise.
    /// </summary>
    private static string? OneFencedBlock(string s)
    {
        if (s.Length < 2 * Fence.Length || !s.StartsWith(Fence, StringComparison.Ordinal) || !s.EndsWith(Fence, StringComparison.Ordinal))
        {
            return null;
        }
        var inner = s[Fence.Length..^Fence.Length];
        var lf = inner.IndexOf('\n', StringComparison.Ordinal);
        if (lf < 0)
        {
            return null;
        }
        var body = inner[(lf + 1)..];
        if (TrimAscii(inner[..lf]).IndexOfAny(AsciiSpace) >= 0 || body.Contains(Fence, StringComparison.Ordinal))
        {
            return null;
        }
        return body;
    }

    /// <summary>The message that asks the model to answer again after a mismatch, naming every problem.</summary>
    internal static string RepairText(IReadOnlyList<SchemaProblem> problems) =>
        "Your previous answer did not match the required JSON schema. Problems: "
        + string.Join("; ", problems)
        + ". Answer again with the JSON document only: no Markdown code fence and no other text.";
}

/// <summary>One schema position: a boolean schema or a schema object.</summary>
internal sealed class SchemaNode(string ptr)
{
    /// <summary>The JSON Pointer of the position in the schema.</summary>
    internal readonly string Ptr = ptr;

    internal bool Always;
    internal bool Never;

    internal SchemaNode? Ref;
    internal string RefText = "";
    internal string RefPtr = "";
    internal string[]? Types;
    internal List<object?>? Enum;
    internal bool HasConst;
    internal object? ConstValue;

    internal SchemaBound? Minimum;
    internal SchemaBound? Maximum;
    internal SchemaBound? ExclusiveMinimum;
    internal SchemaBound? ExclusiveMaximum;

    // -1 when absent.
    internal long MinLength = -1;
    internal long MaxLength = -1;
    internal long MinItems = -1;
    internal long MaxItems = -1;

    internal SchemaNode? Items;
    internal List<string>? Required;
    internal Dictionary<string, SchemaNode>? Properties;
    internal SchemaNode? AdditionalProperties;
    internal List<SchemaNode>? AnyOf;
}

/// <summary>A numeric bound with its literal as written, which the problem message repeats.</summary>
internal sealed record SchemaBound(string Literal, JsonDecimal Value);

/// <summary>Compiles one schema document into nodes; used once.</summary>
internal sealed class SchemaCompiler(object? doc)
{
    /// <summary>
    /// The keywords JSON Schema gives a meaning that this check does not test. A schema that holds
    /// one is refused, because passing a document while ignoring one of its rules would be a false
    /// yes. The last four belong to older drafts, whose validators still assert them.
    /// </summary>
    private static readonly HashSet<string> RefusedKeywords = new(StringComparer.Ordinal)
    {
        "allOf", "oneOf", "not", "if", "then", "else",
        "pattern", "patternProperties", "propertyNames",
        "prefixItems", "contains", "minContains", "maxContains",
        "uniqueItems", "multipleOf", "minProperties", "maxProperties",
        "dependentRequired", "dependentSchemas",
        "unevaluatedProperties", "unevaluatedItems",
        "$anchor", "$dynamicRef", "$dynamicAnchor", "$vocabulary",
        "contentEncoding", "contentMediaType", "contentSchema",
        "dependencies", "additionalItems", "$recursiveRef", "$recursiveAnchor",
    };

    private static readonly string[] TypeNames = ["null", "boolean", "object", "array", "number", "string", "integer"];

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private readonly Dictionary<string, SchemaNode> nodes = new(StringComparer.Ordinal);

    /// <summary>Every node in the order the compile reached it; the loop search starts from each in turn.</summary>
    private readonly List<SchemaNode> order = [];

    /// <summary>The $ref keywords found, linked once the walk is over.</summary>
    internal List<(SchemaNode Node, string Target, object? Raw)> Pending { get; } = [];

    /// <summary>Compiles the schema at <paramref name="ptr"/>, once: a second call answers the same node.</summary>
    internal SchemaNode CompileNode(object? v, string ptr)
    {
        RuntimeHelpers.EnsureSufficientExecutionStack();
        if (nodes.TryGetValue(ptr, out var known))
        {
            return known;
        }
        var n = new SchemaNode(ptr);
        switch (v)
        {
            case bool b:
                n.Always = b;
                n.Never = !b;
                nodes[ptr] = n;
                order.Add(n);
                return n;
            case Dictionary<string, object?> m:
                nodes[ptr] = n;
                order.Add(n);
                foreach (var k in JsonValue.SortedKeys(m))
                {
                    Keyword(n, k, m[k], ptr + "/" + JsonValue.EscapePointer(k));
                }
                return n;
            default:
                throw SchemaRefusedException.NotSchema(ptr);
        }
    }

    private void Keyword(SchemaNode n, string k, object? v, string kp)
    {
        switch (k)
        {
            case "type":
                CompileType(n, v, kp);
                break;
            case "properties":
                {
                    if (v is not Dictionary<string, object?> m)
                    {
                        throw SchemaRefusedException.Malformed(k, kp, "must be an object");
                    }
                    n.Properties = new Dictionary<string, SchemaNode>(m.Count, StringComparer.Ordinal);
                    foreach (var name in JsonValue.SortedKeys(m))
                    {
                        n.Properties[name] = CompileNode(m[name], kp + "/" + JsonValue.EscapePointer(name));
                    }
                    break;
                }
            case "$defs" or "definitions":
                {
                    if (v is not Dictionary<string, object?> m)
                    {
                        throw SchemaRefusedException.Malformed(k, kp, "must be an object");
                    }
                    foreach (var name in JsonValue.SortedKeys(m))
                    {
                        CompileNode(m[name], kp + "/" + JsonValue.EscapePointer(name));
                    }
                    break;
                }
            case "additionalProperties":
                n.AdditionalProperties = CompileNode(v, kp);
                break;
            case "items":
                n.Items = CompileNode(v, kp);
                break;
            case "anyOf":
                {
                    if (v is not List<object?> { Count: > 0 } l)
                    {
                        throw SchemaRefusedException.Malformed(k, kp, "must be a list of at least one schema");
                    }
                    n.AnyOf = [];
                    for (var i = 0; i < l.Count; i++)
                    {
                        n.AnyOf.Add(CompileNode(l[i], kp + "/" + i.ToString(CultureInfo.InvariantCulture)));
                    }
                    break;
                }
            case "required":
                {
                    if (v is not List<object?> l)
                    {
                        throw SchemaRefusedException.Malformed(k, kp, "must be a list of strings");
                    }
                    n.Required = [];
                    foreach (var e in l)
                    {
                        if (e is not string s)
                        {
                            throw SchemaRefusedException.Malformed(k, kp, "must be a list of strings");
                        }
                        n.Required.Add(s);
                    }
                    break;
                }
            case "enum":
                n.Enum = v as List<object?> ?? throw SchemaRefusedException.Malformed(k, kp, "must be a list");
                break;
            case "const":
                n.ConstValue = v;
                n.HasConst = true;
                break;
            case "minimum" or "maximum" or "exclusiveMinimum" or "exclusiveMaximum":
                {
                    // An exponent beyond plus or minus 1000 cannot be compared, and a bound that
                    // asserts nothing would pass every number.
                    if (v is not JsonNumber num || num.Value.Opaque)
                    {
                        throw SchemaRefusedException.Malformed(k, kp, "must be a number");
                    }
                    var b = new SchemaBound(num.Literal, num.Value);
                    switch (k)
                    {
                        case "minimum":
                            n.Minimum = b;
                            break;
                        case "maximum":
                            n.Maximum = b;
                            break;
                        case "exclusiveMinimum":
                            n.ExclusiveMinimum = b;
                            break;
                        default:
                            n.ExclusiveMaximum = b;
                            break;
                    }
                    break;
                }
            case "minLength" or "maxLength" or "minItems" or "maxItems":
                {
                    if (v is not JsonNumber num || !num.Value.TryCount(out var count))
                    {
                        throw SchemaRefusedException.Malformed(k, kp, "must be a non-negative integer");
                    }
                    switch (k)
                    {
                        case "minLength":
                            n.MinLength = count;
                            break;
                        case "maxLength":
                            n.MaxLength = count;
                            break;
                        case "minItems":
                            n.MinItems = count;
                            break;
                        default:
                            n.MaxItems = count;
                            break;
                    }
                    break;
                }
            case "$ref":
                {
                    if (v is not string reference)
                    {
                        throw SchemaRefusedException.Malformed(k, kp, "must be a string");
                    }
                    var (target, raw) = Resolve(reference, kp);
                    n.RefText = reference;
                    n.RefPtr = kp;
                    Pending.Add((n, target, raw));
                    break;
                }
            case "$id":
                if (n.Ptr.Length != 0)
                {
                    throw SchemaRefusedException.Keyword(k, kp);
                }
                break;
            default:
                if (RefusedKeywords.Contains(k))
                {
                    throw SchemaRefusedException.Keyword(k, kp);
                }
                // A keyword that is read and not asserted, or a name JSON Schema does not know:
                // ignored, and its value is not walked.
                break;
        }
    }

    private static void CompileType(SchemaNode n, object? v, string kp)
    {
        const string shape = "must be a type name or a list of type names";
        string[] names;
        switch (v)
        {
            case string s:
                names = [s];
                break;
            case List<object?> { Count: > 0 } l:
                names = new string[l.Count];
                for (var i = 0; i < l.Count; i++)
                {
                    names[i] = l[i] as string ?? throw SchemaRefusedException.Malformed("type", kp, shape);
                }
                break;
            default:
                throw SchemaRefusedException.Malformed("type", kp, shape);
        }
        foreach (var name in names)
        {
            if (Array.IndexOf(TypeNames, name) < 0)
            {
                throw SchemaRefusedException.Malformed("type", kp, $"unknown type \"{name}\"");
            }
        }
        n.Types = names;
    }

    /// <summary>
    /// Finds the target of a $ref inside the schema's own document, and answers the target's
    /// canonical pointer and its raw value.
    /// </summary>
    private (string Target, object? Raw) Resolve(string reference, string kp)
    {
        if (reference == "#")
        {
            return ("", doc);
        }
        if (!reference.StartsWith('#'))
        {
            throw SchemaRefusedException.Ref(reference, kp, "leaves the document");
        }
        var nothing = SchemaRefusedException.Ref(reference, kp, "points at nothing");
        // Percent-decoding works on the UTF-8 bytes, as Go's url.PathUnescape does. A segment
        // whose bytes are not UTF-8 is kept as null: it names no member, as in Go, where such a
        // string can never equal a decoded JSON name.
        if (!TryPathUnescape(Encoding.UTF8.GetBytes(reference[1..]), out var frag) || frag.Length == 0 || frag[0] != (byte)'/')
        {
            throw nothing;
        }
        var segs = new List<string?>();
        var rest = frag.AsSpan(1);
        while (true)
        {
            var slash = rest.IndexOf((byte)'/');
            var seg = slash < 0 ? rest : rest[..slash];
            if (!TryUnescapeSegment(seg, out var unescaped))
            {
                throw nothing;
            }
            segs.Add(TryUtf8(unescaped));
            if (slash < 0)
            {
                break;
            }
            rest = rest[(slash + 1)..];
        }
        if (segs[0] is not ("$defs" or "definitions"))
        {
            throw SchemaRefusedException.Ref(reference, kp, "leaves the document");
        }
        if (segs.Count == 1)
        {
            // The map of definitions itself is not a schema.
            throw nothing;
        }
        var cur = doc;
        var canon = new StringBuilder();
        foreach (var s in segs)
        {
            if (s is null)
            {
                throw nothing;
            }
            switch (cur)
            {
                case Dictionary<string, object?> m:
                    if (!m.TryGetValue(s, out cur))
                    {
                        throw nothing;
                    }
                    break;
                case List<object?> l:
                    // Go's strconv.Atoi plus the round trip through Itoa: plain digits, no sign,
                    // no leading zero.
                    if (!IsIndex(s) || !int.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out var i) || i >= l.Count)
                    {
                        throw nothing;
                    }
                    cur = l[i];
                    break;
                default:
                    throw nothing;
            }
            canon.Append('/').Append(JsonValue.EscapePointer(s));
        }
        return cur is Dictionary<string, object?> or bool ? (canon.ToString(), cur) : throw nothing;
    }

    private static bool IsIndex(string s) =>
        s.Length > 0 && (s == "0" || s[0] != '0') && s.All(char.IsAsciiDigit);

    private static string? TryUtf8(byte[] b)
    {
        try
        {
            return StrictUtf8.GetString(b);
        }
        catch (DecoderFallbackException)
        {
            return null;
        }
    }

    /// <summary>Go's url.PathUnescape: %XX becomes its byte, a bad % sequence fails, + stays +.</summary>
    private static bool TryPathUnescape(byte[] s, out byte[] decoded)
    {
        var o = new List<byte>(s.Length);
        for (var i = 0; i < s.Length; i++)
        {
            if (s[i] != (byte)'%')
            {
                o.Add(s[i]);
                continue;
            }
            if (i + 2 >= s.Length || !char.IsAsciiHexDigit((char)s[i + 1]) || !char.IsAsciiHexDigit((char)s[i + 2]))
            {
                decoded = [];
                return false;
            }
            o.Add((byte)((HexValue(s[i + 1]) << 4) | HexValue(s[i + 2])));
            i += 2;
        }
        decoded = [.. o];
        return true;

        static int HexValue(byte c) => c <= '9' ? c - '0' : (c | 0x20) - 'a' + 10;
    }

    /// <summary>Turns ~1 into / and ~0 into ~, and refuses any other use of ~.</summary>
    private static bool TryUnescapeSegment(ReadOnlySpan<byte> s, out byte[] unescaped)
    {
        var o = new List<byte>(s.Length);
        for (var i = 0; i < s.Length; i++)
        {
            if (s[i] != (byte)'~')
            {
                o.Add(s[i]);
                continue;
            }
            if (i + 1 == s.Length || (s[i + 1] != (byte)'0' && s[i + 1] != (byte)'1'))
            {
                unescaped = [];
                return false;
            }
            o.Add(s[i + 1] == (byte)'0' ? (byte)'~' : (byte)'/');
            i++;
        }
        unescaped = [.. o];
        return true;
    }

    /// <summary>
    /// Refuses a cycle of $ref and anyOf edges: a walk that comes back to a schema without stepping
    /// into the document. Schemas are tried in the order the compile reached them, edges in the
    /// order $ref then anyOf (in list order). The refusal names the last $ref followed before the
    /// walk came back to a schema already on it.
    /// </summary>
    internal void FindLoop()
    {
        const int OnPath = 1, Done = 2;
        var state = new Dictionary<SchemaNode, int>(ReferenceEqualityComparer.Instance);
        // path holds the nodes on the current walk; refAt[i] is true when the edge out of path[i]
        // that is being followed is the node's $ref.
        var path = new List<SchemaNode>();
        var refAt = new List<bool>();

        foreach (var n in order)
        {
            if (!state.ContainsKey(n))
            {
                Visit(n);
            }
        }

        void Visit(SchemaNode n)
        {
            RuntimeHelpers.EnsureSufficientExecutionStack();
            state[n] = OnPath;
            path.Add(n);
            refAt.Add(false);
            var last = path.Count - 1;
            if (n.Ref is { } r)
            {
                refAt[last] = true;
                switch (state.GetValueOrDefault(r))
                {
                    case OnPath:
                        throw SchemaRefusedException.Ref(n.RefText, n.RefPtr, "loops back to itself");
                    case 0:
                        Visit(r);
                        break;
                }
                refAt[last] = false;
            }
            foreach (var alt in n.AnyOf ?? [])
            {
                switch (state.GetValueOrDefault(alt))
                {
                    case OnPath:
                        // An anyOf edge closes the loop: report the last $ref followed inside it.
                        var start = path.IndexOf(alt);
                        for (var i = last - 1; i >= start; i--)
                        {
                            if (refAt[i])
                            {
                                throw SchemaRefusedException.Ref(path[i].RefText, path[i].RefPtr, "loops back to itself");
                            }
                        }
                        // Unreachable: a loop needs a $ref.
                        break;
                    case 0:
                        Visit(alt);
                        break;
                }
            }
            path.RemoveAt(last);
            refAt.RemoveAt(last);
            state[n] = Done;
        }
    }
}

/// <summary>
/// Collects problems up to its limit. An anyOf alternative is tried with a run of limit 1, since
/// only "matches or not" counts there.
/// </summary>
/// <param name="limit">Where this run stops recording.</param>
/// <param name="tried">
/// Remembers, for the whole check, whether an anyOf alternative matched the value at a document
/// path. Every run of one check shares it. Without it, anyOf nested over $ref tries the same
/// alternative at the same place again and again, exponential in the depth. It lives here and
/// never on the compiled schema, which stays read-only for concurrent checks. Within a check the
/// path fixes the value, so the answer never changes.
/// </param>
internal sealed class CheckRun(int limit, Dictionary<(SchemaNode Alt, string Path), bool> tried)
{
    internal List<SchemaProblem> Problems { get; } = [];

    private bool Full => Problems.Count >= limit;

    private void Add(string path, string keyword, string message)
    {
        if (!Full)
        {
            Problems.Add(new SchemaProblem { Path = path, Keyword = keyword, Message = message });
        }
    }

    /// <summary>
    /// Checks value <paramref name="v"/> at <paramref name="path"/> against <paramref name="n"/>.
    /// <paramref name="via"/> is the keyword that led to n, which names the problem when n is the
    /// false schema.
    /// </summary>
    internal void Eval(SchemaNode n, object? v, string path, string via)
    {
        RuntimeHelpers.EnsureSufficientExecutionStack();
        if (Full || n.Always)
        {
            return;
        }
        if (n.Never)
        {
            Add(path, via, via == "additionalProperties" ? "property is not allowed" : "no value is allowed here");
            return;
        }
        if (n.Ref is { } r)
        {
            Eval(r, v, path, "$ref");
            if (Full)
            {
                return;
            }
        }
        if (n.Types is { } types)
        {
            var actual = JsonValue.TypeOf(v);
            if (!types.Any(t => t == actual || (t == "number" && actual == "integer")))
            {
                Add(path, "type", "expected " + string.Join(" or ", types) + ", got " + actual);
                return;
            }
        }
        if (n.Enum is { } allowed && !allowed.Any(e => JsonValue.Equal(e, v)))
        {
            Add(path, "enum", "not one of the allowed values");
        }
        if (n.HasConst && !JsonValue.Equal(n.ConstValue, v))
        {
            Add(path, "const", "not the required value");
        }
        switch (v)
        {
            case JsonNumber num:
                CheckNumber(n, num.Value, path);
                break;
            case string s:
                {
                    // Length in code points, never UTF-16 code units.
                    long k = s.EnumerateRunes().Count();
                    if (n.MinLength >= 0 && k < n.MinLength)
                    {
                        Add(path, "minLength", $"must have at least {Itoa(n.MinLength)} characters, has {Itoa(k)}");
                    }
                    if (n.MaxLength >= 0 && k > n.MaxLength)
                    {
                        Add(path, "maxLength", $"must have at most {Itoa(n.MaxLength)} characters, has {Itoa(k)}");
                    }
                    break;
                }
            case List<object?> l:
                {
                    long k = l.Count;
                    if (n.MinItems >= 0 && k < n.MinItems)
                    {
                        Add(path, "minItems", $"must have at least {Itoa(n.MinItems)} items, has {Itoa(k)}");
                    }
                    if (n.MaxItems >= 0 && k > n.MaxItems)
                    {
                        Add(path, "maxItems", $"must have at most {Itoa(n.MaxItems)} items, has {Itoa(k)}");
                    }
                    if (n.Items is { } items)
                    {
                        for (var i = 0; i < l.Count; i++)
                        {
                            if (Full)
                            {
                                return;
                            }
                            Eval(items, l[i], path + "/" + Itoa(i), "items");
                        }
                    }
                    break;
                }
            case Dictionary<string, object?> m:
                foreach (var name in n.Required ?? [])
                {
                    if (!m.ContainsKey(name))
                    {
                        Add(path, "required", $"missing required property \"{name}\"");
                    }
                }
                if (n.Properties is not null || n.AdditionalProperties is not null)
                {
                    foreach (var name in JsonValue.SortedKeys(m))
                    {
                        if (Full)
                        {
                            return;
                        }
                        var p = path + "/" + JsonValue.EscapePointer(name);
                        if (n.Properties is not null && n.Properties.TryGetValue(name, out var child))
                        {
                            Eval(child, m[name], p, "properties");
                        }
                        else if (n.AdditionalProperties is { } extra)
                        {
                            Eval(extra, m[name], p, "additionalProperties");
                        }
                    }
                }
                break;
        }
        if (n.AnyOf is { } anyOf && !Full)
        {
            foreach (var alt in anyOf)
            {
                if (!tried.TryGetValue((alt, path), out var matched))
                {
                    var attempt = new CheckRun(1, tried);
                    attempt.Eval(alt, v, path, "anyOf");
                    matched = attempt.Problems.Count == 0;
                    tried[(alt, path)] = matched;
                }
                if (matched)
                {
                    return;
                }
            }
            Add(path, "anyOf", $"matches none of the {Itoa(anyOf.Count)} alternatives");
        }
    }

    private void CheckNumber(SchemaNode n, JsonDecimal d, string path)
    {
        if (n.Minimum is { } min && d.TryCompare(min.Value, out var c) && c < 0)
        {
            Add(path, "minimum", "must be at least " + min.Literal);
        }
        if (n.Maximum is { } max && d.TryCompare(max.Value, out c) && c > 0)
        {
            Add(path, "maximum", "must be at most " + max.Literal);
        }
        if (n.ExclusiveMinimum is { } emin && d.TryCompare(emin.Value, out c) && c <= 0)
        {
            Add(path, "exclusiveMinimum", "must be greater than " + emin.Literal);
        }
        if (n.ExclusiveMaximum is { } emax && d.TryCompare(emax.Value, out c) && c >= 0)
        {
            Add(path, "exclusiveMaximum", "must be less than " + emax.Literal);
        }
    }

    private static string Itoa(long n) => n.ToString(CultureInfo.InvariantCulture);
}

/// <summary>A JSON number as its literal, with its exact value beside it.</summary>
internal sealed class JsonNumber(string literal)
{
    internal string Literal { get; } = literal;

    internal JsonDecimal Value { get; } = JsonDecimal.Parse(literal);
}

/// <summary>
/// The decoded form of a JSON value the check walks, the twin of what Go's decoder gives with
/// UseNumber: null, a boxed bool, a string, a <see cref="JsonNumber"/>, a list, or a dictionary
/// that keeps the last of a duplicate member name.
/// </summary>
internal static class JsonValue
{
    private static readonly object True = true;
    private static readonly object False = false;

    /// <summary>The reader of a document: strict JSON.</summary>
    internal static readonly JsonReaderOptions DocumentOptions = new()
    {
        MaxDepth = 128,
        CommentHandling = JsonCommentHandling.Disallow,
        AllowTrailingCommas = false,
    };

    /// <summary>
    /// The reader of a schema. Its text is the raw text of a <see cref="JsonElement"/> the caller
    /// parsed, so it is JSON under whatever options the caller chose: comments and trailing commas
    /// are skipped, and the depth goes to <see cref="CompiledSchema.MaxSchemaDepth"/>, which the
    /// compile checks before it reads.
    /// </summary>
    internal static readonly JsonReaderOptions SchemaOptions = new()
    {
        MaxDepth = CompiledSchema.MaxSchemaDepth,
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    /// <summary>
    /// Parses text that must be exactly one JSON value (RFC 8259), white space around it allowed.
    /// Go's encoding/json does not skip a byte order mark, so neither does this.
    /// </summary>
    internal static bool TryParse(string text, out object? value) => TryParse(text, DocumentOptions, out value);

    /// <summary>Parses text that must be exactly one JSON value, read with <paramref name="options"/>.</summary>
    internal static bool TryParse(string text, JsonReaderOptions options, out object? value)
    {
        value = null;
        if (text.StartsWith((char)0xFEFF))
        {
            return false;
        }
        // A lone surrogate in the text becomes U+FFFD here, as it would in Go's UTF-8 string.
        var reader = new Utf8JsonReader(Encoding.UTF8.GetBytes(text), options);
        try
        {
            if (!reader.Read())
            {
                return false;
            }
            value = ReadValue(ref reader);
            return !reader.Read();
        }
        catch (JsonException)
        {
            value = null;
            return false;
        }
    }

    private static object? ReadValue(ref Utf8JsonReader reader)
    {
        switch (reader.TokenType)
        {
            case JsonTokenType.Null:
                return null;
            case JsonTokenType.True:
                return True;
            case JsonTokenType.False:
                return False;
            case JsonTokenType.Number:
                return new JsonNumber(Encoding.UTF8.GetString(reader.ValueSpan));
            case JsonTokenType.String:
                return ReadString(ref reader);
            case JsonTokenType.StartArray:
                {
                    var l = new List<object?>();
                    while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
                    {
                        l.Add(ReadValue(ref reader));
                    }
                    return l;
                }
            case JsonTokenType.StartObject:
                {
                    var m = new Dictionary<string, object?>(StringComparer.Ordinal);
                    while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
                    {
                        var name = ReadString(ref reader);
                        reader.Read();
                        // The last of a duplicate name wins, as in Go's map.
                        m[name] = ReadValue(ref reader);
                    }
                    return m;
                }
            default:
                throw new JsonException("unexpected token " + reader.TokenType);
        }
    }

    /// <summary>
    /// Reads a string or a member name. An escape is undone the way Go's encoding/json undoes it,
    /// so a lone surrogate escape (<c>"\ud800"</c>) becomes U+FFFD instead of failing.
    /// </summary>
    internal static string ReadString(ref Utf8JsonReader reader)
    {
        // The reader runs over one array, so the value is always one span.
        var raw = Encoding.UTF8.GetString(reader.ValueSpan);
        return reader.ValueIsEscaped ? Unescape(raw) : raw;
    }

    private static string Unescape(string s)
    {
        var b = new StringBuilder(s.Length);
        for (var i = 0; i < s.Length; i++)
        {
            var c = s[i];
            if (c != '\\')
            {
                b.Append(c);
                continue;
            }
            c = s[++i];
            switch (c)
            {
                case 'b':
                    b.Append('\b');
                    break;
                case 'f':
                    b.Append('\f');
                    break;
                case 'n':
                    b.Append('\n');
                    break;
                case 'r':
                    b.Append('\r');
                    break;
                case 't':
                    b.Append('\t');
                    break;
                case 'u':
                    {
                        var r = Hex4(s, i + 1);
                        i += 4;
                        if (char.IsSurrogate(r))
                        {
                            // A pair is two escapes in a row; anything else is a lone surrogate.
                            if (char.IsHighSurrogate(r) && i + 6 < s.Length && s[i + 1] == '\\' && s[i + 2] == 'u'
                                && Hex4(s, i + 3) is var low && char.IsLowSurrogate(low))
                            {
                                b.Append(r).Append(low);
                                i += 6;
                            }
                            else
                            {
                                b.Append((char)0xFFFD);
                            }
                            break;
                        }
                        b.Append(r);
                        break;
                    }
                default:
                    // " \ and /.
                    b.Append(c);
                    break;
            }
        }
        return b.ToString();

        static char Hex4(string s, int at) => (char)int.Parse(s.AsSpan(at, 4), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// The member names of <paramref name="m"/> in code point order, which is the byte order of UTF-8.
    /// </summary>
    internal static string[] SortedKeys(Dictionary<string, object?> m)
    {
        var keys = m.Keys.ToArray();
        Array.Sort(keys, CodePointOrder.Instance);
        return keys;
    }

    /// <summary>Writes a JSON Pointer segment: ~ as ~0 and / as ~1.</summary>
    internal static string EscapePointer(string s) =>
        s.AsSpan().IndexOfAny('~', '/') < 0 ? s : s.Replace("~", "~0", StringComparison.Ordinal).Replace("/", "~1", StringComparison.Ordinal);

    /// <summary>The JSON type a message names: an integer is a number with no fractional part.</summary>
    internal static string TypeOf(object? v) => v switch
    {
        bool => "boolean",
        string => "string",
        List<object?> => "array",
        Dictionary<string, object?> => "object",
        JsonNumber n => n.Value.IsInteger ? "integer" : "number",
        _ => "null",
    };

    /// <summary>
    /// Compares two values as JSON values: numbers by their exact value, strings code point for
    /// code point, lists in order and objects by their member set.
    /// </summary>
    internal static bool Equal(object? a, object? b)
    {
        switch (a)
        {
            case null:
                return b is null;
            case bool xb:
                return b is bool yb && xb == yb;
            case string xs:
                return b is string ys && string.Equals(xs, ys, StringComparison.Ordinal);
            case JsonNumber xn:
                return b is JsonNumber yn && xn.Value.Equal(yn.Value);
            case List<object?> xl:
                {
                    if (b is not List<object?> yl || xl.Count != yl.Count)
                    {
                        return false;
                    }
                    for (var i = 0; i < xl.Count; i++)
                    {
                        if (!Equal(xl[i], yl[i]))
                        {
                            return false;
                        }
                    }
                    return true;
                }
            case Dictionary<string, object?> xm:
                {
                    if (b is not Dictionary<string, object?> ym || xm.Count != ym.Count)
                    {
                        return false;
                    }
                    foreach (var (k, xv) in xm)
                    {
                        if (!ym.TryGetValue(k, out var yv) || !Equal(xv, yv))
                        {
                            return false;
                        }
                    }
                    return true;
                }
            default:
                return false;
        }
    }
}

/// <summary>
/// Orders strings by Unicode code point, which is the byte order of UTF-8 and the order Go sorts
/// map keys in. <see cref="StringComparer.Ordinal"/> is UTF-16 order and puts U+FF5E after
/// U+1F600, whose surrogates (D800 to DFFF) sort below FF5E. Moving the surrogates above every
/// other code unit before comparing gives code point order for well formed strings.
/// </summary>
internal sealed class CodePointOrder : IComparer<string>
{
    internal static readonly CodePointOrder Instance = new();

    public int Compare(string? x, string? y)
    {
        x ??= "";
        y ??= "";
        var n = Math.Min(x.Length, y.Length);
        for (var i = 0; i < n; i++)
        {
            if (x[i] != y[i])
            {
                return Rank(x[i]).CompareTo(Rank(y[i]));
            }
        }
        return x.Length.CompareTo(y.Length);

        // A surrogate (D800..DFFF) is half of a code point at U+10000 or above, so it must sort
        // after every unit E000..FFFF: surrogates go up to F800..FFFF, and E000..FFFF go down to
        // D800..F7FF. Units below D800 keep their value.
        static int Rank(char c) => c < 0xD800 ? c : c >= 0xE000 ? c - 0x800 : c + 0x2000;
    }
}

/// <summary>
/// An exact JSON number: digits times ten to the power Exp. It never goes through a float, so
/// 9007199254740993 stays itself and 1e-400 stays above zero.
/// </summary>
internal readonly record struct JsonDecimal
{
    private const long MaxExponent = 1000;

    internal bool Neg { get; init; }

    /// <summary>No leading or trailing zeros; empty for zero.</summary>
    internal string Digits { get; init; }

    internal long Exp { get; init; }

    /// <summary>
    /// Marks a literal whose written exponent is beyond plus or minus 1000. It is not an integer, it
    /// equals only the same literal, and no bound is asserted against it.
    /// </summary>
    internal bool Opaque { get; init; }

    internal string Literal { get; init; }

    /// <summary>Reads a JSON number literal. The literal is valid JSON: it was parsed before.</summary>
    internal static JsonDecimal Parse(string lit)
    {
        var s = lit;
        var neg = false;
        if (s.StartsWith('-'))
        {
            neg = true;
            s = s[1..];
        }
        s = s.ToLowerInvariant();
        var e = s.IndexOf('e', StringComparison.Ordinal);
        var mant = e < 0 ? s : s[..e];
        long exp = 0;
        if (e >= 0)
        {
            var expPart = s[(e + 1)..];
            if (expPart.StartsWith('+'))
            {
                expPart = expPart[1..];
            }
            long sign = 1;
            if (expPart.StartsWith('-'))
            {
                sign = -1;
                expPart = expPart[1..];
            }
            expPart = expPart.TrimStart('0');
            if (expPart.Length > 4)
            {
                return new JsonDecimal { Neg = neg, Digits = "", Opaque = true, Literal = lit };
            }
            var magnitude = expPart.Length == 0 ? 0 : long.Parse(expPart, NumberStyles.None, CultureInfo.InvariantCulture);
            if (magnitude > MaxExponent)
            {
                return new JsonDecimal { Neg = neg, Digits = "", Opaque = true, Literal = lit };
            }
            exp = sign * magnitude;
        }
        var dot = mant.IndexOf('.', StringComparison.Ordinal);
        var intPart = dot < 0 ? mant : mant[..dot];
        var frac = dot < 0 ? "" : mant[(dot + 1)..];
        var digits = (intPart + frac).TrimStart('0');
        exp -= frac.Length;
        var trimmed = digits.TrimEnd('0');
        exp += digits.Length - trimmed.Length;
        return trimmed.Length == 0
            ? new JsonDecimal { Neg = false, Digits = "", Exp = 0, Literal = lit }
            : new JsonDecimal { Neg = neg, Digits = trimmed, Exp = exp, Literal = lit };
    }

    internal bool IsInteger => !Opaque && (Digits.Length == 0 || Exp >= 0);

    /// <summary>Answers the value as a whole number from 0 to 2147483647.</summary>
    internal bool TryCount(out long count)
    {
        count = 0;
        if (!IsInteger || Neg)
        {
            return false;
        }
        if (Digits.Length == 0)
        {
            return true;
        }
        if (Digits.Length + Exp > 10)
        {
            return false;
        }
        var n = long.Parse(Digits + new string('0', (int)Exp), NumberStyles.None, CultureInfo.InvariantCulture);
        if (n > int.MaxValue)
        {
            return false;
        }
        count = n;
        return true;
    }

    internal bool Equal(JsonDecimal e)
    {
        if (Opaque || e.Opaque)
        {
            return Opaque && e.Opaque && Literal == e.Literal;
        }
        return Neg == e.Neg && Digits == e.Digits && Exp == e.Exp;
    }

    /// <summary>Compares with <paramref name="e"/>: -1, 0 or 1. False when either side is opaque.</summary>
    internal bool TryCompare(JsonDecimal e, out int result)
    {
        result = 0;
        if (Opaque || e.Opaque)
        {
            return false;
        }
        int ds = Sign, es = e.Sign;
        if (ds != es)
        {
            result = ds < es ? -1 : 1;
            return true;
        }
        if (ds == 0)
        {
            return true;
        }
        var m = CompareMagnitude(e);
        result = ds < 0 ? -m : m;
        return true;
    }

    private int Sign => Digits.Length == 0 ? 0 : Neg ? -1 : 1;

    /// <summary>Compares two non-zero absolute values.</summary>
    private int CompareMagnitude(JsonDecimal e)
    {
        // The position of the leading digit decides first.
        long da = Exp + Digits.Length, ea = e.Exp + e.Digits.Length;
        if (da != ea)
        {
            return da < ea ? -1 : 1;
        }
        // Same leading position: compare digit by digit, the shorter one padded with zeros.
        string a = Digits, b = e.Digits;
        for (var i = 0; i < Math.Max(a.Length, b.Length); i++)
        {
            var x = i < a.Length ? a[i] : '0';
            var y = i < b.Length ? b[i] : '0';
            if (x != y)
            {
                return x < y ? -1 : 1;
            }
        }
        return 0;
    }
}
