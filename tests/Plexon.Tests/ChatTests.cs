using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Plexon.Tests.Fake;
using static Plexon.Tests.ErrorTests;

namespace Plexon.Tests;

/// <summary>
/// The chat tests of Go's chat_test.go that the foundation's tests do not already cover, with their
/// wire scripts unchanged, and the tests of the response format and tool choice none.
/// </summary>
public class ChatTests
{
    private const string Route = "POST /api/v1/chat";

    // The events of the API page's "A streamed turn", with a keep-alive and a reasoning event added.
    private static readonly string[] BakeryStream =
    [
        ": plexon-keepalive",
        """data:{"type":"reasoning","content":"","reasoning":"A short name.","tool_id":"","name":"","args":"","error":"","is_done":false}""",
        """data:{"type":"content","content":"\"Crumb & K","tool_id":"","name":"","args":"","error":"","is_done":false}""",
        """data: {"type":"content","content":"ettle\"","tool_id":"","name":"","args":"","error":"","is_done":false}""",
        """data:{"type":"usage","content":"","tool_id":"","name":"","args":"","error":"","is_done":false,"usage":{"prompt_tokens":8796,"completion_tokens":23,"total_tokens":8819}}""",
        """data:{"type":"metered","content":"","tool_id":"","name":"","args":"","error":"","is_done":false,"metered":{"cost":0,"cost_microcredits":161760,"rate_card":"peak","included_used":0,"included_limit":0,"purchased":0,"pool":19732}}""",
        "data:[DONE]",
    ];

    private static ChatRequest X() => new() { Messages = [Message.UserText("x")] };

    private static Task<ChatStream> ChatOnce(PlexonClient c) => c.Account("a").ChatStreamAsync(X());

