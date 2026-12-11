using System.Text.Json;
using Plexon.Tests.Fake;
using static Plexon.Tests.ErrorTests;

namespace Plexon.Tests;

/// <summary>
/// Go's answertool_test.go (the tests beside the vectors) and answertool_stream_test.go: the rules
/// of a stream sent with the answer tool (Plan 83's contract, 5.1), the caller's tools left alone, a
/// delivery value refused, and the body's escapes. The answer call's pieces are the stream's text,
/// content is held back to the end, the answer call never shows as a tool call, and CollectAsync
/// reads the gathered reply as ChatAsync reads a whole one.
/// </summary>
/// <remarks>
/// TestCollectTwiceSendsNothingMore and TestCollectNeverRepairsAStreamThatDidNotEnd are ported twice:
/// without a repair count, and with one (the Collect_*WithRepairs tests at the end).
/// </remarks>
public class AnswerToolTests
{
    private const string Route = "POST /api/v1/chat";

    internal const string StreamUsage = """data:{"type":"usage","usage":{"prompt_tokens":10,"completion_tokens":5,"total_tokens":15}}""";
    internal const string StreamMetered = """data:{"type":"metered","metered":{"cost":0,"cost_microcredits":4200,"rate_card":"peak","included_used":0,"included_limit":0,"purchased":0,"pool":99}}""";
    internal const string StreamDone = "data:[DONE]";

    internal static readonly JsonElement AnswerSchema = Json("""{"type":"object","properties":{"ok":{"type":"boolean"}},"required":["ok"]}""");

    internal static readonly Tool WeatherTool = new() { Name = "get_weather", Description = "The weather in a city.", InputSchema = Json("""{"type":"object"}""") };

    internal static JsonElement Json(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }

    internal static string Quote(string s) => "\"" + JsonEncodedText.Encode(s, System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping) + "\"";

    /// <summary>One tool_call event.</summary>
    internal static string Piece(string id, string name, string args) =>
        "data:{\"type\":\"tool_call\",\"tool_id\":" + Quote(id) + ",\"name\":" + Quote(name) + ",\"args\":" + Quote(args) + "}";

    /// <summary>One content event.</summary>
    internal static string ContentEvent(string text) => "data:{\"type\":\"content\",\"content\":" + Quote(text) + "}";

    /// <summary>A stream of the lines given, its usage, its charge and its end.</summary>
    internal static Script Streamed(params string[] lines) => FakeServer.Stream([.. lines, StreamUsage, StreamMetered, StreamDone]);

    internal static ChatRequest AnswerRequest(JsonElement schema, params Tool[] tools) =>
        new() { Messages = [Message.UserText("x")], Tools = tools.Length == 0 ? null : tools, ResponseFormat = ResponseFormat.JsonSchema("answer", schema) };

    internal static string MessageJson(ChatResponse resp) => PlexonJson.ToText(resp.ToMessage(), PlexonJsonContext.Default.Message);

    /// <summary>What a caller read off a stream.</summary>
    private sealed class Seen
    {
        public List<string> Content { get; } = [];

        public List<ToolCallPiece> Pieces { get; } = [];
    }

    /// <summary>Reads <paramref name="s"/> to its end; <paramref name="at"/> runs after each event with the response gathered so far.</summary>
    private static async Task<Seen> ReadEvents(ChatStream s, Action<ChatEvent, ChatResponse>? at = null)
    {
        var seen = new Seen();
        await foreach (var ev in s)
        {
            switch (ev.Type)
            {
                case ChatEventType.Content:
                    seen.Content.Add(ev.Text);
                    break;
                case ChatEventType.ToolCall:
                    seen.Pieces.Add(ev.ToolCall!);
                    break;
            }
            at?.Invoke(ev, s.GetResponse());
        }
        return seen;
    }

    internal static async Task<(ChatStream Stream, FakeServer Fake, PlexonClient Client)> OpenAnswerStream(ChatRequest req, params Script[] answers)
    {
        var fs = new FakeServer();
        fs.On(Route, answers);
        var c = fs.NewClient(CompanyKey);
        return (await c.Account("a").ChatStreamAsync(req), fs, c);
    }

