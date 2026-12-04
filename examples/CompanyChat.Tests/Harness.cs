using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace CompanyChat.Tests;

/// <summary>
/// The company server in front of a fake Plexon, the twin of the Go tests' setup and startShop. The
/// program runs from its own Main with <c>--key</c> and <c>--web</c>, and the test puts a client of
/// the fake, and a picture download of its own when it gives one, in place of the real ones.
/// </summary>
internal sealed class TestShop : IDisposable
{
    public const string TestKey = "plx_c_test";

    private readonly Factory _factory;

    /// <param name="web">The <c>--web</c> flag.</param>
    /// <param name="fetch">The picture download, the program's own when null.</param>
    /// <param name="fake">The fake Plexon, a new one when null.</param>
    /// <param name="store">
    /// The store <c>--knowledge</c> names, by its id, null for none. The fake then lists it as the
    /// company's one store, so the program finds it at startup the way it finds a real one.
    /// </param>
    public TestShop(bool web, PictureFetcher? fetch = null, FakePlexon? fake = null, DeskStore? store = null)
    {
        Fake = fake ?? new FakePlexon();
        if (store is not null)
        {
            Fake.On("GET /auth/company/payg/knowledge/stores", FakePlexon.Json(200, JsonSerializer.Serialize(new
            {
                stores = new[] { new { id = store.Id, slug = store.Slug, name = store.Name, aliases = Array.Empty<string>() } },
                used_bytes = 0,
                cap_bytes = 1 << 30,
            })));
        }
        _factory = new Factory(Fake, web, store?.Id ?? "", fetch, _log);
    }

    private readonly LogSink _log = new();

    public FakePlexon Fake { get; }

    /// <summary>Every line the server logged at warning or above, one per line, the twin of the Go tests' captureLog.</summary>
    public string Logged => _log.Text;

    /// <summary>A browser: a client with a cookie jar of its own.</summary>
    public Visitor NewVisitor() => new(_factory.CreateClient());

    /// <summary>A client with no cookie jar.</summary>
    public HttpClient Client() => _factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });

    /// <summary>
    /// Stops the server, then checks every chat call it made: none may carry both web tools and
    /// tools, since Plexon refuses that call.
    /// </summary>
    public void Dispose()
    {
        _factory.Dispose();
        var i = 0;
        foreach (var r in Wire.ChatRequests(Fake))
        {
            i++;
            var body = r.Json();
            Assert.False(body.TryGetProperty("web_tools", out _) && body.TryGetProperty("mcp_tools", out _),
                $"chat call {i} sent web tools and tools together");
        }
        Fake.Dispose();
    }

    private sealed class Factory(FakePlexon fake, bool web, string knowledge, PictureFetcher? fetch, LogSink log) : WebApplicationFactory<Program>
    {
        protected override IHost CreateHost(IHostBuilder builder)
        {
            // The host's settings reach Main as its command line, the way a person types them. The
            // knowledge flag is always given, empty for none, so a PLEXON_KNOWLEDGE_STORE set on the
            // machine that runs the tests never reaches them.
            builder.ConfigureHostConfiguration(c => c.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["key"] = TestKey,
                ["web"] = web ? "true" : "false",
                ["knowledge"] = knowledge,
            }));
            return base.CreateHost(builder);
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.ConfigureLogging(l => l.SetMinimumLevel(LogLevel.Warning).AddProvider(log));
            builder.ConfigureTestServices(s =>
            {
                s.AddSingleton(fake.NewClient(TestKey));
                if (fetch is not null)
                {
                    s.AddSingleton(fetch);
                }
            });
        }
    }

    /// <summary>Keeps the lines the server logs, for a test to read.</summary>
    private sealed class LogSink : ILoggerProvider, ILogger
    {
        private readonly Lock _mu = new();
        private readonly StringBuilder _text = new();

        public string Text
        {
            get
            {
                lock (_mu)
                {
                    return _text.ToString();
                }
            }
        }

        public ILogger CreateLogger(string categoryName) => this;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Warning;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel))
            {
                return;
            }
            lock (_mu)
            {
                _text.AppendLine(formatter(state, exception));
            }
        }

        public void Dispose()
        {
        }
    }
}

/// <summary>A browser: one cookie jar against the company server.</summary>
internal sealed class Visitor(HttpClient hc)
{
    public HttpClient Http { get; } = hc;

    /// <summary>Sends a message and answers the events the page would read.</summary>
    public List<Event> Say(string text) => SayWith(new Dictionary<string, object?> { ["message"] = text });

    /// <summary>Sends a whole chat body and answers the events the page would read.</summary>
    public List<Event> SayWith(object body)
    {
        var (status, evs) = ChatOnce(body);
        Assert.True(status == 200, $"chat answered {status}");
        return evs;
    }

