using System.Text.Json;
using Plexon.Tests.Fake;
using static Plexon.Tests.AnswerToolTests;
using static Plexon.Tests.ErrorTests;

namespace Plexon.Tests;

/// <summary>
/// The repair calls of Plan 83 (the contract's section 7), Go's repair_test.go: the parts the shared
/// vectors cannot hold. Failures inside a repair, the attempts on the response, BuildRepairRequest
/// against the loop, no repair after a reply that called a tool, concurrent calls, and the full tool
/// loop run as a caller runs it.
/// </summary>
public class RepairTests
{
    private const string Route = "POST /api/v1/chat";

    private const string ChatUsage = "\"usage\":" + """{"prompt_tokens":10,"completion_tokens":5,"total_tokens":15},"metered":{"cost":0,"cost_microcredits":4200,"rate_card":"peak","included_used":0,"included_limit":0,"purchased":0,"pool":99}""";

    private static readonly SchemaProblem[] NotBoolean = [new SchemaProblem { Path = "/ok", Keyword = "type", Message = "expected boolean, got string" }];

    /// <summary>A whole reply that calls the answer tool with <paramref name="args"/>.</summary>
    private static string AnswerCall(string id, string args) =>
        "{\"success\":true,\"response\":\"\",\"tool_calls\":[{\"id\":\"" + id + "\",\"type\":\"function\",\"function\":{\"name\":\"submit_answer\",\"arguments\":" + Quote(args) + "}}]," + ChatUsage + "}";

    /// <summary>A whole reply of text alone.</summary>
    private static string PlainAnswer(string text) => "{\"success\":true,\"response\":" + Quote(text) + "," + ChatUsage + "}";

    /// <summary>A transport failure: the connection is lost before any answer.</summary>
    private static Task<HttpResponseMessage> HangUp(RecordedRequest request, CancellationToken cancellationToken) =>
        throw new HttpRequestException("fakeserver: the connection was lost");

    /// <summary>The usage and the charge every scripted answer carries.</summary>
    private static void AssertServed(ChatResponse resp)
    {
        Assert.Equal(15, resp.Usage?.TotalTokens);
        Assert.Equal(4200, resp.Metered?.CostMicrocredits);
    }

    // Go's TestNoRepairUnlessAsked: a call with MaxRepairCalls unset reaches the server once, on a
    // plain call and on a stream, and the miss comes back with no attempts.
    [Fact]
    public async Task NoRepairUnlessAsked()
    {
        {
            using var fs = new FakeServer();
            fs.On(Route, FakeServer.Json(200, AnswerCall("call_1", """{"ok":"yes"}""")));
            using var c = fs.NewClient(CompanyKey);
            var e = await Assert.ThrowsAsync<PlexonSchemaMismatchException>(() => c.Account("a").ChatAsync(AnswerRequest(AnswerSchema)));
            Assert.Empty(e.Response!.Repairs);
            Assert.Single(fs.Requests);
        }
        {
            var (s, fs, c) = await OpenAnswerStream(AnswerRequest(AnswerSchema), Streamed(Piece("call_1", "submit_answer", """{"ok":"yes"}""")));
            using (fs)
            using (c)
            {
                var e = await Assert.ThrowsAsync<PlexonSchemaMismatchException>(() => s.CollectAsync());
                Assert.Empty(e.Response!.Repairs);
                Assert.Single(fs.Requests);
            }
        }
    }

