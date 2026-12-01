using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace Plexon.Tests;

/// <summary>
/// Go's schemacheck_test.go. The vectors under testdata/schemacheck and testdata/schematexts are
/// byte-identical copies of the Go library's, so both libraries are held to the same answers.
/// Every vector is its own test case, named by its file and its name.
/// </summary>
public class SchemaCheckTests
{
    private static readonly string CheckDir = Path.Combine(AppContext.BaseDirectory, "testdata", "schemacheck");
    private static readonly string TextsDir = Path.Combine(AppContext.BaseDirectory, "testdata", "schematexts");

    // The files of testdata/schemacheck and how many vectors each holds.
    private static readonly Dictionary<string, int> ExpectedFiles = new()
    {
        ["document.json"] = 42,
        ["drift.json"] = 33,
        ["keywords.json"] = 89,
        ["refs.json"] = 30,
        ["suite_additionalProperties.json"] = 7,
        ["suite_anyOf.json"] = 18,
        ["suite_const.json"] = 54,
        ["suite_enum.json"] = 55,
        ["suite_items.json"] = 12,
        ["suite_maximum.json"] = 12,
        ["suite_maxItems.json"] = 6,
        ["suite_maxLength.json"] = 7,
        ["suite_minimum.json"] = 15,
        ["suite_minItems.json"] = 6,
        ["suite_minLength.json"] = 7,
        ["suite_properties.json"] = 20,
        ["suite_ref.json"] = 26,
        ["suite_required.json"] = 18,
        ["suite_type.json"] = 80,
    };

    private static readonly Dictionary<string, JsonElement> Files = [];

    // U+00A0, a no-break space: white space to Unicode, not to JSON.
    private const string Nbsp = "\xA0";

    /// <summary>
    /// How deep the vector files nest. The deepest schema is nested 513 levels and sits inside a
    /// vector inside the file's list (testdata/schemacheck/README.md asks for at least 515).
    /// </summary>
    private static readonly JsonDocumentOptions FileOptions = new() { MaxDepth = 1024 };

    /// <summary>Reads a vector file once and keeps its root.</summary>
    private static JsonElement ReadFile(string path)
    {
        lock (Files)
        {
            if (!Files.TryGetValue(path, out var root))
            {
                using var doc = JsonDocument.Parse(File.ReadAllBytes(path), FileOptions);
                root = doc.RootElement.Clone();
                Files[path] = root;
            }
            return root;
        }
    }

    private static string[] VectorFiles()
    {
        var files = Directory.GetFiles(CheckDir, "*.json");
        Array.Sort(files, StringComparer.Ordinal);
        Assert.NotEmpty(files);
        return files;
    }

    private static JsonElement Vector(string path, string name)
    {
        foreach (var v in ReadFile(path).EnumerateArray())
        {
            if (v.GetProperty("name").GetString() == name)
            {
                return v;
            }
        }
        throw new InvalidOperationException($"vector \"{name}\" is not in {path}");
    }

    private static string Str(JsonElement v, string name) => v.GetProperty(name).GetString()!;

    private static string Json(IEnumerable<(string Path, string Keyword)> ps) =>
        "[" + string.Join(",", ps.Select(p => $"{{\"path\":\"{p.Path}\",\"keyword\":\"{p.Keyword}\"}}")) + "]";

    private static List<SchemaProblem> Problems(JsonElement list) =>
        [.. list.EnumerateArray().Select(p => new SchemaProblem { Path = Str(p, "path"), Keyword = Str(p, "keyword"), Message = Str(p, "message") })];

    private static string Join(IEnumerable<SchemaProblem> ps) => string.Join("; ", ps);

    public static TheoryData<string, string> SchemaVectorCases()
    {
        var data = new TheoryData<string, string>();
        foreach (var file in Directory.GetFiles(CheckDir, "*.json").Order(StringComparer.Ordinal))
        {
            foreach (var v in ReadFile(file).EnumerateArray())
            {
                data.Add(Path.GetFileName(file), Str(v, "name"));
            }
        }
        return data;
    }

