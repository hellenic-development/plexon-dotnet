using System.Text;
using System.Text.Json;

namespace Plexon;

// The mends a call with a response format tries on an answer that missed its schema, before it
// reports the miss. It is a port of the Go library's schemamend.go, rule for rule; the shared
// vectors under tests/Plexon.Tests/testdata/schemamend hold both to the same texts, letter for
// letter. A mend is free (no call is made) and is only ever a candidate: it is kept when the check
// passes on the mended text and on nothing less.

/// <summary>
/// A mend the library made to an answer that missed its schema, kept only because the mended answer
/// passed the whole check (<see cref="ChatResponse.Mends"/>). A mend makes no call.
/// </summary>
public enum MendKind
{
    /// <summary>
    /// The document taken out of the text around it (a sentence, a code fence). Only brackets are
    /// touched inside it: a closer missing at the end is written, one that matches nothing is dropped.
    /// </summary>
    Edges,

    /// <summary>
    /// <c>""</c> written where the answer had <c>null</c> for a plain string: a place whose schema
    /// <c>type</c> is exactly <c>"string"</c>, with no <c>enum</c> and no <c>const</c>.
    /// </summary>
    NullStrings,
}

/// <summary>One mend of an answer and how many places it touched (<see cref="ChatResponse.Mends"/>).</summary>
/// <param name="Kind">What was mended.</param>
/// <param name="Count">How many places.</param>
public sealed record Mend(MendKind Kind, int Count);

internal sealed partial class CompiledSchema
{
    /// <summary>The mends of an answer that needed none, one shared instance so defaults compare equal.</summary>
    internal static readonly Mend[] NoMends = [];

    /// <summary>
    /// How many <c>$ref</c> links the null mend follows from one schema position. The compiler
    /// already refuses a loop; the cap keeps the walk bounded whatever the schema, and is the same
    /// number in every library.
    /// </summary>
    internal const int MaxRefHops = 32;

    private const string NullLiteral = "null";

    private static readonly char[] AsciiSpace = [' ', '\t', '\r', '\n'];

    /// <summary>
    /// Checks <paramref name="doc"/>, a document already read by <see cref="SchemaDocument.Read"/>,
    /// and tries the mends before it reports a miss. Answers the text to keep (<paramref name="doc"/>
    /// itself, or the mended document when a mend was accepted), the mends that were accepted, and
    /// the problems of <paramref name="doc"/> when nothing made it match. A miss always reports the
    /// problems of the text the model wrote, never those of a half-mended one.
    /// </summary>
    internal (string Document, Mend[] Mends, IReadOnlyList<SchemaProblem> Problems) CheckMended(string doc)
    {
        var p0 = Check(doc);
        if (p0.Count == 0)
        {
            return (doc, NoMends, p0);
        }
        if (!IsWholeDocumentProblem(p0))
        {
            // A JSON document that misses: only the null mend can help.
            var (f, n) = NullStrings(doc);
            if (n > 0 && Check(f).Count == 0)
            {
                return (f, [new Mend(MendKind.NullStrings, n)], []);
            }
            return (doc, NoMends, p0);
        }
        if (p0[0].Message != "not a JSON document")
        {
            // An empty answer or one nested too deep: nothing to mend.
            return (doc, NoMends, p0);
        }
        if (MendEdges(doc) is not { } e)
        {
            return (doc, NoMends, p0);
        }
        var p1 = Check(e);
        if (p1.Count == 0)
        {
            return (e, [new Mend(MendKind.Edges, 1)], p1);
        }
        if (IsWholeDocumentProblem(p1))
        {
            // Still not JSON, or a mend that nests deeper than 64 levels: a miss.
            return (doc, NoMends, p0);
        }
        var (filled, count) = NullStrings(e);
        if (count > 0 && Check(filled).Count == 0)
        {
            return (filled, [new Mend(MendKind.Edges, 1), new Mend(MendKind.NullStrings, count)], []);
        }
        return (doc, NoMends, p0);
    }

