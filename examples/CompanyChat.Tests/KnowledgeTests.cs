using System.Text.Json;
using Plexon;
using static CompanyChat.Tests.Wire;

namespace CompanyChat.Tests;

/// <summary>The knowledge store: the part of the Go example's main_test.go that tests --knowledge.</summary>
public sealed class KnowledgeTests
{
    /// <summary>
    /// The store --knowledge names in these tests. Its slug is the one the library's recorded
    /// knowledge answers carry.
    /// </summary>
    private static readonly DeskStore Kayaks = new("6f1c2a8e-3b4d-4e5f-8a9b-0c1d2e3f4a5b", "harbour-kayaks", "Harbour Kayaks handbook");

    private const string KnowledgeSearchTool = Account.KnowledgeSearchTool;
    private const string KnowledgeReadTool = Account.KnowledgeReadTool;

    /// <summary>
    /// A tools/list that holds more than this help desk ever offers: a medical tool, the OCR, the
    /// knowledge pair, the food lookup and the web pair, in the order Plexon lists them.
    /// </summary>
    private const string EveryTool = """{"jsonrpc":"2.0","id":1,"result":{"ttlMs":3600000,"cacheScope":"public","tools":[""" +
        """{"name":"medical_search_drugs","description":"Drugs.","inputSchema":{"type":"object"}},""" +
        """{"name":"plexon_knowledge_read","description":"Read.","inputSchema":{"type":"object"}},""" +
        """{"name":"plexon_knowledge_search","description":"Search.","inputSchema":{"type":"object"}},""" +
        """{"name":"plexon_nutrition","description":"Foods.","inputSchema":{"type":"object"}},""" +
        """{"name":"plexon_ocr","description":"Text in a file.","inputSchema":{"type":"object"}},""" +
        """{"name":"plexon_read_url","description":"Pages.","inputSchema":{"type":"object"}},""" +
        """{"name":"plexon_web_search","description":"The web.","inputSchema":{"type":"object"}}]}}""";

    /// <summary>
    /// The shop with the flags given, in front of a Plexon that lists <see cref="EveryTool"/> and
    /// answers each tool call by its name. A name in <paramref name="calls"/> replaces that tool's
    /// recorded answer.
    /// </summary>
    private static TestShop SetupKnowledge(bool web, DeskStore? store, Dictionary<string, Script>? calls = null)
    {
        var answers = new Dictionary<string, Script>
        {
            ["plexon_nutrition"] = FakePlexon.Json(200, NutritionAnswer),
            [SearchTool] = FakePlexon.Json(200, Golden("hosted_web_search_result.json")),
            [ReadTool] = FakePlexon.Json(200, Golden("hosted_read_url_result.json")),
            [KnowledgeSearchTool] = FakePlexon.Json(200, Golden("hosted_knowledge_search_result.json")),
            [KnowledgeReadTool] = FakePlexon.Json(200, Golden("hosted_knowledge_read_passages_result.json")),
        };
        foreach (var (k, v) in calls ?? [])
        {
            answers[k] = v;
        }
        var list = FakePlexon.Json(200, EveryTool);
        var shop = new TestShop(web, store: store);
        shop.Fake.On("POST /api/v1/mcp", (r, ct) =>
        {
            if (r.Header("Mcp-Method") == "tools/list")
            {
                return list(r, ct);
            }
            var name = r.Header("Mcp-Name") ?? "";
            Assert.True(answers.TryGetValue(name, out var h), $"a call to an unknown tool \"{name}\"");
            return h(r, ct);
        });
        return shop;
    }

    /// <summary>A served knowledge tool answer that holds <paramref name="result"/>, as the tool route sends one: the JSON as text and as structured content.</summary>
    private static string ServedAnswer(object result)
    {
        var b = JsonSerializer.Serialize(result);
        using var doc = JsonDocument.Parse(b);
        return JsonSerializer.Serialize(new
        {
            jsonrpc = "2.0",
            id = 2,
            result = new { content = new[] { new { type = "text", text = b } }, structuredContent = doc.RootElement },
        });
    }

    /// <summary>A knowledge tool's refusal: one sentence, isError, nothing else.</summary>
    private static string Refusal(string sentence) =>
        """{"jsonrpc":"2.0","id":2,"result":{"content":[{"type":"text","text":""" + JsonSerializer.Serialize(sentence) + """}],"isError":true}}""";

    /// <summary>The arguments a tool call sent to Plexon.</summary>
    private static JsonElement ToolArgs(RecordedRequest r) => r.Json().GetProperty("params").GetProperty("arguments");

    /// <summary>The tool message the model read in the second chat call.</summary>
    private static string ToolMessage(FakePlexon fs)
    {
        var chats = ChatRequests(fs);
        Assert.True(chats.Count >= 2, $"{chats.Count} chat calls");
        var tool = Messages(chats[1])[^1];
        Assert.True(Str(tool, "role") == "tool", "the last message of the second call is " + tool.GetRawText());
        return Str(tool, "content") ?? "";
    }

    private static string Text(string data) => """data:{"type":"content","content":""" + JsonSerializer.Serialize(data) + "}";

    [Fact]
    public void TestTheKnowledgeFlagPicksOneStore()
    {
        var k = JsonSerializer.Deserialize<Knowledge>(Golden("knowledge_stores_list.json"))!;
        var handbook = new DeskStore("6f1c2a8e-3b4d-4e5f-8a9b-0c1d2e3f4a5b", "kayak-club-handbook", "Kayak Club Handbook");
        var guides = new DeskStore("7a2d3b9f-4c5e-4f60-9bac-1d2e3f4a5b6c", "paddling-guides", "Paddling guides");
        foreach (var (value, want) in new[]
        {
            ("6f1c2a8e-3b4d-4e5f-8a9b-0c1d2e3f4a5b", handbook),
            ("7A2D3B9F-4C5E-4F60-9BAC-1D2E3F4A5B6C", guides),
            ("kayak-club-handbook", handbook),
            ("handbook", handbook),
            ("vs_kayak42", guides),
        })
        {
            var got = KnowledgeDesk.PickStore(k.Stores, value, out var error);
            Assert.True(got == want && error == "", $"{value}: got {got}, \"{error}\"; want {want}");
        }
        foreach (var (stores, want) in new[]
        {
            (2, "The company has no knowledge store whose id, slug or alias is \"kayaks\". It has 2 knowledge stores."),
            (1, "The company has no knowledge store whose id, slug or alias is \"kayaks\". It has 1 knowledge store."),
            (0, "The company has no knowledge store whose id, slug or alias is \"kayaks\". It has none."),
        })
        {
            var got = KnowledgeDesk.PickStore([.. k.Stores.Take(stores)], "kayaks", out var error);
            Assert.True(got is null && error == want, $"{stores} stores: got {got}, \"{error}\"; want \"{want}\"");
        }
        // A slug and an alias are matched as they are written; only an id ignores case.
        Assert.Null(KnowledgeDesk.PickStore(k.Stores, "Handbook", out _));
    }