    private static JsonElement Json(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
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

    /// <summary>
    /// Fails unless the list refuses an edit. Go hands out copies a caller may edit; C# hands out
    /// read-only copies, so an edit cannot even be tried on what the stream gathers.
    /// </summary>
    private static void AssertCannotEdit<T>(IReadOnlyList<T> list, T item) =>
        Assert.Throws<NotSupportedException>(() => ((IList<T>)list)[0] = item);

    /// <summary>Fails unless every property of the type is read-only or init-only: an edit cannot reach a shared value.</summary>
    private static void AssertImmutable(Type t)
    {
        foreach (var p in t.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            var set = p.SetMethod;
            Assert.True(set is null || !set.IsPublic || set.ReturnParameter.GetRequiredCustomModifiers().Contains(typeof(IsExternalInit)),
                $"{t.Name}.{p.Name} has a public setter");
        }
    }

    // Go's TestChatSendsThePageShape.
    [Fact]
    public async Task Chat_SendsThePageShape()
    {
        using var fs = new FakeServer();
        fs.On(Route, FakeServer.Json(200, """
            {"success": true, "response": "<final>true</final>\nHi. What are you working on?",
            "usage": {"prompt_tokens": 8824, "completion_tokens": 9, "total_tokens": 8833, "prompt_tokens_details": {"cached_tokens": 8704}},
            "metered": {"cost": 0, "cost_microcredits": 425280, "rate_card": "peak", "included_used": 0, "included_limit": 0, "purchased": 0, "pool": 19999}}
            """, "X-Plexon-Marketplaces: clinic"));
        using var c = fs.NewClient(CompanyKey);

        var acct = c.Account("cust-4821", new AccountOptions { Group = "staff", Customer = "order+77" });
        var resp = await acct.ChatAsync(new ChatRequest
        {
            Messages = [Message.UserText("Hi")],
            Persona = "You are the help desk of Acme Bakery.",
            Instructions = "Acme Bakery opens at 7:00.",
            SmallPrompt = true,
            SystemInfo = new SystemInfo { DateTime = "2026-11-27" },
        });
        Assert.Equal("Hi. What are you working on?", resp.Response);
        Assert.True(resp.Success);
        Assert.Equal(425280, resp.Metered!.CostMicrocredits);
        Assert.Equal(19999, resp.Metered.Pool);
        Assert.Equal(8704, resp.Usage!.PromptTokensDetails!.CachedTokens);
        Assert.Equal(["clinic"], resp.Marketplaces!);

        var req = fs.Last();
        Assert.Equal("Bearer " + CompanyKey, req.Header("Authorization"));
        Assert.Equal("cust-4821", req.Header("X-Plexon-Handle"));
        Assert.Equal("staff", req.Header("X-Plexon-Group"));
        Assert.Equal("order+77", req.Header("X-Plexon-Customer"));
        Assert.Equal("application/json", req.Header("Content-Type"));
        Assert.Equal("""{"flags":{"mode":"ask","disable_system_prompts":true},"messages":[{"role":"user","content":"Hi"}],"provider":{"name":"plexon","model":"plexon-1.0"},"persona_system_prompt":"You are the help desk of Acme Bakery.","custom_system_prompts":"Acme Bakery opens at 7:00.","system_info":{"date_time":"2026-11-27"}}""", req.BodyText);
    }

    // Every field of ChatRequest, by its wire name and in Go's order.
    [Fact]
    public async Task Chat_SendsEveryField()
    {
        using var fs = new FakeServer();
        fs.On(Route, FakeServer.Json(200, """{"success":true,"response":"Hi"}"""));
        using var c = fs.NewClient(CompanyKey);
        await using var s = await c.Account("a").ChatStreamAsync(new ChatRequest
        {
            Messages = [Message.UserText("x")],
            Model = Model.Code,
            Mode = Mode.Summarizer,
            MaxTokens = 500,
            SessionId = "s1",
            Persona = "P",
            PersonaName = "writer",
            PersonaRules = "R",
            Instructions = "I",
            SmallPrompt = true,
            SystemInfo = new SystemInfo { DateTime = "2026-11-27", Locale = "el-GR", Timezone = "Europe/Athens" },
            Tools = [new Tool { Name = "t", Description = "d", InputSchema = Json("""{"type":"object"}""") }],
            ToolChoice = ToolChoice.Auto,
            WebTools = new WebTools { Search = true },
            ResponseStyle = "concise",
            InputModality = "voice",
            Examples = [new Example { Input = "a", Output = "b", Label = "l" }, new Example { Input = "c", Output = "d" }],
            ResponseFormat = ResponseFormat.JsonSchema("answer", Json("""{"type":"object"}""")),
        });
        Assert.Equal("""{"flags":{"mode":"summarizer","disable_system_prompts":true},"messages":[{"role":"user","content":"x"}],"provider":{"name":"plexon","model":"plexon-1.0-code","max_tokens":500},"stream":true,"session_id":"s1","persona_system_prompt":"P","persona_name":"writer","persona_overlay_prompt":"R","custom_system_prompts":"I","system_info":{"date_time":"2026-11-27","locale":"el-GR","timezone":"Europe/Athens"},"mcp_tools":[{"name":"t","description":"d","inputSchema":{"type":"object"}}],"tool_choice":"auto","response_style":"concise","input_modality":"voice","examples":[{"input":"a","output":"b","label":"l"},{"input":"c","output":"d"}],"web_tools":{"search":true},"response_format":{"type":"json_schema","json_schema":{"name":"answer","schema":{"type":"object"},"strict":true}}}""", fs.Last().BodyText);
    }

    // Empty strings and empty lists are left out, as Go's omitempty leaves them out.
    [Fact]
    public async Task Chat_LeavesEmptyFieldsOut()
    {
        using var fs = new FakeServer();
        fs.On(Route, FakeServer.Json(200, """{"success":true,"response":"Hi"}"""));
        using var c = fs.NewClient(CompanyKey);
        await c.Account("a").ChatAsync(new ChatRequest
        {
            Messages = [Message.UserText("x")],
            Model = "",
            Mode = "",
            SessionId = "",
            Persona = "",
            PersonaName = "",
            PersonaRules = "",
            Instructions = "",
            SystemInfo = new SystemInfo { DateTime = "", Locale = "" },
            Tools = [],
            ToolChoice = "",
            ResponseStyle = "",
            InputModality = "",
            Examples = [],
        });
        Assert.Equal("""{"flags":{"mode":"ask"},"messages":[{"role":"user","content":"x"}],"provider":{"name":"plexon","model":"plexon-1.0"},"system_info":{}}""", fs.Last().BodyText);
    }

    // Go's TestChatStreamGathersTheTurn.
    [Fact]
    public async Task ChatStream_GathersTheTurn()
    {
        using var fs = new FakeServer();
        fs.On(Route, FakeServer.Stream(BakeryStream));
        using var c = fs.NewClient(CompanyKey);
        await using var s = await c.Account("cust-4821").ChatStreamAsync(new ChatRequest { Messages = [Message.UserText("Give me one name for a bakery.")] });

        var events = await All(s);
        Assert.Equal("\"Crumb & K|ettle\"", string.Join("|", events.Where(e => e.Type == ChatEventType.Content).Select(e => e.Text)));
        Assert.Equal([ChatEventType.Reasoning, ChatEventType.Content, ChatEventType.Content, ChatEventType.Usage, ChatEventType.Metered], events.Select(e => e.Type));
        var resp = s.GetResponse();
        Assert.Equal("\"Crumb & Kettle\"", resp.Response);
        Assert.Equal("A short name.", resp.Reasoning);
        Assert.Equal(8819, resp.Usage!.TotalTokens);
        Assert.Equal(19732, resp.Metered!.Pool);
        Assert.Equal(["alpha", "beta"], s.Marketplaces!);
        Assert.Equal(["alpha", "beta"], resp.Marketplaces!);
        Assert.True(fs.Last().Json().GetProperty("stream").GetBoolean());
    }

    // Go's TestChatStreamSkipsAFrameOfATypeItDoesNotKnow. A frame of a type the library does not
    // know is skipped, and so is a member it does not know; older servers sent service_tier as
    // both. A client may meet an older server or a frame added after its release, and the answer
    // must still come out whole.
    [Fact]
    public async Task ChatStream_SkipsAFrameOfATypeItDoesNotKnow()
    {
        using var fs = new FakeServer();
        fs.On(Route, FakeServer.Stream(
            """data:{"type":"content","content":"\"Crumb & Kettle\"","is_done":false,"service_tier":"premium"}""",
            """data:{"type":"usage","content":"","is_done":false,"usage":{"prompt_tokens":8796,"completion_tokens":23,"total_tokens":8819}}""",
            """data:{"type":"service_tier","content":"","tool_id":"","name":"","args":"","error":"","is_done":false,"service_tier":"premium"}""",
            """data:{"type":"metered","content":"","is_done":false,"metered":{"cost":0,"cost_microcredits":161760,"rate_card":"peak","included_used":0,"included_limit":0,"purchased":0,"pool":19732}}""",
            "data:[DONE]"));
        using var c = fs.NewClient(CompanyKey);
        await using var s = await c.Account("cust-4821").ChatStreamAsync(new ChatRequest { Messages = [Message.UserText("Give me one name for a bakery.")] });

        var events = await All(s);
        Assert.Equal([ChatEventType.Content, ChatEventType.Usage, ChatEventType.Metered], events.Select(e => e.Type));
        var resp = s.GetResponse();
        Assert.Equal("\"Crumb & Kettle\"", resp.Response);
        Assert.Equal(8819, resp.Usage!.TotalTokens);
        Assert.Equal(19732, resp.Metered!.Pool);
    }

    // Go's TestChatStreamStripsAMarkerSplitAcrossPieces.
    [Fact]
    public async Task ChatStream_StripsAMarkerSplitAcrossPieces()
    {
        using var fs = new FakeServer();
        fs.On(Route, FakeServer.Stream(
            """data:{"type":"content","content":"<final>tr"}""",
            """data:{"type":"content","content":"ue</final>\nHel"}""",
            """data:{"type":"content","content":"lo"}""",
            "data:[DONE]"));
        using var c = fs.NewClient(CompanyKey);
        var s = await ChatOnce(c);
        var resp = await s.CollectAsync();
        Assert.Equal("Hello", resp.Response);
    }

    // Go's TestChatStreamRebuildsToolCalls.
    [Fact]
    public async Task ChatStream_RebuildsToolCalls()
    {
        using var fs = new FakeServer();
        fs.On(Route, FakeServer.Stream(
            """data:{"type":"tool_call","tool_id":"call_a","name":"get_weather","args":"{\"city\":"}""",
            """data:{"type":"tool_call","tool_id":"call_b","name":"get_time","args":"{}"}""",
            """data:{"type":"tool_call","tool_id":"call_a","name":"get_weather","args":"\"Athens\"}"}""",
            """data:{"type":"reasoning_items","reasoning_items":[{"id":"r1"}]}""",
            "data:[DONE]"));
        using var c = fs.NewClient(CompanyKey);
        var tool = new Tool { Name = "get_weather", Description = "The weather in a city.", InputSchema = Json("""{"type":"object"}""") };
        var s = await c.Account("a").ChatStreamAsync(new ChatRequest
        {
            Messages = [Message.UserText("Weather?")],
            Tools = [tool],
            ToolChoice = ToolChoice.Required,
        });
        var resp = await s.CollectAsync();
        Assert.Equal(2, resp.ToolCalls!.Count);
        Assert.Equal("Athens", resp.ToolCalls[0].DecodeArguments(TestJsonContext.Default.WeatherArgs)!.City);
        Assert.Equal("function", resp.ToolCalls[0].Type);
        Assert.Equal("call_b", resp.ToolCalls[1].Id);

        // The follow-up turn sends the assistant message and the tool result.
        var msg = resp.ToMessage();
        var b = PlexonJson.ToText([msg, Message.ToolResult(resp.ToolCalls[0], "18C")], PlexonJsonContext.Default.MessageArray);
        Assert.Equal("""[{"role":"assistant","tool_calls":[{"id":"call_a","type":"function","function":{"name":"get_weather","arguments":"{\"city\":\"Athens\"}"}},{"id":"call_b","type":"function","function":{"name":"get_time","arguments":"{}"}}],"reasoning_items":[{"id":"r1"}]},{"role":"tool","content":"18C","name":"get_weather","tool_call_id":"call_a"}]""", b);
        var body = fs.Last().Json();
        Assert.Equal("required", body.GetProperty("tool_choice").GetString());
        Assert.Equal(1, body.GetProperty("mcp_tools").GetArrayLength());
    }

    // Go's TestChatStreamErrorAfterItOpened, its chat half: the part that arrived is kept.
    [Fact]
    public async Task ChatStream_ErrorAfterItOpened()
    {
        using var fs = new FakeServer();
        fs.On(Route, FakeServer.Stream(
            """data:{"type":"content","content":"Half an ans"}""",
            """data:{"type":"metered","metered":{"cost":0,"cost_microcredits":90000,"rate_card":"peak","purchased":0}}""",
            """data:{"type":"error","error":"The model stopped answering.","kind":"server_restarting","status":503,"retry_after":1,"is_done":true}"""));
        using var c = fs.NewClient(CompanyKey);
        var s = await ChatOnce(c);
        var pe = await Assert.ThrowsAsync<PlexonException>(() => s.CollectAsync());
        Assert.Equal(ErrorKey.ServerRestarting, pe.Key);
        Assert.True(pe.InStream);
        Assert.Equal(503, pe.Status);
        Assert.Equal(TimeSpan.FromSeconds(1), pe.RetryAfter);
        Assert.Equal("The model stopped answering.", pe.Message);
        var resp = s.GetResponse();
        Assert.Equal("Half an ans", resp.Response);
        Assert.Equal(90000, resp.Metered!.CostMicrocredits);
    }

    // Go's TestChatStreamProcessingFailedIsRetryable. A streamed call by key that Plexon could not
    // answer ends with an error event of kind processing_failed: every model's reply was refused,
    // or every model was busy. Both frames are the server's bytes. The same turn may be sent again,
    // so the error is retryable, and it came after the stream opened.
    [Theory]
    [InlineData(
        """data:{"type":"error","error":"Plexon could not answer this request. Try again in a few minutes.","kind":"processing_failed","is_done":true}""",
        "Plexon could not answer this request. Try again in a few minutes.", 0, 0)]
    [InlineData(
        """data:{"type":"error","error":"Plexon is busy right now. Try again in a few minutes.","kind":"processing_failed","status":429,"retry_after":20,"is_done":true}""",
        "Plexon is busy right now. Try again in a few minutes.", 429, 20)]
    public async Task ChatStream_ProcessingFailedIsRetryable(string frame, string message, int status, int retryAfter)
    {
        using var fs = new FakeServer();
        fs.On(Route, FakeServer.Stream(frame));
        using var c = fs.NewClient(CompanyKey);
        var s = await ChatOnce(c);
        var pe = await Assert.ThrowsAsync<PlexonException>(() => s.CollectAsync());
        Assert.Equal(ErrorKey.ProcessingFailed, pe.Key);
        Assert.True(pe.Retryable);
        Assert.True(pe.InStream);
        Assert.Equal(status, pe.Status);
        Assert.Equal(TimeSpan.FromSeconds(retryAfter), pe.RetryAfter);
        Assert.Equal(message, pe.Message);
    }

    // A chat call by key that is not streamed and failed says on its failure body whether it was
    // charged. The bodies are the server's bytes (server/internal/proxy/overflow.go, chargedFailure):
    // true, false, and the member absent, which is what an older server sends and what the server
    // sends when it cannot say. Absent reads as null, never as false.
    [Theory]
    [InlineData("""{"error":"processing_failed","message":"Plexon could not answer this request. Try again in a few minutes.","code":502,"charged":true}""", ErrorKey.ProcessingFailed, true)]
    [InlineData("""{"error":"processing_failed","message":"Plexon could not answer this request. Try again in a few minutes.","code":502,"charged":false}""", ErrorKey.ProcessingFailed, false)]
    [InlineData("""{"error":"processing_failed","message":"Plexon could not answer this request. Try again in a few minutes.","code":502}""", ErrorKey.ProcessingFailed, null)]
    [InlineData("""{"error":"api_error_summarizer","message":"Plexon could not answer this request. Try again in a few minutes.","code":502,"charged":false}""", ErrorKey.SummarizerFailed, false)]
    // A charged of the wrong type is read as absent, as every other member of the body is.
    [InlineData("""{"error":"processing_failed","message":"Plexon could not answer this request. Try again in a few minutes.","code":502,"charged":"false"}""", ErrorKey.ProcessingFailed, null)]
    public async Task Chat_FailureSaysWhetherItWasCharged(string body, string key, bool? charged)
    {
        using var fs = new FakeServer();
        fs.On(Route, FakeServer.Json(502, body + "\n"));
        using var c = fs.NewClient(CompanyKey);

        var pe = await Assert.ThrowsAsync<PlexonException>(() => c.Account("a").ChatAsync(X()));
        Assert.Equal(key, pe.Key);
        Assert.Equal(502, pe.Status);
        Assert.False(pe.InStream);
        Assert.Equal("Plexon could not answer this request. Try again in a few minutes.", pe.Message);
        Assert.Equal(charged, pe.Charged);
    }

    // A chat stream by key that failed says on its error event whether it was charged. The frames are
    // the server's bytes, the member written just before is_done: true, false (with a status, and
    // without one, as for a reply that was the text of a tool call), and the member absent. Absent is
    // what the server_restarting event of a stream a Plexon update cut sends, what an older server
    // sends, and what the server sends when a debit's write did not come back clean. Absent reads as
    // null, never as false. Each frame is read both ways: through CollectAsync and the event loop.
    [Theory]
    [InlineData("""data:{"type":"error","error":"Plexon could not answer this request. Try again in a few minutes.","kind":"processing_failed","status":502,"charged":true,"is_done":true}""", "processing_failed", 502, true)]
    [InlineData("""data:{"type":"error","error":"Plexon could not answer this request. Try again in a few minutes.","kind":"processing_failed","charged":false,"is_done":true}""", "processing_failed", 0, false)]
    [InlineData("""data:{"type":"error","error":"The model refused this request as it was sent. Change what you sent and try again.","kind":"provider_rejected","status":400,"charged":false,"is_done":true}""", "provider_rejected", 400, false)]
    [InlineData("""data:{"type":"error","error":"Plexon is updating. Try again in a moment.","kind":"server_restarting","status":503,"is_done":true}""", "server_restarting", 503, null)]
    [InlineData("""data:{"type":"error","error":"Plexon could not answer this request. Try again in a few minutes.","kind":"processing_failed","is_done":true}""", "processing_failed", 0, null)]
    public async Task ChatStream_ErrorEventReadsCharged(string frame, string kind, int status, bool? charged)
    {
        foreach (var collect in new[] { true, false })
        {
            using var fs = new FakeServer();
            fs.On(Route, FakeServer.Stream(frame));
            using var c = fs.NewClient(CompanyKey);
            var s = await ChatOnce(c);
            var pe = await Assert.ThrowsAsync<PlexonException>(async () =>
            {
                if (collect)
                {
                    await s.CollectAsync();
                    return;
                }
                await foreach (var _ in s)
                {
                }
            });
            Assert.True(pe.InStream);
            Assert.Equal(kind, pe.Key);
            Assert.Equal(status, pe.Status);
            Assert.Equal(charged, pe.Charged);
        }
    }

    // Go's TestStreamLostConnectionIsACut, its chat half.
    [Fact]
    public async Task ChatStream_StreamLostConnectionIsACut()
    {
        using var fs = new FakeServer();
        fs.On(Route, FakeServer.StreamThenDrop("""data:{"type":"content","content":"Half"}"""));
        using var c = fs.NewClient(CompanyKey);
        var s = await ChatOnce(c);
        await Assert.ThrowsAsync<PlexonStreamCutException>(() => s.CollectAsync());
        Assert.Equal("Half", s.GetResponse().Response);
    }

    // Go's TestStreamCutInTheMiddleOfALineIsACut, its chat half.
    [Fact]
    public async Task ChatStream_StreamCutInTheMiddleOfALineIsACut()
    {
        using var fs = new FakeServer();
        fs.On(Route, FakeServer.Body(200, "text/event-stream", async w =>
            await w.WriteAsync("data:{\"type\":\"content\",\"content\":\"Hello\"}\n\ndata:{\"type\":\"content\",\"content\":\"wor")));
        using var c = fs.NewClient(CompanyKey);
        var s = await ChatOnce(c);
        await Assert.ThrowsAsync<PlexonStreamCutException>(() => s.CollectAsync());
        Assert.Equal("Hello", s.GetResponse().Response);
    }

    // Go's TestSummarizerAnswersWholeOnAStream.
    [Fact]
    public async Task SummarizerAnswersWholeOnAStream()
    {
        using var fs = new FakeServer();
        fs.On(Route, FakeServer.Json(200, """{"success":true,"response":"A summary."}"""));
        using var c = fs.NewClient(CompanyKey);
        var s = await c.Account("a").ChatStreamAsync(new ChatRequest { Mode = Mode.Summarizer, Messages = [Message.UserText("x")] });
        var resp = await s.CollectAsync();
        Assert.Equal("A summary.", resp.Response);
        Assert.Null(resp.Metered);
    }

    // Go's TestMistakesAreRefusedBeforeARequest, its chat part.
    [Fact]
    public async Task MistakesAreRefusedBeforeARequest_AChatWithNoMessages()
    {
        using var fs = new FakeServer();
        using var c = fs.NewClient(CompanyKey);
        var acct = c.Account("a");
        await Assert.ThrowsAsync<ArgumentException>(() => acct.ChatAsync(new ChatRequest()));
        await Assert.ThrowsAsync<ArgumentException>(() => acct.ChatStreamAsync(new ChatRequest { Messages = [] }));
        await Assert.ThrowsAsync<ArgumentNullException>(() => acct.ChatAsync(null!));
        Assert.Empty(fs.Requests);
    }

    // Go's TestConversationRollsBack.
    [Fact]
    public void Conversation_RollsBack()
    {
        var conv = new Conversation();
        conv.Add(Message.UserText("one"), Message.AssistantText("two"));
        var mark = conv.Count;
        conv.Add(Message.UserText("three"));
        var got = conv.GetMessages();
        AssertCannotEdit(got, got[0] with { Role = "changed" });
        conv.Truncate(mark);
        Assert.Equal(3, got.Count); // the copy taken before is the caller's own
        var msgs = conv.GetMessages();
        Assert.Equal(2, msgs.Count);
        Assert.Equal(Role.User, msgs[0].Role);
        conv.Truncate(-1);
        Assert.Equal(0, conv.Count);
        conv.Add(Message.UserText("again"));
        conv.Reset();
        Assert.Equal(0, conv.Count);
    }

    [Fact]
    public void Conversation_IsSafeForConcurrentUse()
    {
        var conv = new Conversation();
        Parallel.For(0, 1000, i =>
        {
            conv.Add(Message.UserText(i.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            _ = conv.GetMessages();
        });
        Assert.Equal(1000, conv.Count);
    }

    // Go's TestChatStreamEmitsAReplyThatLooksLikeTheMarkersStart.
    [Fact]
    public async Task ChatStream_EmitsAReplyThatLooksLikeTheMarkersStart()
    {
        using var fs = new FakeServer();
        fs.On(Route, FakeServer.Stream("""data:{"type":"content","content":"<fin"}""", "data:[DONE]"));
        using var c = fs.NewClient(CompanyKey);
        await using var s = await ChatOnce(c);
        var events = await All(s);
        Assert.Equal(["<fin"], events.Select(e => e.Text));
        Assert.Equal("<fin", s.GetResponse().Response);
    }

    // Before the end, a held-back reply is still the reply.
    [Fact]
    public async Task ChatStream_ResponseHoldsAHeldBackReply()
    {
        using var fs = new FakeServer();
        fs.On(Route, FakeServer.StreamThenDrop("""data:{"type":"content","content":"<fin"}"""));
        using var c = fs.NewClient(CompanyKey);
        var s = await ChatOnce(c);
        await Assert.ThrowsAsync<PlexonStreamCutException>(() => s.CollectAsync());
        Assert.Equal("<fin", s.GetResponse().Response);
    }

    // Go's TestChatStreamTrimsAfterAMarkerThatEndsAPiece.
    [Fact]
    public async Task ChatStream_TrimsAfterAMarkerThatEndsAPiece()
    {
        using var fs = new FakeServer();
        fs.On(Route, FakeServer.Stream("""data:{"type":"content","content":"<final>true</final>"}""", """data:{"type":"content","content":"\n"}""", """data:{"type":"content","content":"\nHello\n"}""", "data:[DONE]"));
        using var c = fs.NewClient(CompanyKey);
        var resp = await (await ChatOnce(c)).CollectAsync();
        Assert.Equal("Hello\n", resp.Response);
    }

    // Go's TestChatStreamWholeAnswerKeepsReasoningAndWindow.
    [Fact]
    public async Task ChatStream_WholeAnswerKeepsReasoningAndWindow()
    {
        using var fs = new FakeServer();
        fs.On(Route, FakeServer.Json(200, """{"success":true,"response":"A summary.","reasoning":"because","context_window":180000}"""));
        using var c = fs.NewClient(CompanyKey);
        var resp = await (await ChatOnce(c)).CollectAsync();
        Assert.Equal("because", resp.Reasoning);
        Assert.Equal(180000, resp.ContextWindow);
    }

    // Go's TestChatStreamUsageCarriesTheContextWindow.
    [Fact]
    public async Task ChatStream_UsageCarriesTheContextWindow()
    {
        using var fs = new FakeServer();
        fs.On(Route, FakeServer.Stream("""data:{"type":"usage","usage":{"prompt_tokens":10,"completion_tokens":2,"total_tokens":12},"context_window":180000}""", "data:[DONE]"));
        using var c = fs.NewClient(CompanyKey);
        var resp = await (await ChatOnce(c)).CollectAsync();
        Assert.Equal(180000, resp.ContextWindow);
        Assert.Equal(12, resp.Usage!.TotalTokens);
    }

    // Go's TestToolCallPieceWithNoIDJoinsTheLastCall.
    [Fact]
    public async Task ToolCallPieceWithNoIDJoinsTheLastCall()
    {
        using var fs = new FakeServer();
        fs.On(Route, FakeServer.Stream(
            """data:{"type":"tool_call","tool_id":"call_1","name":"get_weather","args":"{\"city\":"}""",
            """data:{"type":"tool_call","tool_id":"","name":"","args":"\"Athens\"}"}""",
            "data:[DONE]"));
        using var c = fs.NewClient(CompanyKey);
        var resp = await (await ChatOnce(c)).CollectAsync();
        var call = Assert.Single(resp.ToolCalls!);
        Assert.Equal("""{"city":"Athens"}""", call.Function.Arguments);
    }

    // Credits is the exact cost of a real charge, and an answer with no charge (a summary) has no Metered.
    [Fact]
    public async Task MeteredCreditsOnARealChargeAndNoneOnASummary()
    {
        using var fs = new FakeServer();
        fs.On(Route,
            FakeServer.Json(200, """{"success":true,"response":"Hi","metered":{"cost":0,"cost_microcredits":161760,"rate_card":"peak","included_used":0,"included_limit":0,"purchased":0,"pool":19732}}"""),
            FakeServer.Json(200, """{"success":true,"response":"A summary."}"""));
        using var c = fs.NewClient(CompanyKey);
        var paid = await c.Account("a").ChatAsync(X());
        Assert.Equal(0.16176m, paid.Metered!.Credits);
        Assert.Equal(0, paid.Metered.Cost);
        var summary = await c.Account("a").ChatAsync(new ChatRequest { Mode = Mode.Summarizer, Messages = [Message.UserText("x")] });
        Assert.Null(summary.Metered);
    }

    // A tool with no schema is the caller's mistake: say which tool before anything is sent.
    [Fact]
    public async Task AToolWithNoSchemaIsRefusedBeforeARequest()
    {
        using var fs = new FakeServer();
        using var c = fs.NewClient(CompanyKey);
        var acct = c.Account("a");
        var request = new ChatRequest
        {
            Messages = [Message.UserText("x")],
            Tools = [new Tool { Name = "get_weather", Description = "d", InputSchema = Json("""{"type":"object"}""") }, new Tool { Name = "lookup_order", Description = "d" }],
        };
        var e = await Assert.ThrowsAsync<ArgumentException>(() => acct.ChatAsync(request));
        Assert.Contains("lookup_order", e.Message, StringComparison.Ordinal);
        Assert.Equal("request", e.ParamName);
        e = await Assert.ThrowsAsync<ArgumentException>(() => acct.ChatStreamAsync(request));
        Assert.Contains("lookup_order", e.Message, StringComparison.Ordinal);
        Assert.Empty(fs.Requests);
    }

    // A null entry would go out as "mcp_tools":[null], which the server cannot read.
    [Fact]
    public async Task ANullToolIsRefusedBeforeARequest()
    {
        using var fs = new FakeServer();
        using var c = fs.NewClient(CompanyKey);
        var acct = c.Account("a");
        var request = new ChatRequest { Messages = [Message.UserText("x")], Tools = [null!] };
        var e = await Assert.ThrowsAsync<ArgumentException>(() => acct.ChatAsync(request));
        Assert.Contains("null tool", e.Message, StringComparison.Ordinal);
        Assert.Empty(fs.Requests);
    }

    // Greek text whose character is split across two reads of the body comes through whole.
    [Fact]
    public async Task ChatStream_JoinsAUtf8CharacterSplitAcrossReads()
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes("data:{\"type\":\"content\",\"content\":\"Γεια σου\"}\n\ndata:[DONE]\n\n");
        var cut = Array.IndexOf(bytes, (byte)0xCE) + 1; // between the two bytes of Γ
        using var fs = new FakeServer();
        fs.On(Route, FakeServer.Body(200, "text/event-stream", async w =>
        {
            await w.WriteAsync(bytes[..cut]);
            await w.WriteAsync(bytes[cut..]);
        }));
        using var c = fs.NewClient(CompanyKey);
        var resp = await (await ChatOnce(c)).CollectAsync();
        Assert.Equal("Γεια σου", resp.Response);
    }

    // A tool call with "function": null, or nulls inside it, reads as Go reads it: empty name and arguments.
    [Fact]
    public async Task AToolCallWithANullFunctionReadsAsZeroValues()
    {
        const string body = """{"success":true,"response":"","tool_calls":[{"id":"call_1","type":"function","function":null},{"id":"call_2","type":"function","function":{"name":null,"arguments":null}}]}""";
        using var fs = new FakeServer();
        fs.On(Route, FakeServer.Json(200, body));
        using var c = fs.NewClient(CompanyKey);

        var plain = await c.Account("a").ChatAsync(X());
        var streamed = await (await ChatOnce(c)).CollectAsync();
        foreach (var resp in new[] { plain, streamed })
        {
            Assert.Equal(2, resp.ToolCalls!.Count);
            foreach (var call in resp.ToolCalls)
            {
                Assert.Equal("", call.Function.Name);
                Assert.Equal("", call.Function.Arguments);
            }
            Assert.Equal("call_2", resp.ToolCalls[1].Id);
        }
    }

    // A source with "url": null on a stream reads as an empty address: kept, and not de-duplicated.
    [Fact]
    public async Task ChatStream_KeepsASourceWithANullUrl()
    {
        using var fs = new FakeServer();
        fs.On(Route, FakeServer.Stream(
            """data:{"type":"sources","sources":[{"title":"A","url":null},{"title":"B","url":null}]}""",
            """data:{"type":"content","content":"Hi"}""",
            "data:[DONE]"));
        using var c = fs.NewClient(CompanyKey);
        var resp = await (await ChatOnce(c)).CollectAsync();
        Assert.Equal(2, resp.Sources!.Count);
        Assert.Equal("", resp.Sources[0].Url);
        Assert.Equal("B", resp.Sources[1].Title);
    }

    // Go's TestChatSendsWebToolsOnlyWhenAsked.
    [Fact]
    public async Task ChatSendsWebToolsOnlyWhenAsked()
    {
        using var fs = new FakeServer();
        fs.On(Route, FakeServer.Json(200, """{"success":true,"response":"Hi"}"""));
        using var c = fs.NewClient(CompanyKey);
        var acct = c.Account("a");
        (WebTools? Web, string Want)[] cases =
        [
            (null, ""),
            (new WebTools(), ""),
            (new WebTools { Search = true }, """{"search":true}"""),
            (new WebTools { ReadUrls = true }, """{"read_urls":true}"""),
            (new WebTools { Search = true, ReadUrls = true, Deep = true }, """{"search":true,"read_urls":true,"deep":true}"""),
            (new WebTools { Deep = true }, """{"deep":true}"""), // the server's refusal is the contract, not the client's
        ];
        foreach (var (web, want) in cases)
        {
            await acct.ChatAsync(new ChatRequest { Messages = [Message.UserText("x")], WebTools = web });
            var body = fs.Last().Json();
            var got = body.TryGetProperty("web_tools", out var w) ? w.GetRawText() : "";
            Assert.True(want == got, $"WebTools {web} sent web_tools '{got}', want '{want}'");
        }
        await acct.ChatAsync(new ChatRequest { Messages = [Message.UserText("x")], WebTools = new WebTools { Search = true, ReadUrls = true, Deep = true } });
        Assert.Equal("""{"flags":{"mode":"ask"},"messages":[{"role":"user","content":"x"}],"provider":{"name":"plexon","model":"plexon-1.0"},"web_tools":{"search":true,"read_urls":true,"deep":true}}""", fs.Last().BodyText);
    }

    /// <summary>
    /// Reads one of the server's pinned web tool answers under testdata: a JSON array, of frames in
    /// order for a stream, of one answer for a plain call. Each element comes back on one line.
    /// </summary>
    private static string[] Fixture(string name)
    {
        var bytes = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "testdata", name));
        using var doc = JsonDocument.Parse(bytes);
        return [.. doc.RootElement.EnumerateArray().Select(e => PlexonJson.ToText(e, PlexonJsonContext.Default.JsonElement))];
    }