    // The answer call's pieces are delivered as content as they arrive. Content the model wrote
    // beside the call is held back and, with an answer call and no other, never delivered. A piece
    // with no id joins the answer call that is open.
    [Fact]
    public async Task Stream_AnswerPiecesAreTheText()
    {
        var (s, fs, c) = await OpenAnswerStream(AnswerRequest(AnswerSchema), Streamed(
            ContentEvent("Sure, here it is."),
            Piece("call_1", "submit_answer", "{\"ok\""),
            Piece("", "", ":true}")));
        using (fs)
        using (c)
        {
            var during = new List<string>();
            var got = await ReadEvents(s, (_, resp) =>
            {
                Assert.Null(resp.ToolCalls);
                during.Add(resp.Response);
            });
            Assert.Equal(["{\"ok\"", ":true}"], got.Content);
            Assert.Empty(got.Pieces);
            Assert.Equal("{\"ok\"", during[0]);
            var r = s.GetResponse();
            Assert.Equal("""{"ok":true}""", r.Response);
            Assert.Null(r.ToolCalls);
            var collected = await s.CollectAsync();
            Assert.Equal("""{"ok":true}""", collected.Response);
            Assert.Null(collected.ToolCalls);
            Assert.Equal("""{"role":"assistant","content":"{\"ok\":true}"}""", MessageJson(collected));
            Assert.Single(fs.Requests);
        }
    }

    // The pieces of a second answer call are discarded, a piece with no id after it included.
    [Fact]
    public async Task Stream_DiscardsALaterAnswerCall()
    {
        var (s, fs, c) = await OpenAnswerStream(AnswerRequest(AnswerSchema), Streamed(
            Piece("call_1", "submit_answer", """{"ok":true}"""),
            Piece("call_2", "submit_answer", """{"ok":"""),
            Piece("", "", "false}")));
        using (fs)
        using (c)
        {
            var got = await ReadEvents(s);
            Assert.Equal(["""{"ok":true}"""], got.Content);
            Assert.Empty(got.Pieces);
            var resp = await s.CollectAsync();
            Assert.Equal("""{"ok":true}""", resp.Response);
            Assert.Null(resp.ToolCalls);
        }
    }

    // With the wrapper the pieces are gathered silently and the unwrapped answer is delivered once,
    // at the end. GetResponse is the arguments as gathered.
    [Fact]
    public async Task Stream_WrappedAnswerIsDeliveredAtTheEnd()
    {
        var (s, fs, c) = await OpenAnswerStream(AnswerRequest(Json("""{"type":"array","items":{"type":"string"}}""")), Streamed(
            Piece("call_1", "submit_answer", """{"answer":"""),
            Piece("call_1", "submit_answer", """ ["a","b"]}""")));
        using (fs)
        using (c)
        {
            var got = await ReadEvents(s);
            Assert.Equal(["""["a","b"]"""], got.Content);
            Assert.Empty(got.Pieces);
            Assert.Equal("""{"answer": ["a","b"]}""", s.GetResponse().Response);
            var resp = await s.CollectAsync();
            Assert.Equal("""["a","b"]""", resp.Response);
            Assert.Equal(["a", "b"], resp.GetDocument().EnumerateArray().Select(e => e.GetString()));
            Assert.Contains("\"inputSchema\":{\"type\":\"object\",\"required\":[\"answer\"]", fs.Last().BodyText, StringComparison.Ordinal);
        }
    }

    // When a tool of the caller's is called first, a later answer call is gathered silently; the
    // held text is delivered at the end, marker cut, and CollectAsync returns the caller's call alone.
    [Fact]
    public async Task Stream_CallerToolFirst()
    {
        var (s, fs, c) = await OpenAnswerStream(AnswerRequest(AnswerSchema, WeatherTool), Streamed(
            ContentEvent("<final>true</final>Let me "),
            ContentEvent("check."),
            Piece("call_w", "get_weather", """{"city":"""),
            Piece("call_w", "get_weather", "\"Athens\"}"),
            Piece("call_1", "submit_answer", """{"ok":true}""")));
        using (fs)
        using (c)
        {
            var got = await ReadEvents(s, (_, resp) =>
                Assert.DoesNotContain(resp.ToolCalls ?? [], tc => tc.Function.Name == ResponseFormat.AnswerToolName));
            Assert.Equal(["Let me check."], got.Content);
            Assert.Equal(2, got.Pieces.Count);
            Assert.Equal("get_weather", got.Pieces[0].Name);
            Assert.Equal("\"Athens\"}", got.Pieces[1].Args);
            var r = s.GetResponse();
            Assert.Equal("Let me check.", r.Response);
            Assert.Equal("""{"city":"Athens"}""", Assert.Single(r.ToolCalls!).Function.Arguments);
            var resp = await s.CollectAsync();
            Assert.Equal("Let me check.", resp.Response);
            Assert.Equal("call_w", Assert.Single(resp.ToolCalls!).Id);
            Assert.Equal("""{"role":"assistant","content":"Let me check.","tool_calls":[{"id":"call_w","type":"function","function":{"name":"get_weather","arguments":"{\"city\":\"Athens\"}"}}]}""", MessageJson(resp));
        }
    }