    // The flag wins over its variable, and an empty flag switches the store off.
    [Fact]
    public void TestTheKnowledgeFlagWinsOverItsVariable()
    {
        string? Env(string name) => name == "PLEXON_KNOWLEDGE_STORE" ? "from-the-variable" : null;
        foreach (var (args, want) in new (string[], string)[]
        {
            ([], "from-the-variable"),
            (["--knowledge", "handbook"], "handbook"),
            (["-knowledge=handbook"], "handbook"),
            (["--knowledge="], ""),
        })
        {
            var (settings, exit) = Settings.Parse(args, Env, TextWriter.Null);
            Assert.True(settings is not null && exit == 0, string.Join(" ", args));
            Assert.Equal(want, settings.Knowledge);
        }
        var (none, code) = Settings.Parse(["--knowledge"], _ => null, TextWriter.Null);
        Assert.True(none is null && code == 2, "a flag with no value was taken");
    }

    // The program reads the company's stores once, at startup. A store it cannot find, or a list it
    // cannot read, ends it with one sentence.
    [Fact]
    public async Task TestTheProgramFindsTheStoreOnceAtStartup()
    {
        using (var fs = new FakePlexon())
        {
            fs.On("GET /auth/company/payg/knowledge/stores", FakePlexon.Json(200, Golden("knowledge_stores_list.json")));
            using var client = fs.NewClient(TestShop.TestKey);
            var (store, error) = await KnowledgeDesk.FindStoreAsync(client, "handbook");
            Assert.True(store == new DeskStore("6f1c2a8e-3b4d-4e5f-8a9b-0c1d2e3f4a5b", "kayak-club-handbook", "Kayak Club Handbook") && error == "", $"{store} \"{error}\"");
            (store, error) = await KnowledgeDesk.FindStoreAsync(client, "kayaks");
            Assert.True(store is null && error == "The company has no knowledge store whose id, slug or alias is \"kayaks\". It has 2 knowledge stores.", error);
            Assert.Equal(2, fs.Requests.Count);
        }
        using (var fs = new FakePlexon())
        {
            fs.On("GET /auth/company/payg/knowledge/stores", FakePlexon.Error(401, "invalid_key", "The key was not found."));
            using var client = fs.NewClient(TestShop.TestKey);
            var (store, error) = await KnowledgeDesk.FindStoreAsync(client, "handbook");
            Assert.Null(store);
            Assert.StartsWith("The company's knowledge stores could not be read: ", error, StringComparison.Ordinal);
            Assert.True(error.Length > "The company's knowledge stores could not be read: ".Length, error);
        }
    }

    // Whatever Plexon lists, a turn offers the food lookup, the web pair with --web and the
    // knowledge pair with --knowledge, and nothing else.
    [Theory]
    [InlineData("no flags", false, false, new[] { "plexon_nutrition" })]
    [InlineData("web", true, false, new[] { "plexon_nutrition", ReadTool, SearchTool })]
    [InlineData("knowledge", false, true, new[] { KnowledgeReadTool, KnowledgeSearchTool, "plexon_nutrition" })]
    [InlineData("both flags", true, true, new[] { KnowledgeReadTool, KnowledgeSearchTool, "plexon_nutrition", ReadTool, SearchTool })]
    public void TestTheToolsOfferedAreAFixedList(string name, bool web, bool knowledge, string[] want)
    {
        using var shop = SetupKnowledge(web, knowledge ? Kayaks : null);
        var fs = shop.Fake;
        fs.On("POST /api/v1/chat", FakePlexon.Stream("""data:{"type":"content","content":"Hello."}""", "data:[DONE]"));
        shop.NewVisitor().Say("Hi");
        Assert.True(want.SequenceEqual(ToolNames(fs.Last())), $"{name}: the call offered {string.Join(", ", ToolNames(fs.Last()))}");
    }

    // With --knowledge the role names the store by its name and widens "only the shop facts"; the
    // last round sends it unchanged. Without the flag the role is the one it always was, though
    // Plexon lists the knowledge tools.
    [Theory]
    [InlineData("knowledge", false, true, TestRoles.Knowledge)]
    [InlineData("knowledge and web", true, true, TestRoles.KnowledgeWeb)]
    [InlineData("no flags", false, false, TestRoles.Todays)]
    [InlineData("web", true, false, TestRoles.AllTools)]
    public void TestTheKnowledgeRole(string name, bool web, bool knowledge, string want)
    {
        using var shop = SetupKnowledge(web, knowledge ? Kayaks : null, new() { ["plexon_nutrition"] = FakePlexon.Error(429, "rate_limited", "Too many calls.", "Retry-After: 1") });
        var fs = shop.Fake;
        fs.On("POST /api/v1/chat", FakePlexon.Stream("""data:{"type":"tool_call","tool_id":"call_1","name":"plexon_nutrition","args":"{}"}""", "data:[DONE]"));
        shop.NewVisitor().Say("Calories?");
        var chats = ChatRequests(fs);
        var max = CompanyChat.Shop.MaxToolRounds;
        Assert.Equal(max + 1, chats.Count);
        Assert.True(want == Role(chats[0]), $"{name}: the role:\n{Role(chats[0])}\nwant:\n{want}");
        Assert.Equal(want, Role(chats[max]));
        if (!knowledge)
        {
            foreach (var s in new[] { "knowledge", "documents", "Harbour" })
            {
                Assert.DoesNotContain(s, Role(chats[0]), StringComparison.Ordinal);
            }
        }
    }

    // The store is fixed by the flag. Whatever stores the model names, the search Plexon receives
    // names the one store, by its id.
    [Theory]
    [InlineData("another store", """{"query":"single kayak price","stores":["paddling-guides"]}""")]
    [InlineData("several", """{"query":"single kayak price","stores":["paddling-guides","harbour-kayaks","handbook"]}""")]
    [InlineData("none", """{"query":"single kayak price","queries":["kayak hire"]}""")]
    // Valid JSON that does not fit the typed request: stores is overwritten, so it is dropped before
    // the decode.
    [InlineData("a word for stores", """{"query":"single kayak price","stores":"handbook"}""")]
    [InlineData("stores as null", """{"query":"single kayak price","stores":null}""")]
    public void TestAKnowledgeSearchReadsOnlyTheFlagsStore(string name, string args)
    {
        using var shop = SetupKnowledge(false, Kayaks);
        var fs = shop.Fake;
        fs.On("POST /api/v1/chat",
            FakePlexon.Stream(ToolCallFrame("call_1", KnowledgeSearchTool, args), "data:[DONE]"),
            FakePlexon.Stream(Text("18 euros an hour."), "data:[DONE]"));
        shop.NewVisitor().Say("How much is a kayak?");
        var calls = ToolCalls(fs);
        Assert.True(calls.Count == 1 && calls[0].Header("Mcp-Name") == KnowledgeSearchTool, $"{name}: {calls.Count} tool calls");
        var got = ToolArgs(calls[0]);
        Assert.True(got.GetProperty("stores").GetRawText() == "[\"" + Kayaks.Id + "\"]" && Str(got, "query") == "single kayak price", $"{name}: the search sent {got.GetRawText()}");
    }

