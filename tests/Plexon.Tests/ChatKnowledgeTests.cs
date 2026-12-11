using System.Buffers;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Plexon.Tests.Fake;
using static Plexon.Tests.ErrorTests;

namespace Plexon.Tests;

/// <summary>
/// Go's chat_knowledge_test.go, one test for one, with its three goldens copied byte for byte from
/// plexon-go's testdata: the <c>knowledge</c> field of the chat call, sent, decoded and streamed.
/// </summary>
public class ChatKnowledgeTests
{
    private const string Route = "POST /api/v1/chat";

    private const string KnowledgeAnswer = "Yes. On Saturday the club opens at 9:00 and closes at 14:00 (opening-hours.md).";

    /// <summary>What the response and stream goldens carry.</summary>
    private static readonly KnowledgeUsage WantKnowledge = new()
    {
        Served = true,
        Passages =
        [
            new KnowledgeUsagePassage { Ref = "kp_3q8XvT2mLr9a", Store = "harbour-kayaks", Document = "rentals/opening-hours.md", Path = ["Opening hours", "Saturday"], Chars = 412 },
            new KnowledgeUsagePassage { Ref = "kp_7HnB0cWd4pYe", Store = "kayak-club-handbook", Document = "handbook/holidays.md", Path = ["Public holidays"], Chars = 268 },
        ],
        Chars = 680,
    };

    private static ChatRequest Asking(KnowledgeAsk? ask) => new() { Messages = [Message.UserText("x")], Knowledge = ask };