    // An answer call that came before a tool of the caller's was delivered as it arrived; the reply
    // is still the caller's call, and the answer is dropped.
    [Fact]
    public async Task Stream_AnswerBeforeACallerTool()
    {
        var (s, fs, c) = await OpenAnswerStream(AnswerRequest(AnswerSchema, WeatherTool), Streamed(
            Piece("call_1", "submit_answer", """{"ok":true}"""),
            Piece("call_w", "get_weather", "{}")));
        using (fs)
        using (c)
        {
            var got = await ReadEvents(s);
            Assert.Equal(["""{"ok":true}"""], got.Content);
            Assert.Single(got.Pieces);
            var r = s.GetResponse();
            Assert.Equal("", r.Response);
            Assert.Single(r.ToolCalls!);
            var resp = await s.CollectAsync();
            Assert.Equal("", resp.Response);
            Assert.Equal("get_weather", Assert.Single(resp.ToolCalls!).Function.Name);
        }
    }

    // With no call at all the text is held back and delivered once at the end, marker cut;
    // CollectAsync reads it as the answer.
    [Fact]
    public async Task Stream_WithNoCallHoldsTheText()
    {
        var (s, fs, c) = await OpenAnswerStream(AnswerRequest(AnswerSchema), Streamed(
            ContentEvent("<final>true</final>\n"),
            ContentEvent("```json\n{\"ok\":"),
            ContentEvent("true}\n```")));
        using (fs)
        using (c)
        {
            var during = new List<string>();
            var got = await ReadEvents(s, (_, resp) => during.Add(resp.Response));
            const string Want = "```json\n{\"ok\":true}\n```";
            Assert.Equal([Want], got.Content);
            // The usage and charge events arrive before the end, the held text already whole.
            Assert.Equal([Want, Want, Want], during);
            var resp = await s.CollectAsync();
            Assert.Equal("""{"ok":true}""", resp.Response);
        }
    }

    // A stream answered as one whole body is read at once: its answer is queued as one content
    // event, the answer call is never a tool call, and CollectAsync reads it as ChatAsync does.
    [Theory]
    [InlineData("""{"type":"object","properties":{"ok":{"type":"boolean"}},"required":["ok"]}""", """{"ok":true}""", "Done.", """{"ok":true}""")]
    [InlineData("""{"type":"array"}""", """{"answer":[1]}""", "", "[1]")]
    public async Task Stream_WholeBodyAnswer(string schema, string args, string text, string response)
    {
        var body = "{\"success\":true,\"response\":" + Quote(text) + ",\"tool_calls\":[{\"id\":\"call_1\",\"type\":\"function\",\"function\":{\"name\":\"submit_answer\",\"arguments\":" + Quote(args) + "}}],\"usage\":{\"prompt_tokens\":1,\"completion_tokens\":1,\"total_tokens\":2}}";
        var (s, fs, c) = await OpenAnswerStream(AnswerRequest(Json(schema)), FakeServer.Json(200, body));
        using (fs)
        using (c)
        {
            var got = await ReadEvents(s);
            Assert.Equal([response], got.Content);
            Assert.Empty(got.Pieces);
            Assert.Null(s.GetResponse().ToolCalls);
            var resp = await s.CollectAsync();
            Assert.Equal(response, resp.Response);
            Assert.Null(resp.ToolCalls);
        }
    }

