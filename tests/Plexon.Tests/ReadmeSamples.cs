using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Plexon.Tests;

/// <summary>
/// The README's code samples, as methods that compile and never run, so that a rename in the
/// library breaks the build instead of the README. Keep each method the same as its sample.
/// </summary>
#pragma warning disable IDE0059, IDE0051, IDE0060, CS0168, CS0219 // samples assign values a reader would go on to use
internal static class ReadmeSamples
{
    // A first call.
    private static async Task FirstCall()
    {
        using var client = new PlexonClient(Environment.GetEnvironmentVariable("PLEXON_COMPANY_KEY")!);
        var account = client.Account("cust-4821");

        var resp = await account.ChatAsync(new ChatRequest
        {
            Messages = [Message.UserText("Give me one name for a bakery.")],
        });
        Console.WriteLine(resp.Response);
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"cost: {resp.Metered?.Credits:0.####} credits"));
    }

    // A conversation.
    private static Func<string, CancellationToken, Task<string>> AConversation(Account account)
    {
        var conversation = new Conversation();

        async Task<string> AskAsync(string text, CancellationToken ct)
        {
            var mark = conversation.Count;
            conversation.Add(Message.UserText(text));
            try
            {
                var resp = await account.ChatAsync(new ChatRequest
                {
                    Messages = conversation.GetMessages(),
                    Persona = "You are the help desk of Acme Bakery. Call yourself the Acme assistant.",
                    Instructions = "Acme Bakery opens at 7:00, Monday to Saturday.",
                    SmallPrompt = true,
                }, ct);
                conversation.Add(resp.ToMessage());
                return resp.Response;
            }
            catch
            {
                conversation.Truncate(mark); // a failed turn leaves no trace
                throw;
            }
        }

        return AskAsync;
    }

    // Streaming.
    private static async Task Streaming(Account account, ChatRequest request, CancellationToken ct)
    {
        // A PlexonException thrown here was refused before anything was made.
        await using var stream = await account.ChatStreamAsync(request, ct);

        await foreach (var ev in stream.WithCancellation(ct))
        {
            if (ev.Type == ChatEventType.Content)
            {
                Console.Write(ev.Text);
            }
        }
        var reply = stream.GetResponse(); // the whole turn: text, tool calls, usage, cost
    }

    private static async Task Collecting(Account account, ChatRequest request, CancellationToken ct)
    {
        var stream = await account.ChatStreamAsync(request, ct);
        var whole = await stream.CollectAsync(ct);
    }

    // Pictures, clips, songs and speech.
    private static async Task APicture(Account account, CancellationToken ct)
    {
        var img = await account.ImageAsync(new ImageRequest { Prompt = "A lighthouse at dusk, watercolour", AspectRatio = "3:4" }, ct);
        await using (var file = File.Create("lighthouse.png"))
        {
            await Media.DownloadAsync(img.Url, file, ct); // the link is temporary: fetch it now
        }
    }

    private static async Task AClip(Account account, CancellationToken ct)
    {
        await using var clip = await account.VideoStreamAsync(new VideoRequest { Prompt = "Steam rising from a fresh loaf of bread", Duration = 4 }, ct);
        await foreach (var ev in clip.WithCancellation(ct))
        {
            if (ev.Progress is { } p)
            {
                Console.WriteLine($"{p.Status} after {p.Elapsed}");
            }
            if (ev.Done is { } video)
            {
                Console.WriteLine(video.Url);
            }
        }
    }

    private static async Task ASong(Account account, CancellationToken ct)
    {
        var song = await account.MusicAsync(new MusicRequest
        {
            Style = "A short, calm piano jingle for a bakery",
            Instrumental = true,
            Audio = new AudioOptions { Format = "wav" },
        }, ct);
        await File.WriteAllBytesAsync("jingle.wav", song.Audio, ct);
    }

    private static async Task SpeechSample(Account account, Stream player, CancellationToken ct)
    {
        var speech = await account.SpeakAsync(new SpeechRequest { Text = "Your order has shipped." }, ct);
        await File.WriteAllBytesAsync("shipped.mp3", speech.Audio, ct); // mp3 unless you set Format

        await using var live = await account.SpeakStreamAsync(new SpeechRequest { Text = "Thank you.", Format = "pcm" }, ct);
        await foreach (var ev in live.WithCancellation(ct))
        {
            if (ev.Audio is { } slice)
            {
                player.Write(slice.Data);
            }
        }

        var voices = await account.GetVoicesAsync(ct); // pass a voice's Id as SpeechRequest.Voice
    }

    private static async Task ATranscription(Account account, CancellationToken ct)
    {
        await using var recording = File.OpenRead("order.mp3");
        var transcript = await account.TranscribeAsync(new TranscribeRequest { File = recording, Filename = "order.mp3", Language = "en" }, ct);
        Console.WriteLine(transcript.Text);
    }

    private static async Task APictureInAMessage(Account account, CancellationToken ct)
    {
        var photo = Media.DataUri("image/jpeg", await File.ReadAllBytesAsync("cake.jpg", ct));
        var resp = await account.ChatAsync(new ChatRequest
        {
            Messages = [Message.UserParts(ContentPart.TextPart("What cake is this?"), ContentPart.ImagePart(photo))],
        }, ct);
    }

    // Searching the web.
    private static async Task SearchingTheWeb(Account account, CancellationToken ct)
    {
        var resp = await account.ChatAsync(new ChatRequest
        {
            Messages = [Message.UserText("What is the latest stable release of Go?")],
            WebTools = new WebTools { Search = true }, // or ReadUrls, or Deep with Search
        }, ct);

        Console.WriteLine(resp.Response);
        foreach (var s in resp.Sources ?? []) // each address once, first seen first
        {
            Console.WriteLine($"{s.Title} {s.Url}");
        }
        foreach (var c in resp.Citations ?? []) // CitedText is the part of the reply the page supports
        {
            Console.WriteLine($"\"{c.CitedText}\": {c.Url}");
        }
        if (resp.Web is { } web)
        {
            Console.WriteLine($"{web.Searches} {web.Pages} {web.Served}");
        }
    }

    // Hosted tools, and the web beside your own tools.
    private static async Task<string> HostedToolsLoop(Account account, Conversation conversation, Tool lookupOrderTool, CancellationToken ct)
    {
        var hosted = await account.GetHostedToolsAsync(ct); // one request an hour, free
        var tools = new List<Tool> { lookupOrderTool };    // your own
        tools.AddRange(hosted.Select(t => t.ToTool()));

        var mark = conversation.Count;
        try
        {
            for (var round = 0; round < 4; round++) // each round is a charged chat call
            {
                var resp = await account.ChatAsync(new ChatRequest { Messages = conversation.GetMessages(), Tools = tools }, ct);
                conversation.Add(resp.ToMessage());
                if (resp.ToolCalls is not { Count: > 0 } calls)
                {
                    return resp.Response; // the answer
                }
                foreach (var call in calls)
                {
                    if (call.Function.Name == "lookup_order")
                    {
                        conversation.Add(Message.ToolResult(call, LookupOrder(call)));
                        continue;
                    }
                    // A hosted tool. A refusal is thrown: the call did not run, and a tool call with
                    // no result would be refused next time, so the catch below takes the turn back.
                    conversation.Add(await account.RunToolCallAsync(call, ct));
                }
            }
        }
        catch
        {
            conversation.Truncate(mark);
            throw;
        }
        conversation.Truncate(mark);
        throw new InvalidOperationException("no answer after 4 rounds of tool calls");
    }

    private static string LookupOrder(ToolCall call) => "";

    private static async Task CallingATool(Account account, CancellationToken ct)
    {
        using var args = JsonDocument.Parse("""{"items":[{"name":"feta cheese","grams":50}]}""");
        var output = await account.CallHostedToolAsync("plexon_nutrition", args.RootElement.Clone(), ct);
        Console.WriteLine(output.Text);              // what the model would read
        var data = output.StructuredContent;         // the same answer as JSON, or null
    }

    // Answering in a JSON schema.
    private static async Task StructuredOutput(Account account, Conversation conversation, CancellationToken ct)
    {
        using var doc = JsonDocument.Parse("""
            {"type":"object","properties":{"status":{"type":"string"},"eta_days":{"type":"integer"}},"required":["status","eta_days"],"additionalProperties":false}
            """);
        var request = new ChatRequest
        {
            Messages = conversation.GetMessages(),
            ResponseFormat = ResponseFormat.JsonSchema("order_status", doc.RootElement.Clone()), // strict: false for a looser match
        };

        ChatResponse resp;
        try
        {
            resp = await account.ChatAsync(request, ct);
        }
        catch (PlexonSchemaMismatchException e)
        {
            // e.Response: served and charged, but not a match.
            foreach (var p in e.Problems)
            {
                Console.Error.WriteLine($"schema: {p}"); // e.g. (root): missing required property "eta_days"
            }
            throw;
        }
        var status = resp.Deserialize(MyContext.Default.OrderStatus);
    }

    private static void ChoosingTheDelivery(JsonElement schema)
    {
        var everyCallAsFormat = ResponseFormat.JsonSchema("order_status", schema, delivery: Delivery.Format); // response_format on every call
        var everyCallAsTool = ResponseFormat.JsonSchema("order_status", schema, delivery: Delivery.Tool); // the answer tool on every call
    }

    private static void TheMends(ChatResponse resp)
    {
        foreach (var m in resp.Mends) // empty when nothing was mended
        {
            Console.WriteLine($"mended: {m.Kind}, {m.Count} places"); // MendKind.Edges, MendKind.NullStrings
        }
    }

    private static async Task RepairCalls(Account account, Conversation conversation, ResponseFormat format, CancellationToken ct)
    {
        var request = new ChatRequest { Messages = conversation.GetMessages(), ResponseFormat = format, MaxRepairCalls = 2 };
        try
        {
            var resp = await account.ChatAsync(request, ct);
            var credits = resp.Metered?.Credits ?? 0;
            foreach (var a in resp.Repairs) // oldest first
            {
                credits += a.Response.Metered?.Credits ?? 0;
                Console.Error.WriteLine($"missed: {string.Join("; ", a.Problems)}");
            }
            Console.WriteLine($"{resp.Repairs.Count + 1} calls, {credits:0.####} credits");
        }
        catch (PlexonSchemaMismatchException e)
        {
            // still a miss after every repair call: e.Response is the last answer, e.Response.Repairs the earlier ones
        }
        catch (PlexonRepairFailedException e)
        {
            // a repair call failed (e.InnerException): e.Response is the last answer served
        }
    }

    private static async Task AnAnswerOnAStream(Account account, ChatRequest request, CancellationToken ct)
    {
        await using var stream = await account.ChatStreamAsync(request, ct);
        await foreach (var ev in stream.WithCancellation(ct))
        {
            if (ev.Type == ChatEventType.Content)
            {
                Console.Write(ev.Text); // the document as it is written, not yet checked
            }
        }
        var resp = await stream.CollectAsync(ct); // read, mended, checked, repaired
    }

    private static ChatRequest NoToolThisTurn(Tool tool) => new()
    {
        Messages = [Message.UserText("What is the weather in Athens right now?")],
        Tools = [tool],
        ToolChoice = ToolChoice.None,
    };

    // Errors.
    private static async Task Errors(Account account, ChatRequest request, CancellationToken ct)
    {
        try
        {
            var resp = await account.ChatAsync(request, ct);
        }
        catch (PlexonException ex) when (ex.Key == ErrorKey.CreditsExhausted)
        {
            // top up the account or the pool
        }
        catch (PlexonException ex) when (ex.Key == ErrorKey.CreditsInUse)
        {
            // calls still running hold the credits: try again shortly
        }
        catch (PlexonException ex) when (ex.Key == ErrorKey.ContextWindowExceeded)
        {
            // the conversation is too long: condense it or start a new one
        }
        catch (PlexonException ex) when (ex.Retryable)
        {
            await Task.Delay(ex.RetryAfter > TimeSpan.FromSeconds(1) ? ex.RetryAfter : TimeSpan.FromSeconds(1), ct);
        }
    }

    // A named registration for Plexon with no resilience handler. ClientTests.ReadmeHttpClientSampleRuns
    // runs this one.
    internal static void NamedHttpClient(SampleBuilder builder)
    {
        builder.Services.AddHttpClient("plexon"); // no AddStandardResilienceHandler here

        builder.Services.AddSingleton(sp => new PlexonClient(
            builder.Configuration["Plexon:CompanyKey"]!,
            new PlexonClientOptions { HttpClient = sp.GetRequiredService<IHttpClientFactory>().CreateClient("plexon") }));
    }

    // Money.
    private static async Task Money(PlexonClient client, CancellationToken ct)
    {
        var company = await client.GetCompanyAsync(ct);
        Console.WriteLine($"{company.Balance.Usd} {company.Pool.Usd}"); // the reserve and the pool

        // Move 20 dollars from the reserve to the pool. The key makes a resend safe.
        await client.TopUpPoolAsync(Usd.Dollars(20), new MoveOptions { Note = "November", IdempotencyKey = "pool-2026-11" }, ct);

        // From your id to Plexon's, then an account's history.
        var info = await client.FindAccountAsync("cust-4821", ct);
        await foreach (var m in client.GetAccountHistoryAsync(info.Id, cancellationToken: ct))
        {
            Console.WriteLine($"{m.CreatedAt} {m.Kind} {m.Task} {m.Amount.Microcredits}");
        }
    }

    // Desktop access.
    private static async Task DesktopAccessSample(PlexonClient client, string salesGroupId, CancellationToken ct)
    {
        // On, with at most 500 dollars a month for the desktop app and 20 for each person in no group.
        var access = await client.SetDesktopAccessAsync(new DesktopChange()
            .Enabled(true)
            .MonthlyShare(Usd.Dollars(500))
            .MemberAmount(Usd.Dollars(20)), ct);
        Console.WriteLine($"{access.DesktopThisMonth.Credits} {access.SoftwareThisMonth.Credits}");

        // A change names only what it changes: this one empties the share and keeps the rest.
        await client.SetDesktopAccessAsync(new DesktopChange().NoMonthlyShare(), ct);

        // The sales group gets 50 dollars each. ClearGroupAmountAsync makes it follow the company amount again.
        await client.SetGroupAmountAsync(salesGroupId, Usd.Dollars(50), ct);

        await foreach (var m in client.GetDesktopMembersAsync(new DesktopMembersQuery { GroupId = salesGroupId }, ct))
        {
            Console.WriteLine($"{m.Email} {m.AmountFrom} {m.Drawn.Credits} {m.Left.Credits}");
        }

        // Only what the desktop app drew from the pool.
        await foreach (var e in client.GetPoolUsageAsync(new PoolUsageQuery { Use = PoolUse.Desktop }, ct))
        {
            Console.WriteLine($"{e.CreatedAt} {e.UserEmail} {e.Amount.Credits}");
        }
    }

    // Options.
    private static void Options(string key, HttpMessageHandler myHandler)
    {
        using var client = new PlexonClient(key, new PlexonClientOptions
        {
            BaseUrl = "http://localhost:8080",        // another server
            UserAgent = "acme-helpdesk/1.4",
            IdleTimeout = TimeSpan.FromMinutes(1),    // zero or less turns the check off
            HttpMessageHandler = myHandler,           // or HttpClient = myClient, not both
        });
    }

    // Text from a document or a picture.
    private static async Task TextFromADocument(Account account, CancellationToken ct)
    {
        var data = await File.ReadAllBytesAsync("lab-report.pdf", ct);
        try
        {
            var doc = await account.OcrAsync(new OcrRequest { File = data, FileName = "lab-report.pdf", MaxChars = 20000 }, ct);
            Console.WriteLine($"{doc.PageCount} pages");
            Console.WriteLine(doc.Text);
        }
        catch (PlexonToolException e)
        {
            Console.WriteLine($"The file could not be read: {e.Message}"); // nothing was charged
        }
    }

    // Your company's knowledge.
    private static async Task KnowledgeStoreAndUpload(PlexonClient client, CancellationToken ct)
    {
        var store = await client.CreateKnowledgeStoreAsync("Kayak Club Handbook",
            new KnowledgeStoreChange()
                .Slug("kayak-club")
                .Description("Prices, safety rules and the season calendar.")
                .Aliases("handbook"), ct);

        await using var file = File.OpenRead("price-list.md");
        var doc = await client.UploadKnowledgeDocumentAsync(store.Id, new KnowledgeUpload
        {
            File = file,
            FileName = "price-list.md", // the extension picks the reader when the server knows it
            Path = "rentals",           // a folder inside the store, optional
        }, ct);
        Console.WriteLine($"{doc.Id} {doc.Status} {doc.Passages} {doc.Unchanged}");
    }

    // Replacing a store's documents.
    private static async Task KnowledgeReplace(PlexonClient client, KnowledgeStore store, CancellationToken ct)
    {
        var removed = await client.EmptyKnowledgeStoreAsync(store.Id, ct);
        Console.WriteLine($"{removed} documents removed");
        foreach (var name in new[] { "handbook.md", "price-list.pdf" })
        {
            await using var file = File.OpenRead(name);
            await client.UploadKnowledgeDocumentAsync(store.Id, new KnowledgeUpload { File = file, FileName = name }, ct);
        }
    }

    // When an upload is refused.
    private static async Task KnowledgeNotUtf8(PlexonClient client, KnowledgeStore store, CancellationToken ct)
    {
        var data = await File.ReadAllBytesAsync("timokatalogos.txt", ct);
        KnowledgeDocument doc;
        try
        {
            doc = await client.UploadKnowledgeDocumentAsync(store.Id, new KnowledgeUpload { File = new MemoryStream(data), FileName = "timokatalogos.txt" }, ct);
        }
        catch (PlexonKnowledgeNotUtf8Exception)
        {
            doc = await client.UploadKnowledgeDocumentAsync(store.Id, new KnowledgeUpload
            {
                File = new MemoryStream(data), // the first try read the stream to its end
                FileName = "timokatalogos.txt",
                Encoding = "windows-1253",     // what the person said
            }, ct);
        }
    }

    private static async Task KnowledgeTooLarge(PlexonClient client, KnowledgeStore store, KnowledgeUpload upload, CancellationToken ct)
    {
        try
        {
            await client.UploadKnowledgeDocumentAsync(store.Id, upload, ct);
        }
        catch (PlexonException ex) when (ex.Key == ErrorKey.KnowledgeFileTooLarge)
        {
            Console.Error.WriteLine($"{ex.Message} (limit {ex.LimitName})");
        }
    }

    // Moving from an OpenAI vector store.
    private static async Task KnowledgeImport(PlexonClient client, string openAiKey, CancellationToken ct)
    {
        var import = new OpenAiImport { ApiKey = openAiKey, VectorStoreId = "vs_abc123", Prune = true };
        var res = await client.ImportOpenAiVectorStoreAsync(import, ct);
        for (var tries = 0; !res.Done && res.Imported > 0 && tries < 5; tries++)
        {
            res = await client.ImportOpenAiVectorStoreAsync(import, ct); // picks up where the last run stopped
        }
        Console.WriteLine($"{res.Imported} {res.Skipped} {res.Failed.Count} {res.RemovedUpstream}");
    }

    // Downloading a store.
    private static async Task KnowledgeDownload(PlexonClient client, KnowledgeStore store, CancellationToken ct)
    {
        await using var zip = File.Create("kayak-club.zip");
        var bytes = await client.DownloadKnowledgeStoreAsync(store.Id, zip, ct);
        Console.WriteLine($"{bytes} bytes");
    }

    // Searching and reading.
    private static async Task KnowledgeSearchAndRead(PlexonClient client, CancellationToken ct)
    {
        var account = client.Account("cust-4821");
        var found = await account.KnowledgeSearchAsync(new KnowledgeSearchRequest
        {
            Query = "How much is a single kayak for an hour?",
            Queries = ["single kayak hourly price"],
            Stores = ["kayak-club"],
            MaxResults = 5,
        }, ct);
        foreach (var hit in found.Results)
        {
            Console.WriteLine($"{hit.Score} {hit.Document} {string.Join(" > ", hit.Path)} {hit.Text}");
        }
        Console.WriteLine(found.Metered?.Credits ?? 0); // 0.1

        var around = await account.KnowledgeReadAsync(new KnowledgeReadRequest { Ref = found.Results[0].Ref, Before = 1, After = 1 }, ct);
        foreach (var p in around.Passages ?? [])
        {
            Console.WriteLine(p.Text);
        }
    }

    // Passages with the question.
    private static async Task KnowledgeWithTheQuestion(Account account, Conversation conversation, CancellationToken ct)
    {
        var resp = await account.ChatAsync(new ChatRequest
        {
            Messages = conversation.GetMessages(),
            Knowledge = new KnowledgeAsk { Stores = ["kayak-club"] },
        }, ct);
        foreach (var p in resp.Knowledge?.Passages ?? [])
        {
            Console.WriteLine($"{p.Store} {p.Document} {string.Join(" > ", p.Path)}");
        }
    }
}

/// <summary>
/// The <c>builder</c> of the registration sample: the two members of an ASP.NET Core or a generic
/// host builder it uses, without a host.
/// </summary>
internal sealed class SampleBuilder(IConfiguration configuration)
{
    public IServiceCollection Services { get; } = new ServiceCollection();

    public IConfiguration Configuration { get; } = configuration;
}

// Answering in a JSON schema: the types of the decode sample (outside the class ReadmeSamples).
internal sealed class OrderStatus
{
    [JsonPropertyName("status")] public string Status { get; set; } = "";
    [JsonPropertyName("eta_days")] public int EtaDays { get; set; }
}

[JsonSerializable(typeof(OrderStatus))]
internal sealed partial class MyContext : JsonSerializerContext;
#pragma warning restore IDE0059, IDE0051, IDE0060, CS0168, CS0219
