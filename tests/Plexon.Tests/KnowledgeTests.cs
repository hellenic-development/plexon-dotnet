using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using Plexon.Tests.Fake;

namespace Plexon.Tests;

/// <summary>
/// The knowledge store calls and the two knowledge tools against the fake server. Go's
/// knowledge_test.go and knowledge_tools_test.go, test for test: each test names its Go twin.
/// </summary>
public sealed class KnowledgeTests
{
    private const string CompanyKey = ErrorTests.CompanyKey;
    private const string UserKey = ErrorTests.UserKey;
    private const string KnowledgePath = "/auth/company/payg/knowledge";
    private const string Mcp = "POST /api/v1/mcp";
    private const string GoldenDocumentId = "0b1c2d3e-4f5a-4b6c-8d7e-9f0a1b2c3d4e";

    // An invented value; no real key is used anywhere.
    private const string TestOpenAiKey = "sk-test-invented-0000000000000000";

    // Two of the server's sentences, word for word (msgKnowledgeStaleRef and msgKnowledgeNoCaller of
    // server/internal/hostedtools/knowledge.go).
    private const string KnowledgeStaleRef = "This ref no longer resolves. Its document was changed or removed, or the ref was not copied whole. Search again and use a ref from the new results.";
    private const string KnowledgeNoCaller = "This tool reads a company's knowledge stores and answers only a call made with a company key. It cannot be used on this call.";

    private static readonly DateTimeOffset KayakUpdated = new(2026, 11, 2, 9, 30, 0, TimeSpan.Zero);

    // --- helpers --------------------------------------------------------------