    // CollectAsync keeps its verdict (A2): a second call sends nothing and answers the same response,
    // or throws the same exception, as the first. Also with no format.
    [Fact]
    public async Task Collect_TwiceSendsNothingMore()
    {
        {
            var (s, fs, c) = await OpenAnswerStream(AnswerRequest(AnswerSchema), Streamed(Piece("call_1", "submit_answer", """{"ok":"yes"}""")));
            using (fs)
            using (c)
            {
                var e1 = await Assert.ThrowsAsync<PlexonSchemaMismatchException>(() => s.CollectAsync());
                var e2 = await Assert.ThrowsAsync<PlexonSchemaMismatchException>(() => s.CollectAsync());
                Assert.Same(e1, e2);
                Assert.Same(e1.Response, e2.Response);
                Assert.Single(fs.Requests);
            }
        }
        {
            var (s, fs, c) = await OpenAnswerStream(AnswerRequest(AnswerSchema), Streamed(Piece("call_1", "submit_answer", """{"ok":true}""")));
            using (fs)
            using (c)
            {
                var r1 = await s.CollectAsync();
                Assert.Same(r1, await s.CollectAsync());
                Assert.Single(fs.Requests);
            }
        }
        {
            var (s, fs, c) = await OpenAnswerStream(new ChatRequest { Messages = [Message.UserText("x")] }, Streamed(ContentEvent("Hi")));
            using (fs)
            using (c)
            {
                var r1 = await s.CollectAsync();
                Assert.Equal("Hi", r1.Response);
                Assert.Same(r1, await s.CollectAsync());
                Assert.Single(fs.Requests);
            }
        }
    }

    // A stream that failed, or was closed before its end, is not read: the cut is thrown alone, and a
    // stream closed early answers the arguments gathered so far, unread.
    [Fact]
    public async Task Collect_AStreamThatDidNotEndIsNotRead()
    {
        {
            var (s, fs, c) = await OpenAnswerStream(AnswerRequest(AnswerSchema), FakeServer.Stream(Piece("call_1", "submit_answer", """{"ok":"yes"}""")));
            using (fs)
            using (c)
            {
                var e = await Assert.ThrowsAnyAsync<Exception>(() => s.CollectAsync());
                Assert.IsNotType<PlexonSchemaMismatchException>(e);
                var r = s.GetResponse();
                Assert.Equal("""{"ok":"yes"}""", r.Response);
                Assert.Null(r.ToolCalls);
                Assert.Single(fs.Requests);
            }
        }
        {
            var (s, fs, c) = await OpenAnswerStream(AnswerRequest(AnswerSchema), Streamed(Piece("call_1", "submit_answer", """{"ok":"yes"}""")));
            using (fs)
            using (c)
            {
                await foreach (var _ in s)
                {
                    break;
                }
                var resp = await s.CollectAsync();
                Assert.Equal("""{"ok":"yes"}""", resp.Response);
                Assert.Single(fs.Requests);
            }
        }
    }

    // A stream with the format delivery is untouched: a tool call named submit_answer is a tool of
    // the caller's, and content arrives as it comes.
    [Fact]
    public async Task Stream_FormatDeliveryIsUntouched()
    {
        var own = new Tool { Name = ResponseFormat.AnswerToolName, Description = "mine", InputSchema = Json("""{"type":"object"}""") };
        var req = new ChatRequest { Messages = [Message.UserText("x")], Tools = [own], ResponseFormat = ResponseFormat.JsonSchema("answer", AnswerSchema, delivery: Delivery.Format) };
        var (s, fs, c) = await OpenAnswerStream(req, Streamed(ContentEvent("{\"ok\""), ContentEvent(":true}"), Piece("call_s", "submit_answer", "{}")));
        using (fs)
        using (c)
        {
            var got = await ReadEvents(s);
            Assert.Equal(["{\"ok\"", ":true}"], got.Content);
            Assert.Single(got.Pieces);
            var resp = await s.CollectAsync();
            Assert.Equal("""{"ok":true}""", resp.Response);
            Assert.Equal(ResponseFormat.AnswerToolName, Assert.Single(resp.ToolCalls!).Function.Name);
        }
    }

    // Go's TestAnswerToolDeliveryValueRefused. A value that is not one of Delivery's is refused in
    // the factory, after the format's own tests.
    [Fact]
    public void ResponseFormat_DeliveryValueRefused()
    {
        var e = Assert.Throws<ArgumentException>(() => ResponseFormat.JsonSchema("answer", AnswerSchema, delivery: (Delivery)7));
        Assert.Equal("plexon: invalid response format: delivery \"7\" is not auto, tool or format (Parameter 'delivery')", e.Message);
        Assert.Equal("delivery", e.ParamName);
        // The compile comes first.
        var pattern = Json("""{"type":"object","properties":{"code":{"type":"string","pattern":"^[A-Z]+$"}}}""");
        Assert.Throws<PlexonUnsupportedSchemaException>(() => ResponseFormat.JsonSchema("answer", pattern, delivery: (Delivery)7));
        Assert.Equal(Delivery.Auto, ResponseFormat.JsonSchema("answer", AnswerSchema).Delivery);
        Assert.Equal(Delivery.Tool, ResponseFormat.JsonSchema("answer", AnswerSchema, delivery: Delivery.Tool).Delivery);
    }