    // A read is fenced to the store too: a read with no ref is sent with the store's id, so it can
    // never list the company's stores; a ref goes as the model wrote it. Each read gets a sentence
    // that names the store.
    [Theory]
    [InlineData("no arguments", "", """{"store":"6f1c2a8e-3b4d-4e5f-8a9b-0c1d2e3f4a5b"}""", "Listing the documents in Harbour Kayaks handbook")]
    [InlineData("empty", "{}", """{"store":"6f1c2a8e-3b4d-4e5f-8a9b-0c1d2e3f4a5b"}""", "Listing the documents in Harbour Kayaks handbook")]
    [InlineData("another list", """{"store":"paddling-guides","page":2}""", """{"store":"6f1c2a8e-3b4d-4e5f-8a9b-0c1d2e3f4a5b","page":2}""", "Listing the documents in Harbour Kayaks handbook")]
    [InlineData("a document", """{"store":"paddling-guides","document":"rentals/price-list.md"}""", """{"store":"6f1c2a8e-3b4d-4e5f-8a9b-0c1d2e3f4a5b","document":"rentals/price-list.md"}""", "Reading rentals/price-list.md in Harbour Kayaks handbook")]
    [InlineData("a ref", """{"ref":"kp_kayak_single_hour","before":1,"after":3}""", """{"ref":"kp_kayak_single_hour","before":1,"after":3}""", "Reading more of Harbour Kayaks handbook")]
    [InlineData("a document only", """{"document":"rentals/price-list.md"}""", """{"store":"6f1c2a8e-3b4d-4e5f-8a9b-0c1d2e3f4a5b","document":"rentals/price-list.md"}""", "Reading rentals/price-list.md in Harbour Kayaks handbook")]
    [InlineData("a page only", """{"page":2}""", """{"store":"6f1c2a8e-3b4d-4e5f-8a9b-0c1d2e3f4a5b","page":2}""", "Listing the documents in Harbour Kayaks handbook")]
    // A blank ref is no ref: the server trims it, and a read with no arguments lists the company's
    // stores.
    [InlineData("a blank ref", "{\"ref\":\" \\t\"}", """{"store":"6f1c2a8e-3b4d-4e5f-8a9b-0c1d2e3f4a5b"}""", "Listing the documents in Harbour Kayaks handbook")]
    [InlineData("a blank ref and store", """{"ref":"  ","store":"paddling-guides"}""", """{"store":"6f1c2a8e-3b4d-4e5f-8a9b-0c1d2e3f4a5b"}""", "Listing the documents in Harbour Kayaks handbook")]
    [InlineData("a store not a string", """{"store":5}""", """{"store":"6f1c2a8e-3b4d-4e5f-8a9b-0c1d2e3f4a5b"}""", "Listing the documents in Harbour Kayaks handbook")]
    // A ref with a store goes as written: the server refuses the pair.
    [InlineData("a ref and a store", """{"ref":"kp_kayak_single_hour","store":"paddling-guides"}""", """{"ref":"kp_kayak_single_hour","store":"paddling-guides"}""", "Reading more of Harbour Kayaks handbook")]
    // A name written twice keeps its last value, as in the Go example: a ref and then a null ref is
    // no ref.
    [InlineData("a ref and then a null ref", """{"ref":"kp_x","ref":null}""", """{"store":"6f1c2a8e-3b4d-4e5f-8a9b-0c1d2e3f4a5b"}""", "Listing the documents in Harbour Kayaks handbook")]
    [InlineData("a null ref and then a ref", """{"ref":null,"ref":"kp_x"}""", """{"ref":"kp_x"}""", "Reading more of Harbour Kayaks handbook")]
    public void TestAKnowledgeReadIsFencedToTheFlagsStore(string name, string args, string sent, string step)
    {
        using var shop = SetupKnowledge(false, Kayaks);
        var fs = shop.Fake;
        fs.On("POST /api/v1/chat",
            FakePlexon.Stream(ToolCallFrame("call_1", KnowledgeReadTool, args), "data:[DONE]"),
            FakePlexon.Stream(Text("Here it is."), "data:[DONE]"));
        var evs = shop.NewVisitor().Say("What is in there?");
        Assert.True(evs.Count > 0 && evs[0].Type == "step" && evs[0].Text == step, $"{name}: events:\n{Trace(evs)}\nwant first step:{step}");
        var calls = ToolCalls(fs);
        Assert.Single(calls);
        Assert.Equal(sent, ToolArgs(calls[0]).GetRawText());
    }

    // A ref of another store of the company resolves on the server. Its answer reaches neither the
    // model nor the page.
    [Fact]
    public void TestARefIntoAnotherStoreReachesNeitherTheModelNorThePage()
    {
        var other = ServedAnswer(new
        {
            store = "paddling-guides",
            document = "tides.md",
            passages = new[] { new { @ref = "kp_tide_1", path = new[] { "tides" }, text = "Low tide at the slipway is at noon." } },
            metered = new { cost_microcredits = 100000 },
        });
        using var shop = SetupKnowledge(false, Kayaks, new() { [KnowledgeReadTool] = FakePlexon.Json(200, other) });
        var fs = shop.Fake;
        fs.On("POST /api/v1/chat",
            FakePlexon.Stream(ToolCallFrame("call_1", KnowledgeReadTool, """{"ref":"kp_tide_1"}"""), "data:[DONE]"),
            FakePlexon.Stream(Text("I cannot read that."), "data:[DONE]"));
        var v = shop.NewVisitor();
        var evs = v.Say("When is low tide?");
        Assert.Equal("step:Reading more of Harbour Kayaks handbook\ndelta\ndone", Trace(evs));
        Assert.Equal("That passage is not among the documents this help desk reads.", ToolMessage(fs));
        // It was served, so its fee still counts.
        Assert.Equal(0.1, evs[^1].Cost);
        var h = v.History();
        Assert.True(h.Count == 2 && h[1].Passages is null, "history");
        // One log line names both slugs, and no line of the answer's text.
        var logged = shop.Logged;
        Assert.Contains("knowledge read: dropped an answer that names the store \"paddling-guides\"; this help desk reads \"harbour-kayaks\" (restart it after changing the store's slug)", logged, StringComparison.Ordinal);
        Assert.DoesNotContain("Low tide", logged, StringComparison.Ordinal);
        Assert.DoesNotContain("tides.md", logged, StringComparison.Ordinal);
    }