    /// <summary>A stream fixture as event lines, closed well.</summary>
    private static string[] StreamFixture(string name) => [.. Fixture(name).Select(f => "data:" + f), "data:[DONE]"];

    /// <summary>What a web tool turn gathers, as counted in its fixture.</summary>
    private sealed record WebWant(int Steps, int Sources, int Citations, int Searches, int Pages, int SearchRequests, int Fetches);

    private static void CheckWebAnswer(ChatResponse resp, WebWant want)
    {
        Assert.NotNull(resp.Web);
        Assert.True(resp.Web.Served);
        Assert.Equal(want.Searches, resp.Web.Searches);
        Assert.Equal(want.Pages, resp.Web.Pages);
        Assert.NotNull(resp.Usage);
        Assert.Equal(want.SearchRequests, resp.Usage.WebSearchRequests);
        Assert.Equal(want.Fetches, resp.Usage.WebFetchRequests);
        Assert.Equal(want.Sources, resp.Sources?.Count ?? 0);
        Assert.Equal(want.Citations, resp.Citations?.Count ?? 0);
        // Every source of these fixtures happens to carry a title; a read page can also arrive as a
        // link alone (ChatDecodesALinkOnlySource).
        var seen = new HashSet<string>();
        foreach (var s in resp.Sources ?? [])
        {
            Assert.False(string.IsNullOrEmpty(s.Url) || string.IsNullOrEmpty(s.Title) || !seen.Add(s.Url), $"source {s} has no link, no title as its fixture holds, or is seen twice");
        }
        foreach (var c in resp.Citations ?? [])
        {
            Assert.False(string.IsNullOrEmpty(c.Url) || string.IsNullOrEmpty(c.CitedText), $"citation {c}");
        }
    }