    // Go's TestAnswerToolLeavesTheCallersToolsAlone: the answer tool is added to a new list, on a
    // plain call and on a stream.
    [Fact]
    public async Task AnswerTool_LeavesTheCallersToolsAlone()
    {
        using var fs = new FakeServer();
        fs.On(Route, FakeServer.Json(200, """{"success":true,"response":"","tool_calls":[{"id":"call_1","type":"function","function":{"name":"submit_answer","arguments":"{\"ok\":true}"}}]}"""));
        using var c = fs.NewClient(CompanyKey);
        var tools = new List<Tool>(4) { WeatherTool };
        var req = new ChatRequest { Messages = [Message.UserText("x")], Tools = tools, ResponseFormat = ResponseFormat.JsonSchema("answer", AnswerSchema) };
        await c.Account("a").ChatAsync(req);
        var s = await c.Account("a").ChatStreamAsync(req);
        await s.CollectAsync();
        Assert.Same(tools, req.Tools);
        Assert.Same(WeatherTool, Assert.Single(tools));
        Assert.Equal(4, tools.Capacity);
        Assert.Equal(2, fs.Requests.Count);
        foreach (var r in fs.Requests)
        {
            var sent = r.Json().GetProperty("mcp_tools");
            Assert.Equal(2, sent.GetArrayLength());
            Assert.Equal(ResponseFormat.AnswerToolName, sent[1].GetProperty("name").GetString());
        }
    }

    // Contract 8.3: one format shared by concurrent calls. C# has no -race: many calls run at once on
    // one format and every body and every result must be the one a lone call gets.
    [Fact]
    public async Task AnswerTool_AFormatSharedByConcurrentCalls()
    {
        using var fs = new FakeServer();
        fs.On(Route, FakeServer.Json(200, """{"success":true,"response":"Sure.","tool_calls":[{"id":"call_1","type":"function","function":{"name":"submit_answer","arguments":"{\"answer\":[\"a\",null]}"}}]}"""));
        using var c = fs.NewClient(CompanyKey);
        var shared = ResponseFormat.JsonSchema("names", Json("""{"type":"array","items":{"type":"string"}}"""));
        const int N = 64;
        var calls = Enumerable.Range(0, N).Select(i => Task.Run(() => c.Account("a").ChatAsync(new ChatRequest
        {
            Messages = [Message.UserText("x" + i)],
            Tools = i % 2 == 0 ? [WeatherTool] : null,
            ResponseFormat = shared,
        })));
        var results = await Task.WhenAll(calls);
        foreach (var resp in results)
        {
            Assert.Equal("""["a",""]""", resp.Response);
            Assert.Equal("[{\"kind\":\"null_strings\",\"count\":1}]", SchemaMendTests.MendsJson(resp.Mends));
            Assert.Null(resp.ToolCalls);
        }
        Assert.Equal(N, fs.Requests.Count);
        const string Wrapper = """{"name":"submit_answer","description":"Submits your final answer. Call it once, with the whole answer as its arguments.","inputSchema":{"type":"object","required":["answer"],"additionalProperties":false,"properties":{"answer":{"type":"array","items":{"type":"string"}}}}}""";
        foreach (var r in fs.Requests)
        {
            var i = int.Parse(r.Json().GetProperty("messages")[0].GetProperty("content").GetString()![1..]);
            var tools = i % 2 == 0
                ? """[{"name":"get_weather","description":"The weather in a city.","inputSchema":{"type":"object"}},""" + Wrapper + """],"tool_choice":"required"}"""
                : "[" + Wrapper + """],"tool_choice":"submit_answer"}""";
            Assert.Equal("{\"flags\":{\"mode\":\"ask\"},\"messages\":[{\"role\":\"user\",\"content\":\"x" + i + "\"" + """}],"provider":{"name":"plexon","model":"plexon-1.0"},"custom_system_prompts":"Hand in your final answer by calling the submit_answer tool, with the whole answer as its arguments. Never write the final answer as text.","mcp_tools":""" + tools, r.BodyText);
        }
    }

