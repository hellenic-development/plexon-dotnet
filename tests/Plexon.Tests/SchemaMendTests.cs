using System.Diagnostics;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Plexon.Tests;

/// <summary>
/// Go's schemamend_test.go. The vectors under testdata/schemamend are byte-identical copies of the
/// Go library's: each text goes through the document read and then the mends, and the verdict,
/// the mended text and the list of mends must be the same in both libraries.
/// </summary>
public class SchemaMendTests
{
    private static readonly string MendDir = Path.Combine(AppContext.BaseDirectory, "testdata", "schemamend");

    private static readonly Dictionary<string, JsonElement> Files = [];

    private static JsonElement ReadFile(string path)
    {
        lock (Files)
        {
            if (!Files.TryGetValue(path, out var root))
            {
                using var doc = JsonDocument.Parse(File.ReadAllBytes(path), new JsonDocumentOptions { MaxDepth = 1024 });
                root = doc.RootElement.Clone();
                Files[path] = root;
            }
            return root;
        }
    }

    private static string[] VectorFiles()
    {
        var files = Directory.GetFiles(MendDir, "*.json");
        Array.Sort(files, StringComparer.Ordinal);
        Assert.NotEmpty(files);
        return files;
    }

    public static TheoryData<string, string> MendVectorCases()
    {
        var data = new TheoryData<string, string>();
        foreach (var file in VectorFiles())
        {
            foreach (var v in ReadFile(file).EnumerateArray())
            {
                data.Add(Path.GetFileName(file), v.GetProperty("name").GetString()!);
            }
        }
        return data;
    }

    private static JsonElement Vector(string file, string name)
    {
        foreach (var v in ReadFile(Path.Combine(MendDir, file)).EnumerateArray())
        {
            if (v.GetProperty("name").GetString() == name)
            {
                return v;
            }
        }
        throw new InvalidOperationException($"vector \"{name}\" is not in {file}");
    }

    /// <summary>The wire name of a mend kind, as the vectors write it.</summary>
    internal static string KindName(MendKind k) => k switch
    {
        MendKind.Edges => "edges",
        MendKind.NullStrings => "null_strings",
        _ => throw new ArgumentOutOfRangeException(nameof(k)),
    };

    internal static string MendsJson(IEnumerable<Mend> ms) =>
        "[" + string.Join(",", ms.Select(m => $"{{\"kind\":\"{KindName(m.Kind)}\",\"count\":{m.Count}}}")) + "]";

    private static string VectorMendsJson(JsonElement list) =>
        "[" + string.Join(",", list.EnumerateArray().Select(m => $"{{\"kind\":\"{m.GetProperty("kind").GetString()}\",\"count\":{m.GetProperty("count").GetInt32()}}}")) + "]";

    private static string QuoteOrNull(string? s) => s is null ? "null" : "\"" + JsonEncodedText.Encode(s, JavaScriptEncoder.UnsafeRelaxedJsonEscaping) + "\"";

    private static string Join(IEnumerable<SchemaProblem> ps) => string.Join("; ", ps);

    // Go's TestSchemaMendVectors.
    [Theory]
    [MemberData(nameof(MendVectorCases))]
    public void MendVectors(string file, string name)
    {
        var v = Vector(file, name);
        var s = CompiledSchema.Compile(v.GetProperty("schema"));
        var doc = SchemaDocument.Read(v.GetProperty("text").GetString()!);
        var wantValid = v.GetProperty("valid").GetBoolean();
        var wantMended = v.GetProperty("mended").ValueKind == JsonValueKind.Null ? null : v.GetProperty("mended").GetString();

        var (kept, mends, problems) = s.CheckMended(doc);

        var gotMended = mends.Length > 0 ? kept : null;
        Assert.True(wantValid == (problems.Count == 0), $"vector \"{name}\" in {file}: valid is {problems.Count == 0}, want {wantValid}; problems {Join(problems)}");
        Assert.True(QuoteOrNull(wantMended) == QuoteOrNull(gotMended), $"vector \"{name}\" in {file}: mended is {QuoteOrNull(gotMended)}, want {QuoteOrNull(wantMended)}");
        Assert.True(VectorMendsJson(v.GetProperty("mends")) == MendsJson(mends), $"vector \"{name}\" in {file}: mends are {MendsJson(mends)}, want {VectorMendsJson(v.GetProperty("mends"))}");
        // What the caller keeps: the document as read unless a mend was accepted, and the problems
        // of that document on a miss.
        if (mends.Length == 0)
        {
            Assert.Equal(doc, kept);
        }
        if (problems.Count > 0)
        {
            Assert.Equal(Join(s.Check(doc)), Join(problems));
        }
        if (mends.Length > 0)
        {
            Assert.Empty(s.Check(kept));
        }
    }