    // Go's TestChatDecodesWebToolAnswers.
    [Theory]
    [InlineData("webtools_client_search_plain.json", 4, 5, 1, 0, 1, 0)]
    [InlineData("webtools_client_read_plain.json", 1, 0, 0, 1, 0, 1)]
    public async Task ChatDecodesWebToolAnswers(string name, int sources, int citations, int searches, int pages, int searchRequests, int fetches)
    {
        using var fs = new FakeServer();
        fs.On(Route, FakeServer.Json(200, Fixture(name)[0]));
        using var c = fs.NewClient(CompanyKey);
        var resp = await c.Account("a").ChatAsync(new ChatRequest { Messages = [Message.UserText("x")], WebTools = new WebTools { Search = true, ReadUrls = true } });
        CheckWebAnswer(resp, new WebWant(0, sources, citations, searches, pages, searchRequests, fetches));
    }

    // Go's TestChatStreamGathersWebTools.
    [Theory]
    [InlineData("webtools_client_search_stream.json", 3, 4, 3, 1, 0, 1, 0)]
    [InlineData("webtools_client_read_stream.json", 1, 1, 0, 0, 1, 0, 1)]
    [InlineData("webtools_client_deep_search_stream.json", 5, 5, 1, 2, 3, 2, 3)]
    [InlineData("webtools_client_find_in_page_stream.json", 3, 1, 2, 0, 3, 0, 3)]
    public async Task ChatStreamGathersWebTools(string name, int steps, int sources, int citations, int searches, int pages, int searchRequests, int fetches)
    {
        var want = new WebWant(steps, sources, citations, searches, pages, searchRequests, fetches);
        var frames = Fixture(name);
        using var fs = new FakeServer();
        fs.On(Route, FakeServer.Stream(StreamFixture(name)));
        using var c = fs.NewClient(CompanyKey);
        await using var s = await ChatOnce(c);

        // The events the client delivers, in the fixture's order: every frame the client keeps,
        // with its own fields.
        var wantTypes = new List<ChatEventType>();
        foreach (var f in frames)
        {
            var head = Json(f);
            var type = head.GetProperty("type").GetString()!;
            var content = head.TryGetProperty("content", out var ct) ? ct.GetString() : "";
            var reasoning = head.TryGetProperty("reasoning", out var rs) ? rs.GetString() : "";
            if (type is "content" or "reasoning" && string.IsNullOrEmpty(content) && string.IsNullOrEmpty(reasoning))
            {
                continue;
            }
            Assert.True(ChatEventTypes.TryParse(type, out var t), $"fixture type {type}");
            wantTypes.Add(t);
        }
        var gotTypes = new List<ChatEventType>();
        var gotSteps = new List<WebStep>();
        WebUsage? lastWeb = null;
        var sourceCount = 0;
        await foreach (var ev in s)
        {
            gotTypes.Add(ev.Type);
            switch (ev.Type)
            {
                case ChatEventType.WebTool:
                    gotSteps.Add(ev.WebTool!);
                    break;
                case ChatEventType.Sources:
                    sourceCount += ev.Sources!.Count;
                    break;
                case ChatEventType.Citation:
                    Assert.False(string.IsNullOrEmpty(ev.Citation?.Url), "citation event without a link");
                    break;
                case ChatEventType.Usage:
                    Assert.NotNull(ev.Web);
                    lastWeb = ev.Web;
                    break;
            }
        }
        Assert.Equal(wantTypes, gotTypes);
        Assert.Equal(want.Steps, gotSteps.Count);
        foreach (var st in gotSteps)
        {
            var ok = st.Action switch
            {
                WebAction.Search => st.Tool == WebToolName.Search && !string.IsNullOrEmpty(st.Query),
                WebAction.FindInPage => st.Tool == WebToolName.Search && !string.IsNullOrEmpty(st.Query) && !string.IsNullOrEmpty(st.Url),
                WebAction.OpenPage => st.Tool == WebToolName.Search && !string.IsNullOrEmpty(st.Url),
                WebAction.ReadLink => st.Tool == WebToolName.ReadUrl && !string.IsNullOrEmpty(st.Url),
                _ => false,
            };
            Assert.True(ok, $"step = {st}");
        }
        Assert.Equal(want.Sources, sourceCount);
        var resp = s.GetResponse();
        CheckWebAnswer(resp, want);
        Assert.Equal(lastWeb, resp.Web);
        Assert.NotEqual("", resp.Response);
    }

