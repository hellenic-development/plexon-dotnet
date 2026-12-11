using System.Buffers;
using System.Reflection;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Plexon.Tests.Fake;
using Xunit.Sdk;
using static Plexon.Tests.ErrorTests;

namespace Plexon.Tests;

/// <summary>
/// Go's chat_schema_test.go: the library's own check of a JSON answer. The compile before sending,
/// the check after the answer, the repair request and the check of a tool call's arguments. Where
/// Go hands back a response beside an error, C# throws <see cref="PlexonSchemaMismatchException"/>
/// whose <see cref="PlexonSchemaMismatchException.Response"/> is that response.
/// </summary>
/// <remarks>
/// Go's TestResponseFormatRecompilesAfterTheSchemaChanges has no twin: a C# format cannot change
/// after it is made, so its compiled schema can never be stale. Go's "cannot be encoded" case of
/// TestResponseFormatErrorTexts has none either: a <see cref="JsonElement"/> always encodes.
/// </remarks>
public class ChatSchemaTests
{
    private const string Route = "POST /api/v1/chat";

    /// <summary>The README's schema.</summary>
    private static readonly JsonElement OrderSchema = Json("""{"type":"object","properties":{"status":{"type":"string"},"eta_days":{"type":"integer"}},"required":["status","eta_days"],"additionalProperties":false}""");

    /// <summary>A schema with a keyword the check refuses.</summary>
    private static readonly JsonElement PatternSchema = Json("""{"type":"object","properties":{"code":{"type":"string","pattern":"^[A-Z]+$"}}}""");

    private const string AnswerSchemaText = """{"type":"object","properties":{"ok":{"type":"boolean"}},"required":["ok"]}""";

    private const string ChatUsage = "\"" + """usage":{"prompt_tokens":10,"completion_tokens":5,"total_tokens":15},"metered":{"cost":0,"cost_microcredits":4200,"rate_card":"peak","included_used":0,"included_limit":0,"purchased":0,"pool":99}""";

    private const string RefusedReason = "schema keyword \"pattern\" at /properties/code/pattern is not supported by the check";

    private static JsonElement Json(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }

