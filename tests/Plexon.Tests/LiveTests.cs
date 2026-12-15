using System.Runtime.ExceptionServices;
using System.Text;
using System.Text.Json;
using Xunit.Abstractions;
using Xunit.Sdk;

namespace Plexon.Tests;

/// <summary>
/// A test that calls a real server and spends real credits. It is skipped unless
/// <c>PLEXON_BASE_URL</c> and <c>PLEXON_COMPANY_KEY</c> are both set, and, when it names a switch,
/// unless that variable is set too.
/// </summary>
public sealed class LiveFactAttribute : FactAttribute
{
    public LiveFactAttribute(string? needs = null)
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("PLEXON_BASE_URL"))
            || string.IsNullOrEmpty(Environment.GetEnvironmentVariable("PLEXON_COMPANY_KEY")))
        {
            Skip = "set PLEXON_BASE_URL and PLEXON_COMPANY_KEY to run the live tests";
        }
        else if (needs is not null && string.IsNullOrEmpty(Environment.GetEnvironmentVariable(needs)))
        {
            Skip = $"set {needs}=1 to run this live test";
        }
    }
}

/// <summary>Runs a class's tests in the order of their names, as Go runs a file's tests in order.</summary>
public sealed class ByNameOrderer : ITestCaseOrderer
{
    public IEnumerable<TTestCase> OrderTestCases<TTestCase>(IEnumerable<TTestCase> testCases)
        where TTestCase : ITestCase =>
        testCases.OrderBy(t => t.TestMethod.Method.Name, StringComparer.Ordinal);
}

/// <summary>
/// Go's live_test.go. The tests call a real server and spend real credits. They are skipped unless
/// <c>PLEXON_BASE_URL</c> and <c>PLEXON_COMPANY_KEY</c> are set.
/// <code>
/// PLEXON_LIVE_MEDIA=1       also makes one picture, one clip and one song
/// PLEXON_LIVE_WEB=1         also runs four web tool turns (a search, a read, one without, one refused),
///                           and one call of each hosted web tool (0.24 credits for the two)
/// PLEXON_LIVE_MONEY=1       also moves one dollar to the pool and one to an account, and changes
///                           the desktop access settings and puts each back as it found it
/// PLEXON_LIVE_GROUP         a user group's id or slug, to send as X-Plexon-Group; with
///                           PLEXON_LIVE_MONEY its desktop amount is changed and put back too
/// PLEXON_LIVE_STRUCTURED=1  also runs one turn with a response_format and one with
///                           tool_choice none (a server that does not serve them fails both),
///                           and one report turn with a larger schema that logs whether the
///                           answer matched and, when it did not, sends one repair request
///                           (one or two charged calls; it never fails on a mismatch),
///                           and one repair turn: an answer to schema A is checked against
///                           schema B, which adds a required member, and the repair request is
///                           sent (two charged calls; a second answer that misses B is reported,
///                           not failed)
/// PLEXON_LIVE_KNOWLEDGE=1   also makes one knowledge store of its own, uploads to it (free),
///                           makes three served calls of the two knowledge tools (0.3 credits),
///                           one chat call with knowledge naming that store (the model's cost
///                           plus 0.1 credit) and deletes the store; it never touches a store it
///                           did not make
/// PLEXON_LIVE_HANDLE        the account the knowledge tool calls are made for,
///                           plexon-dotnet-live when unset (one fixed handle, so only the first
///                           run makes an account)
/// </code>
/// A test that moves money or makes media is skipped by its attribute unless its own switch is
/// set, and checks the switch again as its first line. The key is read from the environment and
/// never printed. Go's <c>t.Errorf</c> is <see cref="Errorf"/> here: the test goes on and fails at
/// its end; an <c>Assert</c> is Go's <c>t.Fatal</c>.
/// </summary>
[TestCaseOrderer("Plexon.Tests.ByNameOrderer", "Plexon.Tests")]
public class LiveTests(ITestOutputHelper output)
{
    /// <summary>One account for the whole run, so the run makes one account.</summary>
    private static readonly string Handle = $"plexon-dotnet-live-{DateTimeOffset.UtcNow.ToUnixTimeSeconds()}";

    private const string Question = "What is the latest stable release of Go, and when was it released? Name your source.";

    private readonly List<string> _errors = [];

    private static JsonElement Weather => Json("""{"type":"object","properties":{"city":{"type":"string"}},"required":["city"]}""");

    private static JsonElement Json(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }

    private static PlexonClient Client() =>
        new(Environment.GetEnvironmentVariable("PLEXON_COMPANY_KEY") ?? "", new PlexonClientOptions
        {
            BaseUrl = Environment.GetEnvironmentVariable("PLEXON_BASE_URL"),
            UserAgent = "plexon-dotnet-live-test",
        });

    private static Account LiveAccount(PlexonClient c)
    {
        var group = Environment.GetEnvironmentVariable("PLEXON_LIVE_GROUP");
        return c.Account(Handle, new AccountOptions { Group = string.IsNullOrEmpty(group) ? null : group, Customer = "live+test" });
    }

    private static CancellationToken Within(TimeSpan d) => new CancellationTokenSource(d).Token;