    // Go's TestChatStreamWholeWebAnswerQueuesItsEvents: a collected stream answers what Chat
    // answers for the same turn.
    [Fact]
    public async Task ChatStreamWholeWebAnswerQueuesItsEvents()
    {
        using var fs = new FakeServer();
        fs.On(Route, FakeServer.Json(200, Fixture("webtools_client_search_plain.json")[0]));
        using var c = fs.NewClient(CompanyKey);
        await using var s = await ChatOnce(c);
        var events = await All(s);
        Assert.Equal(1, events.Count(e => e.Type == ChatEventType.Sources));
        Assert.Equal(5, events.Count(e => e.Type == ChatEventType.Citation));
        Assert.Equal(1, events.Count(e => e.Type == ChatEventType.Content));
        var usage = Assert.Single(events, e => e.Type == ChatEventType.Usage);
        Assert.Equal(1, usage.Web?.Searches);
        var got = s.GetResponse();
        CheckWebAnswer(got, new WebWant(0, 4, 5, 1, 0, 1, 0));

        var plain = await c.Account("a").ChatAsync(X());
        Assert.Equal(plain.Sources!, got.Sources!);
        Assert.Equal(plain.Citations!, got.Citations!);
        Assert.Equal(plain.Web, got.Web);
        Assert.Equal(plain.Usage!.WebSearchRequests, got.Usage!.WebSearchRequests);
        Assert.Equal(plain.Usage.WebFetchRequests, got.Usage.WebFetchRequests);
    }