    // Go's TestSchemaVectors.
    [Theory]
    [MemberData(nameof(SchemaVectorCases))]
    public void SchemaVectors(string file, string name)
    {
        var v = Vector(Path.Combine(CheckDir, file), name);
        CompiledSchema s;
        try
        {
            s = CompiledSchema.Compile(v.GetProperty("schema"));
        }
        catch (SchemaRefusedException e)
        {
            Assert.Fail($"vector \"{name}\" in {file}: compile: {e.Message}");
            return;
        }
        var got = s.Check(SchemaDocument.Read(Str(v, "text")));
        Assert.True(v.TryGetProperty("valid", out var validEl) && validEl.ValueKind is JsonValueKind.True or JsonValueKind.False,
            $"vector \"{name}\" in {file} has no valid flag");
        var want = validEl.GetBoolean();
        var errors = new List<string>();
        if ((got.Count == 0) != want)
        {
            errors.Add($"vector \"{name}\" in {file}: valid is {got.Count == 0}, want {want}; problems {Join(got)}");
        }
        var gotPs = Json(got.Select(p => (p.Path, p.Keyword)));
        var wantPs = Json(v.GetProperty("problems").EnumerateArray().Select(p => (Str(p, "path"), Str(p, "keyword"))));
        if (gotPs != wantPs)
        {
            errors.Add($"problems of \"{name}\" in {file}: got {gotPs}, want {wantPs}");
        }
        Assert.True(errors.Count == 0, string.Join("\n", errors));
    }

    // Go's TestSchemaVectorFiles, and the folder holds exactly the expected files and 537 vectors.
    [Fact]
    public void SchemaVectorFiles()
    {
        var seen = new Dictionary<string, string>();
        var errors = new List<string>();
        var total = 0;
        var names = new List<string>();
        foreach (var file in VectorFiles())
        {
            var vs = ReadFile(file);
            var count = vs.GetArrayLength();
            names.Add(Path.GetFileName(file));
            total += count;
            if (count == 0)
            {
                errors.Add($"{file} holds no vectors");
            }
            if (ExpectedFiles.TryGetValue(Path.GetFileName(file), out var want) && want != count)
            {
                errors.Add($"{file} holds {count} vectors, want {want}");
            }
            foreach (var v in vs.EnumerateArray())
            {
                var name = v.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString()! : "";
                if (name == "")
                {
                    errors.Add($"{file}: a vector has no name");
                }
                if (seen.TryGetValue(name, out var other))
                {
                    errors.Add($"vector name \"{name}\" is in {other} and {file}");
                }
                seen[name] = file;
                var hasValid = v.TryGetProperty("valid", out var valid) && valid.ValueKind is JsonValueKind.True or JsonValueKind.False;
                var hasProblems = v.TryGetProperty("problems", out var problems) && problems.ValueKind == JsonValueKind.Array;
                if (!hasValid || !hasProblems)
                {
                    errors.Add($"{file}: vector \"{name}\" misses valid or problems");
                }
                else if (valid.GetBoolean() != (problems.GetArrayLength() == 0))
                {
                    errors.Add($"{file}: vector \"{name}\": valid {valid.GetBoolean()} with {problems.GetArrayLength()} problems");
                }
            }
        }
        Assert.True(errors.Count == 0, string.Join("\n", errors));
        Assert.Equal(ExpectedFiles.Keys.Order(StringComparer.Ordinal), names.Order(StringComparer.Ordinal));
        Assert.Equal(537, total);
    }

    public static TheoryData<string> RefusedCases() => Names(Path.Combine(TextsDir, "refused.json"));

    public static TheoryData<string> ProblemCases() => Names(Path.Combine(TextsDir, "problems.json"));

    private static TheoryData<string> Names(string path)
    {
        var data = new TheoryData<string>();
        foreach (var v in ReadFile(path).EnumerateArray())
        {
            data.Add(Str(v, "name"));
        }
        return data;
    }

    // Go's TestSchemaRefusalTexts.
    [Theory]
    [MemberData(nameof(RefusedCases))]
    public void SchemaRefusalTexts(string name)
    {
        var v = Vector(Path.Combine(TextsDir, "refused.json"), name);
        var e = Assert.Throws<SchemaRefusedException>(() => CompiledSchema.Compile(v.GetProperty("schema")));
        Assert.Equal(Str(v, "message"), e.Message);
    }

    [Fact]
    public void SchemaTextFilesHoldVectors()
    {
        Assert.Equal(98, ReadFile(Path.Combine(TextsDir, "refused.json")).GetArrayLength());
        Assert.Equal(29, ReadFile(Path.Combine(TextsDir, "problems.json")).GetArrayLength());
        Assert.Equal(5, ReadFile(Path.Combine(TextsDir, "repair.json")).GetArrayLength());
        Assert.Equal(6, ReadFile(Path.Combine(TextsDir, "checkformat.json")).GetArrayLength());
        var files = Directory.GetFiles(TextsDir, "*.json").Select(Path.GetFileName).Order(StringComparer.Ordinal);
        Assert.Equal(["checkformat.json", "problems.json", "refused.json", "repair.json"], files);
    }

    public static TheoryData<string> CheckFormatCases() => Names(Path.Combine(TextsDir, "checkformat.json"));