    // A read answered with the company's stores (a read with no arguments, as the server reads a
    // blank ref) is dropped too: an answer is passed on only when it names this help desk's store.
    [Fact]
    public void TestAReadThatListsTheStoresReachesNeitherTheModelNorThePage()
    {
        using var shop = SetupKnowledge(false, Kayaks, new() { [KnowledgeReadTool] = FakePlexon.Json(200, Golden("hosted_knowledge_read_stores_result.json")) });
        var fs = shop.Fake;
        fs.On("POST /api/v1/chat",
            FakePlexon.Stream(ToolCallFrame("call_1", KnowledgeReadTool, """{"ref":" "}"""), "data:[DONE]"),
            FakePlexon.Stream(Text("I cannot list those."), "data:[DONE]"));
        var v = shop.NewVisitor();
        var evs = v.Say("Which stores do you have?");
        Assert.Equal("step:Listing the documents in Harbour Kayaks handbook\ndelta\ndone", Trace(evs));
        Assert.Equal(0.1, evs[^1].Cost);
        Assert.Equal("That passage is not among the documents this help desk reads.", ToolMessage(fs));
        var h = v.History();
        Assert.True(h.Count == 2 && h[1].Passages is null && string.IsNullOrEmpty(h[1].Store), "history");
        var logged = shop.Logged;
        Assert.Contains("dropped an answer that names the store \"\"", logged, StringComparison.Ordinal);
        foreach (var s in new[] { "corner-bakery", "Corner Bakery" })
        {
            Assert.DoesNotContain(s, logged, StringComparison.Ordinal);
        }
    }

    // A help desk whose own store had an empty slug would match the empty store of a read that lists
    // the stores. The slug is never empty today, and the check says so on its own rather than lean on
    // that.
    [Fact]
    public void TestAStoreWithNoSlugPassesOnNoListOfTheStores()
    {
        var noSlug = Kayaks with { Slug = "" };
        using var shop = SetupKnowledge(false, noSlug, new() { [KnowledgeReadTool] = FakePlexon.Json(200, Golden("hosted_knowledge_read_stores_result.json")) });
        var fs = shop.Fake;
        fs.On("POST /api/v1/chat",
            FakePlexon.Stream(ToolCallFrame("call_1", KnowledgeReadTool, """{"ref":" "}"""), "data:[DONE]"),
            FakePlexon.Stream(Text("I cannot list those."), "data:[DONE]"));
        var v = shop.NewVisitor();
        var evs = v.Say("Which stores do you have?");
        Assert.Equal(KnowledgeDesk.NotOurStore, ToolMessage(fs));
        Assert.DoesNotContain(evs, ev => ev.Type == "passages");
        var h = v.History();
        Assert.True(h.Count == 2 && h[1].Passages is null && string.IsNullOrEmpty(h[1].Store), "history");
    }

    // Without --knowledge the knowledge tools are never offered, though Plexon lists them, and a call
    // of one the model makes anyway never reaches Plexon.
    [Theory]
    [InlineData(KnowledgeSearchTool, """{"query":"kayak","stores":["paddling-guides"]}""")]
    [InlineData(KnowledgeReadTool, "{}")]
    public void TestWithoutTheKnowledgeFlagNoKnowledgeCallIsRun(string tool, string args)
    {
        using var shop = SetupKnowledge(false, null);
        var fs = shop.Fake;
        fs.On("POST /api/v1/chat",
            FakePlexon.Stream(ToolCallFrame("call_1", tool, args), "data:[DONE]"),
            FakePlexon.Stream(Text("Sorry."), "data:[DONE]"));
        var evs = shop.NewVisitor().Say("Which stores do you have?");
        Assert.Empty(ToolCalls(fs));
        Assert.Equal("The tool is not available right now.", ToolMessage(fs));
        Assert.DoesNotContain(evs, ev => ev.Type is "passages" or "step");
    }

    // Search in one call sends no tools, so on a --knowledge server that message does not read the
    // documents either.
    [Fact]
    public void TestAOneCallTurnOnAKnowledgeServerReadsNoDocuments()
    {
        using var shop = SetupKnowledge(true, Kayaks);
        var fs = shop.Fake;
        fs.On("POST /api/v1/chat", FakePlexon.Stream("""data:{"type":"content","content":"Hello."}""", "data:[DONE]"));
        shop.NewVisitor().SayWith(new Dictionary<string, object?> { ["message"] = "Hi", ["web"] = new Dictionary<string, bool> { ["one_call"] = true } });
        var chats = ChatRequests(fs);
        Assert.Single(chats);
        Assert.Empty(ToolNames(chats[0]));
        var role = Role(chats[0]) ?? "";
        Assert.DoesNotContain("documents", role, StringComparison.Ordinal);
        Assert.DoesNotContain("knowledge", role, StringComparison.Ordinal);
        Assert.Empty(ToolCalls(fs));
    }

    // A member whose value is null is left out before the decode, as Go and the server leave a
    // number at zero, so the call is served.
    [Theory]
    [InlineData(KnowledgeSearchTool, """{"query":"kayak","max_results":null}""", """{"query":"kayak","stores":["6f1c2a8e-3b4d-4e5f-8a9b-0c1d2e3f4a5b"]}""")]
    [InlineData(KnowledgeReadTool, """{"ref":"kp_x","page":null}""", """{"ref":"kp_x"}""")]
    public void TestAMemberThatIsNullIsLeftOut(string tool, string args, string sent)
    {
        using var shop = SetupKnowledge(false, Kayaks);
        var fs = shop.Fake;
        fs.On("POST /api/v1/chat",
            FakePlexon.Stream(ToolCallFrame("call_1", tool, args), "data:[DONE]"),
            FakePlexon.Stream(Text("Here."), "data:[DONE]"));
        shop.NewVisitor().Say("How much?");
        var calls = ToolCalls(fs);
        Assert.Single(calls);
        Assert.Equal(sent, ToolArgs(calls[0]).GetRawText());
    }