    private static string Testdata(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "testdata", name));

    /// <summary>One of the server's pinned management bodies: plain JSON, not a JSON-RPC answer.</summary>
    private static string KnowledgeGolden(string name) => Testdata("knowledge_" + name + ".json");

    private static JsonElement Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }

    /// <summary>The structuredContent of a pinned tool answer, decoded with no type.</summary>
    private static JsonElement GoldenStructured(string name)
    {
        var sc = Parse(Testdata(name)).GetProperty("result").GetProperty("structuredContent");
        Assert.Equal(JsonValueKind.Object, sc.ValueKind);
        return sc;
    }

    /// <summary>A typed value written back as JSON through the library's own context.</summary>
    private static JsonElement Wire<T>(T value, JsonTypeInfo<T> typeInfo) => Parse(Encoding.UTF8.GetString(PlexonJson.ToUtf8(value, typeInfo)));

    /// <summary>Fails when two typed values differ in any member, lists included.</summary>
    private static void AssertSame<T>(T want, T got, JsonTypeInfo<T> typeInfo) =>
        Assert.Equal(Wire(want, typeInfo).GetRawText(), Wire(got, typeInfo).GetRawText());

    /// <summary>
    /// Go's sameMembers: fails when the typed value, written back as JSON, does not hold every member
    /// of <paramref name="want"/> with the same value, or holds a member <paramref name="want"/> has
    /// not with a value other than empty. A misspelled <c>[JsonPropertyName]</c> shows up here: the
    /// member stays empty after the decode and is written under another name.
    /// </summary>
    private static void SameMembers<T>(T got, JsonTypeInfo<T> typeInfo, JsonElement want)
    {
        var problems = new List<string>();
        Compare(Wire(got, typeInfo), want, "", problems);
        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    private static void Compare(JsonElement got, JsonElement want, string at, List<string> problems)
    {
        switch (want.ValueKind)
        {
            case JsonValueKind.Object:
                if (got.ValueKind != JsonValueKind.Object)
                {
                    problems.Add($"{at}: got {got.ValueKind}, want an object");
                    return;
                }
                foreach (var p in want.EnumerateObject())
                {
                    if (got.TryGetProperty(p.Name, out var g))
                    {
                        Compare(g, p.Value, at + "/" + p.Name, problems);
                    }
                    else
                    {
                        problems.Add($"member {at}/{p.Name} was lost in the decode");
                    }
                }
                foreach (var p in got.EnumerateObject())
                {
                    if (!want.TryGetProperty(p.Name, out _) && !IsEmpty(p.Value))
                    {
                        problems.Add($"member {at}/{p.Name} = {p.Value.GetRawText()} is not in the answer");
                    }
                }
                return;
            case JsonValueKind.Array:
                if (got.ValueKind != JsonValueKind.Array || got.GetArrayLength() != want.GetArrayLength())
                {
                    problems.Add($"member {at} = {got.GetRawText()}, want {want.GetRawText()}");
                    return;
                }
                for (var i = 0; i < want.GetArrayLength(); i++)
                {
                    Compare(got[i], want[i], $"{at}[{i}]", problems);
                }
                return;
            default:
                if (!SameValue(got, want))
                {
                    problems.Add($"member {at} = {got.GetRawText()}, want {want.GetRawText()}");
                }
                return;
        }
    }

    private static bool SameValue(JsonElement got, JsonElement want) => (got.ValueKind, want.ValueKind) switch
    {
        (JsonValueKind.Number, JsonValueKind.Number) => got.GetDouble() == want.GetDouble(),
        (JsonValueKind.String, JsonValueKind.String) => got.GetString() == want.GetString() || SameInstant(got.GetString()!, want.GetString()!),
        _ => got.ValueKind == want.ValueKind,
    };

    // .NET writes a UTC time as +00:00 where Go writes Z: the same instant.
    private static bool SameInstant(string a, string b) =>
        a.Contains('T', StringComparison.Ordinal) && b.Contains('T', StringComparison.Ordinal)
        && DateTimeOffset.TryParse(a, CultureInfo.InvariantCulture, DateTimeStyles.None, out var x)
        && DateTimeOffset.TryParse(b, CultureInfo.InvariantCulture, DateTimeStyles.None, out var y)
        && x == y;

    private static bool IsEmpty(JsonElement v) => v.ValueKind switch
    {
        JsonValueKind.Null or JsonValueKind.False => true,
        JsonValueKind.String => v.GetString()!.Length == 0,
        JsonValueKind.Number => v.GetDouble() == 0,
        JsonValueKind.Array => v.GetArrayLength() == 0,
        _ => false,
    };

    /// <summary>knowledge_store.json, member by member.</summary>
    private static KnowledgeStore WantKayakStore() => new()
    {
        Id = "6f1c2a8e-3b4d-4e5f-8a9b-0c1d2e3f4a5b",
        Slug = "kayak-club-handbook",
        Name = "Kayak Club Handbook",
        Description = "Safety rules, boat bookings and the season calendar.",
        Aliases = ["handbook"],
        SourceKind = KnowledgeSourceKind.Upload,
        Version = 3,
        Status = KnowledgeStoreStatus.Ready,
        Documents = 2,
        SourceBytes = 18432,
        Passages = 41,
        UpdatedAt = KayakUpdated,
    };

    private static KnowledgeStore WantPaddlingStore() => new()
    {
        Id = "7a2d3b9f-4c5e-4f60-9bac-1d2e3f4a5b6c",
        Slug = "paddling-guides",
        Name = "Paddling guides",
        Description = "",
        Aliases = ["vs_kayak42"],
        SourceKind = KnowledgeSourceKind.OpenAi,
        Version = 4,
        Status = KnowledgeStoreStatus.Ready,
        Documents = 3,
        SourceBytes = 5120,
        Passages = 12,
        UpdatedAt = KayakUpdated,
    };

    /// <summary>knowledge_document.json, member by member.</summary>
    private static KnowledgeDocument WantSafetyRules() => new()
    {
        Id = "9a8b7c6d-5e4f-4a3b-9c2d-1e0f2a3b4c5d",
        Name = "Safety Rules.md",
        Path = "safety",
        MediaType = "text/markdown",
        Sha256 = "3b5d8a1f9c2e4b7d6a0f1e2d3c4b5a69788776655443322110ffeeddccbbaa99",
        SourceBytes = 12288,
        Passages = 27,
        Status = KnowledgeDocumentStatus.Ready,
        CreatedAt = KayakUpdated,
    };

    private static KnowledgeUpload Upload(string name = "a.md") => new() { File = new MemoryStream("x"u8.ToArray()), FileName = name };

    // --- errors ---------------------------------------------------------------

    // Go's TestKnowledgeErrorKeysMatchTheirValues.
    [Theory]
    [InlineData(404, ErrorKey.KnowledgeStoreNotFound)]
    [InlineData(404, ErrorKey.KnowledgeDocumentNotFound)]
    [InlineData(409, ErrorKey.KnowledgeSlugTaken)]
    [InlineData(413, ErrorKey.KnowledgeFileTooLarge)]
    [InlineData(413, ErrorKey.KnowledgeQuotaExceeded)]
    [InlineData(413, ErrorKey.KnowledgeStoreTooLarge)]
    [InlineData(415, ErrorKey.KnowledgeFormatUnsupported)]
    [InlineData(422, ErrorKey.KnowledgeFileUnreadable)]
    [InlineData(422, ErrorKey.KnowledgeFileNotUtf8)]
    [InlineData(422, ErrorKey.KnowledgeFileScanned)]
    [InlineData(408, ErrorKey.KnowledgeUploadTimeout)]
    [InlineData(503, ErrorKey.KnowledgeBusy)]
    [InlineData(503, ErrorKey.KnowledgeUnavailable)]
    [InlineData(400, ErrorKey.OpenAiKeyRefused)]
    [InlineData(404, ErrorKey.OpenAiVectorStoreNotFound)]
    [InlineData(502, ErrorKey.OpenAiUnreachable)]
    [InlineData(400, ErrorKey.InvalidRequest)]
    public async Task ErrorKeysMatchTheirValues(int status, string key)
    {
        Assert.NotEqual("", key);
        using var fs = new FakeServer();
        fs.On("POST " + KnowledgePath + "/stores/s1/documents", FakeServer.Error(status, key, "A sentence."));
        using var c = fs.NewClient(CompanyKey);

        var e = await Assert.ThrowsAnyAsync<PlexonException>(() => c.UploadKnowledgeDocumentAsync("s1", Upload()));
        Assert.Equal(status, e.Status);
        Assert.Equal(key, e.Key);
        Assert.Equal("A sentence.", e.Message);
    }

    // Go's TestKnowledgeErrorKeysAreTheServerWords.
    [Fact]
    public void ErrorKeysAreTheServerWords()
    {
        string[] got =
        [
            ErrorKey.KnowledgeStoreNotFound, ErrorKey.KnowledgeDocumentNotFound, ErrorKey.KnowledgeSlugTaken,
            ErrorKey.KnowledgeFileTooLarge, ErrorKey.KnowledgeQuotaExceeded, ErrorKey.KnowledgeStoreTooLarge,
            ErrorKey.KnowledgeFormatUnsupported, ErrorKey.KnowledgeFileUnreadable, ErrorKey.KnowledgeFileNotUtf8,
            ErrorKey.KnowledgeFileScanned, ErrorKey.KnowledgeUploadTimeout, ErrorKey.KnowledgeBusy,
            ErrorKey.KnowledgeUnavailable, ErrorKey.OpenAiKeyRefused, ErrorKey.OpenAiVectorStoreNotFound,
            ErrorKey.OpenAiUnreachable, ErrorKey.InvalidRequest,
        ];
        string[] want =
        [
            "knowledge_store_not_found", "knowledge_document_not_found", "knowledge_slug_taken",
            "knowledge_file_too_large", "knowledge_quota_exceeded", "knowledge_store_too_large",
            "knowledge_format_unsupported", "knowledge_file_unreadable", "knowledge_file_not_utf8",
            "knowledge_file_scanned", "knowledge_upload_timeout", "knowledge_busy",
            "knowledge_unavailable", "openai_key_refused", "openai_vector_store_not_found",
            "openai_unreachable", "invalid_request",
        ];
        Assert.Equal(want, got);
    }

    // Go's TestKnowledgeRetryable.
    [Theory]
    [InlineData(ErrorKey.KnowledgeBusy, true)]
    [InlineData(ErrorKey.KnowledgeUploadTimeout, true)]
    [InlineData(ErrorKey.OpenAiUnreachable, true)]
    [InlineData(ErrorKey.KnowledgeUnavailable, false)]
    [InlineData(ErrorKey.KnowledgeFileNotUtf8, false)]
    [InlineData(ErrorKey.KnowledgeQuotaExceeded, false)]
    [InlineData(ErrorKey.OpenAiKeyRefused, false)]
    [InlineData(ErrorKey.KnowledgeStoreNotFound, false)]
    [InlineData(ErrorKey.KnowledgeFileScanned, false)]
    [InlineData(ErrorKey.KnowledgeFileTooLarge, false)]
    [InlineData(ErrorKey.KnowledgeFileUnreadable, false)]
    public void Retryable(string key, bool want)
    {
        Assert.NotEqual("", key);
        Assert.Equal(want, new PlexonException(503, key, "").Retryable);
    }

    // Go's TestKnowledgeErrorLimitNameWithoutLimitDecodes. limit_name is a word and limit a number:
    // a body with the word alone must decode, and the number must stay zero.
    [Fact]
    public async Task ErrorLimitNameWithoutLimitDecodes()
    {
        using var fs = new FakeServer();
        fs.On("POST " + KnowledgePath + "/stores/s1/documents", FakeServer.ErrorWith(413, "knowledge_file_too_large",
            "The file is larger than the 25 MB limit.", """{"limit_name":"bytes"}"""));
        using var c = fs.NewClient(CompanyKey);

        var e = await Assert.ThrowsAsync<PlexonException>(() => c.UploadKnowledgeDocumentAsync("s1", Upload()));
        Assert.Equal("bytes", e.LimitName);
        Assert.Equal(0, e.Limit);
        Assert.Equal("", e.DocumentId);
        Assert.Equal("The file is larger than the 25 MB limit.", e.Message);
    }

    // --- reads ----------------------------------------------------------------

    // Go's TestKnowledgeStoresDecodesTheGolden.
    [Fact]
    public async Task StoresDecodesTheGolden()
    {
        using var fs = new FakeServer();
        fs.On("GET " + KnowledgePath + "/stores", FakeServer.Json(200, KnowledgeGolden("stores_list")));
        using var c = fs.NewClient(CompanyKey);

        var k = await c.GetKnowledgeStoresAsync();
        var want = new Knowledge { Stores = [WantKayakStore(), WantPaddlingStore()], UsedBytes = 23552, CapBytes = 1073741824 };
        AssertSame(want, k, PlexonJsonContext.Default.Knowledge);
        SameMembers(k, PlexonJsonContext.Default.Knowledge, Parse(KnowledgeGolden("stores_list")));

        var r = fs.Last();
        Assert.Equal("GET", r.Method);
        Assert.Null(r.Header("X-Plexon-Handle"));
        Assert.Equal("Bearer " + CompanyKey, r.Header("Authorization"));
    }

    // Go's TestKnowledgeStoreDetailDecodesTheGolden.
    [Fact]
    public async Task StoreDetailDecodesTheGolden()
    {
        using var fs = new FakeServer();
        fs.On("GET " + KnowledgePath + "/stores/6f1c2a8e-3b4d-4e5f-8a9b-0c1d2e3f4a5b", FakeServer.Json(200, KnowledgeGolden("store_detail")));
        using var c = fs.NewClient(CompanyKey);

        var d = await c.GetKnowledgeStoreAsync("6f1c2a8e-3b4d-4e5f-8a9b-0c1d2e3f4a5b");
        var scan = new KnowledgeDocument
        {
            Id = GoldenDocumentId,
            Name = "Season Calendar.pdf",
            Path = "",
            MediaType = "application/pdf",
            Sha256 = "c0a1b2c3d4e5f60718293a4b5c6d7e8f9a0b1c2d3e4f5a6b7c8d9e0f1a2b3c4d",
            SourceBytes = 6144,
            Status = KnowledgeDocumentStatus.Failed,
            Error = "This PDF has no text to read. Its pages are images.",
            ErrorCode = ErrorKey.KnowledgeFileScanned,
            CreatedAt = KayakUpdated,
        };
        var want = new KnowledgeStoreDetail { Store = WantKayakStore(), Documents = [scan, WantSafetyRules()] };
        AssertSame(want, d, PlexonJsonContext.Default.KnowledgeStoreDetail);
        SameMembers(d, PlexonJsonContext.Default.KnowledgeStoreDetail, Parse(KnowledgeGolden("store_detail")));
        Assert.Equal(ErrorKey.KnowledgeFileScanned, d.Documents[0].ErrorCode);
    }

    // Go's TestKnowledgeListsAreNeverNil: a store, a list and an import that come without their
    // lists still answer empty lists, never null.
    [Fact]
    public async Task ListsAreNeverNull()
    {
        using var fs = new FakeServer();
        fs.On("GET " + KnowledgePath + "/stores", FakeServer.Json(200, """{"stores":null,"used_bytes":0,"cap_bytes":1}"""),
            FakeServer.Json(200, """{"stores":[{"id":"s1","aliases":null}],"used_bytes":0,"cap_bytes":1}"""));
        fs.On("GET " + KnowledgePath + "/stores/s1", FakeServer.Json(200, """{"store":{"id":"s1"},"documents":null}"""));
        fs.On("POST " + KnowledgePath + "/stores", FakeServer.Json(201, """{"id":"s1","name":"A"}"""));
        fs.On("POST " + KnowledgePath + "/stores/import/openai", FakeServer.Json(200, """{"store":{"id":"s1"},"imported":0,"skipped":0,"failed":null,"removed_upstream":0,"done":true}"""));
        using var c = fs.NewClient(CompanyKey);

        var k = await c.GetKnowledgeStoresAsync();
        Assert.NotNull(k.Stores);
        Assert.Empty(k.Stores);
        k = await c.GetKnowledgeStoresAsync();
        Assert.NotNull(Assert.Single(k.Stores).Aliases);
        // A member left out reads as Go's zero value: an empty string, never null.
        Assert.Equal("", k.Stores[0].Slug);
        Assert.Equal("", k.Stores[0].Description);
        var d = await c.GetKnowledgeStoreAsync("s1");
        Assert.NotNull(d.Documents);
        Assert.NotNull(d.Store.Aliases);
        var s = await c.CreateKnowledgeStoreAsync("A");
        Assert.NotNull(s.Aliases);
        var r = await c.ImportOpenAiVectorStoreAsync(new OpenAiImport { ApiKey = "k", VectorStoreId = "vs_1" });
        Assert.NotNull(r.Failed);
        Assert.NotNull(r.Store);
        Assert.NotNull(r.Store.Aliases);
    }

    // --- refusals before anything is sent -------------------------------------

    // Go's TestKnowledgeCallsRefuseAUserKey.
    [Fact]
    public async Task CallsRefuseAUserKey()
    {
        using var fs = new FakeServer();
        using var c = fs.NewClient(UserKey);

        var calls = new Dictionary<string, Func<Task>>
        {
            ["list"] = () => c.GetKnowledgeStoresAsync(),
            ["read"] = () => c.GetKnowledgeStoreAsync("s1"),
            ["create"] = () => c.CreateKnowledgeStoreAsync("A"),
            ["update"] = () => c.UpdateKnowledgeStoreAsync("s1", new KnowledgeStoreChange()),
            ["rename"] = () => c.RenameKnowledgeStoreAsync("s1", "B"),
            ["delete"] = () => c.DeleteKnowledgeStoreAsync("s1"),
            ["upload"] = () => c.UploadKnowledgeDocumentAsync("s1", Upload()),
            ["empty"] = () => c.EmptyKnowledgeStoreAsync("s1"),
            ["delete document"] = () => c.DeleteKnowledgeDocumentAsync("s1", "d1"),
            ["import"] = () => c.ImportOpenAiVectorStoreAsync(new OpenAiImport { ApiKey = "k", VectorStoreId = "vs_1" }),
            ["download"] = () => c.DownloadKnowledgeStoreAsync("s1", Stream.Null),
        };
        foreach (var (name, call) in calls)
        {
            var e = await Record.ExceptionAsync(call);
            Assert.True(e is PlexonWrongKeyException, $"{name}: {e?.GetType().Name} {e?.Message}");
        }
        Assert.Empty(fs.Requests);
    }

    // Go's TestKnowledgeCallsRefuseAnEmptyID.
    [Fact]
    public async Task CallsRefuseAnEmptyId()
    {
        using var fs = new FakeServer();
        using var c = fs.NewClient(CompanyKey);

        var calls = new Dictionary<string, Func<Task>>
        {
            ["read"] = () => c.GetKnowledgeStoreAsync(""),
            ["update"] = () => c.UpdateKnowledgeStoreAsync("", new KnowledgeStoreChange().Name("B")),
            ["rename"] = () => c.RenameKnowledgeStoreAsync("", "B"),
            ["delete"] = () => c.DeleteKnowledgeStoreAsync(""),
            ["upload"] = () => c.UploadKnowledgeDocumentAsync("", Upload()),
            ["empty"] = () => c.EmptyKnowledgeStoreAsync(""),
            ["delete document, no store"] = () => c.DeleteKnowledgeDocumentAsync("", "d1"),
            ["delete document, no document"] = () => c.DeleteKnowledgeDocumentAsync("s1", ""),
            ["create, no name"] = () => c.CreateKnowledgeStoreAsync(""),
            ["rename, no name"] = () => c.RenameKnowledgeStoreAsync("s1", ""),
            ["download"] = () => c.DownloadKnowledgeStoreAsync("", Stream.Null),
            ["download, no destination"] = () => c.DownloadKnowledgeStoreAsync("s1", null!),
        };
        foreach (var (name, call) in calls)
        {
            var e = await Record.ExceptionAsync(call);
            // A refusal before sending is neither the wrong key nor a server error.
            Assert.True(e is ArgumentException, $"{name}: {e?.GetType().Name} {e?.Message}");
        }
        Assert.Empty(fs.Requests);
    }

    // Go's TestKnowledgeIDsArePathEscaped: an id goes into the path as one escaped segment.
    [Fact]
    public async Task IdsArePathEscaped()
    {
        using var fs = new FakeServer();
        var store = KnowledgeGolden("store");
        fs.On("GET " + KnowledgePath + "/stores/a%2Fb%20c", FakeServer.Json(200, KnowledgeGolden("store_detail")));
        fs.On("PUT " + KnowledgePath + "/stores/a%2Fb%20c", FakeServer.Json(200, store));
        fs.On("DELETE " + KnowledgePath + "/stores/a%2Fb%20c", FakeServer.Json(204, ""));
        fs.On("POST " + KnowledgePath + "/stores/a%2Fb%20c/documents", FakeServer.Json(201, KnowledgeGolden("document")));
        fs.On("DELETE " + KnowledgePath + "/stores/a%2Fb%20c/documents/d%3F1", FakeServer.Json(204, ""));
        fs.On("POST " + KnowledgePath + "/stores/a%2Fb%20c/empty", FakeServer.Json(200, """{"removed":0}"""));
        fs.On("GET " + KnowledgePath + "/stores/a%2Fb%20c/documents.zip", Archive(async w => await w.WriteAsync(ArchiveBytes(100))));
        using var c = fs.NewClient(CompanyKey);

        await c.GetKnowledgeStoreAsync("a/b c");
        await c.RenameKnowledgeStoreAsync("a/b c", "B");
        await c.DeleteKnowledgeStoreAsync("a/b c");
        await c.UploadKnowledgeDocumentAsync("a/b c", Upload());
        await c.DeleteKnowledgeDocumentAsync("a/b c", "d?1");
        await c.EmptyKnowledgeStoreAsync("a/b c");
        await c.DownloadKnowledgeStoreAsync("a/b c", Stream.Null);

        string[] want =
        [
            "GET " + KnowledgePath + "/stores/a%2Fb%20c",
            "PUT " + KnowledgePath + "/stores/a%2Fb%20c",
            "DELETE " + KnowledgePath + "/stores/a%2Fb%20c",
            "POST " + KnowledgePath + "/stores/a%2Fb%20c/documents",
            "DELETE " + KnowledgePath + "/stores/a%2Fb%20c/documents/d%3F1",
            "POST " + KnowledgePath + "/stores/a%2Fb%20c/empty",
            "GET " + KnowledgePath + "/stores/a%2Fb%20c/documents.zip",
        ];
        Assert.Equal(want, fs.Requests.Select(r => r.Method + " " + r.Uri.AbsolutePath));
        Assert.All(fs.Requests, r => Assert.Equal("", r.Query));
    }

    // --- create, update, rename, delete ----------------------------------------

    // Go's TestKnowledgeCreateSendsOnlyWhatWasNamed.
    [Fact]
    public async Task CreateSendsOnlyWhatWasNamed()
    {
        using var fs = new FakeServer();
        fs.On("POST " + KnowledgePath + "/stores", FakeServer.Json(201, KnowledgeGolden("store")));
        using var c = fs.NewClient(CompanyKey);

        var s = await c.CreateKnowledgeStoreAsync("Kayak Club Handbook");
        AssertSame(WantKayakStore(), s, PlexonJsonContext.Default.KnowledgeStore);
        SameMembers(s, PlexonJsonContext.Default.KnowledgeStore, Parse(KnowledgeGolden("store")));
        Assert.Equal("""{"name":"Kayak Club Handbook"}""", fs.Last().BodyText);

        await c.CreateKnowledgeStoreAsync("Kayak Club Handbook", new KnowledgeStoreChange().Slug("kayak")
            .Description("Safety rules.").Aliases("handbook", "rules"));
        Assert.Equal("""{"aliases":["handbook","rules"],"description":"Safety rules.","name":"Kayak Club Handbook","slug":"kayak"}""", fs.Last().BodyText);
        var r = fs.Last();
        Assert.Equal("POST", r.Method);
        Assert.Equal(KnowledgePath + "/stores", r.Path);
        Assert.Equal("application/json", r.Header("Content-Type"));
    }

    // Go's TestKnowledgeUpdateSendsOnlyWhatWasNamed.
    [Fact]
    public async Task UpdateSendsOnlyWhatWasNamed()
    {
        using var fs = new FakeServer();
        fs.On("PUT " + KnowledgePath + "/stores/s1", FakeServer.Json(200, KnowledgeGolden("store")));
        using var c = fs.NewClient(CompanyKey);

        var cases = new (string Name, KnowledgeStoreChange Change, string Want)[]
        {
            ("no change", new KnowledgeStoreChange(), "{}"),
            ("name", new KnowledgeStoreChange().Name("Handbook"), """{"name":"Handbook"}"""),
            ("slug", new KnowledgeStoreChange().Slug("hb"), """{"slug":"hb"}"""),
            ("empty description", new KnowledgeStoreChange().Description(""), """{"description":""}"""),
            ("aliases", new KnowledgeStoreChange().Aliases("a", "b"), """{"aliases":["a","b"]}"""),
            ("no aliases", new KnowledgeStoreChange().NoAliases(), """{"aliases":[]}"""),
            ("aliases with no names", new KnowledgeStoreChange().Aliases(), """{"aliases":[]}"""),
            ("the later wins", new KnowledgeStoreChange().Aliases("a").NoAliases(), """{"aliases":[]}"""),
        };
        foreach (var (name, change, want) in cases)
        {
            var s = await c.UpdateKnowledgeStoreAsync("s1", change);
            AssertSame(WantKayakStore(), s, PlexonJsonContext.Default.KnowledgeStore);
            Assert.True(want == fs.Last().BodyText, $"{name}: body = {fs.Last().BodyText}, want {want}");
        }

        // The aliases a caller passed are copied: a later change to the array does not reach a body.
        string[] names = ["a"];
        var copied = new KnowledgeStoreChange().Aliases(names);
        names[0] = "z";
        await c.UpdateKnowledgeStoreAsync("s1", copied);
        Assert.Equal("""{"aliases":["a"]}""", fs.Last().BodyText);
    }

    // Go's TestKnowledgeRenameAndDeletes.
    [Fact]
    public async Task RenameAndDeletes()
    {
        using var fs = new FakeServer();
        fs.On("PUT " + KnowledgePath + "/stores/s1", FakeServer.Json(200, KnowledgeGolden("store")));
        fs.On("DELETE " + KnowledgePath + "/stores/s1", FakeServer.Json(204, ""));
        fs.On("DELETE " + KnowledgePath + "/stores/s1/documents/d1", FakeServer.Json(204, ""));
        using var c = fs.NewClient(CompanyKey);

        await c.RenameKnowledgeStoreAsync("s1", "Handbook");
        Assert.Equal("""{"name":"Handbook"}""", fs.Last().BodyText);

        await c.DeleteKnowledgeStoreAsync("s1");
        var r = fs.Last();
        Assert.Equal("DELETE", r.Method);
        Assert.Empty(r.Body);

        await c.DeleteKnowledgeDocumentAsync("s1", "d1");
        r = fs.Last();
        Assert.Equal("DELETE", r.Method);
        Assert.Equal(KnowledgePath + "/stores/s1/documents/d1", r.Path);
    }

    // Go's TestKnowledgeRenameWithAnEmptyName.
    [Fact]
    public async Task RenameWithAnEmptyName()
    {
        using var fs = new FakeServer();
        using (var u = fs.NewClient(UserKey))
        {
            await Assert.ThrowsAsync<PlexonWrongKeyException>(() => u.RenameKnowledgeStoreAsync("s1", ""));
        }
        Assert.Empty(fs.Requests);

        using var c = fs.NewClient(CompanyKey);
        var e = await Assert.ThrowsAnyAsync<ArgumentException>(() => c.RenameKnowledgeStoreAsync("s1", ""));
        Assert.IsNotType<PlexonWrongKeyException>(e);
        Assert.Contains("name", e.Message);
        Assert.Empty(fs.Requests);
    }

    // Go's TestKnowledgeEmptyStore: a POST with no body, answering the count the server gives.
    [Fact]
    public async Task EmptyStore()
    {
        using var fs = new FakeServer();
        fs.On("POST " + KnowledgePath + "/stores/s1/empty", FakeServer.Json(200, """{"removed":7}"""));
        fs.On("POST " + KnowledgePath + "/stores/s2/empty", FakeServer.Json(200, """{"removed":0}"""));
        fs.On("POST " + KnowledgePath + "/stores/s3/empty", FakeServer.Error(404, "knowledge_store_not_found", "That knowledge store does not exist."));
        using var c = fs.NewClient(CompanyKey);

        Assert.Equal(7, await c.EmptyKnowledgeStoreAsync("s1"));
        var r = fs.Last();
        Assert.Equal("POST", r.Method);
        Assert.Equal(KnowledgePath + "/stores/s1/empty", r.Path);
        Assert.Empty(r.Body);

        Assert.Equal(0, await c.EmptyKnowledgeStoreAsync("s2"));

        var e = await Assert.ThrowsAsync<PlexonException>(() => c.EmptyKnowledgeStoreAsync("s3"));
        Assert.Equal(ErrorKey.KnowledgeStoreNotFound, e.Key);
    }

    // Go's TestKnowledgeNotFoundIsTyped.
    [Fact]
    public async Task NotFoundIsTyped()
    {
        using var fs = new FakeServer();
        fs.On("DELETE " + KnowledgePath + "/stores/s1/documents/d1", FakeServer.Error(404, "knowledge_document_not_found", "That document does not exist in this store."));
        fs.On("GET " + KnowledgePath + "/stores/s2", FakeServer.Error(404, "knowledge_store_not_found", "That knowledge store does not exist."));
        using var c = fs.NewClient(CompanyKey);

        var e = await Assert.ThrowsAsync<PlexonException>(() => c.DeleteKnowledgeDocumentAsync("s1", "d1"));
        Assert.Equal(ErrorKey.KnowledgeDocumentNotFound, e.Key);
        e = await Assert.ThrowsAsync<PlexonException>(() => c.GetKnowledgeStoreAsync("s2"));
        Assert.Equal(ErrorKey.KnowledgeStoreNotFound, e.Key);
    }

    // --- upload ---------------------------------------------------------------

    /// <summary>One part of a multipart body, its headers read as Go's mime/multipart reads them.</summary>
    private sealed record FormPart(string Name, string FileName, IReadOnlyList<string> ContentTypes, string Disposition, string Data);

    /// <summary>
    /// Parses the multipart body of a recorded request by the boundary its Content-Type names. The
    /// file name is read as Go's reader reads it: <c>filename*</c> when present, else the quoted
    /// <c>filename</c> with its backslash escapes undone.
    /// </summary>
    private static Dictionary<string, FormPart> ReadForm(RecordedRequest r)
    {
        var ct = r.Header("Content-Type")!;
        Assert.StartsWith("multipart/form-data;", ct, StringComparison.Ordinal);
        var boundary = Params(ct)["boundary"];
        var text = Encoding.UTF8.GetString(r.Body);
        var parts = new Dictionary<string, FormPart>();
        foreach (var chunk in text.Split("--" + boundary).Skip(1))
        {
            if (chunk.StartsWith("--", StringComparison.Ordinal))
            {
                break;
            }
            var raw = chunk[2..^2]; // the CRLF after the boundary and the one before the next
            var split = raw.IndexOf("\r\n\r\n", StringComparison.Ordinal);
            var lines = raw[..split].Split("\r\n");
            string Values(string name) => string.Join("\n", lines.Where(l => l.StartsWith(name + ":", StringComparison.OrdinalIgnoreCase)).Select(l => l[(name.Length + 1)..].Trim()));
            var disposition = Values("Content-Disposition");
            var types = lines.Where(l => l.StartsWith("Content-Type:", StringComparison.OrdinalIgnoreCase)).Select(l => l["Content-Type:".Length..].Trim()).ToList();
            var p = Params(disposition);
            var fileName = p.TryGetValue("filename*", out var ext) ? Uri.UnescapeDataString(ext[(ext.IndexOf("''", StringComparison.Ordinal) + 2)..])
                : p.GetValueOrDefault("filename", "");
            var part = new FormPart(p["name"], fileName, types, disposition, raw[(split + 4)..]);
            Assert.True(parts.TryAdd(part.Name, part), $"part {part.Name} sent twice");
        }
        return parts;
    }

    /// <summary>The parameters of a header value such as <c>form-data; name="file"</c>, quoted strings unescaped.</summary>
    private static Dictionary<string, string> Params(string value)
    {
        var p = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var i = value.IndexOf(';', StringComparison.Ordinal);
        while (i >= 0 && i < value.Length)
        {
            while (i < value.Length && (value[i] == ';' || value[i] == ' '))
            {
                i++;
            }
            var eq = value.IndexOf('=', i);
            if (eq < 0)
            {
                break;
            }
            var key = value[i..eq].Trim();
            i = eq + 1;
            var b = new StringBuilder();
            if (i < value.Length && value[i] == '"')
            {
                for (i++; i < value.Length && value[i] != '"'; i++)
                {
                    if (value[i] == '\\' && i + 1 < value.Length)
                    {
                        i++;
                    }
                    b.Append(value[i]);
                }
                i++;
            }
            else
            {
                for (; i < value.Length && value[i] != ';'; i++)
                {
                    b.Append(value[i]);
                }
            }
            p[key] = b.ToString().Trim();
        }
        return p;
    }

    // Go's TestKnowledgeUploadSendsTheParts.
    [Fact]
    public async Task UploadSendsTheParts()
    {
        using var fs = new FakeServer();
        fs.On("POST " + KnowledgePath + "/stores/s1/documents", FakeServer.Json(201, KnowledgeGolden("document")));
        using var c = fs.NewClient(CompanyKey);
        using var file = new MemoryStream("# Safety\nWear a vest."u8.ToArray());

        var doc = await c.UploadKnowledgeDocumentAsync("s1", new KnowledgeUpload { File = file, FileName = "Safety Rules.md", Path = "safety", Encoding = "windows-1253" });
        AssertSame(WantSafetyRules(), doc, PlexonJsonContext.Default.KnowledgeDocument);
        SameMembers(doc, PlexonJsonContext.Default.KnowledgeDocument, Parse(KnowledgeGolden("document")));

        var parts = ReadForm(fs.Last());
        Assert.Equal(3, parts.Count);
        var f = parts["file"];
        Assert.Equal("Safety Rules.md", f.FileName);
        Assert.Equal("# Safety\nWear a vest.", f.Data);
        Assert.Equal(new[] { "text/markdown" }, f.ContentTypes);
        Assert.Equal("safety", parts["path"].Data);
        Assert.Equal("", parts["path"].FileName);
        Assert.Equal("windows-1253", parts["encoding"].Data);
        Assert.Equal("", parts["encoding"].FileName);
        // The library leaves the caller's stream open.
        Assert.True(file.CanRead);

        // With no path and no encoding, only the file goes.
        await c.UploadKnowledgeDocumentAsync("s1", Upload("a.txt"));
        parts = ReadForm(fs.Last());
        Assert.False(parts.ContainsKey("path"), "an empty path was sent");
        Assert.False(parts.ContainsKey("encoding"), "an empty encoding was sent");
        Assert.Single(parts);
    }

    // Go's TestKnowledgeUploadMediaTypeComesFromTheExtension.
    [Theory]
    [InlineData("a.md", "text/markdown")]
    [InlineData("a.markdown", "text/markdown")]
    [InlineData("a.txt", "text/plain")]
    [InlineData("a.text", "text/plain")]
    [InlineData("a.html", "text/html")]
    [InlineData("a.htm", "text/html")]
    [InlineData("a.csv", "text/csv")]
    [InlineData("a.tsv", "text/tab-separated-values")]
    [InlineData("a.json", "application/json")]
    [InlineData("a.pdf", "application/pdf")]
    [InlineData("a.docx", "application/vnd.openxmlformats-officedocument.wordprocessingml.document")]
    [InlineData("a.xlsx", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet")]
    [InlineData("A.PDF", "application/pdf")]
    [InlineData("Notes.Md", "text/markdown")]
    [InlineData("a.rtf", "application/octet-stream")]
    [InlineData("noext", "application/octet-stream")]
    [InlineData("a.tar.gz", "application/octet-stream")]
    public async Task UploadMediaTypeComesFromTheExtension(string name, string want)
    {
        using var fs = new FakeServer();
        fs.On("POST " + KnowledgePath + "/stores/s1/documents", FakeServer.Json(201, KnowledgeGolden("document")));
        using var c = fs.NewClient(CompanyKey);

        await c.UploadKnowledgeDocumentAsync("s1", Upload(name) with { Encoding = "utf-8" });
        var f = ReadForm(fs.Last())["file"];
        // One value, the bare type: never a charset, which travels in the encoding field alone.
        Assert.Equal(new[] { want }, f.ContentTypes);
        Assert.Equal(name, f.FileName);
    }

    // Go's TestKnowledgeUploadEscapesTheFilename: a name with a quote, or one that is not ASCII,
    // reaches the server whole, written as Go's mime/multipart writes it.
    [Theory]
    [InlineData("Club \"rules\" 2026.md", "form-data; name=\"file\"; filename=\"Club \\\"rules\\\" 2026.md\"")]
    [InlineData("Κανόνες ασφαλείας.md", "form-data; name=\"file\"; filename=\"Κανόνες ασφαλείας.md\"")]
    [InlineData("Safety Rules.md", "form-data; name=\"file\"; filename=\"Safety Rules.md\"")]
    public async Task UploadEscapesTheFilename(string name, string disposition)
    {
        using var fs = new FakeServer();
        fs.On("POST " + KnowledgePath + "/stores/s1/documents", FakeServer.Json(201, KnowledgeGolden("document")));
        using var c = fs.NewClient(CompanyKey);

        await c.UploadKnowledgeDocumentAsync("s1", Upload(name));
        var f = ReadForm(fs.Last())["file"];
        Assert.Equal(name, f.FileName);
        Assert.Equal(disposition, f.Disposition);
        Assert.DoesNotContain("filename*", fs.Last().BodyText, StringComparison.Ordinal);
    }

    // Go's TestKnowledgeUploadRefusesBeforeSending.
    [Fact]
    public async Task UploadRefusesBeforeSending()
    {
        using var fs = new FakeServer();
        using var c = fs.NewClient(CompanyKey);

        var uploads = new Dictionary<string, KnowledgeUpload>
        {
            ["no file"] = new() { FileName = "a.md" },
            ["no filename"] = new() { File = new MemoryStream([1]) },
            ["a slash"] = Upload("safety/a.md"),
            ["a backslash"] = Upload("safety\\a.md"),
            ["a leading path"] = Upload("/a.md"),
            ["a line break"] = Upload("a\r\nX-Evil: 1.md"),
        };
        foreach (var (name, up) in uploads)
        {
            var e = await Record.ExceptionAsync(() => c.UploadKnowledgeDocumentAsync("s1", up));
            Assert.True(e is ArgumentException, $"{name}: {e?.GetType().Name} {e?.Message}");
        }
        await Assert.ThrowsAsync<ArgumentNullException>(() => c.UploadKnowledgeDocumentAsync("s1", null!));
        Assert.Empty(fs.Requests);
    }

    // Go's TestKnowledgeUploadUnchangedDecodes.
    [Fact]
    public async Task UploadUnchangedDecodes()
    {
        using var fs = new FakeServer();
        fs.On("POST " + KnowledgePath + "/stores/s1/documents", FakeServer.Json(200, KnowledgeGolden("document_unchanged")));
        using var c = fs.NewClient(CompanyKey);

        var doc = await c.UploadKnowledgeDocumentAsync("s1", Upload("Safety Rules.md") with { Path = "safety" });
        AssertSame(WantSafetyRules() with { Unchanged = true }, doc, PlexonJsonContext.Default.KnowledgeDocument);
        SameMembers(doc, PlexonJsonContext.Default.KnowledgeDocument, Parse(KnowledgeGolden("document_unchanged")));
    }

    // A PDF the server read says how many of its pages it could not read. knowledge_document_pdf_unread_pages.json
    // gives the number; knowledge_document.json, a Markdown file, has no member and gives null; a
    // PDF whose every page was read gives 0, which is not null.
    [Fact]
    public async Task UploadUnreadPagesDecodes()
    {
        var golden = KnowledgeGolden("document_pdf_unread_pages");
        var allRead = golden.Replace("\"unread_pages\": 2,", "\"unread_pages\": 0,", StringComparison.Ordinal);
        Assert.NotEqual(golden, allRead);
        using var fs = new FakeServer();
        fs.On("POST " + KnowledgePath + "/stores/s1/documents",
            FakeServer.Json(201, golden),
            FakeServer.Json(201, KnowledgeGolden("document")),
            FakeServer.Json(201, allRead));
        using var c = fs.NewClient(CompanyKey);

        var doc = await c.UploadKnowledgeDocumentAsync("s1", Upload("Fleet Manual.pdf"));
        AssertSame(new KnowledgeDocument
        {
            Id = "9a8b7c6d-5e4f-4a3b-9c2d-1e0f2a3b4c5d",
            Name = "Fleet Manual.pdf",
            MediaType = "application/pdf",
            Sha256 = "5e4d3c2b1a0f9e8d7c6b5a4938271605f4e3d2c1b0a99887766554433221100f",
            SourceBytes = 98304,
            Passages = 64,
            UnreadPages = 2,
            Status = KnowledgeDocumentStatus.Ready,
            CreatedAt = KayakUpdated,
        }, doc, PlexonJsonContext.Default.KnowledgeDocument);
        Assert.Equal(2, doc.UnreadPages);
        SameMembers(doc, PlexonJsonContext.Default.KnowledgeDocument, Parse(golden));

        doc = await c.UploadKnowledgeDocumentAsync("s1", Upload("Safety Rules.md"));
        Assert.Null(doc.UnreadPages);
        Assert.DoesNotContain("unread_pages", Wire(doc, PlexonJsonContext.Default.KnowledgeDocument).GetRawText(), StringComparison.Ordinal);

        doc = await c.UploadKnowledgeDocumentAsync("s1", Upload("Fleet Manual.pdf"));
        Assert.NotNull(doc.UnreadPages);
        Assert.Equal(0, doc.UnreadPages);
        Assert.Equal(0, Wire(doc, PlexonJsonContext.Default.KnowledgeDocument).GetProperty("unread_pages").GetInt32());
    }

    private static async Task<Exception> UploadAnswer(Script answer)
    {
        using var fs = new FakeServer();
        fs.On("POST " + KnowledgePath + "/stores/s1/documents", answer);
        using var c = fs.NewClient(CompanyKey);
        var e = await Record.ExceptionAsync(() => c.UploadKnowledgeDocumentAsync("s1", Upload("a.pdf")));
        Assert.NotNull(e);
        return e;
    }

    // Go's TestKnowledgeUploadNotUTF8IsTyped.
    [Fact]
    public async Task UploadNotUtf8IsTyped()
    {
        var err = await UploadAnswer(FakeServer.Json(422, KnowledgeGolden("error_file_not_utf8")));
        var ne = Assert.IsType<PlexonKnowledgeNotUtf8Exception>(err);
        Assert.Equal(GoldenDocumentId, ne.DocumentId);
        Assert.Equal(ErrorKey.KnowledgeFileNotUtf8, ne.Key);
        Assert.Equal(422, ne.Status);
        Assert.Equal("The file is not UTF-8 text. Upload it again with its encoding in the encoding field, for example windows-1253.", ne.Message);
        Assert.Equal("plexon: knowledge_file_not_utf8 (422): " + ne.Message, ne.Summary);
        Assert.False(ne.Retryable);
        // A catch of the general type by the key holds too.
        Assert.True(err is PlexonException { Key: ErrorKey.KnowledgeFileNotUtf8 });
        Assert.False(err is PlexonKnowledgeScannedException, "not UTF-8 read as a scan");
    }

    // Go's TestKnowledgeUploadScannedIsTyped.
    [Fact]
    public async Task UploadScannedIsTyped()
    {
        var err = await UploadAnswer(FakeServer.Json(422, KnowledgeGolden("error_file_scanned")));
        var se = Assert.IsType<PlexonKnowledgeScannedException>(err);
        Assert.Equal(GoldenDocumentId, se.DocumentId);
        Assert.Equal(ErrorKey.KnowledgeFileScanned, se.Key);
        Assert.Equal(422, se.Status);
        Assert.Equal("This PDF has no text to read. Its pages are images.", se.Message);
        Assert.True(err is PlexonException { Key: ErrorKey.KnowledgeFileScanned });
        Assert.False(err is PlexonKnowledgeNotUtf8Exception, "a scan read as not UTF-8");
    }

    // Go's TestKnowledgeUploadTypedErrorsFollowTheKey: the typed exception follows the key, never
    // the sentence.
    [Fact]
    public async Task UploadTypedErrorsFollowTheKey()
    {
        var err = await UploadAnswer(FakeServer.ErrorWith(422, "knowledge_file_scanned", "Some other sentence.", """{"document_id":"d9"}"""));
        var se = Assert.IsType<PlexonKnowledgeScannedException>(err);
        Assert.Equal("d9", se.DocumentId);
        Assert.Equal("Some other sentence.", se.Message);

        err = await UploadAnswer(FakeServer.ErrorWith(422, "knowledge_file_unreadable", "This PDF has no text to read. Its pages are images.", """{"document_id":"d9"}"""));
        var pe = Assert.IsType<PlexonException>(err);
        Assert.Equal(ErrorKey.KnowledgeFileUnreadable, pe.Key);
        Assert.Equal("d9", pe.DocumentId);

        err = await UploadAnswer(FakeServer.Error(422, "knowledge_file_unreadable", "The file is not UTF-8 text."));
        Assert.IsType<PlexonException>(err);
    }

    // Go's TestKnowledgeUploadToAFullStoreIsInvalidRequest. A full store answers 400
    // invalid_request with the server's own sentence (server/internal/knowledgestore/ingest.go,
    // the document count check). It is a plain error, and sending the same file again does not
    // help.
    [Fact]
    public async Task UploadToAFullStoreIsInvalidRequest()
    {
        var err = await UploadAnswer(FakeServer.Error(400, "invalid_request", "A store can have at most 10,000 documents."));
        var pe = Assert.IsType<PlexonException>(err);
        Assert.Equal(400, pe.Status);
        Assert.Equal(ErrorKey.InvalidRequest, pe.Key);
        Assert.Equal("A store can have at most 10,000 documents.", pe.Message);
        Assert.Equal("", pe.DocumentId);
        Assert.False(pe.Retryable);
        Assert.True(err is PlexonException { Key: "invalid_request" });
    }

    // Go's TestKnowledgeUploadWorkbookTooLargeIsPlain.
    [Fact]
    public async Task UploadWorkbookTooLargeIsPlain()
    {
        var err = await UploadAnswer(FakeServer.Json(413, KnowledgeGolden("error_file_too_large_workbook")));
        var pe = Assert.IsType<PlexonException>(err);
        Assert.Equal(413, pe.Status);
        Assert.Equal(ErrorKey.KnowledgeFileTooLarge, pe.Key);
        Assert.Equal("The workbook is too large to open. Upload the sheet as csv.", pe.Message);
        Assert.Equal(GoldenDocumentId, pe.DocumentId);
        Assert.Equal("archive_bytes", pe.LimitName);
        Assert.Equal(0, pe.Limit);
        Assert.Equal(0, pe.Count);
        Assert.Equal("", pe.CompanyLimit);
        Assert.Equal(TimeSpan.Zero, pe.RetryAfter);
        Assert.Null(pe.ResetsAt);
        Assert.False(pe.InStream);
        Assert.Equal("", pe.Window);
        Assert.False(pe.Uncounted);
        Assert.Equal(0, pe.RpcCode);
    }

    // No Go twin (Go wraps the *Error it got). A typed refusal is made by the copy constructor of
    // PlexonException, which names each member: one added to PlexonException and not copied there
    // fails here.
    [Fact]
    public void TheCopyConstructorCopiesEveryMember()
    {
        var props = typeof(PlexonException).GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)
            .Where(p => p.DeclaringType == typeof(PlexonException))
            .ToList();
        var source = new PlexonException(413, ErrorKey.KnowledgeFileScanned, "A sentence.");
        foreach (var p in props.Where(p => p.CanWrite && p.Name is not (nameof(PlexonException.Status) or nameof(PlexonException.Key))))
        {
            object value = p.PropertyType switch
            {
                var t when t == typeof(int) => 7 + p.Name.Length,
                var t when t == typeof(string) => "set " + p.Name,
                var t when t == typeof(bool) => true,
                // False, not true: it must differ from null, the value a new exception holds.
                var t when t == typeof(bool?) => false,
                var t when t == typeof(TimeSpan) => TimeSpan.FromSeconds(p.Name.Length),
                var t when t == typeof(DateTimeOffset?) => new DateTimeOffset(2026, 12, 4, 10, 0, 0, TimeSpan.Zero),
                var t => throw new InvalidOperationException($"PlexonException.{p.Name} is a {t.Name}: give this test a value for it"),
            };
            p.SetValue(source, value);
        }
        foreach (var copy in new PlexonException[] { new PlexonKnowledgeNotUtf8Exception(source), new PlexonKnowledgeScannedException(source) })
        {
            foreach (var p in props)
            {
                Assert.True(Equals(p.GetValue(source), p.GetValue(copy)), $"{copy.GetType().Name}.{p.Name} = {p.GetValue(copy)}, want {p.GetValue(source)}");
            }
            Assert.Equal(source.Message, copy.Message);
        }
    }

    // --- import ---------------------------------------------------------------

    // Go's TestOpenAIImportSendsTheBodyAndDecodesTheGolden.
    [Fact]
    public async Task OpenAiImportSendsTheBodyAndDecodesTheGolden()
    {
        using var fs = new FakeServer();
        fs.On("POST " + KnowledgePath + "/stores/import/openai", FakeServer.Json(200, KnowledgeGolden("import_result")));
        using var c = fs.NewClient(CompanyKey);

        var r = await c.ImportOpenAiVectorStoreAsync(new OpenAiImport { ApiKey = TestOpenAiKey, VectorStoreId = "vs_kayak42" });
        var want = new OpenAiImportResult
        {
            Store = WantPaddlingStore(),
            Imported = 3,
            Skipped = 1,
            Failed = [new OpenAiImportFailure { Name = "Paddle Sizes.docx", Error = "OpenAI is still processing this file. Import again when it is done." }],
            RemovedUpstream = 1,
            Done = true,
        };
        AssertSame(want, r, PlexonJsonContext.Default.OpenAiImportResult);
        SameMembers(r, PlexonJsonContext.Default.OpenAiImportResult, Parse(KnowledgeGolden("import_result")));
        Assert.Equal("""{"api_key":"sk-test-invented-0000000000000000","vector_store_id":"vs_kayak42"}""", fs.Last().BodyText);

        var cases = new (OpenAiImport In, string Want)[]
        {
            (new OpenAiImport { ApiKey = " " + TestOpenAiKey + " ", VectorStoreId = " vs_1 ", Store = "handbook", Prune = true },
                """{"api_key":"sk-test-invented-0000000000000000","vector_store_id":"vs_1","store":"handbook","prune":true}"""),
            (new OpenAiImport { ApiKey = TestOpenAiKey, VectorStoreId = "vs_1", Name = "Guides" },
                """{"api_key":"sk-test-invented-0000000000000000","vector_store_id":"vs_1","name":"Guides"}"""),
        };
        foreach (var (input, body) in cases)
        {
            await c.ImportOpenAiVectorStoreAsync(input);
            Assert.Equal(body, fs.Last().BodyText);
            Assert.False(fs.Last().Json().TryGetProperty("store_id", out _));
        }
    }

    // Go's TestOpenAIImportCutShortHasNoStore.
    [Fact]
    public async Task OpenAiImportCutShortHasNoStore()
    {
        using var fs = new FakeServer();
        fs.On("POST " + KnowledgePath + "/stores/import/openai", FakeServer.Json(200, """{"imported":0,"skipped":0,"failed":[],"removed_upstream":0,"done":false}"""));
        using var c = fs.NewClient(CompanyKey);

        var r = await c.ImportOpenAiVectorStoreAsync(new OpenAiImport { ApiKey = TestOpenAiKey, VectorStoreId = "vs_1" });
        Assert.Null(r.Store);
        Assert.False(r.Done);
        Assert.NotNull(r.Failed);
    }

    // Go's TestOpenAIImportRefusesBeforeSending.
    [Fact]
    public async Task OpenAiImportRefusesBeforeSending()
    {
        using var fs = new FakeServer();
        using var c = fs.NewClient(CompanyKey);

        var imports = new Dictionary<string, OpenAiImport>
        {
            ["no key"] = new() { VectorStoreId = "vs_1" },
            ["a blank key"] = new() { ApiKey = "  ", VectorStoreId = "vs_1" },
            ["no vector store"] = new() { ApiKey = TestOpenAiKey },
            ["store and name"] = new() { ApiKey = TestOpenAiKey, VectorStoreId = "vs_1", Store = "handbook", Name = "Guides" },
            ["a blank vector one"] = new() { ApiKey = TestOpenAiKey, VectorStoreId = " " },
        };
        foreach (var (name, input) in imports)
        {
            var e = await Record.ExceptionAsync(() => c.ImportOpenAiVectorStoreAsync(input));
            Assert.True(e is ArgumentException, $"{name}: {e?.GetType().Name} {e?.Message}");
            Assert.DoesNotContain(TestOpenAiKey, e?.ToString() ?? "", StringComparison.Ordinal);
        }
        await Assert.ThrowsAsync<ArgumentNullException>(() => c.ImportOpenAiVectorStoreAsync(null!));
        Assert.Empty(fs.Requests);
    }

    // Go's TestOpenAIImportErrorsNeverCarryTheKey: the OpenAI key never appears in an exception the
    // library throws.
    [Theory]
    [InlineData(400, ErrorKey.OpenAiKeyRefused)]
    [InlineData(404, ErrorKey.OpenAiVectorStoreNotFound)]
    [InlineData(502, ErrorKey.OpenAiUnreachable)]
    public async Task OpenAiImportErrorsNeverCarryTheKey(int status, string key)
    {
        using var fs = new FakeServer();
        fs.On("POST " + KnowledgePath + "/stores/import/openai", FakeServer.Error(status, key, "OpenAI refused the API key."));
        using var c = fs.NewClient(CompanyKey);

        var e = await Assert.ThrowsAsync<PlexonException>(() => c.ImportOpenAiVectorStoreAsync(new OpenAiImport { ApiKey = TestOpenAiKey, VectorStoreId = "vs_1" }));
        Assert.Equal(key, e.Key);
        Assert.DoesNotContain(TestOpenAiKey, e.ToString(), StringComparison.Ordinal);
    }

    // The second half of Go's TestOpenAIImportErrorsNeverCarryTheKey: a transport failure names the
    // route, never the body.
    [Fact]
    public async Task OpenAiImportTransportErrorNeverCarriesTheKey()
    {
        using var c = new PlexonClient(CompanyKey, new PlexonClientOptions { BaseUrl = "http://127.0.0.1:1" });
        var e = await Record.ExceptionAsync(() => c.ImportOpenAiVectorStoreAsync(new OpenAiImport { ApiKey = TestOpenAiKey, VectorStoreId = "vs_1" }));
        Assert.NotNull(e);
        Assert.IsNotType<ArgumentException>(e);
        Assert.DoesNotContain(TestOpenAiKey, e.ToString(), StringComparison.Ordinal);
    }

    // No Go twin: a .NET record prints every member in its ToString, which lands in logs.
    [Fact]
    public void OpenAiImportToStringHidesTheKey()
    {
        var s = new OpenAiImport { ApiKey = TestOpenAiKey, VectorStoreId = "vs_1", Store = "handbook" }.ToString();
        Assert.DoesNotContain(TestOpenAiKey, s, StringComparison.Ordinal);
        Assert.Contains("vs_1", s, StringComparison.Ordinal);
        Assert.Contains("handbook", s, StringComparison.Ordinal);
    }

    // The JSON half of Go's TestOpenAIImportNeverPrintsTheKey: an import written as JSON, by the
    // test context and by reflection, never holds its key and still holds the rest. The body the
    // import sends is written by hand (OpenAiImportSendsTheBodyAndDecodesTheGolden).
    [Fact]
    public void OpenAiImportJsonLeavesOutTheKey()
    {
        var import = new OpenAiImport { ApiKey = TestOpenAiKey, VectorStoreId = "vs_kayak42", Store = "handbook", Prune = true };
        foreach (var s in new[]
        {
            JsonSerializer.Serialize(import, TestJsonContext.Default.OpenAiImport),
            JsonSerializer.Serialize(import),
        })
        {
            Assert.DoesNotContain(TestOpenAiKey, s, StringComparison.Ordinal);
            Assert.DoesNotContain("invented", s, StringComparison.Ordinal);
            Assert.Contains("vs_kayak42", s, StringComparison.Ordinal);
        }
    }

    // Go's TestOpenAIImportTrimsTheKeyAndTheVectorStoreID: the key and the vector store's id go out
    // trimmed of white space.
    [Fact]
    public async Task OpenAiImportTrimsTheKeyAndTheVectorStoreId()
    {
        using var fs = new FakeServer();
        fs.On("POST " + KnowledgePath + "/stores/import/openai", FakeServer.Json(200, KnowledgeGolden("import_result")));
        using var c = fs.NewClient(CompanyKey);

        await c.ImportOpenAiVectorStoreAsync(new OpenAiImport { ApiKey = " \t" + TestOpenAiKey + "\n", VectorStoreId = "  vs_kayak42 " });
        Assert.Equal("""{"api_key":"sk-test-invented-0000000000000000","vector_store_id":"vs_kayak42"}""", fs.Last().BodyText);
    }

    // --- upload limits, names and media types -----------------------------------

    /// <summary>
    /// A file that says it is <paramref name="length"/> bytes long and reads as zeros: a cheap large
    /// file, which a test never has to hold.
    /// </summary>
    private sealed class Zeros(long length) : Stream
    {
        public override bool CanRead => true;

        public override bool CanSeek => true;

        public override bool CanWrite => false;

        public override long Length => length;

        public override long Position { get; set; }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var n = (int)Math.Min(count, Length - Position);
            if (n <= 0)
            {
                return 0;
            }
            Array.Clear(buffer, offset, n);
            Position += n;
            return n;
        }

        public override long Seek(long offset, SeekOrigin origin) => Position = origin switch
        {
            SeekOrigin.Begin => offset,
            SeekOrigin.Current => Position + offset,
            _ => Length + offset,
        };

        public override void Flush()
        {
        }

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    // Go's TestKnowledgeUploadRefusesAFileOverTheCapBeforeSending. The library streams the file, so
    // it can only measure one that can seek: what is left of it from where it stands.
    [Fact]
    public async Task UploadRefusesAFileOverTheCapBeforeSending()
    {
        using var fs = new FakeServer();
        using var c = fs.NewClient(CompanyKey);

        var e = await Assert.ThrowsAsync<ArgumentException>(() => c.UploadKnowledgeDocumentAsync("s1", new KnowledgeUpload { File = new Zeros(PlexonClient.MaxKnowledgeFileBytes + 1L), FileName = "big.csv" }));
        Assert.Contains("52428801", e.Message, StringComparison.Ordinal);
        Assert.Contains("52428800", e.Message, StringComparison.Ordinal);
        Assert.Empty(fs.Requests);
    }

    // Go's TestKnowledgeUploadSendsAFileAtTheCap.
    [Fact]
    public async Task UploadSendsAFileAtTheCap()
    {
        using var fs = new FakeServer();
        fs.On("POST " + KnowledgePath + "/stores/s1/documents", FakeServer.Json(201, KnowledgeGolden("document")));
        using var c = fs.NewClient(CompanyKey);

        await c.UploadKnowledgeDocumentAsync("s1", new KnowledgeUpload { File = new Zeros(PlexonClient.MaxKnowledgeFileBytes), FileName = "big.csv" });
        // The body is the whole file and the few hundred bytes of the form around it.
        var sent = fs.Last().Body.Length;
        Assert.InRange(sent, PlexonClient.MaxKnowledgeFileBytes, PlexonClient.MaxKnowledgeFileBytes + 1024);

        // A stream that stands one byte in leaves exactly the cap: it is sent too.
        var moved = new Zeros(PlexonClient.MaxKnowledgeFileBytes + 1L) { Position = 1 };
        await c.UploadKnowledgeDocumentAsync("s1", new KnowledgeUpload { File = moved, FileName = "big.csv" });
        Assert.Equal(2, fs.Requests.Count);
    }

    // Go's TestKnowledgeUploadRefusesAControlCharacterInTheFilename: every control character, the
    // C1 range (U+0080 to U+009F) too, as Go's unicode.IsControl reads it.
    [Theory]
    [InlineData("a\r.md")]
    [InlineData("a\n.md")]
    [InlineData("a\r\nX-Evil: 1.md")]
    [InlineData("a\0.md")]
    [InlineData("a\t.md")]
    [InlineData("a\u001f.md")]
    [InlineData("a\u007f.md")]
    [InlineData("a\u0085.md")]
    [InlineData("a\u0080.md")]
    [InlineData("a\u009f.md")]
    public async Task UploadRefusesAControlCharacterInTheFilename(string name)
    {
        using var fs = new FakeServer();
        using var c = fs.NewClient(CompanyKey);

        var e = await Assert.ThrowsAsync<ArgumentException>(() => c.UploadKnowledgeDocumentAsync("s1", Upload(name)));
        Assert.Contains("control character", e.Message, StringComparison.Ordinal);
        Assert.Empty(fs.Requests);
    }

    // Go's TestKnowledgeUploadMediaTypeAsGiven: a media type set is the part's type as it is given;
    // an empty one leaves it to the table.
    [Theory]
    [InlineData("README", "text/plain", "text/plain")]
    [InlineData("notes.log", "text/plain", "text/plain")]
    [InlineData("a.md", "text/plain", "text/plain")]
    [InlineData("report", "application/pdf", "application/pdf")]
    [InlineData("README", "", "application/octet-stream")]
    [InlineData("a.md", "", "text/markdown")]
    [InlineData("a.csv", "text/csv; charset=windows-1253", "text/csv; charset=windows-1253")]
    public async Task UploadMediaTypeAsGiven(string name, string given, string want)
    {
        using var fs = new FakeServer();
        fs.On("POST " + KnowledgePath + "/stores/s1/documents", FakeServer.Json(201, KnowledgeGolden("document")));
        using var c = fs.NewClient(CompanyKey);

        await c.UploadKnowledgeDocumentAsync("s1", Upload(name) with { MediaType = given });
        Assert.Equal(new[] { want }, ReadForm(fs.Last())["file"].ContentTypes);
    }

    // The media type's half of Go's TestKnowledgeUploadRefusesBeforeSending: a control character in
    // it would break the part's header line on the wire.
    [Theory]
    [InlineData("text/plain\r\nX-Evil: 1")]
    [InlineData("text/plain\0")]
    [InlineData("text/plain\u0085")]
    public async Task UploadRefusesAControlCharacterInTheMediaType(string mediaType)
    {
        using var fs = new FakeServer();
        using var c = fs.NewClient(CompanyKey);

        var e = await Assert.ThrowsAsync<ArgumentException>(() => c.UploadKnowledgeDocumentAsync("s1", Upload() with { MediaType = mediaType }));
        Assert.Contains("MediaType", e.Message, StringComparison.Ordinal);
        Assert.Empty(fs.Requests);
    }

    // Go's TestKnowledgeUploadNonASCIINameAndPath: a name and a folder outside ASCII reach the
    // server whole.
    [Fact]
    public async Task UploadNonAsciiNameAndPath()
    {
        using var fs = new FakeServer();
        fs.On("POST " + KnowledgePath + "/stores/s1/documents", FakeServer.Json(201, KnowledgeGolden("document")));
        using var c = fs.NewClient(CompanyKey);

        const string name = "Τιμοκατάλογος 2026.md", folder = "κανόνες/ασφάλεια";
        await c.UploadKnowledgeDocumentAsync("s1", Upload(name) with { Path = folder });
        var parts = ReadForm(fs.Last());
        Assert.Equal(name, parts["file"].FileName);
        Assert.Equal(folder, parts["path"].Data);
    }

    // Go's TestKnowledgeUploadTransportFailure: a transport failure of an upload comes back as it
    // is, neither a PlexonException nor one of the typed refusals.
    [Fact]
    public async Task UploadTransportFailureIsPlain()
    {
        using var c = new PlexonClient(CompanyKey, new PlexonClientOptions { BaseUrl = "http://127.0.0.1:1" });
        var e = await Record.ExceptionAsync(() => c.UploadKnowledgeDocumentAsync("s1", Upload()));
        Assert.NotNull(e);
        Assert.False(e is PlexonException, "a transport failure read as a server error: " + e);
        Assert.IsNotType<ArgumentException>(e);
    }

    // Go's TestKnowledgeClosedSetsAreTheServerWords: the closed sets of a store and a document, with
    // the values the server writes (server/internal/knowledgestore/types.go).
    [Fact]
    public void ClosedSetsAreTheServerWords()
    {
        string[] got =
        [
            KnowledgeSourceKind.Upload, KnowledgeSourceKind.OpenAi, KnowledgeSourceKind.Marketplace,
            KnowledgeStoreStatus.Ready, KnowledgeDocumentStatus.Ready, KnowledgeDocumentStatus.Failed,
        ];
        Assert.Equal(["upload", "openai", "marketplace", "ready", "ready", "failed"], got);
    }

    // --- download -------------------------------------------------------------

    private const string DownloadRoute = "GET " + KnowledgePath + "/stores/s1/documents.zip";

    /// <summary>
    /// The server's answer to a download: a zip written piece by piece, with no Content-Length. An
    /// exception the writer throws is a connection cut on the way.
    /// </summary>
    private static Script Archive(Func<BodyWriter, Task> write) =>
        FakeServer.Body(200, "application/zip", write, "Content-Disposition: attachment; filename=\"kayak-club.zip\"");

    /// <summary>
    /// Bytes that are no text (every value, zero and 0xFF too) and that end the way a whole zip
    /// does: with an end record that says its directory stops right where the record starts.
    /// </summary>
    private static byte[] ArchiveBytes(int length)
    {
        var bytes = new byte[length];
        for (var i = 0; i < length; i++)
        {
            bytes[i] = (byte)((i * 31) + (i >> 8));
        }
        var end = bytes.AsSpan(length - 22);
        end.Clear();
        BinaryPrimitives.WriteUInt32LittleEndian(end, 0x06054b50);
        BinaryPrimitives.WriteUInt32LittleEndian(end[16..], (uint)(length - 22));
        return bytes;
    }

    /// <summary>
    /// A stream to download into. It keeps what is written to it and records how it was used: the
    /// size of each write, every move of its position, and whether it was closed.
    /// </summary>
    private sealed class Destination(params byte[] held) : Stream
    {
        private readonly MemoryStream _kept = Holding(held);
        private readonly TaskCompletionSource _firstWrite = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>Everything the stream holds: what it was made with, then what was written.</summary>
        public byte[] Bytes => _kept.ToArray();

        /// <summary>The size of each write, in order.</summary>
        public List<int> Writes { get; } = [];

        /// <summary>How many times the position or the length was set.</summary>
        public int Moves { get; private set; }

        public bool Closed { get; private set; }

        /// <summary>Ends when the first write has arrived.</summary>
        public Task FirstWrite => _firstWrite.Task;

        public override bool CanRead => false;

        public override bool CanSeek => true;

        public override bool CanWrite => !Closed;

        public override long Length => _kept.Length;

        public override long Position
        {
            get => Length;
            set => Moves++;
        }

        private static MemoryStream Holding(byte[] held)
        {
            var kept = new MemoryStream();
            kept.Write(held);
            return kept;
        }

        public override void Write(byte[] buffer, int offset, int count) => Keep(buffer.AsSpan(offset, count));

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            Keep(buffer.AsSpan(offset, count));
            return Task.CompletedTask;
        }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Keep(buffer.Span);
            return ValueTask.CompletedTask;
        }

        private void Keep(ReadOnlySpan<byte> bytes)
        {
            ObjectDisposedException.ThrowIf(Closed, this);
            _kept.Write(bytes);
            Writes.Add(bytes.Length);
            _firstWrite.TrySetResult();
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            Moves++;
            return Length;
        }

        public override void SetLength(long value) => Moves++;

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            Closed = true;
            base.Dispose(disposing);
        }
    }

    // Go's TestKnowledgeDownloadWritesTheArchive. The request of a download, and its body copied
    // as it is into a stream the caller still owns afterwards.
    [Fact]
    public async Task DownloadSendsTheRequestAndCopiesTheBody()
    {
        using var fs = new FakeServer();
        // Larger than one buffer of the copy, so the count and the bytes cover several reads.
        var zip = ArchiveBytes(300_000);
        fs.On(DownloadRoute, Archive(async w =>
        {
            await w.WriteAsync(zip[..100_000]);
            await w.WriteAsync(zip[100_000..]);
        }));
        using var c = fs.NewClient(CompanyKey);

        var dest = new Destination(1, 2, 3);
        var n = await c.DownloadKnowledgeStoreAsync("s1", dest);

        Assert.Equal(zip.Length, n);
        // The archive follows what the stream already held: it is written from where the stream stands.
        byte[] want = [1, 2, 3, .. zip];
        Assert.Equal(want, dest.Bytes);
        Assert.Equal(0, dest.Moves);
        // Still open: the caller goes on writing.
        Assert.False(dest.Closed);
        dest.WriteByte(9);

        var r = fs.Last();
        Assert.Equal("GET", r.Method);
        Assert.Equal(KnowledgePath + "/stores/s1/documents.zip", r.Path);
        Assert.Equal("", r.Query);
        Assert.Equal("Bearer " + CompanyKey, r.Header("Authorization"));
        Assert.Null(r.Header("X-Plexon-Handle"));
        Assert.Equal("application/zip, application/json", r.Header("Accept"));
        Assert.Empty(r.Body);
        Assert.Single(fs.Requests);
    }

    // Go's TestKnowledgeDownloadRefusalIsTypedAndWritesNothing. A refusal comes before the first
    // byte, as the server's error body: it is the same PlexonException as on every other store
    // call, and the destination is left as it was.
    [Theory]
    [InlineData(503, ErrorKey.KnowledgeBusy, "The server is reading other documents. Try again in a minute.", true)]
    [InlineData(404, ErrorKey.KnowledgeStoreNotFound, "That knowledge store does not exist.", false)]
    public async Task DownloadRefusalIsTypedAndWritesNothing(int status, string key, string sentence, bool retryable)
    {
        using var fs = new FakeServer();
        fs.On(DownloadRoute, FakeServer.Error(status, key, sentence));
        using var c = fs.NewClient(CompanyKey);

        var dest = new Destination();
        var e = await Assert.ThrowsAsync<PlexonException>(() => c.DownloadKnowledgeStoreAsync("s1", dest));
        Assert.Equal(status, e.Status);
        Assert.Equal(key, e.Key);
        Assert.Equal(sentence, e.Message);
        Assert.Equal(retryable, e.Retryable);
        Assert.Empty(dest.Writes);
        Assert.Empty(dest.Bytes);
        Assert.Equal(0, dest.Moves);
        Assert.False(dest.Closed);
    }

    // Go's TestKnowledgeDownloadCutShortIsAnError. After the first byte the server cannot answer
    // an error any more, so it cuts the connection and the read fails. The failure reaches the caller as it is, like any other
    // transport failure of a store call: what the destination holds by then is not a whole archive.
    [Fact]
    public async Task DownloadCutMidwayThrows()
    {
        using var fs = new FakeServer();
        var zip = ArchiveBytes(5000);
        fs.On(DownloadRoute, Archive(async w =>
        {
            await w.WriteAsync(zip[..2000]);
            throw new IOException("fakeserver: the connection was dropped");
        }));
        using var c = fs.NewClient(CompanyKey);

        var dest = new Destination();
        var e = await Assert.ThrowsAsync<IOException>(() => c.DownloadKnowledgeStoreAsync("s1", dest));
        Assert.Contains("ended prematurely", e.Message, StringComparison.Ordinal);
        Assert.Equal(zip[..2000], dest.Bytes);
        Assert.False(dest.Closed);
    }

    // Go's TestKnowledgeDownloadCutShortIsAnError once more, on a real connection and through the
    // handler the library makes for itself. The server here writes one chunk, waits until it is in the destination, then closes
    // the connection with no closing chunk, which is how a download that broke on the way ends.
    [Fact]
    public async Task DownloadCutOnARealConnectionThrows()
    {
        var zip = ArchiveBytes(2000);
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var dest = new Destination();
        var request = "";
        var firstCameBeforeTheCut = false;
        var server = Task.Run(async () =>
        {
            using var conn = await listener.AcceptTcpClientAsync();
            var wire = conn.GetStream();
            // The request has no body: it ends at the blank line.
            var buffer = new byte[4096];
            while (!request.Contains("\r\n\r\n", StringComparison.Ordinal))
            {
                var n = await wire.ReadAsync(buffer);
                Assert.True(n > 0, "the client closed the connection before its request was whole");
                request += Encoding.ASCII.GetString(buffer, 0, n);
            }
            await wire.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: application/zip\r\nTransfer-Encoding: chunked\r\n\r\n7d0\r\n"));
            await wire.WriteAsync(zip);
            await wire.WriteAsync("\r\n"u8.ToArray());
            firstCameBeforeTheCut = await Task.WhenAny(dest.FirstWrite, Task.Delay(TimeSpan.FromSeconds(5))) == dest.FirstWrite;
        });

        using var c = new PlexonClient(CompanyKey, new PlexonClientOptions { BaseUrl = $"http://127.0.0.1:{port}" });
        await Assert.ThrowsAnyAsync<IOException>(() => c.DownloadKnowledgeStoreAsync("s1", dest));
        await server;

        Assert.True(firstCameBeforeTheCut, "the chunk did not reach the destination while the connection was open");
        Assert.Equal(zip, dest.Bytes);
        Assert.False(dest.Closed);
        Assert.StartsWith("GET " + KnowledgePath + "/stores/s1/documents.zip HTTP/1.1\r\n", request, StringComparison.Ordinal);
        Assert.Contains("\r\nAuthorization: Bearer " + CompanyKey + "\r\n", request, StringComparison.Ordinal);
        Assert.DoesNotContain("X-Plexon-Handle", request, StringComparison.OrdinalIgnoreCase);
    }

    // Go's TestKnowledgeDownloadWriterFailure. A destination that cannot take the bytes ends the
    // download with its own exception, as it is.
    [Fact]
    public async Task DownloadDestinationFailureIsThrownAsItIs()
    {
        using var fs = new FakeServer();
        var zip = ArchiveBytes(5000);
        fs.On(DownloadRoute, Archive(async w => await w.WriteAsync(zip)));
        using var c = fs.NewClient(CompanyKey);

        // A stream over a fixed buffer of four bytes has no room for the archive, and cannot grow.
        using var full = new MemoryStream(new byte[4]);
        await Assert.ThrowsAsync<NotSupportedException>(() => c.DownloadKnowledgeStoreAsync("s1", full));
    }

    // No Go twin. A token cancelled while the body arrives ends the download with the cancellation.
    [Fact]
    public async Task DownloadCancelledMidwayThrows()
    {
        using var fs = new FakeServer();
        var zip = ArchiveBytes(5000);
        fs.On(DownloadRoute, Archive(async w =>
        {
            await w.WriteAsync(zip[..2000]);
            await w.StallAsync(TimeSpan.FromSeconds(5));
        }));
        using var c = fs.NewClient(CompanyKey);

        var dest = new Destination();
        using var cts = new CancellationTokenSource();
        var call = c.DownloadKnowledgeStoreAsync("s1", dest, cts.Token);
        await dest.FirstWrite.WaitAsync(TimeSpan.FromSeconds(5));
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call);
        Assert.Equal(zip[..2000], dest.Bytes);
        Assert.False(dest.Closed);
    }

    // No Go twin. A store can hold a gigabyte, so the body is never held whole: each piece goes to
    // the destination as it arrives. The server here holds the rest back until the first piece is
    // in the destination, which a call that reads the whole body before it writes never lets
    // happen. HttpClient's own buffering runs above the fake's handler, so a send that waits for
    // the whole content fails here too. The rest then comes as one megabyte in one chunk, and has
    // to be handed over in pieces.
    [Fact]
    public async Task DownloadWritesEachPieceAsItArrives()
    {
        using var fs = new FakeServer();
        var zip = ArchiveBytes(1000 + (1 << 20));
        var dest = new Destination();
        var firstCameBeforeTheRest = false;
        fs.On(DownloadRoute, Archive(async w =>
        {
            await w.WriteAsync(zip[..1000]);
            firstCameBeforeTheRest = await Task.WhenAny(dest.FirstWrite, Task.Delay(TimeSpan.FromSeconds(5))) == dest.FirstWrite;
            await w.WriteAsync(zip[1000..]);
        }));
        using var c = fs.NewClient(CompanyKey);

        var n = await c.DownloadKnowledgeStoreAsync("s1", dest);

        Assert.True(firstCameBeforeTheRest, "nothing reached the destination while the body was still arriving: it was read whole first");
        Assert.Equal(zip.Length, n);
        Assert.Equal(zip, dest.Bytes);
        Assert.Equal(1000, dest.Writes[0]);
        Assert.True(dest.Writes.Max() <= 128 * 1024, $"the largest write is {dest.Writes.Max()} bytes: the megabyte was not handed over in pieces");
    }

    // --- the end of the archive -----------------------------------------------

    /// <summary>
    /// A zip made by the framework's own writer on a stream it can seek, so an entry's sizes are in
    /// its header and nothing follows its bytes.
    /// </summary>
    private static byte[] ZipOf(Action<ZipArchive> fill)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            fill(zip);
        }
        return ms.ToArray();
    }

    private static void Put(ZipArchive zip, string name, byte[] bytes, CompressionLevel level)
    {
        using var entry = zip.CreateEntry(name, level).Open();
        entry.Write(bytes);
    }

    /// <summary>The kayak club's archive: two pages.</summary>
    private static byte[] KayakArchive() => ZipOf(zip =>
    {
        Put(zip, "launch.md", "# Launch\n\nCarry the kayak to the slipway."u8.ToArray(), CompressionLevel.Optimal);
        Put(zip, "sessions/rota.md", "# Rota\n\nWeekends from nine."u8.ToArray(), CompressionLevel.Optimal);
    });

    /// <summary>
    /// An archive that stopped right after a Word file stored as it is. A Word file is a zip, so
    /// what came ends with an end record: the file's own, not the archive's.
    /// </summary>
    private static byte[] CutAfterAStoredZip()
    {
        var inner = KayakArchive();
        var outer = ZipOf(zip => Put(zip, "report.docx", inner, CompressionLevel.NoCompression));
        // The directory starts where the end record says. Everything before it is the entry.
        var directory = (int)BinaryPrimitives.ReadUInt32LittleEndian(outer.AsSpan(outer.Length - 22 + 16));
        var cut = outer[..directory];
        Assert.Equal(inner, cut[^inner.Length..]);
        return cut;
    }

    /// <summary>
    /// The end of an archive too large for the end record's 32-bit fields: 100 bytes of entries,
    /// the 64-bit end record, the locator that names where it starts, and the end record with
    /// every field full.
    /// </summary>
    private static byte[] Zip64End(ulong locatorNames)
    {
        var b = new byte[100 + 56 + 20 + 22];
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(100), 0x06064b50);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(156), 0x07064b50);
        BinaryPrimitives.WriteUInt64LittleEndian(b.AsSpan(164), locatorNames);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(176), 0x06054b50);
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(186), 0xFFFF);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(188), 0xFFFFFFFF);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(192), 0xFFFFFFFF);
        return b;
    }

    private static byte[] ShortBody(string shape)
    {
        var archive = KayakArchive();
        switch (shape)
        {
            case "cut inside an entry":
                return archive[..40];
            case "cut by one byte":
                return archive[..^1];
            case "cut after a stored zip":
                return CutAfterAStoredZip();
            case "nothing at all":
                return [];
            case "64-bit, a locator with no record where it points":
                return Zip64End(40);
            case "64-bit fields and no locator":
                var noLocator = Zip64End(100);
                noLocator.AsSpan(156, 4).Clear();
                return noLocator;
            case "bytes after the end record":
                return [.. archive, .. new byte[40]];
            case "64-bit, a locator that points before what was kept":
                // A file inside the archive that is a 64-bit zip itself counts from its own first
                // byte, so its locator names a place before the kept tail.
                return [.. new byte[70_000], .. Zip64End(100)];
            default:
                throw new ArgumentOutOfRangeException(nameof(shape), shape, "no such body");
        }
    }

    private static byte[] WholeBody(string shape) => shape switch
    {
        "an empty store" => ZipOf(_ => { }),
        "a comment" => ZipOf(zip => zip.Comment = "kayak club"),
        "a stored zip inside, and the archive's own end after it" => ZipOf(zip => Put(zip, "report.docx", KayakArchive(), CompressionLevel.NoCompression)),
        "larger than the kept tail" => ZipOf(zip => Put(zip, "scan.pdf", ArchiveBytes(300_000), CompressionLevel.NoCompression)),
        "64-bit" => Zip64End(100),
        "64-bit, larger than the kept tail" => [.. new byte[70_000], .. Zip64End(70_100)],
        _ => throw new ArgumentOutOfRangeException(nameof(shape), shape, "no such body"),
    };

    /// <summary>Answers a download with body, in pieces, and ends it cleanly.</summary>
    private static Script InPieces(byte[] body) => Archive(async w =>
    {
        for (var at = 0; at < body.Length; at += 50_000)
        {
            await w.WriteAsync(body[at..Math.Min(body.Length, at + 50_000)]);
        }
    });

    // Go's TestKnowledgeDownloadQuietlyShortIsAnError. A body can end quietly and still be short:
    // something between the server and the client may turn the server's cut into a clean end. A
    // zip says for itself whether it is whole, so a call that returns has written a whole archive.
    [Theory]
    [InlineData("cut inside an entry")]
    [InlineData("cut by one byte")]
    [InlineData("cut after a stored zip")]
    [InlineData("nothing at all")]
    [InlineData("64-bit, a locator with no record where it points")]
    [InlineData("64-bit fields and no locator")]
    [InlineData("bytes after the end record")]
    [InlineData("64-bit, a locator that points before what was kept")]
    public async Task DownloadQuietlyShortThrows(string shape)
    {
        var body = ShortBody(shape);
        using var fs = new FakeServer();
        fs.On(DownloadRoute, InPieces(body));
        using var c = fs.NewClient(CompanyKey);

        var dest = new Destination();
        var e = await Assert.ThrowsAsync<EndOfStreamException>(() => c.DownloadKnowledgeStoreAsync("s1", dest));
        Assert.Equal("plexon: download " + KnowledgePath + "/stores/s1/documents.zip: the archive stopped before its end", e.Message);
        // Every byte that came is in the destination: the caller decides what to do with the file.
        Assert.Equal(body, dest.Bytes);
        Assert.False(dest.Closed);
    }

    // Go's TestKnowledgeDownloadTakesEveryWholeArchive. Every shape a whole archive ends in is
    // taken: an empty store's, one with a comment, one larger than the tail the check keeps, and a
    // 64-bit one.
    [Theory]
    [InlineData("an empty store")]
    [InlineData("a comment")]
    [InlineData("a stored zip inside, and the archive's own end after it")]
    [InlineData("larger than the kept tail")]
    [InlineData("64-bit")]
    [InlineData("64-bit, larger than the kept tail")]
    public async Task DownloadTakesEveryWholeArchive(string shape)
    {
        var body = WholeBody(shape);
        using var fs = new FakeServer();
        fs.On(DownloadRoute, InPieces(body));
        using var c = fs.NewClient(CompanyKey);

        var dest = new Destination();
        var n = await c.DownloadKnowledgeStoreAsync("s1", dest);
        Assert.Equal(body.Length, n);
        Assert.Equal(body, dest.Bytes);
    }

    /// <summary>The tail after body went by in pieces of one size.</summary>
    private static ZipTail TailOf(byte[] body, int piece)
    {
        var tail = new ZipTail();
        for (var at = 0; at < body.Length; at += piece)
        {
            tail.Add(body.AsSpan(at, Math.Min(piece, body.Length - at)));
        }
        return tail;
    }

    // Go's TestZipTailKeepsTheEndAcrossWrites. The end of an archive is found however the body
    // was cut into pieces: a byte at a time, across the edge of what the tail keeps (65,577
    // bytes), and in pieces larger than that. The archive is larger than the tail, so the tail
    // has let go of its start and still knows where its own first byte stands.
    [Theory]
    [InlineData(1)]
    [InlineData(7)]
    [InlineData(22)]
    [InlineData(4096)]
    [InlineData(65_576)]
    [InlineData(65_577)]
    [InlineData(65_578)]
    [InlineData(100_000)]
    [InlineData(1_000_000)]
    public void ZipTailFindsTheEndHoweverThePiecesFall(int piece)
    {
        Assert.Equal(65_577, ZipTail.Size);
        var large = ZipOf(zip => Put(zip, "scan.pdf", ArchiveBytes(300_000), CompressionLevel.NoCompression));
        Assert.True(TailOf(large, piece).Whole, "a whole archive");
        Assert.False(TailOf(large[..^1], piece).Whole, "an archive short of its last byte");
        Assert.False(TailOf([.. large, 0], piece).Whole, "an archive with a byte after its end");
        Assert.False(TailOf(CutAfterAStoredZip(), piece).Whole, "an archive that stopped after a stored zip");
        Assert.True(TailOf(Zip64End(100), piece).Whole, "a 64-bit archive");
        Assert.False(TailOf(Zip64End(40), piece).Whole, "a 64-bit archive whose locator points at no record");
        Assert.True(TailOf([.. new byte[70_000], .. Zip64End(70_100)], piece).Whole, "a 64-bit archive larger than the tail");
        Assert.False(TailOf([.. new byte[70_000], .. Zip64End(100)], piece).Whole, "a 64-bit locator that points before the tail");
        Assert.False(TailOf([], piece).Whole, "nothing at all");
    }

    // No Go twin: Go's tail moves its bytes down on every write. This one keeps twice the tail
    // and makes room only when that is full, and the bytes it keeps then must be the newest. The
    // pieces here fill it to two bytes short, so the last twelve bytes make it move with the end
    // record half in and half still to come.
    [Fact]
    public void ZipTailKeepsTheNewestBytesWhenItMakesRoom()
    {
        var body = ArchiveBytes((2 * ZipTail.Size) + 10);
        var tail = new ZipTail();
        tail.Add(body.AsSpan(0, ZipTail.Size - 1));
        tail.Add(body.AsSpan(ZipTail.Size - 1, ZipTail.Size - 1));
        tail.Add(body.AsSpan((2 * ZipTail.Size) - 2));
        Assert.True(tail.Whole);
    }

    // --- the two tools --------------------------------------------------------

    /// <summary>
    /// The arguments of the last tools/call the fake received, after checking its headers and the
    /// tool it names. A null handle means the request carried no handle header.
    /// </summary>
    private static JsonElement SentArgs(FakeServer fs, string tool, string? handle)
    {
        var sent = fs.Last();
        Assert.Equal("tools/call", sent.Header("Mcp-Method"));
        Assert.Equal(tool, sent.Header("Mcp-Name"));
        Assert.Equal(handle, sent.Header("X-Plexon-Handle"));
        var p = sent.Json().GetProperty("params");
        Assert.Equal(tool, p.GetProperty("name").GetString());
        var args = p.GetProperty("arguments");
        Assert.Equal(JsonValueKind.Object, args.ValueKind);
        return args;
    }

    private static void CheckKnowledgeFee(KnowledgeMetered? m)
    {
        Assert.NotNull(m);
        Assert.Equal(100000, m.CostMicrocredits);
        Assert.Equal(0.1m, m.Credits);
    }

    /// <summary>Two JSON values are equal as JSON: members in any order.</summary>
    private static void SameJson(string want, JsonElement got)
    {
        var problems = new List<string>();
        var w = Parse(want);
        Compare(got, w, "", problems);
        // Both ways, so neither side holds a member the other has not.
        Compare(w, got, "", problems);
        Assert.True(problems.Count == 0, got.GetRawText() + "\n" + string.Join("\n", problems));
    }

    // Go's TestKnowledgeSearchSendsTheArgumentsAndDecodesTheGolden.
    [Fact]
    public async Task SearchSendsTheArgumentsAndDecodesTheGolden()
    {
        using var fs = new FakeServer();
        fs.On(Mcp, FakeServer.Json(200, Testdata("hosted_knowledge_search_result.json")));
        using var c = fs.NewClient(CompanyKey);

        var res = await c.Account("cust-4821").KnowledgeSearchAsync(new KnowledgeSearchRequest
        {
            Query = "single kayak price per hour",
            Queries = ["one seat kayak hire rate", "kayak hourly price"],
            Stores = [" Harbour-Kayaks ", "corner-bakery", "a1b2c3d4-0000-4000-8000-000000000001"],
            MaxResults = 3,
        });

        var args = SentArgs(fs, Account.KnowledgeSearchTool, "cust-4821");
        Assert.Equal("""{"query":"single kayak price per hour","queries":["one seat kayak hire rate","kayak hourly price"],"stores":[" Harbour-Kayaks ","corner-bakery","a1b2c3d4-0000-4000-8000-000000000001"],"max_results":3}""", args.GetRawText());

        SameMembers(res, PlexonJsonContext.Default.KnowledgeSearchResult, GoldenStructured("hosted_knowledge_search_result.json"));
        CheckKnowledgeFee(res.Metered);
        Assert.Equal(2, res.Results.Count);
        Assert.Equal("kp_kayak_single_hour", res.Results[0].Ref);
        Assert.Equal(2, res.Results[1].Similar);
        Assert.Equal(0.812, res.Results[0].Score);
    }

    // Go's TestKnowledgeSearchSendsOnlyWhatIsSet.
    [Fact]
    public async Task SearchSendsOnlyWhatIsSet()
    {
        using var fs = new FakeServer();
        fs.On(Mcp, FakeServer.Json(200, Testdata("hosted_knowledge_search_result.json")));
        using var c = fs.NewClient(CompanyKey);

        await c.Account("a").KnowledgeSearchAsync(new KnowledgeSearchRequest { Query = "kayak" });
        Assert.Equal("""{"query":"kayak"}""", SentArgs(fs, Account.KnowledgeSearchTool, "a").GetRawText());

        // Empty lists are left out too, as Go's omitempty leaves an empty slice out.
        await c.Account("a").KnowledgeSearchAsync(new KnowledgeSearchRequest { Query = "kayak", Queries = [], Stores = [] });
        Assert.Equal("""{"query":"kayak"}""", SentArgs(fs, Account.KnowledgeSearchTool, "a").GetRawText());
    }

    // Go's TestKnowledgeSearchRefusesAnEmptyQueryBeforeSending.
    [Fact]
    public async Task SearchRefusesAnEmptyQueryBeforeSending()
    {
        using var fs = new FakeServer();
        using var c = fs.NewClient(CompanyKey);
        var acct = c.Account("a");

        foreach (var q in new[] { "", "   ", "\t\n " })
        {
            await Assert.ThrowsAsync<ArgumentException>(() => acct.KnowledgeSearchAsync(new KnowledgeSearchRequest { Query = q, Stores = ["harbour-kayaks"] }));
        }
        await Assert.ThrowsAsync<ArgumentNullException>(() => acct.KnowledgeSearchAsync(null!));
        Assert.Empty(fs.Requests);
    }

    /// <summary>A served answer whose text is the same JSON as its structured content.</summary>
    private static string Served(JsonObject sc)
    {
        var text = sc.ToJsonString();
        var env = new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = 1,
            ["result"] = new JsonObject
            {
                ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }),
                ["structuredContent"] = JsonNode.Parse(text),
            },
        };
        return env.ToJsonString();
    }

    /// <summary>The search golden's envelope with a served answer that found nothing. The words are invented.</summary>
    private static string EmptyFind(bool emptyList)
    {
        var env = JsonNode.Parse(Testdata("hosted_knowledge_search_result.json"))!;
        var sc = new JsonObject
        {
            ["query"] = "boat shed opening hours on a holiday",
            ["note"] = "Nothing found. Try other words, or the terms the documents themselves would use.",
            ["metered"] = new JsonObject { ["cost_microcredits"] = 100000 },
        };
        if (emptyList)
        {
            sc["results"] = new JsonArray();
        }
        var text = sc.ToJsonString();
        env["result"]!["structuredContent"] = sc;
        env["result"]!["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text });
        return env.ToJsonString();
    }

    // Go's TestKnowledgeSearchEmptyFindIsServedAndCharged.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SearchEmptyFindIsServedAndCharged(bool emptyList)
    {
        using var fs = new FakeServer();
        fs.On(Mcp, FakeServer.Json(200, EmptyFind(emptyList)));
        using var c = fs.NewClient(CompanyKey);

        var res = await c.Account("a").KnowledgeSearchAsync(new KnowledgeSearchRequest { Query = "boat shed opening hours on a holiday" });
        Assert.NotNull(res.Results);
        Assert.Empty(res.Results);
        Assert.StartsWith("Nothing found.", res.Note, StringComparison.Ordinal);
        CheckKnowledgeFee(res.Metered);
    }

    // Go's TestKnowledgeReadDecodesEveryKind.
    [Theory]
    [InlineData("hosted_knowledge_read_passages_result.json", KnowledgeReadKind.Passages, """{"ref":"kp_kayak_single_hour","before":1,"after":1,"max_chars":2000}""")]
    [InlineData("hosted_knowledge_read_outline_result.json", KnowledgeReadKind.Outline, """{"store":"harbour-kayaks","document":"rentals/price-list.md"}""")]
    [InlineData("hosted_knowledge_read_page_result.json", KnowledgeReadKind.Page, """{"store":"harbour-kayaks","document":"rentals/price-list.md","page":1,"max_chars":500}""")]
    [InlineData("hosted_knowledge_read_documents_result.json", KnowledgeReadKind.Documents, """{"store":"harbour-kayaks"}""")]
    [InlineData("hosted_knowledge_read_stores_result.json", KnowledgeReadKind.Stores, "{}")]
    public async Task ReadDecodesEveryKind(string golden, string kind, string args)
    {
        var req = kind switch
        {
            KnowledgeReadKind.Passages => new KnowledgeReadRequest { Ref = "kp_kayak_single_hour", Before = 1, After = 1, MaxChars = 2000 },
            KnowledgeReadKind.Outline => new KnowledgeReadRequest { Store = "harbour-kayaks", Document = "rentals/price-list.md" },
            KnowledgeReadKind.Page => new KnowledgeReadRequest { Store = "harbour-kayaks", Document = "rentals/price-list.md", Page = 1, MaxChars = 500 },
            KnowledgeReadKind.Documents => new KnowledgeReadRequest { Store = "harbour-kayaks" },
            _ => new KnowledgeReadRequest(),
        };
        using var fs = new FakeServer();
        fs.On(Mcp, FakeServer.Json(200, Testdata(golden)));
        using var c = fs.NewClient(CompanyKey);

        var res = await c.Account("cust-4821").KnowledgeReadAsync(req);
        SameJson(args, SentArgs(fs, Account.KnowledgeReadTool, "cust-4821"));
        SameMembers(res, PlexonJsonContext.Default.KnowledgeReadResult, GoldenStructured(golden));
        CheckKnowledgeFee(res.Metered);
        Assert.Equal(kind, res.Kind);
    }

    // Go's TestKnowledgeCutAnswersKeepEveryMember. The goldens carry no cut answer, so these invented
    // ones hold the members only a cut answer has: a hit's truncated, and a read's truncated, total
    // and note.
    [Fact]
    public async Task CutAnswersKeepEveryMember()
    {
        static JsonObject Metered() => new() { ["cost_microcredits"] = 100000 };

        // search
        var sc = new JsonObject
        {
            ["query"] = "winter opening hours",
            ["results"] = new JsonArray(new JsonObject
            {
                ["ref"] = "kp_bakery_hours",
                ["store"] = "corner-bakery",
                ["document"] = "hours.md",
                ["path"] = new JsonArray("hours", "Winter"),
                ["text"] = "From November the bakery opens at seven.",
                ["score"] = 0.5,
                ["match"] = new JsonArray("winter", "opening"),
                ["truncated"] = true,
            }),
            ["metered"] = Metered(),
        };
        using (var fs = new FakeServer())
        {
            fs.On(Mcp, FakeServer.Json(200, Served(sc)));
            using var c = fs.NewClient(CompanyKey);
            var res = await c.Account("a").KnowledgeSearchAsync(new KnowledgeSearchRequest { Query = "winter opening hours" });
            SameMembers(res, PlexonJsonContext.Default.KnowledgeSearchResult, Parse(sc.ToJsonString()));
            Assert.True(res.Results[0].Truncated);
            Assert.Equal("", res.Results[0].Key);
        }

        // outline
        sc = new JsonObject
        {
            ["store"] = "corner-bakery",
            ["document"] = "breads.md",
            ["outline"] = new JsonArray(new JsonObject { ["path"] = new JsonArray("breads", "Rye"), ["ref"] = "kp_rye", ["chars"] = 90 }),
            ["pages"] = 4,
            ["total"] = 260,
            ["truncated"] = true,
            ["note"] = "The outline is long, so only its first 200 entries are shown. Read the document by page to see all of it.",
            ["metered"] = Metered(),
        };
        using (var fs = new FakeServer())
        {
            fs.On(Mcp, FakeServer.Json(200, Served(sc)));
            using var c = fs.NewClient(CompanyKey);
            var res = await c.Account("a").KnowledgeReadAsync(new KnowledgeReadRequest { Store = "corner-bakery", Document = "breads.md" });
            SameMembers(res, PlexonJsonContext.Default.KnowledgeReadResult, Parse(sc.ToJsonString()));
            Assert.Equal(KnowledgeReadKind.Outline, res.Kind);
            Assert.True(res.Truncated);
            Assert.Equal(260, res.Total);
        }

        // empty store
        sc = new JsonObject
        {
            ["store"] = "corner-bakery",
            ["documents"] = new JsonArray(),
            ["note"] = "This store has no documents that can be read, so there is nothing to search in it.",
            ["metered"] = Metered(),
        };
        using (var fs = new FakeServer())
        {
            fs.On(Mcp, FakeServer.Json(200, Served(sc)));
            using var c = fs.NewClient(CompanyKey);
            var res = await c.Account("a").KnowledgeReadAsync(new KnowledgeReadRequest { Store = "corner-bakery" });
            SameMembers(res, PlexonJsonContext.Default.KnowledgeReadResult, Parse(sc.ToJsonString()));
            Assert.Equal(KnowledgeReadKind.Documents, res.Kind);
            Assert.NotNull(res.Documents);
        }
    }

    // Go's TestKnowledgeReadPageTextIsDecoded.
    [Fact]
    public async Task ReadPageTextIsDecoded()
    {
        using var fs = new FakeServer();
        fs.On(Mcp, FakeServer.Json(200, Testdata("hosted_knowledge_read_page_result.json")));
        using var c = fs.NewClient(CompanyKey);

        var res = await c.Account("a").KnowledgeReadAsync(new KnowledgeReadRequest { Store = "harbour-kayaks", Document = "rentals/price-list.md", Page = 1 });
        Assert.StartsWith("price-list > Prices\n", res.Text, StringComparison.Ordinal);
        Assert.Equal(1, res.Page);
        Assert.Equal(1, res.Pages);
    }

    // Go's TestKnowledgeReadKindOfNothing.
    [Fact]
    public void ReadKindOfNothing()
    {
        Assert.Equal("", new KnowledgeReadResult().Kind);
        Assert.Equal("", new KnowledgeReadResult { Note = "x" }.Kind);
        // An outline also carries pages; only a page carries page.
        Assert.Equal(KnowledgeReadKind.Outline, new KnowledgeReadResult { Outline = [], Pages = 3 }.Kind);
        Assert.Equal(KnowledgeReadKind.Documents, new KnowledgeReadResult { Documents = [], Note = "This store has no documents that can be read, so there is nothing to search in it." }.Kind);
        Assert.Equal(KnowledgeReadKind.Page, new KnowledgeReadResult { Text = "price-list > Prices" }.Kind);
    }

    // Go's TestKnowledgeMeteredCreditsOnNil.
    [Fact]
    public void MeteredCreditsOnNull()
    {
        KnowledgeMetered? m = null;
        Assert.Equal(0m, m?.Credits ?? 0);
        Assert.Equal(0.15625m, new KnowledgeMetered { CostMicrocredits = 156250 }.Credits);
    }

    private static string RefusalBody(string sentence) => new JsonObject
    {
        ["jsonrpc"] = "2.0",
        ["id"] = 1,
        ["result"] = new JsonObject
        {
            ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = sentence }),
            ["isError"] = true,
        },
    }.ToJsonString();

    // Go's TestKnowledgeReadStaleRefIsAToolError.
    [Fact]
    public async Task ReadStaleRefIsAToolException()
    {
        using var fs = new FakeServer();
        fs.On(Mcp, FakeServer.Json(200, RefusalBody(KnowledgeStaleRef)));
        using var c = fs.NewClient(CompanyKey);

        var e = await Assert.ThrowsAsync<PlexonToolException>(() => c.Account("a").KnowledgeReadAsync(new KnowledgeReadRequest { Ref = "kp_gone" }));
        Assert.Equal(Account.KnowledgeReadTool, e.Tool);
        Assert.Equal(KnowledgeStaleRef, e.Message);
        Assert.Equal(200, e.Status);
        Assert.Equal("", e.Key);
    }

    // Go's TestKnowledgeSearchWithAUserKeyIsSentAndRefusedByTheTool.
    [Fact]
    public async Task SearchWithAUserKeyIsSentAndRefusedByTheTool()
    {
        using var fs = new FakeServer();
        fs.On(Mcp, FakeServer.Json(200, RefusalBody(KnowledgeNoCaller)));
        using var c = fs.NewClient(UserKey);

        var e = await Assert.ThrowsAsync<PlexonToolException>(() => c.Self().KnowledgeSearchAsync(new KnowledgeSearchRequest { Query = "kayak" }));
        Assert.Single(fs.Requests);
        SentArgs(fs, Account.KnowledgeSearchTool, null);
        Assert.Equal(Account.KnowledgeSearchTool, e.Tool);
        Assert.Equal(KnowledgeNoCaller, e.Message);
    }

    // Go's TestKnowledgeRefusalBeforeTheToolIsAnError.
    [Fact]
    public async Task RefusalBeforeTheToolIsAPlexonException()
    {
        using (var fs = new FakeServer())
        {
            fs.On(Mcp, FakeServer.Error(402, "credits_exhausted", "You have no credits left. Buy credits to continue."));
            using var c = fs.NewClient(CompanyKey);
            var e = await Assert.ThrowsAsync<PlexonException>(() => c.Account("a").KnowledgeSearchAsync(new KnowledgeSearchRequest { Query = "kayak" }));
            Assert.Equal(ErrorKey.CreditsExhausted, e.Key);
            Assert.Equal(402, e.Status);
        }
        using (var fs = new FakeServer())
        {
            // A user key on a plan other than pay as you go is refused before the tool.
            fs.On(Mcp, FakeServer.Error(403, "feature_not_included", "This tool is not part of your plan."));
            using var c = fs.NewClient(UserKey);
            var e = await Assert.ThrowsAsync<PlexonException>(() => c.Self().KnowledgeSearchAsync(new KnowledgeSearchRequest { Query = "kayak" }));
            Assert.Equal(ErrorKey.FeatureNotIncluded, e.Key);
            Assert.Equal(403, e.Status);
        }
        using (var fs = new FakeServer())
        {
            fs.On(Mcp, FakeServer.Json(429, """{"error":"rate_limited","message":"Too many calls. Try again in a few seconds.","code":429}""", "Retry-After: 5"));
            using var c = fs.NewClient(CompanyKey);
            var e = await Assert.ThrowsAsync<PlexonException>(() => c.Account("a").KnowledgeReadAsync(new KnowledgeReadRequest()));
            Assert.Equal(ErrorKey.RateLimited, e.Key);
            Assert.Equal(TimeSpan.FromSeconds(5), e.RetryAfter);
        }
    }

    // Go's TestKnowledgeAnswerWithNoStructuredContentIsADecodeError.
    [Theory]
    [InlineData(Account.KnowledgeSearchTool, "")]
    [InlineData(Account.KnowledgeReadTool, "")]
    [InlineData(Account.KnowledgeSearchTool, ""","structuredContent":null""")]
    [InlineData(Account.KnowledgeReadTool, ""","structuredContent":null""")]
    [InlineData(Account.KnowledgeSearchTool, ""","structuredContent":"kayak" """)]
    [InlineData(Account.KnowledgeReadTool, ""","structuredContent":"kayak" """)]
    [InlineData(Account.KnowledgeSearchTool, ""","structuredContent":[1,2]""")]
    [InlineData(Account.KnowledgeReadTool, ""","structuredContent":[1,2]""")]
    [InlineData(Account.KnowledgeSearchTool, ""","structuredContent":{"results":"none","passages":7}""")]
    [InlineData(Account.KnowledgeReadTool, ""","structuredContent":{"results":"none","passages":7}""")]
    public async Task AnswerWithNoStructuredContentIsADecodeError(string tool, string structured)
    {
        using var fs = new FakeServer();
        fs.On(Mcp, FakeServer.Json(200, """{"jsonrpc":"2.0","id":1,"result":{"content":[{"type":"text","text":"{}"}]""" + structured + "}}"));
        using var c = fs.NewClient(CompanyKey);
        var acct = c.Account("a");

        var e = await Record.ExceptionAsync(() => tool == Account.KnowledgeSearchTool
            ? (Task)acct.KnowledgeSearchAsync(new KnowledgeSearchRequest { Query = "kayak" })
            : acct.KnowledgeReadAsync(new KnowledgeReadRequest()));
        var je = Assert.IsType<JsonException>(e);
        Assert.Contains(tool, je.Message, StringComparison.Ordinal);
    }
}
