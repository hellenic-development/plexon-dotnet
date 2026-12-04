using System.Text.Json;
using static CompanyChat.Tests.Wire;

namespace CompanyChat.Tests;

/// <summary>The web: the second half of the Go example's main_test.go.</summary>
public sealed class WebTests
{
    private static readonly Dictionary<string, bool> OneCall = new() { ["one_call"] = true };

    private static Dictionary<string, object?> Body(string message, object? web = null) =>
        web is null ? new() { ["message"] = message } : new() { ["message"] = message, ["web"] = web };

    private static readonly string Hello = """data:{"type":"content","content":"Hello."}""";

    [Fact]
    public async Task TestTheConfigSaysWhetherTheWebControlExists()
    {
        foreach (var web in new[] { false, true })
        {
            using var shop = Setup(web);
            using var hc = shop.Client();
            using var res = await hc.GetAsync("/api/config");
            using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
            Assert.Equal(web, doc.RootElement.GetProperty("web").GetBoolean());
            Assert.Equal("application/json", res.Content.Headers.ContentType?.MediaType);
        }
    }

    // Without -web the help desk never reaches the web: Plexon lists its three tools and the call
    // holds the food lookup alone, with the role this example has always sent, whatever the body
    // asks for.
    [Fact]
    public void TestWithoutTheWebFlagTheWebToolsStayOut()
    {
        using var shop = SetupTools(false);
        var fs = shop.Fake;
        fs.On("POST /api/v1/chat", FakePlexon.Stream(Hello, "data:[DONE]"));
        var v = shop.NewVisitor();

        foreach (var web in new object?[] { null, new { one_call = true, deep = true }, new { deep = true }, new { search = true, read_urls = true } })
        {
            var body = new Dictionary<string, object?> { ["message"] = "Hi", ["web"] = web };
            var evs = v.SayWith(body);
            Assert.Equal("done", evs[^1].Type);
            var sent = fs.Last().Json();
            Assert.False(sent.TryGetProperty("web_tools", out _), $"web {web}: web_tools was sent without -web");
            Assert.Equal(["plexon_nutrition"], ToolNames(fs.Last()));
            Assert.Equal(TestRoles.Todays, Role(fs.Last()));
        }
    }

    // With -web an ordinary message holds every tool Plexon lists, and the role names each. It says
    // nothing of what the call cannot do: the server tells a call what it holds.
    [Fact]
    public void TestWithTheWebFlagEveryMessageHoldsAllThreeTools()
    {
        foreach (var web in new object?[] { null, new { one_call = false, deep = false } })
        {
            using var shop = SetupTools(true);
            var fs = shop.Fake;
            fs.On("POST /api/v1/chat", FakePlexon.Stream(Hello, "data:[DONE]"));
            shop.NewVisitor().SayWith(new Dictionary<string, object?> { ["message"] = "Hi", ["web"] = web });

            Assert.False(fs.Last().Json().TryGetProperty("web_tools", out _), "web_tools was sent");
            Assert.Equal(["plexon_nutrition", ReadTool, SearchTool], ToolNames(fs.Last()));
            var role = Role(fs.Last());
            Assert.Equal(TestRoles.AllTools, role);
            foreach (var s in TestRoles.LineAboutWhatItCannotDo)
            {
                Assert.DoesNotContain(s, role, StringComparison.Ordinal);
            }
        }
    }