    // What the model reads for each kind of answer: a refusal's own sentence, the loop's sentence
    // for arguments that do not decode, the tool's sentence for an empty query (sent nowhere), and
    // the loop's sentence for a failure.
    [Theory]
    [InlineData("refusal", KnowledgeReadTool, """{"ref":"kp_gone"}""", Stale, true)]
    [InlineData("empty refusal", KnowledgeReadTool, """{"ref":"kp_gone"}""", "The tool is not available right now.", true)]
    [InlineData("bad args", KnowledgeSearchTool, """{"query":5}""", SearchArgs, false)]
    [InlineData("a word count", KnowledgeSearchTool, """{"query":"kayak","max_results":"5"}""", SearchArgs, false)]
    [InlineData("not an object", KnowledgeSearchTool, """["kayak"]""", SearchArgs, false)]
    [InlineData("not json", KnowledgeSearchTool, """{"query":""", "The arguments of that call were not valid JSON.", false)]
    [InlineData("empty query", KnowledgeSearchTool, """{"query":"  "}""", "query is empty. Send what to look for, in the language the documents are written in.", false)]
    [InlineData("busy", KnowledgeSearchTool, """{"query":"kayak"}""", "The tool is not available right now.", true)]
    [InlineData("bad read arg", KnowledgeReadTool, """{"page":"two"}""", ReadArgs, false)]
    [InlineData("bad ref", KnowledgeReadTool, """{"ref":7}""", ReadArgs, false)]
    [InlineData("read not json", KnowledgeReadTool, """{"ref":"kp""", "The arguments of that call were not valid JSON.", false)]
    public void TestTheModelReadsASentenceForEachKnowledgeFailure(string name, string tool, string args, string want, bool sent)
    {
        Dictionary<string, Script>? calls = name switch
        {
            "refusal" => new() { [tool] = FakePlexon.Json(200, Refusal(Stale)) },
            "empty refusal" => new() { [tool] = FakePlexon.Json(200, Refusal("")) },
            "busy" => new() { [tool] = FakePlexon.Error(429, "credits_in_use", "Every credit of the pool is held.") },
            _ => null,
        };
        using var shop = SetupKnowledge(false, Kayaks, calls);
        var fs = shop.Fake;
        fs.On("POST /api/v1/chat",
            FakePlexon.Stream(ToolCallFrame("call_1", tool, args), "data:[DONE]"),
            FakePlexon.Stream(Text("Sorry."), "data:[DONE]"));
        var evs = shop.NewVisitor().Say("How much?");
        Assert.True(evs[^1].Type == "done", $"{name}: events:\n{Trace(evs)}");
        Assert.Equal(want, ToolMessage(fs));
        Assert.True(ToolCalls(fs).Count == (sent ? 1 : 0), $"{name}: {ToolCalls(fs).Count} tool calls went to Plexon");
        Assert.DoesNotContain(evs, ev => ev.Type == "passages");
    }

    private const string Stale = "This ref no longer resolves. Its document was changed or removed, or the ref was not copied whole. Search again and use a ref from the new results.";

    // The sentences the model reads for arguments that are JSON but do not fit the tool.
    private const string SearchArgs = "The arguments did not fit the tool. plexon_knowledge_search takes query (a string), queries (a list of strings), stores (a list of strings) and max_results (a whole number).";
    private const string ReadArgs = "The arguments did not fit the tool. plexon_knowledge_read takes ref, store and document (strings), and before, after, page and max_chars (whole numbers).";

    // A served search reaches the model as the typed result without its fee, and the turn's cost
    // on the page is the model calls and the lookups together.
    [Fact]
    public void TestAServedSearchReachesTheModelWithoutItsFee()
    {
        using var shop = SetupKnowledge(false, Kayaks);
        var fs = shop.Fake;
        fs.On("POST /api/v1/chat",
            FakePlexon.Stream(ToolCallFrame("call_1", KnowledgeSearchTool, """{"query":"single kayak price"}"""),
                """data:{"type":"metered","metered":{"cost":0,"cost_microcredits":100000,"rate_card":"peak","purchased":0}}""", "data:[DONE]"),
            FakePlexon.Stream(Text("18 euros an hour."),
                """data:{"type":"metered","metered":{"cost":0,"cost_microcredits":50000,"rate_card":"peak","purchased":0}}""", "data:[DONE]"));
        var evs = shop.NewVisitor().Say("How much is a kayak?");
        Assert.True(evs[^1].Type == "done" && evs[^1].Cost == 0.25, "the turn's cost must add the model calls and the search: " + Trace(evs) + " " + evs[^1].Cost);
        var msg = ToolMessage(fs);
        Assert.DoesNotContain("metered", msg, StringComparison.Ordinal);
        Assert.DoesNotContain("cost_microcredits", msg, StringComparison.Ordinal);
        var res = JsonSerializer.Deserialize<KnowledgeSearchResult>(msg)!;
        Assert.True(res.Results.Count == 2 && res.Results[0].Ref == "kp_kayak_single_hour", "the model read " + msg);
        // Written the way the Go example writes it: a member Go leaves out when empty is left out.
        Assert.StartsWith("""{"query":"single kayak price per hour","results":[{"ref":"kp_kayak_single_hour","store":"harbour-kayaks","document":"rentals/price-list.md","path":["price-list","Prices","Single kayak"],"key":"Single kayak","text":"A single kayak rents""", msg, StringComparison.Ordinal);
        Assert.EndsWith("""
            "score":0.4,"match":["kayak","price","hour"],"similar":2}]}
            """, msg, StringComparison.Ordinal);
    }

    // Text goes to the model as it is, as Go writes it: a character outside the Basic Multilingual
    // Plane too, never as a pair of escapes.
    [Fact]
    public void TestTheModelReadsAnEmojiAsItIs()
    {
        var search = new KnowledgeSearchResult { Query = "kayak \U0001F6F6", Note = "Nothing found for \U0001F6F6." };
        Assert.Equal("{\"query\":\"kayak \U0001F6F6\",\"results\":[],\"note\":\"Nothing found for \U0001F6F6.\"}", KnowledgeDesk.ForModel(search));
        var read = new KnowledgeReadResult { Store = "harbour-kayaks", Document = "rentals/price-list.md", Pages = 1, Page = 1, Text = "Paddles \U0001F6F6 \"and\" \\ kit\n" };
        Assert.Equal("{\"store\":\"harbour-kayaks\",\"document\":\"rentals/price-list.md\",\"pages\":1,\"page\":1,\"text\":\"Paddles \U0001F6F6 \\\"and\\\" \\\\ kit\\n\"}", KnowledgeDesk.ForModel(read));
    }

    // Text that holds the six characters of an escape as data is read back as those six
    // characters: the writer escapes the backslash, and the pass that undoes pairs leaves it alone.
    [Fact]
    public void TestTheModelReadsAnEscapeWrittenAsTextAsItIs()
    {
        const string text = "Kit code \\uD83D\\uDEF6 and \\uD83D alone";
        var msg = KnowledgeDesk.ForModel(new KnowledgeReadResult { Store = "harbour-kayaks", Pages = 1, Page = 1, Text = text });
        using var doc = JsonDocument.Parse(msg);
        Assert.Equal(text, doc.RootElement.GetProperty("text").GetString());
    }

    // A lone high surrogate is no character. The writer puts the escaped replacement character in
    // its place, as Go writes text that is not valid UTF-8, and that escape is kept: it is no pair.
    // The output stays valid JSON, and the model reads the replacement character.
    [Fact]
    public void TestALoneHighSurrogateStillWritesValidJson()
    {
        var msg = KnowledgeDesk.ForModel(new KnowledgeReadResult { Store = "harbour-kayaks", Pages = 1, Page = 1, Text = "Paddles \uD83D kit" });
        Assert.Contains("\"text\":\"Paddles \\uFFFD kit\"", msg, StringComparison.Ordinal);
        using var doc = JsonDocument.Parse(msg);
        const char replacement = (char)0xFFFD;
        Assert.Equal($"Paddles {replacement} kit", doc.RootElement.GetProperty("text").GetString());
    }

