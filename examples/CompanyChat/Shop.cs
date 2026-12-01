using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Plexon;

namespace CompanyChat;

/// <summary>
/// Downloads a linked picture and answers it as a data URI. The program gives
/// <see cref="Pictures.FetchPublicPictureAsync"/>; the tests stand in for the internet with their own.
/// </summary>
internal delegate Task<string> PictureFetcher(string link, CancellationToken cancellationToken);

/// <summary>The company server: the customers' sessions, and the routes the page calls.</summary>
internal sealed class Shop(PlexonClient client, bool web, PictureFetcher fetchPicture, ILogger<Shop> log)
{
    private const string CookieName = "ck_session";
    private static readonly TimeSpan SessionIdle = TimeSpan.FromHours(2);

    public const int MaxMessageLen = 2000;
    private const int MaxBodyBytes = Pictures.MaxImages * Pictures.MaxImageBytes * 4 / 3 + (64 << 10);

    /// <summary>
    /// How many times one turn may go back to the model with tool results. Each round is a charged
    /// call to the model, and a search or a page read is charged too. A searched answer is typically
    /// a search, a read of one to three of its pages, then the answer. The last round holds:
    /// measured with one round, 4 of 4 turns answered from what the search had found.
    /// </summary>
    public const int MaxToolRounds = 3;

    private const string NotAvailable = "The tool is not available right now.";
    private const string WaitForTheAnswer = "Wait for the answer to finish first.";

    private readonly Lock _mu = new();
    private readonly Dictionary<string, Session> _sessions = [];

    /// <summary>Puts the routes on the app.</summary>
    public void Map(WebApplication app)
    {
        app.MapGet("/api/config", Config);
        app.MapGet("/api/history", History);
        app.MapPost("/api/chat", ChatAsync);
        app.MapPost("/api/reset", Reset);
        app.MapGet("/api/balance", BalanceAsync);
    }