    // Go's TestSchemaMendVectorFiles.
    [Fact]
    public void MendVectorFiles()
    {
        var seen = new Dictionary<string, string>();
        Assert.Equal(["both.json", "edges.json", "nulls.json"], VectorFiles().Select(Path.GetFileName));
        foreach (var file in VectorFiles())
        {
            var vs = ReadFile(file);
            Assert.NotEqual(0, vs.GetArrayLength());
            foreach (var v in vs.EnumerateArray())
            {
                var name = v.GetProperty("name").GetString()!;
                Assert.NotEmpty(name);
                Assert.True(seen.TryAdd(name, file), $"vector name \"{name}\" is in {seen.GetValueOrDefault(name)} and {file}");
                Assert.True(v.TryGetProperty("valid", out var valid) && valid.ValueKind is JsonValueKind.True or JsonValueKind.False, $"{file}: vector \"{name}\" misses valid");
                Assert.True(v.TryGetProperty("mends", out var ms) && ms.ValueKind == JsonValueKind.Array, $"{file}: vector \"{name}\" misses mends");
                var mended = v.GetProperty("mended").ValueKind != JsonValueKind.Null;
                Assert.True(mended == ms.GetArrayLength() > 0, $"{file}: vector \"{name}\": mended and mends disagree");
                Assert.False(mended && !valid.GetBoolean(), $"{file}: vector \"{name}\": a mended text on a miss");
                foreach (var m in ms.EnumerateArray())
                {
                    Assert.Contains(m.GetProperty("kind").GetString(), new[] { "edges", "null_strings" });
                    Assert.True(m.GetProperty("count").GetInt32() >= 1);
                }
            }
        }
    }

    public static TheoryData<string> HostileTextNames() => [.. HostileTexts.Keys];

    private static readonly Dictionary<string, string> HostileTexts = new()
    {
        ["empty"] = "",
        ["only closers"] = "}}]]}]",
        ["a lone quote"] = "\"",
        ["100 KB of ["] = new string('[', 100 << 10),
        ["100 KB of {"] = string.Concat(Enumerable.Repeat("{\"a\":", 20 << 10)),
        ["a lone surrogate"] = "{\"a\":\"\ud800\"}",
        ["a lone surrogate outside"] = "\udc00{\"a\":null\ud800",
        ["a backslash at the end"] = "{\"a\":\"x\\",
        ["64 levels then a null"] = new string('[', 64) + "null",
        ["nulls everywhere"] = "{\"a\":null,\"l\":[null,{\"a\":null}],\"z\":null",
        // The opening quote hides the nesting from the depth scan, so the text reaches the edges
        // mend with 200000 closers owed and 200000 closers of the other kind to weigh against them.
        ["a quote, then deep [ and as many }"] = "\" " + new string('[', 200000) + new string('}', 200000),
    };

    // Go's TestSchemaMendHostileTexts: no throw, linear time, and a miss reports the problems of the
    // text as written.
    [Theory]
    [MemberData(nameof(HostileTextNames))]
    public void MendHostileTexts(string name)
    {
        var s = CompiledSchema.Compile(JsonDocument.Parse("""{"type":"object","required":["a"],"properties":{"a":{"type":"string"},"l":{"type":"array","items":{"type":"string"}}}}""").RootElement);
        var doc = SchemaDocument.Read(HostileTexts[name]);
        var clock = Stopwatch.StartNew();
        var (kept, mends, problems) = s.CheckMended(doc);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(2), $"CheckMended took {clock.Elapsed}");
        if (problems.Count > 0)
        {
            Assert.Empty(mends);
            Assert.Equal(doc, kept);
            Assert.Equal(Join(s.Check(doc)), Join(problems));
        }
        else
        {
            Assert.Empty(s.Check(kept));
        }
    }

    // A splice keeps every character of the text that it does not replace, a lone surrogate
    // included: the null strings mend works on UTF-8 offsets but cuts the text itself.
    [Fact]
    public void NullStringsKeepsCharactersAroundTheSplice()
    {
        var s = CompiledSchema.Compile(JsonDocument.Parse("""{"type":"object","properties":{"a":{"type":"string"},"b":{"type":"string"},"c":{"type":"integer"}}}""").RootElement);
        var text = "{\"b\":\"😀 é \ud800\",\"a\":null,\"c\":\"x\"}";
        // c misses, so only a miss comes back; the fill is still pinned through the fill alone.
        var (filled, n) = s.NullStrings(text);
        Assert.Equal(1, n);
        Assert.Equal("{\"b\":\"😀 é \ud800\",\"a\":\"\",\"c\":\"x\"}", filled);
    }
}