    // A served read reaches the model as the typed result too, each kind with only its own members.
    [Theory]
    [InlineData("hosted_knowledge_read_passages_result.json", """{"store":"harbour-kayaks","document":"rentals/price-list.md","passages":[{"ref":"kp_kayak_intro","path":["price-list","Prices"],"key":"Prices","text":"Prices are per boat and include the kit."},""")]
    [InlineData("hosted_knowledge_read_documents_result.json", """{"store":"harbour-kayaks","documents":[{"document":"rentals/price-list.md","passages":3,"chars":190},""")]
    [InlineData("hosted_knowledge_read_outline_result.json", """{"store":"harbour-kayaks","document":"rentals/price-list.md","outline":[{"path":["price-list","Prices"],"ref":"kp_kayak_intro","chars":40},""")]
    [InlineData("hosted_knowledge_read_page_result.json", """{"store":"harbour-kayaks","document":"rentals/price-list.md","pages":1,"page":1,"text":"price-list > Prices\n""")]
    public void TestAServedReadReachesTheModelWithoutItsFee(string golden, string start)
    {
        using var shop = SetupKnowledge(false, Kayaks, new() { [KnowledgeReadTool] = FakePlexon.Json(200, Golden(golden)) });
        var fs = shop.Fake;
        fs.On("POST /api/v1/chat",
            FakePlexon.Stream(ToolCallFrame("call_1", KnowledgeReadTool, "{}"), "data:[DONE]"),
            FakePlexon.Stream(Text("Here."), "data:[DONE]"));
        shop.NewVisitor().Say("What do you have?");
        var msg = ToolMessage(fs);
        Assert.StartsWith(start, msg, StringComparison.Ordinal);
        Assert.DoesNotContain("metered", msg, StringComparison.Ordinal);
        using var structured = JsonDocument.Parse(Golden(golden));
        var want = JsonSerializer.Deserialize<KnowledgeReadResult>(structured.RootElement.GetProperty("result").GetProperty("structuredContent"))! with { Metered = null };
        var got = JsonSerializer.Deserialize<KnowledgeReadResult>(msg)!;
        Assert.Equal(JsonSerializer.Serialize(want), JsonSerializer.Serialize(got));
    }

    // A searched turn: a step before each call, the passages each served call found after it, each
    // passage once, and a reload shows the same list.
    [Fact]
    public void TestKnowledgeStepsAndPassagesReachThePageInOrder()
    {
        var longText = string.Concat(Enumerable.Repeat("Paddle on the left of the channel. ", 30));
        var search = ServedAnswer(new
        {
            query = "single kayak price",
            results = new object[]
            {
                new { @ref = "kp_kayak_single_hour", store = "harbour-kayaks", document = "rentals/price-list.md", path = new[] { "price-list", "Prices", "Single kayak" }, key = "Single kayak", text = "A single kayak rents for 18 euros an hour.", score = 0.8, match = new[] { "kayak" } },
                new { @ref = "kp_rules_channel", store = "harbour-kayaks", document = "rules.md", path = new[] { "rules", "On the water" }, text = longText, score = 0.3, match = new[] { "kayak" }, truncated = true },
            },
            metered = new { cost_microcredits = 100000 },
        });
        using var shop = SetupKnowledge(false, Kayaks, new() { [KnowledgeSearchTool] = FakePlexon.Json(200, search) });
        var fs = shop.Fake;
        fs.On("POST /api/v1/chat",
            FakePlexon.Stream(Text("Let me look."), ToolCallFrame("call_1", KnowledgeSearchTool, "{\"query\":\"single   kayak\\nprice\"}"), "data:[DONE]"),
            FakePlexon.Stream(ToolCallFrame("call_2", KnowledgeReadTool, """{"ref":"kp_kayak_single_hour"}"""), "data:[DONE]"),
            FakePlexon.Stream(Text("18 euros an hour, from rentals/price-list.md."), "data:[DONE]"));
        var v = shop.NewVisitor();
        var evs = v.Say("How much is a single kayak?");
        Assert.Equal("""
            delta
            step:Searching Harbour Kayaks handbook for "single kayak price"
            passages:Harbour Kayaks handbook:2
            step:Reading more of Harbour Kayaks handbook
            passages:Harbour Kayaks handbook:2
            delta
            delta
            done
            """, Trace(evs));
        var first = evs[2].Passages!;
        var p = first[0];
        Assert.True(p.Document == "rentals/price-list.md" && string.Join(" > ", p.Path ?? []) == "price-list > Prices > Single kayak" && p.Key == "Single kayak" && p.Text == "A single kayak rents for 18 euros an hour.", $"the first passage = {p}");
        Assert.Equal(WebPages.Clip(longText, 600), first[1].Text);
        Assert.Equal(603, first[1].Text.EnumerateRunes().Count());
        // The read's three passages hold the one the search found: it is not listed twice.
        Assert.Equal(["Prices are per boat and include the kit.", "A double kayak rents for 28 euros an hour."], evs[4].Passages!.Select(x => x.Text));
        Assert.Equal(0.2, evs[^1].Cost, 9);

        var h = v.History();
        Assert.Equal(2, h.Count);
        Assert.Equal(Kayaks.Name, h[1].Store);
        static string Shown(PassageView x) => x.Document + "|" + string.Join(">", x.Path ?? []) + "|" + x.Key + "|" + x.Text;
        Assert.Equal(first.Concat(evs[4].Passages!).Select(Shown), (h[1].Passages ?? []).Select(Shown));
    }

    // A reset and a failed turn leave no passages behind.
    [Fact]
    public void TestAResetAndAFailedTurnLeaveNoPassagesBehind()
    {
        using var shop = SetupKnowledge(false, Kayaks);
        var fs = shop.Fake;
        fs.On("POST /api/v1/chat",
            FakePlexon.Stream(ToolCallFrame("call_1", KnowledgeSearchTool, """{"query":"kayak"}"""), "data:[DONE]"),
            FakePlexon.Stream(Text("18 euros."), "data:[DONE]"),
            FakePlexon.Stream(ToolCallFrame("call_2", KnowledgeSearchTool, """{"query":"kayak"}"""), "data:[DONE]"),
            FakePlexon.Error(402, "credits_exhausted", "Your credits and the company pool cannot pay for this call."),
            FakePlexon.Stream("""data:{"type":"content","content":"Hello."}""", "data:[DONE]"));
        var v = shop.NewVisitor();
        v.Say("How much is a kayak?");
        var h = v.History();
        Assert.True(h.Count == 2 && h[1].Passages is { Count: 2 }, "the turn left no passages to clear");
        v.Reset();

        var evs = v.Say("And a double?");
        Assert.True(evs[^1].Type == "error", Trace(evs));
        v.Say("Hi");
        h = v.History();
        Assert.True(h.Count == 2 && h[1].Text == "Hello." && h[1].ViewIsEmpty, "history");
    }

