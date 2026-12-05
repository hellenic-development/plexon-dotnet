using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Plexon;

namespace CompanyChat;

/// <summary>
/// The one knowledge store of the company this help desk reads. <c>--knowledge</c> names it, and
/// the program finds it once, at startup (<see cref="KnowledgeDesk.FindStoreAsync"/>).
/// </summary>
internal sealed record DeskStore(string Id, string Slug, string Name);

/// <summary>What one call of a knowledge tool gives the turn.</summary>
/// <param name="Text">The tool message the model reads.</param>
/// <param name="Passages">The passages the page lists under the reply.</param>
/// <param name="Cost">What the call cost, in microcredits.</param>
internal sealed record KnowledgeAnswer(string Text, IReadOnlyList<PassageView> Passages, long Cost)
{
    /// <summary>An answer that is one sentence for the model, with nothing for the page and no cost.</summary>
    public static KnowledgeAnswer Sentence(string text) => new(text, [], 0);
}

/// <summary>The help desk's side of the company's knowledge stores: finding the store, wording a call, and keeping what a turn found.</summary>
internal static class KnowledgeDesk
{
    /// <summary>The two tools that read the company's knowledge stores, the library's names.</summary>
    public static bool IsKnowledgeTool(string name) => name is Account.KnowledgeSearchTool or Account.KnowledgeReadTool;

    /// <summary>A sentence a tool message may hold when a tool did not answer.</summary>
    public const string ToolUnavailable = "The tool is not available right now.";

    /// <summary>The sentence for arguments that do not decode.</summary>
    public const string BadArguments = "The arguments of that call were not valid JSON.";

    /// <summary>
    /// The knowledge search's own sentence for an empty query. The library refuses one before it
    /// sends anything, so this server gives the model the tool's words itself.
    /// </summary>
    public const string EmptyQuery = "query is empty. Send what to look for, in the language the documents are written in.";

    /// <summary>Answers a read whose answer came from another store of the company (see <see cref="Shop"/>'s RunKnowledgeAsync).</summary>
    public const string NotOurStore = "That passage is not among the documents this help desk reads.";

    /// <summary>Answers a search's arguments that are JSON but do not fit the tool (see <see cref="DecodeArguments"/>).</summary>
    public const string SearchArgs = "The arguments did not fit the tool. plexon_knowledge_search takes query (a string), queries (a list of strings), stores (a list of strings) and max_results (a whole number).";

    /// <summary>Answers a read's arguments that are JSON but do not fit the tool (see <see cref="DecodeArguments"/>).</summary>
    public const string ReadArgs = "The arguments did not fit the tool. plexon_knowledge_read takes ref, store and document (strings), and before, after, page and max_chars (whole numbers).";

