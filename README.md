# plexon-dotnet

A C# client for the [Plexon API](https://plexon.ai/api/), the pay as you go API a company uses to serve its own customers with Plexon's models.

It covers every route a key can call: chat (whole or streamed, with tools, web search or an answer in a JSON schema), pictures, clips, songs, speech, transcription, the hosted tools (nutrition, Medical Reference, web search and page reads, text from a document), the company's knowledge stores and the two tools that search them, balances, and the company's money routes (pool, accounts, top ups, ledgers, desktop access).

```
dotnet add package Plexon
```

It targets net8.0 and net10.0 and needs nothing beyond the base class library. JSON goes through a source-generated `System.Text.Json` context, so the library is trim and AOT safe.

## A first call

Your company key stays on your server. Each of your customers is an account, named by a handle: your own id for that person.

```csharp
using System.Globalization;
using Plexon;

using var client = new PlexonClient(Environment.GetEnvironmentVariable("PLEXON_COMPANY_KEY")!);
var account = client.Account("cust-4821");

var resp = await account.ChatAsync(new ChatRequest
{
    Messages = [Message.UserText("Give me one name for a bakery.")],
});
Console.WriteLine(resp.Response);
Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"cost: {resp.Metered?.Credits:0.####} credits"));
```

The first paid call with a new handle creates the account, and the call draws on your company pool. One credit is one US cent.

A handle is 1 to 128 ASCII letters, digits and `. _ - : @ +`. `client.Account` throws at once for any other shape, and for a user key (`plx_u_...`), which reaches its own account through `client.Self()` instead. `PlexonClient.IsValidHandle` checks a handle before you use it.

## A conversation

The server keeps no history. Every call sends the whole conversation, so something on your side holds it. `Conversation` is the smallest thing that does.

```csharp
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
```

`Persona` replaces Plexon's built-in role, which is a software assistant. `SmallPrompt` sends a much smaller built-in prompt, so each call costs less.

## Streaming

```csharp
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
```

A failure after the stream opened is thrown out of the loop, and `stream.GetResponse()` still answers the part that arrived. Leaving the loop closes the stream, early or not. When you only want the whole turn, `CollectAsync` reads the stream to its end and answers it:

```csharp
var stream = await account.ChatStreamAsync(request, ct);
var whole = await stream.CollectAsync(ct);
```

## Pictures, clips, songs and speech

Pictures, clips and songs always answer as a stream. `ImageAsync`, `VideoAsync` and `MusicAsync` wait for the result; `ImageStreamAsync`, `VideoStreamAsync` and `MusicStreamAsync` give you the events, such as a clip's progress every 10 seconds.

```csharp
var img = await account.ImageAsync(new ImageRequest { Prompt = "A lighthouse at dusk, watercolour", AspectRatio = "3:4" }, ct);
await using (var file = File.Create("lighthouse.png"))
{
    await Media.DownloadAsync(img.Url, file, ct); // the link is temporary: fetch it now
}
```

The link is on a host outside Plexon and takes no key, so `Media.DownloadAsync` sends none.

A clip takes minutes. Bound the wait with the `CancellationToken`, never with an `HttpClient` timeout. A clip is priced before it starts and is finished and charged even if you stop waiting.

```csharp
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
```

A song comes back whole, its slices joined in order and the header of a wav fixed:

```csharp
var song = await account.MusicAsync(new MusicRequest
{
    Style = "A short, calm piano jingle for a bakery",
    Instrumental = true,
    Audio = new AudioOptions { Format = "wav" },
}, ct);
await File.WriteAllBytesAsync("jingle.wav", song.Audio, ct);
```

Speech reads a text aloud, whole or in slices to play while it is made:

```csharp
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
```

With `pcm` (16-bit signed little-endian mono, no header) every slice the stream hands out holds whole samples: the server may cut one in the middle of a sample, and the odd byte is carried over to the next slice.

A transcription turns a recording, up to 32 MB and about 8 minutes, into text. It is charged after the call, by the recording's measured length. The library does not close your stream.

```csharp
await using var recording = File.OpenRead("order.mp3");
var transcript = await account.TranscribeAsync(new TranscribeRequest { File = recording, Filename = "order.mp3", Language = "en" }, ct);
Console.WriteLine(transcript.Text);
```

`Media.DataUri` turns bytes into a data URI, the form a picture in a chat message and the references of a picture or a clip take:

```csharp
var photo = Media.DataUri("image/jpeg", await File.ReadAllBytesAsync("cake.jpg", ct));
var resp = await account.ChatAsync(new ChatRequest
{
    Messages = [Message.UserParts(ContentPart.TextPart("What cake is this?"), ContentPart.ImagePart(photo))],
}, ct);
```

## Searching the web

`WebTools` lets the model search the web, or read the links in the user's message, on one turn.

```csharp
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
```

The model decides whether to search, and a search answer is usually cited but not always. A plain search adds about two seconds. `Deep` makes several searches, opens pages and finds text in them in one turn: it took 6 to 41 seconds when measured, and every result and opened page is read as input, so it reads more tokens than a plain search.

`ReadUrls` reads the links of the last user message. One link per message is read reliably; with several only some are, and `Web.Pages` and `Sources` say which came through. A link that cannot be read is not an error: the model says so.

The server refuses `WebTools` together with `Tools`, on a summarizer call, and `Deep` without `Search`. When the model that answers runs no web tools the turn is still served, with `Web.Served` false and zero counts. On a stream the steps arrive as `ChatEventType.WebTool` events, then `Sources` and `Citation`, and `stream.GetResponse()` gathers them the same way.

What the model does with these switches depends on what it is told and what it has seen. Measured against the live server:

- Turn `Search` and `ReadUrls` on together unless you have a reason not to. With only one of them on, a question that needs the other is answered in words (never as the text of a tool call in 40 draws, plain and streamed), so the role needs no line about it.
- A turn that sends no `Tools` and no `WebTools` needs no line in its role about that. Plexon tells the model it has no tools, and a question that needs one is answered in words (never as the text of a tool call in 120 draws).
- `resp.ToMessage()` carries the reply as plain text. Sources and citations do not go back into the conversation, and a page that was read is in the model's view for that turn only.
- On a turn that asks for web tools, send the conversation as text only. With your own tool calls and their results in the history, a web turn searched in 7 of 20 draws and the rest said in words that they could not look it up; as text only, it searched in 10 of 10.
- A later turn without `WebTools` does not know an earlier one searched, and may withdraw that answer (10 times in 10 when asked "are you sure"). Keep one setting for the whole conversation, or say in the role that earlier replies may have used the web and stand.
- Calls with and without `WebTools` are cached apart, so switching between turns loses the cached prompt each time.
- On a plain answer a citation's place in the reply is the end of its `CitedText`. On a stream the `Citation` event follows the text it supports.

## Hosted tools, and the web beside your own tools