    // Go's TestChatDecodesALinkOnlySource: a source of a read page can carry its link alone, as
    // production sends it.
    [Fact]
    public async Task ChatDecodesALinkOnlySource()
    {
        using var fs = new FakeServer();
        fs.On(Route, FakeServer.Json(200, """{"success":true,"response":"go1.27","sources":[{"url":"https://go.dev/VERSION?m=text"}],"web":{"searches":0,"pages":1,"served":true}}"""));
        using var c = fs.NewClient(CompanyKey);
        var resp = await c.Account("a").ChatAsync(new ChatRequest { Messages = [Message.UserText("x")], WebTools = new WebTools { ReadUrls = true } });
        Assert.Equal([new Source { Url = "https://go.dev/VERSION?m=text" }], resp.Sources!);
    }

    // Go's TestChatStreamResponseIsACopy: what Response answers is the caller's own; editing it
    // mid-stream leaves the gathered answer as it was.
    [Fact]
    public async Task ChatStreamResponseIsACopy()
    {
        using var fs = new FakeServer();
        fs.On(Route, FakeServer.Stream(
            """data:{"type":"sources","sources":[{"title":"A","url":"https://example.com/"}]}""",
            """data:{"type":"content","content":"Hello."}""",
            """data:{"type":"citation","citation":{"url":"https://example.com/","cited_text":"Hello."}}""",
            """data:{"type":"sources","sources":[{"title":"B","url":"https://example.org/"}]}""",
            "data:[DONE]"));
        using var c = fs.NewClient(CompanyKey);
        var s = await ChatOnce(c);
        for (var i = 0; i < 3; i++)
        {
            Assert.True(await s.MoveNextAsync(CancellationToken.None));
        }
        var mid = s.GetResponse();
        AssertCannotEdit(mid.Sources!, mid.Sources![0] with { Title = "changed" });
        AssertCannotEdit(mid.Citations!, mid.Citations![0] with { CitedText = "changed" });
        var resp = await s.CollectAsync();
        Assert.Single(mid.Sources); // the stream went on without touching the copy
        Assert.Equal(2, resp.Sources!.Count);
        Assert.Equal("A", resp.Sources[0].Title);
        Assert.Equal("Hello.", resp.Citations![0].CitedText);
        AssertImmutable(typeof(Source));
        AssertImmutable(typeof(Citation));
    }

    // Go's TestChatStreamResponseToolCallsAreACopy: a tool call read in the middle of a stream is
    // the caller's own.
    [Fact]
    public async Task ChatStreamResponseToolCallsAreACopy()
    {
        using var fs = new FakeServer();
        fs.On(Route, FakeServer.Stream(
            """data:{"type":"tool_call","tool_id":"call_a","name":"get_weather","args":"{\"city\":"}""",
            """data:{"type":"tool_call","tool_id":"call_a","name":"get_weather","args":"\"Athens\"}"}""",
            "data:[DONE]"));
        using var c = fs.NewClient(CompanyKey);
        var s = await ChatOnce(c);
        Assert.True(await s.MoveNextAsync(CancellationToken.None));
        var mid = s.GetResponse();
        Assert.Equal("""{"city":""", mid.ToolCalls![0].Function.Arguments);
        AssertCannotEdit(mid.ToolCalls, mid.ToolCalls[0] with { Function = new FunctionCall { Name = "get_weather", Arguments = "changed" } });
        var resp = await s.CollectAsync();
        var call = Assert.Single(resp.ToolCalls!);
        Assert.Equal("""{"city":"Athens"}""", call.Function.Arguments);
        Assert.Equal("""{"city":""", mid.ToolCalls[0].Function.Arguments); // the stream went on without touching the copy
        AssertImmutable(typeof(ToolCall));
        AssertImmutable(typeof(FunctionCall));
    }