    // A searched answer: the model says a few words and searches, reads a result page, then
    // answers. Each tool call is forwarded to Plexon as the model wrote it, the page reads a step
    // before each and the pages each found after it, and a reload shows the turn as the live page
    // did: one reply with the words of both rounds and those pages.
    [Fact]
    public void TestASearchedTurnRunsTheWebToolsBetweenCalls()
    {
        using var shop = SetupTools(true);
        var fs = shop.Fake;
        var searchArgs = """{"query":"latest   Go\nrelease"}""";
        var readArgs = """{"urls":["https://go.dev/doc/devel/release"],"max_chars":8000}""";
        fs.On("POST /api/v1/chat",
            FakePlexon.Stream("""data:{"type":"content","content":"I'll look that up."}""", ToolCallFrame("call_1", SearchTool, searchArgs), "data:[DONE]"),
            FakePlexon.Stream(ToolCallFrame("call_2", ReadTool, readArgs), "data:[DONE]"),
            FakePlexon.Stream("""data:{"type":"content","content":"Go 1.27 came out in August, see https://go.dev/doc/devel/release."}""", "data:[DONE]"));
        var v = shop.NewVisitor();

        var evs = v.SayWith(Body("When was the latest Go released?"));
        Assert.Equal("""
            delta
            step:Searching the web for "latest Go release"
            results:5
            step:Reading go.dev
            results:2
            delta
            delta
            done
            """.ReplaceLineEndings("\n"), Trace(evs));

        var (chats, calls) = (ChatRequests(fs), ToolCalls(fs));
        Assert.True(chats.Count == 3 && calls.Count == 2, $"{chats.Count} chat calls and {calls.Count} tool calls");
        foreach (var (i, name, args) in new[] { (0, SearchTool, searchArgs), (1, ReadTool, readArgs) })
        {
            Assert.Equal(name, calls[i].Header("Mcp-Name"));
            var p = calls[i].Json().GetProperty("params");
            Assert.Equal(name, Str(p, "name"));
            Assert.Equal(args, p.GetProperty("arguments").GetRawText());
        }

        // The model's history holds both calls and both answers as Plexon gave them.
        var answers = new Dictionary<string, string> { ["call_1"] = "hosted_web_search_result.json", ["call_2"] = "hosted_read_url_result.json" };
        var got = new List<string>();
        foreach (var m in Messages(chats[2]))
        {
            var s = Str(m, "role")!;
            if (Str(m, "tool_call_id") is { } id)
            {
                s += " " + id;
                Assert.Equal(ToolText(answers[id]), Str(m, "content"));
            }
            if (m.TryGetProperty("tool_calls", out _))
            {
                s += " +calls";
            }
            got.Add(s);
        }
        Assert.Equal(["user", "assistant +calls", "tool call_1", "assistant +calls", "tool call_2"], got);

        // A reload shows one reply with the words of both rounds, as the live page did, the pages
        // the tools found, and no marks.
        var h = v.History();
        Assert.Equal(2, h.Count);
        var reply = h[1];
        Assert.Equal("I'll look that up.\n\nGo 1.27 came out in August, see https://go.dev/doc/devel/release.", reply.Text);
        Assert.Equal(Shown(evs), reply.Text);
        Assert.True(reply.Marks is null && reply.Sources is null && !reply.NoWeb, "a reply from the tools came back with marks");
        // The site shown names the host where the search's site name does not.
        Assert.Equal([
            "Release History | https://tip.golang.org/doc/devel/release | The Go Programming Language, tip.golang.org",
            "Release History - Release History | https://oldstack-dot-golang-org.appspot.com/go.dev/doc/devel/release#1 | oldstack-dot-golang-org.appspot.com",
            "unique | https://pkg.go.dev/unique@go1.26.3?tab=versions | Go Packages, pkg.go.dev",
            "Homebrew Formulae | https://formulae.brew.sh/formula/go | Homebrew Formulae, formulae.brew.sh",
            "internal/history/release.go - website | https://go.itab.gvisor.googlesource.com/website/+/ad084207b3eb0a8b7705c4d58c67be0c48251bfa/internal/history/release.go | Go Telemetry, go.itab.gvisor.googlesource.com",
            // The read's third page could not be read, so it is not listed. A page read has no
            // site name, so its host is shown.
            "Example Domain | https://example.com/a | example.com",
            "Download Python | https://example.com/b | example.com",
        ], (reply.Results ?? []).Select(s => s.Title + " | " + s.Url + " | " + s.Site));
    }

    // One answer may ask for the food lookup and a search together: both run, in the order asked,
    // and each call gets its own answer.
    [Fact]
    public void TestTheFoodLookupAndTheSearchRunInOneRound()
    {
        using var shop = SetupTools(true);
        var fs = shop.Fake;
        fs.On("POST /api/v1/chat",
            FakePlexon.Stream(
                ToolCallFrame("call_1", "plexon_nutrition", """{"items":[{"name":"cinnamon bun","grams":100}]}"""),
                ToolCallFrame("call_2", SearchTool, """{"query":"cinnamon bun history"}"""),
                "data:[DONE]"),
            FakePlexon.Stream("""data:{"type":"content","content":"About 370 kcal, and buns came from Sweden."}""", "data:[DONE]"));
        var v = shop.NewVisitor();

        var evs = v.Say("Calories in a cinnamon bun, and where does it come from?");
        Assert.Equal("tool\nstep:Searching the web for \"cinnamon bun history\"\nresults:5\ndelta\ndone", Trace(evs));
        var calls = ToolCalls(fs);
        Assert.True(calls.Count == 2 && calls[0].Header("Mcp-Name") == "plexon_nutrition" && calls[1].Header("Mcp-Name") == SearchTool, $"tool calls = {calls.Count}");
        var msgs = Messages(ChatRequests(fs)[1]);
        Assert.Equal(4, msgs.Length);
        var (food, search) = (msgs[2], msgs[3]);
        Assert.True(Str(food, "tool_call_id") == "call_1" && Str(food, "content") == "cinnamon bun, 100 g: 370 kcal", "the food lookup's answer = " + food);
        Assert.True(Str(search, "tool_call_id") == "call_2" && Str(search, "content") == ToolText("hosted_web_search_result.json"), "the search's answer");
    }