    // The count is refused outside 0 to 3 before anything is sent, with or without a format.
    [Theory]
    [InlineData(-1)]
    [InlineData(4)]
    public async Task MaxRepairCalls_OutOfRangeIsRefused(int n)
    {
        using var fs = new FakeServer();
        using var c = fs.NewClient(CompanyKey);
        var req = new ChatRequest { Messages = [Message.UserText("x")], MaxRepairCalls = n };
        var e = await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => c.Account("a").ChatAsync(req));
        Assert.StartsWith($"plexon: MaxRepairCalls must be 0 to 3, got {n}", e.Message, StringComparison.Ordinal);
        Assert.Equal("request", e.ParamName);
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => c.Account("a").ChatStreamAsync(req));
        Assert.Empty(fs.Requests);
    }

    public static TheoryData<string, bool, bool, int> FailingRepairs() => new()
    {
        { "a transport failure", false, false, 0 },
        { "an HTTP error", true, false, 0 },
        { "an HTTP error on the second repair", true, false, 1 },
        { "an HTTP error after a stream", true, true, 0 },
    };

    // Go's TestRepairCallThatFails: a repair call that fails ends the repairs. The exception is a
    // PlexonRepairFailedException around the call's own exception, not a mismatch, and its response
    // is the last answer served.
    [Theory]
    [MemberData(nameof(FailingRepairs))]
    public async Task RepairCallThatFails(string name, bool apiErr, bool stream, int earlier)
    {
        using var fs = new FakeServer();
        using var c = fs.NewClient(CompanyKey);
        var req = AnswerRequest(AnswerSchema);
        req.MaxRepairCalls = 3;
        Script fail = apiErr ? FakeServer.Error(503, "server_restarting", "Back in a moment.") : HangUp;
        PlexonRepairFailedException e;
        if (stream)
        {
            fs.On(Route, Streamed(Piece("call_1", "submit_answer", """{"ok":"yes"}""")), fail);
            var s = await c.Account("a").ChatStreamAsync(req);
            e = await Assert.ThrowsAsync<PlexonRepairFailedException>(() => s.CollectAsync());
        }
        else
        {
            List<Script> answers = [FakeServer.Json(200, AnswerCall("call_1", """{"ok":"yes"}"""))];
            for (var i = 0; i < earlier; i++)
            {
                answers.Add(FakeServer.Json(200, AnswerCall("call_2", """{"ok":"no"}""")));
            }
            answers.Add(fail);
            fs.On(Route, [.. answers]);
            e = await Assert.ThrowsAsync<PlexonRepairFailedException>(() => c.Account("a").ChatAsync(req));
        }
        Assert.NotNull(e.InnerException);
        Assert.Equal($"plexon: repair call {1 + earlier} failed: {e.InnerException.Message}", e.Message);
        Assert.Equal(apiErr, e.InnerException is PlexonException);
        if (!apiErr)
        {
            Assert.IsType<HttpRequestException>(e.InnerException);
        }
        var resp = e.Response;
        Assert.Equal(earlier, resp.Repairs.Count);
        Assert.Equal(earlier > 0 ? """{"ok":"no"}""" : """{"ok":"yes"}""", resp.Response);
        Assert.Equal(NotBoolean, e.Problems);
        AssertServed(resp);
        Assert.True(2 + earlier == fs.Requests.Count, $"{name}: {fs.Requests.Count} requests, want {2 + earlier}: a failed call is never sent again");
    }

    // A cancellation inside a repair is a failed repair call too: the cancellation is inside.
    [Fact]
    public async Task RepairCallCancelled()
    {
        using var fs = new FakeServer();
        using var cts = new CancellationTokenSource();
        fs.On(Route, FakeServer.Json(200, AnswerCall("call_1", """{"ok":"yes"}""")), (_, _) =>
        {
            cts.Cancel();
            cts.Token.ThrowIfCancellationRequested();
            return Task.FromResult<HttpResponseMessage>(null!);
        });
        using var c = fs.NewClient(CompanyKey);
        var req = AnswerRequest(AnswerSchema);
        req.MaxRepairCalls = 2;
        var e = await Assert.ThrowsAsync<PlexonRepairFailedException>(() => c.Account("a").ChatAsync(req, cts.Token));
        Assert.IsAssignableFrom<OperationCanceledException>(e.InnerException);
        Assert.Equal("""{"ok":"yes"}""", e.Response.Response);
        Assert.Equal(2, fs.Requests.Count);
    }

    // Go's TestRepairsThatAllMissKeepEveryAttempt: after the last repair misses, the mismatch holds the
    // last response, whose Repairs list every earlier answer with its own usage, charge and problems.
    // The first answer keeps the knowledge it was handed.
    [Fact]
    public async Task RepairsThatAllMissKeepEveryAttempt()
    {
        using var fs = new FakeServer();
        var first = """{"success":true,"response":"","tool_calls":[{"id":"call_1","type":"function","function":{"name":"submit_answer","arguments":"{}"}}],"knowledge":{"served":true,"passages":[],"chars":0},""" + ChatUsage + "}";
        fs.On(Route, FakeServer.Json(200, first), FakeServer.Json(200, PlainAnswer("no")), FakeServer.Json(200, AnswerCall("call_3", """{"ok":1}""")));
        using var c = fs.NewClient(CompanyKey);
        var req = AnswerRequest(AnswerSchema);
        req.MaxRepairCalls = 2;
        req.Knowledge = new KnowledgeAsk();
        var e = await Assert.ThrowsAsync<PlexonSchemaMismatchException>(() => c.Account("a").ChatAsync(req));
        Assert.Equal([new SchemaProblem { Path = "/ok", Keyword = "type", Message = "expected boolean, got integer" }], e.Problems);
        var resp = e.Response!;
        AssertServed(resp);
        Assert.Equal(2, resp.Repairs.Count);
        SchemaProblem[][] wantProblems =
        [
            [new SchemaProblem { Keyword = "required", Message = "missing required property \"ok\"" }],
            [new SchemaProblem { Message = "not a JSON document" }],
        ];
        for (var i = 0; i < resp.Repairs.Count; i++)
        {
            var a = resp.Repairs[i];
            AssertServed(a.Response);
            Assert.Empty(a.Response.Repairs);
            Assert.Equal(wantProblems[i], a.Problems);
        }
        Assert.True(resp.Repairs[0].Response.Knowledge is { Served: true }, "the first answer lost its knowledge");
        Assert.Null(resp.Knowledge);
        Assert.Equal("{}", resp.Repairs[0].Response.Response);
        Assert.Equal("no", resp.Repairs[1].Response.Response);
        Assert.Equal(3, fs.Requests.Count);
        // The repairs carry no knowledge.
        Assert.True(fs.Requests[0].Json().TryGetProperty("knowledge", out _));
        Assert.False(fs.Requests[1].Json().TryGetProperty("knowledge", out _));
        Assert.False(fs.Requests[2].Json().TryGetProperty("knowledge", out _));
    }

    // A repair answered by a call to a tool of the caller's is returned as it is, with its attempts
    // and no exception.
    [Fact]
    public async Task RepairAnsweredByACallersTool()
    {
        using var fs = new FakeServer();
        fs.On(Route,
            FakeServer.Json(200, AnswerCall("call_1", """{"ok":"yes"}""")),
            FakeServer.Json(200, """{"success":true,"response":"Checking.","tool_calls":[{"id":"call_w","type":"function","function":{"name":"get_weather","arguments":"{}"}}],""" + ChatUsage + "}"));
        using var c = fs.NewClient(CompanyKey);
        var req = AnswerRequest(AnswerSchema, WeatherTool);
        req.MaxRepairCalls = 3;
        var resp = await c.Account("a").ChatAsync(req);
        Assert.Equal("get_weather", Assert.Single(resp.ToolCalls!).Function.Name);
        Assert.Equal("Checking.", resp.Response);
        Assert.Equal(NotBoolean, Assert.Single(resp.Repairs).Problems);
        Assert.Equal(2, fs.Requests.Count);
    }

    // A1: no repair after a reply that called a tool. With response_format a reply with text beside
    // a call is still checked and its mismatch thrown, the call intact, but no repair call is spent.
    [Fact]
    public async Task NoRepairAfterAReplyThatCalledATool()
    {
        using var fs = new FakeServer();
        fs.On(Route, FakeServer.Json(200, """{"success":true,"response":"Let me check.","tool_calls":[{"id":"call_w","type":"function","function":{"name":"get_weather","arguments":"{}"}}],""" + ChatUsage + "}"));
        using var c = fs.NewClient(CompanyKey);
        var req = new ChatRequest
        {
            Messages = [Message.UserText("x")],
            Tools = [WeatherTool],
            ResponseFormat = ResponseFormat.JsonSchema("answer", AnswerSchema, delivery: Delivery.Format),
            MaxRepairCalls = 3,
        };
        var e = await Assert.ThrowsAsync<PlexonSchemaMismatchException>(() => c.Account("a").ChatAsync(req));
        Assert.Equal("call_w", Assert.Single(e.Response!.ToolCalls!).Id);
        Assert.Empty(e.Response.Repairs);
        Assert.Single(fs.Requests);
    }

    public static TheoryData<string, string, string, bool> RepairForms() => new()
    {
        { "the text form", """{"type":"object","properties":{"ok":{"type":"boolean"}},"required":["ok"]}""", PlainAnswer("It is fine."), false },
        { "the tool form", """{"type":"object","properties":{"ok":{"type":"boolean"}},"required":["ok"]}""", AnswerCall("call_1", """{"ok":"yes"}"""), false },
        { "the tool form, unwrapped", """{"type":"array","items":{"type":"string"}}""", AnswerCall("call_1", """{"answer":[1]}"""), false },
        { "the text form, with format", """{"type":"object","properties":{"ok":{"type":"boolean"}},"required":["ok"]}""", PlainAnswer("```json\n{\"ok\":1}\n```"), true },
    };

    // Go's TestRepairRequestIsTheLoopsRequest: BuildRepairRequest answers the request the loop sends,
    // byte for byte, in the form the answer came in.
    [Theory]
    [MemberData(nameof(RepairForms))]
    public async Task BuildRepairRequest_IsTheLoopsRequest(string name, string schema, string reply, bool format)
    {
        ChatRequest Request(int max) => new()
        {
            Messages = [Message.UserText("x")],
            Tools = [WeatherTool],
            Knowledge = new KnowledgeAsk { Query = "q" },
            ResponseFormat = ResponseFormat.JsonSchema("answer", Json(schema), delivery: format ? Delivery.Format : Delivery.Auto),
            MaxRepairCalls = max,
        };
        var good = AnswerCall("call_2", """{"ok":true}""");

        // The loop.
        using var fs = new FakeServer();
        fs.On(Route, FakeServer.Json(200, reply), FakeServer.Json(200, good));
        using var c = fs.NewClient(CompanyKey);
        try
        {
            await c.Account("a").ChatAsync(Request(1));
        }
        catch (PlexonSchemaMismatchException)
        {
        }
        var sent = fs.Requests;
        Assert.Equal(2, sent.Count);

        // By hand.
        using var fs2 = new FakeServer();
        fs2.On(Route, FakeServer.Json(200, reply), FakeServer.Json(200, good));
        using var c2 = fs2.NewClient(CompanyKey);
        var req = Request(0);
        var e = await Assert.ThrowsAsync<PlexonSchemaMismatchException>(() => c2.Account("a").ChatAsync(req));
        var repair = e.BuildRepairRequest(req);
        Assert.Null(repair.Knowledge);
        Assert.NotNull(req.Knowledge);
        try
        {
            await c2.Account("a").ChatAsync(repair);
        }
        catch (PlexonSchemaMismatchException)
        {
        }
        var byHand = fs2.Requests;
        Assert.True(sent[1].BodyText == byHand[1].BodyText, $"{name}, by hand:\n got {byHand[1].BodyText}\nwant {sent[1].BodyText}");
        Assert.True(sent[0].BodyText == byHand[0].BodyText, $"{name}, first bodies differ:\n got {byHand[0].BodyText}\nwant {sent[0].BodyText}");
    }

    // Go's TestAnswerToolFormatSharedByConcurrentCalls: one format shared by many calls at once, plain
    // and streamed, each with a repair. C# has no -race: every result must be the one a lone call gets.
    [Fact]
    public async Task FormatSharedByConcurrentCallsWithRepairs()
    {
        using var fs = new FakeServer();
        Script answer = (rec, ct) =>
        {
            var body = rec.Json();
            var args = body.GetProperty("messages").GetArrayLength() > 1 ? """{"ok":true}""" : """{"ok":"no"}""";
            var stream = body.TryGetProperty("stream", out var st) && st.ValueKind == JsonValueKind.True;
            return stream ? Streamed(Piece("call_1", "submit_answer", args))(rec, ct) : FakeServer.Json(200, AnswerCall("call_1", args))(rec, ct);
        };
        fs.On(Route, answer);
        using var c = fs.NewClient(CompanyKey);
        var acct = c.Account("a");
        var f = ResponseFormat.JsonSchema("answer", AnswerSchema);
        var tools = new List<Tool> { WeatherTool };
        const int N = 16;
        var calls = Enumerable.Range(0, N).Select(i => Task.Run(async () =>
        {
            var req = new ChatRequest { Messages = [Message.UserText("x")], ResponseFormat = f, MaxRepairCalls = 1 };
            if (i % 3 == 0)
            {
                (req.Tools, req.ToolChoice) = (tools, ToolChoice.None);
            }
            if (i % 2 == 0)
            {
                return await acct.ChatAsync(req);
            }
            var s = await acct.ChatStreamAsync(req);
            return await s.CollectAsync();
        }));
        foreach (var resp in await Task.WhenAll(calls))
        {
            Assert.Equal("""{"ok":true}""", resp.Response);
            Assert.Single(resp.Repairs);
        }
        Assert.Equal(2 * N, fs.Requests.Count);
        Assert.Same(WeatherTool, Assert.Single(tools));
    }

    // Go's TestAnswerToolFullLoop: the full loop of the contract's section 6, run as a caller runs it.
    // The caller's tool is called, its result goes back, the answer comes as an answer call, and the
    // next user turn follows. Every body is the one loop.json holds, and the answer call never enters
    // a history.
    [Fact]
    public async Task FullLoop()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "testdata", "answertool", "loop.json");
        using var doc = JsonDocument.Parse(File.ReadAllBytes(path));
        var vs = doc.RootElement.EnumerateArray().ToArray();
        Assert.Equal(3, vs.Length);
        using var fs = new FakeServer();
        fs.On(Route, [.. vs.Select(v => FakeServer.Json(200, v.GetProperty("replies")[0].GetString()!))]);
        using var c = fs.NewClient(CompanyKey);
        var acct = c.Account("a");
        var base0 = AnswerToolVectorTests.ChatRequestOf(vs[0].GetProperty("request"));
        base0.ResponseFormat = AnswerToolVectorTests.FormatOf(vs[0].GetProperty("request"));
        var history = new List<Message>(base0.Messages!);

        async Task<ChatResponse> Turn()
        {
            base0.Messages = [.. history];
            var resp = await acct.ChatAsync(base0);
            Assert.DoesNotContain(resp.ToolCalls ?? [], tc => tc.Function.Name == ResponseFormat.AnswerToolName);
            history.Add(resp.ToMessage());
            return resp;
        }

        var r1 = await Turn();
        history.Add(Message.ToolResult(Assert.Single(r1.ToolCalls!), "18C and sunny"));
        var r2 = await Turn();
        Assert.Equal("""{"wear":"a light shirt"}""", r2.Response);
        Assert.Null(r2.ToolCalls);
        history.Add(Message.UserText("And tomorrow?"));
        var r3 = await Turn();
        Assert.Equal("""{"wear":"a jacket"}""", r3.Response);
        var sent = fs.Requests;
        Assert.Equal(3, sent.Count);
        for (var i = 0; i < vs.Length; i++)
        {
            Assert.Equal(vs[i].GetProperty("wires")[0].GetString(), sent[i].BodyText);
        }
        Assert.DoesNotContain(history, m => (m.ToolCalls ?? []).Any(tc => tc.Function.Name == ResponseFormat.AnswerToolName));
    }
}
