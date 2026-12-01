using System.Net.Sockets;
using static CompanyChat.Tests.Wire;

namespace CompanyChat.Tests;

/// <summary>The turn, the history and the pictures: the first half of the Go example's main_test.go.</summary>
public sealed class ChatTests
{
    [Fact]
    public void TestTwoTurnsSendTheWholeHistoryUnderOneHandle()
    {
        using var shop = Setup();
        var fs = shop.Fake;
        fs.On("POST /api/v1/chat",
            FakePlexon.Stream("""data:{"type":"content","content":"We open "}""", """data:{"type":"content","content":"at 7:00."}""",
                """data:{"type":"usage","usage":{"prompt_tokens":3476,"completion_tokens":20,"total_tokens":3496}}""",
                """data:{"type":"metered","metered":{"cost":0,"cost_microcredits":181760,"rate_card":"peak","purchased":0,"pool":19515}}""", "data:[DONE]"),
            FakePlexon.Stream("""data:{"type":"content","content":"Closed on Sunday."}""", "data:[DONE]"));
        var v = shop.NewVisitor();

        var evs = v.Say("When are you open?");
        Assert.True(evs.Count == 3 && evs[0].Text == "We open " && evs[1].Text == "at 7:00." && evs[2].Type == "done" && evs[2].Tokens == 3496 && evs[2].Cost == 0.18176,
            "events = " + Trace(evs));
        v.Say("And on Sunday?");

        var reqs = ChatRequests(fs);
        var (first, second) = (reqs[0], reqs[1]);
        var handle = first.Header("X-Plexon-Handle");
        Assert.True(handle is not null && handle.StartsWith("web-", StringComparison.Ordinal) && second.Header("X-Plexon-Handle") == handle,
            $"handles {handle} and {second.Header("X-Plexon-Handle")}");
        Assert.Equal("Bearer " + TestShop.TestKey, first.Header("Authorization"));
        var body = second.Json();
        var msgs = Messages(second);
        Assert.True(msgs.Length == 3 && Str(msgs[1], "content") == "We open at 7:00." && Str(msgs[2], "content") == "And on Sunday?",
            "the second call did not carry the history: " + second.BodyText);
        Assert.Contains("Crumb & Kettle", Str(body, "persona_system_prompt"), StringComparison.Ordinal);
        Assert.True(body.GetProperty("flags").GetProperty("disable_system_prompts").GetBoolean(), "the shop's role was not sent");
        var h = v.History();
        Assert.True(h.Count == 4 && h[3].Text == "Closed on Sunday." && h[3].Role == "assistant", "history: " + h.Count);

        // Another browser is another customer with an empty history.
        Assert.Empty(shop.NewVisitor().History());
    }

    [Fact]
    public void TestAFailedTurnLeavesNoTraceAndHidesPlexonsWords()
    {
        using var shop = Setup();
        var fs = shop.Fake;
        fs.On("POST /api/v1/chat",
            FakePlexon.Error(402, "credits_exhausted", "Your credits and the company pool cannot pay for this call."),
            FakePlexon.Stream("""data:{"type":"content","content":"Half an ans"}""", """data:{"type":"error","error":"upstream reset","kind":"server_restarting","status":503,"is_done":true}"""),
            FakePlexon.Stream("""data:{"type":"content","content":"Hello."}""", "data:[DONE]"));
        var v = shop.NewVisitor();

        var evs = v.Say("Hi");
        Assert.True(evs.Count == 1 && evs[0].Type == "error" && !evs[0].Text!.Contains("credits", StringComparison.Ordinal) && evs[0].Text!.Contains("not available", StringComparison.Ordinal),
            "events = " + Trace(evs));
        Assert.Empty(v.History());

        evs = v.Say("Hi again");
        var last = evs[^1];
        Assert.True(last.Type == "error" && last.Text!.Contains("busy", StringComparison.Ordinal) && !last.Text.Contains("upstream", StringComparison.Ordinal), "events = " + Trace(evs));
        Assert.Empty(v.History());

        v.Say("Third time");
        Assert.Single(Messages(fs.Last()));
    }