    // A read of several pages is worded by their number; arguments that are not JSON still get a
    // sentence, and the turn still ends in an answer.
    [Theory]
    [InlineData("three pages", ReadTool, """{"urls":["https://a.example/1","https://b.example/2","https://c.example/3"]}""", "Reading 3 pages", true)]
    [InlineData("not json", ReadTool, "{\"urls\":[\"https://a.example/1\"", "Reading a page", false)]
    [InlineData("no address", ReadTool, """{"urls":["javascript:alert(1)"]}""", "Reading a page", true)]
    [InlineData("bad search", SearchTool, """{"query":""", "Searching the web", false)]
    public void TestAReadIsWordedFromItsCall(string name, string tool, string args, string step, bool forwarded)
    {
        _ = name;
        using var shop = SetupTools(true);
        var fs = shop.Fake;
        fs.On("POST /api/v1/chat",
            FakePlexon.Stream(ToolCallFrame("call_1", tool, args), "data:[DONE]"),
            FakePlexon.Stream("""data:{"type":"content","content":"Here is what I found."}""", "data:[DONE]"));
        var evs = shop.NewVisitor().Say("Read these");
        Assert.True(evs.Count > 0 && evs[0].Type == "step" && evs[0].Text == step, "events:\n" + Trace(evs) + "\nwant first step:" + step);
        Assert.Equal("done", evs[^1].Type);
        Assert.Equal(forwarded, ToolCalls(fs).Count == 1);
        if (!forwarded)
        {
            Assert.Equal("The arguments of that call were not valid JSON.", Str(Messages(ChatRequests(fs)[1])[2], "content"));
        }
    }

    // A web tool Plexon refuses because too much is running at once still gets an answer for the
    // model, and the customer gets one in words. Plexon's own message never reaches the page.
    [Fact]
    public void TestAWebToolRefusedAsBusyStillEndsInAnAnswer()
    {
        using var shop = SetupTools(true, new() { [SearchTool] = FakePlexon.Error(429, "credits_in_use", "Every credit of the pool is held by calls still running.") });
        var fs = shop.Fake;
        fs.On("POST /api/v1/chat",
            FakePlexon.Stream(ToolCallFrame("call_1", SearchTool, """{"query":"go release"}"""), "data:[DONE]"),
            FakePlexon.Stream("""data:{"type":"content","content":"I could not search just now. Call the shop on 555 0142."}""", "data:[DONE]"));
        var v = shop.NewVisitor();

        var evs = v.Say("When was the latest Go released?");
        Assert.Equal("step:Searching the web for \"go release\"\ndelta\ndone", Trace(evs));
        foreach (var ev in evs)
        {
            Assert.False((ev.Text ?? "").Contains("credits", StringComparison.Ordinal) || (ev.Text ?? "").Contains("pool", StringComparison.Ordinal), "Plexon's words reached the page: " + ev.Text);
        }
        var tool = Messages(ChatRequests(fs)[1])[2];
        Assert.True(Str(tool, "role") == "tool" && Str(tool, "content") == "The tool is not available right now.", "the refused call was answered " + tool);
        var h = v.History();
        Assert.True(h.Count == 2 && h[1].Results is null, "history");
    }

    // With no credits left the tool is refused, and the next call to the model is refused by the
    // same check: the turn leaves no trace and the customer reads the shop's sentence, never
    // Plexon's.
    [Fact]
    public void TestAWebToolRefusedForCreditsEndsTheTurn()
    {
        const string words = "Your credits and the company pool cannot pay for this call.";
        using var shop = SetupTools(true, new() { [SearchTool] = FakePlexon.Error(402, "credits_exhausted", words) });
        var fs = shop.Fake;
        fs.On("POST /api/v1/chat",
            FakePlexon.Stream(Hello, "data:[DONE]"),
            FakePlexon.Stream(ToolCallFrame("call_1", SearchTool, """{"query":"go release"}"""), "data:[DONE]"),
            FakePlexon.Error(402, "credits_exhausted", words));
        var v = shop.NewVisitor();
        v.Say("Hi");
        var before = v.History();

        var evs = v.Say("When was the latest Go released?");
        Assert.True(evs[^1].Type == "error" && evs[^1].Text == "The assistant is not available right now. Call the shop on 555 0142.", "events:\n" + Trace(evs));
        foreach (var ev in evs)
        {
            Assert.False((ev.Text ?? "").Contains("credits", StringComparison.Ordinal) || (ev.Text ?? "").Contains("pool", StringComparison.Ordinal), "Plexon's words reached the page: " + ev.Text);
        }
        Assert.Equal(Dump(before), Dump(v.History()));
    }

    private static string Dump(IReadOnlyList<Line> lines) => JsonSerializer.Serialize(lines.ToList(), ShopJson.Default.ListLine);

    // A tool the turn did not offer is never run, even when Plexon runs it: a server started
    // without -web never pays for a search the model asked for.
    [Fact]
    public void TestOnlyAToolTheTurnOfferedIsRun()
    {
        using var shop = SetupTools(false);
        var fs = shop.Fake;
        fs.On("POST /api/v1/chat",
            FakePlexon.Stream(ToolCallFrame("call_1", SearchTool, """{"query":"go release"}"""), "data:[DONE]"),
            FakePlexon.Stream("""data:{"type":"content","content":"I cannot look that up here."}""", "data:[DONE]"));
        var evs = shop.NewVisitor().Say("When was the latest Go released?");
        Assert.Equal("delta\ndone", Trace(evs));
        Assert.Empty(ToolCalls(fs));
        var tool = Messages(ChatRequests(fs)[1])[2];
        Assert.True(Str(tool, "tool_call_id") == "call_1" && Str(tool, "content") == "The tool is not available right now.", "the call was answered " + tool);
    }