    /// <summary>Sends a chat body and answers the status and the events.</summary>
    public (int Status, List<Event> Events) ChatOnce(object body)
    {
        using var res = Http.PostAsync("/api/chat", Wire.JsonContent(body)).GetAwaiter().GetResult();
        var text = res.Content.ReadAsStringAsync().GetAwaiter().GetResult();
        return ((int)res.StatusCode, Wire.Events(text));
    }

    /// <summary>Sends a chat body and answers the status, without reading events.</summary>
    public int Post(object body)
    {
        using var res = Http.PostAsync("/api/chat", Wire.JsonContent(body)).GetAwaiter().GetResult();
        _ = res.Content.ReadAsStringAsync().GetAwaiter().GetResult();
        return (int)res.StatusCode;
    }

    /// <summary>
    /// SayWith for a session that may still be closing a stopped turn: it sends again while the
    /// server answers that a turn is running.
    /// </summary>
    public List<Event> SayWhenFree(object body)
    {
        for (var i = 0; i < 500; i++)
        {
            var (status, evs) = ChatOnce(body);
            switch (status)
            {
                case 200:
                    return evs;
                case 409:
                    Thread.Sleep(10);
                    break;
                default:
                    Assert.Fail($"chat answered {status}");
                    break;
            }
        }
        Assert.Fail("the stopped turn never ended");
        return [];
    }

    public IReadOnlyList<Line> History()
    {
        var text = Http.GetStringAsync("/api/history").GetAwaiter().GetResult();
        var answer = JsonSerializer.Deserialize(text, ShopJson.Default.HistoryAnswer);
        Assert.NotNull(answer);
        return answer.Messages;
    }

    public HttpStatusCode Reset()
    {
        using var res = Http.PostAsync("/api/reset", null).GetAwaiter().GetResult();
        return res.StatusCode;
    }
}

/// <summary>Helpers that read the wire, the Go tests' small functions.</summary>
internal static class Wire
{
    public const string NutritionAnswer = """{"jsonrpc":"2.0","id":2,"result":{"content":[{"type":"text","text":"cinnamon bun, 100 g: 370 kcal"}],"structuredContent":{}}}""";
    public const string ToolList = """{"jsonrpc":"2.0","id":1,"result":{"ttlMs":3600000,"cacheScope":"public","tools":[{"name":"plexon_nutrition","description":"Looks up foods.","inputSchema":{"type":"object"}}]}}""";
    public const string SearchTool = "plexon_web_search";
    public const string ReadTool = "plexon_read_url";

    /// <summary>A 1x1 PNG.</summary>
    public const string TinyPng = "data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg==";

    public static StringContent JsonContent(object body) =>
        new(body as string ?? JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");

    /// <summary>The events of an event stream body, as the page reads them.</summary>
    public static List<Event> Events(string body)
    {
        var evs = new List<Event>();
        foreach (var line in body.Split('\n'))
        {
            if (line.StartsWith("data: ", StringComparison.Ordinal))
            {
                evs.Add(JsonSerializer.Deserialize(line["data: ".Length..], ShopJson.Default.Event)!);
            }
        }
        return evs;
    }

    /// <summary>The setup of the Go tests: Plexon lists the food lookup alone.</summary>
    public static TestShop Setup(bool web = false)
    {
        var shop = new TestShop(web);
        shop.Fake.On("POST /api/v1/mcp", FakePlexon.Json(200, ToolList));
        return shop;
    }

    /// <summary>A file of the repository's testdata: what Plexon answers, as recorded.</summary>
    public static string Golden(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "testdata", name));

    /// <summary>
    /// Plexon's tool route as the real one answers: the three tools it lists today, and each tool
    /// call by the name it carries. A name in <paramref name="calls"/> replaces that tool's answer.
    /// </summary>
    public static Script HostedRoute(Dictionary<string, Script>? calls = null)
    {
        var list = FakePlexon.Json(200, Golden("hosted_web_tools_list.json"));
        var answers = new Dictionary<string, Script>
        {
            ["plexon_nutrition"] = FakePlexon.Json(200, NutritionAnswer),
            [SearchTool] = FakePlexon.Json(200, Golden("hosted_web_search_result.json")),
            [ReadTool] = FakePlexon.Json(200, Golden("hosted_read_url_result.json")),
        };
        foreach (var (k, v) in calls ?? [])
        {
            answers[k] = v;
        }
        return (r, ct) =>
        {
            if (r.Header("Mcp-Method") == "tools/list")
            {
                return list(r, ct);
            }
            var name = r.Header("Mcp-Name") ?? "";
            Assert.True(answers.TryGetValue(name, out var h), $"a call to an unknown tool \"{name}\"");
            return h(r, ct);
        };
    }