    [Fact]
    public async Task TestBadMessagesAndTheKeyNeverReachThePage()
    {
        using var shop = Setup();
        var v = shop.NewVisitor();
        foreach (var body in new[] { """{"message":"   "}""", "not json", "{\"message\":\"" + new string('a', CompanyChat.Shop.MaxMessageLen + 1) + "\"}" })
        {
            Assert.Equal(400, v.Post(body));
        }
        Assert.Empty(shop.Fake.Requests);
        foreach (var path in new[] { "/", "/app.js", "/style.css", "/vendor/marked.umd.js", "/vendor/purify.min.js" })
        {
            using var res = await v.Http.GetAsync(path);
            var text = await res.Content.ReadAsStringAsync();
            Assert.True(res.StatusCode == System.Net.HttpStatusCode.OK && !text.Contains("plx_c_", StringComparison.Ordinal), $"{path}: status {res.StatusCode}, or it carries a key");
        }
    }

    [Fact]
    public void TestANutritionQuestionRunsTheHostedToolBetweenTwoCalls()
    {
        using var shop = Setup();
        var fs = shop.Fake;
        fs.On("POST /api/v1/mcp", FakePlexon.Json(200, NutritionAnswer));
        fs.On("POST /api/v1/chat",
            FakePlexon.Stream(
                """data:{"type":"content","content":"Let me check."}""",
                """data:{"type":"tool_call","tool_id":"call_1","name":"plexon_nutrition","args":"{\"items\":[{\"name\":\"cinnamon bun\","}""",
                """data:{"type":"tool_call","tool_id":"call_1","name":"plexon_nutrition","args":"\"grams\":100}]}"}""",
                """data:{"type":"usage","usage":{"total_tokens":3500}}""",
                """data:{"type":"metered","metered":{"cost":0,"cost_microcredits":100000,"rate_card":"peak","purchased":0}}""", "data:[DONE]"),
            FakePlexon.Stream(
                """data:{"type":"content","content":"About 370 kcal for a typical bun."}""",
                """data:{"type":"usage","usage":{"total_tokens":3700}}""",
                """data:{"type":"metered","metered":{"cost":0,"cost_microcredits":50000,"rate_card":"peak","purchased":0}}""", "data:[DONE]"));
        var v = shop.NewVisitor();

        var evs = v.Say("How many calories in a cinnamon bun?");
        Assert.Equal("delta tool delta delta done", string.Join(" ", evs.Select(e => e.Type)));
        var text = string.Concat(evs.Select(e => e.Text));
        Assert.Equal("Let me check.\n\nAbout 370 kcal for a typical bun.", text);
        Assert.True(evs[^1].Tokens == 7200 && evs[^1].Cost == 0.15, "the turn's cost must add up both calls");

        var chats = ChatRequests(fs);
        var calls = ToolCalls(fs);
        Assert.True(chats.Count == 2 && calls.Count == 1, $"{chats.Count} chat calls and {calls.Count} tool calls");
        Assert.Equal(["plexon_nutrition"], ToolNames(chats[0]));
        var args = calls[0].Json().GetProperty("params").GetProperty("arguments");
        Assert.Equal("cinnamon bun", Str(args.GetProperty("items")[0], "name"));
        var msgs = Messages(chats[1]);
        Assert.Equal(3, msgs.Length);
        var (asst, tool) = (msgs[1], msgs[2]);
        Assert.True(Str(asst, "role") == "assistant" && asst.GetProperty("tool_calls").GetArrayLength() == 1 && Str(tool, "role") == "tool"
            && Str(tool, "tool_call_id") == "call_1" && Str(tool, "content") == "cinnamon bun, 100 g: 370 kcal", "messages = " + chats[1].BodyText);

        // The page's transcript shows words only, never the tool traffic, and the turn as one
        // reply, the way the live page showed it.
        var h = v.History();
        Assert.True(h.Count == 2 && h[1].Text == text, "history");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TestAToolThatFailsStillGetsAnAnswerAndTheLoopEnds(bool web)
    {
        var role = web ? TestRoles.AllTools : TestRoles.Todays;
        var refused = FakePlexon.Error(429, "rate_limited", "Too many calls.", "Retry-After: 1");
        using var shop = SetupTools(web, new() { ["plexon_nutrition"] = refused });
        var fs = shop.Fake;
        // A model that never stops asking for the tool.
        fs.On("POST /api/v1/chat", FakePlexon.Stream("""data:{"type":"tool_call","tool_id":"call_1","name":"plexon_nutrition","args":"{}"}""", "data:[DONE]"));
        var v = shop.NewVisitor();

        var evs = v.Say("Calories?");
        Assert.Equal("error", evs[^1].Type);
        var chats = ChatRequests(fs);
        var max = CompanyChat.Shop.MaxToolRounds;
        Assert.Equal(max + 1, chats.Count);
        var last = chats[max];
        Assert.False(last.Json().TryGetProperty("mcp_tools", out _), "the last round still offered tools");
        // The last round keeps the turn's role and is told to answer; every round before it sends
        // the turn's role as it is.
        Assert.Equal(role + "\nNo more lookups on this turn: answer from what you already have.", Role(last));
        Assert.Equal(role, Role(chats[max - 1]));
        var second = Messages(chats[1]);
        Assert.True(Str(second[2], "role") == "tool" && Str(second[2], "content")!.Contains("not available", StringComparison.Ordinal),
            "a failed tool call was left unanswered: " + chats[1].BodyText);
        Assert.Empty(v.History());
    }

    [Fact]
    public void TestAnAttachedPictureReachesTheModelAsAPicture()
    {
        using var shop = Setup();
        var fs = shop.Fake;
        fs.On("POST /api/v1/chat", FakePlexon.Stream("""data:{"type":"content","content":"A plate of beef and cabbage."}""", "data:[DONE]"));
        var v = shop.NewVisitor();

        Assert.Equal(200, v.Post(new { message = "What are the macros of this?", images = new[] { TinyPng } }));
        var parts = Messages(ChatRequests(fs)[0])[0].GetProperty("content");
        Assert.Equal(2, parts.GetArrayLength());
        var (text, pic) = (parts[0], parts[1]);
        Assert.True(Str(text, "type") == "text" && Str(text, "text") == "What are the macros of this?" && Str(pic, "type") == "image_url"
            && Str(pic.GetProperty("image_url"), "url") == TinyPng, "parts = " + parts);

        // A picture with no words is a message too.
        Assert.Equal(200, v.Post(new { message = "  ", images = new[] { TinyPng } }));

        var h = v.History();
        Assert.True(h.Count == 4 && h[0].Images is [TinyPng] && h[0].Text == "What are the macros of this?" && h[2].Images is { Count: 1 } && h[2].Text == "",
            "the transcript lost the pictures");
    }

    [Fact]
    public void TestAPictureLinkInTheMessageIsSentAsAPicture()
    {
        var fetched = new List<string>();
        using var shop = new TestShop(false, (link, _) =>
        {
            lock (fetched)
            {
                fetched.Add(link);
            }
            return Task.FromResult(TinyPng);
        });
        var fs = shop.Fake;
        fs.On("POST /api/v1/mcp", FakePlexon.Json(200, ToolList));
        fs.On("POST /api/v1/chat", FakePlexon.Stream("""data:{"type":"content","content":"Beef and cabbage."}""", "data:[DONE]"));
        var v = shop.NewVisitor();

        var link = "https://example.com/wp-content/uploads/2026/02/Beef-Cabbage-Skillet-04.JPG?w=800";
        var evs = v.Say("Give me the macros of " + link + " please, and see https://example.com/page too");
        Assert.True(evs[0].Type == "picture" && evs[0].Text == TinyPng, "the page was not shown the picture: " + evs[0].Type);
        Assert.Equal([link], fetched);
        var parts = Messages(ChatRequests(fs)[0])[0].GetProperty("content");
        Assert.Equal(2, parts.GetArrayLength());
        // The model gets the picture itself, never the link to fetch.
        Assert.True(Str(parts[1], "type") == "image_url" && Str(parts[1].GetProperty("image_url"), "url") == TinyPng, "parts = " + parts);
        Assert.Contains(link, Str(parts[0], "text"), StringComparison.Ordinal);
    }

    [Fact]
    public void TestALinkThatCannotBeOpenedCostsNothing()
    {
        using var shop = new TestShop(false, (_, _) => throw new HttpRequestException("403 Forbidden"));
        shop.Fake.On("POST /api/v1/mcp", FakePlexon.Json(200, ToolList));
        var v = shop.NewVisitor();
        Assert.Equal(422, v.Post(new { message = "Macros of https://example.com/plate.jpg" }));
        Assert.Empty(shop.Fake.Requests);
        Assert.Empty(v.History());
    }

    // A customer picks the link, so the download must not reach this server's own network.
    [Fact]
    public async Task TestPictureDownloadsStayOnThePublicInternet()
    {
        foreach (var (addr, isPublic) in new (string, bool)[]
        {
            ("93.184.216.34:443", true),
            ("[2606:2800:220:1::1]:443", true),
            ("127.0.0.1:443", false),
            ("[::1]:443", false),
            ("10.0.0.5:443", false),
            ("192.168.1.10:443", false),
            ("172.16.0.1:443", false),
            ("169.254.169.254:80", false), // a cloud metadata address
            ("100.64.0.1:443", false),
            ("[::ffff:127.0.0.1]:443", false),
            ("0.0.0.0:443", false),
            ("[fd00::1]:443", false),
            ("224.0.0.1:443", false), // IPv4 multicast
            ("[fe80::1]:443", false),
            ("[ff02::1]:443", false),
            ("[::]:443", false),
            ("[::ffff:10.0.0.1]:443", false),
        })
        {
            Assert.True(Pictures.IsPublic(System.Net.IPEndPoint.Parse(addr).Address) == isPublic, $"{addr}: public = {isPublic}");
        }

        // A local server the download must never reach.
        using var local = new TcpListener(System.Net.IPAddress.Loopback, 0);
        local.Start();
        var port = ((System.Net.IPEndPoint)local.LocalEndpoint).Port;
        foreach (var link in new[] { $"https://127.0.0.1:{port}/a.png", $"https://localhost:{port}/a.png" })
        {
            await Assert.ThrowsAnyAsync<Exception>(() => Pictures.FetchPublicPictureAsync(link, CancellationToken.None));
        }
        Assert.False(local.Pending(), "the download reached a local server");

        // A link that is not https is refused before any connection. The client here fails the test
        // when it is reached, so a missing check never sends a request off this machine.
        var guard = new NeverSent();
        using var never = new HttpClient(guard);
        foreach (var link in new[] { "http://example.com/a.png", "file:///etc/passwd", "https:///a.png" })
        {
            var e = await Assert.ThrowsAsync<ArgumentException>(() => Pictures.FetchPublicPictureAsync(never, link, CancellationToken.None));
            Assert.Equal("link", e.ParamName);
        }
        Assert.True(guard.Reached.IsEmpty, "the download was sent: " + string.Join(", ", guard.Reached));
    }

    /// <summary>A handler that fails the test when a request reaches it, and sends nothing anywhere.</summary>
    private sealed class NeverSent : HttpMessageHandler
    {
        public System.Collections.Concurrent.ConcurrentQueue<string> Reached { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Reached.Enqueue(request.RequestUri?.ToString() ?? "");
            throw new Xunit.Sdk.XunitException("the download reached the network: " + request.RequestUri);
        }
    }

    // One turn at a time per customer: a second message while a turn runs answers 409.
    [Fact]
    public async Task TestASecondTurnWhileOneRunsIsRefused()
    {
        using var shop = Setup();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var answer = FakePlexon.Stream("""data:{"type":"content","content":"We open at 7:00."}""", "data:[DONE]");
        var calls = 0;
        shop.Fake.On("POST /api/v1/chat", async (req, ct) =>
        {
            // Only the first turn waits: a second one that got through answers at once, and the
            // test reads its 200 instead of hanging.
            if (Interlocked.Increment(ref calls) == 1)
            {
                entered.TrySetResult();
                await release.Task.WaitAsync(ct);
            }
            return await answer(req, ct);
        });
        var v = shop.NewVisitor();
        Assert.Empty(v.History()); // the session's cookie, so both messages are one customer's

        var first = v.Http.PostAsync("/api/chat", JsonContent(new { message = "When are you open?" }));
        await entered.Task;
        using (var second = await v.Http.PostAsync("/api/chat", JsonContent(new { message = "Hello?" })))
        {
            Assert.Equal(409, (int)second.StatusCode);
        }
        release.SetResult();
        using var res = await first;
        Assert.Equal(200, (int)res.StatusCode);
        Assert.Contains("We open at 7:00.", await res.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Single(ChatRequests(shop.Fake));
    }

    [Fact]
    public void TestBadPicturesAreRefusedBeforeAnythingIsSent()
    {
        using var shop = Setup();
        var v = shop.NewVisitor();
        foreach (var (name, images) in new (string, string[])[]
        {
            ("not a picture", ["data:text/html;base64,PGI+aGk8L2I+"]),
            ("a link as image", ["https://example.com/a.png"]),
            ("not base64", ["data:image/png;base64,@@@"]),
            ("empty", ["data:image/png;base64,"]),
            ("too many", [TinyPng, TinyPng, TinyPng, TinyPng]),
            ("a null", [null!]),
        })
        {
            Assert.True(v.Post(new { message = "Look", images }) == 400, name);
        }
        Assert.Empty(shop.Fake.Requests);
    }
}