    // An address from a tool that is not a plain web address never reaches the page, and an answer
    // that is a sentence, not JSON, holds no pages.
    [Fact]
    public void TestOnlyWebAddressesFromAToolReachThePage()
    {
        var text = """{"query":"rye","results":[{"title":"Bad","url":"javascript:alert(1)"},{"title":"Who","url":"https://user:pass@example.com/"},{"title":"Menu","url":"https://example.com/a","site_name":"Example"}]}""";
        var answer = JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["jsonrpc"] = "2.0",
            ["id"] = 2,
            ["result"] = new Dictionary<string, object> { ["content"] = new[] { new Dictionary<string, string> { ["type"] = "text", ["text"] = text } } },
        });
        using var shop = SetupTools(true, new() { [SearchTool] = FakePlexon.Json(200, answer) });
        var fs = shop.Fake;
        fs.On("POST /api/v1/chat",
            FakePlexon.Stream(ToolCallFrame("call_1", SearchTool, """{"query":"rye"}"""), "data:[DONE]"),
            FakePlexon.Stream("""data:{"type":"content","content":"Rye on Fridays."}""", "data:[DONE]"));
        var evs = shop.NewVisitor().Say("Is there rye?");
        var results = evs.FirstOrDefault(e => e.Type == "results");
        Assert.True(results is { Sources: [{ Url: "https://example.com/a" }] }, "events:\n" + Trace(evs));
        Assert.Empty(WebPages.ToolPages("query is empty. Send a few search words."));
    }

    // A null row in a web tool's answer is skipped: the tool call is already in the history by then.
    [Fact]
    public void TestANullRowInAToolAnswerIsSkipped()
    {
        var pages = WebPages.ToolPages("""{"results":[null,{"title":"A","url":"https://a.example/"}],"pages":[null,{"title":"B","url":"https://b.example/"}]}""");
        Assert.Equal(["https://a.example/", "https://b.example/"], pages.Select(p => p.Url));
    }

    // The page and the server must agree on the field and the switches' ids.
    [Fact]
    public async Task TestThePageSendsTheFieldTheServerReads()
    {
        using var shop = Setup();
        using var hc = shop.Client();
        var page = await hc.GetStringAsync("/app.js") + await hc.GetStringAsync("/index.html");
        foreach (var s in new[] { "one_call", "web-onecall", "web-deep" })
        {
            Assert.Contains(s, page, StringComparison.Ordinal);
        }
        foreach (var s in new[] { "read_urls", "web-search", "web-read" })
        {
            Assert.DoesNotContain(s, page, StringComparison.Ordinal);
        }
    }

    // A message sent with Search in one call holds Plexon's web tools and no tools: one call, the
    // history as words alone, and its own role.
    [Theory]
    [InlineData(false, """{"search":true,"read_urls":true}""")]
    [InlineData(true, """{"search":true,"read_urls":true,"deep":true}""")]
    public void TestAOneCallTurnSendsWebToolsAndNoTools(bool deep, string want)
    {
        using var shop = SetupTools(true);
        var fs = shop.Fake;
        fs.On("POST /api/v1/chat", FakePlexon.Stream(Hello, "data:[DONE]"));
        shop.NewVisitor().SayWith(Body("What is new in Go?", new { one_call = true, deep }));

        Assert.DoesNotContain(fs.Requests, r => r.Path == "/api/v1/mcp"); // a one-call turn cannot send tools, so it does not ask for them
        Assert.Single(ChatRequests(fs));
        var body = fs.Last().Json();
        Assert.Equal(want, body.GetProperty("web_tools").GetRawText());
        Assert.False(body.TryGetProperty("mcp_tools", out _), "a one-call turn sent tools");
        Assert.Equal(TestRoles.OneCall, Role(fs.Last()));
    }

    // When Plexon's tool list cannot be read, or comes back empty, the call holds no tool at all.
    // Its role names none and says nothing of what it cannot do: the server tells such a call that
    // it has no tools.
    [Theory]
    [InlineData("empty", false)]
    [InlineData("empty", true)]
    [InlineData("failed", false)]
    [InlineData("failed", true)]
    public void TestATurnWithNoToolsCarriesNoLineAboutTools(string list, bool web)
    {
        using var shop = new TestShop(web);
        var fs = shop.Fake;
        fs.On("POST /api/v1/mcp", list == "empty"
            ? FakePlexon.Json(200, """{"jsonrpc":"2.0","id":1,"result":{"ttlMs":3600000,"cacheScope":"public","tools":[]}}""")
            : FakePlexon.Text(200, "not json"));
        fs.On("POST /api/v1/chat", FakePlexon.Stream(Hello, "data:[DONE]"));

        shop.NewVisitor().Say("How many calories in a cinnamon bun?");
        Assert.False(fs.Last().Json().TryGetProperty("mcp_tools", out _), "tools were sent");
        var role = Role(fs.Last());
        Assert.Equal(TestRoles.NoTools, role);
        foreach (var s in TestRoles.LineAboutWhatItCannotDo.Append("plexon_"))
        {
            Assert.DoesNotContain(s, role, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task TestDeepSearchWithoutOneCallIsRefused()
    {
        using var shop = Setup(true);
        var v = shop.NewVisitor();
        foreach (var web in new object[] { new { deep = true }, new { deep = true, one_call = false } })
        {
            using var res = await v.Http.PostAsync("/api/chat", JsonContent(Body("x", web)));
            using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
            Assert.Equal(400, (int)res.StatusCode);
            Assert.Equal("Deep search needs Search in one call. Turn both on, or neither.", Str(doc.RootElement, "error"));
        }
        Assert.Empty(shop.Fake.Requests);
    }

    [Theory]
    [InlineData("webtools_client_search_stream.json", false, """
        step:Searching the web for "When was the latest stable version of Go released"
        step:Searching the web for "site:go.dev release history"
        step:Searching the web for "Go programming language latest release date 2026年3月16日"
        results:4
        delta
        cite:1+source
        cite:2+source
        delta
        cite:3+source
        delta
        done
        """)]
    [InlineData("webtools_client_deep_search_stream.json", true, """
        step:Searching the web for "Go latest stable release June 2025 release date official"
        results:4
        step:Opening 20210216t214745-dot-golang-org.appspot.com
        step:Searching the web for "site:go.dev/doc/devel/release go1.24.4 released 2025-06-05"
        results:1
        step:Opening go.dev
        step:Opening go.dev
        delta
        cite:1+source
        delta
        done
        """)]
    public void TestWebStepsResultsAndCitesReachThePageInOrder(string name, bool deep, string want)
    {
        // The reply of the first cites a page that is not among the results, a second one, then
        // the fourth result: they read 1, 2, 3.
        using var shop = Setup(true);
        shop.Fake.On("POST /api/v1/chat", WebStream(name));
        var evs = shop.NewVisitor().SayWith(Body("When was the latest Go released?", new { one_call = true, deep }));
        Assert.Equal(want.ReplaceLineEndings("\n"), Trace(evs));
        var first = evs.First(e => e.Type == "results").Sources![0];
        Assert.True(first.Title == "Release History" && first.Url.StartsWith("https://", StringComparison.Ordinal) && first.Site is not null && first.N == 0,
            "the first result = " + first);
        Assert.False(evs[^1].NoWeb, "a turn the web served was shown as not served");
    }

    // A source cited but not among the results is numbered from what the citation says of it; one
    // among the results keeps its title and site.
    [Fact]
    public void TestWebStepsResultsAndCitesReachThePageInOrder_CitedSources()
    {
        using var shop = Setup(true);
        shop.Fake.On("POST /api/v1/chat", WebStream("webtools_client_search_stream.json"));
        var evs = shop.NewVisitor().SayWith(Body("x", OneCall));
        var cited = new Dictionary<int, SourceView>();
        foreach (var ev in evs.Where(e => e.Type == "cite" && e.Source is not null))
        {
            Assert.Equal(ev.N, ev.Source!.N);
            cited[ev.N] = ev.Source;
        }
        Assert.True(cited[2].Url == "https://golang.google.cn/blog/go1.26" && cited[2].Title is not null, "source 2 = " + cited[2]);
        Assert.True(cited[3].Url == "https://oldstack-dot-golang-org.appspot.com/go.dev/doc/devel/release#1" && cited[3].Site is not null, "source 3 = " + cited[3]);
    }

    [Fact]
    public void TestACiteIsNotRepeatedAndOnlyWebAddressesPass()
    {
        using var shop = Setup(true);
        shop.Fake.On("POST /api/v1/chat", FakePlexon.Stream(
            """data:{"type":"web_tool","web_tool":{"tool":"read_url","action":"read_link","url":"https://www.example.com/menu?x=1"}}""",
            """data:{"type":"web_tool","web_tool":{"tool":"web_search","action":"find_in_page","query":"rye","url":"https://example.com/a"}}""",
            """data:{"type":"web_tool","web_tool":{"tool":"web_search","action":"open_page","url":"javascript:alert(1)"}}""",
            """data:{"type":"sources","sources":[{"title":"Bad","url":"javascript:alert(1)"},{"title":"Files","url":"ftp://example.com/a"},{"title":"Menu","url":"https://example.com/a","site_name":"Example"}]}""",
            """data:{"type":"content","content":"Rye "}""",
            """data:{"type":"citation","citation":{"url":"https://example.com/a","title":"Menu","cited_text":"Rye "}}""",
            """data:{"type":"citation","citation":{"url":"https://example.com/a","title":"Menu","cited_text":"Rye "}}""",
            """data:{"type":"citation","citation":{"url":"javascript:alert(1)","title":"Bad","cited_text":"Rye "}}""",
            """data:{"type":"content","content":"bread."}""",
            """data:{"type":"citation","citation":{"url":"https://example.com/a","title":"Menu","cited_text":"bread."}}""",
            """data:{"type":"usage","usage":{"total_tokens":10},"web":{"searches":0,"pages":0,"served":false}}""",
            "data:[DONE]"));
        var v = shop.NewVisitor();
        var evs = v.SayWith(Body("x", OneCall));
        Assert.Equal("""
            step:Reading www.example.com
            step:Looking in example.com for "rye"
            step:Opening a page
            results:1
            delta
            cite:1+source
            delta
            cite:1
            done
            """.ReplaceLineEndings("\n"), Trace(evs));
        Assert.Equal([new SourceView { Title = "Menu", Url = "https://example.com/a", Site = "Example, example.com" }], evs[3].Sources!);
        Assert.Equal(new SourceView { N = 1, Title = "Menu", Url = "https://example.com/a", Site = "Example, example.com" }, evs[5].Source);
        Assert.True(evs[^1].NoWeb, "a turn the web did not serve was not said so");
        // The note survives a reload.
        var h = v.History();
        Assert.True(h.Count == 2 && h[1].NoWeb, "history");
    }

    [Fact]
    public void TestHistoryGivesBackTheMarksWhileTheModelReadsPlainText()
    {
        using var shop = Setup(true);
        var fs = shop.Fake;
        fs.On("POST /api/v1/chat",
            WebStream("webtools_client_search_stream.json"),
            FakePlexon.Stream("""data:{"type":"content","content":"You are welcome."}""", "data:[DONE]"));
        var v = shop.NewVisitor();
        var shown = Shown(v.SayWith(Body("When was the latest Go released?", OneCall)));
        v.Say("Thanks");

        var h = v.History();
        Assert.Equal(4, h.Count);
        var reply = h[1];
        Assert.Equal(shown, reply.Text);
        Assert.Equal("[{239 1} {239 2} {317 3}]", Marks(reply.Marks));
        Assert.Equal([
            "1 https://go.googlesource.com/website/+/7a7f59d531aa75c41fc908545dc24623610b1ba6/_content/blog/go1.26.md#1",
            "2 https://golang.google.cn/blog/go1.26",
            "3 https://oldstack-dot-golang-org.appspot.com/go.dev/doc/devel/release#1",
        ], (reply.Sources ?? []).Select(s => s.N + " " + s.Url));
        // The other results come back unnumbered, in the order found.
        Assert.Equal([
            "0 https://tip.golang.org/doc/devel/release",
            "0 https://pkg.go.dev/github.com/percona/everest@v1.16.0-rc1/pkg/version_service?tab=versions#1",
            "0 https://go.dev/doc/devel/release?data=us",
        ], (reply.Results ?? []).Select(s => s.N + " " + s.Url));
        Assert.True(h[3].ViewIsEmpty, "a plain reply came back with web marks");
        Assert.Equal(shown, Str(Messages(fs.Last())[1], "content"));
    }

    // A mark's place is counted in UTF-16 code units, the page's way, and in the text the page is
    // shown: the two characters the page builds marks from are taken out before anything is
    // counted.
    [Theory]
    // c a f é, a space, an emoji of two units, a space: 8 units.
    [InlineData("café \U0001F600 ", 8, "café \U0001F600 rest")]
    [InlineData("a\uE000b\uE001 ", 3, "ab rest")]
    public void TestAMarkIsPlacedInTheTextThePageShows(string before, int at, string text)
    {
        using var shop = Setup(true);
        shop.Fake.On("POST /api/v1/chat", FakePlexon.Stream(
            ContentFrame(before),
            """data:{"type":"citation","citation":{"url":"https://example.com/a","title":"Menu"}}""",
            ContentFrame("rest"),
            "data:[DONE]"));
        var v = shop.NewVisitor();
        Assert.Equal(text, string.Concat(v.SayWith(Body("x", OneCall)).Select(e => e.Text)));
        var h = v.History();
        Assert.True(h.Count == 2 && h[1].Text == text, "history");
        Assert.Equal($"[{{{at} 1}}]", Marks(h[1].Marks));
    }

    /// <summary>Sends a chat body, reads its events until <paramref name="stopAt"/> says stop, and stops, as the page's Stop button does.</summary>
    internal static async Task<List<Event>> SayAndStopAsync(Visitor v, object body, Func<Event, bool> stopAt)
    {
        using var cts = new CancellationTokenSource();
        using var req = new HttpRequestMessage(HttpMethod.Post, "/api/chat") { Content = JsonContent(body) };
        using var res = await v.Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token);
        var seen = new List<Event>();
        using (var reader = new StreamReader(await res.Content.ReadAsStreamAsync(cts.Token)))
        {
            while (await reader.ReadLineAsync(cts.Token) is { } line)
            {
                if (!line.StartsWith("data: ", StringComparison.Ordinal))
                {
                    continue;
                }
                var ev = JsonSerializer.Deserialize(line["data: ".Length..], ShopJson.Default.Event)!;
                seen.Add(ev);
                if (stopAt(ev))
                {
                    await cts.CancelAsync(); // the customer presses stop
                    break;
                }
            }
        }
        return seen;
    }

    [Fact]
    public async Task TestAStoppedWebReplyKeepsWhatTheCustomerSaw()
    {
        using var shop = Setup(true);
        var fs = shop.Fake;
        fs.On("POST /api/v1/chat",
            // The model goes on writing until the customer stops it.
            FakePlexon.StreamUntilGone(
                """data:{"type":"sources","sources":[{"title":"Menu","url":"https://example.com/a","site_name":"Example"},{"title":"Hours","url":"https://example.com/b"}]}""",
                ContentFrame("Rye is baked on Fridays."),
                """data:{"type":"citation","citation":{"url":"https://example.com/a","title":"Menu"}}"""),
            FakePlexon.Stream("""data:{"type":"content","content":"You are welcome."}""", "data:[DONE]"));
        var v = shop.NewVisitor();

        var seen = await SayAndStopAsync(v, Body("Is there rye?", OneCall), ev => ev.Type == "cite");
        Assert.Equal("results:2\ndelta\ncite:1+source", Trace(seen));

        v.SayWhenFree(Body("Thanks"));
        var h = v.History();
        Assert.Equal(4, h.Count);
        var reply = h[1];
        Assert.Equal("Rye is baked on Fridays.", reply.Text);
        Assert.Equal("[{24 1}]", Marks(reply.Marks));
        Assert.Equal([new SourceView { N = 1, Title = "Menu", Url = "https://example.com/a", Site = "Example, example.com" }], reply.Sources!);
        Assert.True(reply.Results is [{ Url: "https://example.com/b" }], "results");
        var msgs = Messages(fs.Last());
        Assert.True(msgs.Length == 3 && Str(msgs[1], "content") == "Rye is baked on Fridays.", "the next call was sent " + fs.Last().BodyText);
    }

    // A turn stopped after a search keeps what the customer saw as one plain reply, drops the tool
    // traffic, and keeps the pages the search found.
    [Fact]
    public async Task TestAStoppedTurnWithToolMessagesKeepsWhatTheCustomerSaw()
    {
        using var shop = SetupTools(true);
        var fs = shop.Fake;
        fs.On("POST /api/v1/chat",
            FakePlexon.Stream("""data:{"type":"content","content":"Let me look."}""", ToolCallFrame("call_1", SearchTool, """{"query":"rye"}"""), "data:[DONE]"),
            FakePlexon.StreamUntilGone(ContentFrame("Rye is baked on Fridays.")),
            FakePlexon.Stream("""data:{"type":"content","content":"You are welcome."}""", "data:[DONE]"));
        var v = shop.NewVisitor();

        var seen = await SayAndStopAsync(v, Body("Is there rye?"), ev => ev.Type == "delta" && (ev.Text ?? "").StartsWith("Rye", StringComparison.Ordinal));
        Assert.Equal("delta\nstep:Searching the web for \"rye\"\nresults:5\ndelta\ndelta", Trace(seen));

        v.SayWhenFree(Body("Thanks"));
        Assert.Equal(["user:Is there rye?", "assistant:Let me look.\n\nRye is baked on Fridays.", "user:Thanks"], Messages(fs.Last()).Select(m => Words(m)));
        var h = v.History();
        Assert.True(h.Count == 4 && h[1].Text == "Let me look.\n\nRye is baked on Fridays." && h[1].Results is { Count: 5 }, "history");
    }

    // The history is plain text, so a later turn cannot see that a reply came from a one-call
    // search. Once one did, every later turn that can reach the web is told so, at the end of its
    // role, until a reset. A server without -web never says it.
    [Fact]
    public void TestTurnsAfterAOneCallSearchAreToldItStands()
    {
        using (var shop = SetupTools(true))
        {
            var fs = shop.Fake;
            fs.On("POST /api/v1/chat",
                FakePlexon.Stream(Hello, "data:[DONE]"),
                WebStream("webtools_client_search_stream.json"),
                FakePlexon.Stream("""data:{"type":"content","content":"Yes."}""", "data:[DONE]"));
            var v = shop.NewVisitor();
            v.Say("Hi");
            v.SayWith(Body("When was the latest Go released?", OneCall));
            v.Say("Are you sure?");
            v.SayWith(Body("Search again", OneCall));
            v.Reset();
            v.Say("Hi again");

            var want = new[] { TestRoles.AllTools, TestRoles.OneCall, TestRoles.AllTools + "\n" + TestRoles.EarlierWeb, TestRoles.OneCall + "\n" + TestRoles.EarlierWeb, TestRoles.AllTools };
            var chats = ChatRequests(fs);
            for (var i = 0; i < want.Length; i++)
            {
                Assert.True(want[i] == Role(chats[i]), $"turn {i + 1}: the role:\n{Role(chats[i])}\nwant:\n{want[i]}");
            }
        }

        // Without -web there is no one-call turn, whatever the body asks for.
        using (var shop = SetupTools(false))
        {
            var fs = shop.Fake;
            fs.On("POST /api/v1/chat", WebStream("webtools_client_search_stream.json"), FakePlexon.Stream("""data:{"type":"content","content":"Yes."}""", "data:[DONE]"));
            var v = shop.NewVisitor();
            v.SayWith(Body("When was the latest Go released?", OneCall));
            v.Say("Are you sure?");
            foreach (var r in ChatRequests(fs))
            {
                Assert.Equal(TestRoles.Todays, Role(r));
            }
        }
    }

    [Fact]
    public void TestAWebTurnSendsTheHistoryAsWordsAlone()
    {
        using var shop = Setup(true);
        var fs = shop.Fake;
        fs.On("POST /api/v1/mcp", FakePlexon.Json(200, NutritionAnswer));
        fs.On("POST /api/v1/chat",
            FakePlexon.Stream("""data:{"type":"content","content":"Let me check."}""", """data:{"type":"tool_call","tool_id":"call_1","name":"plexon_nutrition","args":"{}"}""", "data:[DONE]"),
            FakePlexon.Stream("""data:{"type":"content","content":"About 370 kcal."}""", """data:{"type":"reasoning_items","reasoning_items":[{"id":"r1"}]}""", "data:[DONE]"),
            FakePlexon.Stream("""data:{"type":"tool_call","tool_id":"call_2","name":"plexon_nutrition","args":"{}"}""", "data:[DONE]"),
            FakePlexon.Stream("""data:{"type":"content","content":"About 250 kcal."}""", "data:[DONE]"),
            FakePlexon.Stream("""data:{"type":"content","content":"Go 1.26."}""", "data:[DONE]"),
            FakePlexon.Stream("""data:{"type":"content","content":"Sure."}""", "data:[DONE]"));
        var v = shop.NewVisitor();
        v.Say("How many calories in a cinnamon bun?");
        v.Say("And a filter coffee?");
        v.SayWith(Body("What is new in Go?", OneCall));
        v.Say("Thanks");

        var reqs = ChatRequests(fs);
        // A tool result is left out, and so is an answer that only called a tool; one with words
        // keeps its words, and a kept answer goes without its reasoning.
        Assert.Equal([
            "user:How many calories in a cinnamon bun?",
            "assistant:Let me check.",
            "assistant:About 370 kcal.",
            "user:And a filter coffee?",
            "assistant:About 250 kcal.",
            "user:What is new in Go?",
        ], Messages(reqs[4]).Select(m => Words(m, reasoning: true)));
        // The session kept it all: the next turn with tools sends the calls and their results again.
        Assert.Equal([
            "user:How many calories in a cinnamon bun?",
            "assistant:Let me check. +calls",
            "tool:cinnamon bun, 100 g: 370 kcal",
            "assistant:About 370 kcal. +reasoning",
            "user:And a filter coffee?",
            "assistant:<nil> +calls",
            "tool:cinnamon bun, 100 g: 370 kcal",
            "assistant:About 250 kcal.",
            "user:What is new in Go?",
            "assistant:Go 1.26.",
            "user:Thanks",
        ], Messages(reqs[5]).Select(m => Words(m, reasoning: true)));
    }

    // After a reset nothing of the old conversation shows: no marks under an index a new reply
    // took. The new turn uses a tool, so its replies sit where the old web reply sat without being
    // written through KeepView, and only the reset can clear the old view.
    [Fact]
    public void TestAResetLeavesNoMarksBehind()
    {
        using var shop = Setup(true);
        var fs = shop.Fake;
        fs.On("POST /api/v1/mcp", FakePlexon.Json(200, NutritionAnswer));
        fs.On("POST /api/v1/chat",
            WebStream("webtools_client_search_stream.json"),
            FakePlexon.Stream("""data:{"type":"content","content":"Let me check."}""", """data:{"type":"tool_call","tool_id":"call_1","name":"plexon_nutrition","args":"{}"}""", "data:[DONE]"),
            FakePlexon.Stream("""data:{"type":"content","content":"About 370 kcal."}""", "data:[DONE]"));
        var v = shop.NewVisitor();

        v.SayWith(Body("When was the latest Go released?", OneCall));
        var h = v.History();
        Assert.True(h.Count == 2 && h[1].Marks is { Count: > 0 }, "the web reply left no marks to clear");
        v.Reset();

        v.Say("How many calories in a cinnamon bun?");
        h = v.History();
        Assert.True(h.Count == 2 && h[1].Text == "Let me check.\n\nAbout 370 kcal.", "history");
        Assert.All(h, l => Assert.True(l.ViewIsEmpty, "a line kept the old web view"));
    }

    [Fact]
    public void TestAFailedTurnLeavesNoMarksBehind()
    {
        using var shop = Setup(true);
        shop.Fake.On("POST /api/v1/chat",
            FakePlexon.Stream(
                """data:{"type":"sources","sources":[{"title":"Menu","url":"https://example.com/a"}]}""",
                """data:{"type":"content","content":"Rye "}""",
                """data:{"type":"citation","citation":{"url":"https://example.com/a","cited_text":"Rye "}}""",
                """data:{"type":"error","error":"upstream reset","kind":"server_restarting","status":503,"is_done":true}"""),
            FakePlexon.Stream(Hello, "data:[DONE]"));
        var v = shop.NewVisitor();

        var evs = v.SayWith(Body("y", OneCall));
        Assert.Equal("error", evs[^1].Type);
        v.Say("z");
        var h = v.History();
        Assert.True(h.Count == 2 && h[1].Text == "Hello." && h[1].ViewIsEmpty, "history");
    }
}