    /// <summary>
    /// The one problem the check gives a text it never walked: empty, nested too deep, or not JSON.
    /// Those are the only problems with no keyword and no path.
    /// </summary>
    private static bool IsWholeDocumentProblem(IReadOnlyList<SchemaProblem> ps) =>
        ps.Count == 1 && ps[0].Keyword.Length == 0 && ps[0].Path.Length == 0;

    /// <summary>
    /// Takes the first JSON object or array out of <paramref name="text"/> and mends its edges: text
    /// before and after it is left out, a closer of the wrong kind gets the closers it skipped written
    /// in front of it, a closer that matches nothing owed is dropped, and closers missing at the end
    /// are added after one dangling comma is dropped. Null when the text has no opener, ends inside a
    /// string, or needed no mending.
    /// <para>
    /// A port of RecoverJson in pnoe-ai, character for character, with one deliberate difference:
    /// the white space trimmed before the dangling comma is ASCII only. Every character it looks at
    /// is ASCII, so UTF-16 code units give what Go's bytes give. It keeps a count of each closer owed,
    /// so "this closer is somewhere in the stack" is a look at a count, and the mend stays linear in
    /// the text however deep the stack grows.
    /// </para>
    /// </summary>
    internal static string? MendEdges(string text)
    {
        var start = text.AsSpan().IndexOfAny('{', '[');
        if (start < 0)
        {
            return null;
        }
        var output = new StringBuilder(text.Length - start + 8);
        var owed = new Stack<char>(); // the closers owed, innermost on top
        int owedBraces = 0, owedBrackets = 0;
        bool inString = false, escaped = false;
        for (var i = start; i < text.Length; i++)
        {
            var c = text[i];
            if (inString)
            {
                output.Append(c);
                if (escaped)
                {
                    escaped = false;
                }
                else if (c == '\\')
                {
                    escaped = true;
                }
                else if (c == '"')
                {
                    inString = false;
                }
                continue;
            }
            switch (c)
            {
                case '"':
                    inString = true;
                    output.Append(c);
                    break;
                case '{':
                    owed.Push('}');
                    owedBraces++;
                    output.Append(c);
                    break;
                case '[':
                    owed.Push(']');
                    owedBrackets++;
                    output.Append(c);
                    break;
                case '}' or ']':
                    // A closer of the other kind closes what it skipped first; one that matches
                    // nothing owed is a stray and is dropped.
                    while (owed.Count > 0 && owed.Peek() != c && IsOwed(c))
                    {
                        output.Append(Pop());
                    }
                    if (owed.Count > 0 && owed.Peek() == c)
                    {
                        output.Append(Pop());
                    }
                    break;
                default:
                    output.Append(c);
                    break;
            }
            if (owed.Count == 0)
            {
                break;
            }
        }
        if (inString)
        {
            return null;
        }
        if (owed.Count > 0)
        {
            var end = output.Length;
            while (end > 0 && Array.IndexOf(AsciiSpace, output[end - 1]) >= 0)
            {
                end--;
            }
            if (end > 0 && output[end - 1] == ',')
            {
                end--;
            }
            output.Length = end;
            while (owed.Count > 0)
            {
                output.Append(owed.Pop());
            }
        }
        var mended = output.ToString();
        return string.Equals(mended, text, StringComparison.Ordinal) ? null : mended;

        bool IsOwed(char closer) => closer == '}' ? owedBraces > 0 : owedBrackets > 0;

        char Pop()
        {
            var top = owed.Pop();
            if (top == '}')
            {
                owedBraces--;
            }
            else
            {
                owedBrackets--;
            }
            return top;
        }
    }