    // A stopped turn keeps the passages the visitor saw, as it keeps web results.
    [Fact]
    public async Task TestAStoppedTurnKeepsItsPassages()
    {
        using var shop = SetupKnowledge(false, Kayaks);
        var fs = shop.Fake;
        fs.On("POST /api/v1/chat",
            FakePlexon.Stream(ToolCallFrame("call_1", KnowledgeSearchTool, """{"query":"kayak"}"""), "data:[DONE]"),
            FakePlexon.StreamUntilGone(ContentFrame("A single kayak is 18 euros.")),
            FakePlexon.Stream(Text("You are welcome."), "data:[DONE]"));
        var v = shop.NewVisitor();

        var seen = await WebTests.SayAndStopAsync(v, new Dictionary<string, object?> { ["message"] = "How much is a kayak?" }, ev => ev.Type == "delta");
        Assert.Equal("step:Searching Harbour Kayaks handbook for \"kayak\"\npassages:Harbour Kayaks handbook:2\ndelta", Trace(seen));

        v.SayWhenFree(new Dictionary<string, object?> { ["message"] = "Thanks" });
        var h = v.History();
        Assert.True(h.Count == 4 && h[1].Text == "A single kayak is 18 euros." && h[1].Passages is { Count: 2 } && h[1].Store == Kayaks.Name, "history");
    }

    [Fact]
    public async Task TestTheConfigNamesTheKnowledgeStoreOnlyWithTheFlag()
    {
        using (var off = SetupKnowledge(false, null))
        {
            using var hc = off.Client();
            using var doc = JsonDocument.Parse(await hc.GetStringAsync("/api/config"));
            Assert.False(doc.RootElement.TryGetProperty("knowledge", out var got), $"without --knowledge the config says knowledge = {got}");
        }
        using (var on = SetupKnowledge(true, Kayaks))
        {
            using var hc = on.Client();
            using var doc = JsonDocument.Parse(await hc.GetStringAsync("/api/config"));
            Assert.True(Str(doc.RootElement, "knowledge") == Kayaks.Name && doc.RootElement.GetProperty("web").GetBoolean(), "with --knowledge and --web the config says " + doc.RootElement.GetRawText());
        }
    }

    // The page reads the event and the config member the server sends, and builds the list of
    // passages with DOM calls.
    [Fact]
    public async Task TestThePageReadsThePassages()
    {
        using var shop = Setup();
        using var hc = shop.Client();
        var page = await hc.GetStringAsync("/app.js");
        foreach (var s in new[] { "'passages'", "body.knowledge", "view.passages", "addPassages" })
        {
            Assert.Contains(s, page, StringComparison.Ordinal);
        }
        // The passages are the company's documents, text a tool passed on: they go into the page
        // through DOM calls and textContent, never as HTML.
        var start = page.IndexOf("\nfunction addPassages(", StringComparison.Ordinal);
        Assert.True(start >= 0, "app.js holds no function addPassages");
        var body = page[(start + "\nfunction addPassages(".Length)..];
        var end = body.IndexOf("\n}\n", StringComparison.Ordinal);
        Assert.True(end >= 0, "app.js holds no function addPassages");
        body = body[..end];
        foreach (var s in new[] { "innerHTML", "insertAdjacentHTML", "outerHTML" })
        {
            Assert.False(body.Contains(s, StringComparison.Ordinal), "addPassages uses " + s);
        }
        Assert.True(body.Contains("textContent", StringComparison.Ordinal), "addPassages sets no textContent");
        Assert.Contains("id=\"dev-store\"", await hc.GetStringAsync("/index.html"), StringComparison.Ordinal);
    }

    // --- The knowledge field beside the tools ---------------------------------------------------

    private static readonly KnowledgeUsagePassage PriceList = new() { Ref = "kp_kayak_single_hour", Store = "harbour-kayaks", Document = "rentals/price-list.md", Path = ["Prices", "Single kayak"], Chars = 44 };
    private static readonly KnowledgeUsagePassage RulesPassage = new() { Ref = "kp_rules_channel", Store = "harbour-kayaks", Document = "rules.md", Path = ["On the water"], Chars = 120 };