    /// <summary>Setup against a Plexon that lists all three of its tools.</summary>
    public static TestShop SetupTools(bool web, Dictionary<string, Script>? calls = null)
    {
        var shop = new TestShop(web);
        shop.Fake.On("POST /api/v1/mcp", HostedRoute(calls));
        return shop;
    }

    public static List<RecordedRequest> ChatRequests(FakePlexon fs) => [.. fs.Requests.Where(r => r.Path == "/api/v1/chat")];

    /// <summary>The tool calls the server forwarded to Plexon.</summary>
    public static List<RecordedRequest> ToolCalls(FakePlexon fs) =>
        [.. fs.Requests.Where(r => r.Path == "/api/v1/mcp" && r.Header("Mcp-Method") == "tools/call")];

    /// <summary>The names of the tools a chat call offered.</summary>
    public static List<string> ToolNames(RecordedRequest r) =>
        r.Json().TryGetProperty("mcp_tools", out var tools) ? [.. tools.EnumerateArray().Select(t => t.GetProperty("name").GetString()!)] : [];

    /// <summary>The text a recorded tool answer gives back to the model.</summary>
    public static string ToolText(string name)
    {
        using var doc = JsonDocument.Parse(Golden(name));
        return doc.RootElement.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString()!;
    }

    public static JsonElement[] Messages(RecordedRequest r) => [.. r.Json().GetProperty("messages").EnumerateArray()];

    /// <summary>A string field of a JSON object, or null when it is absent or not a string.</summary>
    public static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    public static string? Role(RecordedRequest r) => Str(r.Json(), "persona_system_prompt");

    /// <summary>A message as "role:content", "+calls" when it holds tool calls: Go's fmt.Sprint.</summary>
    public static string Words(JsonElement m, bool reasoning = false)
    {
        var content = m.TryGetProperty("content", out var c) ? (c.ValueKind == JsonValueKind.String ? c.GetString() : c.GetRawText()) : "<nil>";
        var s = Str(m, "role") + ":" + content;
        if (m.TryGetProperty("tool_calls", out _))
        {
            s += " +calls";
        }
        if (reasoning && (m.TryGetProperty("reasoning_items", out _) || m.TryGetProperty("reasoning", out _)))
        {
            s += " +reasoning";
        }
        return s;
    }

    /// <summary>A stream frame of one whole tool call.</summary>
    public static string ToolCallFrame(string id, string name, string args) =>
        "data:" + JsonSerializer.Serialize(new Dictionary<string, string> { ["type"] = "tool_call", ["tool_id"] = id, ["name"] = name, ["args"] = args });

    /// <summary>A content frame for any text, the marks' characters too.</summary>
    public static string ContentFrame(string text) =>
        "data:" + JsonSerializer.Serialize(new Dictionary<string, string> { ["type"] = "content", ["content"] = text });

    /// <summary>One of the library's pinned web tool streams, as a fake stream that ends well.</summary>
    public static Script WebStream(string name)
    {
        using var doc = JsonDocument.Parse(Golden(name));
        var lines = doc.RootElement.EnumerateArray().Select(f => "data:" + JsonSerializer.Serialize(f)).ToList();
        lines.Add("data:[DONE]");
        return FakePlexon.Stream([.. lines]);
    }

    /// <summary>
    /// The events of a turn one per line, the way a reader checks them: a step with its sentence,
    /// results with how many, a cite with its number and "+source" when it brings its source.
    /// </summary>
    public static string Trace(IEnumerable<Event> evs) =>
        string.Join("\n", evs.Select(ev => ev.Type switch
        {
            "step" => "step:" + ev.Text,
            "results" => "results:" + (ev.Sources?.Count ?? 0).ToString(CultureInfo.InvariantCulture),
            "cite" => "cite:" + ev.N.ToString(CultureInfo.InvariantCulture) + (ev.Source is null ? "" : "+source"),
            "error" => "error:" + ev.Text,
            "passages" => "passages:" + ev.Store + ":" + (ev.Passages?.Count ?? 0).ToString(CultureInfo.InvariantCulture),
            _ => ev.Type,
        }));

    /// <summary>Marks as Go prints them: [{239 1} {239 2}].</summary>
    public static string Marks(IReadOnlyList<Mark>? marks) =>
        "[" + string.Join(" ", (marks ?? []).Select(m => string.Create(CultureInfo.InvariantCulture, $"{{{m.At} {m.N}}}"))) + "]";

    public static string Shown(IEnumerable<Event> evs) => string.Concat(evs.Where(e => e.Type == "delta").Select(e => e.Text));
}