    // Go's TestChatStreamWebCountsAreCopies: the web counts of a usage event and of a response are
    // the caller's own. In C# they cannot be edited at all.
    [Fact]
    public async Task ChatStreamWebCountsAreCopies()
    {
        using var fs = new FakeServer();
        fs.On(Route, FakeServer.Stream(
            """data:{"type":"usage","usage":{"prompt_tokens":10,"completion_tokens":2,"total_tokens":12},"web":{"searches":1,"pages":2,"served":true}}""",
            """data:{"type":"content","content":"Hello."}""",
            "data:[DONE]"));
        using var c = fs.NewClient(CompanyKey);
        var s = await ChatOnce(c);
        Assert.True(await s.MoveNextAsync(CancellationToken.None));
        Assert.Equal(new WebUsage { Searches = 1, Pages = 2, Served = true }, s.Current.Web);
        var resp = await s.CollectAsync();
        Assert.Equal(1, resp.Web!.Searches);
        Assert.Equal(2, resp.Web.Pages);
        AssertImmutable(typeof(WebUsage));
        AssertImmutable(typeof(Usage));
        AssertImmutable(typeof(PromptTokensDetails));
    }

    // Go's TestChatStreamWholeAnswerEventsAreCopies: on a whole answer the queued events are the
    // caller's own too.
    [Fact]
    public async Task ChatStreamWholeAnswerEventsAreCopies()
    {
        using var fs = new FakeServer();
        fs.On(Route, FakeServer.Json(200, """{"success":true,"response":"Hello.","sources":[{"title":"A","url":"https://example.com/"}],"citations":[{"url":"https://example.com/","cited_text":"Hello."}],"usage":{"prompt_tokens":10,"completion_tokens":2,"total_tokens":12},"web":{"searches":1,"pages":0,"served":true}}"""));
        using var c = fs.NewClient(CompanyKey);
        await using var s = await ChatOnce(c);
        await foreach (var ev in s)
        {
            if (ev.Type == ChatEventType.Sources)
            {
                AssertCannotEdit(ev.Sources!, ev.Sources![0] with { Title = "changed" });
                Assert.NotSame(ev.Sources, s.GetResponse().Sources);
            }
        }
        var resp = s.GetResponse();
        Assert.Equal("A", resp.Sources![0].Title);
        Assert.Equal("Hello.", resp.Citations![0].CitedText);
        Assert.Equal(1, resp.Web!.Searches);
    }

    // Go's TestChatStreamWebNotServed.
    [Fact]
    public async Task ChatStreamWebNotServed()
    {
        using var fs = new FakeServer();
        fs.On(Route, FakeServer.Stream(
            """data:{"type":"content","content":"From what I know, Go 1.27."}""",
            """data:{"type":"usage","usage":{"prompt_tokens":10,"completion_tokens":2,"total_tokens":12},"web":{"searches":0,"pages":0,"served":false}}""",
            "data:[DONE]"));
        using var c = fs.NewClient(CompanyKey);
        var resp = await (await ChatOnce(c)).CollectAsync();
        Assert.Equal(new WebUsage { Searches = 0, Pages = 0, Served = false }, resp.Web);
    }

    // Go's TestChatWithoutWebToolsHasNoWeb.
    [Fact]
    public async Task ChatWithoutWebToolsHasNoWeb()
    {
        using var fs = new FakeServer();
        fs.On(Route, FakeServer.Stream(BakeryStream));
        using var c = fs.NewClient(CompanyKey);
        var resp = await (await ChatOnce(c)).CollectAsync();
        Assert.Null(resp.Web);
        Assert.Null(resp.Sources);
        Assert.Null(resp.Citations);
        Assert.Null(resp.ToolCalls);
    }

    // Go's TestChatStreamDeliversAnUnknownWebAction.
    [Fact]
    public async Task ChatStreamDeliversAnUnknownWebAction()
    {
        using var fs = new FakeServer();
        fs.On(Route, FakeServer.Stream(
            """data:{"type":"web_tool","web_tool":{"tool":"web_map","action":"scroll_page","url":"https://example.com/"}}""",
            """data:{"type":"sources","sources":[{"title":"A","url":"https://example.com/"},{"title":"B","url":"https://example.org/"}]}""",
            """data:{"type":"sources","sources":[{"title":"A again","url":"https://example.com/"}]}""",
            "data:[DONE]"));
        using var c = fs.NewClient(CompanyKey);
        await using var s = await ChatOnce(c);
        var steps = (await All(s)).Where(e => e.Type == ChatEventType.WebTool).Select(e => e.WebTool!).ToList();
        var step = Assert.Single(steps);
        Assert.Equal(new WebStep { Tool = "web_map", Action = "scroll_page", Url = "https://example.com/" }, step);
        var got = s.GetResponse().Sources!;
        Assert.Equal(2, got.Count);
        Assert.Equal("A", got[0].Title);
        Assert.Equal("https://example.org/", got[1].Url);
    }

    // The response format and tool choice none.

    private static JsonElement OkSchema() => Json("""{"type":"object","properties":{"ok":{"type":"boolean"}},"required":["ok"]}""");

    [Fact]
    public async Task ResponseFormat_JsonSchemaIsStrictByDefault()
    {
        using var fs = new FakeServer();
        fs.On(Route, FakeServer.Json(200, """{"success":true,"response":"{\"ok\":true}"}"""));
        using var c = fs.NewClient(CompanyKey);
        // The format delivery: the default sends the schema as the answer tool.
        var resp = await c.Account("a").ChatAsync(new ChatRequest { Messages = [Message.UserText("x")], ResponseFormat = ResponseFormat.JsonSchema("answer", OkSchema(), delivery: Delivery.Format) });
        Assert.Equal("""{"ok":true}""", resp.Response);
        Assert.Equal("""{"flags":{"mode":"ask"},"messages":[{"role":"user","content":"x"}],"provider":{"name":"plexon","model":"plexon-1.0"},"response_format":{"type":"json_schema","json_schema":{"name":"answer","schema":{"type":"object","properties":{"ok":{"type":"boolean"}},"required":["ok"]},"strict":true}}}""", fs.Last().BodyText);
    }

    [Fact]
    public async Task ResponseFormat_StrictFalseIsWritten()
    {
        using var fs = new FakeServer();
        fs.On(Route, FakeServer.Json(200, """{"success":true,"response":"{\"ok\":true}"}"""));
        using var c = fs.NewClient(CompanyKey);
        var rf = ResponseFormat.JsonSchema("answer", OkSchema(), strict: false, delivery: Delivery.Format);
        Assert.Equal("json_schema", rf.Type);
        Assert.Equal("answer", rf.Name);
        Assert.False(rf.Strict);
        await c.Account("a").ChatAsync(new ChatRequest { Messages = [Message.UserText("x")], ResponseFormat = rf });
        Assert.Equal("""{"flags":{"mode":"ask"},"messages":[{"role":"user","content":"x"}],"provider":{"name":"plexon","model":"plexon-1.0"},"response_format":{"type":"json_schema","json_schema":{"name":"answer","schema":{"type":"object","properties":{"ok":{"type":"boolean"}},"required":["ok"]},"strict":false}}}""", fs.Last().BodyText);
    }

