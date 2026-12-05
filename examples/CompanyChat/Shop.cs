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
/// <param name="client">The company's client.</param>
/// <param name="web">The <c>--web</c> flag.</param>
/// <param name="store">The store <c>--knowledge</c> named, null when it was not set.</param>
/// <param name="fetchPicture">Downloads a picture link.</param>
/// <param name="log">The log.</param>
internal sealed class Shop(PlexonClient client, bool web, DeskStore? store, PictureFetcher fetchPicture, ILogger<Shop> log)
{
    private const string CookieName = "ck_session";
    private static readonly TimeSpan SessionIdle = TimeSpan.FromHours(2);

    public const int MaxMessageLen = 2000;
    private const int MaxBodyBytes = Pictures.MaxImages * Pictures.MaxImageBytes * 4 / 3 + (64 << 10);

    /// <summary>
    /// How many times one turn may go back to the model with tool results. Each round is a charged
    /// call to the model, and a search or a page read is charged too. A searched answer is typically
    /// a search, a read of one to three of its pages, then the answer. The round after the last of
    /// them keeps the tools in the request and sends tool_choice none, so the model answers in words.
    /// </summary>
    public const int MaxToolRounds = 3;

    /// <summary>
    /// Added as the final line of the last tool result before the last round, the one that sends
    /// tool_choice none.
    /// <para>
    /// It rides a tool result, not a message of its own, and the last round keeps the turn's role
    /// and tools. That keeps part of the opening in the prompt cache, not all of it: the model's
    /// host leaves the tools out of a call under tool_choice none, so less is read from cache than
    /// in the round before, but far more than with a changed role and no tools (the README has the
    /// measurement). none stays because it is the one setting under which the last call cannot be
    /// another tool call the server would have to refuse. A user message added after a tool cycle
    /// is a new question to Plexon: it would charge the knowledge fee again and move the passages off the
    /// customer's question, so the opening breaks from the question on. The last tool result is new
    /// text in that request anyway.
    /// </para>
    /// </summary>
    internal const string LastRoundNote = "No more lookups on this turn: answer from what you already have.";

    /// <summary>Answers <paramref name="m"/> with <see cref="LastRoundNote"/> as the final line of its content.</summary>
    internal static Message WithLastRoundNote(Message m) => m.Content switch
    {
        { Parts: { Count: > 0 } parts } => m with { Content = Content.FromParts([.. parts, ContentPart.TextPart("\n" + LastRoundNote)]) },
        { Text: "" } => m with { Content = LastRoundNote },
        var c => m with { Content = c.Text + "\n" + LastRoundNote },
    };

    private const string NotAvailable = KnowledgeDesk.ToolUnavailable;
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
    /// Tells the page what this server offers: the web switches, shown only when the server was
    /// started with <c>--web</c>, and the name of the knowledge store it reads, sent only when it was
    /// started with <c>--knowledge</c>.
    /// </summary>
    private Task Config(HttpContext http) =>
        WriteJsonAsync(http, 200, new ConfigAnswer { Web = web, Knowledge = store?.Name }, ShopJson.Default.ConfigAnswer);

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
        // An ordinary message holds the tools this help desk offers (Offers), and the model picks by
        // the question: the food lookup, with --web the web search and the page reader, and with
        // --knowledge the search and read of the company's documents. Search in one call is the
        // cheaper way for a message that needs no tool of the shop's own: one call that searches
        // and reads links inside itself, so the food lookup is not there for it.
        //
        // That switch starts off on the page and stays as the visitor set it. Plexon caches a call
        // with web tools apart from one without: a conversation that keeps one choice keeps its
        // cached prompt, and one that switches back and forth pays for the whole prompt at each
        // switch.
        IReadOnlyList<Tool> tools = webTools is null ? await HostedToolsAsync(acct, ct) : [];
        // The role follows what the turn holds, and every round of the turn sends the same role and
        // the same tools, the last round of the tool loop too.
        var shape = new Scope
        {
            Web = webTools,
            Tools = tools.Count > 0,
            HasWebTools = tools.Any(t => WebPages.IsWebTool(t.Name)),
            HasKnowledge = tools.Any(t => KnowledgeDesk.IsKnowledgeTool(t.Name)),
            StoreName = store?.Name,
            SearchedBefore = sess.Searched,
        };
        bool Offered(string name) => tools.Any(t => t.Name == name);
        // A turn that holds the knowledge tools also asks for passages in the call (Knowledge), on
        // every call of the turn: Plexon searches the store for the question and hands the passages
        // to the model with it. Measured on 50 questions, the field beside the two tools answered as
        // many right as the tools alone (48) in two thirds of the time (mean 5.4 s against 7.9 s):
        // the model answers at once when the passages hold the answer, and searches in its own words
        // when they do not. Alone, without the tools, it answered 34, missing questions worded far
        // from the documents.
        //
        // It costs 0.1 credit once per question, inside the question call's metered frame; a tool
        // round searches again for free. A one-call web turn holds no tools, so it never asks:
        // Plexon refuses the field beside web tools. A picture sent with no words has nothing to
        // search for, so its turn does not ask either.
        var ask = shape.HasKnowledge && store is not null && text != "" ? new KnowledgeAsk { Stores = [store.Id] } : null;