    // Go's TestCollectRepairsWithPlainCalls: CollectAsync repairs a miss with plain calls, under the
    // request's count; the repair request is the tool form, sent without "stream".
    [Fact]
    public async Task Collect_RepairsWithPlainCalls()
    {
        var req = AnswerRequest(AnswerSchema);
        req.MaxRepairCalls = 2;
        var (s, fs, c) = await OpenAnswerStream(req,
            Streamed(Piece("call_1", "submit_answer", """{"ok":"yes"}""")),
            FakeServer.Json(200, """{"success":true,"response":"","tool_calls":[{"id":"call_2","type":"function","function":{"name":"submit_answer","arguments":"{\"ok\":true}"}}]}"""));
        using (fs)
        using (c)
        {
            var resp = await s.CollectAsync();
            Assert.Equal("""{"ok":true}""", resp.Response);
            var first = Assert.Single(resp.Repairs);
            Assert.Equal("""{"ok":"yes"}""", first.Response.Response);
            Assert.Equal(15, first.Response.Usage!.TotalTokens);
            Assert.Equal(4200, first.Response.Metered!.CostMicrocredits);
            Assert.Empty(first.Response.Repairs);
            Assert.Equal([new SchemaProblem { Path = "/ok", Keyword = "type", Message = "expected boolean, got string" }], first.Problems);
            var sent = fs.Requests;
            Assert.Equal(2, sent.Count);
            Assert.Equal("""{"flags":{"mode":"ask"},"messages":[{"role":"user","content":"x"},{"role":"assistant","tool_calls":[{"id":"call_1","type":"function","function":{"name":"submit_answer","arguments":"{\"ok\":\"yes\"}"}}]},{"role":"tool","content":"Your previous answer did not match the required JSON schema. Problems: /ok: expected boolean, got string. Call submit_answer again with the corrected answer.","name":"submit_answer","tool_call_id":"call_1"}],"provider":{"name":"plexon","model":"plexon-1.0"},"custom_system_prompts":"Hand in your final answer by calling the submit_answer tool, with the whole answer as its arguments. Never write the final answer as text.","mcp_tools":[{"name":"submit_answer","description":"Submits your final answer. Call it once, with the whole answer as its arguments.","inputSchema":{"type":"object","properties":{"ok":{"type":"boolean"}},"required":["ok"]}}],"tool_choice":"submit_answer"}""", sent[1].BodyText);
            Assert.Contains("\"stream\":true", sent[0].BodyText, StringComparison.Ordinal);
        }
    }

