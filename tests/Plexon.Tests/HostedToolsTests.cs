using System.Text.Json;
using Plexon.Tests.Fake;
using static Plexon.Tests.ErrorTests;

namespace Plexon.Tests;

/// <summary>
/// Go's tools_test.go and TestHostedTools of money_test.go, with their wire scripts and testdata
/// unchanged, and the cache's clock and the argument checks of the C# port.
/// </summary>
public class HostedToolsTests
{
    private const string Route = "POST /api/v1/mcp";

    private static JsonElement Json(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }

    /// <summary>
    /// Reads one of the server's pinned hosted tool answers under testdata (a whole JSON-RPC
    /// response) and answers it with its result's first content text, when it has one.
    /// </summary>
    private static (string Body, string Text) Golden(string name)
    {
        var body = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "testdata", name));
        var text = "";
        var root = Json(body);
        if (root.GetProperty("result").TryGetProperty("content", out var content) && content.GetArrayLength() > 0)
        {
            text = content[0].GetProperty("text").GetString()!;
        }
        return (body, text);
    }

    /// <summary>Two JSON values are equal: the same kind, and the same members in any order.</summary>
    private static bool JsonEqual(JsonElement a, JsonElement b)
    {
        if (a.ValueKind != b.ValueKind)
        {
            return false;
        }
        switch (a.ValueKind)
        {
            case JsonValueKind.Object:
                {
                    var am = a.EnumerateObject().ToDictionary(p => p.Name, p => p.Value);
                    var bm = b.EnumerateObject().ToDictionary(p => p.Name, p => p.Value);
                    return am.Count == bm.Count && am.All(p => bm.TryGetValue(p.Key, out var v) && JsonEqual(p.Value, v));
                }
            case JsonValueKind.Array:
                return a.GetArrayLength() == b.GetArrayLength() && a.EnumerateArray().Zip(b.EnumerateArray()).All(p => JsonEqual(p.First, p.Second));
            case JsonValueKind.String:
                return a.GetString() == b.GetString();
            case JsonValueKind.Number:
                return a.GetDecimal() == b.GetDecimal();
            default:
                return true;
        }
    }

    /// <summary>A clock a test moves by hand.</summary>
    private sealed class ManualTime(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    // Go's TestHostedToolsDecodesTheWebToolsList.
    [Fact]
    public async Task HostedTools_DecodesTheWebToolsList()
    {
        using var fs = new FakeServer();
        var (list, _) = Golden("hosted_web_tools_list.json");
        fs.On(Route, FakeServer.Json(200, list));
        var want = Json(list).GetProperty("result").GetProperty("tools");
        using var c = fs.NewClient(CompanyKey);
        var acct = c.Account("cust-4821");

        for (var round = 0; round < 2; round++)
        {
            // The second read comes from the cache the real ttlMs allows.
            var tools = await acct.GetHostedToolsAsync();
            var names = new List<string>();
            for (var i = 0; i < tools.Count; i++)
            {
                var tl = tools[i];
                names.Add(tl.Name);
                Assert.False(string.IsNullOrEmpty(tl.Description), $"{tl.Name} has no description");
                var chat = Json(PlexonJson.ToText(tl.ToTool(), PlexonJsonContext.Default.Tool));
                Assert.Equal(tl.Name, chat.GetProperty("name").GetString());
                Assert.True(JsonEqual(chat.GetProperty("inputSchema"), want[i].GetProperty("inputSchema")),
                    $"{tl.Name} in the chat shape: {chat}");
            }
            Assert.Equal(want.EnumerateArray().Select(w => w.GetProperty("name").GetString()!), names);
            foreach (var w in new[] { "plexon_nutrition", "plexon_read_url", "plexon_web_search" })
            {
                Assert.Contains(w, names);
            }
            CheckKnowledgeTool(tools, Account.KnowledgeSearchTool, ["max_results", "queries", "query", "stores"], ["query"]);
            CheckKnowledgeTool(tools, Account.KnowledgeReadTool, ["after", "before", "document", "max_chars", "page", "ref", "store"], []);
        }
        Assert.Single(fs.Requests);
    }

    /// <summary>
    /// Fails unless the list holds the named tool with exactly these arguments, of which exactly
    /// these are required. The list is the server's own file, so a renamed tool or argument turns
    /// this red.
    /// </summary>
    private static void CheckKnowledgeTool(IReadOnlyList<HostedTool> tools, string name, string[] args, string[] required)
    {
        var tool = Assert.Single(tools, t => t.Name == name);
        var schema = Json(PlexonJson.ToText(tool.ToTool(), PlexonJsonContext.Default.Tool)).GetProperty("inputSchema");
        Assert.Equal(args, schema.GetProperty("properties").EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
        var got = schema.TryGetProperty("required", out var r) ? r.EnumerateArray().Select(e => e.GetString()!).ToArray() : [];
        Assert.Equal(required, got);
    }

    // Go's TestCallHostedWebTools.
    [Theory]
    [InlineData("plexon_web_search", "hosted_web_search_result.json", """{"count":3,"query":"go release history"}""")]
    [InlineData("plexon_read_url", "hosted_read_url_result.json", """{"max_chars":2000,"urls":["https://example.com/a","https://example.com/b","https://example.com/missing"]}""")]
    public async Task CallHostedWebTools(string tool, string golden, string args)
    {
        using var fs = new FakeServer();
        var (body, text) = Golden(golden);
        fs.On(Route, FakeServer.Json(200, body));
        using var c = fs.NewClient(CompanyKey);

        var output = await c.Account("cust-4821").CallHostedToolAsync(tool, Json(args));
        Assert.False(output.IsError);
        Assert.NotEqual("", text);
        Assert.Equal(text, output.Text);
        var fromText = Json(output.Text);
        Assert.NotNull(output.StructuredContent);
        Assert.True(JsonEqual(fromText, output.StructuredContent!.Value), "the structured content is not the value of the text");

        var sent = fs.Last();
        Assert.Equal("tools/call", sent.Header("Mcp-Method"));
        Assert.Equal(tool, sent.Header("Mcp-Name"));
        Assert.Equal("2026-07-28", sent.Header("MCP-Protocol-Version"));
        Assert.Equal("cust-4821", sent.Header("X-Plexon-Handle"));
        var p = sent.Json().GetProperty("params");
        Assert.Equal(tool, p.GetProperty("name").GetString());
        Assert.Equal(args, p.GetProperty("arguments").GetRawText());
    }

    // Go's TestRunToolCallForwardsAWebSearch.
    [Fact]
    public async Task RunToolCall_ForwardsAWebSearch()
    {
        using var fs = new FakeServer();
        var (body, text) = Golden("hosted_web_search_result.json");
        fs.On(Route, FakeServer.Json(200, body));
        using var c = fs.NewClient(CompanyKey);

        var call = new ToolCall { Id = "call_7", Type = "function", Function = new FunctionCall { Name = "plexon_web_search", Arguments = """{"query":"go release history"}""" } };
        var msg = await c.Account("cust-4821").RunToolCallAsync(call);
        Assert.Equal(Role.Tool, msg.Role);
        Assert.Equal("call_7", msg.ToolCallId);
        Assert.Equal("plexon_web_search", msg.Name);
        Assert.Equal(text, msg.Content.Text);
        Assert.Equal("plexon_web_search", fs.Last().Header("Mcp-Name"));
    }

    // Go's TestAWebToolRefusedBeforeItRuns. The C# form of errors.Is is the key.
    [Theory]
    [InlineData(402, ErrorKey.CreditsExhausted, "You have no credits left. Buy credits to continue.", false)]
    [InlineData(429, ErrorKey.CreditsInUse, "Every credit is held by calls still running.", true)]
    [InlineData(403, ErrorKey.FeatureNotIncluded, "This tool is for pay as you go accounts.", false)]
    public async Task AWebToolRefusedBeforeItRuns(int status, string key, string message, bool retryable)
    {
        using var fs = new FakeServer();
        fs.On(Route, FakeServer.Error(status, key, message));
        using var c = fs.NewClient(CompanyKey);
        var acct = c.Account("cust-4821");

        void Check(PlexonException e)
        {
            Assert.Equal(status, e.Status);
            Assert.Equal(key, e.Key);
            Assert.Equal(message, e.Message);
            Assert.Equal(retryable, e.Retryable);
        }

        Check(await Assert.ThrowsAsync<PlexonException>(() => acct.CallHostedToolAsync("plexon_read_url", Json("""{"urls":["https://example.com"]}"""))));

        var call = new ToolCall { Id = "call_1", Type = "function", Function = new FunctionCall { Name = "plexon_web_search", Arguments = """{"query":"bakery opening hours"}""" } };
        // A refusal is thrown, never turned into a tool message.
        Check(await Assert.ThrowsAsync<PlexonException>(() => acct.RunToolCallAsync(call)));
    }

    // Go's TestAWebToolErrorResultIsStillAToolMessage.
    [Fact]
    public async Task AWebToolErrorResultIsStillAToolMessage()
    {
        using var fs = new FakeServer();
        fs.On(Route, FakeServer.Json(200, """{"jsonrpc":"2.0","id":1,"result":{"content":[{"type":"text","text":"urls is empty. Send 1 to 5 addresses."}],"isError":true}}"""));
        using var c = fs.NewClient(CompanyKey);

        var call = new ToolCall { Id = "call_2", Type = "function", Function = new FunctionCall { Name = "plexon_read_url", Arguments = """{"urls":[]}""" } };
        var msg = await c.Account("cust-4821").RunToolCallAsync(call);
        Assert.Equal(Role.Tool, msg.Role);
        Assert.Equal("call_2", msg.ToolCallId);
        Assert.Equal("plexon_read_url", msg.Name);
        Assert.Equal("urls is empty. Send 1 to 5 addresses.", msg.Content.Text);
    }

    // Go's TestHostedTools (money_test.go).
    [Fact]
    public async Task HostedTools()
    {
        using var fs = new FakeServer();
        fs.On(Route,
            FakeServer.Json(200, """{"jsonrpc":"2.0","id":1,"result":{"ttlMs":3600000,"cacheScope":"public","tools":[{"name":"plexon_nutrition","description":"Looks up foods.","inputSchema":{"type":"object"},"outputSchema":{"type":"object"}}]}}"""),
            FakeServer.Json(200, """{"jsonrpc":"2.0","id":2,"result":{"content":[{"type":"text","text":"send at most 32 items in one call; split a longer list"}],"isError":true}}"""),
            FakeServer.Json(200, """{"jsonrpc":"2.0","id":3,"error":{"code":-32603,"message":"the tool failed"}}"""),
            FakeServer.Json(400, """{"jsonrpc":"2.0","id":4,"error":{"code":-32602,"message":"unknown tool"}}"""),
            FakeServer.Error(429, "rate_limited", "Too many calls.", "Retry-After: 1"));
        using var c = fs.NewClient(CompanyKey);
        var acct = c.Account("cust-4821");

        for (var round = 0; round < 2; round++)
        {
            // The second read comes from the client's cache.
            var tools = await acct.GetHostedToolsAsync();
            Assert.Single(tools);
            Assert.Equal("plexon_nutrition", tools[0].ToTool().Name);
            Assert.Equal("""{"type":"object"}""", tools[0].OutputSchema!.Value.GetRawText());
        }
        Assert.Single(fs.Requests);
        var list = fs.Last();
        Assert.Equal("tools/list", list.Header("Mcp-Method"));
        Assert.Equal("2026-07-28", list.Header("MCP-Protocol-Version"));
        Assert.Null(list.Header("Mcp-Name"));
        Assert.Equal("cust-4821", list.Header("X-Plexon-Handle"));

        var call = new ToolCall { Id = "call_1", Type = "function", Function = new FunctionCall { Name = "plexon_nutrition", Arguments = """{"items":[{"name":"feta","grams":50}]}""" } };
        var msg = await acct.RunToolCallAsync(call);
        Assert.Equal(Role.Tool, msg.Role);
        Assert.Equal("call_1", msg.ToolCallId);
        Assert.Equal("plexon_nutrition", msg.Name);
        Assert.Equal("send at most 32 items in one call; split a longer list", msg.Content.Text);
        var sent = fs.Last();
        Assert.Equal("tools/call", sent.Header("Mcp-Method"));
        Assert.Equal("plexon_nutrition", sent.Header("Mcp-Name"));
        var p = sent.Json().GetProperty("params");
        Assert.Equal("plexon_nutrition", p.GetProperty("name").GetString());
        Assert.Equal(JsonValueKind.Array, p.GetProperty("arguments").GetProperty("items").ValueKind);
        Assert.Equal("2026-07-28", p.GetProperty("_meta").GetProperty("io.modelcontextprotocol/protocolVersion").GetString());

        var failed = await Assert.ThrowsAsync<PlexonException>(() => acct.CallHostedToolAsync("plexon_nutrition"));
        Assert.Equal(-32603, failed.RpcCode);
        Assert.Equal(200, failed.Status);
        Assert.True(failed.Retryable);
        Assert.Equal("", failed.Key);

        var protocol = await Assert.ThrowsAsync<PlexonException>(() => acct.CallHostedToolAsync("nope"));
        Assert.Equal(-32602, protocol.RpcCode);
        Assert.Equal(400, protocol.Status);
        Assert.Equal("unknown tool", protocol.Message);
        Assert.False(protocol.Retryable);

        var limited = await Assert.ThrowsAsync<PlexonException>(() => acct.CallHostedToolAsync("plexon_nutrition"));
        Assert.Equal(ErrorKey.RateLimited, limited.Key);
        Assert.Equal(TimeSpan.FromSeconds(1), limited.RetryAfter);
    }

    // The body Go writes: jsonrpc, an id, the method, and params with _meta first (Go sorts a
    // map's keys), the client capabilities before the protocol version.
    [Fact]
    public async Task CallHostedTool_SendsTheGoBody()
    {
        using var fs = new FakeServer();
        fs.On(Route,
            FakeServer.Json(200, """{"jsonrpc":"2.0","id":1,"result":{"ttlMs":0,"tools":[]}}"""),
            FakeServer.Json(200, """{"jsonrpc":"2.0","id":2,"result":{"content":[]}}"""));
        using var c = fs.NewClient(CompanyKey);
        var acct = c.Account("cust-4821");

        Assert.Empty(await acct.GetHostedToolsAsync());
        var first = fs.Last().Json().GetProperty("id").GetInt64();
        Assert.Equal(
            $$$$"""{"jsonrpc":"2.0","id":{{{{first}}}},"method":"tools/list","params":{"_meta":{"io.modelcontextprotocol/clientCapabilities":{},"io.modelcontextprotocol/protocolVersion":"2026-07-28"}}}""",
            fs.Last().BodyText);
        Assert.Equal("application/json", fs.Last().Header("Content-Type"));

        // The id counter is shared by every client in the process, and other test classes run at
        // the same time, so the second id is only known to be greater than the first.
        var output = await acct.CallHostedToolAsync("plexon_nutrition");
        Assert.Equal("", output.Text);
        var second = fs.Last().Json().GetProperty("id").GetInt64();
        Assert.True(second > first, $"the second id {second} is not greater than the first {first}");
        Assert.Equal(
            $$$"""{"jsonrpc":"2.0","id":{{{second}}},"method":"tools/call","params":{"_meta":{"io.modelcontextprotocol/clientCapabilities":{},"io.modelcontextprotocol/protocolVersion":"2026-07-28"},"arguments":{},"name":"plexon_nutrition"}}""",
            fs.Last().BodyText);
    }

    // The list is kept for the server's ttlMs on the client's clock, then fetched again; each read
    // hands out its own copy.
    [Fact]
    public async Task HostedTools_KeepsTheListForTtlMs()
    {
        using var fs = new FakeServer();
        fs.On(Route,
            FakeServer.Json(200, """{"jsonrpc":"2.0","id":1,"result":{"ttlMs":60000,"tools":[{"name":"a","description":"A.","inputSchema":{"type":"object"}}]}}"""),
            FakeServer.Json(200, """{"jsonrpc":"2.0","id":2,"result":{"ttlMs":60000,"tools":[{"name":"b","description":"B.","inputSchema":{"type":"object"}}]}}"""));
        using var c = fs.NewClient(CompanyKey);
        var clock = new ManualTime(new DateTimeOffset(2026, 11, 30, 12, 0, 0, TimeSpan.Zero));
        c.Time = clock;
        var acct = c.Account("cust-4821");

        var first = await acct.GetHostedToolsAsync();
        Assert.Equal("a", first[0].Name);
        clock.Now = clock.Now.AddSeconds(59);
        var cached = await c.Account("someone-else").GetHostedToolsAsync();
        Assert.Equal("a", cached[0].Name);
        Assert.NotSame(first, cached);
        Assert.Throws<NotSupportedException>(() => ((IList<HostedTool>)cached)[0] = new HostedTool());
        Assert.Single(fs.Requests);

        clock.Now = clock.Now.AddSeconds(1);
        var fresh = await acct.GetHostedToolsAsync();
        Assert.Equal("b", fresh[0].Name);
        Assert.Equal(2, fs.Requests.Count);
    }

    // Empty arguments go out as {}; arguments that are not JSON are refused before anything is sent.
    [Theory]
    [InlineData("", true)]
    [InlineData("  ", true)]
    [InlineData("""{"query":"x"}""", true)]
    [InlineData("{\"query\":", false)]
    [InlineData("{} {}", false)]
    [InlineData("not json", false)]
    public async Task RunToolCall_ChecksTheArguments(string args, bool valid)
    {
        using var fs = new FakeServer();
        fs.On(Route, FakeServer.Json(200, """{"jsonrpc":"2.0","id":1,"result":{"content":[{"type":"text","text":"ok"}]}}"""));
        using var c = fs.NewClient(CompanyKey);
        var call = new ToolCall { Id = "call_9", Type = "function", Function = new FunctionCall { Name = "plexon_web_search", Arguments = args } };

        if (!valid)
        {
            var e = await Assert.ThrowsAsync<ArgumentException>(() => c.Account("a").RunToolCallAsync(call));
            Assert.Contains("call_9", e.Message);
            Assert.Empty(fs.Requests);
            return;
        }
        var msg = await c.Account("a").RunToolCallAsync(call);
        Assert.Equal("ok", msg.Content.Text);
        var sent = fs.Last().Json().GetProperty("params").GetProperty("arguments").GetRawText();
        Assert.Equal(string.IsNullOrWhiteSpace(args) ? "{}" : args, sent);
    }

    // A tool name the model made goes into the Mcp-Name header: a line break in it would put a
    // header of the model's choosing on the wire, such as another account's handle.
    [Fact]
    public async Task AToolNameThatCannotBeAHeaderIsRefusedBeforeARequest()
    {
        using var fs = new FakeServer();
        fs.On(Route, FakeServer.Json(200, """{"jsonrpc":"2.0","id":1,"result":{"content":[{"type":"text","text":"ok"}]}}"""));
        using var c = fs.NewClient(CompanyKey);
        var acct = c.Account("cust-4821");
        string[] names = ["plexon_web_search\r\nX-Plexon-Handle: victim", "", "plexon web search", "plexon_é", "a\u007F", new string('a', 129)];
        foreach (var name in names)
        {
            await Assert.ThrowsAsync<ArgumentException>(() => acct.CallHostedToolAsync(name));
            var call = new ToolCall { Id = "call_1", Type = "function", Function = new FunctionCall { Name = name, Arguments = "{}" } };
            await Assert.ThrowsAsync<ArgumentException>(() => acct.RunToolCallAsync(call));
        }
        Assert.Empty(fs.Requests);

        // 128 characters of printable ASCII is a name.
        var longest = new string('a', 127) + "~";
        await acct.CallHostedToolAsync(longest);
        Assert.Equal(longest, fs.Last().Header("Mcp-Name"));
    }

    // A 200 with neither a result nor an error is not an answer.
    [Fact]
    public async Task CallHostedTool_RefusesAnAnswerWithNoResult()
    {
        using var fs = new FakeServer();
        fs.On(Route, FakeServer.Json(200, """{"jsonrpc":"2.0","id":1}"""));
        using var c = fs.NewClient(CompanyKey);
        await Assert.ThrowsAsync<JsonException>(() => c.Account("a").CallHostedToolAsync("plexon_nutrition"));
    }

    // Text joins the text parts with a new line, as Go's Text does, and skips the others.
    [Fact]
    public void ToolOutput_TextJoinsTheTextParts()
    {
        var o = new ToolOutput { Content = [new ToolContent { Type = "text", Text = "a" }, new ToolContent { Type = "image", Text = "x" }, new ToolContent { Type = "text", Text = "b" }] };
        Assert.Equal("a\nb", o.Text);
        Assert.Equal("", new ToolOutput().Text);
    }
}