        var shown = new StringBuilder(); // every piece of text the customer has seen
        var tokens = 0;
        var micro = 0L; // the turn's cost in microcredits, over all its calls
        var cites = new Citer(); // the reply's sources and its citation marks
        var docs = new Shelf(); // the passages of the company's documents the turn found

        // What the page needs to show the turn's reply again.
        View TurnView(bool noWeb)
        {
            var v = cites.View(noWeb);
            return docs.List.Count > 0 ? v with { Store = store?.Name, Passages = [.. docs.List] } : v;
        }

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
                sess.KeepView(mark + 1, TurnView(false));
                sess.Searched = sess.Searched || webTools is not null;
                return;
            }
            sess.Conv.Truncate(mark);
            log.LogWarning("chat for {Handle}: {Error}", sess.Handle, Describe(err));
            await SendAsync(new Event { Type = "error", Text = CustomerMessage(err) });
        }

        // One turn may take several calls. When the model asks for a tool, this server runs it and
        // calls again with the result, until the model answers in words. The last round sends the
        // same role and tools as the others, with tool_choice none, and the last tool result before
        // it ends in LastRoundNote: the model is told to answer and may not call a tool.
        var role = Roles.ShopRole(shape);
        for (var round = 0; ; round++)
        {
            var msgs = sess.Conv.GetMessages();
            if (webTools is not null)
            {
                msgs = TextOnly(msgs);
            }
            var lastRound = tools.Count > 0 && round >= MaxToolRounds;
            var req = new ChatRequest
            {
                Messages = msgs,
                Persona = role,
                Instructions = Roles.ShopFacts,
                SmallPrompt = true,
                SessionId = sess.Handle,
                SystemInfo = new SystemInfo { DateTime = DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) },
                WebTools = webTools,
                Knowledge = ask,
                Tools = tools.Count > 0 ? tools : null,
                ToolChoice = lastRound ? ToolChoice.None : null,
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
                        case ChatEventType.Knowledge when ev.Knowledge is not null && round == 0 && store is not null:
                            // Every call of the turn searches for the same question, so only the
                            // question call's search is worth a line.
                            if (!ev.Knowledge.Served && ev.Knowledge.Reason != KnowledgeReason.NoQuery)
                            {
                                log.LogWarning("chat for {Handle}: the store could not be searched ({Reason})", sess.Handle, ev.Knowledge.Reason);
                            }
                            if (KnowledgeDesk.InCallStep(ev.Knowledge, store.Name) is { Length: > 0 } line)
                            {
                                await SendAsync(new Event { Type = "step", Text = line });
                            }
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
            // The question call's metered frame holds the knowledge field's fee beside the model's
            // cost, so the turn's cost counts it once.
            micro += reply.Metered?.CostMicrocredits ?? 0;

            if (reply.ToolCalls is not { Count: > 0 } calls)
            {
                if (reply.Response == "")
                {
                    // Nothing to show and nothing worth keeping: an empty assistant message would
                    // confuse every later turn.
                    await FailAsync(new NoAnswerException("the reply was empty"));
                    return;
                }
                // The model's history gets the reply as plain text. The marks and sources are kept
                // beside it, for a page that reloads. A one-call turn has a single round, so the
                // marks, placed in everything shown, fall in this one message. A turn that used
                // the web tools has no marks, only the pages they found: the model names its
                // sources with their addresses in its words.
                var noWeb = webTools is not null && reply.Web is { Served: false };
                sess.Conv.Add(reply.ToMessage());
                sess.KeepView(sess.Conv.Count - 1, TurnView(noWeb));
                sess.Searched = sess.Searched || (webTools is not null && !noWeb);
                await SendAsync(new Event { Type = "done", NoWeb = noWeb, Tokens = tokens, Cost = micro / 1e6 });
                return;
            }

            if (round >= MaxToolRounds)
            {
                // It was told to answer and called a tool anyway (tool_choice none is a request the
                // model may ignore). None of the calls runs. Words beside them are the answer, kept
                // as a plain message: one carrying calls with no results after them would be refused
                // on the next turn. With no words the turn fails and leaves no trace, though it paid
                // for its rounds.
                if (reply.Response == "")
                {
                    await FailAsync(new NoAnswerException("the model kept asking for tools"));
                    return;
                }
                log.LogWarning("chat for {Handle}: the last round called a tool; kept its words and ran none", sess.Handle);
                sess.Conv.Add(Message.AssistantText(reply.Response));
                sess.KeepView(sess.Conv.Count - 1, TurnView(false));
                await SendAsync(new Event { Type = "done", Tokens = tokens, Cost = micro / 1e6 });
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
                if (KnowledgeDesk.IsKnowledgeTool(name) && store is not null)
                {
                    // The store is the flag's, whatever the model asked for.
                    await SendAsync(new Event { Type = "step", Text = KnowledgeDesk.Step(call, store.Name) });
                    log.LogInformation("chat for {Handle}: running {Tool}", sess.Handle, name);
                    KnowledgeAnswer ans;
                    try
                    {
                        ans = await RunKnowledgeAsync(acct, store, call, ct);
                    }
                    catch (Exception) when (ct.IsCancellationRequested)
                    {
                        await FailAsync(new OperationCanceledException(ct));
                        return;
                    }
                    catch (Exception e)
                    {
                        log.LogWarning("tool {Tool} for {Handle}: {Error}", name, sess.Handle, Describe(e));
                        ans = KnowledgeAnswer.Sentence(NotAvailable);
                    }
                    micro += ans.Cost;
                    if (docs.Add(ans.Passages) is { Count: > 0 } fresh)
                    {
                        await SendAsync(new Event { Type = "passages", Store = store.Name, Passages = fresh });
                    }
                    sess.Conv.Add(Message.ToolResult(call, ans.Text));
                    continue;
                }
                await SendAsync(WebPages.IsWebTool(name) ? new Event { Type = "step", Text = WebPages.ToolStep(call) } : new Event { Type = "tool" });
                if (call.Function.Arguments.Trim() is { Length: > 0 } args && !IsJson(args))
                {
                    // Plexon would never see it. The model can correct it.
                    sess.Conv.Add(Message.ToolResult(call, KnowledgeDesk.BadArguments));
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
            if (tools.Count > 0 && round + 1 == MaxToolRounds)
            {
                // The next round is the last: its words ride this round's last tool result, which
                // the history keeps as sent, so the next turn opens with the same bytes.
                var n = sess.Conv.Count;
                var final = sess.Conv.GetMessages()[n - 1];
                sess.Conv.Truncate(n - 1);
                sess.Conv.Add(WithLastRoundNote(final));
            }
        }
    }

    /// <summary>
    /// The tools Plexon runs that this help desk offers, in the shape a chat request takes and in
    /// the order Plexon lists them. The library keeps the list for an hour. A failure here is not
    /// worth losing the turn over: the assistant then answers without tools.
    /// </summary>
    private async Task<IReadOnlyList<Tool>> HostedToolsAsync(Account acct, CancellationToken ct)
    {
        try
        {
            var hosted = await acct.GetHostedToolsAsync(ct);
            return [.. hosted.Where(t => Offers(t.Name)).Select(t => t.ToTool())];
        }
        catch (Exception e)
        {
            log.LogWarning("hosted tools: {Error}", Describe(e));
            return [];
        }
    }

    /// <summary>
    /// Whether this help desk offers a tool. The list is fixed: the food lookup always, the web pair
    /// with <c>--web</c>, the knowledge pair with <c>--knowledge</c>. Plexon lists more tools than
    /// these, and lists new ones over time, and none of them is sent: a bakery's help desk has no
    /// use for a drug lookup, and every tool in a request is input the model reads on every call.
    /// </summary>
    private bool Offers(string name) => name switch
    {
        NutritionTool => true,
        WebPages.ToolWebSearch or WebPages.ToolReadUrl => web,
        Account.KnowledgeSearchTool or Account.KnowledgeReadTool => store is not null,
        _ => false,
    };

    /// <summary>The food lookup, which every turn with tools holds.</summary>
    private const string NutritionTool = "plexon_nutrition";

    /// <summary>
    /// Runs one call of a knowledge tool for the model. The store is fixed by <c>--knowledge</c>
    /// and never by the model's arguments, so nothing a visitor writes can make the help desk read
    /// another store of the company:
    /// <list type="bullet">
    /// <item>A search is sent with the one store's id in <see cref="KnowledgeSearchRequest.Stores"/>,
    /// whatever stores the model named, also none.</item>
    /// <item>A read without a ref (or with a blank one, which the server reads as none) is sent
    /// with the one store's id in <see cref="KnowledgeReadRequest.Store"/>, so a call with no
    /// arguments lists that store's documents and never the company's stores.</item>
    /// <item>A ref names its own passage, and a ref of another store of the same company resolves on
    /// the server. So a read's answer is passed on only when it names this store: one that names
    /// another store, or none (the company's list of stores), is dropped. The model reads
    /// <see cref="KnowledgeDesk.NotOurStore"/>, the page gets nothing of it, and one log line names
    /// both slugs. It was served, so its fee still counts.</item>
    /// </list>
    /// The model reads a served answer as the typed result in JSON, without its fee, and a refusal
    /// as the tool's own sentence, so it can correct the call. Any other error is thrown, for the
    /// loop to treat as it treats a failed tool.
    /// </summary>
    private async Task<KnowledgeAnswer> RunKnowledgeAsync(Account acct, DeskStore store, ToolCall call, CancellationToken ct)
    {
        try
        {
            if (call.Function.Name == Account.KnowledgeSearchTool)
            {
                if (KnowledgeDesk.DecodeArguments(call, ShopJson.Default.KnowledgeSearchRequest, out var notSearched) is not { } search)
                {
                    return KnowledgeAnswer.Sentence(notSearched);
                }
                if (string.IsNullOrWhiteSpace(search.Query))
                {
                    return KnowledgeAnswer.Sentence(KnowledgeDesk.EmptyQuery);
                }
                var found = await acct.KnowledgeSearchAsync(search with { Stores = [store.Id] }, ct);
                return new KnowledgeAnswer(
                    KnowledgeDesk.ForModel(found),
                    [.. found.Results.Select(h => KnowledgeDesk.NewPassage(h.Ref, h.Document, h.Path, h.Key, h.Text))],
                    found.Metered?.CostMicrocredits ?? 0);
            }

            if (KnowledgeDesk.DecodeArguments(call, ShopJson.Default.KnowledgeReadRequest, out var notRead) is not { } read)
            {
                return KnowledgeAnswer.Sentence(notRead);
            }
            // The server trims the ref, and a blank one is a read with no ref.
            read = read with { Ref = read.Ref?.Trim() };
            if (string.IsNullOrEmpty(read.Ref))
            {
                read = read with { Store = store.Id };
            }
            var res = await acct.KnowledgeReadAsync(read, ct);
            var cost = res.Metered?.CostMicrocredits ?? 0;
            // Every read this help desk may show names its store. The company's list of stores names
            // none, and a store renamed since startup names another slug: both are dropped.
            if (store.Slug.Length == 0 || res.Store != store.Slug)
            {
                log.LogWarning("knowledge read: dropped an answer that names the store \"{Theirs}\"; this help desk reads \"{Ours}\" (restart it after changing the store's slug)", res.Store, store.Slug);
                return new KnowledgeAnswer(KnowledgeDesk.NotOurStore, [], cost);
            }
            List<PassageView> passages = res.Kind == KnowledgeReadKind.Passages
                ? [.. res.Passages!.Select(p => KnowledgeDesk.NewPassage(p.Ref, res.Document, p.Path, p.Key, p.Text))]
                : [];
            return new KnowledgeAnswer(KnowledgeDesk.ForModel(res), passages, cost);
        }
        catch (PlexonToolException e)
        {
            return KnowledgeAnswer.Sentence(string.IsNullOrWhiteSpace(e.Message) ? KnowledgeDesk.ToolUnavailable : e.Message);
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
        NoAnswerException => "The assistant could not answer that. Try again in a few minutes.",
        not PlexonException => "The connection was lost. Try again.",
        PlexonException { Key: ErrorKey.ContextWindowExceeded } => "This conversation has grown too long. Start a new one.",
        // Every model was busy. A stream's frame says so with kind processing_failed, or with no
        // kind from a server before that change; the status is the same either way.
        PlexonException { Status: 429 } => "The assistant is busy. Try again in a moment.",
        // The second shape is the same failure as a stream's error frame from a server that does
        // not name its kind yet: Plexon could not get an answer out of the model this time.
        PlexonException { Key: ErrorKey.ProcessingFailed } or PlexonException { InStream: true, Key: "", Status: 0 or >= 500 } =>
            "The assistant could not answer that. Try again in a few minutes.",
        PlexonException { Key: ErrorKey.CreditsInUse } or PlexonException { Retryable: true } => "The assistant is busy. Try again in a moment.",
        // Out of credits, a revoked key, a disabled account: the shop's problem to fix, not the
        // customer's.
        _ => "The assistant is not available right now. Call the shop on 555 0142.",
    };

    /// <summary>An error as one line for the log: Plexon's summary, or the exception's message.</summary>
    private static string Describe(Exception e) => e is PlexonException pe ? pe.Summary : e.GetType().Name + ": " + e.Message;
}

/// <summary>
/// A turn whose calls all succeeded and still ended with nothing to show: an empty reply, or a
/// model that asked for tools after it was told to answer. The connection was fine, so the
/// customer must not read that it was lost.
/// </summary>
internal sealed class NoAnswerException(string message) : Exception(message);