    // Go's TestCollectRepairKeepsTheMessagesAsOpened (A9): a stream opened with repair calls keeps its
    // own copy of the request, so a caller who edits its message list, or the request itself, before
    // CollectAsync does not change the repair.
    [Fact]
    public async Task Collect_RepairKeepsTheRequestAsOpened()
    {
        var msgs = new List<Message> { Message.UserText("x") };
        var tools = new List<Tool> { WeatherTool };
        var req = new ChatRequest { Messages = msgs, Tools = tools, ToolChoice = ToolChoice.None, ResponseFormat = ResponseFormat.JsonSchema("answer", AnswerSchema), MaxRepairCalls = 1 };
        var (s, fs, c) = await OpenAnswerStream(req,
            Streamed(Piece("call_1", "submit_answer", """{"ok":"yes"}""")),
            FakeServer.Json(200, """{"success":true,"response":"","tool_calls":[{"id":"call_2","type":"function","function":{"name":"submit_answer","arguments":"{\"ok\":true}"}}]}"""));
        using (fs)
        using (c)
        {
            msgs[0] = Message.UserText("changed");
            msgs.Add(Message.UserText("more"));
            tools.Clear();
            req.Instructions = "changed";
            req.MaxRepairCalls = 0;
            req.ResponseFormat = null;
            var resp = await s.CollectAsync();
            Assert.Single(resp.Repairs);
            var sent = fs.Requests;
            Assert.Equal(2, sent.Count);
            var body = sent[1].BodyText;
            Assert.StartsWith("""{"flags":{"mode":"ask"},"messages":[{"role":"user","content":"x"},{"role":"assistant",""", body, StringComparison.Ordinal);
            Assert.DoesNotContain("changed", body, StringComparison.Ordinal);
            Assert.DoesNotContain("more", body, StringComparison.Ordinal);
            Assert.Contains("""{"name":"get_weather",""", body, StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// A script that signals <paramref name="entered"/> when the request arrives and answers with
    /// <paramref name="inner"/> only once <paramref name="release"/> is set.
    /// </summary>
    internal static Script Held(TaskCompletionSource entered, TaskCompletionSource release, Script inner) =>
        async (r, ct) =>
        {
            entered.TrySetResult();
            await release.Task.WaitAsync(ct).ConfigureAwait(false);
            return await inner(r, ct).ConfigureAwait(false);
        };

    // A9 with the open still in flight: the copy is taken when ChatStreamAsync is called, so a
    // message the caller adds while the first request is on its way is in neither request.
    [Fact]
    public async Task Collect_RepairKeepsTheRequestAsCalledWhileOpening()
    {
        var msgs = new List<Message> { Message.UserText("first") };
        var req = new ChatRequest { Messages = msgs, ResponseFormat = ResponseFormat.JsonSchema("answer", AnswerSchema), MaxRepairCalls = 1 };
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var fs = new FakeServer();
        fs.On(Route,
            Held(entered, release, Streamed(Piece("call_1", "submit_answer", """{"ok":"yes"}"""))),
            FakeServer.Json(200, """{"success":true,"response":"","tool_calls":[{"id":"call_2","type":"function","function":{"name":"submit_answer","arguments":"{\"ok\":true}"}}]}"""));
        using var c = fs.NewClient(CompanyKey);
        var opening = c.Account("a").ChatStreamAsync(req);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        msgs.Add(Message.UserText("ADDED-WHILE-OPENING"));
        release.SetResult();
        var s = await opening;
        var resp = await s.CollectAsync();
        Assert.Single(resp.Repairs);
        var sent = fs.Requests;
        Assert.Equal(2, sent.Count);
        Assert.DoesNotContain("ADDED-WHILE-OPENING", sent[0].BodyText, StringComparison.Ordinal);
        Assert.DoesNotContain("ADDED-WHILE-OPENING", sent[1].BodyText, StringComparison.Ordinal);
        Assert.StartsWith("""{"flags":{"mode":"ask"},"messages":[{"role":"user","content":"first"},{"role":"assistant",""", sent[1].BodyText, StringComparison.Ordinal);
    }

    // The plain call's twin: the copy is taken when ChatAsync is called, so a message the caller
    // adds while the first request is on its way is not in the repair.
    [Fact]
    public async Task Chat_RepairKeepsTheRequestAsCalledWhileInFlight()
    {
        var msgs = new List<Message> { Message.UserText("first") };
        var req = new ChatRequest { Messages = msgs, ResponseFormat = ResponseFormat.JsonSchema("answer", AnswerSchema), MaxRepairCalls = 1 };
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var fs = new FakeServer();
        fs.On(Route,
            Held(entered, release, FakeServer.Json(200, """{"success":true,"response":"","tool_calls":[{"id":"call_1","type":"function","function":{"name":"submit_answer","arguments":"{\"ok\":\"yes\"}"}}]}""")),
            FakeServer.Json(200, """{"success":true,"response":"","tool_calls":[{"id":"call_2","type":"function","function":{"name":"submit_answer","arguments":"{\"ok\":true}"}}]}"""));
        using var c = fs.NewClient(CompanyKey);
        var call = c.Account("a").ChatAsync(req);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        msgs.Add(Message.UserText("ADDED-WHILE-IN-FLIGHT"));
        release.SetResult();
        var resp = await call;
        Assert.Single(resp.Repairs);
        var sent = fs.Requests;
        Assert.Equal(2, sent.Count);
        Assert.DoesNotContain("ADDED-WHILE-IN-FLIGHT", sent[0].BodyText, StringComparison.Ordinal);
        Assert.DoesNotContain("ADDED-WHILE-IN-FLIGHT", sent[1].BodyText, StringComparison.Ordinal);
        Assert.StartsWith("""{"flags":{"mode":"ask"},"messages":[{"role":"user","content":"first"},{"role":"assistant",""", sent[1].BodyText, StringComparison.Ordinal);
    }

    // Go's TestCollectTwiceSendsNothingMore, with a repair count: the first CollectAsync sends its one
    // repair, a second one sends nothing and throws the same exception.
    [Fact]
    public async Task Collect_TwiceWithRepairsSendsNothingMore()
    {
        var req = AnswerRequest(AnswerSchema);
        req.MaxRepairCalls = 1;
        var (s, fs, c) = await OpenAnswerStream(req,
            Streamed(Piece("call_1", "submit_answer", """{"ok":"yes"}""")),
            FakeServer.Json(200, """{"success":true,"response":"","tool_calls":[{"id":"call_2","type":"function","function":{"name":"submit_answer","arguments":"{\"ok\":\"no\"}"}}]}"""),
            FakeServer.Json(200, """{"success":true,"response":"","tool_calls":[{"id":"call_3","type":"function","function":{"name":"submit_answer","arguments":"{\"ok\":true}"}}]}"""));
        using (fs)
        using (c)
        {
            var e1 = await Assert.ThrowsAsync<PlexonSchemaMismatchException>(() => s.CollectAsync());
            Assert.Single(e1.Response!.Repairs);
            var e2 = await Assert.ThrowsAsync<PlexonSchemaMismatchException>(() => s.CollectAsync());
            Assert.Same(e1, e2);
            Assert.Equal(2, fs.Requests.Count);
        }
    }

    // Go's TestCollectNeverRepairsAStreamThatDidNotEnd: a stream that failed, or was closed before its
    // end, is never repaired, whatever the count.
    [Fact]
    public async Task Collect_NeverRepairsAStreamThatDidNotEnd()
    {
        var req = AnswerRequest(AnswerSchema);
        req.MaxRepairCalls = 3;
        {
            var (s, fs, c) = await OpenAnswerStream(req, FakeServer.Stream(Piece("call_1", "submit_answer", """{"ok":"yes"}""")));
            using (fs)
            using (c)
            {
                var e = await Assert.ThrowsAnyAsync<Exception>(() => s.CollectAsync());
                Assert.IsType<PlexonStreamCutException>(e);
                Assert.Equal("""{"ok":"yes"}""", s.GetResponse().Response);
                Assert.Single(fs.Requests);
            }
        }
        {
            var (s, fs, c) = await OpenAnswerStream(req, Streamed(Piece("call_1", "submit_answer", """{"ok":"yes"}""")));
            using (fs)
            using (c)
            {
                await foreach (var _ in s)
                {
                    break;
                }
                var resp = await s.CollectAsync();
                Assert.Equal("""{"ok":"yes"}""", resp.Response);
                Assert.Empty(resp.Repairs);
                Assert.Single(fs.Requests);
            }
        }
    }

    // The body's strings are escaped as Go's encoding/json escapes them: <, > and & as <,
    // > and & with lower-case hex, the short escapes Go writes, other control characters as
    // \u00xx, U+2028 and U+2029 escaped, every other character (Greek, an emoji, DEL) as UTF-8.
    [Fact]
    public async Task Body_EscapesAsGoDoes()
    {
        using var fs = new FakeServer();
        fs.On(Route, FakeServer.Json(200, """{"success":true,"response":"ok"}"""));
        using var c = fs.NewClient(CompanyKey);
        await c.Account("a").ChatAsync(new ChatRequest { Messages = [Message.UserText("a<b>&c \u0001\b\f\n\r\t\"\\ \u2028\u2029 \u001f αβ 😀 \u007f")] });
        Assert.Equal("{\"flags\":{\"mode\":\"ask\"},\"messages\":[{\"role\":\"user\",\"content\":\"a\\u003cb\\u003e\\u0026c \\u0001\\b\\f\\n\\r\\t\\\"\\\\ \\u2028\\u2029 \\u001f αβ 😀 \u007f\"}],\"provider\":{\"name\":\"plexon\",\"model\":\"plexon-1.0\"}}", fs.Last().BodyText);
    }

    // The same escapes on the UTF-8 path: a schema is written as a JsonElement, so its strings reach
    // the encoder as UTF-8, a value and a member name alike.
    [Fact]
    public async Task Body_EscapesASchemaAsGoDoes()
    {
        using var fs = new FakeServer();
        fs.On(Route, FakeServer.Json(200, """{"success":true,"response":"","tool_calls":[{"id":"call_1","type":"function","function":{"name":"submit_answer","arguments":"{}"}}]}"""));
        using var c = fs.NewClient(CompanyKey);
        var schema = Json("{\"type\":\"object\",\"description\":\"a<b>&c \u00e9 \U0001F600 \\u2028 \\u0001\",\"properties\":{\"k<>&\u00e9\U0001F600\\u2028\\u0001\":{\"type\":\"string\"}}}");
        await c.Account("a").ChatAsync(new ChatRequest { Messages = [Message.UserText("x")], ResponseFormat = ResponseFormat.JsonSchema("answer", schema, delivery: Delivery.Tool) });
        const string Want = "\"inputSchema\":{\"type\":\"object\",\"description\":\"a\\u003cb\\u003e\\u0026c \u00e9 \U0001F600 \\u2028 \\u0001\",\"properties\":{\"k\\u003c\\u003e\\u0026\u00e9\U0001F600\\u2028\\u0001\":{\"type\":\"string\"}}}}]";
        Assert.Contains(Want, fs.Last().BodyText, StringComparison.Ordinal);
    }
}