    /// <summary>Reads a file of testdata as it is.</summary>
    private static string Testdata(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "testdata", name));

    /// <summary>The SSE transcript of a golden as the lines a fake stream writes: every line that is not blank, in order.</summary>
    private static string[] StreamLines(string name) =>
        [.. Testdata(name).Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Length > 0)];

    private static JsonElement Json(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }

    /// <summary>A JSON text with the white space between its tokens taken out, as Go's json.Compact does.</summary>
    private static string Compact(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var buffer = new ArrayBufferWriter<byte>();
        using (var w = new Utf8JsonWriter(buffer, new JsonWriterOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            doc.WriteTo(w);
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    /// <summary>
    /// Fails unless the two usages hold the same members. A record compares its lists by reference,
    /// so this walks them.
    /// </summary>
    private static void AssertKnowledge(KnowledgeUsage want, KnowledgeUsage? got)
    {
        Assert.NotNull(got);
        Assert.Equal(want.Served, got.Served);
        Assert.Equal(want.Chars, got.Chars);
        Assert.Equal(want.Reason, got.Reason);
        Assert.NotNull(got.Passages);
        Assert.Equal(want.Passages.Count, got.Passages.Count);
        for (var i = 0; i < want.Passages.Count; i++)
        {
            var (w, g) = (want.Passages[i], got.Passages[i]);
            Assert.Equal(w.Ref, g.Ref);
            Assert.Equal(w.Store, g.Store);
            Assert.Equal(w.Document, g.Document);
            Assert.Equal(w.Path, g.Path);
            Assert.Equal(w.Chars, g.Chars);
        }
    }

    /// <summary>
    /// Fails unless neither the passages nor a passage's path take an edit. Go hands out copies a
    /// caller may edit; C# hands out read-only ones, so an edit cannot even be tried.
    /// </summary>
    private static void AssertCannotEdit(KnowledgeUsage k)
    {
        Assert.Throws<NotSupportedException>(() => ((IList<KnowledgeUsagePassage>)k.Passages)[0] = k.Passages[0] with { Ref = "edited" });
        Assert.Throws<NotSupportedException>(() => ((IList<string>)k.Passages[0].Path)[0] = "edited");
    }

    /// <summary>Fails unless every property of the type is read-only or init-only.</summary>
    private static void AssertImmutable(Type t)
    {
        foreach (var p in t.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            var set = p.SetMethod;
            Assert.True(set is null || !set.IsPublic || set.ReturnParameter.GetRequiredCustomModifiers().Contains(typeof(IsExternalInit)),
                $"{t.Name}.{p.Name} has a public setter");
        }
    }

    private static async Task<List<ChatEvent>> All(ChatStream s)
    {
        var events = new List<ChatEvent>();
        await foreach (var ev in s)
        {
            events.Add(ev);
        }
        return events;
    }

    // Go's TestChatKnowledgeRequestMatchesTheGolden: the body for an ask beside tools and a response
    // format with the format delivery, knowledge after mcp_tools, response_format last.
    [Fact]
    public async Task ChatKnowledge_RequestMatchesTheGolden()
    {
        using var fs = new FakeServer();
        fs.On(Route, FakeServer.Json(200, """{"success":true,"response":"{\"open\":true}"}"""));
        using var c = fs.NewClient(CompanyKey);
        await c.Account("a").ChatAsync(new ChatRequest
        {
            Messages = [Message.UserText("Is the club open on Saturday morning?")],
            SessionId = "visitor-7f3a",
            Tools =
            [
                new Tool
                {
                    Name = "book_kayak",
                    Description = "Books a kayak at the club for one day.",
                    InputSchema = Json("""{"type":"object","properties":{"day":{"type":"string"}},"required":["day"]}"""),
                },
            ],
            Knowledge = new KnowledgeAsk
            {
                Stores = ["harbour-kayaks", "kayak-club-handbook"],
                Query = "Saturday opening hours",
                MaxResults = 6,
                MaxChars = 6000,
            },
            ResponseFormat = ResponseFormat.JsonSchema("answer", Json("""{"type":"object","properties":{"open":{"type":"boolean"},"hours":{"type":"string"}},"required":["open"]}"""), delivery: Delivery.Format),
        });
        Assert.Equal(Compact(Testdata("chat_knowledge_request.json")), fs.Last().BodyText);
    }

    // Go's TestChatSendsKnowledgeOnlyWhenAsked.
    [Fact]
    public async Task ChatKnowledge_SentOnlyWhenAsked()
    {
        using var fs = new FakeServer();
        fs.On(Route, FakeServer.Json(200, """{"success":true,"response":"Hi"}"""));
        using var c = fs.NewClient(CompanyKey);
        var acct = c.Account("a");
        (string Name, KnowledgeAsk? Ask, string? Want)[] cases =
        [
            ("null asks for nothing", null, null),
            ("empty asks for every store", new KnowledgeAsk(), "{}"),
            ("stores only", new KnowledgeAsk { Stores = ["harbour-kayaks"] }, """{"stores":["harbour-kayaks"]}"""),
            // Blank names go out as given: the server refuses them, rather than the library turning
            // "this store" into "every store".
            ("an empty name sent as given", new KnowledgeAsk { Stores = [""] }, """{"stores":[""]}"""),
            ("a blank name sent as given", new KnowledgeAsk { Stores = [" ", "a"] }, """{"stores":[" ","a"]}"""),
            // A null name goes out as an empty one, which the server refuses the same way.
            ("a null name sent as empty", new KnowledgeAsk { Stores = [null!, "a"] }, """{"stores":["","a"]}"""),
            ("an empty list", new KnowledgeAsk { Stores = [] }, "{}"),
            ("query only", new KnowledgeAsk { Query = "Saturday hours" }, """{"query":"Saturday hours"}"""),
            ("all four", new KnowledgeAsk { Stores = ["s"], Query = "q", MaxResults = 3, MaxChars = 900 }, """{"stores":["s"],"query":"q","max_results":3,"max_chars":900}"""),
            // The server's refusal is the contract, not the client's.
            ("out of range sent as given", new KnowledgeAsk { MaxResults = 99, MaxChars = 10 }, """{"max_results":99,"max_chars":10}"""),
            ("negative sent as given", new KnowledgeAsk { MaxResults = -1, MaxChars = -5 }, """{"max_results":-1,"max_chars":-5}"""),
        ];
        foreach (var (name, given, want) in cases)
        {
            // The caller's list is a List the test keeps, to see that the call left it as it was.
            var stores = given?.Stores is { } s ? new List<string>(s) : null;
            var before = stores?.ToArray();
            var ask = given is not null && stores is not null ? given with { Stores = stores } : given;
            await acct.ChatAsync(Asking(ask));
            using var body = JsonDocument.Parse(fs.Last().BodyText);
            var has = body.RootElement.TryGetProperty("knowledge", out var got);
            if (want is null)
            {
                Assert.False(has, $"{name}: sent knowledge {(has ? got.GetRawText() : "")}, want no key");
            }
            else
            {
                Assert.True(has, $"{name}: sent no knowledge, want {want}");
                Assert.Equal(want, got.GetRawText());
            }
            if (before is not null)
            {
                Assert.Equal(before, stores!); // the caller's list is left as it was
            }
        }
    }

    // Go's TestChatKnowledgeKeyOrder: knowledge right after web_tools and before response_format,
    // which stays the last key. The server refuses the two together; the library sends what it is
    // given.
    [Fact]
    public async Task ChatKnowledge_KeyOrder()
    {
        const string schema = """{"type":"object","properties":{"ok":{"type":"boolean"}},"required":["ok"]}""";
        using var fs = new FakeServer();
        fs.On(Route, FakeServer.Json(200, """{"success":true,"response":"{\"ok\":true}"}"""));
        using var c = fs.NewClient(CompanyKey);
        foreach (var stream in new[] { false, true })
        {
            var req = new ChatRequest
            {
                Messages = [Message.UserText("x")],
                Examples = [new Example { Input = "i", Output = "o" }],
                WebTools = new WebTools { Search = true },
                Knowledge = new KnowledgeAsk { Stores = ["harbour-kayaks"] },
                ResponseFormat = ResponseFormat.JsonSchema("answer", Json(schema)),
            };
            var streamKey = "";
            if (stream)
            {
                streamKey = "\"stream\":true,";
                await using var s = await c.Account("a").ChatStreamAsync(req);
            }
            else
            {
                await c.Account("a").ChatAsync(req);
            }
            var want = """{"flags":{"mode":"ask"},"messages":[{"role":"user","content":"x"}],"provider":{"name":"plexon","model":"plexon-1.0"},""" + streamKey +
                "\"" + """examples":[{"input":"i","output":"o"}],"web_tools":{"search":true},"knowledge":{"stores":["harbour-kayaks"]},"response_format":{"type":"json_schema","json_schema":{"name":"answer","schema":""" + schema + ""","strict":true}}}""";
            Assert.Equal(want, fs.Last().BodyText);
        }
    }

    // Go's TestChatDecodesKnowledge: the response golden, member by member.
    [Fact]
    public async Task ChatKnowledge_DecodesTheResponse()
    {
        using var fs = new FakeServer();
        fs.On(Route, FakeServer.Json(200, Testdata("chat_knowledge_response.json")));
        using var c = fs.NewClient(CompanyKey);
        var resp = await c.Account("a").ChatAsync(Asking(new KnowledgeAsk()));
        AssertKnowledge(WantKnowledge, resp.Knowledge);
        Assert.Null(resp.Knowledge!.Reason);
        Assert.Equal(KnowledgeAnswer, resp.Response);
        Assert.Equal(531280, resp.Metered!.CostMicrocredits);
    }

    // Go's TestChatStreamWholeBodyDeliversKnowledge: a stream answered as one body still delivers the
    // knowledge event first.
    [Fact]
    public async Task ChatKnowledge_WholeBodyStreamDeliversItFirst()
    {
        using var fs = new FakeServer();
        fs.On(Route, FakeServer.Json(200, Testdata("chat_knowledge_response.json")));
        using var c = fs.NewClient(CompanyKey);
        await using var s = await c.Account("a").ChatStreamAsync(Asking(new KnowledgeAsk()));
        var events = await All(s);
        Assert.NotEmpty(events);
        Assert.Equal(ChatEventType.Knowledge, events[0].Type);
        Assert.Single(events, e => e.Type == ChatEventType.Knowledge);
        AssertKnowledge(WantKnowledge, events[0].Knowledge);
        AssertCannotEdit(events[0].Knowledge!);
        var resp = s.GetResponse();
        AssertKnowledge(WantKnowledge, resp.Knowledge);
        AssertCannotEdit(resp.Knowledge!);
    }

    // Go's TestChatWithoutKnowledgeHasNone.
    [Fact]
    public async Task ChatKnowledge_NoAskNoField()
    {
        using var fs = new FakeServer();
        fs.On(Route, FakeServer.Json(200, """{"success":true,"response":"Hi"}"""));
        using var c = fs.NewClient(CompanyKey);
        var resp = await c.Account("a").ChatAsync(Asking(null));
        Assert.Null(resp.Knowledge);
    }

    // Go's TestChatStreamDeliversKnowledgeFirst: the stream golden, its order, and copies a caller
    // cannot edit.
    [Fact]
    public async Task ChatKnowledge_StreamDeliversItFirst()
    {
        using var fs = new FakeServer();
        fs.On(Route, FakeServer.Stream(StreamLines("chat_knowledge_stream.txt")));
        using var c = fs.NewClient(CompanyKey);
        var s = await c.Account("a").ChatStreamAsync(Asking(new KnowledgeAsk()));
        var events = new List<ChatEvent>();
        while (await s.MoveNextAsync(CancellationToken.None))
        {
            events.Add(s.Current);
        }
        Assert.Equal([ChatEventType.Knowledge, ChatEventType.Content, ChatEventType.Content, ChatEventType.Usage, ChatEventType.Metered], events.Select(e => e.Type));
        var first = events[0].Knowledge!;
        AssertKnowledge(WantKnowledge, first);
        AssertCannotEdit(first);
        var resp = await s.CollectAsync();
        AssertKnowledge(WantKnowledge, resp.Knowledge);
        AssertCannotEdit(resp.Knowledge!);
        Assert.Equal(KnowledgeAnswer, resp.Response);
        AssertKnowledge(WantKnowledge, s.GetResponse().Knowledge);
        AssertImmutable(typeof(KnowledgeUsage));
        AssertImmutable(typeof(KnowledgeUsagePassage));
    }

    // Go's TestChatStreamKnowledgeOnce: the server sends the usage once per call. A second frame,
    // should one ever come, is not delivered and does not replace the first.
    [Fact]
    public async Task ChatKnowledge_StreamDeliversItOnce()
    {
        using var fs = new FakeServer();
        fs.On(Route, FakeServer.Stream(
            """data:{"type":"knowledge","knowledge":{"served":true,"passages":[],"chars":0}}""",
            """data:{"type":"content","content":"Hi"}""",
            """data:{"type":"knowledge","knowledge":{"served":false,"passages":[],"chars":0,"reason":"busy"}}""",
            "data:[DONE]"));
        using var c = fs.NewClient(CompanyKey);
        await using var s = await c.Account("a").ChatStreamAsync(Asking(new KnowledgeAsk()));
        var events = await All(s);
        Assert.Single(events, e => e.Type == ChatEventType.Knowledge);
        var k = s.GetResponse().Knowledge;
        Assert.NotNull(k);
        Assert.True(k.Served);
        Assert.Null(k.Reason);
    }

    // Go's TestChatStreamCutKeepsKnowledge.
    [Fact]
    public async Task ChatKnowledge_CutStreamKeepsIt()
    {
        using var fs = new FakeServer();
        fs.On(Route, FakeServer.Stream(StreamLines("chat_knowledge_stream.txt")[..3])); // keep-alive, knowledge, first content: no [DONE]
        using var c = fs.NewClient(CompanyKey);
        var s = await c.Account("a").ChatStreamAsync(Asking(new KnowledgeAsk()));
        await Assert.ThrowsAsync<PlexonStreamCutException>(() => s.CollectAsync());
        AssertKnowledge(WantKnowledge, s.GetResponse().Knowledge);
    }

    // Go's TestChatKnowledgeNotServed: each reason, and an unknown one, plain and streamed.
    [Theory]
    [InlineData(KnowledgeReason.Unavailable, "unavailable")]
    [InlineData(KnowledgeReason.Busy, "busy")]
    [InlineData(KnowledgeReason.NoQuery, "no_query")]
    [InlineData("overloaded", "overloaded")] // an unknown reason is still delivered
    public async Task ChatKnowledge_NotServed(string reason, string wire)
    {
        Assert.Equal(wire, reason);
        var usage = $$"""{"served":false,"passages":[],"chars":0,"reason":"{{wire}}"}""";
        var want = new KnowledgeUsage { Served = false, Passages = [], Reason = reason };

        using (var fs = new FakeServer())
        {
            fs.On(Route, FakeServer.Json(200, """{"success":true,"response":"Hi","knowledge":""" + usage + "}"));
            using var c = fs.NewClient(CompanyKey);
            var resp = await c.Account("a").ChatAsync(Asking(new KnowledgeAsk()));
            AssertKnowledge(want, resp.Knowledge);
        }
        using (var fs = new FakeServer())
        {
            fs.On(Route, FakeServer.Stream("""data:{"type":"knowledge","knowledge":""" + usage + "}", """data:{"type":"content","content":"Hi"}""", "data:[DONE]"));
            using var c = fs.NewClient(CompanyKey);
            var s = await c.Account("a").ChatStreamAsync(Asking(new KnowledgeAsk()));
            var got = await s.CollectAsync();
            AssertKnowledge(want, got.Knowledge);
        }
    }

    // Go's TestChatKnowledgeServedEmpty: a search that ran and found nothing is served, with an
    // empty list.
    [Fact]
    public async Task ChatKnowledge_ServedEmpty()
    {
        using var fs = new FakeServer();
        fs.On(Route, FakeServer.Json(200, """{"success":true,"response":"Hi","knowledge":{"served":true,"passages":[],"chars":0}}"""));
        using var c = fs.NewClient(CompanyKey);
        var resp = await c.Account("a").ChatAsync(Asking(new KnowledgeAsk()));
        var k = resp.Knowledge;
        Assert.NotNull(k);
        Assert.True(k.Served);
        Assert.NotNull(k.Passages);
        Assert.Empty(k.Passages);
        Assert.Equal(0, k.Chars);
        Assert.Null(k.Reason);
    }

    // Go's TestChatKnowledgeRefusalsCarryTheirKeys: the server's ten sentences arrive as the
    // validation error a caller already handles, and the 404 as KnowledgeStoreNotFound, on a plain
    // call and on a stream.
    [Theory]
    [InlineData(400, ErrorKey.ValidationError, "knowledge cannot be used in summarizer mode. Leave knowledge out of a summary call.")]
    [InlineData(400, ErrorKey.ValidationError, "knowledge cannot be used together with web_tools. Send one or the other.")]
    [InlineData(400, ErrorKey.ValidationError, "knowledge needs a user message to search for. Send the question as a user message.")]
    [InlineData(400, ErrorKey.ValidationError, "knowledge reads a company's stores, so it needs a company key. Leave knowledge out of a call made with a user key.")]
    [InlineData(400, ErrorKey.ValidationError, "knowledge.stores takes at most 16 stores.")]
    [InlineData(400, ErrorKey.ValidationError, "knowledge.stores holds an empty name. Name each store by its id, slug or alias, or leave stores out to search every store of the company.")]
    [InlineData(400, ErrorKey.ValidationError, "knowledge.max_results must be 1 to 20.")]
    [InlineData(400, ErrorKey.ValidationError, "knowledge.max_chars must be 500 to 20000.")]
    [InlineData(400, ErrorKey.ValidationError, "knowledge cannot be used on a call that makes a picture. Leave knowledge out.")]
    [InlineData(400, ErrorKey.ValidationError, "That is too many stores for one search. One search takes at most 16 stores, and fewer when they are large. Name fewer in knowledge.stores; leaving stores out searches every store of the company.")]
    [InlineData(404, ErrorKey.KnowledgeStoreNotFound, "That knowledge store does not exist.")]
    public async Task ChatKnowledge_RefusalsCarryTheirKeys(int status, string key, string message)
    {
        using var fs = new FakeServer();
        fs.On(Route, FakeServer.Error(status, key, message));
        using var c = fs.NewClient(CompanyKey);
        var req = Asking(new KnowledgeAsk { Stores = ["billing"] });
        Func<Task>[] calls =
        [
            () => c.Account("a").ChatAsync(req),
            async () => await (await c.Account("a").ChatStreamAsync(req)).DisposeAsync(),
        ];
        foreach (var call in calls)
        {
            var e = await Assert.ThrowsAsync<PlexonException>(call);
            Assert.Equal(key, e.Key);
            Assert.Equal(status, e.Status);
            Assert.Equal(message, e.Message);
            Assert.False(e.InStream);
            Assert.False(e.Retryable);
        }
    }
}