    /// <summary>A JSON string, written the way the library writes its bodies.</summary>
    private static string Str(string s)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var w = new Utf8JsonWriter(buffer, new JsonWriterOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            w.WriteStringValue(s);
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    /// <summary>A whole chat answer whose reply is text.</summary>
    private static string PlainAnswer(string text) => """{"success":true,"response":""" + Str(text) + "," + ChatUsage + "}";

    /// <summary>A stream whose reply is text, sent in pieces of at most five characters, with usage, a charge and the end.</summary>
    private static string[] StreamedAnswer(string text)
    {
        var lines = new List<string>();
        for (var i = 0; i < text.Length; i += 5)
        {
            lines.Add("""data:{"type":"content","content":""" + Str(text.Substring(i, Math.Min(5, text.Length - i))) + "}");
        }
        lines.Add("""data:{"type":"usage","usage":{"prompt_tokens":10,"completion_tokens":5,"total_tokens":15}}""");
        lines.Add("""data:{"type":"metered","metered":{"cost":0,"cost_microcredits":4200,"rate_card":"peak","included_used":0,"included_limit":0,"purchased":0,"pool":99}}""");
        lines.Add("data:[DONE]");
        return [.. lines];
    }

    private static ResponseFormat OrderFormat(bool skipCheck = false, Delivery delivery = Delivery.Auto) => ResponseFormat.JsonSchema("order_status", OrderSchema, skipCheck: skipCheck, delivery: delivery);

    private static ChatRequest OrderRequest(ResponseFormat? f) => new() { Messages = [Message.UserText("Where is order 77?")], ResponseFormat = f };

    private static async Task<(ChatResponse? Resp, Exception? Err)> Try(Func<Task<ChatResponse>> call)
    {
        try
        {
            return (await call(), null);
        }
        catch (Exception e)
        {
            return (null, e);
        }
    }

    /// <summary>
    /// Go's chatBoth: runs the request once as a plain call and once as a stream that is collected,
    /// each against its own fake, and hands each outcome to <paramref name="check"/> with its label.
    /// The plain answer carries a marketplace header.
    /// </summary>
    private static async Task ChatBoth(ChatRequest req, string text, Action<string, ChatResponse?, Exception?> check, string[]? plainBody = null, string[]? streamLines = null)
    {
        using (var fs = new FakeServer())
        {
            fs.On(Route, FakeServer.Json(200, plainBody?[0] ?? PlainAnswer(text), "X-Plexon-Marketplaces: clinic"));
            using var c = fs.NewClient(CompanyKey);
            var (resp, err) = await Try(() => c.Account("a").ChatAsync(req));
            Labelled("plain", () => check("plain", resp, err));
        }
        using (var fs = new FakeServer())
        {
            fs.On(Route, FakeServer.Stream(streamLines ?? StreamedAnswer(text)));
            using var c = fs.NewClient(CompanyKey);
            var s = await c.Account("a").ChatStreamAsync(req);
            var (resp, err) = await Try(() => s.CollectAsync());
            Labelled("stream", () => check("stream", resp, err));
        }

        static void Labelled(string label, Action run)
        {
            try
            {
                run();
            }
            catch (XunitException e)
            {
                throw new XunitException($"{label}: {e.Message}");
            }
        }
    }

    /// <summary>What a call that was served carries beside its result: the usage and the charge.</summary>
    private static void WantServed(ChatResponse? resp)
    {
        Assert.NotNull(resp);
        Assert.Equal(15, resp.Usage?.TotalTokens);
        Assert.Equal(4200, resp.Metered?.CostMicrocredits);
    }

    private static PlexonSchemaMismatchException Mismatch(Exception? err) =>
        Assert.IsType<PlexonSchemaMismatchException>(err);

    // Go's TestResponseFormatErrorTexts, for the refusals of the check. The name and object texts
    // are in ChatTests.ResponseFormat_MistakesAreRefusedBeforeARequest.
    [Theory]
    [InlineData("""{"type":"object","properties":{"code":{"type":"string","pattern":"^[A-Z]+$"}}}""", RefusedReason)]
    [InlineData("""{"type":"object","properties":{"a":{"type":"string","minLength":-1}}}""", "schema keyword \"minLength\" at /properties/a/minLength is malformed: must be a non-negative integer")]
    public void ResponseFormat_RefusesASchemaTheCheckCannotRead(string schema, string reason)
    {
        var e = Assert.Throws<PlexonUnsupportedSchemaException>(() => ResponseFormat.JsonSchema("answer", Json(schema)));
        Assert.Equal(reason, e.Reason);
        Assert.Equal($"plexon: invalid response format: {reason}; set SkipCheck to send the schema as written (Parameter 'schema')", e.Message);
        Assert.Equal("schema", e.ParamName);
        Assert.IsAssignableFrom<ArgumentException>(e);
    }

    // A refused keyword never reaches the server, on a plain call or a stream.
    [Fact]
    public async Task ResponseFormat_ARefusedSchemaSendsNothing()
    {
        using var fs = new FakeServer();
        fs.On(Route, FakeServer.Json(200, PlainAnswer("""{"code":"A"}""")));
        using var c = fs.NewClient(CompanyKey);
        var acct = c.Account("a");
        var errChat = await Record.ExceptionAsync(() => acct.ChatAsync(OrderRequest(ResponseFormat.JsonSchema("answer", PatternSchema))));
        var errStream = await Record.ExceptionAsync(async () => await (await acct.ChatStreamAsync(OrderRequest(ResponseFormat.JsonSchema("answer", PatternSchema)))).CollectAsync());
        Assert.True(fs.Requests.Count == 0, $"{fs.Requests.Count} requests were sent, want none");
        Assert.IsType<PlexonUnsupportedSchemaException>(errChat);
        Assert.IsType<PlexonUnsupportedSchemaException>(errStream);
    }

    // Go's TestResponseFormatSkipCheckSendsTheSchema: the schema goes out as written, and the whole
    // body is what it would be with a schema the check reads.
    [Fact]
    public async Task ResponseFormat_SkipCheckSendsTheSchema()
    {
        using var fs = new FakeServer();
        fs.On(Route, FakeServer.Json(200, PlainAnswer("""{"code":"lower"}""")));
        using var c = fs.NewClient(CompanyKey);
        // The format delivery: the default sends the schema as the answer tool.
        var f = ResponseFormat.JsonSchema("answer", PatternSchema, skipCheck: true, delivery: Delivery.Format);
        Assert.True(f.SkipCheck);
        Assert.False(OrderFormat().SkipCheck);
        var resp = await c.Account("a").ChatAsync(new ChatRequest { Messages = [Message.UserText("x")], ResponseFormat = f });
        Assert.Equal("""{"code":"lower"}""", resp.Response);
        Assert.Equal("""{"flags":{"mode":"ask"},"messages":[{"role":"user","content":"x"}],"provider":{"name":"plexon","model":"plexon-1.0"},"response_format":{"type":"json_schema","json_schema":{"name":"answer","schema":""" + PatternSchema.GetRawText() + ""","strict":true}}}""", fs.Last().BodyText);
    }

    // One format used by many calls at once.
    [Fact]
    public async Task ResponseFormat_UsedByConcurrentCalls()
    {
        using var fs = new FakeServer();
        fs.On(Route, FakeServer.Json(200, PlainAnswer("""{"status":"shipped","eta_days":2}""")));
        using var c = fs.NewClient(CompanyKey);
        var acct = c.Account("a");
        foreach (var f in new[] { OrderFormat(), OrderFormat(skipCheck: true) })
        {
            var calls = Enumerable.Range(0, 16).Select(_ => Task.Run(async () =>
            {
                var resp = await acct.ChatAsync(OrderRequest(f));
                resp.CheckFormat(f);
            }));
            await Task.WhenAll(calls);
        }
        Assert.Equal(32, fs.Requests.Count);
    }

    [Fact]
    public Task Chat_ChecksAMatchingDocument() =>
        ChatBoth(OrderRequest(OrderFormat()), """{"status":"shipped","eta_days":2}""", (_, resp, err) =>
        {
            Assert.Null(err);
            WantServed(resp);
            var doc = resp!.GetDocument();
            Assert.Equal("shipped", doc.GetProperty("status").GetString());
            Assert.Equal(2, doc.GetProperty("eta_days").GetInt32());
            Assert.Equal("""{"status":"shipped","eta_days":2}""", doc.GetRawText());
            var args = resp.Deserialize(TestJsonContext.Default.OrderStatusDoc);
            Assert.Equal("shipped", args?.Status);
            Assert.Equal(2, args?.EtaDays);
        });

    // A mismatch still hands over the response: the call was served and charged.
    [Fact]
    public Task Chat_KeepsTheResponseOnAMismatch() =>
        ChatBoth(OrderRequest(OrderFormat()), """{"status":"shipped","eta_days":"2","note":1}""", (label, resp, err) =>
        {
            Assert.Null(resp);
            var e = Mismatch(err);
            Assert.False(typeof(PlexonException).IsAssignableFrom(err!.GetType()), "a mismatch is not a PlexonException");
            WantServed(e.Response);
            if (label == "plain")
            {
                Assert.Equal(["clinic"], e.Response!.Marketplaces!);
            }
            Assert.Equal("plexon: the JSON document does not match its schema: /eta_days: expected integer, got string; /note: property is not allowed", e.Message);
            Assert.Equal("""{"status":"shipped","eta_days":"2","note":1}""", e.Response!.Response);
            Assert.Equal(
                [new SchemaProblem { Path = "/eta_days", Keyword = "type", Message = "expected integer, got string" }, new SchemaProblem { Path = "/note", Keyword = "additionalProperties", Message = "property is not allowed" }],
                e.Problems);
        });

    // The library takes off the marker and one fence, on a plain call and on a stream alike, and
    // checks what is left.
    [Theory]
    [InlineData("a fence", "```json\n{\"status\":\"shipped\",\"eta_days\":2}\n```")]
    [InlineData("a marker, then a fence", "<final>true</final>\n\n```json\n{\"status\":\"shipped\",\"eta_days\":2}\n```\n")]
    [InlineData("the false marker", "<final>false</final> {\"status\":\"shipped\",\"eta_days\":2}")]
    [InlineData("a fence with no language", "  ```\n{\"status\":\"shipped\",\"eta_days\":2}\n```  ")]
    public Task Chat_MendsAFencedAnswer(string name, string text) =>
        ChatBoth(OrderRequest(OrderFormat()), text, (_, resp, err) =>
        {
            Assert.True(err is null, $"{name}: {err}");
            Assert.Equal("""{"status":"shipped","eta_days":2}""", resp!.Response);
        });

    [Theory]
    [InlineData("")]
    [InlineData(" \n\t\r\n ")]
    public Task Chat_CallsAnEmptyAnswerAMismatch(string text) =>
        ChatBoth(OrderRequest(OrderFormat()), text, (_, _, err) =>
        {
            var e = Mismatch(err);
            Assert.Equal([new SchemaProblem { Message = "empty answer" }], e.Problems);
            Assert.Equal("plexon: the JSON document does not match its schema: (root): empty answer", e.Message);
            WantServed(e.Response);
            Assert.Equal("", e.Response!.Response);
        });

    [Fact]
    public Task Chat_CallsTextThatIsNotJsonAMismatch() =>
        ChatBoth(OrderRequest(OrderFormat()), "It shipped yesterday.", (_, _, err) =>
        {
            var e = Mismatch(err);
            Assert.Equal([new SchemaProblem { Message = "not a JSON document" }], e.Problems);
            Assert.Equal("It shipped yesterday.", e.Response!.Response);
        });

    // ChatAsync and CollectAsync read the answer once: a second marker, or a marker inside a fence,
    // stays in the document, which then is not a JSON document. GetDocument, Deserialize and
    // CheckFormat on that response do not read it a second time. With SkipCheck that is what the
    // caller gets; with the check on, Plan 83's edges mend takes the document out of the text
    // around it (the marker left in is text before the document, contract A6).
    [Theory]
    [InlineData("<final>true</final><final>false</final>{\"status\":\"s\",\"eta_days\":1}", "<final>false</final>{\"status\":\"s\",\"eta_days\":1}")]
    [InlineData("```json\n<final>true</final>{\"status\":\"s\",\"eta_days\":1}\n```", "<final>true</final>{\"status\":\"s\",\"eta_days\":1}")]
    public async Task Chat_ReadsTheAnswerOnce(string text, string response)
    {
        var f = OrderFormat();
        await ChatBoth(OrderRequest(f), text, (_, resp, err) =>
        {
            Assert.Null(err);
            WantServed(resp);
            Assert.Equal("{\"status\":\"s\",\"eta_days\":1}", resp!.Response);
            Assert.Equal([new Mend(MendKind.Edges, 1)], resp.Mends);
        });
        var skip = OrderFormat(skipCheck: true);
        await ChatBoth(OrderRequest(skip), text, (_, resp, err) =>
        {
            Assert.Null(err);
            WantServed(resp);
            Assert.Equal(response, resp!.Response);
            Assert.Empty(resp.Mends);
            Assert.ThrowsAny<JsonException>(() => resp.GetDocument());
            Assert.ThrowsAny<JsonException>(() => resp.Deserialize(TestJsonContext.Default.OrderStatusDoc));
            var again = Assert.Throws<PlexonSchemaMismatchException>(() => resp.CheckFormat(f));
            Assert.Equal([new SchemaProblem { Message = "not a JSON document" }], again.Problems);
            Assert.Same(resp, again.Response);
        });
    }

    // A response the library did not read (one built by the caller, or a stream's GetResponse) is
    // read by GetDocument: the fence comes off.
    [Fact]
    public async Task Chat_GetDocumentReadsAnUnreadResponse()
    {
        const string Text = "<final>true</final>```json\n{\"status\":\"s\",\"eta_days\":1}\n```";
        Assert.Equal("""{"status":"s","eta_days":1}""", new ChatResponse { Response = Text }.GetDocument().GetRawText());

        using var fs = new FakeServer();
        fs.On(Route, FakeServer.Stream(StreamedAnswer(Text)));
        using var c = fs.NewClient(CompanyKey);
        var s = await c.Account("a").ChatStreamAsync(OrderRequest(OrderFormat()));
        await foreach (var _ in s)
        {
        }
        var got = s.GetResponse();
        Assert.Equal("```json\n{\"status\":\"s\",\"eta_days\":1}\n```", got.Response);
        Assert.Equal("""{"status":"s","eta_days":1}""", got.GetDocument().GetRawText());
        await s.CollectAsync();
    }

    /// <summary>A whole answer that calls the weather tool, with text.</summary>
    private static string ToolCallAnswer(string text) =>
        """{"success":true,"response":""" + Str(text) + ""","tool_calls":[{"id":"call_1","type":"function","function":{"name":"get_weather","arguments":"{\"city\":\"Athens\"}"}}],""" + ChatUsage + "}";

    private static string[] ToolCallStream(string text)
    {
        var lines = new List<string>
        {
            """data:{"type":"tool_call","tool_id":"call_1","name":"get_weather","args":"{\"city\":"}""",
            """data:{"type":"tool_call","tool_id":"call_1","args":"\"Athens\"}"}""",
        };
        if (text.Length > 0)
        {
            lines.Add("""data:{"type":"content","content":""" + Str(text) + "}");
        }
        lines.Add("""data:{"type":"usage","usage":{"prompt_tokens":10,"completion_tokens":5,"total_tokens":15}}""");
        lines.Add("data:[DONE]");
        return [.. lines];
    }

    // With the format delivery, an answer that only calls a tool has no document to check. One that
    // calls a tool and also writes text has its text checked. (With the answer tool such a reply is
    // never checked: the vectors of testdata/answertool hold that case.)
    [Theory]
    [InlineData("", false)]
    [InlineData(" \n ", false)]
    [InlineData("Let me look that up.", true)]
    public Task Chat_ChecksToolCallAnswersOnlyWithText(string text, bool mismatch)
    {
        var req = OrderRequest(OrderFormat(delivery: Delivery.Format));
        req.Tools = [new Tool { Name = "get_weather", Description = "The weather in a city.", InputSchema = Json("""{"type":"object"}""") }];
        return ChatBoth(req, text, (_, resp, err) =>
        {
            Assert.Equal(mismatch, err is PlexonSchemaMismatchException);
            if (!mismatch)
            {
                Assert.Null(err);
            }
            var r = resp ?? (err as PlexonSchemaMismatchException)?.Response;
            Assert.NotNull(r);
            Assert.Equal("""{"city":"Athens"}""", Assert.Single(r.ToolCalls!).Function.Arguments);
        }, [ToolCallAnswer(text)], ToolCallStream(text));
    }

    // SkipCheck leaves the answer unchecked, and still mends its text.
    [Fact]
    public Task Chat_SkipCheckLeavesTheAnswerUnchecked() =>
        ChatBoth(OrderRequest(OrderFormat(skipCheck: true)), "<final>true</final>```json\n{\"status\":7}\n```", (_, resp, err) =>
        {
            Assert.Null(err);
            Assert.Equal("""{"status":7}""", resp!.Response);
        });

    // Without a format nothing changes: a reply that is a code block keeps its fence.
    [Fact]
    public Task Chat_WithoutAFormatKeepsAFence()
    {
        const string Text = "```go\nfmt.Println(1)\n```";
        return ChatBoth(new ChatRequest { Messages = [Message.UserText("x")] }, "<final>true</final>\n" + Text, (_, resp, err) =>
        {
            Assert.Null(err);
            Assert.Equal(Text, resp!.Response);
        });
    }

    // A stream that fails throws its own failure, unchecked.
    [Fact]
    public async Task ChatStream_FailureIsNotChecked()
    {
        using var fs = new FakeServer();
        fs.On(Route, FakeServer.Stream("""data:{"type":"content","content":"{\"status\":"}"""));
        using var c = fs.NewClient(CompanyKey);
        var s = await c.Account("a").ChatStreamAsync(OrderRequest(OrderFormat()));
        await Assert.ThrowsAsync<PlexonStreamCutException>(() => s.CollectAsync());
        Assert.Equal("""{"status":""", s.GetResponse().Response);
    }

    // The events of a stream are delivered as they arrive, and GetResponse stays the text as
    // gathered; CollectAsync mends and checks.
    [Fact]
    public async Task ChatStream_EventsAreUnchecked()
    {
        const string Text = "```json\n{\"status\":\"shipped\",\"eta_days\":2}\n```";
        using var fs = new FakeServer();
        fs.On(Route, FakeServer.Stream(StreamedAnswer(Text)));
        using var c = fs.NewClient(CompanyKey);
        var s = await c.Account("a").ChatStreamAsync(OrderRequest(OrderFormat()));
        var got = new StringBuilder();
        await foreach (var ev in s)
        {
            if (ev.Type == ChatEventType.Content)
            {
                got.Append(ev.Text);
            }
        }
        Assert.Equal(Text, got.ToString());
        Assert.Equal(Text, s.GetResponse().Response);
        var resp = await s.CollectAsync();
        Assert.Equal("""{"status":"shipped","eta_days":2}""", resp.Response);
    }

    // A summarizer turn answers whole on a stream: the raw reply, marker included, is what
    // CollectAsync reads, so one marker is cut and never two. SkipCheck shows the read alone; with
    // the check on the second marker is text before the document, and the edges mend takes it off
    // (contract A6).
    [Fact]
    public async Task ChatStream_WholeAnswerIsReadOnce()
    {
        using var fs = new FakeServer();
        fs.On(Route, FakeServer.Json(200, PlainAnswer("<final>true</final><final>false</final>{\"status\":\"s\",\"eta_days\":1}")));
        using var c = fs.NewClient(CompanyKey);
        var s = await c.Account("a").ChatStreamAsync(OrderRequest(OrderFormat(skipCheck: true)));
        var read = await s.CollectAsync();
        Assert.Equal("<final>false</final>{\"status\":\"s\",\"eta_days\":1}", read.Response);
        s = await c.Account("a").ChatStreamAsync(OrderRequest(OrderFormat()));
        var mended = await s.CollectAsync();
        Assert.Equal("{\"status\":\"s\",\"eta_days\":1}", mended.Response);
        Assert.Equal([new Mend(MendKind.Edges, 1)], mended.Mends);
    }

    // A turn answered as one body is whole before the first event: a loop left early does not
    // change that, and CollectAsync reads and checks the whole answer.
    [Fact]
    public async Task ChatStream_WholeAnswerLeftEarlyIsChecked()
    {
        using var fs = new FakeServer();
        fs.On(Route, FakeServer.Json(200, PlainAnswer("```json\n{\"status\":1}\n```")));
        using var c = fs.NewClient(CompanyKey);
        var s = await c.Account("a").ChatStreamAsync(OrderRequest(OrderFormat()));
        await foreach (var _ in s)
        {
            break;
        }
        var e = await Assert.ThrowsAsync<PlexonSchemaMismatchException>(() => s.CollectAsync());
        Assert.Equal("{\"status\":1}", e.Response!.Response);
        Assert.True(e.Response.DocumentRead);
    }

    // A loop left early closes the stream before its end: CollectAsync then answers the part that
    // arrived as GetResponse answers it, unread and unchecked. A stream read to its end is checked.
    [Fact]
    public async Task ChatStream_LeftEarlyIsNotChecked()
    {
        const string Text = "```json\n{\"status\":\"shipped\",\"eta_days\":2}\n```";
        using (var fs = new FakeServer())
        {
            fs.On(Route, FakeServer.Stream(StreamedAnswer(Text)));
            using var c = fs.NewClient(CompanyKey);
            // The format delivery: its content events arrive as they come, so a stream can be
            // closed after the first one.
            var s = await c.Account("a").ChatStreamAsync(OrderRequest(OrderFormat(delivery: Delivery.Format)));
            await foreach (var ev in s)
            {
                if (ev.Type == ChatEventType.Content)
                {
                    break;
                }
            }
            var resp = await s.CollectAsync();
            Assert.Equal("```js", resp.Response);
            Assert.False(resp.DocumentRead);
            Assert.Equal(s.GetResponse(), resp);
        }
        using (var fs = new FakeServer())
        {
            fs.On(Route, FakeServer.Stream(StreamedAnswer("{\"status\":1}")));
            using var c = fs.NewClient(CompanyKey);
            var s = await c.Account("a").ChatStreamAsync(OrderRequest(OrderFormat()));
            await foreach (var _ in s)
            {
            }
            var e = await Assert.ThrowsAsync<PlexonSchemaMismatchException>(() => s.CollectAsync());
            Assert.True(e.Response!.DocumentRead);
        }
    }

    // A schema the caller parsed with comments or trailing commas is a JSON object: it compiles,
    // checks, and keeps its number literals as written.
    [Theory]
    [InlineData("""{"type":"object", /* the shape */ "properties":{"ok":{"type":"boolean"},"n":{"type":"number","minimum":1.50}},"required":["ok"]}""")]
    [InlineData("{\"type\":\"object\", // the shape\n\"properties\":{\"ok\":{\"type\":\"boolean\"},\"n\":{\"type\":\"number\",\"minimum\":1.50}},\"required\":[\"ok\"]}")]
    [InlineData("""{"type":"object","properties":{"ok":{"type":"boolean"},"n":{"type":"number","minimum":1.50,},},"required":["ok",],}""")]
    public void Schema_ParsedLenientlyCompiles(string text)
    {
        var options = new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
        JsonElement schema;
        using (var doc = JsonDocument.Parse(text, options))
        {
            schema = doc.RootElement.Clone();
        }
        var f = ResponseFormat.JsonSchema("answer", schema);
        new ChatResponse { Response = """{"ok":true,"n":2}""" }.CheckFormat(f);
        var e = Assert.Throws<PlexonSchemaMismatchException>(() => new ChatResponse { Response = """{"ok":1,"n":1}""" }.CheckFormat(f));
        Assert.Equal("/n: must be at least 1.50; /ok: expected boolean, got integer", string.Join("; ", e.Problems));

        var tool = new Tool { Name = "t", InputSchema = schema };
        new ToolCall { Id = "c", Type = "function", Function = new FunctionCall { Name = "t", Arguments = """{"ok":false}""" } }.CheckArguments(tool);
    }

    // A schema nested deeper than a document may be compiles when the caller parsed it, up to 512
    // levels, and the compiler does not run out of stack at 500.
    [Theory]
    [InlineData(200)]
    [InlineData(500)]
    [InlineData(512)]
    public void Schema_DeeplyNestedCompiles(int depth)
    {
        var f = ResponseFormat.JsonSchema("deep", Nested(depth));
        new ChatResponse { Response = "[[[]]]" }.CheckFormat(f);
    }

    /// <summary>
    /// A schema nested <paramref name="depth"/> levels, the outermost <c>{</c> being level 1: a
    /// chain of <c>{"items": ...}</c> that ends in <c>{}</c>, parsed as deep as it goes.
    /// </summary>
    private static JsonElement Nested(int depth, string between = "")
    {
        var text = string.Concat(Enumerable.Repeat("{" + between + "\"items\":", depth - 1)) + "{}" + new string('}', depth - 1);
        using var doc = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = 1024, CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        return doc.RootElement.Clone();
    }

    private const string TooDeep = "schema is nested deeper than 512 levels";

    // Go's TestSchemaNestingLimit: 512 levels compile and 513 are refused, through the factory and
    // through CheckArguments, and the depth refusal comes before any keyword refusal.
    [Fact]
    public void Schema_NestingLimit()
    {
        var e = Assert.Throws<PlexonUnsupportedSchemaException>(() => ResponseFormat.JsonSchema("deep", Nested(513)));
        Assert.Equal(TooDeep, e.Reason);
        Assert.Equal($"plexon: invalid response format: {TooDeep}; set SkipCheck to send the schema as written (Parameter 'schema')", e.Message);

        var u = Assert.Throws<PlexonUnsupportedSchemaException>(() => new ChatResponse { Response = "[]" }.CheckFormat(ResponseFormat.JsonSchema("deep", Nested(513), skipCheck: true)));
        Assert.Equal($"plexon: the schema cannot be checked: {TooDeep} (Parameter 'schema')", u.Message);

        var t = Assert.Throws<PlexonUnsupportedSchemaException>(() => CallWith("{}").CheckArguments(new Tool { Name = "get_weather", InputSchema = Nested(513) }));
        Assert.Equal($"plexon: tool \"get_weather\": {TooDeep} (Parameter 'tool')", t.Message);
        CallWith("[]").CheckArguments(new Tool { Name = "get_weather", InputSchema = Nested(512) });

        // A refused keyword at the top does not hide the depth.
        var text = """{"pattern":"x","items":""" + Nested(512).GetRawText() + "}";
        using var doc = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = 1024 });
        Assert.Equal(TooDeep, Assert.Throws<PlexonUnsupportedSchemaException>(() => ResponseFormat.JsonSchema("deep", doc.RootElement)).Reason);
    }

    // A schema the caller parsed with comments and trailing commas still compiles, and brackets in
    // a comment do not count toward the nesting limit.
    [Fact]
    public void Schema_CommentsDoNotCountTowardTheNesting()
    {
        var withComments = Nested(512, "/* [[{{ */ // {[\n");
        Assert.Contains("/* [[{{ */", withComments.GetRawText(), StringComparison.Ordinal);
        ResponseFormat.JsonSchema("deep", withComments);
        using var doc = JsonDocument.Parse("""{"type":"object",/* } */"properties":{"a":{"type":"string",},},}""", new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        var lenient = doc.RootElement.Clone();
        new ChatResponse { Response = """{"a":"x"}""" }.CheckFormat(ResponseFormat.JsonSchema("lenient", lenient));
        Assert.Equal(TooDeep, Assert.Throws<PlexonUnsupportedSchemaException>(() => ResponseFormat.JsonSchema("deep", Nested(513, "/* ]] */"))).Reason);
    }

    // A // comment ends at a CR as well as at an LF, as the parser ends it. A shallow schema whose
    // closing brackets follow a bare CR compiles; 513 levels with CR-ended comments are refused for
    // their depth.
    [Fact]
    public void Schema_ALineCommentEndsAtACarriageReturn()
    {
        var text = "{\"enum\":[" + string.Concat(Enumerable.Repeat("[ // c\r ],\n", 599)) + "[]]}";
        using var doc = JsonDocument.Parse(text, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        var shallow = doc.RootElement.Clone();
        Assert.Contains("// c\r", shallow.GetRawText(), StringComparison.Ordinal);
        new ChatResponse { Response = "[]" }.CheckFormat(ResponseFormat.JsonSchema("shallow", shallow));
        Assert.Equal(TooDeep, Assert.Throws<PlexonUnsupportedSchemaException>(() => ResponseFormat.JsonSchema("deep", Nested(513, "// [\r"))).Reason);
    }

    private const string ChainedTooDeep = "schema references are chained too deep to check";

    // A thread whose stack a long chain of $ref outgrows, and one whose stack it fits in.
    private const int SmallStack = 256 * 1024;
    private const int BigStack = 256 * 1024 * 1024;

    /// <summary>A schema whose <c>$defs</c> hold a chain of <paramref name="hops"/> <c>$ref</c> hops ending in <c>{"type":"string"}</c>.</summary>
    private static JsonElement RefChain(int hops)
    {
        var sb = new StringBuilder("{\"$defs\":{");
        for (var i = 0; i < hops - 1; i++)
        {
            sb.Append(System.Globalization.CultureInfo.InvariantCulture, $"\"d{i}\":{{\"$ref\":\"#/$defs/d{i + 1}\"}},");
        }
        sb.Append(System.Globalization.CultureInfo.InvariantCulture, $"\"d{hops - 1}\":{{\"type\":\"string\"}}}},\"$ref\":\"#/$defs/d0\"}}");
        return Json(sb.ToString());
    }

    /// <summary>Runs <paramref name="f"/> on a thread of its own with a stack of <paramref name="stackSize"/> bytes.</summary>
    private static T OnThread<T>(int stackSize, Func<T> f)
    {
        T? result = default;
        Exception? error = null;
        var t = new Thread(() =>
        {
            try
            {
                result = f();
            }
            catch (Exception e)
            {
                error = e;
            }
        }, stackSize);
        t.Start();
        t.Join();
        if (error is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
        }
        return result!;
    }

    // A chain of $ref longer than the stack can walk is refused at compile, on every path, and the
    // process lives. Go's stack grows, so Go checks the same chain; this refusal is C#'s alone.
    [Fact]
    public void Schema_ARefChainTooLongToCompileIsRefused()
    {
        var chain = RefChain(20_000);
        var e = OnThread(SmallStack, () => Assert.Throws<PlexonUnsupportedSchemaException>(() => ResponseFormat.JsonSchema("chain", chain)));
        Assert.Equal(ChainedTooDeep, e.Reason);
        Assert.Equal($"plexon: invalid response format: {ChainedTooDeep}; set SkipCheck to send the schema as written (Parameter 'schema')", e.Message);

        var f = ResponseFormat.JsonSchema("chain", chain, skipCheck: true);
        var u = OnThread(SmallStack, () => Assert.Throws<PlexonUnsupportedSchemaException>(() => new ChatResponse { Response = "\"s\"" }.CheckFormat(f)));
        Assert.Equal($"plexon: the schema cannot be checked: {ChainedTooDeep} (Parameter 'schema')", u.Message);

        var t = OnThread(SmallStack, () => Assert.Throws<PlexonUnsupportedSchemaException>(() => CallWith("{}").CheckArguments(new Tool { Name = "t", InputSchema = chain })));
        Assert.Equal($"plexon: tool \"t\": {ChainedTooDeep} (Parameter 'tool')", t.Message);
    }

    // A chain that compiled where the stack was big but is checked where it is not answers one
    // problem at the root, and nothing beside it.
    [Fact]
    public void Schema_ARefChainTooLongToCheckAnswersOneProblem()
    {
        var chain = RefChain(20_000);
        var f = OnThread(BigStack, () => ResponseFormat.JsonSchema("chain", chain));
        var e = OnThread(SmallStack, () => Assert.Throws<PlexonSchemaMismatchException>(() => new ChatResponse { Response = "1" }.CheckFormat(f)));
        var p = Assert.Single(e.Problems);
        Assert.Equal(("", "", ChainedTooDeep), (p.Path, p.Keyword, p.Message));
        // The same format checks a document where the stack is big.
        var big = OnThread(BigStack, () => Assert.Throws<PlexonSchemaMismatchException>(() => new ChatResponse { Response = "1" }.CheckFormat(f)));
        Assert.Equal(("", "type"), (Assert.Single(big.Problems).Path, big.Problems[0].Keyword));
    }

    // ChatAsync and CollectAsync throw the mismatch that holds the answer when the check runs out
    // of stack: the call was charged, so the answer is never lost.
    [Fact]
    public async Task Schema_ARefChainTooLongToCheckKeepsTheAnswer()
    {
        var chain = RefChain(100_000);
        var f = OnThread(BigStack, () => ResponseFormat.JsonSchema("chain", chain));
        using var fs = new FakeServer();
        fs.On(Route, FakeServer.Json(200, PlainAnswer("\"s\"")), FakeServer.Stream(StreamedAnswer("\"s\"")));
        using var c = fs.NewClient(CompanyKey);
        var acct = c.Account("a");

        var e = await Assert.ThrowsAsync<PlexonSchemaMismatchException>(() => acct.ChatAsync(OrderRequest(f)));
        Assert.Equal("\"s\"", e.Response!.Response);
        Assert.Equal(ChainedTooDeep, Assert.Single(e.Problems).Message);

        var s = await acct.ChatStreamAsync(OrderRequest(f));
        var es = await Assert.ThrowsAsync<PlexonSchemaMismatchException>(() => s.CollectAsync());
        Assert.Equal("\"s\"", es.Response!.Response);
        Assert.Equal(ChainedTooDeep, Assert.Single(es.Problems).Message);
    }

    // A skipCheck format compiles at its first check and keeps the result.
    [Fact]
    public void ResponseFormat_SkipCheckCompilesOnce()
    {
        var f = OrderFormat(skipCheck: true);
        var resp = new ChatResponse { Response = """{"status":"x","eta_days":0}""" };
        resp.CheckFormat(f);
        var first = f.Compiled();
        resp.CheckFormat(f);
        Assert.Same(first, f.Compiled());
    }

    // The mark that the library read the answer is never written out.
    [Fact]
    public void ChatResponse_ReadMarkIsNotSerialised()
    {
        var plain = new ChatResponse { Response = "{}" };
        var marked = plain with { DocumentRead = true };
        Assert.Equal(
            JsonSerializer.Serialize(plain, PlexonJsonContext.Default.ChatResponse),
            JsonSerializer.Serialize(marked, PlexonJsonContext.Default.ChatResponse));
    }

    // A caller can build a mismatch for its own tests, as Go's SchemaError can be built.
    [Fact]
    public void SchemaMismatch_CanBeBuilt()
    {
        var ctor = typeof(PlexonSchemaMismatchException).GetConstructor([typeof(ChatResponse), typeof(IReadOnlyList<SchemaProblem>)]);
        Assert.True(ctor is { IsPublic: true }, "the constructor is not public");

        var problems = new List<SchemaProblem> { new() { Path = "/ok", Keyword = "type", Message = "expected boolean, got string" } };
        var e = new PlexonSchemaMismatchException(new ChatResponse { Response = """{"ok":"yes"}""" }, problems);
        problems.Add(new SchemaProblem { Message = "later" });
        Assert.Single(e.Problems);
        Assert.Equal("plexon: the JSON document does not match its schema: /ok: expected boolean, got string", e.Message);
        var repair = e.BuildRepairRequest(new ChatRequest { Messages = [Message.UserText("x")] });
        Assert.Equal(
            [Message.UserText("x"), Message.AssistantText("""{"ok":"yes"}"""), Message.UserText("Your previous answer did not match the required JSON schema. Problems: /ok: expected boolean, got string. Answer again with the JSON document only: no Markdown code fence and no other text.")],
            repair.Messages!);

        Assert.Throws<ArgumentNullException>(() => new PlexonSchemaMismatchException(null, null!));
        Assert.Throws<ArgumentException>(() => new PlexonSchemaMismatchException(null, []));
    }

    // A list that holds a null is refused: the message would print it as nothing, and Problems
    // would hold a null under a type that says it never does.
    [Fact]
    public void SchemaMismatch_RefusesANullProblem()
    {
        var problems = new List<SchemaProblem> { new() { Path = "/ok", Message = "expected boolean, got string" }, null! };
        var e = Assert.Throws<ArgumentException>(() => new PlexonSchemaMismatchException(null, problems));
        Assert.Equal("problems", e.ParamName);
        Assert.IsNotType<ArgumentNullException>(e);
    }

    // A mismatch built with no response repairs with one added message: the user message that
    // names the problems, and no assistant message.
    [Fact]
    public void SchemaMismatch_RepairWithNoResponse()
    {
        var e = new PlexonSchemaMismatchException(null, [new SchemaProblem { Path = "/ok", Message = "expected boolean, got string" }]);
        var repair = e.BuildRepairRequest(new ChatRequest { Messages = [Message.UserText("x")] });
        Assert.Equal(
            [Message.UserText("x"), Message.UserText("Your previous answer did not match the required JSON schema. Problems: /ok: expected boolean, got string. Answer again with the JSON document only: no Markdown code fence and no other text.")],
            repair.Messages!);
    }

    [Fact]
    public Task Chat_ReportsAtMostTenProblems()
    {
        var names = Enumerable.Range(0, 12).Select(i => $"f{i:00}").ToArray();
        var schema = Json("""{"type":"object","properties":{""" + string.Join(",", names.Select(n => $"\"{n}\":{{\"type\":\"integer\"}}")) + """},"required":[""" + string.Join(",", names.Select(n => $"\"{n}\"")) + "]}");
        return ChatBoth(OrderRequest(ResponseFormat.JsonSchema("many", schema)), "{}", (_, _, err) =>
        {
            var e = Mismatch(err);
            Assert.Equal(10, e.Problems.Count);
            Assert.Equal("missing required property \"f09\"", e.Problems[9].Message);
        });
    }

    [Fact]
    public void CheckFormat()
    {
        const string Fenced = "```json\n{\"status\":1}\n```";
        var resp = new ChatResponse { Response = Fenced };
        resp.CheckFormat(null);

        // SkipCheck does not stop a check that was asked for.
        var e = Assert.Throws<PlexonSchemaMismatchException>(() => resp.CheckFormat(OrderFormat(skipCheck: true)));
        Assert.Same(resp, e.Response);
        Assert.Equal("plexon: the JSON document does not match its schema: (root): missing required property \"eta_days\"; /status: expected string, got integer", e.Message);
        Assert.Equal(Fenced, resp.Response);
        Assert.Equal("""{"status":1}""", resp.GetDocument().GetRawText());

        // A schema the check cannot read, made with skipCheck, is refused each time it is checked,
        // without the "set SkipCheck" hint: SkipCheck is already set.
        var unread = ResponseFormat.JsonSchema("p", PatternSchema, skipCheck: true);
        for (var i = 0; i < 2; i++)
        {
            var u = Assert.Throws<PlexonUnsupportedSchemaException>(() => resp.CheckFormat(unread));
            Assert.Equal(RefusedReason, u.Reason);
            Assert.Equal($"plexon: the schema cannot be checked: {RefusedReason} (Parameter 'schema')", u.Message);
        }

        new ChatResponse { Response = """{"status":"x","eta_days":0}""" }.CheckFormat(OrderFormat());
        new ChatResponse { Response = " ", ToolCalls = [CallWith("{}")] }.CheckFormat(OrderFormat());
    }

    /// <summary>One entry of testdata/schematexts/repair.json.</summary>
    private sealed record RepairVector(string Name, string Answer, SchemaProblem[] Problems, string Message);

    private static IEnumerable<RepairVector> RepairVectors()
    {
        using var doc = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "testdata", "schematexts", "repair.json")));
        foreach (var v in doc.RootElement.EnumerateArray())
        {
            var problems = v.GetProperty("problems").EnumerateArray()
                .Select(p => JsonSerializer.Deserialize(p.GetRawText(), PlexonJsonContext.Default.SchemaProblem)!)
                .ToArray();
            yield return new RepairVector(v.GetProperty("name").GetString()!, v.GetProperty("answer").GetString()!, problems, v.GetProperty("message").GetString()!);
        }
    }

    // The repair request is the old conversation, the bad answer when there was one, and the pinned
    // repair text; it is sent as built, byte for byte.
    [Fact]
    public async Task BuildRepairRequest_FollowsTheVectors()
    {
        var vs = RepairVectors().ToList();
        Assert.NotEmpty(vs);
        foreach (var v in vs)
        {
            var responses = v.Answer.Length > 0
                ? new (string, ChatResponse?)[] { ("an answer", new ChatResponse { Response = v.Answer }) }
                : [("a null response", null), ("an empty response", new ChatResponse { Response = "" })];
            foreach (var (kind, resp) in responses)
            {
                // The text form over the format delivery, the body of Plan 76's vectors.
                var f = ResponseFormat.JsonSchema("answer", Json(AnswerSchemaText), delivery: Delivery.Format);
                var msgs = new List<Message>(8) { Message.UserText("x") };
                var req = new ChatRequest { Messages = msgs, ResponseFormat = f, SessionId = "s1" };
                var repair = new PlexonSchemaMismatchException(resp, v.Problems).BuildRepairRequest(req);

                Assert.NotSame(req, repair);
                Assert.Same(f, repair.ResponseFormat);
                Assert.Equal("s1", repair.SessionId);
                Assert.True(msgs.Count == 1 && ReferenceEquals(req.Messages, msgs), $"{v.Name}/{kind}: the caller's messages changed");
                Assert.NotSame(msgs, repair.Messages);

                using var fs = new FakeServer();
                fs.On(Route, FakeServer.Json(200, PlainAnswer("""{"ok":true}""")));
                using var c = fs.NewClient(CompanyKey);
                await c.Account("a").ChatAsync(repair);
                var wire = """{"role":"user","content":"x"},""";
                if (v.Answer.Length > 0)
                {
                    wire += """{"role":"assistant","content":""" + Str(v.Answer) + "},";
                }
                wire += """{"role":"user","content":""" + Str(v.Message) + "}";
                var want = """{"flags":{"mode":"ask"},"messages":[""" + wire + """],"provider":{"name":"plexon","model":"plexon-1.0"},"session_id":"s1","response_format":{"type":"json_schema","json_schema":{"name":"answer","schema":""" + AnswerSchemaText + ""","strict":true}}}""";
                Assert.True(want == fs.Last().BodyText, $"{v.Name}/{kind}: body\n got {fs.Last().BodyText}\nwant {want}");
            }
        }
    }

    // Every public settable property of ChatRequest is carried over, so one added later cannot be
    // forgotten by BuildRepairRequest.
    [Fact]
    public void BuildRepairRequest_CarriesEveryProperty()
    {
        var samples = new Dictionary<string, object?>
        {
            ["Messages"] = new[] { Message.UserText("x") },
            ["Model"] = Model.Code,
            ["Mode"] = Mode.Ask,
            ["MaxTokens"] = 500,
            ["SessionId"] = "s1",
            ["Persona"] = "P",
            ["PersonaName"] = "writer",
            ["PersonaRules"] = "R",
            ["Instructions"] = "I",
            ["SmallPrompt"] = true,
            ["SystemInfo"] = new SystemInfo { DateTime = "2026-12-01" },
            ["Tools"] = new[] { new Tool { Name = "t", InputSchema = Json("""{"type":"object"}""") } },
            ["ToolChoice"] = ToolChoice.Auto,
            ["WebTools"] = new WebTools { Search = true },
            ["Knowledge"] = new KnowledgeAsk { Stores = ["harbour-kayaks"] },
            ["ResponseStyle"] = "concise",
            ["InputModality"] = "voice",
            ["Examples"] = new[] { new Example { Input = "a", Output = "b" } },
            ["ResponseFormat"] = OrderFormat(),
            ["MaxRepairCalls"] = 2,
        };
        var props = typeof(ChatRequest).GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.SetMethod is { IsPublic: true })
            .ToList();
        Assert.Equal(samples.Keys.Order(StringComparer.Ordinal), props.Select(p => p.Name).Order(StringComparer.Ordinal));
        var req = new ChatRequest();
        foreach (var p in props)
        {
            p.SetValue(req, samples[p.Name]);
        }
        var repair = new PlexonSchemaMismatchException(null, [new SchemaProblem { Message = "empty answer" }]).BuildRepairRequest(req);
        // Knowledge is the one exemption: the repair's last message is the repair instruction, so the
        // server would search for its words and charge the question's fee again
        // (BuildRepairRequest_CarriesNoKnowledge).
        foreach (var p in props.Where(p => p.Name is not "Messages" and not "Knowledge"))
        {
            Assert.True(Equals(samples[p.Name], p.GetValue(repair)), $"BuildRepairRequest did not carry {p.Name} over");
        }
        Assert.Equal(
            [Message.UserText("x"), Message.UserText("Your previous answer did not match the required JSON schema. Problems: (root): empty answer. Answer again with the JSON document only: no Markdown code fence and no other text.")],
            repair.Messages!);
    }

    // A repair request carries no Knowledge: its last message is the repair instruction, so the
    // server would search for those words and charge the question's fee again. The caller's request
    // keeps its own.
    [Fact]
    public async Task BuildRepairRequest_CarriesNoKnowledge()
    {
        var ask = new KnowledgeAsk { Stores = ["menu"] };
        var req = new ChatRequest
        {
            Messages = [Message.UserText("x")],
            ResponseFormat = ResponseFormat.JsonSchema("answer", Json(AnswerSchemaText)),
            Knowledge = ask,
        };
        var repair = new PlexonSchemaMismatchException(null, [new SchemaProblem { Path = "/ok", Message = "missing" }]).BuildRepairRequest(req);
        Assert.Null(repair.Knowledge);
        Assert.Same(ask, req.Knowledge);

        using var fs = new FakeServer();
        fs.On(Route, FakeServer.Json(200, PlainAnswer("""{"ok":true}""")));
        using var c = fs.NewClient(CompanyKey);
        await c.Account("a").ChatAsync(repair);
        Assert.False(fs.Last().BodyText.Contains("\"knowledge\"", StringComparison.Ordinal), $"the repair request sent knowledge: {fs.Last().BodyText}");
    }

    // A repair built from a real mismatch carries the mended answer, not the fenced text the model
    // wrote.
    [Fact]
    public async Task BuildRepairRequest_AfterAChat()
    {
        using var fs = new FakeServer();
        fs.On(Route, FakeServer.Json(200, PlainAnswer("```json\n{\"ok\":\"yes\"}\n```")));
        using var c = fs.NewClient(CompanyKey);
        var req = new ChatRequest { Messages = [Message.UserText("x")], ResponseFormat = ResponseFormat.JsonSchema("answer", Json(AnswerSchemaText)) };
        var e = await Assert.ThrowsAsync<PlexonSchemaMismatchException>(() => c.Account("a").ChatAsync(req));
        var repair = e.BuildRepairRequest(req);
        Assert.Equal(
            [Message.UserText("x"), Message.AssistantText("""{"ok":"yes"}"""), Message.UserText("Your previous answer did not match the required JSON schema. Problems: /ok: expected boolean, got string. Answer again with the JSON document only: no Markdown code fence and no other text.")],
            repair.Messages!);
        Assert.True(fs.Requests.Count == 1, $"{fs.Requests.Count} requests, want 1: the library sends nothing on its own");
    }

    private static readonly Tool CityTool = new()
    {
        Name = "get_weather",
        Description = "The weather in a city.",
        InputSchema = Json("""{"type":"object","properties":{"city":{"type":"string"},"days":{"type":"integer","minimum":1}},"required":["city"],"additionalProperties":false}"""),
    };

    private static ToolCall CallWith(string args) => new() { Id = "call_1", Type = "function", Function = new FunctionCall { Name = "get_weather", Arguments = args } };

    [Fact]
    public void CheckArguments()
    {
        CallWith("""{"city":"Athens","days":2}""").CheckArguments(CityTool);

        var e = Assert.Throws<PlexonSchemaMismatchException>(() => CallWith(""" {"days":0,"wind":true} """).CheckArguments(CityTool));
        Assert.Null(e.Response);
        Assert.Equal("plexon: the JSON document does not match its schema: (root): missing required property \"city\"; /days: must be at least 1; /wind: property is not allowed", e.Message);

        foreach (var args in new[] { "", " \n " })
        {
            var empty = Assert.Throws<PlexonSchemaMismatchException>(() => CallWith(args).CheckArguments(CityTool));
            Assert.Equal("(root): missing required property \"city\"", Assert.Single(empty.Problems).ToString());
        }
        CallWith("").CheckArguments(new Tool { Name = "t", InputSchema = Json("""{"type":"object"}""") });

        var notJson = Assert.Throws<PlexonSchemaMismatchException>(() => CallWith("city=Athens").CheckArguments(CityTool));
        Assert.Equal("not a JSON document", Assert.Single(notJson.Problems).Message);
        Assert.Throws<PlexonSchemaMismatchException>(() => CallWith("```json\n{\"city\":\"Athens\"}\n```").CheckArguments(CityTool));

        // Its repair adds only the message that names the problems.
        var repair = e.BuildRepairRequest(new ChatRequest { Messages = [Message.UserText("x")] });
        Assert.Equal(2, repair.Messages!.Count);
        Assert.Equal(Role.User, repair.Messages[1].Role);
    }

    [Theory]
    [InlineData("""{"type":"object","properties":{"code":{"type":"string","pattern":"^[A-Z]+$"}}}""", RefusedReason)]
    [InlineData("true", "schema at (root) is not an object or a boolean")]
    [InlineData("""["type"]""", "schema at (root) is not an object or a boolean")]
    [InlineData(null, "schema at (root) is not an object or a boolean")]
    public void CheckArguments_RefusesASchemaItCannotRead(string? schema, string reason)
    {
        var tool = new Tool { Name = "get_weather", InputSchema = schema is null ? default : Json(schema) };
        var e = Assert.Throws<PlexonUnsupportedSchemaException>(() => CallWith("{}").CheckArguments(tool));
        Assert.Equal(reason, e.Reason);
        Assert.Equal($"plexon: tool \"get_weather\": {reason} (Parameter 'tool')", e.Message);
        Assert.Equal("tool", e.ParamName);
    }

    // A tool whose schema the check cannot read is still sent: CheckArguments runs only when the
    // caller calls it.
    [Fact]
    public async Task Chat_SendsAToolTheCheckCannotRead()
    {
        using var fs = new FakeServer();
        fs.On(Route, FakeServer.Json(200, ToolCallAnswer("")));
        using var c = fs.NewClient(CompanyKey);
        var tool = new Tool { Name = "get_weather", Description = "d", InputSchema = PatternSchema };
        var resp = await c.Account("a").ChatAsync(new ChatRequest { Messages = [Message.UserText("x")], Tools = [tool] });
        Assert.Single(fs.Requests);
        Assert.Throws<PlexonUnsupportedSchemaException>(() => resp.ToolCalls![0].CheckArguments(tool));
    }

    // Plan 83's mends, through ChatAsync and CollectAsync: the document taken out of the text
    // around it, "" written where the model wrote null for a plain string, and neither costing a call.
    [Theory]
    [InlineData("edges", "Here it is: {\"status\":\"shipped\",\"eta_days\":2} Anything else?", "{\"status\":\"shipped\",\"eta_days\":2}", "[{\"kind\":\"edges\",\"count\":1}]")]
    [InlineData("edges, a closer missing", "```json\n{\"status\":\"shipped\",\"eta_days\":2,\n```", "{\"status\":\"shipped\",\"eta_days\":2}", "[{\"kind\":\"edges\",\"count\":1}]")]
    [InlineData("null strings", "{\"status\":null, \"eta_days\": 2}", "{\"status\":\"\", \"eta_days\": 2}", "[{\"kind\":\"null_strings\",\"count\":1}]")]
    [InlineData("edges, then null strings", "Sure. {\"status\":null,\"eta_days\":2}}", "{\"status\":\"\",\"eta_days\":2}", "[{\"kind\":\"edges\",\"count\":1},{\"kind\":\"null_strings\",\"count\":1}]")]
    public Task Chat_MendsAnAnswerThatMissed(string name, string text, string mended, string mends)
    {
        var f = OrderFormat();
        return ChatBoth(OrderRequest(f), text, (label, resp, err) =>
        {
            Assert.True(err is null, $"{name}: {err}");
            WantServed(resp);
            Assert.Equal(mended, resp!.Response);
            Assert.Equal(mends, SchemaMendTests.MendsJson(resp.Mends));
            Assert.True(resp.DocumentRead);
            // The mended document is the answer: the caller's own check and decode see it.
            resp.CheckFormat(f);
            Assert.Equal(mended, resp.GetDocument().GetRawText());
            if (label == "plain")
            {
                Assert.Equal(["clinic"], resp.Marketplaces!);
            }
        });
    }

    // Every ChatBoth above runs against fakes that answer once: a mend sends nothing more.
    [Fact]
    public async Task Chat_AMendSendsNoSecondRequest()
    {
        using var fs = new FakeServer();
        fs.On(Route, FakeServer.Json(200, PlainAnswer("Here: {\"status\":null,\"eta_days\":2}")));
        using var c = fs.NewClient(CompanyKey);
        var resp = await c.Account("a").ChatAsync(OrderRequest(OrderFormat()));
        Assert.Equal(2, resp.Mends.Count);
        Assert.Single(fs.Requests);
    }

    // A miss that no mend fixes reports the problems of the text the model wrote, and the response
    // keeps that text, with no mends.
    [Theory]
    [InlineData("edges that still miss", "Sure: {\"status\":\"shipped\",\"eta_days\":\"2\"}", "(root): not a JSON document")]
    [InlineData("a null fill that leaves another problem", "{\"status\":null,\"eta_days\":\"2\"}", "/eta_days: expected integer, got string; /status: expected string, got null")]
    [InlineData("a null where a number goes", "{\"status\":\"s\",\"eta_days\":null}", "/eta_days: expected integer, got null")]
    [InlineData("a text that ends inside a string", "{\"status\":\"shipp", "(root): not a JSON document")]
    public Task Chat_AMissKeepsTheProblemsOfTheTextAsWritten(string name, string text, string problems) =>
        ChatBoth(OrderRequest(OrderFormat()), text, (_, resp, err) =>
        {
            Assert.Null(resp);
            var e = Mismatch(err);
            Assert.True(problems == string.Join("; ", e.Problems), $"{name}: {string.Join("; ", e.Problems)}");
            WantServed(e.Response);
            Assert.Equal(text, e.Response!.Response);
            Assert.Empty(e.Response.Mends);
        });

    // SkipCheck leaves the answer unchecked, so nothing is mended either.
    [Fact]
    public Task Chat_SkipCheckDoesNotMend() =>
        ChatBoth(OrderRequest(OrderFormat(skipCheck: true)), "Here: {\"status\":null}", (_, resp, err) =>
        {
            Assert.Null(err);
            Assert.Equal("Here: {\"status\":null}", resp!.Response);
            Assert.Empty(resp.Mends);
        });

    // An answer that matched as written carries no mends, and a call with no format none either.
    [Fact]
    public async Task Chat_NoMendsWhenNoneRan()
    {
        await ChatBoth(OrderRequest(OrderFormat()), """{"status":"shipped","eta_days":2}""", (_, resp, err) =>
        {
            Assert.Null(err);
            Assert.Same(new ChatResponse().Mends, resp!.Mends);
        });
        await ChatBoth(new ChatRequest { Messages = [Message.UserText("x")] }, "Here: {\"status\":null}", (_, resp, err) =>
        {
            Assert.Null(err);
            Assert.Equal("Here: {\"status\":null}", resp!.Response);
            Assert.Empty(resp.Mends);
        });
    }

    // CheckFormat, GetDocument and Deserialize never mend: a response built by the caller whose
    // document needs a mend is a mismatch, and stays as it is.
    [Fact]
    public void CheckFormat_NeverMends()
    {
        var f = OrderFormat();
        var edges = new ChatResponse { Response = "Here: {\"status\":\"s\",\"eta_days\":1}" };
        var e = Assert.Throws<PlexonSchemaMismatchException>(() => edges.CheckFormat(f));
        Assert.Equal("(root): not a JSON document", string.Join("; ", e.Problems));
        Assert.Same(edges, e.Response);
        Assert.Empty(edges.Mends);
        Assert.ThrowsAny<JsonException>(() => edges.GetDocument());
        Assert.ThrowsAny<JsonException>(() => edges.Deserialize(TestJsonContext.Default.OrderStatusDoc));

        var nulls = new ChatResponse { Response = "{\"status\":null,\"eta_days\":1}" };
        e = Assert.Throws<PlexonSchemaMismatchException>(() => nulls.CheckFormat(f));
        Assert.Equal("/status: expected string, got null", string.Join("; ", e.Problems));
        Assert.Equal("{\"status\":null,\"eta_days\":1}", nulls.Response);
        Assert.Empty(nulls.Mends);
    }

    // Mends is never null, is not serialised, and a default response still equals another.
    [Fact]
    public void ChatResponse_Mends()
    {
        Assert.Equal(new ChatResponse(), new ChatResponse());
        Assert.Empty(new ChatResponse().Mends);
        Assert.Empty(new ChatResponse { Mends = null! }.Mends);
        var mended = new ChatResponse { Response = "{}", Mends = [new Mend(MendKind.Edges, 1)] };
        Assert.DoesNotContain("Mends", JsonSerializer.Serialize(mended, PlexonJsonContext.Default.ChatResponse), StringComparison.OrdinalIgnoreCase);
        var decoded = JsonSerializer.Deserialize("""{"success":true,"response":"x","mends":[{"kind":"edges","count":1}]}""", PlexonJsonContext.Default.ChatResponse)!;
        Assert.Empty(decoded.Mends);
        Assert.Equal(new Mend(MendKind.NullStrings, 2), new Mend(MendKind.NullStrings, 2));
    }
}