    /// <summary>
    /// Writes <c>""</c> over every <c>null</c> in <paramref name="doc"/>, a JSON document, that sits
    /// where the schema asks for a plain string, and answers the text and how many it wrote.
    /// <para>
    /// It splices the text instead of decoding and encoding it again: a re-encode would reorder keys,
    /// rewrite number literals such as <c>1.50</c> and change escapes and white space. The tokens are
    /// walked with their UTF-8 byte offsets beside the schema positions, numbers are never parsed
    /// (a literal no double holds, such as <c>1e999</c>, does not stop the walk), and each chosen
    /// offset is turned back into a character offset of <paramref name="doc"/>, so every character
    /// that is not replaced stays as written.
    /// </para>
    /// </summary>
    internal (string Text, int Count) NullStrings(string doc)
    {
        var bytes = Encoding.UTF8.GetBytes(doc);
        var at = new List<int>();
        try
        {
            var reader = new Utf8JsonReader(bytes, JsonValue.DocumentOptions);
            if (!reader.Read() || !NullWalk(ref reader, RefChain(root), at))
            {
                return (doc, 0);
            }
        }
        catch (JsonException)
        {
            return (doc, 0);
        }
        if (at.Count == 0)
        {
            return (doc, 0);
        }
        var b = new StringBuilder(doc.Length);
        int lastByte = 0, lastChar = 0;
        foreach (var offset in at)
        {
            // A null starts a token, so no segment splits a UTF-8 sequence, and a lone surrogate of
            // the text (three bytes of U+FFFD) still counts as the one character it was.
            var charAt = lastChar + Encoding.UTF8.GetCharCount(bytes, lastByte, offset - lastByte);
            b.Append(doc, lastChar, charAt - lastChar).Append("\"\"");
            lastByte = offset + NullLiteral.Length;
            lastChar = charAt + NullLiteral.Length;
        }
        b.Append(doc, lastChar, doc.Length - lastChar);
        return (b.ToString(), at.Count);
    }

    /// <summary>
    /// The positions of a value whose schema position is <paramref name="n"/>: <paramref name="n"/>,
    /// then every position its <c>$ref</c> chain reaches, at most <see cref="MaxRefHops"/> links.
    /// </summary>
    private static List<SchemaNode> RefChain(SchemaNode? n)
    {
        var chain = new List<SchemaNode>();
        if (n is null)
        {
            return chain;
        }
        chain.Add(n);
        for (var hop = 0; hop < MaxRefHops && n.Ref is { } next; hop++)
        {
            n = next;
            chain.Add(n);
        }
        return chain;
    }

    /// <summary>A position that asks for a string and nothing else: type exactly "string", no enum, no const.</summary>
    private static bool IsPlainString(SchemaNode n) =>
        n.Types is ["string"] && n.Enum is null && !n.HasConst;

    /// <summary>
    /// Walks the value whose first token the reader is on, beside its positions
    /// <paramref name="ps"/>, and records the byte offset of each null to replace. False when the
    /// tokens end early; the caller then mends nothing. A document the check accepted as JSON does
    /// not do that, and nests no deeper than 64 levels, so the recursion is bounded.
    /// </summary>
    private static bool NullWalk(ref Utf8JsonReader reader, List<SchemaNode> ps, List<int> at)
    {
        switch (reader.TokenType)
        {
            case JsonTokenType.Null:
                if (ps.Exists(IsPlainString))
                {
                    at.Add(checked((int)reader.TokenStartIndex));
                }
                return true;
            case JsonTokenType.StartObject:
                while (true)
                {
                    if (!reader.Read())
                    {
                        return false;
                    }
                    if (reader.TokenType == JsonTokenType.EndObject)
                    {
                        return true;
                    }
                    // Every occurrence of a repeated name is walked: the check keeps the last, but a
                    // null under any of them is the model's.
                    var name = JsonValue.ReadString(ref reader);
                    var member = new List<SchemaNode>();
                    foreach (var p in ps)
                    {
                        if (p.Properties is not null && p.Properties.TryGetValue(name, out var child))
                        {
                            member = RefChain(child);
                            break;
                        }
                    }
                    if (!reader.Read() || !NullWalk(ref reader, member, at))
                    {
                        return false;
                    }
                }
            case JsonTokenType.StartArray:
                {
                    var item = new List<SchemaNode>();
                    foreach (var p in ps)
                    {
                        if (p.Items is { } items)
                        {
                            item = RefChain(items);
                            break;
                        }
                    }
                    while (true)
                    {
                        if (!reader.Read())
                        {
                            return false;
                        }
                        if (reader.TokenType == JsonTokenType.EndArray)
                        {
                            return true;
                        }
                        if (!NullWalk(ref reader, item, at))
                        {
                            return false;
                        }
                    }
                }
            default:
                // A string, a number (never parsed), true or false.
                return true;
        }
    }
}