    /// <summary>
    /// Answers the visitor's session, making one on the first visit.
    /// <para>
    /// A real company would not mint an id here. It would read its own login and use its own
    /// customer id as the handle, so that the same person is the same Plexon account on every
    /// device.
    /// </para>
    /// </summary>
    private Session GetSession(HttpContext http)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        lock (_mu)
        {
            foreach (var (id, s) in _sessions.Where(p => now - p.Value.LastSeen > SessionIdle.TotalSeconds && !p.Value.Busy).ToList())
            {
                _sessions.Remove(id);
            }
            if (http.Request.Cookies.TryGetValue(CookieName, out var cookie) && _sessions.TryGetValue(cookie, out var known))
            {
                known.LastSeen = now;
                return known;
            }
            // Two separate random values: the cookie is a secret, the handle is not (it is sent to
            // Plexon and written to the log).
            var raw = RandomNumberGenerator.GetBytes(26);
            var newId = Convert.ToHexStringLower(raw, 0, 16);
            var sess = new Session("web-" + Convert.ToHexStringLower(raw, 16, 10)) { LastSeen = now };
            _sessions[newId] = sess;
            http.Response.Cookies.Append(CookieName, newId, new CookieOptions
            {
                Path = "/",
                HttpOnly = true,
                SameSite = SameSiteMode.Lax,
                // Behind a proxy that ends TLS, the request looks like plain http: set Secure to true there.
                Secure = http.Request.IsHttps,
                MaxAge = SessionIdle,
            });
            return sess;
        }
    }

    private static Task WriteJsonAsync<T>(HttpContext http, int status, T value, JsonTypeInfo<T> type)
    {
        http.Response.StatusCode = status;
        http.Response.ContentType = "application/json";
        http.Response.Headers.CacheControl = "no-store";
        return http.Response.WriteAsync(JsonSerializer.Serialize(value, type) + "\n");
    }

    private static Task WriteErrorAsync(HttpContext http, int status, string message) =>
        WriteJsonAsync(http, status, new ErrorAnswer { Error = message }, ShopJson.Default.ErrorAnswer);

    /// <summary>
    /// Tells the page which controls this server offers. Today that is one: the web switches, shown
    /// only when the server was started with <c>--web</c>.
    /// </summary>
    private Task Config(HttpContext http) =>
        WriteJsonAsync(http, 200, new ConfigAnswer { Web = web }, ShopJson.Default.ConfigAnswer);

    /// <summary>
    /// Answers the transcript, for a page that was reloaded, as the live page showed it.
    /// <para>
    /// A turn with tools holds one assistant message per round, and the live page shows them in one
    /// bubble: a new round continues after a blank line. So the words of a turn's rounds are joined
    /// into one reply line the same way, and the turn's view (the pages its tools found) goes with
    /// it. A one-call turn and a stopped one hold a single reply, so their text, which the marks are
    /// counted in, is the text that was shown.
    /// </para>
    /// </summary>
    private Task History(HttpContext http)
    {
        var sess = GetSession(http);
        var lines = new List<Line>();
        Line? reply = null; // the line of this turn's reply, null until its first round
        var msgs = sess.Conv.GetMessages();
        for (var i = 0; i < msgs.Count; i++)
        {
            var m = msgs[i];
            // The history also holds tool results. They are for the model, not the page.
            if (m.Role == Role.Tool)
            {
                continue;
            }
            var images = m.Content.Parts?.Where(p => p.ImageUrl is not null).Select(p => p.ImageUrl!.Url).ToList();
            var text = m.Content.ToString();
            if (m.Role != Role.Assistant)
            {
                reply = null;
                if (text != "" || images is { Count: > 0 })
                {
                    lines.Add(new Line { Role = m.Role, Text = text, Images = images is { Count: > 0 } ? images : null });
                }
                continue;
            }
            if (reply is null)
            {
                reply = new Line { Role = m.Role };
                lines.Add(reply);
            }
            // The marks were placed in the text the page was shown.
            if (WebPages.ShownText(text) is { Length: > 0 } shown)
            {
                reply.Text += reply.Text == "" ? shown : "\n\n" + shown;
            }
            if (sess.ViewAt(i) is { IsEmpty: false } v)
            {
                reply.SetView(v);
            }
        }
        // A line with no words and no pictures shows nothing.
        lines.RemoveAll(l => l.Text == "" && l.Images is not { Count: > 0 });
        return WriteJsonAsync(http, 200, new HistoryAnswer { Messages = lines }, ShopJson.Default.HistoryAnswer);
    }

    private Task Reset(HttpContext http)
    {
        var sess = GetSession(http);
        // Take the same flag a turn takes, so a reset cannot land between a turn's mark and its
        // rollback.
        if (!sess.TryTake())
        {
            return WriteErrorAsync(http, 409, WaitForTheAnswer);
        }
        try
        {
            sess.Conv.Reset();
            sess.DropViews(0);
            sess.Searched = false;
        }
        finally
        {
            sess.Release();
        }
        return WriteJsonAsync(http, 200, new OkAnswer { Ok = true }, ShopJson.Default.OkAnswer);
    }

    /// <summary>
    /// Shows one call that is not chat. It is here for the developer who reads this example: a real
    /// shop would not show its pool to a customer.
    /// </summary>
    private async Task BalanceAsync(HttpContext http)
    {
        var sess = GetSession(http);
        Balance bal;
        try
        {
            bal = await client.Account(sess.Handle).GetBalanceAsync(http.RequestAborted);
        }
        catch (PlexonException e) when (e.Key == ErrorKey.AccountNotFound)
        {
            // Reading never creates an account. The first message will.
            await WriteJsonAsync(http, 200, new NewAccountAnswer { New = true }, ShopJson.Default.NewAccountAnswer);
            return;
        }
        catch (Exception e)
        {
            log.LogWarning("balance for {Handle}: {Error}", sess.Handle, Describe(e));
            await WriteErrorAsync(http, 502, "The balance could not be read.");
            return;
        }
        await WriteJsonAsync(http, 200, new BalanceAnswer { AvailableCredits = bal.Available.Credits }, ShopJson.Default.BalanceAnswer);
    }

    /// <summary>
    /// Takes the customer's message, asks Plexon for the reply with the whole conversation, and
    /// passes the reply on as it is written. When the model asks for a tool Plexon runs, it runs the
    /// tool and asks again.
    /// </summary>
    private async Task ChatAsync(HttpContext http)
    {
        var sess = GetSession(http);
        ChatInput input;
        try
        {
            input = await ReadInputAsync(http.Request, http.RequestAborted);
        }
        catch (Exception e) when (e is JsonException or InvalidDataException or IOException or BadHttpRequestException)
        {
            await WriteErrorAsync(http, 400, "The message could not be read. A picture may be too large.");
            return;
        }
        var text = (input.Message ?? "").Trim();
        var images = input.Images ?? [];
        string? refusal = null;
        if (text == "" && images.Count == 0)
        {
            refusal = "Write a message first.";
        }
        else if (text.EnumerateRunes().Count() > MaxMessageLen)
        {
            refusal = "That message is too long. Keep it under 2,000 characters.";
        }
        else if (images.Count > Pictures.MaxImages)
        {
            refusal = "Send at most three pictures in one message.";
        }
        else if (!images.All(Pictures.ValidPicture))
        {
            refusal = "That picture cannot be used. Send a JPEG, PNG, GIF or WebP under 5 MB.";
        }
        if (refusal is not null)
        {
            await WriteErrorAsync(http, 400, refusal);
            return;
        }
        // The web switches count only on a server started with --web. Plexon refuses Deep without
        // Search too, but only after the turn started: refusing here costs nothing and the customer
        // reads why.
        WebTools? webTools = null;
        if (web && input.Web is { } w && (w.OneCall || w.Deep))
        {
            if (!w.OneCall)
            {
                await WriteErrorAsync(http, 400, "Deep search needs Search in one call. Turn both on, or neither.");
                return;
            }
            webTools = new WebTools { Search = true, ReadUrls = true, Deep = w.Deep };
        }
        // One turn at a time per customer: two at once would both read the same history and one
        // reply would be lost.
        if (!sess.TryTake())
        {
            await WriteErrorAsync(http, 409, WaitForTheAnswer);
            return;
        }
        try
        {
            await TurnAsync(http, sess, text, images, webTools);
        }
        finally
        {
            sess.Release();
        }
    }

    /// <summary>Reads the chat body, at most <see cref="MaxBodyBytes"/> of it.</summary>
    private static async Task<ChatInput> ReadInputAsync(HttpRequest request, CancellationToken cancellationToken)
    {
        using var body = new MemoryStream();
        var buf = new byte[81920];
        int n;
        while ((n = await request.Body.ReadAsync(buf, cancellationToken)) > 0)
        {
            body.Write(buf, 0, n);
            if (body.Length > MaxBodyBytes)
            {
                throw new InvalidDataException("the body is too large");
            }
        }
        return JsonSerializer.Deserialize(body.ToArray(), ShopJson.Default.ChatInput) ?? new ChatInput();
    }

    /// <summary>One turn, from the picture links in the words to the done event.</summary>
    private async Task TurnAsync(HttpContext http, Session sess, string text, List<string> attached, WebTools? webTools)
    {
        var ct = http.RequestAborted;

        // A picture link in the words is downloaded here and sent as a picture.
        var images = new List<string>(attached);
        var fetched = new List<string>();
        var room = Pictures.MaxImages - images.Count;
        foreach (var link in Pictures.PictureLink().Matches(text).Take(Math.Max(room, 0)).Select(m => m.Value))
        {
            string data;
            try
            {
                data = await fetchPicture(link, ct);
            }
            catch (Exception e)
            {
                log.LogWarning("chat for {Handle}: picture link: {Error}", sess.Handle, e.Message);
                await WriteErrorAsync(http, 422, "That picture link could not be opened. Attach the picture with the picture button instead.");
                return;
            }
            images.Add(data);
            fetched.Add(data);
        }
        var message = UserMessage(text, images);

        http.Response.ContentType = "text/event-stream";
        http.Response.Headers.CacheControl = "no-cache";
        http.Response.Headers["X-Accel-Buffering"] = "no";
        async Task SendAsync(Event ev)
        {
            try
            {
                await http.Response.WriteAsync("data: " + JsonSerializer.Serialize(ev, ShopJson.Default.Event) + "\n\n", CancellationToken.None);
                await http.Response.Body.FlushAsync(CancellationToken.None);
            }
            catch (Exception e) when (e is IOException or OperationCanceledException or ObjectDisposedException)
            {
                // The customer left. What is left of the turn still runs to its end.
            }
        }

        // The page shows the pictures it attached. One this server downloaded from a link is new
        // to it.
        foreach (var data in fetched)
        {
            await SendAsync(new Event { Type = "picture", Text = data });
        }

        // The server keeps no history, so every call sends all of it. A turn that fails must leave
        // none behind: remember where it started.
        var mark = sess.Conv.Count;
        sess.Conv.Add(message);

        // The request's token ends when the customer closes the page or presses stop, and that ends
        // the call to Plexon with it.
        var acct = client.Account(sess.Handle);

        // A turn holds Plexon's tools, or the web inside one call, never both: Plexon refuses web
        // tools sent with tools, before anything is spent.
        //
        // An ordinary message holds every tool Plexon runs, and the model picks by the question:
        // the food lookup, and with --web the web search and the page reader beside it. Search in
        // one call is the cheaper way for a message that needs no tool of the shop's own: one call
        // that searches and reads links inside itself, so the food lookup is not there for it.
        //
        // That switch starts off on the page and stays as the visitor set it. Plexon caches a call
        // with web tools apart from one without: a conversation that keeps one choice keeps its
        // cached prompt, and one that switches back and forth pays for the whole prompt at each
        // switch.
        IReadOnlyList<Tool> tools = webTools is null ? await HostedToolsAsync(acct, ct) : [];
        // The role follows what each call holds: the last round of the tool loop offers no tools,
        // keeps the turn's role and is told to answer.
        var shape = new Scope
        {
            Web = webTools,
            Tools = tools.Count > 0,
            HasWebTools = tools.Any(t => WebPages.IsWebTool(t.Name)),
            SearchedBefore = sess.Searched,
        };
        bool Offered(string name) => tools.Any(t => t.Name == name);

        var shown = new StringBuilder(); // every piece of text the customer has seen
        var tokens = 0;
        var micro = 0L; // the turn's cost in microcredits, over all its calls
        var cites = new Citer(); // the reply's sources and its citation marks

        async Task FailAsync(Exception err)
        {
            if (err is OperationCanceledException && ct.IsCancellationRequested && shown.Length > 0)
            {
                // The customer stopped a reply part of the way. Keep their message and what they
                // saw, and drop the tool traffic of the turn: a tool call with no result after it
                // would make the history invalid. No view sits at or after mark: views are kept
                // only for replies, and KeepView overwrites the slot.
                sess.Conv.Truncate(mark + 1);
                sess.Conv.Add(Message.AssistantText(shown.ToString()));
                sess.KeepView(mark + 1, cites.View(false));
                sess.Searched = sess.Searched || webTools is not null;
                return;
            }
            sess.Conv.Truncate(mark);
            log.LogWarning("chat for {Handle}: {Error}", sess.Handle, Describe(err));
            await SendAsync(new Event { Type = "error", Text = CustomerMessage(err) });
        }

        // One turn may take several calls. When the model asks for a tool, this server runs it and
        // calls again with the result, until the model answers in words. The last round offers no
        // tools, so it must.
        for (var round = 0; ; round++)
        {
            var msgs = sess.Conv.GetMessages();
            if (webTools is not null)
            {
                msgs = TextOnly(msgs);
            }
            shape = shape with { LastRound = shape.Tools && round >= MaxToolRounds };
            var req = new ChatRequest
            {
                Messages = msgs,
                Persona = Roles.ShopRole(shape),
                Instructions = Roles.ShopFacts,
                SmallPrompt = true,
                SessionId = sess.Handle,
                SystemInfo = new SystemInfo { DateTime = DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) },
                WebTools = webTools,
                Tools = round < MaxToolRounds && tools.Count > 0 ? tools : null,
            };
            ChatResponse reply;
            try
            {
                await using var stream = await acct.ChatStreamAsync(req, ct);
                var wrote = false;
                await foreach (var ev in stream.WithCancellation(ct))
                {
                    switch (ev.Type)
                    {
                        case ChatEventType.Content:
                            if (!wrote && shown.Length > 0)
                            {
                                // A new round continues in the same bubble.
                                await SendAsync(new Event { Type = "delta", Text = "\n\n" });
                                shown.Append("\n\n");
                            }
                            wrote = true;
                            var piece = WebPages.ShownText(ev.Text);
                            await SendAsync(new Event { Type = "delta", Text = piece });
                            shown.Append(piece);
                            cites.Wrote();
                            break;
                        case ChatEventType.WebTool when ev.WebTool is not null:
                            await SendAsync(new Event { Type = "step", Text = WebPages.StepSentence(ev.WebTool) });
                            break;
                        case ChatEventType.Sources when ev.Sources is not null:
                            if (cites.Add(ev.Sources) is { Count: > 0 } found)
                            {
                                await SendAsync(new Event { Type = "results", Sources = found });
                            }
                            break;
                        case ChatEventType.Citation when ev.Citation is not null:
                            // A citation follows the text it supports, so its mark goes at the end
                            // of what was written so far. A .NET string counts UTF-16 code units,
                            // as the page's strings do.
                            var (n, first) = cites.Cite(ev.Citation, shown.Length);
                            if (n > 0)
                            {
                                await SendAsync(new Event { Type = "cite", N = n, Source = first });
                            }
                            break;
                    }
                }
                reply = stream.GetResponse();
            }
            catch (Exception e)
            {
                await FailAsync(e);
                return;
            }
            tokens += reply.Usage?.TotalTokens ?? 0;
            micro += reply.Metered?.CostMicrocredits ?? 0;

            if (reply.ToolCalls is not { Count: > 0 } calls)
            {
                if (reply.Response == "")
                {
                    // Nothing to show and nothing worth keeping: an empty assistant message would
                    // confuse every later turn.
                    await FailAsync(new InvalidOperationException("the reply was empty"));
                    return;
                }
                // The model's history gets the reply as plain text. The marks and sources are kept
                // beside it, for a page that reloads. A one-call turn has a single round, so the
                // marks, placed in everything shown, fall in this one message. A turn that used
                // the web tools has no marks, only the pages they found: the model names its
                // sources with their addresses in its words.
                var noWeb = webTools is not null && reply.Web is { Served: false };
                sess.Conv.Add(reply.ToMessage());
                sess.KeepView(sess.Conv.Count - 1, cites.View(noWeb));
                sess.Searched = sess.Searched || (webTools is not null && !noWeb);
                await SendAsync(new Event { Type = "done", NoWeb = noWeb, Tokens = tokens, Cost = micro / 1e6 });
                return;
            }

            if (round >= MaxToolRounds)
            {
                // It was offered no tools this round and asked anyway.
                await FailAsync(new InvalidOperationException("the model kept asking for tools"));
                return;
            }

            // The model asked for tools. Its message goes into the history as it came, and every
            // call in it gets a result, even a failed one: the model's side refuses a call left
            // unanswered.
            //
            // A tool refused because too much is running at once (429 credits_in_use or
            // rate_limited) is such a failure: the model is told the tool is not available and
            // answers in words. With no credits left the tool is refused too, and so is the next
            // call to the model, by the same check: the turn then fails, leaves no trace, and the
            // customer reads the shop's sentence.
            sess.Conv.Add(reply.ToMessage());
            foreach (var call in calls)
            {
                var name = call.Function.Name;
                // Only a tool this turn offered is run. Plexon runs the web tools for any call that
                // names them, and charges for them.
                if (!Offered(name))
                {
                    log.LogWarning("chat for {Handle}: the model asked for {Tool}, which this turn did not offer", sess.Handle, name);
                    sess.Conv.Add(Message.ToolResult(call, NotAvailable));
                    continue;
                }
                await SendAsync(WebPages.IsWebTool(name) ? new Event { Type = "step", Text = WebPages.ToolStep(call) } : new Event { Type = "tool" });
                if (call.Function.Arguments.Trim() is { Length: > 0 } args && !IsJson(args))
                {
                    // Plexon would never see it. The model can correct it.
                    sess.Conv.Add(Message.ToolResult(call, "The arguments of that call were not valid JSON."));
                    continue;
                }
                log.LogInformation("chat for {Handle}: running {Tool}", sess.Handle, name);
                Message result;
                try
                {
                    result = await acct.RunToolCallAsync(call, ct);
                }
                catch (Exception) when (ct.IsCancellationRequested)
                {
                    await FailAsync(new OperationCanceledException(ct));
                    return;
                }
                catch (Exception e)
                {
                    log.LogWarning("tool {Tool} for {Handle}: {Error}", name, sess.Handle, Describe(e));
                    sess.Conv.Add(Message.ToolResult(call, NotAvailable));
                    continue;
                }
                if (WebPages.IsWebTool(name) && cites.Add(WebPages.ToolPages(result.Content.ToString())) is { Count: > 0 } found)
                {
                    await SendAsync(new Event { Type = "results", Sources = found });
                }
                sess.Conv.Add(result);
            }
        }
    }

    /// <summary>
    /// The tools Plexon runs, in the shape a chat request takes: plexon_nutrition, a food lookup,
    /// and the two that reach the web, which a server started without <c>--web</c> leaves out. The
    /// library keeps the list for an hour. A failure here is not worth losing the turn over: the
    /// assistant then answers without tools.
    /// </summary>
    private async Task<IReadOnlyList<Tool>> HostedToolsAsync(Account acct, CancellationToken ct)
    {
        try
        {
            var hosted = await acct.GetHostedToolsAsync(ct);
            return [.. hosted.Where(t => web || !WebPages.IsWebTool(t.Name)).Select(t => t.ToTool())];
        }
        catch (Exception e)
        {
            log.LogWarning("hosted tools: {Error}", Describe(e));
            return [];
        }
    }

    private static bool IsJson(string s)
    {
        try
        {
            using var _ = JsonDocument.Parse(s);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>
    /// The history as words alone, for a one-call turn: no tool results, an answer that called
    /// tools keeps its words only, and every kept answer goes without its reasoning. The session
    /// still keeps the whole history, since a later turn with tools needs it.
    /// <para>
    /// Measured: a one-call turn whose history held tool calls and their results searched in 7 of
    /// 20 tries; the same history as words alone searched in 10 of 10.
    /// </para>
    /// </summary>
    internal static IReadOnlyList<Message> TextOnly(IReadOnlyList<Message> msgs)
    {
        var output = new List<Message>(msgs.Count);
        foreach (var m in msgs)
        {
            if (m.Role == Role.Tool)
            {
                continue;
            }
            if (m.Role == Role.Assistant && m.ToolCalls is { Count: > 0 })
            {
                if (m.Content.ToString() is { Length: > 0 } text)
                {
                    output.Add(Message.AssistantText(text));
                }
                continue;
            }
            output.Add(m.Role == Role.Assistant ? m with { Reasoning = null, ReasoningItems = null } : m);
        }
        return output;
    }

    /// <summary>
    /// The customer's message. Words alone go as text. With pictures the message is a list of
    /// parts: the words, then each picture as a data URI. A model cannot open a link it reads as
    /// text, but it does see a picture part.
    /// </summary>
    internal static Message UserMessage(string text, IReadOnlyList<string> images)
    {
        if (images.Count == 0)
        {
            return Message.UserText(text);
        }
        var parts = new List<ContentPart>();
        if (text != "")
        {
            parts.Add(ContentPart.TextPart(text));
        }
        parts.AddRange(images.Select(ContentPart.ImagePart));
        return Message.UserParts([.. parts]);
    }

    /// <summary>
    /// Picks the sentence a customer reads. Plexon's own message is written for a developer and
    /// names credits and keys, so it goes to the log and never to the page.
    /// </summary>
    internal static string CustomerMessage(Exception err) => err switch
    {
        not PlexonException => "The connection was lost. Try again.",
        PlexonException { Key: ErrorKey.ContextWindowExceeded } => "This conversation has grown too long. Start a new one.",
        PlexonException { Key: ErrorKey.CreditsInUse } or PlexonException { Retryable: true } => "The assistant is busy. Try again in a moment.",
        // Out of credits, a revoked key, a disabled account: the shop's problem to fix, not the
        // customer's.
        _ => "The assistant is not available right now. Call the shop on 555 0142.",
    };

    /// <summary>An error as one line for the log: Plexon's summary, or the exception's message.</summary>
    private static string Describe(Exception e) => e is PlexonException pe ? pe.Summary : e.GetType().Name + ": " + e.Message;
}
