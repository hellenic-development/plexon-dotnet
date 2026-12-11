using System.Text.Json;
using Plexon.Tests.Fake;
using static Plexon.Tests.ErrorTests;

namespace Plexon.Tests;

/// <summary>
/// The exchange vectors of testdata/answertool (Plan 83's contract, 8.2), Go's
/// <c>TestAnswerToolVectors</c>. The files are byte-identical copies of the Go library's: a neutral
/// picture of the request, the server's replies as bodies, the request bodies the library must send,
/// and what the caller gets back.
/// </summary>
public class AnswerToolVectorTests
{
    private const string Route = "POST /api/v1/chat";

    private static readonly string VectorDir = Path.Combine(AppContext.BaseDirectory, "testdata", "answertool");

    private static readonly Dictionary<string, JsonElement> Files = [];

    private static JsonElement ReadFile(string path)
    {
        lock (Files)
        {
            if (!Files.TryGetValue(path, out var root))
            {
                using var doc = JsonDocument.Parse(File.ReadAllBytes(path), new JsonDocumentOptions { MaxDepth = 1024 });
                root = doc.RootElement.Clone();
                Files[path] = root;
            }
            return root;
        }
    }

    private static IEnumerable<(string File, JsonElement Vector)> AllVectors()
    {
        var files = Directory.GetFiles(VectorDir, "*.json");
        Array.Sort(files, StringComparer.Ordinal);
        Assert.NotEmpty(files);
        foreach (var file in files)
        {
            foreach (var v in ReadFile(file).EnumerateArray())
            {
                yield return (Path.GetFileName(file), v);
            }
        }
    }

    public static TheoryData<string, string> Cases()
    {
        var data = new TheoryData<string, string>();
        foreach (var (file, v) in AllVectors())
        {
            data.Add(file, v.GetProperty("name").GetString()!);
        }
        return data;
    }

    private static JsonElement Vector(string file, string name)
    {
        foreach (var v in ReadFile(Path.Combine(VectorDir, file)).EnumerateArray())
        {
            if (v.GetProperty("name").GetString() == name)
            {
                return v;
            }
        }
        throw new InvalidOperationException($"vector \"{name}\" is not in {file}");
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public Task AnswerToolVectors(string file, string name) => RunExchange(Vector(file, name));

    /// <summary>
    /// The runner compares every byte: one flipped byte in the wires of a named vector (in memory,
    /// never in the file) fails it.
    /// </summary>
    [Fact]
    public async Task AnswerToolVectors_AFlippedWireByteFails()
    {
        var v = Vector("wire.json", "a tool, tool_choice none: submit_answer");
        string[] wires = [.. v.GetProperty("wires").EnumerateArray().Select(x => x.GetString()!)];
        await RunExchange(v, wires);
        wires[0] = wires[0].Replace("\"tool_choice\":\"submit_answer\"", "\"tool_choice\":\"submit_answeR\"", StringComparison.Ordinal);
        var e = await Assert.ThrowsAnyAsync<Xunit.Sdk.XunitException>(() => RunExchange(v, wires));
        Assert.Contains("body 0:", e.Message, StringComparison.Ordinal);
    }

    /// <summary>Every file holds vectors, and every vector a name and either a refusal or wires.</summary>
    [Fact]
    public void AnswerToolVectorFiles()
    {
        var names = Directory.GetFiles(VectorDir, "*.json").Select(f => Path.GetFileName(f)).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal<string>(["loop.json", "read.json", "repair.json", "wire.json"], names);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (file, v) in AllVectors())
        {
            var n = v.GetProperty("name").GetString()!;
            Assert.True(seen.Add(file + "/" + n), $"{file}: \"{n}\" twice");
            Assert.True(v.TryGetProperty("refused", out _) || v.TryGetProperty("wires", out _), $"{file}: \"{n}\" has neither refused nor wires");
        }
    }

    // The neutral picture of a request, mapped as Go's exchangeRequest.chatRequest maps it.
    // Absent keys are the zero value.

    private static string Str(JsonElement o, string key) =>
        o.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";

    private static bool Bool(JsonElement o, string key) =>
        o.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.True;

    private static Delivery DeliveryOf(string s) => s switch
    {
        "" => Delivery.Auto,
        "tool" => Delivery.Tool,
        "format" => Delivery.Format,
        _ => throw new InvalidOperationException($"delivery \"{s}\" in a vector"),
    };

    internal static ChatRequest ChatRequestOf(JsonElement r)
    {
        var req = new ChatRequest
        {
            Model = Str(r, "model"),
            Mode = Str(r, "mode"),
            SmallPrompt = Bool(r, "small_prompt"),
            Instructions = Str(r, "instructions"),
            ToolChoice = Str(r, "tool_choice"),
        };
        if (r.TryGetProperty("messages", out var ms))
        {
            req.Messages = [.. ms.EnumerateArray().Select(m => m.Deserialize(PlexonJsonContext.Default.Message)!)];
        }
        if (r.TryGetProperty("tools", out var ts))
        {
            req.Tools = [.. ts.EnumerateArray().Select(t => new Tool { Name = Str(t, "name"), Description = Str(t, "description"), InputSchema = t.GetProperty("inputSchema").Clone() })];
        }
        if (r.TryGetProperty("web_tools", out var w) && w.ValueKind == JsonValueKind.Object)
        {
            req.WebTools = new WebTools { Search = Bool(w, "search"), ReadUrls = Bool(w, "read_urls"), Deep = Bool(w, "deep") };
        }
        if (Bool(r, "knowledge"))
        {
            req.Knowledge = new KnowledgeAsk();
        }
        if (r.TryGetProperty("max_repair_calls", out var n))
        {
            req.MaxRepairCalls = n.GetInt32();
        }
        return req;
    }