    /// <summary>
    /// Decodes the model's arguments for a knowledge tool into a <see cref="KnowledgeSearchRequest"/>
    /// or a <see cref="KnowledgeReadRequest"/>. When they do not decode it answers null, and
    /// <paramref name="sentence"/> is what the model reads.
    /// <para>
    /// The members the shop overwrites are dropped first (a search's <c>stores</c>, a read's
    /// <c>store</c> when its ref is missing, blank or not a string), so a value of the wrong type
    /// there costs the model nothing. A member whose value is null is dropped too: Go and the server
    /// read a null number as zero, where System.Text.Json refuses it. A name written twice keeps
    /// only its last value, null or not, as in the Go example. Empty arguments read as
    /// <c>{}</c>. Arguments that are JSON but still do not fit the tool get a sentence that names
    /// what the tool takes, not the one for arguments that are not JSON.
    /// </para>
    /// </summary>
    public static T? DecodeArguments<T>(ToolCall call, JsonTypeInfo<T> type, out string sentence) where T : class
    {
        sentence = "";
        var raw = call.Function.Arguments.Trim();
        if (raw.Length == 0)
        {
            raw = "{}";
        }
        var search = call.Function.Name == Account.KnowledgeSearchTool;
        var notFit = search ? SearchArgs : ReadArgs;
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(raw);
        }
        catch (JsonException)
        {
            sentence = BadArguments;
            return null;
        }
        var buffer = new ArrayBufferWriter<byte>();
        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                sentence = notFit;
                return null;
            }
            // A name written twice keeps only its last value, as it does in the Go example, which
            // decodes into a map. Collecting the members first makes the ref read here the one the
            // decode below reads, even when the last one is null and is dropped.
            var members = new Dictionary<string, JsonProperty>(StringComparer.Ordinal);
            var order = new List<string>();
            foreach (var p in root.EnumerateObject())
            {
                if (!members.ContainsKey(p.Name))
                {
                    order.Add(p.Name);
                }
                members[p.Name] = p;
            }
            var reference = members.TryGetValue("ref", out var r) && r.Value.ValueKind == JsonValueKind.String ? r.Value.GetString()! : "";
            var dropStore = !search && string.IsNullOrWhiteSpace(reference);
            using var w = new Utf8JsonWriter(buffer);
            w.WriteStartObject();
            foreach (var name in order)
            {
                var p = members[name];
                if (p.Value.ValueKind == JsonValueKind.Null || (search && name == "stores") || (dropStore && name == "store"))
                {
                    continue;
                }
                p.WriteTo(w);
            }
            w.WriteEndObject();
        }
        try
        {
            if (JsonSerializer.Deserialize(buffer.WrittenSpan, type) is { } request)
            {
                return request;
            }
        }
        catch (JsonException)
        {
        }
        sentence = notFit;
        return null;
    }

    /// <summary>
    /// Answers the store <paramref name="value"/> names: its id (in any case), its slug or one of its
    /// aliases. A value that names none answers null, and <paramref name="error"/> is the sentence
    /// the program ends with.
    /// </summary>
    public static DeskStore? PickStore(IReadOnlyList<KnowledgeStore> stores, string value, out string error)
    {
        error = "";
        foreach (var st in stores)
        {
            if (string.Equals(st.Id, value, StringComparison.OrdinalIgnoreCase) || st.Slug == value || st.Aliases.Contains(value))
            {
                return new DeskStore(st.Id, st.Slug, st.Name);
            }
        }
        var has = stores.Count switch
        {
            0 => "none",
            1 => "1 knowledge store",
            var n => string.Create(CultureInfo.InvariantCulture, $"{n} knowledge stores"),
        };
        error = $"The company has no knowledge store whose id, slug or alias is \"{value}\". It has {has}.";
        return null;
    }

    /// <summary>
    /// Reads the company's stores once, before the server listens, and answers the one
    /// <paramref name="value"/> names. Listing the stores is free. When it finds none, or the list
    /// cannot be read in 30 seconds, it answers no store and the sentence the program ends with.
    /// </summary>
    public static async Task<(DeskStore? Store, string Error)> FindStoreAsync(PlexonClient client, string value)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        Knowledge k;
        try
        {
            k = await client.GetKnowledgeStoresAsync(cts.Token);
        }
        catch (Exception e)
        {
            return (null, "The company's knowledge stores could not be read: " + e.Message);
        }
        var store = PickStore(k.Stores, value, out var error);
        return (store, error);
    }

    /// <summary>
    /// Words a call of a knowledge tool for the page, as <see cref="WebPages.ToolStep"/> words a web
    /// tool's call. It names the store by its name. The model wrote the arguments; ones that do not
    /// decode still get a sentence.
    /// </summary>
    public static string Step(ToolCall call, string store)
    {
        store = WebPages.Clip(store, 60);
        KnowledgeToolArgs args;
        var ok = true;
        try
        {
            args = call.DecodeArguments(ShopJson.Default.KnowledgeToolArgs) ?? new();
        }
        catch (JsonException)
        {
            (args, ok) = (new(), false);
        }
        static string OneLine(string? s, int n) => WebPages.Clip(string.Join(' ', (s ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)), n);
        var (query, document) = (OneLine(args.Query, 80), OneLine(args.Document, 80));
        if (call.Function.Name == Account.KnowledgeSearchTool)
        {
            return ok && query != "" ? "Searching " + store + " for \"" + query + "\"" : "Searching " + store;
        }
        if (!ok)
        {
            return "Reading " + store;
        }
        if (!string.IsNullOrWhiteSpace(args.Ref))
        {
            return "Reading more of " + store;
        }
        return document != "" ? "Reading " + document + " in " + store : "Listing the documents in " + store;
    }

    /// <summary>
    /// Words for the page what the knowledge field of a call did, as <see cref="Step"/> words a call
    /// of a knowledge tool: the passages Plexon handed the model with the question, none, or a search
    /// that could not run. The page lists no passage for it: the field's answer names passages and
    /// holds none of their text. A message with nothing to search for (no_query) gets no line, an
    /// empty string: no store failed, and the turn never asks on one today.
    /// </summary>
    public static string InCallStep(KnowledgeUsage k, string store)
    {
        store = WebPages.Clip(store, 60);
        return k switch
        {
            { Reason: KnowledgeReason.NoQuery } => "",
            { Served: false } => store + " could not be searched",
            { Passages.Count: 0 } => "Found no passage in " + store + " for the question",
            { Passages.Count: 1 } => "Read 1 passage from " + store,
            _ => string.Create(CultureInfo.InvariantCulture, $"Read {k.Passages.Count} passages from {store}"),
        };
    }

    /// <summary>
    /// A passage as the page lists it. The text is the company's own documents and is clipped: the
    /// list shows a taste of each passage, and the model read the whole of it.
    /// </summary>
    public static PassageView NewPassage(string reference, string document, IReadOnlyList<string> path, string key, string text) => new()
    {
        Ref = reference,
        Document = WebPages.Clip(document, 200),
        Path = [.. path.Select(part => WebPages.Clip(part, 120))],
        Key = WebPages.Clip(key, 120),
        Text = WebPages.Clip(text, 600),
    };

    // The model's copy of an answer is written the way the Go example writes it with encoding/json:
    // the same members in the same order, a member Go leaves out when empty left out here, and the
    // fee never. Text goes as UTF-8, not escaped: it goes to the model, never into HTML.
    // The relaxed encoder still writes a character outside the Basic Multilingual Plane, such as an
    // emoji, as a pair of \uXXXX escapes, where Go writes it as it is. A JavaScriptEncoder of our own
    // would take pointers and unsafe code, so Write undoes those pairs instead (RawPairs).
    private static readonly JsonWriterOptions ModelJson = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>A search's answer as the model reads it: the typed result in JSON, without its fee.</summary>
    public static string ForModel(KnowledgeSearchResult res) => Write(w =>
    {
        w.WriteStartObject();
        w.WriteString("query", res.Query);
        w.WriteStartArray("results");
        foreach (var h in res.Results)
        {
            w.WriteStartObject();
            w.WriteString("ref", h.Ref);
            w.WriteString("store", h.Store);
            w.WriteString("document", h.Document);
            WriteList(w, "path", h.Path);
            WriteIfSet(w, "key", h.Key);
            w.WriteString("text", h.Text);
            w.WriteNumber("score", h.Score);
            WriteList(w, "match", h.Match);
            WriteIfSet(w, "similar", h.Similar);
            WriteIfSet(w, "truncated", h.Truncated);
            w.WriteEndObject();
        }
        w.WriteEndArray();
        WriteIfSet(w, "note", res.Note);
        w.WriteEndObject();
    });

    /// <summary>A read's answer as the model reads it: the typed result in JSON, without its fee.</summary>
    public static string ForModel(KnowledgeReadResult res) => Write(w =>
    {
        w.WriteStartObject();
        WriteIfSet(w, "store", res.Store);
        WriteIfSet(w, "document", res.Document);
        if (res.Passages is { } passages)
        {
            w.WriteStartArray("passages");
            foreach (var p in passages)
            {
                w.WriteStartObject();
                w.WriteString("ref", p.Ref);
                WriteList(w, "path", p.Path);
                WriteIfSet(w, "key", p.Key);
                w.WriteString("text", p.Text);
                w.WriteEndObject();
            }
            w.WriteEndArray();
        }
        if (res.Outline is { } outline)
        {
            w.WriteStartArray("outline");
            foreach (var o in outline)
            {
                w.WriteStartObject();
                WriteList(w, "path", o.Path);
                w.WriteString("ref", o.Ref);
                w.WriteNumber("chars", o.Chars);
                w.WriteEndObject();
            }
            w.WriteEndArray();
        }
        WriteIfSet(w, "pages", res.Pages);
        WriteIfSet(w, "page", res.Page);
        WriteIfSet(w, "text", res.Text);
        if (res.Documents is { } documents)
        {
            w.WriteStartArray("documents");
            foreach (var d in documents)
            {
                w.WriteStartObject();
                w.WriteString("document", d.Document);
                w.WriteNumber("passages", d.Passages);
                w.WriteNumber("chars", d.Chars);
                w.WriteEndObject();
            }
            w.WriteEndArray();
        }
        // A list of the company's stores never comes here: it names no store, so the shop drops it.
        WriteIfSet(w, "total", res.Total);
        WriteIfSet(w, "truncated", res.Truncated);
        WriteIfSet(w, "note", res.Note);
        w.WriteEndObject();
    });

    private static string Write(Action<Utf8JsonWriter> write)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var w = new Utf8JsonWriter(buffer, ModelJson))
        {
            write(w);
        }
        return RawPairs(Encoding.UTF8.GetString(buffer.WrittenSpan));
    }

    /// <summary>
    /// Writes each escaped surrogate pair of <paramref name="json"/> (two <c>\uXXXX</c> escapes that
    /// stand for one emoji, say) as the character it stands for. Every other escape is kept. A backslash in the writer's output always
    /// starts an escape, so an escaped backslash is stepped over whole and never read as the start
    /// of a pair.
    /// </summary>
    internal static string RawPairs(string json)
    {
        if (!json.Contains("\\u", StringComparison.Ordinal))
        {
            return json;
        }
        var b = new StringBuilder(json.Length);
        for (var i = 0; i < json.Length; i++)
        {
            if (json[i] != '\\' || i + 1 == json.Length)
            {
                b.Append(json[i]);
                continue;
            }
            if (json[i + 1] == 'u' && Hex(json, i + 2) is { } high && char.IsHighSurrogate(high)
                && i + 12 <= json.Length && json[i + 6] == '\\' && json[i + 7] == 'u'
                && Hex(json, i + 8) is { } low && char.IsLowSurrogate(low))
            {
                b.Append(high).Append(low);
                i += 11;
                continue;
            }
            b.Append(json, i, 2);
            i++;
        }
        return b.ToString();

        static char? Hex(string s, int at) =>
            at + 4 <= s.Length && ushort.TryParse(s.AsSpan(at, 4), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var v) ? (char)v : null;
    }

    private static void WriteList(Utf8JsonWriter w, string name, IReadOnlyList<string> values)
    {
        w.WriteStartArray(name);
        foreach (var v in values)
        {
            w.WriteStringValue(v);
        }
        w.WriteEndArray();
    }

    private static void WriteIfSet(Utf8JsonWriter w, string name, string value)
    {
        if (value != "")
        {
            w.WriteString(name, value);
        }
    }

    private static void WriteIfSet(Utf8JsonWriter w, string name, int value)
    {
        if (value != 0)
        {
            w.WriteNumber(name, value);
        }
    }

    private static void WriteIfSet(Utf8JsonWriter w, string name, bool value)
    {
        if (value)
        {
            w.WriteBoolean(name, value);
        }
    }
}

/// <summary>Keeps the passages one turn's knowledge tools found, each once, by its ref, in the order found.</summary>
internal sealed class Shelf
{
    private readonly HashSet<string> _seen = new(StringComparer.Ordinal);
    private readonly List<PassageView> _list = [];

    /// <summary>Every passage kept, in the order found.</summary>
    public IReadOnlyList<PassageView> List => _list;

    /// <summary>Keeps the passages not seen before and answers them.</summary>
    public List<PassageView> Add(IEnumerable<PassageView> found)
    {
        var fresh = new List<PassageView>();
        foreach (var p in found)
        {
            if (!_seen.Add(p.Ref))
            {
                continue;
            }
            _list.Add(p);
            fresh.Add(p);
        }
        return fresh;
    }
}