    // Go's TestCheckFormatRefusalTexts. With skip_check the format is made and CheckFormat refuses
    // the schema; without it, C# refuses when the format is made, so the factory's text is compared.
    // Both are compared up to the " (Parameter '...')" ArgumentException adds.
    [Theory]
    [MemberData(nameof(CheckFormatCases))]
    public void CheckFormatRefusalTexts(string name)
    {
        var v = Vector(Path.Combine(TextsDir, "checkformat.json"), name);
        var schema = v.GetProperty("schema");
        var skipCheck = v.GetProperty("skip_check").GetBoolean();
        var want = Str(v, "message");
        PlexonUnsupportedSchemaException e;
        if (skipCheck)
        {
            var f = ResponseFormat.JsonSchema("answer", schema, skipCheck: true);
            var resp = new ChatResponse { Response = """{"a":"b"}""" };
            // CheckFormat twice on the same format: a failed compile is never kept, so the second
            // call compiles again and gives the same refusal.
            Assert.Throws<PlexonUnsupportedSchemaException>(() => resp.CheckFormat(f));
            e = Assert.Throws<PlexonUnsupportedSchemaException>(() => resp.CheckFormat(f));
        }
        else
        {
            e = Assert.Throws<PlexonUnsupportedSchemaException>(() => ResponseFormat.JsonSchema("answer", schema));
        }
        Assert.Equal(want + " (Parameter 'schema')", e.Message);
        Assert.StartsWith(e.Reason, want[(want.IndexOf(": schema", StringComparison.Ordinal) + 2)..], StringComparison.Ordinal);
    }

    // Go's TestSchemaProblemTexts.
    [Theory]
    [MemberData(nameof(ProblemCases))]
    public void SchemaProblemTexts(string name)
    {
        var v = Vector(Path.Combine(TextsDir, "problems.json"), name);
        var s = CompiledSchema.Compile(v.GetProperty("schema"));
        var got = s.Check(SchemaDocument.Read(Str(v, "text")));
        var want = Problems(v.GetProperty("problems"));
        Assert.True(want.SequenceEqual(got), $"{name}: problems\n got: {Join(got)}\nwant: {Join(want)}");
        // The messages, letter for letter, not only the joined strings.
        Assert.Equal(want, got);
    }

    // Go's TestSchemaRepairText.
    [Fact]
    public void SchemaRepairText()
    {
        var vs = ReadFile(Path.Combine(TextsDir, "repair.json"));
        Assert.True(vs.GetArrayLength() > 0, "repair.json holds no vectors");
        var errors = new List<string>();
        foreach (var v in vs.EnumerateArray())
        {
            var got = SchemaDocument.RepairText(Problems(v.GetProperty("problems")));
            if (got != Str(v, "message"))
            {
                errors.Add($"{Str(v, "name")}:\n got: {got}\nwant: {Str(v, "message")}");
            }
        }
        Assert.True(errors.Count == 0, string.Join("\n", errors));
    }

    // Go's TestSchemaProblemString.
    [Fact]
    public void SchemaProblemString()
    {
        Assert.Equal("(root): missing required property \"eta_days\"",
            new SchemaProblem { Path = "", Keyword = "required", Message = "missing required property \"eta_days\"" }.ToString());
        Assert.Equal("/items/0/qty: expected integer, got string",
            new SchemaProblem { Path = "/items/0/qty", Keyword = "type", Message = "expected integer, got string" }.ToString());
    }

    // SchemaProblem goes on the wire with Go's field names.
    [Fact]
    public void SchemaProblemJson()
    {
        var p = new SchemaProblem { Path = "/a", Keyword = "type", Message = "expected integer, got string" };
        var text = JsonSerializer.Serialize(p, PlexonJsonContext.Default.SchemaProblem);
        Assert.Equal("{\"path\":\"/a\",\"keyword\":\"type\",\"message\":\"expected integer, got string\"}", text);
        Assert.Equal(p, JsonSerializer.Deserialize(text, PlexonJsonContext.Default.SchemaProblem));
    }