    /// <summary>
    /// The second lock on a test that spends money or makes media: the attribute already skips it
    /// without its switch, and this throws before anything is sent if that ever stops being so.
    /// </summary>
    private static void Require(string variable)
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable(variable)))
        {
            throw new InvalidOperationException($"{variable} is not set: this test must not run");
        }
    }

    /// <summary>Go's <c>t.Errorf</c>: notes a failure and lets the test go on.</summary>
    private void Errorf(string message)
    {
        _errors.Add(message);
        output.WriteLine("ERROR: " + message);
    }

    /// <summary>Fails the test with every failure <see cref="Errorf"/> noted.</summary>
    private void NoErrors() => Assert.True(_errors.Count == 0, string.Join("\n", _errors));

    private static ChatRequest Bakery(IReadOnlyList<Message> messages) => new()
    {
        Messages = messages,
        Model = Model.Default,
        Persona = "You are the help desk of Acme Bakery. Answer in one short sentence.",
        Instructions = "Acme Bakery opens at 7:00, Monday to Saturday.",
        SmallPrompt = true,
    };

    private static ChatRequest Plain(string text) => new() { Messages = [Message.UserText(text)], Model = Model.Default, SmallPrompt = true };

    [LiveFact]
    public async Task Live01_UnknownHandleIsNotCreatedByARead()
    {
        using var c = Client();
        var e = await Assert.ThrowsAsync<PlexonException>(() => c.Account(Handle + "-never").GetBalanceAsync(Within(TimeSpan.FromMinutes(1))));
        Assert.Equal(ErrorKey.AccountNotFound, e.Key);
    }

    [LiveFact]
    public async Task Live02_ChatTwoTurns()
    {
        using var c = Client();
        var acct = LiveAccount(c);
        var ct = Within(TimeSpan.FromMinutes(3));
        var conv = new Conversation();

        conv.Add(Message.UserText("When do you open? Answer with the time only."));
        var first = await acct.ChatAsync(Bakery(conv.GetMessages()), ct);
        output.WriteLine($"turn 1: \"{first.Response}\" usage={first.Usage} metered={first.Metered} marketplaces={string.Join(",", first.Marketplaces ?? [])}");
        Assert.Contains("7", first.Response);
        Assert.DoesNotContain("<final>", first.Response);
        Assert.True(first.Metered is { CostMicrocredits: > 0 } && first.Usage is { TotalTokens: > 0 }, "no charge or usage on the answer");
        conv.Add(first.ToMessage());

        conv.Add(Message.UserText("Repeat the time you just told me, digits only."));
        await using var stream = await acct.ChatStreamAsync(Bakery(conv.GetMessages()), ct);
        var pieces = 0;
        await foreach (var ev in stream.WithCancellation(ct))
        {
            if (ev.Type == ChatEventType.Content)
            {
                pieces++;
            }
        }
        var second = stream.GetResponse();
        output.WriteLine($"turn 2: \"{second.Response}\" in {pieces} pieces, usage={second.Usage} metered={second.Metered}");
        Assert.True(pieces > 0 && second.Response.Contains('7'), $"the streamed reply did not use the history: \"{second.Response}\"");
        Assert.True(second.Metered is not null && second.Usage is not null, "no charge or usage on the stream");
    }

    [LiveFact]
    public async Task Live03_BalanceAndVoices()
    {
        using var c = Client();
        var acct = LiveAccount(c);
        var ct = Within(TimeSpan.FromMinutes(1));
        var bal = await acct.GetBalanceAsync(ct);
        output.WriteLine($"balance: {bal}");
        if (bal.Plan != "payg" || bal.Available.Credits <= 0)
        {
            Errorf($"balance = {bal}");
        }
        var voices = await acct.GetVoicesAsync(ct);
        if (voices.Count == 0)
        {
            Errorf("no voices");
        }
        NoErrors();
    }

    [LiveFact]
    public async Task Live04_OwnToolRoundTrip()
    {
        using var c = Client();
        var acct = LiveAccount(c);
        var ct = Within(TimeSpan.FromMinutes(3));
        var tool = new Tool { Name = "get_weather", Description = "The current weather in a city.", InputSchema = Weather };
        var conv = new Conversation();
        conv.Add(Message.UserText("What is the weather in Athens right now?"));
        var req = new ChatRequest { Messages = conv.GetMessages(), Model = Model.Default, Tools = [tool], ToolChoice = ToolChoice.Required, SmallPrompt = true };

        var stream = await acct.ChatStreamAsync(req, ct);
        var first = await stream.CollectAsync(ct);
        Assert.True(first.ToolCalls is { Count: > 0 }, "the model called no tool");
        var call = first.ToolCalls![0];
        var args = call.DecodeArguments(TestJsonContext.Default.WeatherArgs);
        Assert.Contains("athens", (args?.City ?? "").ToLowerInvariant());
        conv.Add(first.ToMessage(), Message.ToolResult(call, """{"temperature_c": 18, "sky": "clear"}"""));

        req.Messages = conv.GetMessages();
        req.ToolChoice = null;
        var second = await acct.ChatAsync(req, ct);
        output.WriteLine($"after the tool: \"{second.Response}\"");
        Assert.Contains("18", second.Response);
    }

    [LiveFact]
    public async Task Live05_HostedTools()
    {
        using var c = Client();
        var acct = LiveAccount(c);
        var ct = Within(TimeSpan.FromMinutes(2));
        var tools = await acct.GetHostedToolsAsync(ct);
        if (tools.Count == 0)
        {
            output.WriteLine("the server offers no hosted tools");
            return;
        }
        foreach (var t in tools)
        {
            output.WriteLine($"hosted tool {t.Name}");
        }

        var unknown = await Assert.ThrowsAsync<PlexonException>(() => acct.CallHostedToolAsync("no_such_tool_" + Handle, null, ct));
        Assert.NotEqual(0, unknown.RpcCode);
    }

    [LiveFact]
    public async Task Live06_SpeechThenTranscribe()
    {
        using var c = Client();
        var acct = LiveAccount(c);
        var ct = Within(TimeSpan.FromMinutes(4));
        var sp = await acct.SpeakAsync(new SpeechRequest { Text = "Your order has shipped. It should arrive on Thursday." }, ct);
        output.WriteLine($"speech: {sp.Audio.Length} bytes of {sp.Format}, voice {sp.Voice}, {sp.Characters} characters, metered={sp.Metered}");
        Assert.True(sp.Audio.Length >= 1000 && sp.Format == "mp3" && sp.Metered is not null, $"speech: {sp.Audio.Length} bytes of {sp.Format}, metered {sp.Metered}");

        await using (var stream = await acct.SpeakStreamAsync(new SpeechRequest { Text = "Thank you.", Format = "pcm" }, ct))
        {
            var pcm = 0;
            SpeechUsage? usage = null;
            await foreach (var ev in stream.WithCancellation(ct))
            {
                if (ev.Audio is { } slice)
                {
                    if (slice.Data.Length % 2 != 0)
                    {
                        Errorf($"slice {slice.Seq} holds half a sample");
                    }
                    pcm += slice.Data.Length;
                }
                if (ev.Usage is not null)
                {
                    usage = ev.Usage;
                }
            }
            if (pcm == 0 || usage is null)
            {
                Errorf($"streamed speech: {pcm} bytes, usage {usage}");
            }
        }

        using var recording = new MemoryStream(sp.Audio);
        var tr = await acct.TranscribeAsync(new TranscribeRequest { File = recording, Filename = "order.mp3", Language = "en" }, ct);
        output.WriteLine($"transcript: \"{tr.Text}\", {tr.Duration}, metered={tr.Metered}");
        if (!tr.Text.Contains("thursday", StringComparison.OrdinalIgnoreCase) || tr.Duration <= TimeSpan.Zero)
        {
            Errorf($"transcript = {tr}");
        }
        NoErrors();
    }

    [LiveFact]
    public async Task Live07_CompanyAndHistories()
    {
        using var c = Client();
        var ct = Within(TimeSpan.FromMinutes(2));
        var co = await c.GetCompanyAsync(ct);
        output.WriteLine($"company: reserve {co.Balance.Usd}, pool {co.Pool.Usd}, users {co.Users}, auto top up {co.AutoTopUp}");
        if (co.CompanyId == "" || co.Enabled != true || co.CreditsPerUsd != 100)
        {
            Errorf($"company = {co}");
        }

        AccountInfo info;
        try
        {
            info = await c.FindAccountAsync(Handle, ct);
        }
        catch (PlexonException e)
        {
            throw new XunitException($"the account the chat created was not found: {e.Summary}");
        }
        if (info.Handle != Handle || info.Id == "")
        {
            Errorf($"account = {info}");
        }

        var debits = 0;
        await foreach (var m in c.GetAccountHistoryAsync(info.Id, new HistoryQuery { Limit = 2 }, ct))
        {
            if (m.Kind == "debit")
            {
                debits++;
                if (m.Customer != "live+test")
                {
                    Errorf($"the customer id was not recorded: {m}");
                }
            }
        }
        if (debits < 2)
        {
            Errorf($"{debits} debits in the history of an account that made several calls");
        }

        var n = 0;
        await foreach (var e in c.GetPoolUsageAsync(new PoolUsageQuery { Customer = "live+test", From = DateTimeOffset.UtcNow.AddHours(-1) }, ct))
        {
            if (e.Customer != "live+test")
            {
                Errorf($"pool usage entry = {e}");
            }
            n++;
        }
        output.WriteLine($"{n} pool usage rows for this customer id");

        foreach (var e in await c.GetLedgerPageAsync(5, 0, ct))
        {
            output.WriteLine($"ledger {e.Id} {e.Kind} {e.Amount.Usd} by {e.Actor} \"{e.Note}\"");
        }

        var seen = false;
        await foreach (var u in c.GetAccountsAsync(new AccountsQuery { Search = "plexon-dotnet-live", Limit = 2 }, ct))
        {
            seen = seen || u.Handle == Handle;
        }
        if (!seen)
        {
            Errorf("the listing did not hold the live account");
        }
        NoErrors();
    }

    [LiveFact("PLEXON_LIVE_MONEY")]
    public async Task Live08_Money()
    {
        Require("PLEXON_LIVE_MONEY");
        using var c = Client();
        var ct = Within(TimeSpan.FromMinutes(2));
        var before = await c.GetCompanyAsync(ct);
        var key = "plexon-dotnet-live-pool-" + Handle;
        var first = await c.TopUpPoolAsync(Usd.Dollars(1), new MoveOptions { Note = "plexon-dotnet live test", IdempotencyKey = key }, ct);
        if (first.Replayed || first.Pool.Microcredits != before.Pool.Microcredits + 100_000_000 && first.Pool.Credits < before.Pool.Credits + 99)
        {
            Errorf($"pool before {before.Pool} after {first.Pool}");
        }
        try
        {
            var again = await c.TopUpPoolAsync(Usd.Dollars(1), new MoveOptions { Note = "plexon-dotnet live test", IdempotencyKey = key }, ct);
            if (!again.Replayed)
            {
                Errorf($"the same key moved money twice: {again}");
            }
        }
        catch (PlexonException e)
        {
            Errorf($"the same key failed: {e.Summary}");
        }
        catch (Exception e)
        {
            Errorf($"the same key failed: {e.GetType().Name}: {e.Message}");
        }
        try
        {
            await c.TopUpPoolAsync(Usd.Dollars(2), new MoveOptions { IdempotencyKey = key }, ct);
            Errorf("a reused key for another move went through");
        }
        catch (PlexonException e) when (e.Key == ErrorKey.IdempotencyKeyReused)
        {
        }
        catch (PlexonException e)
        {
            Errorf($"a reused key for another move: {e.Summary}");
        }
        catch (Exception e)
        {
            Errorf($"a reused key for another move: {e.GetType().Name}: {e.Message}");
        }

        var info = await c.FindAccountAsync(Handle, ct);
        var top = await c.TopUpAccountAsync(info.Id, Usd.FromCents(100), new MoveOptions { Note = "plexon-dotnet live test" }, ct);
        if (top.Balance is not { Credits: >= 99 })
        {
            Errorf($"top up = {top}");
        }

        var issued = await c.CreateUserKeyAsync(info.Id, "plexon-dotnet live test", ct);
        // Whatever stops what follows (a transport error, an answer that does not decode), the
        // revoke in the finally runs under its own minute, so the issued key is never left live.
        try
        {
            using var user = new PlexonClient(issued.Token, new PlexonClientOptions { BaseUrl = Environment.GetEnvironmentVariable("PLEXON_BASE_URL") });
            try
            {
                var rows = await user.Self().GetHistoryPageAsync(new HistoryQuery { Limit = 5 }, ct);
                if (rows.Items.Count == 0)
                {
                    Errorf("the account's own ledger: 0 rows");
                }
            }
            catch (PlexonException e)
            {
                Errorf($"the account's own ledger: {e.Summary}");
            }
            try
            {
                var bal = await user.Self().GetBalanceAsync(ct);
                if (bal.Purchased.Credits < 99)
                {
                    Errorf($"the account's own balance: {bal}");
                }
            }
            catch (PlexonException e)
            {
                Errorf($"the account's own balance: {e.Summary}");
            }
        }
        finally
        {
            await c.RevokeUserKeyAsync(info.Id, issued.Id, Within(TimeSpan.FromMinutes(1)));
        }
        try
        {
            var keys = await c.GetUserKeysAsync(info.Id, ct);
            if (keys.Count == 0 || keys[0].RevokedAt is null)
            {
                Errorf($"keys after the revoke: {string.Join(", ", keys)}");
            }
        }
        catch (PlexonException e)
        {
            Errorf($"keys after the revoke: {e.Summary}");
        }
        catch (Exception e)
        {
            Errorf($"keys after the revoke: {e.GetType().Name}: {e.Message}");
        }
        try
        {
            await c.TopUpPoolAsync(Usd.Dollars(10_000_000), cancellationToken: ct);
            Errorf("a move above the limit went through");
        }
        catch (PlexonException)
        {
        }
        catch (Exception e)
        {
            Errorf($"a move above the limit: {e.GetType().Name}: {e.Message}");
        }
        NoErrors();
    }

    [LiveFact("PLEXON_LIVE_MEDIA")]
    public async Task Live09_Media()
    {
        Require("PLEXON_LIVE_MEDIA");
        using var c = Client();
        var acct = LiveAccount(c);

        // Go runs these as three subtests: a failure in one does not stop the next.
        async Task Run(string name, Func<Task> body)
        {
            try
            {
                await body();
            }
            catch (Exception e)
            {
                Errorf($"{name}: {e.Message}");
            }
        }

        await Run("image", async () =>
        {
            var ct = Within(TimeSpan.FromMinutes(5));
            var img = await acct.ImageAsync(new ImageRequest { Prompt = "A loaf of sourdough on a wooden table, watercolour", AspectRatio = "1:1" }, ct);
            var buf = new MemoryStream();
            long n = 0;
            Exception? err = null;
            try
            {
                n = await Media.DownloadAsync(img.Url, buf, ct);
            }
            catch (HttpRequestException e)
            {
                err = e;
            }
            output.WriteLine($"image: {img.Size}, {n} bytes, metered={img.Metered}");
            if (err is not null || n < 1000 || img.Metered is null)
            {
                Errorf($"download: {n} bytes, {err?.Message}");
            }
        });
        await Run("music", async () =>
        {
            var ct = Within(TimeSpan.FromMinutes(10));
            var song = await acct.MusicAsync(new MusicRequest { Style = "A short, calm piano jingle for a bakery", Instrumental = true, Audio = new AudioOptions { Format = "wav" } }, ct);
            output.WriteLine($"song: {song.Audio.Length} bytes, {song.Duration}, metered={song.Metered}");
            if (song.Audio.Length != song.SizeBytes || song.Audio.Length < 4 || Encoding.ASCII.GetString(song.Audio, 0, 4) != "RIFF")
            {
                Errorf($"song audio: {song.Audio.Length} bytes, size_bytes {song.SizeBytes}");
            }
        });
        await Run("video", async () =>
        {
            var ct = Within(TimeSpan.FromMinutes(15));
            await using var stream = await acct.VideoStreamAsync(new VideoRequest { Prompt = "Steam rising from a fresh loaf of bread", Duration = 4 }, ct);
            Video? done = null;
            var progress = 0;
            await foreach (var ev in stream.WithCancellation(ct))
            {
                if (ev.Progress is not null)
                {
                    progress++;
                }
                if (ev.Done is not null)
                {
                    done = ev.Done;
                }
            }
            if (done is null || done.Url == "" || progress == 0)
            {
                throw new XunitException($"clip = {done} after {progress} progress events");
            }
            output.WriteLine($"clip: {done.Url[..Math.Min(40, done.Url.Length)]} metered={done.Metered}");
        });
        NoErrors();
    }

    [LiveFact("PLEXON_LIVE_WEB")]
    public async Task Live10_WebTools()
    {
        using var c = Client();
        var acct = LiveAccount(c);

        // search: the model decides whether to search (7 times in 8 for this kind of question in
        // one measurement), so a turn that did not search is asked once more before it counts as
        // a failure.
        for (var attempt = 1; ; attempt++)
        {
            var ct = Within(TimeSpan.FromMinutes(3));
            var req = Plain(Question);
            req.WebTools = new WebTools { Search = true };
            await using var stream = await acct.ChatStreamAsync(req, ct);
            var steps = 0;
            await foreach (var ev in stream.WithCancellation(ct))
            {
                if (ev.Type == ChatEventType.WebTool)
                {
                    steps++;
                    output.WriteLine($"step: {ev.WebTool!.Tool} {ev.WebTool.Action} \"{ev.WebTool.Query}\" {ev.WebTool.Url}");
                }
            }
            var resp = stream.GetResponse();
            output.WriteLine($"search, attempt {attempt}: \"{resp.Response}\", {resp.Sources?.Count ?? 0} sources, {resp.Citations?.Count ?? 0} citations, web={resp.Web} metered={resp.Metered}");
            Assert.NotEqual("", resp.Response);
            Assert.True(resp.Metered is { CostMicrocredits: > 0 } && resp.Usage is { TotalTokens: > 0 }, "no charge or usage");
            Assert.True(resp.Web is { Served: true }, $"web = {resp.Web}, want served");
            if (resp.Web!.Searches == 0)
            {
                Assert.True(attempt == 1, $"two answers in a row made no search: web = {resp.Web}");
                output.WriteLine("the model answered without a search: asking once more");
                continue;
            }
            Assert.True(steps > 0 && resp.Sources is { Count: > 0 }, $"a search ran with {steps} web steps and {resp.Sources?.Count ?? 0} sources");
            break;
        }

        // read
        {
            var req = Plain("What is the main heading of the page at https://example.com? Answer with the heading only.");
            req.WebTools = new WebTools { ReadUrls = true };
            var resp = await acct.ChatAsync(req, Within(TimeSpan.FromMinutes(3)));
            output.WriteLine($"read: \"{resp.Response}\", web={resp.Web}");
            Assert.Contains("example domain", resp.Response.ToLowerInvariant());
            Assert.True(resp.Web is { Pages: >= 1 }, $"web = {resp.Web}");
        }

        // without
        {
            var resp = await acct.ChatAsync(Plain(Question), Within(TimeSpan.FromMinutes(3)));
            Assert.Null(resp.Web);
            Assert.True(resp.Sources is not { Count: > 0 }, "a turn that did not ask has sources");
        }

        // deep without search
        {
            var req = Plain(Question);
            req.WebTools = new WebTools { Deep = true };
            var e = await Assert.ThrowsAsync<PlexonException>(() => acct.ChatAsync(req, Within(TimeSpan.FromMinutes(1))));
            Assert.Equal(400, e.Status);
            Assert.Equal(ErrorKey.ValidationError, e.Key);
            output.WriteLine($"refused: {e.Message} ({e.Key})");
        }
    }

    [LiveFact("PLEXON_LIVE_WEB")]
    public async Task Live11_HostedWebTools()
    {
        using var c = Client();
        var acct = LiveAccount(c);
        var names = (await acct.GetHostedToolsAsync(Within(TimeSpan.FromMinutes(1)))).Select(t => t.Name).ToList();
        output.WriteLine($"hosted tools: {string.Join(", ", names)}");
        foreach (var want in new[] { "plexon_nutrition", "plexon_read_url", "plexon_web_search" })
        {
            Assert.Contains(want, names);
        }

        // search
        {
            var o = await acct.CallHostedToolAsync("plexon_web_search", Json("""{"query":"Go release history","count":3}"""), Within(TimeSpan.FromMinutes(1)));
            Assert.True(o.StructuredContent is { ValueKind: JsonValueKind.Object }, $"structured content is missing ({o.Text.Length} characters of text)");
            var got = o.StructuredContent!.Value;
            var results = got.TryGetProperty("results", out var r) && r.ValueKind == JsonValueKind.Array ? r.GetArrayLength() : 0;
            output.WriteLine($"search: isError {o.IsError}, {results} results");
            Assert.False(o.IsError);
            Assert.InRange(results, 1, 3);
        }

        // read: a page not read before can take up to 30 seconds.
        {
            var o = await acct.CallHostedToolAsync("plexon_read_url", Json("""{"urls":["https://go.dev/doc/devel/release"],"max_chars":2000}"""), Within(TimeSpan.FromMinutes(2)));
            Assert.True(o.StructuredContent is { ValueKind: JsonValueKind.Object }, $"structured content is missing ({o.Text.Length} characters of text)");
            Assert.False(o.IsError);
            var pages = o.StructuredContent!.Value.GetProperty("pages");
            Assert.Equal(1, pages.GetArrayLength());
            var p = pages[0];
            var text = p.TryGetProperty("text", out var t) ? t.GetString() ?? "" : "";
            var truncated = p.TryGetProperty("truncated", out var tr) && tr.ValueKind == JsonValueKind.True;
            var error = p.TryGetProperty("error", out var er) ? er.GetString() ?? "" : "";
            output.WriteLine($"read: {text.Length} characters, truncated {truncated}, error \"{error}\"");
            Assert.True(text.Length > 0 && truncated && error.Length == 0, $"the page came back with {text.Length} characters, truncated {truncated}, error \"{error}\"");
        }
    }

    /// <summary>
    /// The dollars an amount was set with, and false when its microcredits are not a whole number
    /// of cents (it could not be put back exactly).
    /// </summary>
    private static (Usd Usd, bool Ok) LiveUsd(Amount? a, long ucPerCent)
    {
        if (a is null)
        {
            return (default, true);
        }
        if (ucPerCent <= 0 || a.Microcredits % ucPerCent != 0)
        {
            return (default, false);
        }
        return (Usd.FromCents(a.Microcredits / ucPerCent), true);
    }

    private static bool SameAmount(Amount? a, Amount? b) =>
        a is null && b is null || a is not null && b is not null && a.Microcredits == b.Microcredits;

    /// <summary>The change that names the switch, the share and the company's own amount as <paramref name="before"/> holds them.</summary>
    private static DesktopChange DesktopAsFound(DesktopAccess before, Usd share, Usd member)
    {
        var change = new DesktopChange().Enabled(before.Enabled);
        change = before.MonthlyShare is null ? change.NoMonthlyShare() : change.MonthlyShare(share);
        return before.MemberAmount is null ? change.NoMemberAmount() : change.MemberAmount(member);
    }

    /// <summary>Whether <paramref name="a"/> holds the switch and the two amounts of <paramref name="b"/>.</summary>
    private static bool SameDesktop(DesktopAccess a, DesktopAccess b) =>
        a.Enabled == b.Enabled && SameAmount(a.MonthlyShare, b.MonthlyShare) && SameAmount(a.MemberAmount, b.MemberAmount);

    /// <summary>Runs <paramref name="attempt"/> up to three times and answers the last failure, or null.</summary>
    private static async Task<Exception?> LiveTry(Func<Task> attempt)
    {
        Exception? last = null;
        for (var i = 0; i < 3; i++)
        {
            try
            {
                await attempt();
                return null;
            }
            catch (Exception e)
            {
                last = e;
            }
        }
        return last;
    }

    /// <summary>
    /// Go's TestLive12DesktopAccess. It reads every desktop access route. It changes the settings
    /// only when the company's switch is off: then it changes every setting and puts each back as
    /// it found it, in a <c>finally</c> that also runs when the test fails. When the switch is on it
    /// skips the write half, because a reply already in flight for one of the company's people would
    /// be charged to their own credits while the switch is off, and other server instances keep the
    /// cached "off" for up to 30 seconds after the restore. It then sends one change that names the
    /// values the server already holds and keeps every read, both pool usage filters, the members
    /// page, the unknown group and the refused amount. A run that is interrupted puts nothing back:
    /// with the switch off it can leave the amounts emptied or set to the test's own figures, never
    /// the switch on without a share of 0.
    /// </summary>
    [LiveFact("PLEXON_LIVE_MONEY")]
    public async Task Live12_DesktopAccess()
    {
        Require("PLEXON_LIVE_MONEY");
        using var c = Client();
        var ct = Within(TimeSpan.FromMinutes(2));
        var co = await c.GetCompanyAsync(ct);
        var before = await c.GetDesktopAccessAsync(ct);
        output.WriteLine($"desktop access before: on {before.Enabled}, share {before.MonthlyShare}, member amount {before.MemberAmount}, {before.Groups.Count} groups");
        var ucPerCent = co.CreditsPerUsd * 10_000;
        var (share, okShare) = LiveUsd(before.MonthlyShare, ucPerCent);
        var (member, okMember) = LiveUsd(before.MemberAmount, ucPerCent);
        Assert.True(okShare && okMember, $"an amount is not a whole number of cents and could not be put back: {before.MonthlyShare} {before.MemberAmount}");
        DesktopGroup? group = null;
        Usd groupAmount = default;
        var g = Environment.GetEnvironmentVariable("PLEXON_LIVE_GROUP");
        if (!string.IsNullOrEmpty(g))
        {
            foreach (var each in before.Groups)
            {
                if (each.GroupId == g || each.Slug == g)
                {
                    group = each;
                }
            }
            Assert.True(group is not null, $"PLEXON_LIVE_GROUP \"{g}\" is none of the company's groups");
            bool ok;
            (groupAmount, ok) = LiveUsd(group!.Amount, ucPerCent);
            Assert.True(ok, $"the group's amount is not a whole number of cents: {group.Amount}");
        }

        // Go registers its cleanup only on the write half; so is this one.
        var restore = !before.Enabled;
        Exception? failed = null;
        try
        {
            if (before.Enabled)
            {
                output.WriteLine("the company's switch is on: the write half is skipped (a reply in flight would be charged to a person's own credits, and other server instances would keep a cached off); one change names the values the server already holds");
                var same = await c.SetDesktopAccessAsync(DesktopAsFound(before, share, member), ct);
                if (!SameDesktop(same, before))
                {
                    Errorf($"a change that names the values held moved them: on {same.Enabled} share {same.MonthlyShare} member amount {same.MemberAmount}");
                }
            }
            else
            {
                // The switch off, the share at 0, the company amount at 1.23 dollars. What follows
                // turns the switch on, which is safe only with this answer seen: a failure here
                // ends the test.
                var off = await c.SetDesktopAccessAsync(new DesktopChange().Enabled(false).MonthlyShare(Usd.FromCents(0)).MemberAmount(Usd.FromCents(123)), ct);
                Assert.True(!off.Enabled && off.MonthlyShare is { Microcredits: 0 } && off.MemberAmount is not null && off.MemberAmount.Microcredits == 123 * ucPerCent,
                    $"after the first change: {off}");
                // The switch on alone: the share of 0 still lets nobody draw, and the amounts are
                // not changed.
                var on = await c.SetDesktopAccessAsync(new DesktopChange().Enabled(true), ct);
                if (!on.Enabled || !SameAmount(on.MonthlyShare, off.MonthlyShare) || !SameAmount(on.MemberAmount, off.MemberAmount))
                {
                    Errorf($"turning the switch on changed more: {on}");
                }
                // Off again, with both amounts emptied.
                await c.SetDesktopAccessAsync(new DesktopChange().Enabled(false).NoMonthlyShare().NoMemberAmount(), ct);
                var read = await c.GetDesktopAccessAsync(ct);
                if (read.Enabled || read.MonthlyShare is not null || read.MemberAmount is not null || read.ShareLeft is not null)
                {
                    Errorf($"read back: {read}");
                }
                if (group is not null)
                {
                    try
                    {
                        var set = await c.SetGroupAmountAsync(group.GroupId, Usd.FromCents(456), ct);
                        if (set.Amount is null || set.Amount.Microcredits != 456 * ucPerCent)
                        {
                            Errorf($"group amount set: {set}");
                        }
                    }
                    catch (PlexonException e)
                    {
                        Errorf($"group amount set: {e.Summary}");
                    }
                    try
                    {
                        var cleared = await c.ClearGroupAmountAsync(group.GroupId, ct);
                        if (cleared.Amount is not null)
                        {
                            Errorf($"group amount emptied: {cleared}");
                        }
                    }
                    catch (PlexonException e)
                    {
                        Errorf($"group amount emptied: {e.Summary}");
                    }
                }
            }

            // The server checks every field before it writes any, so a refused amount changes
            // nothing, with the switch on or off.
            try
            {
                await c.SetDesktopAccessAsync(new DesktopChange().MonthlyShare(Usd.Dollars(1_000_001)), ct);
                Errorf("a share above the ceiling went through");
            }
            catch (PlexonException e) when (e.Key == ErrorKey.InvalidAmount)
            {
            }
            catch (PlexonException e)
            {
                Errorf($"a share above the ceiling: {e.Summary}");
            }
            try
            {
                await c.SetGroupAmountAsync("00000000-0000-4000-8000-000000000000", Usd.Dollars(1), ct);
                Errorf("a group nobody has took an amount");
            }
            catch (PlexonException e) when (e.Key == ErrorKey.GroupNotFound)
            {
            }
            catch (PlexonException e)
            {
                Errorf($"a group nobody has: {e.Summary}");
            }

            var members = await c.GetDesktopMembersPageAsync(new DesktopMembersQuery { Limit = 5 }, ct);
            output.WriteLine($"{members.Items.Count} of {members.Total} members");
            if (members.Total < members.Items.Count)
            {
                Errorf($"total {members.Total} under the page's {members.Items.Count}");
            }
            foreach (var m in members.Items)
            {
                if (!before.Enabled && m.Left.Microcredits != 0)
                {
                    Errorf($"with the switch off {m.UserId} may still draw {m.Left}");
                }
            }

            foreach (var (use, want) in new[] { (PoolUse.Desktop, true), (PoolUse.Software, false) })
            {
                var rows = await c.GetPoolUsagePageAsync(new PoolUsageQuery { Limit = 20, Use = use }, ct);
                output.WriteLine($"{rows.Items.Count} pool usage rows for {use}");
                foreach (var r in rows.Items)
                {
                    if (r.Desktop != want)
                    {
                        Errorf($"a {use} row: {r}");
                    }
                }
            }
            await c.GetPoolUsagePageAsync(new PoolUsageQuery { Limit = 1 }, ct);
        }
        catch (Exception e)
        {
            failed = e;
        }
        if (restore)
        {
            var leftBehind = await PutDesktopBackAsync(c, before, share, member, group, groupAmount);
            // A failure of the body ends the test before NoErrors, so what the put-back left
            // behind goes into the failure the test reports, not only into the output.
            if (failed is not null && leftBehind.Count > 0)
            {
                throw new AggregateException("the test failed, and the put-back failed too:\n" + string.Join("\n", leftBehind), failed);
            }
        }
        if (failed is not null)
        {
            ExceptionDispatchInfo.Throw(failed);
        }
        NoErrors();
    }

    /// <summary>Go's cleanup of TestLive12DesktopAccess, with its own minute. It answers the LEFT BEHIND lines it noted.</summary>
    private async Task<List<string>> PutDesktopBackAsync(PlexonClient c, DesktopAccess before, Usd share, Usd member, DesktopGroup? group, Usd groupAmount)
    {
        var leftBehind = new List<string>();
        var ct = Within(TimeSpan.FromMinutes(1));
        if (group is not null)
        {
            var err = await LiveTry(async () =>
            {
                var back = group.Amount is null
                    ? await c.ClearGroupAmountAsync(group.GroupId, ct)
                    : await c.SetGroupAmountAsync(group.GroupId, groupAmount, ct);
                if (!SameAmount(back.Amount, group.Amount))
                {
                    throw new InvalidOperationException($"the group's amount reads {back.Amount}");
                }
            });
            if (err is not null)
            {
                leftBehind.Add($"LEFT BEHIND: group {group.GroupId} amount, want {group.Amount} ({err.Message})");
            }
        }
        var err2 = await LiveTry(async () =>
        {
            var after = await c.SetDesktopAccessAsync(DesktopAsFound(before, share, member), ct);
            if (!SameDesktop(after, before))
            {
                throw new InvalidOperationException($"desktop access reads on {after.Enabled} share {after.MonthlyShare} member amount {after.MemberAmount}");
            }
        });
        if (err2 is not null)
        {
            leftBehind.Add($"LEFT BEHIND: desktop access, want on {before.Enabled} share {before.MonthlyShare} member amount {before.MemberAmount} ({err2.Message})");
        }
        foreach (var line in leftBehind)
        {
            Errorf(line);
        }
        return leftBehind;
    }

    [LiveFact("PLEXON_LIVE_STRUCTURED")]
    public async Task Live13_ResponseFormat()
    {
        using var c = Client();
        var acct = LiveAccount(c);
        var ct = Within(TimeSpan.FromMinutes(3));
        var schema = Json("""{"type":"object","properties":{"opens":{"type":"string"},"days":{"type":"integer"}},"required":["opens","days"],"additionalProperties":false}""");
        var req = Bakery([Message.UserText("When do you open, and how many days a week?")]);
        req.ResponseFormat = ResponseFormat.JsonSchema("opening_hours", schema);

        var stream = await acct.ChatStreamAsync(req, ct);
        // CollectAsync checks the document against the schema.
        var resp = await stream.CollectAsync(ct);
        output.WriteLine($"answer: \"{resp.Response}\" metered={resp.Metered}");
        OpeningHours? doc;
        try
        {
            doc = resp.Deserialize(TestJsonContext.Default.OpeningHours);
        }
        catch (JsonException e)
        {
            throw new XunitException($"the answer does not decode: {e.Message}\n{resp.Response}");
        }
        Assert.True(doc is not null, $"the answer is a JSON null: {resp.Response}");
        if (doc.Opens is null)
        {
            Errorf($"the document has no opens: {resp.Response}");
        }
        if (doc.Days is null)
        {
            Errorf($"the document has no days: {resp.Response}");
        }
        if (resp.Metered is null)
        {
            Errorf("no charge on the answer");
        }
        NoErrors();
    }

    /// <summary>
    /// Go's TestLive15StructuredReport. It asks for a schema with many required members, an enum and
    /// a nested list, which a model may miss on the first try. It only reports: a model's miss is not
    /// a defect of the library. On a mismatch it sends the repair request once and reports the second
    /// answer. It fails only on a transport or server error, or a missing response.
    /// </summary>
    [LiveFact("PLEXON_LIVE_STRUCTURED")]
    public async Task Live15_StructuredReport()
    {
        using var c = Client();
        var acct = LiveAccount(c);
        var ct = Within(TimeSpan.FromMinutes(5));
        // The keys in Go's order: json.Marshal writes a map's keys sorted.
        const string Line = """{"additionalProperties":false,"properties":{"name":{"type":"string"},"qty":{"minimum":1,"type":"integer"},"sku":{"type":"string"},"unit_price":{"minimum":0,"type":"number"}},"required":["sku","name","qty","unit_price"],"type":"object"}""";
        var schema = Json("""{"additionalProperties":false,"properties":{"allergens":{"items":{"type":"string"},"type":"array"},"currency":{"const":"EUR","type":"string"},"customer":{"type":"string"},"items_count":{"type":"integer"},"lines":{"items":""" + Line + ""","minItems":1,"type":"array"},"notes":{"type":["string","null"]},"order_id":{"type":"string"},"paid":{"type":"boolean"},"pickup_date":{"maxLength":10,"minLength":10,"type":"string"},"pickup_hour":{"maximum":19,"minimum":7,"type":"integer"},"status":{"enum":["received","baking","ready","collected","cancelled"],"type":"string"},"total":{"minimum":0,"type":"number"}},"required":["order_id","customer","status","pickup_date","pickup_hour","paid","total","currency","items_count","notes","allergens","lines"],"type":"object"}""");
        var req = Bakery([Message.UserText("Order 4821 for Maria: two sourdough loaves at 4.50 each and a dozen almond croissants at 1.80 each, to collect on 2026-12-05 at 9. Not paid yet. She is allergic to sesame. Summarise the order.")]);
        req.Persona = "You are the order desk of Acme Bakery.";
        req.ResponseFormat = ResponseFormat.JsonSchema("bakery_order", schema);

        var (resp, mismatch) = await ChatOrMismatch(acct, req, ct);
        Assert.True(resp is not null, "no response");
        output.WriteLine($"first answer matched: {mismatch is null}, charge {Charge(resp)} credits");
        if (mismatch is null)
        {
            return;
        }
        foreach (var p in mismatch.Problems)
        {
            output.WriteLine($"problem: {p}");
        }
        output.WriteLine($"first answer: \"{resp.Response}\"");

        var (again, mismatch2) = await ChatOrMismatch(acct, mismatch.BuildRepairRequest(req), ct);
        Assert.True(again is not null, "no response to the repair request");
        output.WriteLine($"repaired answer matched: {mismatch2 is null}, charge {Charge(again)} credits");
        foreach (var p in mismatch2?.Problems ?? [])
        {
            output.WriteLine($"problem after repair: {p}");
        }
    }

    /// <summary>
    /// Go's TestLive16RepairRequest. It proves the repair request against a real server without
    /// tricking the model: an answer that matches schema A is checked against schema B, which adds
    /// one required member, and the repair request built from that mismatch is sent. It only reports
    /// whether the second answer matches B. It fails on a transport or server error, or when the
    /// library does not call the first answer a mismatch of B.
    /// </summary>
    [LiveFact("PLEXON_LIVE_STRUCTURED")]
    public async Task Live16_RepairRequest()
    {
        using var c = Client();
        var acct = LiveAccount(c);
        var ct = Within(TimeSpan.FromMinutes(5));
        // The keys in Go's order: json.Marshal writes a map's keys sorted.
        var schemaA = Json("""{"additionalProperties":false,"properties":{"flavour":{"type":"string"},"price":{"minimum":0,"type":"number"},"product":{"type":"string"}},"required":["product","flavour","price"],"type":"object"}""");
        var schemaB = Json("""{"additionalProperties":false,"properties":{"confidence":{"maximum":100,"minimum":0,"type":"integer"},"flavour":{"type":"string"},"price":{"minimum":0,"type":"number"},"product":{"type":"string"}},"required":["product","flavour","price","confidence"],"type":"object"}""");
        ChatRequest Ask(ResponseFormat f)
        {
            var r = Bakery([Message.UserText("Which cake do you recommend today, and what does it cost?")]);
            r.ResponseFormat = f;
            return r;
        }

        var (resp, mismatch) = await ChatOrMismatch(acct, Ask(ResponseFormat.JsonSchema("cake_pick", schemaA)), ct);
        Assert.True(resp is not null, "no response");
        if (mismatch is not null)
        {
            output.WriteLine($"the first answer does not match A, so there is nothing to prove: {mismatch.Message} (charge {Charge(resp)} credits)");
            return;
        }
        output.WriteLine($"first answer, matches A: \"{resp.Response}\", charge {Charge(resp)} credits");

        var formatB = ResponseFormat.JsonSchema("cake_pick", schemaB);
        PlexonSchemaMismatchException againstB;
        try
        {
            resp.CheckFormat(formatB);
            throw new XunitException("CheckFormat against B threw nothing, want a PlexonSchemaMismatchException: the answer has no confidence");
        }
        catch (PlexonSchemaMismatchException e)
        {
            againstB = e;
        }
        foreach (var p in againstB.Problems)
        {
            output.WriteLine($"problem against B: {p}");
        }

        var repair = againstB.BuildRepairRequest(Ask(formatB));
        output.WriteLine($"repair message: \"{repair.Messages![^1].Content.Text}\"");

        var (again, mismatch2) = await ChatOrMismatch(acct, repair, ct);
        Assert.True(again is not null, "no response to the repair request");
        output.WriteLine($"second answer matches B: {mismatch2 is null}, \"{again.Response}\", charge {Charge(again)} credits");
        foreach (var p in mismatch2?.Problems ?? [])
        {
            output.WriteLine($"problem after repair: {p}");
        }
    }

    /// <summary>
    /// Sends a turn and answers its response, with the mismatch when the answer does not match its
    /// format. Any other exception (transport, server) goes up and fails the test.
    /// </summary>
    private static async Task<(ChatResponse? Resp, PlexonSchemaMismatchException? Mismatch)> ChatOrMismatch(Account acct, ChatRequest req, CancellationToken ct)
    {
        try
        {
            return (await acct.ChatAsync(req, ct), null);
        }
        catch (PlexonSchemaMismatchException e)
        {
            return (e.Response, e);
        }
    }

    private static string Charge(ChatResponse r) => r.Metered is { } m ? m.Credits.ToString("0.000000", System.Globalization.CultureInfo.InvariantCulture) : "(none)";

    [LiveFact("PLEXON_LIVE_STRUCTURED")]
    public async Task Live14_ToolChoiceNone()
    {
        using var c = Client();
        var req = Plain("What is the weather in Athens right now?");
        req.Tools = [new Tool { Name = "get_weather", Description = "The current weather in a city.", InputSchema = Weather }];
        req.ToolChoice = ToolChoice.None;
        var resp = await LiveAccount(c).ChatAsync(req, Within(TimeSpan.FromMinutes(3)));
        output.WriteLine($"answer: \"{resp.Response}\" metered={resp.Metered}");
        if (resp.ToolCalls is { Count: > 0 })
        {
            Errorf($"the model called a tool under tool_choice none: {string.Join(", ", resp.ToolCalls)}");
        }
        if (resp.Response.Trim() == "")
        {
            Errorf("no text in the answer");
        }
        NoErrors();
    }

    /// <summary>An invented kayak club's handbook, the knowledge test's markdown file.</summary>
    private const string KayakMarkdown = """
        # Harbour Kayak Club handbook

        ## Prices

        A single kayak rents for 18 euros an hour, or 60 euros for the whole day.
        A double kayak rents for 28 euros an hour. Members pay half price on weekdays.

        ## Safety rules

        Every paddler wears a buoyancy aid on the water, whatever the weather.
        Nobody paddles alone after sunset, and every boat carries a whistle.

        ## Opening hours

        The boathouse opens at 8:00 and closes at 19:00, from April to October.

        """;

    /// <summary>The same club's safety rules in Greek, which the test sends encoded as windows-1253.</summary>
    private const string KayakGreek = "Κανόνες ασφαλείας του ομίλου.\n\n" +
        "Το σωσίβιο είναι υποχρεωτικό για κάθε κωπηλάτη στο νερό.\n" +
        "Κανείς δεν κάνει κουπί μόνος του μετά τη δύση του ηλίου.\n";

    /// <summary>
    /// Encodes <paramref name="s"/> as windows-1253. It knows ASCII and the Greek block U+0391 to
    /// U+03CE, which windows-1253 holds in order from 0xC1, and throws on any other character.
    /// </summary>
    private static byte[] Windows1253(string s)
    {
        var output = new List<byte>(s.Length);
        foreach (var ch in s)
        {
            output.Add(ch switch
            {
                < (char)0x80 => (byte)ch,
                >= (char)0x0391 and <= (char)0x03CE and not (char)0x03A2 => (byte)(ch - 0x0391 + 0xC1),
                _ => throw new InvalidOperationException($"the test's windows-1253 table has no byte for '{ch}'"),
            });
        }
        return [.. output];
    }

    /// <summary>
    /// A PDF of one page with an empty content stream, which is what a page made of an image looks
    /// like to a text reader: the bytes the server's own test builder writes for one empty page.
    /// </summary>
    private static byte[] EmptyPagePdf()
    {
        var buf = new StringBuilder();
        var offsets = new List<int>();
        void Obj(string body)
        {
            offsets.Add(buf.Length);
            buf.Append(System.Globalization.CultureInfo.InvariantCulture, $"{offsets.Count} 0 obj\n{body}\nendobj\n");
        }
        buf.Append("%PDF-1.4\n");
        Obj("<< /Type /Catalog /Pages 2 0 R >>");
        Obj("<< /Type /Pages /Kids [4 0 R] /Count 1 >>");
        Obj("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>");
        Obj("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 3 0 R >> >> /Contents 5 0 R >>");
        Obj("<< /Length 0 >>\nstream\n\nendstream");
        var xref = buf.Length;
        buf.Append(System.Globalization.CultureInfo.InvariantCulture, $"xref\n0 {offsets.Count + 1}\n0000000000 65535 f \n");
        foreach (var off in offsets)
        {
            buf.Append(System.Globalization.CultureInfo.InvariantCulture, $"{off:D10} 00000 n \n");
        }
        buf.Append(System.Globalization.CultureInfo.InvariantCulture, $"trailer\n<< /Size {offsets.Count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return Encoding.ASCII.GetBytes(buf.ToString());
    }

    /// <summary>Reads the store and answers its document named <paramref name="name"/>, or null.</summary>
    private static async Task<KnowledgeDocument?> StoreDocumentAsync(PlexonClient c, string storeId, string name, CancellationToken ct)
    {
        var detail = await c.GetKnowledgeStoreAsync(storeId, ct);
        return detail.Documents.FirstOrDefault(d => d.Name == name);
    }

    /// <summary>Go's liveLoopback: whether a base URL is on this machine, one server instance whose catalog is never stale.</summary>
    private static bool IsLoopback(string? baseUrl)
    {
        if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var u))
        {
            return false;
        }
        return u.Host == "localhost" || (System.Net.IPAddress.TryParse(u.Host.Trim('[', ']'), out var ip) && System.Net.IPAddress.IsLoopback(ip));
    }

    /// <summary>
    /// Go's liveUpload: uploads <paramref name="data"/> under <paramref name="upload"/>, trying
    /// again, a few times and a few seconds apart, while the server answers knowledge_busy. Each
    /// try gets a fresh stream.
    /// </summary>
    private async Task<KnowledgeDocument> UploadAsync(PlexonClient c, string storeId, KnowledgeUpload upload, byte[] data, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await c.UploadKnowledgeDocumentAsync(storeId, upload with { File = new MemoryStream(data) }, ct);
            }
            catch (PlexonException e) when (e.Key == ErrorKey.KnowledgeBusy && attempt < 4)
            {
                output.WriteLine($"upload of {upload.FileName} try {attempt}: the server is busy, trying again in 5 seconds");
                await Task.Delay(TimeSpan.FromSeconds(5), ct);
            }
        }
    }

    /// <summary>
    /// Go's <c>t.Run</c>: runs one step and answers whether it finished. A step that throws (an
    /// <c>Assert</c>, Go's <c>t.Fatal</c>) is noted as a failure and the test goes on to the next.
    /// </summary>
    private async Task<bool> StepAsync(string name, Func<Task> step)
    {
        try
        {
            await step();
            return true;
        }
        catch (Exception e)
        {
            Errorf($"{name}: {e.GetType().Name}: {e.Message}");
            return false;
        }
    }

    /// <summary>
    /// Go's TestLive17Knowledge, with three served tool calls where Go makes six. It makes one
    /// knowledge store, fills it, calls the two knowledge tools on it, makes one chat call with
    /// <see cref="ChatRequest.Knowledge"/> naming it, and deletes it. Every write goes to that store
    /// alone: the test never changes or deletes a store it did not make. Managing the store is free;
    /// the tools step makes three served calls, 0.3 credits, and the chat step one call, the model's
    /// cost plus 0.1 credit, all charged to the account <c>PLEXON_LIVE_HANDLE</c> names (<c>plexon-dotnet-live</c> when unset: one fixed
    /// handle, so only the first run makes an account).
    /// </summary>
    [LiveFact("PLEXON_LIVE_KNOWLEDGE")]
    public async Task Live17_Knowledge()
    {
        Require("PLEXON_LIVE_KNOWLEDGE");
        using var c = Client();
        var handle = Environment.GetEnvironmentVariable("PLEXON_LIVE_HANDLE") is { Length: > 0 } h ? h : "plexon-dotnet-live";
        var acct = c.Account(handle, new AccountOptions { Customer = "live+test" });

        // now, the framework and the random part make every name of this run its own: a plain
        // dotnet test runs this test once per target framework, both runs in the same second.
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var run = $"{now}-n{Environment.Version.Major}-{Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(3)).ToLowerInvariant()}";
        var name = $"plexon-dotnet live test {run}";
        var alias = $"plexon-dotnet-live-{run}-a";
        const string mdName = "kayak-club.md", greekName = "greek.txt", scanName = "scan.pdf";

        // lastWrite is when the test last changed a store or a document. Another server instance
        // may serve a catalog loaded up to a minute before it.
        var lastWrite = DateTimeOffset.UtcNow;
        void Wrote() => lastWrite = DateTimeOffset.UtcNow;
        // Writing awaits a write and keeps its time, also when it failed: it may have committed.
        async Task<T> Writing<T>(Task<T> write)
        {
            try
            {
                return await write;
            }
            finally
            {
                Wrote();
            }
        }

        // made holds every store this test made. The finally deletes each store by its id and every
        // store whose name begins with this run's name (a create that committed but answered an
        // error left one only the name finds), also after a failure, then checks the list no longer
        // holds any.
        var made = new List<string>();
        bool Ours(KnowledgeStore s) => made.Contains(s.Id) || s.Name.StartsWith(name, StringComparison.Ordinal);
        KnowledgeStore store = null!;
        try
        {
            store = await Writing(c.CreateKnowledgeStoreAsync(name, new KnowledgeStoreChange()
                .Description("An invented kayak club's prices and safety rules, made by the plexon-dotnet live test and deleted at its end.")
                .Aliases(alias), Within(TimeSpan.FromMinutes(1))));
            made.Add(store.Id);
            output.WriteLine($"made store {store.Id}, slug {store.Slug}");

            await StepAsync("stores", async () =>
            {
                var ct = Within(TimeSpan.FromMinutes(2));
                if (store.Name != name || store.Description == "" || !store.Aliases.SequenceEqual([alias]) || store.SourceKind != KnowledgeSourceKind.Upload || store.Documents != 0)
                {
                    Errorf($"created {store}");
                }
                var list = await c.GetKnowledgeStoresAsync(ct);
                output.WriteLine($"the company has {list.Stores.Count} stores, {list.UsedBytes} of {list.CapBytes} bytes used");
                if (!list.Stores.Any(s => s.Id == store.Id))
                {
                    Errorf($"the list does not hold store {store.Id}");
                }
                if (list.CapBytes <= 0)
                {
                    Errorf($"cap_bytes = {list.CapBytes}");
                }
                var detail = await c.GetKnowledgeStoreAsync(store.Id, ct);
                if (detail.Store.Id != store.Id || detail.Documents.Count != 0)
                {
                    Errorf($"a new store's detail: {detail.Store}, {detail.Documents.Count} documents");
                }

                var again = name + " again";
                try
                {
                    var dup = await Writing(c.CreateKnowledgeStoreAsync(again, new KnowledgeStoreChange().Slug(store.Slug), ct));
                    made.Add(dup.Id);
                    Errorf($"a create with a slug in use made store {dup.Id}, want knowledge_slug_taken");
                }
                catch (PlexonException e) when (e.Key == ErrorKey.KnowledgeSlugTaken)
                {
                }
                foreach (var s in (await c.GetKnowledgeStoresAsync(ct)).Stores.Where(s => s.Name == again))
                {
                    Errorf($"the refused create made store {s.Id}");
                    if (!made.Contains(s.Id))
                    {
                        made.Add(s.Id);
                    }
                }

                var renamed = name + " renamed";
                var got = await Writing(c.RenameKnowledgeStoreAsync(store.Id, renamed, ct));
                if (got.Name != renamed || got.Slug != store.Slug)
                {
                    Errorf($"renamed {got}");
                }

                var slug = $"plexon-dotnet-live-{run}";
                string[] aliases = [$"plexon-dotnet-live-{run}-b", $"plexon-dotnet-live-{run}-c"];
                await Writing(c.UpdateKnowledgeStoreAsync(store.Id, new KnowledgeStoreChange().Slug(slug).Aliases(aliases), ct));
                detail = await c.GetKnowledgeStoreAsync(store.Id, ct);
                if (detail.Store.Slug != slug || detail.Store.Name != renamed || !detail.Store.Aliases.SequenceEqual(aliases))
                {
                    Errorf($"after the update: {detail.Store}");
                }
                var cleared = await Writing(c.UpdateKnowledgeStoreAsync(store.Id, new KnowledgeStoreChange().NoAliases(), ct));
                if (cleared.Aliases.Count != 0 || cleared.Slug != slug)
                {
                    Errorf($"after removing the aliases: {cleared}");
                }
            });

            var uploaded = await StepAsync("uploads", async () =>
            {
                var ct = Within(TimeSpan.FromMinutes(5));
                var md = new KnowledgeUpload { FileName = mdName, Path = "live" };
                var doc = await Writing(UploadAsync(c, store.Id, md, Encoding.UTF8.GetBytes(KayakMarkdown), ct));
                output.WriteLine($"markdown: {doc.Id} {doc.Status}, {doc.Passages} passages, {doc.MediaType}");
                if (doc.Status != KnowledgeDocumentStatus.Ready || doc.Passages == 0 || doc.MediaType != "text/markdown" || doc.Path != "live" || doc.Name != mdName || doc.Unchanged)
                {
                    Errorf($"the markdown upload answered {doc}");
                }
                var same = await Writing(UploadAsync(c, store.Id, md, Encoding.UTF8.GetBytes(KayakMarkdown), ct));
                if (!same.Unchanged || same.Id != doc.Id)
                {
                    Errorf($"the same bytes again answered {same}, want unchanged with id {doc.Id}");
                }

                var greek = Windows1253(KayakGreek);
                Assert.Throws<DecoderFallbackException>(() => new UTF8Encoding(false, true).GetString(greek)); // else the refusal cannot be tested
                var notUtf8 = await Assert.ThrowsAsync<PlexonKnowledgeNotUtf8Exception>(() =>
                    Writing(UploadAsync(c, store.Id, new KnowledgeUpload { FileName = greekName }, greek, ct)));
                Assert.True(notUtf8.DocumentId != "" && notUtf8.Key == ErrorKey.KnowledgeFileNotUtf8, $"windows-1253 with no encoding: {notUtf8.Summary}");
                var failed = await StoreDocumentAsync(c, store.Id, greekName, ct);
                if (failed is not { Status: KnowledgeDocumentStatus.Failed, ErrorCode: ErrorKey.KnowledgeFileNotUtf8 } || failed.Id != notUtf8.DocumentId)
                {
                    Errorf($"the refused Greek file in the store: {failed}, want failed {notUtf8.DocumentId}");
                }
                var gr = await Writing(UploadAsync(c, store.Id, new KnowledgeUpload { FileName = greekName, Encoding = "windows-1253" }, greek, ct));
                output.WriteLine($"Greek with its encoding: {gr.Id} {gr.Status}, {gr.Passages} passages, {gr.MediaType}");
                if (gr.Status != KnowledgeDocumentStatus.Ready || gr.Passages == 0)
                {
                    Errorf($"the Greek file with its encoding answered {gr}");
                }
                if (await StoreDocumentAsync(c, store.Id, greekName, ct) is not { } replaced || replaced.Status == KnowledgeDocumentStatus.Failed)
                {
                    Errorf("after the second upload the store holds no ready Greek file");
                }

                var scanned = await Assert.ThrowsAsync<PlexonKnowledgeScannedException>(() =>
                    Writing(UploadAsync(c, store.Id, new KnowledgeUpload { FileName = scanName }, EmptyPagePdf(), ct)));
                Assert.True(scanned.DocumentId != "" && scanned.Key == ErrorKey.KnowledgeFileScanned, $"a PDF with no text: {scanned.Summary}");
                if (await StoreDocumentAsync(c, store.Id, scanName, ct) is not { Status: KnowledgeDocumentStatus.Failed, ErrorCode: ErrorKey.KnowledgeFileScanned })
                {
                    Errorf("the refused PDF is not in the store as a failed document");
                }
                try
                {
                    await c.DeleteKnowledgeDocumentAsync(store.Id, scanned.DocumentId, ct);
                }
                finally
                {
                    Wrote();
                }
                if (await StoreDocumentAsync(c, store.Id, scanName, ct) is { } left)
                {
                    Errorf($"the deleted PDF is still in the store: {left}");
                }

                var zip = await Assert.ThrowsAsync<PlexonException>(() =>
                    Writing(UploadAsync(c, store.Id, new KnowledgeUpload { FileName = "notes.zip" }, Encoding.ASCII.GetBytes("PK\x03\x04 not an archive"), ct)));
                if (zip.Key != ErrorKey.KnowledgeFormatUnsupported)
                {
                    Errorf($"a zip: {zip.Summary}, want knowledge_format_unsupported");
                }
            });

            await StepAsync("not found", async () =>
            {
                var ct = Within(TimeSpan.FromMinutes(2));
                var ghost = Guid.NewGuid().ToString();
                async Task Expect(string what, string key, Func<Task> call)
                {
                    try
                    {
                        await call();
                        Errorf($"{what}: no error, want {key}");
                    }
                    catch (PlexonException e) when (e.Key == key)
                    {
                    }
                    catch (PlexonException e)
                    {
                        Errorf($"{what}: {e.Summary}, want {key}");
                    }
                }
                await Expect("read an unknown store", ErrorKey.KnowledgeStoreNotFound, () => c.GetKnowledgeStoreAsync(ghost, ct));
                await Expect("upload to an unknown store", ErrorKey.KnowledgeStoreNotFound, () =>
                    c.UploadKnowledgeDocumentAsync(ghost, new KnowledgeUpload { File = new MemoryStream(Encoding.UTF8.GetBytes("# Nothing\n\nNo store holds this.\n")), FileName = "ghost.md" }, ct));
                await Expect("empty an unknown store", ErrorKey.KnowledgeStoreNotFound, () => c.EmptyKnowledgeStoreAsync(ghost, ct));
                await Expect("delete an unknown store", ErrorKey.KnowledgeStoreNotFound, () => c.DeleteKnowledgeStoreAsync(ghost, ct));
                await Expect("delete an unknown document", ErrorKey.KnowledgeDocumentNotFound, () => c.DeleteKnowledgeDocumentAsync(store.Id, Guid.NewGuid().ToString(), ct));
            });

            // The step returns at once when the uploads did not finish, so the finally's errors still
            // reach the failure message below.
            var toolsRan = false;
            var tools = await StepAsync("tools", async () =>
            {
                if (!uploaded)
                {
                    output.WriteLine("the knowledge tools are not called: the uploads did not finish");
                    return;
                }
                toolsRan = true;
                // Another server instance keeps a store's catalog for up to 60 seconds, and one loaded
                // before the test's last write refuses the store or lists the company without it.
                // Wait until 65 seconds after that write; a server on this machine is one instance.
                if (!IsLoopback(Environment.GetEnvironmentVariable("PLEXON_BASE_URL")))
                {
                    if (lastWrite.AddSeconds(65) - DateTimeOffset.UtcNow is { } wait && wait > TimeSpan.Zero)
                    {
                        output.WriteLine($"waiting {(int)Math.Ceiling(wait.TotalSeconds)}s for the other instances' catalogs to pass the last write");
                        await Task.Delay(wait);
                    }
                }
                else
                {
                    output.WriteLine("the server is on this machine: no catalog to wait out");
                }

                var slug = (await c.GetKnowledgeStoreAsync(store.Id, Within(TimeSpan.FromMinutes(1)))).Store.Slug;

                // Every served answer names its fee; a refusal names none and is free.
                var served = 0;
                var spent = 0L;
                void Fee(string what, KnowledgeMetered? m)
                {
                    served++;
                    if (m is not { CostMicrocredits: > 0 })
                    {
                        Errorf($"{what}: a served answer with no fee: {m}");
                        return;
                    }
                    spent += m.CostMicrocredits;
                }
                try
                {
                    // A store made seconds ago can be unknown, for up to a minute, to another
                    // instance of the server. That refusal is free: wait and ask again, at most 7
                    // times.
                    var search = new KnowledgeSearchRequest
                    {
                        Query = "How much does a single kayak cost for an hour?",
                        Queries = ["σωσίβιο υποχρεωτικό"],
                        Stores = [store.Id],
                        MaxResults = 5,
                    };
                    KnowledgeSearchResult found;
                    for (var attempt = 1; ; attempt++)
                    {
                        try
                        {
                            found = await acct.KnowledgeSearchAsync(search, Within(TimeSpan.FromSeconds(90)));
                            output.WriteLine($"search answered on try {attempt}");
                            break;
                        }
                        catch (PlexonToolException e) when (attempt < 7)
                        {
                            output.WriteLine($"search try {attempt} refused, free: {e.Message}");
                            await Task.Delay(TimeSpan.FromSeconds(10));
                        }
                    }
                    Fee("search", found.Metered);
                    var docs = new List<string>();
                    for (var i = 0; i < found.Results.Count; i++)
                    {
                        var hit = found.Results[i];
                        output.WriteLine($"result {i}: {hit.Store}, {hit.Document}, [{string.Join(" > ", hit.Path)}], score {hit.Score}, match [{string.Join(", ", hit.Match)}]");
                        if (hit.Ref == "" || hit.Store != slug || hit.Document == "" || hit.Score <= 0)
                        {
                            Errorf($"result {i}: {hit}");
                        }
                        if (!docs.Contains(hit.Document))
                        {
                            docs.Add(hit.Document);
                        }
                    }
                    bool From(string doc) => docs.Any(d => d.EndsWith(doc, StringComparison.Ordinal));
                    if (!From(mdName) || !From(greekName))
                    {
                        Errorf($"the results came from [{string.Join(", ", docs)}], want both {mdName} and {greekName}");
                    }
                    Assert.True(found.Results.Count > 0, "the search found nothing");

                    var reference = found.Results[0].Ref;
                    var around = await acct.KnowledgeReadAsync(new KnowledgeReadRequest { Ref = reference, Before = 1, After = 1 }, Within(TimeSpan.FromSeconds(90)));
                    Fee("ref read", around.Metered);
                    if (around.Kind != KnowledgeReadKind.Passages || !(around.Passages ?? []).Any(p => p.Ref == reference))
                    {
                        Errorf($"the ref read is a \"{around.Kind}\" read of {around.Passages?.Count ?? 0} passages, without the ref's own");
                    }

                    // Nothing set: the library sends {} and the tool lists the company's stores.
                    var stores = await acct.KnowledgeReadAsync(new KnowledgeReadRequest(), Within(TimeSpan.FromSeconds(90)));
                    Fee("stores", stores.Metered);
                    var listed = (stores.Stores ?? []).Any(s => s.Store == slug);
                    if (stores.Kind != KnowledgeReadKind.Stores)
                    {
                        Errorf($"the stores read is a \"{stores.Kind}\" read");
                    }
                    else if (!listed && stores.Total > (stores.Stores?.Count ?? 0))
                    {
                        output.WriteLine($"the test's store is not on the first page of {stores.Total} stores");
                    }
                    else if (!listed)
                    {
                        Errorf($"the stores read does not list {slug}: {stores.Stores?.Count ?? 0} stores");
                    }
                    if (served != 3)
                    {
                        Errorf($"{served} served calls, want 3");
                    }
                }
                finally
                {
                    output.WriteLine(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{served} served calls; the answers named {spent} microcredits ({spent / 1e6:0.00} credits)"));
                }

                try
                {
                    await acct.KnowledgeSearchAsync(new KnowledgeSearchRequest { Query = "kayak", Stores = [$"plexon-dotnet-live-{run}-nobody"] }, Within(TimeSpan.FromSeconds(90)));
                    Errorf("a search of a store nobody has was served, want a PlexonToolException");
                }
                catch (PlexonToolException e)
                {
                    output.WriteLine($"unknown store, refused and free: {e.Message}");
                }
                try
                {
                    await acct.KnowledgeReadAsync(new KnowledgeReadRequest { Ref = $"kp_not_a_ref_{now}" }, Within(TimeSpan.FromSeconds(90)));
                    Errorf("a read of a ref that is not one was served, want a PlexonToolException");
                }
                catch (PlexonToolException e)
                {
                    output.WriteLine($"not a ref, refused and free: {e.Message}");
                }
            });

            // One chat call that names the store in Knowledge: the server searches it for the
            // question and hands the passages to the model. The tools step already waited out the
            // other instances' catalogs.
            if (!tools || !toolsRan)
            {
                output.WriteLine("the chat call with knowledge is not made: the tools step did not finish");
            }
            else
            {
                await StepAsync("chat with knowledge", async () =>
                {
                    var slug = (await c.GetKnowledgeStoreAsync(store.Id, Within(TimeSpan.FromMinutes(1)))).Store.Slug;
                    var resp = await acct.ChatAsync(new ChatRequest
                    {
                        Messages = [Message.UserText("How much does a single kayak cost for an hour?")],
                        Instructions = "Answer in one short sentence, from the passages you are given.",
                        SmallPrompt = true,
                        Knowledge = new KnowledgeAsk { Stores = [store.Id] },
                    }, Within(TimeSpan.FromSeconds(90)));
                    output.WriteLine($"answer: {resp.Response}");
                    var k = resp.Knowledge;
                    Assert.True(k is not null, "the answer carries no knowledge: the server did not read the field");
                    output.WriteLine($"knowledge: served {k.Served}, {k.Passages.Count} passages, {k.Chars} characters, reason \"{k.Reason}\"");
                    if (!k.Served || k.Reason is not null)
                    {
                        Errorf($"knowledge was not served: {k}");
                    }
                    if (!k.Passages.Any(p => p.Store == slug && p.Ref != "" && p.Document != ""))
                    {
                        Errorf($"no passage came from store {slug}: {k.Passages.Count} passages");
                    }
                    const long fee = 100_000; // 0.1 credit, inside the call's own charge
                    if (resp.Metered is not { } m || m.CostMicrocredits < fee)
                    {
                        Errorf($"metered = {resp.Metered}, want at least the fee of {fee} microcredits");
                    }
                });
            }

            // Last, the store is emptied: its documents go and the store stays, under the same id,
            // slug and aliases. The finally deletes it.
            await StepAsync("empty", async () =>
            {
                var ct = Within(TimeSpan.FromMinutes(2));
                var before = await c.GetKnowledgeStoreAsync(store.Id, ct);
                var removed = await Writing(c.EmptyKnowledgeStoreAsync(store.Id, ct));
                if (removed == 0 || removed != before.Documents.Count)
                {
                    Errorf($"removed {removed} of {before.Documents.Count} documents");
                }
                var after = await c.GetKnowledgeStoreAsync(store.Id, ct);
                if (after.Documents.Count != 0 || after.Store.Id != before.Store.Id || after.Store.Slug != before.Store.Slug
                    || !after.Store.Aliases.SequenceEqual(before.Store.Aliases))
                {
                    Errorf($"the store after: {after.Store} with {after.Documents.Count} documents");
                }
                var again = await Writing(c.EmptyKnowledgeStoreAsync(store.Id, ct));
                if (again != 0)
                {
                    Errorf($"a second time: removed {again}");
                }
            });
        }
        finally
        {
            var ct = Within(TimeSpan.FromMinutes(2));
            try
            {
                foreach (var s in (await c.GetKnowledgeStoresAsync(ct)).Stores.Where(s => s.Name.StartsWith(name, StringComparison.Ordinal) && !made.Contains(s.Id)))
                {
                    made.Add(s.Id);
                }
            }
            catch (Exception e)
            {
                Errorf($"list the stores before the delete: {e.Message}");
            }
            foreach (var id in made)
            {
                try
                {
                    await c.DeleteKnowledgeStoreAsync(id, ct);
                }
                catch (PlexonException e) when (e.Key == ErrorKey.KnowledgeStoreNotFound)
                {
                }
                catch (Exception e)
                {
                    Errorf($"delete store {id}: {e.Message}");
                }
            }
            try
            {
                foreach (var s in (await c.GetKnowledgeStoresAsync(ct)).Stores.Where(Ours))
                {
                    Errorf($"store {s.Id} ({s.Slug}) is still listed after its delete");
                }
            }
            catch (Exception e)
            {
                Errorf($"list the stores after the delete: {e.Message}");
            }
        }
        NoErrors();
    }
}