    [Fact]
    public async Task ResponseFormat_AbsentLeavesTheKeyOut()
    {
        using var fs = new FakeServer();
        fs.On(Route, FakeServer.Json(200, """{"success":true,"response":"Hi"}"""));
        using var c = fs.NewClient(CompanyKey);
        await c.Account("a").ChatAsync(X());
        Assert.Equal("""{"flags":{"mode":"ask"},"messages":[{"role":"user","content":"x"}],"provider":{"name":"plexon","model":"plexon-1.0"}}""", fs.Last().BodyText);
        Assert.False(fs.Last().Json().TryGetProperty("response_format", out _));
    }

    [Fact]
    public async Task ResponseFormat_GoesOutBesideTools()
    {
        using var fs = new FakeServer();
        fs.On(Route, FakeServer.Json(200, """{"success":true,"response":"{\"ok\":true}"}"""));
        using var c = fs.NewClient(CompanyKey);
        await c.Account("a").ChatAsync(new ChatRequest
        {
            Messages = [Message.UserText("x")],
            Tools = [new Tool { Name = "get_weather", Description = "The weather in a city.", InputSchema = Json("""{"type":"object"}""") }],
            ResponseFormat = ResponseFormat.JsonSchema("answer", OkSchema(), delivery: Delivery.Format),
        });
        Assert.Equal("""{"flags":{"mode":"ask"},"messages":[{"role":"user","content":"x"}],"provider":{"name":"plexon","model":"plexon-1.0"},"mcp_tools":[{"name":"get_weather","description":"The weather in a city.","inputSchema":{"type":"object"}}],"response_format":{"type":"json_schema","json_schema":{"name":"answer","schema":{"type":"object","properties":{"ok":{"type":"boolean"}},"required":["ok"]},"strict":true}}}""", fs.Last().BodyText);
    }

    // Go's TestResponseFormatMistakesAreRefusedBeforeARequest. The C# helper refuses at once, so
    // no request can carry a format the server would refuse. The text before .NET's
    // " (Parameter '...')" suffix is Go's, letter for letter.
    [Fact]
    public async Task ResponseFormat_MistakesAreRefusedBeforeARequest()
    {
        static string BadName(string name) => $"plexon: invalid response format: name \"{name}\" is not 1 to 64 ASCII letters, digits, _ or -";
        const string NotAnObject = "plexon: invalid response format: schema is not a JSON object";
        var cases = new (string Name, Func<ResponseFormat> Make, string Text, string Param)[]
        {
            ("empty name", () => ResponseFormat.JsonSchema("", OkSchema()), BadName(""), "name"),
            ("a space", () => ResponseFormat.JsonSchema("my answer", OkSchema()), BadName("my answer"), "name"),
            ("only spaces", () => ResponseFormat.JsonSchema(" ", OkSchema()), BadName(" "), "name"),
            ("a dot", () => ResponseFormat.JsonSchema("answer.v1", OkSchema()), BadName("answer.v1"), "name"),
            ("not ASCII", () => ResponseFormat.JsonSchema("απάντηση", OkSchema()), BadName("απάντηση"), "name"),
            ("65 characters", () => ResponseFormat.JsonSchema(new string('a', 65), OkSchema()), BadName(new string('a', 65)), "name"),
            ("null name", () => ResponseFormat.JsonSchema(null!, OkSchema()), BadName(""), "name"),
            ("no schema", () => ResponseFormat.JsonSchema("answer", default), NotAnObject, "schema"),
            ("a JSON null", () => ResponseFormat.JsonSchema("answer", Json("null")), NotAnObject, "schema"),
            ("a list", () => ResponseFormat.JsonSchema("answer", Json("""["type"]""")), NotAnObject, "schema"),
            ("a string", () => ResponseFormat.JsonSchema("answer", Json("\"object\"")), NotAnObject, "schema"),
            ("a raw JSON list", () => ResponseFormat.JsonSchema("answer", Json("[{}]")), NotAnObject, "schema"),
        };
        foreach (var (name, make, text, param) in cases)
        {
            var e = Assert.Throws<ArgumentException>(make);
            Assert.True(e.Message == $"{text} (Parameter '{param}')", $"{name}: {e.Message}");
            Assert.Equal(param, e.ParamName);
        }

        using var fs = new FakeServer();
        fs.On(Route, FakeServer.Json(200, """{"success":true,"response":"{\"ok\":true}"}"""));
        using var c = fs.NewClient(CompanyKey);
        await c.Account("a").ChatAsync(new ChatRequest { Messages = [Message.UserText("x")], ResponseFormat = ResponseFormat.JsonSchema(new string('a', 64), OkSchema()) });
        await c.Account("a").ChatAsync(new ChatRequest { Messages = [Message.UserText("x")], ResponseFormat = ResponseFormat.JsonSchema("Answer_v-1", OkSchema()) });
        Assert.Equal(2, fs.Requests.Count);
    }

    // The schema is the caller's value: the helper keeps its own copy, so a document disposed
    // after the call does not break the request.
    [Fact]
    public async Task ResponseFormat_KeepsItsOwnCopyOfTheSchema()
    {
        using var fs = new FakeServer();
        fs.On(Route, FakeServer.Json(200, """{"success":true,"response":"{}"}"""));
        using var c = fs.NewClient(CompanyKey);
        ResponseFormat rf;
        using (var doc = JsonDocument.Parse("""{"type":"object"}"""))
        {
            rf = ResponseFormat.JsonSchema("answer", doc.RootElement);
        }
        await c.Account("a").ChatAsync(new ChatRequest { Messages = [Message.UserText("x")], ResponseFormat = rf });
        Assert.Contains("""{"name":"submit_answer","description":"Submits your final answer. Call it once, with the whole answer as its arguments.","inputSchema":{"type":"object"}}""", fs.Last().BodyText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ToolChoiceNone_KeepsTheToolsInTheBody()
    {
        using var fs = new FakeServer();
        fs.On(Route, FakeServer.Json(200, """{"success":true,"response":"Hi"}"""));
        using var c = fs.NewClient(CompanyKey);
        await c.Account("a").ChatAsync(new ChatRequest
        {
            Messages = [Message.UserText("x")],
            Tools = [new Tool { Name = "get_weather", Description = "The weather in a city.", InputSchema = Json("""{"type":"object"}""") }],
            ToolChoice = ToolChoice.None,
        });
        Assert.Equal("""{"flags":{"mode":"ask"},"messages":[{"role":"user","content":"x"}],"provider":{"name":"plexon","model":"plexon-1.0"},"mcp_tools":[{"name":"get_weather","description":"The weather in a city.","inputSchema":{"type":"object"}}],"tool_choice":"none"}""", fs.Last().BodyText);
    }

    [Fact]
    public async Task SystemMessageGoesOutAsSystem()
    {
        using var fs = new FakeServer();
        fs.On(Route, FakeServer.Json(200, """{"success":true,"response":"Γεια"}"""));
        using var c = fs.NewClient(CompanyKey);
        await c.Account("a").ChatAsync(new ChatRequest
        {
            Model = Model.Clinical,
            Messages = [new Message { Role = Role.System, Content = "Answer in Greek." }, Message.UserText("x")],
        });
        Assert.Equal("""{"flags":{"mode":"ask"},"messages":[{"role":"system","content":"Answer in Greek."},{"role":"user","content":"x"}],"provider":{"name":"plexon","model":"plexon-1.0-clinical"}}""", fs.Last().BodyText);
    }

    [Fact]
    public void ChatResponseToMessageIsTheAssistantTurn()
    {
        var resp = new ChatResponse { Response = "Hi.", Reasoning = "thought" };
        Assert.Equal(Message.AssistantText("Hi."), resp.ToMessage());
    }

    [Fact]
    public void StripFinal()
    {
        Assert.Equal("Hi", ChatResponse.StripFinal("  \n<final>true</final>\n\nHi"));
        Assert.Equal("Hi <final>true</final>", ChatResponse.StripFinal("Hi <final>true</final>"));
        Assert.Equal(" Hi", ChatResponse.StripFinal(" Hi"));
        Assert.Equal("", ChatResponse.StripFinal("<final>true</final>"));
    }
}