    // Go's TestReadDocument.
    [Theory]
    [InlineData("neither", " {\"a\":1} ", "{\"a\":1}")]
    [InlineData("fence", "```json\n{\"a\":1}\n```", "{\"a\":1}")]
    [InlineData("fence without a language", "```\n {\"a\":1} \n```", "{\"a\":1}")]
    [InlineData("fence with CRLF", "```json\r\n{\"a\":1}\r\n```\r\n", "{\"a\":1}")]
    [InlineData("marker", "<final>true</final>\n{\"a\":1}", "{\"a\":1}")]
    [InlineData("false marker", "<final>false</final>{\"a\":1}", "{\"a\":1}")]
    [InlineData("marker and fence", "\n<final>true</final>\n```json\n{\"a\":1}\n```\n", "{\"a\":1}")]
    [InlineData("marker alone", "<final>true</final>", "")]
    [InlineData("empty", "", "")]
    [InlineData("white space only", " \t\r\n", "")]
    [InlineData("empty fence", "```json\n```", "")]
    [InlineData("text before a fence", "Here:\n```json\n{}\n```", "Here:\n```json\n{}\n```")]
    [InlineData("text after a fence", "```json\n{}\n```\nok", "```json\n{}\n```\nok")]
    [InlineData("no newline", "```{}```", "```{}```")]
    [InlineData("two words", "```json x\n{}\n```", "```json x\n{}\n```")]
    [InlineData("three backticks in the body", "```\na```b\n```", "```\na```b\n```")]
    [InlineData("six backticks", "``````", "``````")]
    [InlineData("marker after the text", "{}<final>true</final>", "{}<final>true</final>")]
    [InlineData("a no-break space is not trimmed", Nbsp + "{}", Nbsp + "{}")]
    public void ReadDocument(string name, string input, string want)
    {
        Assert.True(want == SchemaDocument.Read(input), $"{name}: Read(\"{input}\") = \"{SchemaDocument.Read(input)}\", want \"{want}\"");
    }

    [Fact]
    public void TrimAsciiTrimsOnlyAsciiWhiteSpace()
    {
        Assert.Equal("a b", SchemaDocument.TrimAscii(" \t\r\na b\n\r\t "));
        var unicodeSpaces = Nbsp + "a" + (char)0x2003;
        Assert.Equal(unicodeSpaces, SchemaDocument.TrimAscii(unicodeSpaces));
        Assert.Equal("\va\f", SchemaDocument.TrimAscii("\va\f"));
        Assert.Equal("", SchemaDocument.TrimAscii(" \t\r\n"));
    }

    // Go's TestSchemaCheckConcurrent.
    [Fact]
    public async Task SchemaCheckConcurrent()
    {
        using var doc = JsonDocument.Parse("""{"$defs":{"node":{"type":"object","properties":{"v":{"type":"integer","minimum":1},"kids":{"type":"array","items":{"$ref":"#/$defs/node"}}},"required":["v"],"additionalProperties":false}},"$ref":"#/$defs/node"}""");
        var s = CompiledSchema.Compile(doc.RootElement);
        const string text = """{"v":1,"kids":[{"v":0},{"v":2,"kids":[{"x":1}]},{"v":"s"}]}""";
        SchemaProblem[] want =
        [
            new() { Path = "/kids/0/v", Keyword = "minimum", Message = "must be at least 1" },
            new() { Path = "/kids/1/kids/0", Keyword = "required", Message = "missing required property \"v\"" },
            new() { Path = "/kids/1/kids/0/x", Keyword = "additionalProperties", Message = "property is not allowed" },
            new() { Path = "/kids/2/v", Keyword = "type", Message = "expected integer, got string" },
        ];
        var runs = Enumerable.Range(0, 16).Select(_ => Task.Run(() =>
        {
            for (var i = 0; i < 50; i++)
            {
                var got = s.Check(text);
                if (!want.SequenceEqual(got))
                {
                    return Join(got);
                }
            }
            return null;
        }));
        var failures = (await Task.WhenAll(runs)).Where(f => f is not null).ToList();
        Assert.True(failures.Count == 0, "concurrent check got " + string.Join("\n", failures));
    }

    // Go's TestSchemaAnyOfOverRefIsNotExponential: nested two-way anyOf over $ref is linear, not
    // exponential, because an alternative tried at one document path is remembered for the check.
    [Fact]
    public async Task SchemaAnyOfOverRefIsNotExponential()
    {
        const int n = 60;
        var b = new StringBuilder("""{"$ref":"#/$defs/a0","$defs":{""");
        for (var i = 0; i < n; i++)
        {
            b.Append($$"""
                "a{{i}}":{"anyOf":[{"$ref":"#/$defs/a{{i + 1}}"},{"$ref":"#/$defs/a{{i + 1}}"}]},
                """);
        }
        b.Append("\"a" + n + "\":{\"type\":\"string\"}}}");
        using var doc = JsonDocument.Parse(b.ToString());
        var s = CompiledSchema.Compile(doc.RootElement);
        var clock = Stopwatch.StartNew();
        // A check that never ends fails here after 10 seconds instead of hanging the run.
        var got = await Task.Run(() => s.Check("1")).WaitAsync(TimeSpan.FromSeconds(10));
        clock.Stop();
        Assert.Equal([new SchemaProblem { Path = "", Keyword = "anyOf", Message = "matches none of the 2 alternatives" }], got);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5), $"check took {clock.Elapsed}");
    }
}