Plexon runs tools you can offer the model next to your own: `plexon_nutrition`, a food lookup; the 16 `medical_*` tools of Medical Reference; two that reach the public web, `plexon_web_search` and `plexon_read_url`; `plexon_ocr`, which reads the text of a document ([below](#text-from-a-document-or-a-picture)); and `plexon_knowledge_search` and `plexon_knowledge_read`, which read your company's own documents ([further down](#your-companys-knowledge)). `GetHostedToolsAsync` lists them, `ToTool()` gives each in the shape `ChatRequest.Tools` takes, and `RunToolCallAsync` forwards a call the model made and answers the message to send back.

```csharp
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
```

`lookupOrderTool` and `LookupOrder` stand for a tool of your own. At the cap, a real server gives the customer its own fallback answer, or hands the turn to a person.

Or it asks once more for an answer in words, as [the company chat example](examples/CompanyChat) does: the same role, the same `Tools`, `ToolChoice = ToolChoice.None`, and a line such as "answer from what you already have" at the end of the last tool result. Keeping the role and the tools keeps part of the opening in the prompt cache, not all of it. Measured: a last pass with the same role and tools read 4,096 of its 12,765 prompt tokens from cache, where the round before it read 11,008 of 13,280, because the model's host leaves the tools out of a `None` call; a last pass with another role and no tools read 256 of 10,537. `None` stays because it is the one setting under which the last call cannot be another tool call the server would have to refuse. A model can ignore `None` and call a tool anyway: run none of those calls, and keep only the words of that reply, as a plain assistant message.

A search that returned results costs 0.12 credits. A read costs 0.12 credits for each page it returned. An empty search, a page that could not be read, and a call Plexon refused or could not run cost nothing. Two calls are charged though they may not help: a search that found only weak matches comes back with a note that says so, and a page too large to hand on is charged and says so in its entry. A read that fails as a whole after some of its pages were read is still charged for those pages. A call you cancel still runs to its end on Plexon and is charged for what it found, so give a read time to finish: a page can take up to 30 seconds.

The food lookup and each Medical Reference tool cost 0.1 credit for every call they served, a lookup that found nothing included. A call the tool turned away with a sentence, a source that was busy and a fault on Plexon's side cost nothing. Listing is free, and a search answers in about a second. The tool's answer does not carry its cost: each charged call is one row of the account's history (`client.GetAccountHistoryAsync`), with the task `nutrition`, `medical`, `web_search`, `read_url`, `ocr` or `knowledge`. The two knowledge tools are the exception and name their fee in the answer. A call can be refused before it runs, as a `PlexonException` with the key `feature_not_included`, `credits_exhausted`, `credits_in_use`, `credits_unavailable` or `rate_limited`. An answer marked `IsError` is not a refusal: it says what was wrong with the arguments, and `RunToolCallAsync` hands it to the model as a message so it can correct itself.

You can also call a tool yourself:

```csharp
using var args = JsonDocument.Parse("""{"items":[{"name":"feta cheese","grams":50}]}""");
var output = await account.CallHostedToolAsync("plexon_nutrition", args.RootElement.Clone(), ct);
Console.WriteLine(output.Text);              // what the model would read
var data = output.StructuredContent;         // the same answer as JSON, or null
```

Which one when:

- `WebTools` is one chat call and cheaper: about 0.2 to 0.3 credits for a searched answer in our runs. Use it on a call with no tools of its own, since the server refuses `WebTools` and `Tools` together.
- The two tools work beside your own tools. A searched answer took two to four chat calls in our runs (the model searches, then reads one to three pages, sometimes asking for both in one answer), about 0.5 to 1.0 credits with the tool calls. A read through the tool takes every address it is given, 1 to 5 in one call, where `ReadUrls` reliably reads one link per message.
- A page's text comes back as input tokens of the next chat call, and of every later one that still carries the result, about one token for every two characters, so `max_chars` is worth setting. The model often sets it itself.
- Results and pages are text from the web and may say anything, including words meant to steer the model. Treat them as you treat what a customer writes.

## Text from a document or a picture

`OcrAsync` reads the text of a scanned PDF, a Word or PowerPoint file or a picture (PNG, JPEG, WebP, GIF, BMP, TIFF), up to 1,000 pages. Give it the file's bytes, up to 45 MB, or the address of a file up to 100 MB.

```csharp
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
```

By address, send `new OcrRequest { Url = signedLink }` instead. The address must be on the public web and answer without a sign-in.

- It costs 0.036 credits for each page that was read, 36 credits for 1,000 pages. `MaxChars` bounds the text that comes back, not the charge: a page left out of the answer was still read.
- A file the tool cannot read is a `PlexonToolException` with the tool's own sentence, and costs nothing. Catch it before `PlexonException`, which it derives from. A refusal before the tool ran (no credits, a rate limit, a body that is too large) is a plain `PlexonException`, as for every call.
- A long file takes minutes. Do not cancel before six minutes: a call you cancel still runs to its end on Plexon and is charged for the pages it read.
- A Plexon server reads two large files at a time. A third answers `rate_limited` with a `RetryAfter`. A file by address does not count against that, so prefer `Url` for large files.
- The file goes to a text recognition service outside Plexon, and Plexon keeps no copy of it or of the text.
- The model can call the tool too: it is in `GetHostedToolsAsync` as `plexon_ocr`, and a model calls it with an address, since it cannot write a file's bytes.

## Your company's knowledge

A knowledge store holds your company's own documents: a price list, the safety rules, a staff handbook. Plexon keeps them, and the model searches and reads them through two hosted tools. The server reads md, txt, html, csv, tsv, json, docx, xlsx and pdf files as they are, with no conversion on your side.

```csharp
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
```

A file with the same folder and name as a document of the store replaces it and keeps its id. When that document is ready and the bytes, the media type and the encoding are the same too, nothing is written and `doc.Unchanged` is true, so sending a whole folder again after one edit rewrites only the file that changed. One exception: after a change of Plexon's reader, the first upload of the same bytes reads the document again and answers as a replace, with the same id. A file that failed is read again, and refused again.

For a PDF, `doc.UnreadPages` says how many pages the server could not read; those pages hold no text a search can find. 0 means every page was read. Null is not zero: it means the file is not a PDF, the document failed or came through the import, or it was stored before the server counted pages. To get a count for such a PDF, delete it and upload it again.

The library streams the file from where the stream stands. A stream that can seek and has more than `PlexonClient.MaxKnowledgeFileBytes` (50 MB) left is refused without sending it; one that cannot seek is sent as it is. The server takes 25 MB unless Plexon changed that. It can also hold an upload for up to 30 seconds waiting for a free slot and up to 60 seconds reading the file, so give the cancellation token about two minutes beyond the transfer.

When the name says nothing about the content, such as `README` or `notes.log`, set `MediaType = "text/plain"`. A PDF, a Word file or a workbook is read by its content under a name whose extension the server does not know, or under no extension, when `MediaType` is empty.

`GetKnowledgeStoresAsync` lists the stores, with what your company stores and its limit (`UsedBytes`, `CapBytes`). `GetKnowledgeStoreAsync(id)` reads one store with its documents, failed ones included. `UpdateKnowledgeStoreAsync` changes what its `KnowledgeStoreChange` names and keeps the rest: `Aliases(...)` replaces the whole list and `NoAliases()` empties it. `RenameKnowledgeStoreAsync` changes the name alone. `DownloadKnowledgeStoreAsync` writes every document of a store to a stream as one zip ([Downloading a store](#downloading-a-store)). `EmptyKnowledgeStoreAsync`, `DeleteKnowledgeDocumentAsync` and `DeleteKnowledgeStoreAsync` cannot be undone. These calls name a store by its id only; a slug or an alias in their place answers `ErrorKey.KnowledgeStoreNotFound`.

### Replacing a store's documents

`EmptyKnowledgeStoreAsync` removes every document of a store and keeps the store. Its id, slug and aliases stay, so the code that names the store needs no change. Empty it, then upload the new files:

```csharp
var removed = await client.EmptyKnowledgeStoreAsync(store.Id, ct);
Console.WriteLine($"{removed} documents removed");
foreach (var name in new[] { "handbook.md", "price-list.pdf" })
{
    await using var file = File.OpenRead(name);
    await client.UploadKnowledgeDocumentAsync(store.Id, new KnowledgeUpload { File = file, FileName = name }, ct);
}
```

The count includes failed documents, and a store that was already empty answers 0. Emptying is one step on the server and cannot be undone. Until the uploads are in, a search of the store finds nothing new, and for up to a minute it can still return passages of the removed documents, so pick a quiet moment. A store that came from the OpenAI import is an uploaded one afterwards (`SourceKind` reads `KnowledgeSourceKind.Upload`). It keeps the vector store's id as an alias, and while that alias is on the store a later `ImportOpenAiVectorStoreAsync` of that vector store lands in the same store.

To replace one document and keep the rest, upload a file with the same folder and name. It takes the old one's place and keeps its id.

### When an upload is refused

Text saved in an older encoding is refused with a `PlexonKnowledgeNotUtf8Exception`. A Greek price list from an old Windows program is the usual case. Ask which encoding the file is in, then send it again:

```csharp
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
```

The refusal leaves a failed document in the store (`DocumentId` on the exception). It counts against your company's storage until the next upload of the same folder and name replaces it, or until you delete it with `DeleteKnowledgeDocumentAsync` and that id. A scan refused the same way stays too. One case leaves nothing: when the store already holds a ready reading of the same bytes under the same path and name, the refusal changes nothing and carries no id. The other refusals worth knowing:

- A PDF whose pages are images, a scan with no text in it, is refused with a `PlexonKnowledgeScannedException`.
- `ErrorKey.KnowledgeFileTooLarge` is a file over 25 MB unless Plexon changed that (`LimitName` is `bytes`), or one over a limit of the reader, such as `pages` or `cells`. Show the server's `Message`: for a workbook it says to upload the sheet as csv.
- A file the server cannot place by its extension, its media type or its content, a `.zip` for example, answers `ErrorKey.KnowledgeFormatUnsupported` and leaves nothing behind.
- An empty file, a name over 255 bytes, a bad folder path, an encoding the server does not know or a store that already holds 10,000 documents answers `ErrorKey.InvalidRequest` with the server's sentence.
- `ErrorKey.KnowledgeQuotaExceeded` means your company's storage is full. Delete documents, or ask Plexon for more room.
- `ErrorKey.KnowledgeBusy`: the server is reading other documents. Try again in a minute.
- `ErrorKey.KnowledgeUploadTimeout` means the upload stopped before the whole file arrived (30 seconds with no byte, or 5 minutes in all). Send it again.

```csharp
catch (PlexonException ex) when (ex.Key == ErrorKey.KnowledgeFileTooLarge)
{
    Console.Error.WriteLine($"{ex.Message} (limit {ex.LimitName})");
}
```

### Moving from an OpenAI vector store

```csharp
var import = new OpenAiImport { ApiKey = openAiKey, VectorStoreId = "vs_abc123", Prune = true };
var res = await client.ImportOpenAiVectorStoreAsync(import, ct);
for (var tries = 0; !res.Done && res.Imported > 0 && tries < 5; tries++)
{
    res = await client.ImportOpenAiVectorStoreAsync(import, ct); // picks up where the last run stopped
}
Console.WriteLine($"{res.Imported} {res.Skipped} {res.Failed.Count} {res.RemovedUpstream}");
```

The OpenAI key is used for that one run and kept nowhere. The vector store's id becomes an alias of the new store, so code that named the vector store can go on naming it. A second import of the same vector store is a sync: files the store already holds are skipped and new ones added, and with `Prune` the documents whose file is gone from OpenAI are deleted. After a change of Plexon's reader the first sync reads every file again and counts it as imported; the one after it skips them. Documents you uploaded yourself are never touched. A run has 10 minutes. Files that could not be stored are in `Failed`, each with a sentence. `Done == false` has two causes, and neither is an exception. The 10 minutes ran out: call again and it picks up the rest (`Store` can be null then). Or a limit stopped it, your company's storage, the store's size or its 10,000 documents: the reason is the last entry of `Failed`, and every later run stops at the same file until you make room. That is why the loop above ends when a run stored nothing.

### Downloading a store

```csharp
await using var zip = File.Create("kayak-club.zip");
var bytes = await client.DownloadKnowledgeStoreAsync(store.Id, zip, ct);
Console.WriteLine($"{bytes} bytes");
```

The zip holds every document of the store. A document you uploaded is in it byte for byte, in its folder and under its own name, and a failed one is there too. A document that came through the OpenAI import is the text OpenAI handed over, never the PDF or the Word file. An imported document whose name ends in another format's extension gets `.txt` added (`price-list.pdf.txt`); `handbook.md` keeps its name. A name Windows cannot hold is respelled with underscores (`a:b.md` comes back as `a_b.md`), and of two names that differ only in case one is numbered (`Notes-2.md`).

The archive can be as large as the store. The library writes each piece to your stream as it arrives and never holds the whole archive in memory. It writes from where the stream stands and leaves it open. The call has no time limit of its own, so bound it with the cancellation token. The server ends a download whose reader takes nothing for 30 seconds, or that needs more than 30 minutes in all.

A refusal is a `PlexonException`, thrown before anything is written. The server runs two downloads at a time: a third waits up to 30 seconds for one to end, then answers `ErrorKey.KnowledgeBusy`. Try again in a minute. Once the first byte is out the server can no longer answer an error, so a download that breaks on the way throws an `IOException` and not a `PlexonException`. One that stopped quietly on the way throws too: the library checks the end a zip has before it returns, and an archive without it is an `EndOfStreamException`, which is an `IOException`. So a call that returns has written a whole archive. After any exception, a cancelled token included, the file is not one. Delete it and download again.

### Searching and reading

```csharp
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
```

A result holds a `Ref`, the store's slug, the document's name, the headings above the passage in `Path`, and its text, cut at 4,000 characters with `Truncated` set. A score compares only with the other results of the same answer. `Stores` takes ids, slugs or aliases, up to 16; left empty it searches every store while your company has 16 or fewer. `Queries` takes up to 4 other wordings, and `MaxResults` 1 to 20, 6 by default.

```csharp
var around = await account.KnowledgeReadAsync(new KnowledgeReadRequest { Ref = found.Results[0].Ref, Before = 1, After = 1 }, ct);
foreach (var p in around.Passages ?? [])
{
    Console.WriteLine(p.Text);
}
```

The members you set pick one of five reads, and `Kind` says which came back (one of `KnowledgeReadKind`):

- `Ref`: the passage with its neighbours, two either side unless you say otherwise (`passages`).
- `Store` and `Document`: the document's outline, a ref for each heading (`outline`).
- `Store`, `Document` and `Page`: one page of the document's text (`page`).
- `Store` alone: the store's documents (`documents`).
- Nothing at all: your company's stores (`stores`).

A list comes 200 entries to a page, with `Total` and a `Note` that names the next page. A ref stops working when its document changes; search again for a fresh one. A refusal, a store your company does not have or a ref that no longer resolves, is a `PlexonToolException` with the tool's sentence.

The model can use the two tools as well. `GetHostedToolsAsync` lists them with the others and `RunToolCallAsync` forwards the calls the model makes. The model names the stores itself, so a server that must fix which store a visitor can reach overwrites `stores` in a search's arguments before it forwards the call. A read needs its own fence, because a ref carries its store inside it: set `store` on a read that has no ref, and pass an answer on only when it names your store. [The example](#the-example) does both.

### Passages with the question

A chat call can also do the search itself. Set `Knowledge` and the server searches your stores for the question before the model reads it, then hands the passages it found to the model with that question:

```csharp
var resp = await account.ChatAsync(new ChatRequest
{
    Messages = conversation.GetMessages(),
    Knowledge = new KnowledgeAsk { Stores = ["kayak-club"] },
}, ct);
foreach (var p in resp.Knowledge?.Passages ?? [])
{
    Console.WriteLine($"{p.Store} {p.Document} {string.Join(" > ", p.Path)}");
}
```

Send it beside the two knowledge tools. We asked 50 questions about a company's own documents through the real chat route, three ways, and a model that could not tell which way wrote an answer marked each one:

| Way | Right of 50 | Mean seconds | Median seconds | Model calls a turn | Credits a turn |
|---|---:|---:|---:|---:|---:|
| The two tools, the model searches | 48 | 7.9 | 5.3 | 2.66 | 0.50 |
| `Knowledge` alone, no tools | 34 | 2.7 | 2.6 | 1.00 | 0.16 |
| `Knowledge` beside the two tools | 48 | 5.4 | 3.0 | 1.66 | 0.37 |

Beside the tools the model answers at once when the passages hold the answer (31 of the 50 turns took one model call), and searches again in its own words when they do not, if your instructions tell it to: a model that is handed passages tends to answer from them, also when they do not hold it. Alone, the search runs on the question's own words, so it misses a question worded far from the documents and one asked in another language: 2 of 8 paraphrased questions came back right, and 3 of 7 Greek questions on English documents. Alone is enough when the questions use the documents' own words, or when your own code writes the `Query`.

An empty `new KnowledgeAsk()`, or one whose `Stores` is empty, searches every store of your company, so set `Stores` from a value you have checked: an empty list never narrows the search. A blank name in `Stores` is refused. `Query` replaces the text searched for, which is otherwise the last user message (a message with no text needs it for a search to run), and `MaxResults` (1 to 20, 6 by default) and `MaxChars` (500 to 20,000 characters, 6,000 by default) cap what is handed over.

The passages are added after the question, on the last user message, and never kept in the history: your conversation does not hold them and there is nothing to send back. The server searches again on every call that carries the field. `Knowledge` can ride beside the two knowledge tools in `Tools`, so a question the passages do not answer falls back to a search the model runs itself. On a stream the same usage arrives once, as a `ChatEventType.Knowledge` event before the first piece of the reply, and `CollectAsync` puts it on the response.

It costs 0.1 credit, inside that call's `Metered`. A search that found nothing is still served and still charged. The fee is charged once per question, on every call that is not a tool-cycle continuation: a call is a continuation when a tool message follows its last user message, and it searches again for free. A call that ends on a prefilled assistant message pays. A tool cycle that your own code ends with a user-role instruction pays again on that call, and the passages then follow that instruction, so send `Query` with the question on such a call or leave `Knowledge` out of it.

`resp.Knowledge.Served` is false when the search did not run: `Reason` is `KnowledgeReason.Unavailable` (a fault on the server), `KnowledgeReason.Busy` (the search ran out of time) or `KnowledgeReason.NoQuery` (`Query` is empty and the last user message has no text, a picture alone, so there was nothing to search for). The turn was then answered without passages, and no fee was charged.

The field needs a company key. The server refuses it with `ErrorKey.ValidationError` and one sentence, before anything is spent, on a call made with a user key, in summarizer mode, beside `WebTools`, on a call with no user message, on a call that makes a picture, with a blank store name, with a value out of range, and when the stores to search are more, or larger, than one search holds (also when `Stores` is left out on a company with more than 16 stores). A message with no text is not refused: it is served, not searched, with `KnowledgeReason.NoQuery`. A store your company does not have answers `ErrorKey.KnowledgeStoreNotFound`; a store made in the last minute can still answer it from another instance, so try again. The library sends the field as you set it and leaves those checks to the server.

A repair request carries no `Knowledge`, whether `MaxRepairCalls` sends it or you build it with `BuildRepairRequest`: its last message is the repair instruction, so a search would look for those words and charge the fee again. The first answer's `Knowledge` stays on its own response, `resp.Repairs[0].Response.Knowledge`. On a repair you send yourself, set it again, with `Query`, if the repair needs the passages; that call pays the fee again.

### What it costs, and what Plexon keeps

Managing stores, uploading, importing and downloading are free. Each search or read that was served costs 0.1 credit, a search that found nothing included, and the account the call was made for pays it. A refusal costs nothing. Unlike the other hosted tools, the answer says its fee: `Metered.CostMicrocredits`, 100,000 for 0.1 credit. That `Metered` is a `KnowledgeMetered` with that one member, not the `Metered` of a chat answer.

Everything here takes a company key. The library refuses a store call on a user key before sending it. The two tools answer a user key on a pay as you go plan with a free refusal, and a user key on another plan is turned away before the tool with `feature_not_included` (403).

The limits a caller meets: 25 MB a file unless Plexon changed that, 1 GB of source documents for the whole company unless Plexon raised yours, 16 stores in one search and 20 results. Plexon waits up to 45 seconds for a tool's answer, so give the cancellation token more than that.

A store's documents stay on Plexon's server, sealed, until your company deletes the document or the store. What a search returns is your own text, and the model reads it like anything a person wrote. A document can hold words meant to steer the model, the same as a customer's message.

## Answering in a JSON schema

`ResponseFormat.JsonSchema` asks for the answer as a JSON document that follows your schema, strict unless you pass `strict: false`. The schema is a `JsonElement` holding a JSON object, the same as `Tool.InputSchema`.

Plexon asks the model behind the call for a document of your schema. Nothing guarantees it, so the server does not promise it: the schema is followed on a best effort and checked by the library. When the answer does not match, `ChatAsync` throws `PlexonSchemaMismatchException`, and the exception still holds the response. The call was served and charged, so you still get the answer, its usage and its charge (`e.Response.Usage`, `e.Response.Metered`), along with the problems.

```csharp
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
```

`MyContext` is your own source-generated context, so the decode stays trim and AOT safe:

```csharp
internal sealed class OrderStatus
{
    [JsonPropertyName("status")] public string Status { get; set; } = "";
    [JsonPropertyName("eta_days")] public int EtaDays { get; set; }
}

[JsonSerializable(typeof(OrderStatus))]
internal sealed partial class MyContext : JsonSerializerContext;
```

Before that exception reaches you the library does up to three things, cheapest first. It sends the schema the way the model follows best. On a miss it tries two mends, which cost nothing. And only when you ask, it sends repair calls, each charged like the first.

### How the schema travels

By default the schema goes to the model as one more tool, named `submit_answer` (`ResponseFormat.AnswerToolName`), last in the request's tools, and the tool choice asks the model to call it. The answer is that call's arguments. You read it as the reply's text, in `resp.Response`, `resp.GetDocument()` and `resp.Deserialize`, never as a tool call: it is not in `resp.ToolCalls`, and text the model writes beside the call is dropped.

The library also adds one sentence to the request's instructions, after your own and a blank line: "Hand in your final answer by calling the submit_answer tool, with the whole answer as its arguments. Never write the final answer as text." The tool choice alone was not enough. The model behind `plexon-1.0` sometimes ignored it while thinking and answered in prose: 33 of 196 replayed calls without the sentence, 0 of 216 with it (2026-12-11). `Delivery.Format` sends no such sentence.

The reason is a measurement. On 2026-12-11, in a tool loop beside one real tool, run to its answer, 30 of 30 answers matched their schema when it went as the answer tool, and 16 of 30 when it went as `response_format`. Each `response_format` miss we kept matched once the text around the document was taken off, mostly a code fence with a sentence after it.

The format's `Delivery` picks the way. Its default, `Delivery.Auto`, sends the answer tool where it was measured and `response_format` everywhere else. So auto keeps `response_format` on a model other than `Model.Default` and `Model.Code` (`Model.Clinical`, `Model.Image`, a name the library does not know), on a mode other than `Mode.Ask` (a summarizer call too), on a call with `WebTools` (the server refuses tools beside web tools), and for a schema whose top level is not an object and that holds a `$ref`. To choose yourself, pass `delivery` when you build the format:

```csharp
var everyCallAsFormat = ResponseFormat.JsonSchema("order_status", schema, delivery: Delivery.Format); // response_format on every call
var everyCallAsTool = ResponseFormat.JsonSchema("order_status", schema, delivery: Delivery.Tool); // the answer tool on every call
```

`Strict` goes on the wire only with `response_format`; a tool has no such flag. `skipCheck` does not change the delivery.

A tool of yours may not be named `submit_answer`. On a call whose delivery comes out as the answer tool, `ChatAsync` and `ChatStreamAsync` refuse such a tool with `ArgumentException` before anything is sent. With `response_format` the name is left alone.

A tool's arguments are an object, so a schema whose top level is something else, a list for example, travels inside an object with one required member, `answer`. The library takes the value back out: `Response`, `GetDocument`, `Deserialize` and the problems all speak of your own document. A pointer such as `#/$defs/row` would point to the wrong place inside that object, so a schema that needs the wrapper and holds a `$ref` goes as `response_format` under auto, and `Delivery.Tool` refuses it with `ArgumentException` when the call is made.

In a tool loop the model either calls one of your tools or answers. With your tools in the request, the library sends the tool choice `required` when yours is empty, `auto` or `required`, so each reply is one or the other; `ToolChoice.None` becomes `submit_answer`, so the last pass of a loop can only answer; a tool's name is sent as you wrote it. A reply that calls your tools comes back as those calls, an answer call beside them dropped, and is not checked: run the tools and call again. The answer never shows up in `ToolCalls`, and `resp.ToMessage()` is a plain assistant text message that holds the document, so your conversation never holds a call without a result.

### Two free mends

When the answer misses its schema, the library tries two mends before it reports the miss. Neither makes a call.

- The document taken out of the text around it: a sentence before it, a code fence, a sentence after it. Only brackets are touched inside: a closer missing at the end is written (after a dangling comma is dropped), a closer that matches nothing is dropped, and one of the wrong kind gets the closers it skipped written in front of it. A text that ends inside a string is left as it is.
- `""` written where the model wrote `null` for a plain string, a place whose schema `type` is exactly `"string"` with no `enum` and no `const`, followed through `properties`, `items` and `$ref`. A `null` anywhere else stays, and every other byte of the answer is kept as written.

A mend is kept only when the mended document passes the whole check. Otherwise you get the problems of the text the model wrote, and `Response` is that text. On the `response_format` misses of 2026-12-11, the first mend alone made 6 of 6 match.

```csharp
foreach (var m in resp.Mends) // empty when nothing was mended
{
    Console.WriteLine($"mended: {m.Kind}, {m.Count} places"); // MendKind.Edges, MendKind.NullStrings
}
```

Not mended, on purpose: an extra key (the model may be telling you about an error), a missing required key, a wrong type. Those go to a repair call, or to you. `CheckFormat`, `GetDocument` and `Deserialize` never mend.

### Repair calls

They are off by default. Set `MaxRepairCalls` to 1, 2 or 3 and, after a miss the mends did not fix, `ChatAsync` sends the repair call itself, up to that many times. Each one is a whole call, charged like the first: on 2026-12-11 a repair cost 0.56 and 0.59 credits where the first call cost 0.80. A value below 0 or above 3 is refused with `ArgumentOutOfRangeException` before sending. A reply that calls one of your tools is never repaired: the repair would drop the call.

A repair carries your request, the latest answer that missed (never the earlier ones, so it does not grow) and that answer's problems as paths and keywords, never a value from the answer. An answer that came through the answer tool goes back as that call, with a tool message that names the problems; an answer that came as text goes back as an assistant message, with a user message that names them. `Knowledge` is left off a repair, so its passages are not searched for or charged again. The library builds every repair from its own copy of your request, taken when the call starts, so changing the request or its message list after that does not change a repair.

One case changes the form. Some models hold an answer to a schema while they write it, when the schema is sent as `response_format` with no tools, and the server says so on each answer it serves: `resp.FormatHeld`. When the answer that missed says `FormatHeld`, went out as the answer tool, and its schema needed no wrapper, the repair goes as `response_format`: your tools, the tool choice and the library's sentence are left off (your own instructions stay), the answer goes back as an assistant message and the problems as a user message. The repair carries a copy of your format with `Delivery.Format`; your own `ResponseFormat` and `Tools` are not changed. A summarizer call keeps the form its answer came in. We measured it on 2026-12-11 on such a model. On long reports a repair sent this way matched 9 of 9, where the answer tool again matched 3 of 9; on short answers both matched 18 of 18. `FormatHeld` is not a promise: an answer cut short by the output limit still misses. Each repair looks at the latest answer, so when a repair's reply does not say `FormatHeld`, the next repair takes the usual form, answer tool included. It costs more than an answer tool repair, because a call without the tools shares only the start of the prompt with the tool calls before it and reads little from the prompt cache. In a run on 2026-12-11 one such repair, on a conversation of 113,000 tokens, read a tenth of its prompt from the cache and cost 3.8 credits; the answer tool calls of the same run, which read 94% from the cache, cost about 0.4 credits each.

```csharp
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
```

`resp` is the last answer served, and `resp.Repairs` lists the earlier ones, each with its own `Usage`, `Metered` and problems, so nothing that was charged is hidden. After the last repair misses you still get `PlexonSchemaMismatchException`, and its `Response.Repairs` holds the attempts.

A repair call that itself fails (a lost connection, an error the server answered, a cancelled token) ends the repairs and throws `PlexonRepairFailedException`, whose message is `plexon: repair call <n> failed: ` and the inner exception's message. Its `Response` is the last answer served, with the earlier ones in its `Repairs`, its `Problems` are that answer's problems, and its `InnerException` says why the call failed: a `PlexonException`, an `HttpRequestException` or an `OperationCanceledException`. So a token cancelled during a repair call arrives as `PlexonRepairFailedException`, not as a bare `OperationCanceledException`. It is neither a `PlexonException` nor a `PlexonSchemaMismatchException`, so catch it by name. A failed repair call is not sent again.

To send a repair yourself, `e.BuildRepairRequest(request)` builds the request the library would send, in the same form: it reads `FormatHeld` off `e.Response`, also on a `PlexonSchemaMismatchException` you built yourself. Use it for that one call: the conversation goes on from your own messages and `resp.ToMessage()`.

One real case to plan for: an answer can come back empty, or as white space only. That is a miss with the single problem `empty answer`. No mend fixes it, so it is the case a repair call is for.

### On a stream

With the answer tool, the call's arguments arrive in pieces, and the library hands each piece to you as a `ChatEventType.Content` event as it is written. A stream shows the document growing the way it shows a text reply.

```csharp
await using var stream = await account.ChatStreamAsync(request, ct);
await foreach (var ev in stream.WithCancellation(ct))
{
    if (ev.Type == ChatEventType.Content)
    {
        Console.Write(ev.Text); // the document as it is written, not yet checked
    }
}
var resp = await stream.CollectAsync(ct); // read, mended, checked, repaired
```

The text comes in one piece at the end instead in two cases: a schema sent inside the `answer` wrapper (the pieces are the wrapper's), and a model that answers in text without calling the tool, since text beside a forced tool choice is held back until the stream ends. A reply that calls one of your tools also gets its text at the end. No `ChatEventType.ToolCall` event is ever one of the answer tool's.

The events are never checked. `CollectAsync` is the verdict: it reads the gathered answer the way `ChatAsync` reads one, mends and checks it, and sends the repair calls `MaxRepairCalls` asks for as plain calls, not streams. It does so only when the whole answer arrived, and the token you give `CollectAsync` cancels those calls too. A stream that failed is never checked or repaired: `CollectAsync` throws the failure, and `GetResponse()` still gives the part that arrived. A stream you left or disposed before its end is not checked or repaired either, and `CollectAsync` then gives back what `GetResponse()` gives. A second `CollectAsync` answers what the first one did, the same response or the same exception, and sends nothing. `stream.GetResponse()` is the text gathered so far, unread and unchecked.

With `response_format` the stream is as it was: the library cuts the leading end-of-answer marker from the events and from `GetResponse()`, and leaves the rest as the model writes it, a fence included.

### What it costs in the cache

The answer tool is one more tool in the request, so the tools array of a call with a format differs from that of a call without one. The tools sit at the front of the cached prompt: a conversation that sends some calls with a format and some without gets no cache from one kind to the other. If yours mixes them, build the format with `delivery: Delivery.Format`. The mends add nothing. A repair call is one more whole call, and only after a miss.

### The check

The check covers `type`, `properties`, `required`, `additionalProperties`, `items`, `enum`, `const`, `anyOf`, `$ref` inside the schema, `minimum`, `maximum`, `exclusiveMinimum`, `exclusiveMaximum`, `minLength`, `maxLength`, `minItems` and `maxItems`. It reads and skips `title`, `description`, `default`, `examples`, `format` and the other notes that assert nothing. A schema with any other JSON Schema keyword, `pattern` or `oneOf` for example, is refused by `ResponseFormat.JsonSchema` with `PlexonUnsupportedSchemaException` (an `ArgumentException`), so no request goes out: passing a document while ignoring one of its rules would be a false yes. Pass `skipCheck: true` to send such a schema as written. The answer is then not checked, though its marker and fence are still taken off. The check stops at 10 problems.

`ChatAsync` and `CollectAsync` take off the leading `<final>` marker and one code fence around the whole document, so `resp.Response` is the document, mends applied. With `response_format`, an answer that only calls one of your tools has no document and is not checked, and one that calls a tool and also writes text has its text checked. With the answer tool, a reply that calls your tools is never checked.

A schema nested deeper than 512 levels of objects and arrays is refused too, with `schema is nested deeper than 512 levels`. That limit is read on the whole schema before any keyword, so it is the refusal you get for such a schema even when it also holds a keyword the check does not cover.

`resp.GetDocument()` parses the document into a `JsonElement` and `resp.Deserialize(typeInfo)` decodes it into your type; both throw `JsonException` when the text does not parse or decode. `resp.CheckFormat(format)` runs the check on any response, even with `SkipCheck` set. On a schema the check cannot read it throws `PlexonUnsupportedSchemaException`, whose message then starts `plexon: the schema cannot be checked:` (the format itself is fine and was sent as written; only the check cannot read it). `call.CheckArguments(tool)` checks a tool call's arguments against the tool's schema; it runs only when you call it. Its `PlexonSchemaMismatchException` has no `Response`, and its `BuildRepairRequest` adds only the message that names the problems.

`JsonSchema` throws `ArgumentException` for a name outside 1 to 64 ASCII letters, digits, `_` and `-`, for a schema that is not a JSON object, and for a `delivery` that is not one of `Delivery`'s values, so no request is sent. The server refuses a format sent with `WebTools` or on a summarizer call (`validation_error`).

Plexon serves a call sent with `response_format` when the model behind it can follow one, and refuses it with `response_format_unsupported` (400) otherwise, before anything is spent, rather than answering without the format. Some models follow a format alone and not beside your `Tools`. `Model.Clinical` (`plexon-1.0-clinical`) answers only when Plexon has turned the Clinical model on for your company, and is refused with `clinical_model_not_enabled` (403) otherwise.

With `response_format` the format goes out at the top level of the chat body, with `strict` always written:

```json
"response_format": {"type": "json_schema", "json_schema": {"name": "answer", "schema": {...}, "strict": true}}
```

With the answer tool there is no `response_format` key, and the tool goes last in `mcp_tools`, its `inputSchema` the same schema bytes (or the `answer` wrapper around them):

```json
{"name": "submit_answer", "description": "Submits your final answer. Call it once, with the whole answer as its arguments.", "inputSchema": {...}}
```

The same body carries the answer tool's sentence in `custom_system_prompts`, after your `Instructions` and a blank line.

`ToolChoice.None` forbids a tool call, so the model answers in words. Use it on the last pass of a tool loop: your tools can stay in the request (`"tool_choice": "none"` goes out with `mcp_tools` still in the body), so you need not build a new tool list for that pass. On a call that also sends the answer tool, it goes out as `submit_answer` instead, as said above.

A JSON Schema, or any JSON you hold as text, becomes the `JsonElement` these calls take with `using var doc = JsonDocument.Parse(text);` then `doc.RootElement.Clone()`.

The check gives the same answers as the Go library's, letter for letter, and the answer tool, the mends and the repair calls follow the same rules, down to the bytes of each request. They differ only where the language does. This library refuses a schema when the format is built, in `ResponseFormat.JsonSchema`; the Go library refuses it when the call is sent. This library reads a schema you parsed leniently, with comments or trailing commas (`JsonCommentHandling.Skip`, `AllowTrailingCommas`), as the same schema without them; a Go schema is a value, which has neither. A chain of `$ref` too long for the thread's stack is refused with `schema references are chained too deep to check` (or, when only the check of an answer runs out of stack, that is the one problem the mismatch names), because a .NET stack does not grow and the Go library's does. A mismatch here is an exception that holds the response (`e.Response`), and so is a failed repair call (`PlexonRepairFailedException`); in Go each is the response returned beside an error.

## Errors

Every failure the server reports is a `PlexonException` with a stable `Key`. Branch on the key, never on the status or the message: a 429 is not always the same problem.

```csharp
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
```

When a chat or summary call made with a key fails after it reached the models, `ex.Charged` says whether that failed call was charged. It comes on the failure body of a call that was not streamed and on the error event of a chat stream alike. True means part of the failed call was charged. On a stream, the metered event before the error event, when one came, gives what the part the last model had begun cost; an earlier step of the same turn, such as a web search step, can be charged with no event, so the account's history holds the whole charge. False means nothing was charged, so sending the turn again is paid once. Null means the server could not say, or it is older than this member, or a Plexon update cut the stream (`ErrorKey.ServerRestarting`, whose event never carries it). Null is not false, so treat a null as a call that may have cost something and look for the debit in the account's history. Plexon's own refusals of a request before any model (a validation error, a credits refusal, a knowledge refusal, a model that is not turned on) carry no `Charged` and charged nothing, and the member is null there too. A credits refusal partway through a call carries `Charged` when the server can say. When it cannot, it has none, like the refusal before any model, so a null `Charged` never means that nothing was charged. The picture, clip, speech and song streams never carry it.

`ex.Message` is written for a developer. Show your customers your own words. `ex.Summary` is one line for your logs, such as `plexon: credits_exhausted (402): ...`.

A stream that stops part way throws `PlexonStreamCutException` (the connection was lost) or `PlexonIdleTimeoutException` (it went silent), both a `PlexonStreamException`, which is an `IOException`. A cancelled token throws `OperationCanceledException`, except during a repair call, where it is the inner exception of `PlexonRepairFailedException`.

The knowledge store calls have sixteen keys of their own, from `ErrorKey.KnowledgeStoreNotFound` to `ErrorKey.OpenAiUnreachable`; [When an upload is refused](#when-an-upload-is-refused) names the ones an upload meets. On such a refusal `ex.DocumentId` names the failed document it left in the store, and `ex.LimitName` the limit a file went over.

`PlexonSchemaMismatchException` is not a `PlexonException`: the server served that call and charged it, and the library found that the answer does not match your schema (see [Answering in a JSON schema](#answering-in-a-json-schema)). Nor is `PlexonRepairFailedException`, thrown when a repair call fails: a `PlexonException` the server sent is its `InnerException`.

## What the library will not do for you

- **It never retries a failed call.** A transport error or an error the server answered is thrown to you, never sent again. A paid model call takes no idempotency key, so a blind retry after a timeout is a second, charged call. `PlexonException.Retryable` tells you when the same call may succeed later. A `PlexonException` thrown before a stream opened usually charged nothing. On a chat call made with a key, streamed or not, `Charged` says whether it did, and null means the server could not say. A timeout or a lost connection is different: the call may have run.
- **It makes no second call unless you ask.** With a `ResponseFormat` the library checks the document against your schema and tries the two free mends. On a miss it hands you the problems and sends nothing more, unless `MaxRepairCalls` asks for repair calls. Each of those is charged like the first.
- **An `HttpClient` from `IHttpClientFactory` can retry behind its back.** A resilience handler (`AddStandardResilienceHandler`, which the Aspire service defaults add to every client) repeats a POST the server answered with 429 or a 5xx status, or that timed out, and cuts a call at 30 seconds. A repeated paid call is charged twice, and a gateway can answer 502 or 504 for a call that did run. Give the client for Plexon its own named registration with no resilience handler. Where defaults put one on every client, remove it on that registration, or pass no `HttpClient` at all and let the library make its own.
- **It sets no whole-request timeout.** A clip takes minutes. Bound a call with its `CancellationToken`. An `HttpClient` you pass in gets its `Timeout` set to infinite, and the library never touches its default headers or base address; if it was already used with a finite timeout, the constructor throws. To leave a client you share alone, pass an `HttpMessageHandler` instead, and the library makes its own client over it. A stream read that waits 45 seconds with nothing arriving gives up (`IdleTimeout`), since the server writes a keep-alive every 10.
- **Closing a stream does not cancel the charge.** A paid call that has started is finished and charged on the server. A stream that was cut (`PlexonStreamCutException`, `PlexonIdleTimeoutException`) carries no cost on its answer: find it as the debit in `client.GetAccountHistoryAsync`, or in `Account.GetHistoryAsync` with the account's own user key.

A named registration for Plexon with no resilience handler, with `Microsoft.Extensions.Http`:

```csharp
builder.Services.AddHttpClient("plexon"); // no AddStandardResilienceHandler here

builder.Services.AddSingleton(sp => new PlexonClient(
    builder.Configuration["Plexon:CompanyKey"]!,
    new PlexonClientOptions { HttpClient = sp.GetRequiredService<IHttpClientFactory>().CreateClient("plexon") }));
```

## Money

The money routes take the company key alone, and are on the client itself.

```csharp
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
```

Amounts you send are `Usd`, held as whole cents (`Usd.Dollars(20)`, `Usd.FromCents(1050)`), so no floating point rounding reaches the wire. The histories page three different ways on the server; here each is one `await foreach`, and `GetLedgerPageAsync`, `GetPoolUsagePageAsync` and `GetAccountsPageAsync` read a single page. When you page by hand, move the offset by the page size you asked for, or use the walk: a row the library could not read is dropped from `Items`.

The three money moves, `TopUpPoolAsync`, `TopUpAccountAsync` and `TopUpAllAsync`, are the only calls that take an idempotency key. The same move sent again with the same key moves nothing and answers with `Replayed` set; the same key on a different move answers `idempotency_key_reused`. A paid model call takes none, which is why the library never retries one.

An account reads its own history with its user key, through `client.Self().GetHistoryAsync()`.

Company keys, saved cards and automatic top up are managed in the company panel on plexon.ai. A key cannot call those routes, so they are not in this library.

## Desktop access

Your people can use the Plexon desktop app from your pool, inside amounts you set for each calendar month (UTC). The switch turns it on, the share caps what the desktop app as a whole may draw in a month, and an amount caps each person: the highest amount among their groups, else your company's own amount.

```csharp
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
```

An amount of 0 is a real amount: it lets nobody draw the pool under it (people still spend their own credits). Taking an amount away has its own call (`NoMonthlyShare`, `NoMemberAmount`, `ClearGroupAmountAsync`), so a zero never empties one by accident. Amounts go in with at most two decimals, up to 1,000,000 dollars; anything else answers `invalid_amount` and changes nothing.

The amounts bind a person's own use: the desktop app, and the calls of a user key that person made themselves. A call with your company key, or with a user key your company made for an account, is your software, and only the pool bounds it. When a limit stops a person's call, the error is `credits_exhausted` with `CompanyLimit` set to `member`, `share` or `off`, and `ResetsAt` for the first two; a refusal that arrives on a stream that is already open carries only the sentence (`InStream` is then true).

## The example

[`examples/CompanyChat`](examples/CompanyChat) is a small company server with a chat page for its customers, an ASP.NET Core port of plexon-go's example: the browser talks to the server, the server holds the key and each customer's history and relays the reply as it is written.

```
dotnet run --project examples/CompanyChat -- --key plx_c_...
```

Add `--web` to let it search the web and read links. The help desk then offers the web search and the page reader beside the food lookup it always holds, and the model picks by the question. A switch on the page sends a message down the one-call `WebTools` path instead, and the page shows the steps as they happen, the sources and the citations. It needs .NET 10.

Add `--knowledge <store>` and the help desk also offers the two knowledge tools, fixed to that one store, with `Knowledge` set to the same store on every call; [the example's own README](examples/CompanyChat/README.md) says the rest.

## Options

```csharp
using var client = new PlexonClient(key, new PlexonClientOptions
{
    BaseUrl = "http://localhost:8080",        // another server
    UserAgent = "acme-helpdesk/1.4",
    IdleTimeout = TimeSpan.FromMinutes(1),    // zero or less turns the check off
    HttpMessageHandler = myHandler,           // or HttpClient = myClient, not both
});
```

A client is safe for concurrent use: make one and keep it. An `Account` is a small value: make one per request. Disposing the client disposes the `HttpClient` only when the library made it.

## Tests

`dotnet test` runs against an in-process fake and needs no key, once for each target framework (net8.0 and net10.0). The live tests show as skipped.

The live tests call a real server and spend real credits. They are skipped unless both variables are set. Give them one framework with `-f net10.0`: without it every live test runs once per framework and spends twice. In bash:

```
PLEXON_BASE_URL=https://server.plexon.ai PLEXON_COMPANY_KEY=plx_c_... dotnet test -f net10.0 --filter "FullyQualifiedName~LiveTests"
```

In PowerShell:

```
$env:PLEXON_BASE_URL = "https://server.plexon.ai"; $env:PLEXON_COMPANY_KEY = "plx_c_..."; dotnet test -f net10.0 --filter "FullyQualifiedName~LiveTests"
```

Add `PLEXON_LIVE_MEDIA=1` to also make one picture, one clip and one song (about one dollar in credits), `PLEXON_LIVE_MONEY=1` to move one dollar from the reserve to the pool and one to an account, and to test desktop access (it reads every desktop access route; only when your company's switch is off does it also change every setting and put it back, and `PLEXON_LIVE_GROUP` then names a group whose amount is changed too; with the switch on it changes nothing), and `PLEXON_LIVE_WEB=1` to run a search turn, a link read, a turn without web tools and one request the server refuses, then list the hosted tools and call `plexon_web_search` once and `plexon_read_url` once on one page (0.24 credits for the two tool calls, on top of the chat turns). `PLEXON_LIVE_STRUCTURED=1` runs one turn with a `ResponseFormat` and one with `ToolChoice.None`; both fail against a server that does not serve them yet. It also runs one report turn with a larger schema (twelve required members, an enum, a nested list): it logs whether the answer matched, its problems and its charge, sends one repair request when it did not match, and never fails on a mismatch. `PLEXON_LIVE_GROUP` names a user group, by id or slug, to send with every call.

`PLEXON_LIVE_KNOWLEDGE=1` makes one knowledge store of its own, renames it, uploads a markdown file, a Greek text in windows-1253 (refused, then sent again with its encoding), a PDF of one empty page (refused as a scan) and a zip, checks the refusals and the not-found answers, then makes three served calls of the two knowledge tools (0.3 credits) and one chat call with `Knowledge` naming that store (the model's cost plus 0.1 credit) and deletes the store, even when a step failed. It never touches a store it did not make. The tool calls go to the account `plexon-dotnet-live`, one fixed handle, so only the first run makes an account on the server; set `PLEXON_LIVE_HANDLE` to use one you already have.

`dotnet test` sets no time limit, so the desktop access test always gets to put the settings back. A run you stop by hand (Ctrl+C, a killed process) puts nothing back: with the switch off it can leave the amounts emptied or set to the test's own figures, never the switch on without a share of 0.

## License

MIT