    /// <summary>
    /// The knowledge event of a chat stream that found <paramref name="passages"/>, or served false
    /// with <paramref name="reason"/> when it is not empty.
    /// </summary>
    private static string KnowledgeFrame(string reason, params KnowledgeUsagePassage[] passages) =>
        "data:" + JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["type"] = "knowledge",
            ["knowledge"] = new KnowledgeUsage { Served = reason == "", Passages = passages, Chars = passages.Sum(p => p.Chars), Reason = reason },
        });

    /// <summary>The knowledge member of a chat call, null when the call carried none.</summary>
    private static string? KnowledgeAskOf(RecordedRequest r) =>
        r.Json().TryGetProperty("knowledge", out var k) ? k.GetRawText() : null;

    // With --knowledge every call of a turn carries the field with the one store's id, the question
    // call, each tool round and the last round, beside the two knowledge tools. Without the flag no
    // call carries it.
    [Theory]
    [InlineData("knowledge", false, true)]
    [InlineData("knowledge and web", true, true)]
    [InlineData("no flags", false, false)]
    [InlineData("web", true, false)]
    public void TestEveryCallOfAKnowledgeTurnCarriesTheField(string name, bool web, bool knowledge)
    {
        using var shop = SetupKnowledge(web, knowledge ? Kayaks : null, new() { ["plexon_nutrition"] = FakePlexon.Error(429, "rate_limited", "Too many calls.", "Retry-After: 1") });
        var fs = shop.Fake;
        fs.On("POST /api/v1/chat", FakePlexon.Stream("""data:{"type":"tool_call","tool_id":"call_1","name":"plexon_nutrition","args":"{}"}""", "data:[DONE]"));
        shop.NewVisitor().Say("Calories?");
        var chats = ChatRequests(fs);
        var max = CompanyChat.Shop.MaxToolRounds;
        Assert.Equal(max + 1, chats.Count);
        for (var i = 0; i < chats.Count; i++)
        {
            var got = KnowledgeAskOf(chats[i]);
            if (!knowledge)
            {
                Assert.True(got is null, $"{name}: call {i} carried knowledge {got} without --knowledge");
                continue;
            }
            Assert.True(got == """{"stores":["6f1c2a8e-3b4d-4e5f-8a9b-0c1d2e3f4a5b"]}""", $"{name}: call {i} carried knowledge {got}");
            Assert.True(ToolNames(chats[i]).Contains(KnowledgeSearchTool), $"{name}: call {i} carried the field without the knowledge tools");
        }
    }

    // A one-call web turn on a --knowledge server holds no tools, so it carries no field either:
    // Plexon refuses the field beside web tools.
    [Fact]
    public void TestAOneCallTurnCarriesNoField()
    {
        using var shop = SetupKnowledge(true, Kayaks);
        var fs = shop.Fake;
        fs.On("POST /api/v1/chat", FakePlexon.Stream("""data:{"type":"content","content":"Hello."}""", "data:[DONE]"));
        shop.NewVisitor().SayWith(new Dictionary<string, object?> { ["message"] = "Hi", ["web"] = new Dictionary<string, bool> { ["one_call"] = true } });
        var chats = ChatRequests(fs);
        Assert.Single(chats);
        Assert.True(chats[0].Json().TryGetProperty("web_tools", out _), "the one-call turn sent no web_tools");
        Assert.Null(KnowledgeAskOf(chats[0]));
    }

    // A picture sent with no words has nothing to search for, so no call of its turn asks for
    // knowledge, the tool rounds and the last round included.
    [Fact]
    public void TestAPictureAloneAsksForNoKnowledge()
    {
        using var shop = SetupKnowledge(false, Kayaks, new() { ["plexon_nutrition"] = FakePlexon.Error(429, "rate_limited", "Too many calls.", "Retry-After: 1") });
        var fs = shop.Fake;
        fs.On("POST /api/v1/chat", FakePlexon.Stream("""data:{"type":"tool_call","tool_id":"call_1","name":"plexon_nutrition","args":"{}"}""", "data:[DONE]"));
        shop.NewVisitor().SayWith(new Dictionary<string, object?> { ["message"] = "", ["images"] = new[] { TinyPng } });
        var chats = ChatRequests(fs);
        Assert.Equal(CompanyChat.Shop.MaxToolRounds + 1, chats.Count);
        for (var i = 0; i < chats.Count; i++)
        {
            var got = KnowledgeAskOf(chats[i]);
            Assert.True(got is null, $"call {i} of a picture alone carried knowledge {got}");
        }
    }

    public static TheoryData<string, string, string> FieldLines => new()
    {
        { "served", KnowledgeFrame("", PriceList, RulesPassage), "step:Read 2 passages from Harbour Kayaks handbook\n" },
        { "one", KnowledgeFrame("", PriceList), "step:Read 1 passage from Harbour Kayaks handbook\n" },
        { "nothing", KnowledgeFrame(""), "step:Found no passage in Harbour Kayaks handbook for the question\n" },
        { "not served", KnowledgeFrame("busy"), "step:Harbour Kayaks handbook could not be searched\n" },
        { "unavailable", KnowledgeFrame(KnowledgeReason.Unavailable), "step:Harbour Kayaks handbook could not be searched\n" },
        // A reason Plexon adds later still reads as a store that failed.
        { "a new reason", KnowledgeFrame("some_new_reason"), "step:Harbour Kayaks handbook could not be searched\n" },
        // Nothing to search for is not a store that failed: no line.
        { "no query", KnowledgeFrame(KnowledgeReason.NoQuery), "" },
    };

    // What the field did shows as one step before the answer, as a tool call does: the passages
    // read, nothing found, or a store that could not be searched. The turn's cost is the metered
    // frames, which hold the fee.
    [Theory]
    [MemberData(nameof(FieldLines))]
    public void TestTheFieldsLineReachesThePage(string name, string frame, string want)
    {
        using var shop = SetupKnowledge(false, Kayaks);
        var fs = shop.Fake;
        fs.On("POST /api/v1/chat", FakePlexon.Stream(frame, Text("18 euros an hour."),
            """data:{"type":"metered","metered":{"cost":0,"cost_microcredits":150000,"rate_card":"peak","purchased":0}}""", "data:[DONE]"));
        var evs = shop.NewVisitor().Say("How much is a kayak?");
        Assert.True(Trace(evs) == want + "delta\ndone", $"{name}: events:\n{Trace(evs)}");
        Assert.True(evs[^1].Cost == 0.15, $"{name}: the turn's cost = {evs[^1].Cost}, want the metered 0.15");
    }

    // A chat call Plexon refuses for the knowledge field (the store was deleted after the help desk
    // started, or the field itself is wrong) is the shop's to fix, so the customer reads the shop's
    // line.
    [Theory]
    [InlineData("the store is gone")]
    [InlineData("the field")]
    public void TestAKnowledgeFieldPlexonRefusesReadsTheShopsLine(string name)
    {
        using var shop = SetupKnowledge(false, Kayaks);
        shop.Fake.On("POST /api/v1/chat", name == "the store is gone"
            ? FakePlexon.Error(404, "knowledge_store_not_found", "No knowledge store with that id.")
            : FakePlexon.Error(400, "validation_error", "knowledge.stores: at most 16 stores."));
        var evs = shop.NewVisitor().Say("How much is a kayak?");
        Assert.True(evs[^1].Type == "error" && evs[^1].Text == "The assistant is not available right now. Call the shop on 555 0142.", $"{name}: events:\n{Trace(evs)}");
    }

    // A turn whose first call answers from the passages makes one model call and runs no tool. A
    // turn that searches again gets the line once: the tool round reads the same passages again, for
    // free, and says nothing new.
    [Fact]
    public void TestAnAnswerFromThePassagesMakesOneModelCall()
    {
        using (var shop = SetupKnowledge(false, Kayaks))
        {
            var fs = shop.Fake;
            fs.On("POST /api/v1/chat", FakePlexon.Stream(KnowledgeFrame("", PriceList), Text("18 euros an hour, from rentals/price-list.md."), "data:[DONE]"));
            var v = shop.NewVisitor();
            v.Say("How much is a single kayak?");
            Assert.True(ChatRequests(fs).Count == 1 && ToolCalls(fs).Count == 0, $"{ChatRequests(fs).Count} model calls and {ToolCalls(fs).Count} tool calls, want 1 and 0");
            var h = v.History();
            Assert.True(h.Count == 2 && h[1].Text == "18 euros an hour, from rentals/price-list.md.", "history: " + h.Count);
        }
        using (var shop = SetupKnowledge(false, Kayaks))
        {
            var fs = shop.Fake;
            fs.On("POST /api/v1/chat",
                FakePlexon.Stream(KnowledgeFrame(""), ToolCallFrame("call_1", KnowledgeSearchTool, """{"query":"single kayak price"}"""), "data:[DONE]"),
                FakePlexon.Stream(KnowledgeFrame(""), Text("18 euros an hour."), "data:[DONE]"));
            var evs = shop.NewVisitor().Say("What does one boat cost?");
            Assert.Equal("""
                step:Found no passage in Harbour Kayaks handbook for the question
                step:Searching Harbour Kayaks handbook for "single kayak price"
                passages:Harbour Kayaks handbook:2
                delta
                done
                """.ReplaceLineEndings("\n"), Trace(evs));
        }
    }
}