    /// <summary>The format of a vector, built by the factory (which may refuse it).</summary>
    internal static ResponseFormat? FormatOf(JsonElement r)
    {
        if (!r.TryGetProperty("format", out var f) || f.ValueKind != JsonValueKind.Object)
        {
            return null;
        }
        return ResponseFormat.JsonSchema(Str(f, "name"), f.GetProperty("schema"), strict: Bool(f, "strict"), skipCheck: Bool(f, "skip_check"), delivery: DeliveryOf(Str(f, "delivery")));
    }

    /// <summary>The core of a refusal: the text after <c>plexon: invalid response format: </c>, or after <c>plexon: </c>.</summary>
    private static string RefusalCore(Exception e)
    {
        var text = e.Message;
        if (e is ArgumentException { ParamName: { } p } && text.EndsWith($" (Parameter '{p}')", StringComparison.Ordinal))
        {
            text = text[..^$" (Parameter '{p}')".Length];
        }
        const string format = "plexon: invalid response format: ";
        if (text.StartsWith(format, StringComparison.Ordinal))
        {
            return text[format.Length..];
        }
        return text.StartsWith("plexon: ", StringComparison.Ordinal) ? text["plexon: ".Length..] : text;
    }

    /// <summary>
    /// Runs one vector against the fake: the refusal, or every body sent, in count, and what the
    /// caller got back. <paramref name="wires"/>, when given, replaces the vector's own wires.
    /// </summary>
    internal static async Task RunExchange(JsonElement v, string[]? wires = null)
    {
        using var fs = new FakeServer();
        string[] replies = v.TryGetProperty("replies", out var rs) ? [.. rs.EnumerateArray().Select(x => x.GetString()!)] : [];
        if (replies.Length == 0)
        {
            // A vector that pins the body only: any reply serves.
            replies = ["""{"success":true,"response":""}"""];
        }
        fs.On(Route, [.. replies.Select(r => FakeServer.Json(200, r))]);
        using var c = fs.NewClient(CompanyKey);
        var r = v.GetProperty("request");

        ChatResponse? resp = null;
        Exception? err = null;
        try
        {
            var req = ChatRequestOf(r);
            req.ResponseFormat = FormatOf(r);
            if (Bool(r, "stream"))
            {
                var s = await c.Account("a").ChatStreamAsync(req);
                resp = await s.CollectAsync();
            }
            else
            {
                resp = await c.Account("a").ChatAsync(req);
            }
        }
        catch (Exception e)
        {
            err = e;
        }
        var sent = fs.Requests;

        if (v.TryGetProperty("refused", out var refused))
        {
            Assert.True(err is ArgumentException, $"no refusal, want \"{refused.GetString()}\" (err {err})");
            Assert.Equal(refused.GetString(), RefusalCore(err!));
            Assert.Empty(sent);
            return;
        }

        wires ??= [.. v.GetProperty("wires").EnumerateArray().Select(x => x.GetString()!)];
        Assert.True(sent.Count == wires.Length, $"{sent.Count} requests reached the server, want {wires.Length}");
        for (var i = 0; i < wires.Length; i++)
        {
            Assert.True(sent[i].BodyText == wires[i], $"body {i}:\n got {sent[i].BodyText}\nwant {wires[i]}");
        }
        if (!v.TryGetProperty("response", out var want))
        {
            return;
        }

        var wantProblems = want.TryGetProperty("problems", out var wp)
            ? wp.EnumerateArray().Select(p => new SchemaProblem { Path = Str(p, "path"), Keyword = Str(p, "keyword"), Message = Str(p, "message") }).ToList()
            : [];
        if (wantProblems.Count == 0)
        {
            Assert.True(err is null, $"err = {err}, want none");
        }
        else
        {
            var se = Assert.IsType<PlexonSchemaMismatchException>(err);
            Assert.Equal(wantProblems, se.Problems);
            resp = se.Response;
        }
        Assert.NotNull(resp);
        Assert.Equal(Str(want, "response"), resp.Response);

        var calls = (resp.ToolCalls ?? []).Select(tc => tc.Id + " " + tc.Function.Name + " " + tc.Function.Arguments).ToList();
        var wantCalls = want.TryGetProperty("tool_calls", out var wc)
            ? wc.EnumerateArray().Select(tc => Str(tc, "id") + " " + Str(tc, "name") + " " + Str(tc, "arguments")).ToList()
            : [];
        Assert.Equal(wantCalls, calls);

        var wantMends = want.TryGetProperty("mends", out var wm)
            ? "[" + string.Join(",", wm.EnumerateArray().Select(m => $"{{\"kind\":\"{Str(m, "kind")}\",\"count\":{m.GetProperty("count").GetInt32()}}}")) + "]"
            : "[]";
        Assert.Equal(wantMends, SchemaMendTests.MendsJson(resp.Mends));

        var wantRepairs = want.TryGetProperty("repairs", out var wr) ? wr.GetInt32() : 0;
        Assert.Equal(wantRepairs, resp.Repairs.Count);

        // Absent means false (the contract's B7).
        Assert.True(Bool(want, "format_held") == resp.FormatHeld, $"FormatHeld = {resp.FormatHeld}, want {Bool(want, "format_held")}");

        Assert.Equal(Str(want, "message"), PlexonJson.ToText(resp.ToMessage(), PlexonJsonContext.Default.Message));
    }
}
