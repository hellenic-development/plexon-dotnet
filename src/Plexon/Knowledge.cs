using System.Buffers;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace Plexon;

// Knowledge stores hold your company's own documents on the Plexon server, read into passages that
// the hosted knowledge tools search and read. The calls on PlexonClient manage them with your
// company key: list, create, change and delete stores, upload and delete documents, and import an
// OpenAI vector store. They are free. A user key is refused before anything is sent.
//
// The server's limits: one file up to 25 MB; 1,000 stores a company, 64 aliases a store and 10,000
// documents a store; and 1 GB of source documents for the whole company, the one limit Plexon can
// change for your company (Knowledge.CapBytes says yours). A store is named in these calls by its id
// alone: a slug or an alias answers knowledge_store_not_found, and so does another company's store.

/// <summary>Where a store's documents came from, as <see cref="KnowledgeStore.SourceKind"/> answers it.</summary>
public static class KnowledgeSourceKind
{
    /// <summary>Files uploaded with <see cref="PlexonClient.UploadKnowledgeDocumentAsync"/> or on plexon.ai.</summary>
    public const string Upload = "upload";

    /// <summary>An OpenAI vector store, brought across with <see cref="PlexonClient.ImportOpenAiVectorStoreAsync"/>.</summary>
    public const string OpenAi = "openai";

    /// <summary>Reserved. No store has this kind today.</summary>
    public const string Marketplace = "marketplace";
}

/// <summary>A store's state, as <see cref="KnowledgeStore.Status"/> answers it.</summary>
public static class KnowledgeStoreStatus
{
    /// <summary>The one state a store has today.</summary>
    public const string Ready = "ready";
}

/// <summary>Whether a document was read, as <see cref="KnowledgeDocument.Status"/> answers it.</summary>
public static class KnowledgeDocumentStatus
{
    /// <summary>The document was read into passages.</summary>
    public const string Ready = "ready";

    /// <summary>
    /// The reader could not read the document. It counts against your company's storage like a
    /// ready one until it is replaced or deleted.
    /// </summary>
    public const string Failed = "failed";
}

/// <summary>One knowledge store of your company.</summary>
public sealed record KnowledgeStore
{
    /// <summary>Names the store in every call of <see cref="PlexonClient"/> on stores.</summary>
    [JsonPropertyName("id")]
    public string Id { get; init => field = value ?? ""; } = "";

    /// <summary>Another name the hosted tools and an import accept.</summary>
    [JsonPropertyName("slug")]
    public string Slug { get; init => field = value ?? ""; } = "";

    /// <summary>The store's name.</summary>
    [JsonPropertyName("name")]
    public string Name { get; init => field = value ?? ""; } = "";

    /// <summary>What the store holds, or empty.</summary>
    [JsonPropertyName("description")]
    public string Description { get; init => field = value ?? ""; } = "";

    /// <summary>
    /// Other names the hosted tools and an import accept, sorted. Never null: a store with none has
    /// an empty list.
    /// </summary>
    [JsonPropertyName("aliases")]
    public IReadOnlyList<string> Aliases { get; init => field = PlexonClient.ReadOnly(value); } = [];

    /// <summary>Where the store's documents came from, one of <see cref="KnowledgeSourceKind"/>.</summary>
    [JsonPropertyName("source_kind")]
    public string SourceKind { get; init => field = value ?? ""; } = "";

    /// <summary>Goes up whenever the store's documents or slug change.</summary>
    [JsonPropertyName("version")]
    public long Version { get; init; }

    /// <summary>The store's status: <see cref="KnowledgeStoreStatus.Ready"/>.</summary>
    [JsonPropertyName("status")]
    public string Status { get; init => field = value ?? ""; } = "";

    /// <summary>Counts every document, failed ones included.</summary>
    [JsonPropertyName("documents")]
    public int Documents { get; init; }

    /// <summary>What the store's documents weigh against your company's storage, in bytes.</summary>
    [JsonPropertyName("source_bytes")]
    public long SourceBytes { get; init; }

    /// <summary>How many passages the store holds.</summary>
    [JsonPropertyName("passages")]
    public int Passages { get; init; }

    /// <summary>When the store last changed.</summary>
    [JsonPropertyName("updated_at")]
    public DateTimeOffset UpdatedAt { get; init; }
}

/// <summary>
/// Every store of your company, by name, with what the company stores and its storage limit, both
/// in bytes.
/// </summary>
public sealed record Knowledge
{
    /// <summary>The stores. Never null: a company with none has an empty list.</summary>
    [JsonPropertyName("stores")]
    public IReadOnlyList<KnowledgeStore> Stores { get; init => field = PlexonClient.ReadOnly(value); } = [];

    /// <summary>What your company's documents weigh, in bytes.</summary>
    [JsonPropertyName("used_bytes")]
    public long UsedBytes { get; init; }

    /// <summary>Your company's storage limit, in bytes.</summary>
    [JsonPropertyName("cap_bytes")]
    public long CapBytes { get; init; }
}

/// <summary>One document of a store.</summary>
public sealed record KnowledgeDocument
{
    /// <summary>The document's id.</summary>
    [JsonPropertyName("id")]
    public string Id { get; init => field = value ?? ""; } = "";

    /// <summary>
    /// The file's name. With <see cref="Path"/>, the folder inside the store, it names one document.
    /// </summary>
    [JsonPropertyName("name")]
    public string Name { get; init => field = value ?? ""; } = "";

    /// <summary>The folder inside the store, empty at the top.</summary>
    [JsonPropertyName("path")]
    public string Path { get; init => field = value ?? ""; } = "";

    /// <summary>The media type the document was stored with, such as <c>text/markdown</c>.</summary>
    [JsonPropertyName("media_type")]
    public string MediaType { get; init => field = value ?? ""; } = "";

    /// <summary>The SHA-256 of the file's bytes, in hex.</summary>
    [JsonPropertyName("sha256")]
    public string Sha256 { get; init => field = value ?? ""; } = "";

    /// <summary>What the file weighs against your company's storage, in bytes.</summary>
    [JsonPropertyName("source_bytes")]
    public long SourceBytes { get; init; }

    /// <summary>How many passages the document holds.</summary>
    [JsonPropertyName("passages")]
    public int Passages { get; init; }

    /// <summary>
    /// For a PDF, how many of its pages the server could not read. Those pages are stored with no
    /// text, so a search never finds what they hold. 0 means every page was read. Null means the
    /// server did not count: the file is not a PDF, the document failed, it came through
    /// <see cref="PlexonClient.ImportOpenAiVectorStoreAsync"/>, or it was stored before the server counted
    /// pages. Null is not zero. To get a count for a PDF stored before, delete it and upload it again;
    /// the same bytes sent again answer <see cref="Unchanged"/> with no count.
    /// </summary>
    [JsonPropertyName("unread_pages")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? UnreadPages { get; init; }

    /// <summary>
    /// The document's status: <see cref="KnowledgeDocumentStatus.Ready"/> or
    /// <see cref="KnowledgeDocumentStatus.Failed"/>. A failed document counts against your company's
    /// storage like a ready one until it is replaced or deleted.
    /// </summary>
    [JsonPropertyName("status")]
    public string Status { get; init => field = value ?? ""; } = "";

    /// <summary>
    /// For a failed document, the sentence its upload answered, and empty otherwise. Show it, and
    /// branch on <see cref="ErrorCode"/>.
    /// </summary>
    [JsonPropertyName("error")]
    public string Error { get; init => field = value ?? ""; } = "";

    /// <summary>
    /// For a failed document, the key its upload answered (compare it with the
    /// <see cref="ErrorKey"/> constants, such as <see cref="ErrorKey.KnowledgeFileScanned"/>), and
    /// empty otherwise.
    /// </summary>
    [JsonPropertyName("error_code")]
    public string ErrorCode { get; init => field = value ?? ""; } = "";

    /// <summary>When the document was stored.</summary>
    [JsonPropertyName("created_at")]
    public DateTimeOffset CreatedAt { get; init; }

    /// <summary>
    /// Set on an upload that wrote nothing: the store already held a ready document at the same
    /// path and name with the same bytes, the same media type and the same encoding, read by the
    /// server's current reader or a newer one. A document that an older version of Plexon's reader
    /// read is read again by the same upload, which answers as any replace: the same id, this
    /// member false. A file that failed is read, and refused, again.
    /// </summary>
    [JsonPropertyName("unchanged")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Unchanged { get; init; }
}

/// <summary>A store with its documents, by path, then name.</summary>
public sealed record KnowledgeStoreDetail
{
    /// <summary>The store.</summary>
    [JsonPropertyName("store")]
    public KnowledgeStore Store { get; init => field = value ?? new(); } = new();

    /// <summary>Every document, failed ones included. Never null: a store with none has an empty list.</summary>
    [JsonPropertyName("documents")]
    public IReadOnlyList<KnowledgeDocument> Documents { get; init => field = PlexonClient.ReadOnly(value); } = [];
}

/// <summary>
/// The members of a store to set (<see cref="PlexonClient.CreateKnowledgeStoreAsync"/>,
/// <see cref="PlexonClient.UpdateKnowledgeStoreAsync"/>). What no method names is left as it is and
/// is not sent. When two calls name the same member, the later one wins. An empty change writes
/// nothing.
/// <code>new KnowledgeStoreChange().Slug("handbook").Aliases("rules", "safety")</code>
/// </summary>
public sealed class KnowledgeStoreChange
{
    private string? _name;
    private string? _slug;
    private string? _description;
    private string[]? _aliases;

    /// <summary>Sets the store's name: 1 to 120 characters of plain text.</summary>
    /// <param name="name">The name.</param>
    /// <returns>This change, for the next call.</returns>
    public KnowledgeStoreChange Name(string name)
    {
        _name = name ?? "";
        return this;
    }

    /// <summary>
    /// Sets the store's slug: 1 to 64 lowercase letters, digits and single dashes, with no dash at
    /// either end. A store created with none gets one made from its name. A slug another store of
    /// your company uses as a slug or an alias answers <see cref="ErrorKey.KnowledgeSlugTaken"/>.
    /// </summary>
    /// <param name="slug">The slug.</param>
    /// <returns>This change, for the next call.</returns>
    public KnowledgeStoreChange Slug(string slug)
    {
        _slug = slug ?? "";
        return this;
    }

    /// <summary>Sets the store's description: plain text of at most 1,000 characters. An empty one clears it.</summary>
    /// <param name="description">The description.</param>
    /// <returns>This change, for the next call.</returns>
    public KnowledgeStoreChange Description(string description)
    {
        _description = description ?? "";
        return this;
    }

    /// <summary>
    /// Replaces the store's whole list of aliases with these: at most 64, each 1 to 128 letters,
    /// digits, dots, dashes and underscores. With no names it removes every alias, as
    /// <see cref="NoAliases"/> does. The names are copied, so a later change to the array does not
    /// show.
    /// </summary>
    /// <param name="aliases">The aliases.</param>
    /// <returns>This change, for the next call.</returns>
    public KnowledgeStoreChange Aliases(params string[] aliases)
    {
        _aliases = aliases is null ? [] : [.. aliases];
        return this;
    }

    /// <summary>Removes every alias of the store.</summary>
    /// <returns>This change, for the next call.</returns>
    public KnowledgeStoreChange NoAliases()
    {
        _aliases = [];
        return this;
    }

    /// <summary>
    /// Writes the body: only the members named, in the order Go writes its sorted map (aliases,
    /// description, name, slug). <paramref name="name"/> is the name of a creation, which a name in
    /// the change overrides.
    /// </summary>
    internal void WriteTo(Utf8JsonWriter w, string? name = null)
    {
        w.WriteStartObject();
        if (_aliases is not null)
        {
            w.WriteStartArray("aliases");
            foreach (var a in _aliases)
            {
                w.WriteStringValue(a ?? "");
            }
            w.WriteEndArray();
        }
        if (_description is not null)
        {
            w.WriteString("description", _description);
        }
        if ((_name ?? name) is { } n)
        {
            w.WriteString("name", n);
        }
        if (_slug is not null)
        {
            w.WriteString("slug", _slug);
        }
        w.WriteEndObject();
    }
}

/// <summary>One file for <see cref="PlexonClient.UploadKnowledgeDocumentAsync"/>.</summary>
public sealed record KnowledgeUpload
{
    /// <summary>
    /// The file's content, at most <see cref="PlexonClient.MaxKnowledgeFileBytes"/>. Required. It is
    /// read from where it stands to its end, and the library does not dispose it.
    /// </summary>
    public Stream? File { get; init; }

    /// <summary>
    /// The file's name, with no folder and no control character. Required. The server picks the
    /// reader by the extension when it knows it (.csv .docx .htm .html .json .markdown .md .pdf
    /// .text .tsv .txt .xlsx), else by <see cref="MediaType"/>, else by the content: a PDF, a Word
    /// file or a workbook is read under a name whose extension the server does not know, or with no
    /// extension, when <see cref="MediaType"/> is empty. One exception: a part whose
    /// <see cref="MediaType"/> is text/plain is read as plain text unless its extension is a text
    /// format (.md .markdown .txt .text .html .htm .csv .tsv .json), so a report.docx sent as
    /// text/plain is read as text. What it cannot place answers
    /// <see cref="ErrorKey.KnowledgeFormatUnsupported"/>.
    /// </summary>
    public string FileName { get; init => field = value ?? ""; } = "";

    /// <summary>The folder inside the store, such as <c>safety/boats</c>. Empty puts the file at the top.</summary>
    public string? Path { get; init; }

    /// <summary>
    /// The character encoding of a text file that is not UTF-8, such as <c>windows-1253</c>. Empty
    /// reads the text as UTF-8.
    /// </summary>
    public string? Encoding { get; init; }

    /// <summary>
    /// The file's media type, sent as it is given. Empty picks it from the extension, and
    /// <c>application/octet-stream</c> for an extension the library does not know. Set it for a
    /// text file whose name the server does not place, such as <c>README</c> or <c>notes.log</c>:
    /// <c>text/plain</c>. The same bytes sent again under another media type count as a new
    /// version, not as unchanged.
    /// </summary>
    public string? MediaType { get; init; }
}

/// <summary>
/// The refusal of a text file that is not UTF-8 when no <see cref="KnowledgeUpload.Encoding"/> was
/// given. Send the file again with its encoding, such as <c>windows-1253</c>. Its
/// <see cref="PlexonException.Key"/> is <see cref="ErrorKey.KnowledgeFileNotUtf8"/>, so a catch of
/// this type and a catch of <see cref="PlexonException"/> by that key both work.
/// <para>
/// The failed document it leaves counts against your company's storage until the file is sent
/// again under the same path and name, or <see cref="PlexonClient.DeleteKnowledgeDocumentAsync"/>
/// deletes it by <see cref="PlexonException.DocumentId"/>. That id is empty when the store already
/// held a ready reading of these same bytes under the same path and name: nothing was written then,
/// and there is nothing to delete.
/// </para>
/// </summary>
public sealed class PlexonKnowledgeNotUtf8Exception : PlexonException
{
    /// <summary>Makes the refusal from the error the server sent, every member copied.</summary>
    /// <param name="error">The server's error.</param>
    /// <exception cref="ArgumentNullException"><paramref name="error"/> is null.</exception>
    public PlexonKnowledgeNotUtf8Exception(PlexonException error)
        : base(error ?? throw new ArgumentNullException(nameof(error)))
    {
    }
}

/// <summary>
/// The refusal of a PDF whose pages are images, with no text to read. The server does not read
/// text out of images: send a PDF that has its text. Its <see cref="PlexonException.Key"/> is
/// <see cref="ErrorKey.KnowledgeFileScanned"/>, so a catch of this type and a catch of
/// <see cref="PlexonException"/> by that key both work.
/// <para>
/// The failed document it leaves counts against your company's storage until a file is sent under
/// the same path and name, or <see cref="PlexonClient.DeleteKnowledgeDocumentAsync"/> deletes it by
/// <see cref="PlexonException.DocumentId"/>. That id is empty when the store already held a ready
/// reading of these same bytes under the same path and name: nothing was written then, and there is
/// nothing to delete.
/// </para>
/// </summary>
public sealed class PlexonKnowledgeScannedException : PlexonException
{
    /// <summary>Makes the refusal from the error the server sent, every member copied.</summary>
    /// <param name="error">The server's error.</param>
    /// <exception cref="ArgumentNullException"><paramref name="error"/> is null.</exception>
    public PlexonKnowledgeScannedException(PlexonException error)
        : base(error ?? throw new ArgumentNullException(nameof(error)))
    {
    }
}

/// <summary>
/// Names an OpenAI vector store to import into a knowledge store. <see cref="object.ToString"/>,
/// string interpolation and a logger's message show <c>(hidden)</c> in the place of
/// <see cref="ApiKey"/>, and System.Text.Json leaves the key out. A tool that reads the properties
/// by reflection, such as a destructuring logger or an object dumper, can still print it. The body
/// the import sends is written apart.
/// </summary>
public sealed record OpenAiImport
{
    /// <summary>
    /// An OpenAI key that can read the vector store. Required. It is used for this one run and kept
    /// nowhere, by the server or by this library. <see cref="object.ToString"/>, string
    /// interpolation and a logger's message show <c>(hidden)</c> in its place, and System.Text.Json
    /// leaves it out; a tool that reads the properties by reflection can still print it.
    /// </summary>
    [JsonIgnore]
    public string ApiKey { get; init => field = value ?? ""; } = "";

    /// <summary>The vector store's id, <c>vs_</c> and up to 64 letters and digits. Required.</summary>
    public string VectorStoreId { get; init => field = value ?? ""; } = "";

    /// <summary>
    /// The store to import into: an id, a slug or an alias. Empty uses the store an earlier import
    /// of this vector store made, else a new store. Never together with <see cref="Name"/>.
    /// </summary>
    public string? Store { get; init; }

    /// <summary>
    /// The name of a new store. Empty takes the vector store's own name. Never together with
    /// <see cref="Store"/>.
    /// </summary>
    public string? Name { get; init; }

    /// <summary>
    /// Deletes the documents of this vector store whose file is gone from it. Documents uploaded by
    /// hand or from another vector store are never touched.
    /// </summary>
    public bool Prune { get; init; }

    // The key is never printed: a record's ToString lands in logs.
    private bool PrintMembers(StringBuilder b)
    {
        b.Append("ApiKey = ").Append(ApiKey.Length == 0 ? "" : "(hidden)");
        b.Append(", VectorStoreId = ").Append(VectorStoreId);
        b.Append(", Store = ").Append(Store);
        b.Append(", Name = ").Append(Name);
        b.Append(", Prune = ").Append(Prune ? "True" : "False");
        return true;
    }
}

/// <summary>One file of the vector store that was not stored: its name and a sentence that says why.</summary>
public sealed record OpenAiImportFailure
{
    /// <summary>The file's name.</summary>
    [JsonPropertyName("name")]
    public string Name { get; init => field = value ?? ""; } = "";

    /// <summary>Why it was not stored.</summary>
    [JsonPropertyName("error")]
    public string Error { get; init => field = value ?? ""; } = "";
}

/// <summary>What an import did.</summary>
public sealed record OpenAiImportResult
{
    /// <summary>The store the files went into, null when the run was cut short before one was picked.</summary>
    [JsonPropertyName("store")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public KnowledgeStore? Store { get; init; }

    /// <summary>Counts the files stored.</summary>
    [JsonPropertyName("imported")]
    public int Imported { get; init; }

    /// <summary>
    /// Counts the files the store already held, read by the server's current reader or a newer one.
    /// </summary>
    [JsonPropertyName("skipped")]
    public int Skipped { get; init; }

    /// <summary>The files not stored. Never null: a run with none has an empty list.</summary>
    [JsonPropertyName("failed")]
    public IReadOnlyList<OpenAiImportFailure> Failed { get; init => field = PlexonClient.ReadOnly(value); } = [];

    /// <summary>
    /// Counts the documents whose file is gone from the vector store: deleted with
    /// <see cref="OpenAiImport.Prune"/>, kept without it.
    /// </summary>
    [JsonPropertyName("removed_upstream")]
    public int RemovedUpstream { get; init; }

    /// <summary>
    /// False when the run stopped before the last file, for one of two reasons. Its 10 minutes ran
    /// out: call the import again and it picks up the rest. Or a limit stopped it (your company's
    /// storage, the store's size or its 10,000 documents): the last entry of <see cref="Failed"/>
    /// says which, and calling again stops at the same file until room is made.
    /// </summary>
    [JsonPropertyName("done")]
    public bool Done { get; init; }
}

/// <summary><c>{"removed":7}</c>, the answer of emptying a store.</summary>
internal sealed class KnowledgeEmptiedWire
{
    [JsonPropertyName("removed")]
    public int Removed { get; init; }
}

/// <summary>The knowledge store routes. They need a company key and are free.</summary>
public sealed partial class PlexonClient
{
    private const string KnowledgePath = PaygPath + "/knowledge/stores";

    /// <summary>
    /// The largest file <see cref="UploadKnowledgeDocumentAsync"/> sends, 50 MB: the most a Plexon
    /// server can be set to take. The server's own limit is lower, 25 MB unless Plexon changed it,
    /// and a file over it answers <see cref="ErrorKey.KnowledgeFileTooLarge"/>.
    /// </summary>
    public const int MaxKnowledgeFileBytes = 50 << 20;

    /// <summary>Lists your company's stores. It is free.</summary>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <exception cref="PlexonWrongKeyException">The client has a user key. Nothing is sent.</exception>
    /// <exception cref="PlexonException">The server refused the call.</exception>
    public async Task<Knowledge> GetKnowledgeStoresAsync(CancellationToken cancellationToken = default)
    {
        RequireCompanyKey();
        var (knowledge, _) = await CallAsync(new PlexonRequest(HttpMethod.Get, KnowledgePath), PlexonJsonContext.Default.Knowledge, cancellationToken).ConfigureAwait(false);
        return knowledge;
    }

    /// <summary>Checks the key and the id and answers the store's path, the id escaped as one segment.</summary>
    private string StorePath(string id, string paramName)
    {
        RequireCompanyKey();
        return KnowledgePath + "/" + PathSegment(id, paramName);
    }

    /// <summary>
    /// Reads one store and its documents. It is free. An id that is not one of your company's stores
    /// answers <see cref="ErrorKey.KnowledgeStoreNotFound"/>.
    /// </summary>
    /// <param name="id">The store's id.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <exception cref="PlexonWrongKeyException">The client has a user key. Nothing is sent.</exception>
    /// <exception cref="ArgumentException">The id is empty, <c>.</c> or <c>..</c>. Nothing is sent.</exception>
    /// <exception cref="PlexonException">The server refused the call.</exception>
    public async Task<KnowledgeStoreDetail> GetKnowledgeStoreAsync(string id, CancellationToken cancellationToken = default)
    {
        var path = StorePath(id, nameof(id));
        var (detail, _) = await CallAsync(new PlexonRequest(HttpMethod.Get, path), PlexonJsonContext.Default.KnowledgeStoreDetail, cancellationToken).ConfigureAwait(false);
        return detail;
    }

    /// <summary>
    /// Creates an empty store named <paramref name="name"/> and answers it. It is free. The change
    /// may add a slug, a description and aliases; a name set in the change replaces
    /// <paramref name="name"/>. A company has at most 1,000 stores.
    /// </summary>
    /// <param name="name">The store's name: 1 to 120 characters of plain text.</param>
    /// <param name="change">A slug, a description and aliases, or null for none.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <exception cref="PlexonWrongKeyException">The client has a user key. Nothing is sent.</exception>
    /// <exception cref="ArgumentException">The name is empty. Nothing is sent.</exception>
    /// <exception cref="PlexonException">
    /// The server refused the call, such as with <see cref="ErrorKey.KnowledgeSlugTaken"/>.
    /// </exception>
    public Task<KnowledgeStore> CreateKnowledgeStoreAsync(string name, KnowledgeStoreChange? change = null, CancellationToken cancellationToken = default)
    {
        RequireCompanyKey();
        if (string.IsNullOrEmpty(name))
        {
            throw new ArgumentException("plexon: a knowledge store needs a name", nameof(name));
        }
        change ??= new KnowledgeStoreChange();
        var body = PlexonJson.Body(w => change.WriteTo(w, name));
        return StoreCallAsync(new PlexonRequest(HttpMethod.Post, KnowledgePath) { Content = body }, cancellationToken);
    }

    /// <summary>
    /// Changes the members the change names and answers the store after the change. It is free.
    /// What the change does not name is left as it is; an empty change writes nothing and the store
    /// comes back as it was. The server checks every member before it writes any.
    /// </summary>
    /// <param name="id">The store's id.</param>
    /// <param name="change">The change.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <exception cref="PlexonWrongKeyException">The client has a user key. Nothing is sent.</exception>
    /// <exception cref="ArgumentException">The id is empty, <c>.</c> or <c>..</c>. Nothing is sent.</exception>
    /// <exception cref="PlexonException">The server refused the call.</exception>
    public Task<KnowledgeStore> UpdateKnowledgeStoreAsync(string id, KnowledgeStoreChange change, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(change);
        var path = StorePath(id, nameof(id));
        var body = PlexonJson.Body(w => change.WriteTo(w));
        return StoreCallAsync(new PlexonRequest(HttpMethod.Put, path) { Content = body }, cancellationToken);
    }

    private async Task<KnowledgeStore> StoreCallAsync(PlexonRequest request, CancellationToken cancellationToken)
    {
        var (store, _) = await CallAsync(request, PlexonJsonContext.Default.KnowledgeStore, cancellationToken).ConfigureAwait(false);
        return store;
    }

    /// <summary>
    /// Changes the store's name alone. It is <see cref="UpdateKnowledgeStoreAsync"/> with
    /// <see cref="KnowledgeStoreChange.Name"/>.
    /// </summary>
    /// <param name="id">The store's id.</param>
    /// <param name="name">The new name: 1 to 120 characters of plain text.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <exception cref="PlexonWrongKeyException">The client has a user key. Nothing is sent.</exception>
    /// <exception cref="ArgumentException">The id or the name is empty. Nothing is sent.</exception>
    /// <exception cref="PlexonException">The server refused the call.</exception>
    public Task<KnowledgeStore> RenameKnowledgeStoreAsync(string id, string name, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(name))
        {
            RequireCompanyKey();
            throw new ArgumentException("plexon: a knowledge store needs a name", nameof(name));
        }
        return UpdateKnowledgeStoreAsync(id, new KnowledgeStoreChange().Name(name), cancellationToken);
    }

    /// <summary>Deletes the store with every document in it. It is free and cannot be undone.</summary>
    /// <param name="id">The store's id.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <exception cref="PlexonWrongKeyException">The client has a user key. Nothing is sent.</exception>
    /// <exception cref="ArgumentException">The id is empty, <c>.</c> or <c>..</c>. Nothing is sent.</exception>
    /// <exception cref="PlexonException">The server refused the call.</exception>
    public async Task DeleteKnowledgeStoreAsync(string id, CancellationToken cancellationToken = default)
    {
        var path = StorePath(id, nameof(id));
        await CallAsync(new PlexonRequest(HttpMethod.Delete, path), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Removes every document of a store and keeps the store: its id, slug, name, description and
    /// aliases stay, so whatever names the store goes on finding it. It answers how many documents
    /// went, failed ones included, and 0 for a store that was already empty. It is free and cannot
    /// be undone.
    /// </summary>
    /// <remarks>
    /// It is how a store's documents are replaced: empty it, then upload the new files with
    /// <see cref="UploadKnowledgeDocumentAsync"/>. Until they are in, a search of the store finds
    /// nothing new, and for up to a minute it can still return passages of the removed documents.
    /// A store imported from OpenAI is an uploaded one afterwards: its
    /// <see cref="KnowledgeStore.SourceKind"/> reads <see cref="KnowledgeSourceKind.Upload"/>. Its
    /// aliases stay, the vector store's id among them, and while that alias is on the store a later
    /// import of that vector store lands in the same store.
    /// </remarks>
    /// <param name="id">The store's id.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The number of documents removed.</returns>
    /// <exception cref="PlexonWrongKeyException">The client has a user key. Nothing is sent.</exception>
    /// <exception cref="ArgumentException"><paramref name="id"/> is empty, <c>.</c> or <c>..</c>. Nothing is sent.</exception>
    /// <exception cref="PlexonException">The server refused the call.</exception>
    public async Task<int> EmptyKnowledgeStoreAsync(string id, CancellationToken cancellationToken = default)
    {
        var path = StorePath(id, nameof(id)) + "/empty";
        var (emptied, _) = await CallAsync(new PlexonRequest(HttpMethod.Post, path), PlexonJsonContext.Default.KnowledgeEmptiedWire, cancellationToken).ConfigureAwait(false);
        return emptied.Removed;
    }

    /// <summary>
    /// Deletes one document of a store. It is free. A document that is not in the store answers
    /// <see cref="ErrorKey.KnowledgeDocumentNotFound"/>.
    /// </summary>
    /// <param name="storeId">The store's id.</param>
    /// <param name="documentId">The document's id.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <exception cref="PlexonWrongKeyException">The client has a user key. Nothing is sent.</exception>
    /// <exception cref="ArgumentException">An id is empty, <c>.</c> or <c>..</c>. Nothing is sent.</exception>
    /// <exception cref="PlexonException">The server refused the call.</exception>
    public async Task DeleteKnowledgeDocumentAsync(string storeId, string documentId, CancellationToken cancellationToken = default)
    {
        var path = StorePath(storeId, nameof(storeId)) + "/documents/" + PathSegment(documentId, nameof(documentId));
        await CallAsync(new PlexonRequest(HttpMethod.Delete, path), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// The media type sent on the file part, by the file's extension in lowercase, when the upload
    /// names none. The server picks its reader by the extension first and keeps the type sent. Any
    /// other extension is sent as <c>application/octet-stream</c>: the server then reads a PDF, a
    /// Word file or a workbook by its content, and refuses text. The same table as Go's.
    /// </summary>
    private static readonly Dictionary<string, string> KnowledgeMediaTypes = new(StringComparer.Ordinal)
    {
        [".md"] = "text/markdown",
        [".markdown"] = "text/markdown",
        [".txt"] = "text/plain",
        [".text"] = "text/plain",
        [".html"] = "text/html",
        [".htm"] = "text/html",
        [".csv"] = "text/csv",
        [".tsv"] = "text/tab-separated-values",
        [".json"] = "application/json",
        [".pdf"] = "application/pdf",
        [".docx"] = "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        [".xlsx"] = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
    };

    /// <summary>The media type of a file name with no folder: its extension from the last dot, in lowercase, through the table.</summary>
    internal static string KnowledgeMediaType(string name)
    {
        var dot = name.LastIndexOf('.');
        var ext = dot < 0 ? "" : name[dot..].ToLowerInvariant();
        return KnowledgeMediaTypes.GetValueOrDefault(ext, "application/octet-stream");
    }

    /// <summary>
    /// Reads a file into a store and answers the document. It is free. A file with the same path and
    /// name as a document of the store replaces it and keeps its id. When the store already holds a
    /// ready document there with the same bytes, media type and encoding, nothing is written and the
    /// answer has <see cref="KnowledgeDocument.Unchanged"/> set. The one exception: after a change of
    /// Plexon's reader, the first upload of the same bytes reads the document again and answers as a
    /// replace, and the next one is unchanged.
    /// <para>
    /// The file is streamed from where it stands. One that can seek and has more than
    /// <see cref="MaxKnowledgeFileBytes"/> left is refused before anything is sent; one that cannot
    /// seek is sent as it is. The server's own limit is lower, 25 MB unless Plexon changed it: a file
    /// over it answers <see cref="ErrorKey.KnowledgeFileTooLarge"/> with
    /// <see cref="PlexonException.LimitName"/> <c>bytes</c> and leaves nothing in the store. The file
    /// must also fit in your company's storage (<see cref="ErrorKey.KnowledgeQuotaExceeded"/>) and in
    /// the store (<see cref="ErrorKey.KnowledgeStoreTooLarge"/>). An empty file, a name over 255
    /// bytes, a <see cref="KnowledgeUpload.Path"/> that breaks its rule, an
    /// <see cref="KnowledgeUpload.Encoding"/> the server does not know and a store that already
    /// holds 10,000 documents answer a <see cref="PlexonException"/> with the key
    /// <see cref="ErrorKey.InvalidRequest"/> (400) and the server's sentence.
    /// </para>
    /// <para>
    /// The server can hold the call up to 30 seconds for a free slot before it reads the body, and
    /// up to 60 seconds reading the file after it arrived, so give the cancellation token about two
    /// minutes beyond the time the transfer takes. The body must keep arriving: a pause of 30
    /// seconds, or 5 minutes in all, answers <see cref="ErrorKey.KnowledgeUploadTimeout"/>, and the
    /// file can be sent again. <see cref="ErrorKey.KnowledgeBusy"/> means no slot freed up: try again
    /// in a minute.
    /// </para>
    /// <para>
    /// A file the reader cannot read is refused, and the refusal leaves a failed document in the
    /// store, named by its <see cref="PlexonException.DocumentId"/>. It counts against your company's
    /// storage until an upload of the same path and name replaces it, or
    /// <see cref="DeleteKnowledgeDocumentAsync"/> deletes it. Text that is not UTF-8 answers a
    /// <see cref="PlexonKnowledgeNotUtf8Exception"/>: send it again with its
    /// <see cref="KnowledgeUpload.Encoding"/>. A PDF whose pages are images, with no text, answers a
    /// <see cref="PlexonKnowledgeScannedException"/>. A file over a limit of the reader answers
    /// <see cref="ErrorKey.KnowledgeFileTooLarge"/> with <see cref="PlexonException.LimitName"/> set:
    /// show the server's sentence, which for a workbook says to upload the sheet as csv. Any other
    /// failure answers <see cref="ErrorKey.KnowledgeFileUnreadable"/>.
    /// </para>
    /// </summary>
    /// <param name="storeId">The store's id.</param>
    /// <param name="upload">The file, its name, and an optional folder, encoding and media type.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <exception cref="PlexonWrongKeyException">The client has a user key. Nothing is sent.</exception>
    /// <exception cref="ArgumentException">
    /// The store id is empty, <c>.</c> or <c>..</c>, the upload has no file, its file name is empty
    /// or holds a slash, a backslash or a control character, its media type holds a control
    /// character, or the file can seek and has more than <see cref="MaxKnowledgeFileBytes"/> left.
    /// Nothing is sent.
    /// </exception>
    /// <exception cref="PlexonKnowledgeNotUtf8Exception">The file is text that is not UTF-8.</exception>
    /// <exception cref="PlexonKnowledgeScannedException">The file is a PDF whose pages are images.</exception>
    /// <exception cref="PlexonException">The server refused the file or the call.</exception>
    public async Task<KnowledgeDocument> UploadKnowledgeDocumentAsync(string storeId, KnowledgeUpload upload, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(upload);
        var path = StorePath(storeId, nameof(storeId)) + "/documents";
        var name = upload.FileName ?? "";
        if (upload.File is null)
        {
            throw new ArgumentException("plexon: a knowledge upload needs a File", nameof(upload));
        }
        if (name.Length == 0)
        {
            throw new ArgumentException("plexon: a knowledge upload needs a FileName with its extension", nameof(upload));
        }
        if (name.AsSpan().IndexOfAny('/', '\\') >= 0)
        {
            throw new ArgumentException("plexon: a knowledge upload's FileName is a name with no folder: put the folder in Path", nameof(upload));
        }
        // A control character in the name or the media type would break the part's header line on
        // the wire. char.IsControl holds for the C0 and C1 ranges and U+007F, as Go's
        // unicode.IsControl does.
        if (HasControl(name))
        {
            throw new ArgumentException("plexon: a knowledge upload's FileName cannot hold a control character", nameof(upload));
        }
        var mediaType = upload.MediaType ?? "";
        if (HasControl(mediaType))
        {
            throw new ArgumentException("plexon: a knowledge upload's MediaType cannot hold a control character", nameof(upload));
        }
        // The library streams the file, so it can only measure one that can seek. One that cannot
        // is sent as it is, and the server refuses it when it is too large.
        if (upload.File.CanSeek && upload.File.Length - upload.File.Position is var left && left > MaxKnowledgeFileBytes)
        {
            throw new ArgumentException($"plexon: the file is {left} bytes, over the {MaxKnowledgeFileBytes} an upload can carry (MaxKnowledgeFileBytes)", nameof(upload));
        }

        // The parts are written as Go's mime/multipart writes them. .NET's own Add writes
        // name=file; filename=...; filename*=utf-8''..., refuses a quote in the name, and encodes
        // other text as =?utf-8?B?...?=, which a reader that finds no filename* takes literally.
        var form = new MultipartFormDataContent
        {
            HeaderEncodingSelector = static (_, _) => System.Text.Encoding.UTF8,
        };
        var file = new UnownedStreamContent(upload.File);
        file.Headers.TryAddWithoutValidation("Content-Disposition", $"form-data; name=\"file\"; filename=\"{EscapeQuotes(name)}\"");
        if (mediaType.Length != 0)
        {
            // As it is given, unparsed, as Go sends it.
            file.Headers.TryAddWithoutValidation("Content-Type", mediaType);
        }
        else
        {
            file.Headers.ContentType = new MediaTypeHeaderValue(KnowledgeMediaType(name));
        }
        form.Add(file);
        AddField(form, "path", upload.Path);
        AddField(form, "encoding", upload.Encoding);

        try
        {
            var (doc, _) = await CallAsync(new PlexonRequest(HttpMethod.Post, path) { Content = form }, PlexonJsonContext.Default.KnowledgeDocument, cancellationToken).ConfigureAwait(false);
            return doc;
        }
        catch (PlexonException e) when (e.Key == ErrorKey.KnowledgeFileNotUtf8)
        {
            // The two refusals that need their own handling get their own type, by the key alone.
            throw new PlexonKnowledgeNotUtf8Exception(e);
        }
        catch (PlexonException e) when (e.Key == ErrorKey.KnowledgeFileScanned)
        {
            throw new PlexonKnowledgeScannedException(e);
        }

        static void AddField(MultipartFormDataContent form, string name, string? value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return;
            }
            var part = new ByteArrayContent(System.Text.Encoding.UTF8.GetBytes(value));
            part.Headers.TryAddWithoutValidation("Content-Disposition", $"form-data; name=\"{name}\"");
            form.Add(part);
        }
    }

    /// <summary>
    /// Whether <paramref name="s"/> holds a character <see cref="char.IsControl(char)"/> holds for:
    /// U+0000 to U+001F and U+007F to U+009F.
    /// </summary>
    private static bool HasControl(string s) => s.AsSpan().ContainsAnyInRange('\0', '\u001f') || s.AsSpan().ContainsAnyInRange('\u007f', '\u009f');

    /// <summary>Escapes a backslash and a quote as Go's mime/multipart does in a quoted file name.</summary>
    private static string EscapeQuotes(string s) => s.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal);

    /// <summary>
    /// Copies the files of an OpenAI vector store into a knowledge store and answers what it did,
    /// even when some files failed. It is free.
    /// <para>
    /// A second import of the same vector store is a sync: files the store holds are skipped, new
    /// ones are added, and with <see cref="OpenAiImport.Prune"/> the ones gone from the vector store
    /// are deleted. After a change of Plexon's reader the first sync reads every file again and counts
    /// it in <see cref="OpenAiImportResult.Imported"/>, and the sync after it skips them. A run has
    /// 10 minutes. A run that stops early answers
    /// <see cref="OpenAiImportResult.Done"/> false and no exception: when time ran out, calling it
    /// again picks up the rest; when a limit stopped it, the reason is the last entry of
    /// <see cref="OpenAiImportResult.Failed"/>, and calling again helps only after room is made. A
    /// loop that calls again should stop when a run stored nothing
    /// (<see cref="OpenAiImportResult.Imported"/> is 0).
    /// </para>
    /// <para>
    /// The key is sent to the Plexon server for this run alone and is never put into an exception
    /// of this library. <see cref="ErrorKey.OpenAiKeyRefused"/> means OpenAI refused it;
    /// <see cref="ErrorKey.OpenAiVectorStoreNotFound"/> that the key cannot see that vector store;
    /// <see cref="ErrorKey.OpenAiUnreachable"/> that OpenAI could not be reached, and a later call
    /// may succeed. A third import while two are already running waits 30 seconds, then answers
    /// <see cref="ErrorKey.KnowledgeBusy"/> (503 knowledge_busy), which is retryable.
    /// </para>
    /// </summary>
    /// <param name="import">The vector store, the key, and where to import.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <exception cref="PlexonWrongKeyException">The client has a user key. Nothing is sent.</exception>
    /// <exception cref="ArgumentException">
    /// The key or the vector store id is empty or blank, or both <see cref="OpenAiImport.Store"/> and
    /// <see cref="OpenAiImport.Name"/> are set. Nothing is sent.
    /// </exception>
    /// <exception cref="PlexonException">The server refused the import.</exception>
    public async Task<OpenAiImportResult> ImportOpenAiVectorStoreAsync(OpenAiImport import, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(import);
        RequireCompanyKey();
        var key = (import.ApiKey ?? "").Trim();
        var vectorStoreId = (import.VectorStoreId ?? "").Trim();
        // No message here repeats a value: the key must never reach an exception or a log.
        if (key.Length == 0)
        {
            throw new ArgumentException("plexon: an OpenAI import needs an ApiKey", nameof(import));
        }
        if (vectorStoreId.Length == 0)
        {
            throw new ArgumentException("plexon: an OpenAI import needs a VectorStoreId", nameof(import));
        }
        if (!string.IsNullOrEmpty(import.Store) && !string.IsNullOrEmpty(import.Name))
        {
            throw new ArgumentException("plexon: an OpenAI import takes a Store to import into or a Name for a new store, not both", nameof(import));
        }
        var body = PlexonJson.Body(w =>
        {
            w.WriteStartObject();
            w.WriteString("api_key", key);
            w.WriteString("vector_store_id", vectorStoreId);
            if (!string.IsNullOrEmpty(import.Store))
            {
                w.WriteString("store", import.Store);
            }
            if (!string.IsNullOrEmpty(import.Name))
            {
                w.WriteString("name", import.Name);
            }
            if (import.Prune)
            {
                w.WriteBoolean("prune", true);
            }
            w.WriteEndObject();
        });
        var (result, _) = await CallAsync(new PlexonRequest(HttpMethod.Post, KnowledgePath + "/import/openai") { Content = body }, PlexonJsonContext.Default.OpenAiImportResult, cancellationToken).ConfigureAwait(false);
        return result;
    }

    /// <summary>
    /// Downloads every document of a store as one zip archive, written to
    /// <paramref name="destination"/>. It is free.
    /// <para>
    /// A document you uploaded is in the archive byte for byte, in its folder and under its own
    /// name, and a failed document is there too. A document that came through the OpenAI import is
    /// the text OpenAI handed over, never the PDF or the Word file, so one whose name ends in
    /// another format's extension gets <c>.txt</c> added (<c>price-list.pdf.txt</c>);
    /// <c>handbook.md</c> keeps its name. A name Windows cannot hold is respelled with underscores
    /// (<c>a:b.md</c> comes back as <c>a_b.md</c>), and of two names that differ only in case one
    /// is numbered (<c>Notes-2.md</c>).
    /// </para>
    /// <para>
    /// The archive can be as large as the store, and the library never holds it whole: each piece is
    /// written to <paramref name="destination"/> as it arrives, from where that stream stands. The
    /// call has no time limit of its own, so bound a download with the cancellation token. The
    /// server ends one whose reader takes nothing for 30 seconds, or that needs more than 30
    /// minutes in all.
    /// </para>
    /// <para>
    /// A refusal is thrown before anything is written. <see cref="ErrorKey.KnowledgeStoreNotFound"/>
    /// means the id is not one of your company's stores; a slug or an alias in its place answers
    /// the same. The server runs two downloads at a time. A third waits up to 30 seconds for one to
    /// end, then answers <see cref="ErrorKey.KnowledgeBusy"/>, which is retryable: try again in a
    /// minute. A store emptied just as the download began answers the same key.
    /// </para>
    /// <para>
    /// Once the first byte is out the server can no longer answer an error, so it cuts the
    /// connection when a download breaks on the way, and the read here throws. A body that ends
    /// quietly is checked for the end a zip has, and one without it throws an
    /// <see cref="EndOfStreamException"/>. So a call that returns has written a whole archive.
    /// After any exception, a cancelled token included, what reached
    /// <paramref name="destination"/> is not one: discard it and download again.
    /// </para>
    /// <para>
    /// An exception of <paramref name="destination"/>'s own, a full disk or a closed stream, is
    /// thrown as it is.
    /// </para>
    /// </summary>
    /// <param name="storeId">The store's id.</param>
    /// <param name="destination">Where the archive goes. It is neither moved nor disposed.</param>
    /// <param name="cancellationToken">Cancels the download.</param>
    /// <returns>How many bytes were written to <paramref name="destination"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="destination"/> is null. Nothing is sent.</exception>
    /// <exception cref="PlexonWrongKeyException">The client has a user key. Nothing is sent.</exception>
    /// <exception cref="ArgumentException">The store id is empty, <c>.</c> or <c>..</c>. Nothing is sent.</exception>
    /// <exception cref="PlexonException">The server refused the download. Nothing was written.</exception>
    /// <exception cref="IOException">
    /// The download broke after it began. What <paramref name="destination"/> holds is not a whole
    /// archive.
    /// </exception>
    /// <exception cref="EndOfStreamException">
    /// The body ended quietly before the archive's end. Every byte that came is in
    /// <paramref name="destination"/>.
    /// </exception>
    /// <exception cref="HttpRequestException">The server could not be reached.</exception>
    public async Task<long> DownloadKnowledgeStoreAsync(string storeId, Stream destination, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(destination);
        var path = StorePath(storeId, nameof(storeId)) + "/documents.zip";
        var request = new PlexonRequest(HttpMethod.Get, path);
        // The answer is a zip; a refusal is still the JSON error body.
        request.Headers["Accept"] = "application/zip, application/json";
        // SendAsync answers when the headers have arrived and reads a refusal's body itself. The
        // archive is read here, with no timeout on the client to cut a long one.
        using var resp = await SendAsync(request, cancellationToken).ConfigureAwait(false);
        var tail = new ZipTail();
        var written = await Media.CopyBodyAsync(resp.Content, destination, cancellationToken, tail).ConfigureAwait(false);
        // The server's cut fails the read above. Something on the way can still turn it into a
        // quiet end, and then only the archive can say it is short.
        if (!tail.Whole)
        {
            throw new EndOfStreamException("plexon: download " + path + ": the archive stopped before its end");
        }
        return written;
    }
}

/// <summary>
/// What one served call of a knowledge tool cost. It is not the <see cref="Plexon.Metered"/> of a
/// chat answer: it has one member, because the answer is written before the debit and the balance
/// after it is not known yet. A refusal carries none.
/// </summary>
public sealed record KnowledgeMetered
{
    /// <summary>
    /// The cost, a million to the credit: 100,000, which is 0.1 credit, today. It is the amount of
    /// the row the call wrote to the account's history.
    /// </summary>
    [JsonPropertyName("cost_microcredits")]
    public long CostMicrocredits { get; init; }

    /// <summary>
    /// The cost in credits, such as 0.1. An answer with no charge on it has a null
    /// <see cref="KnowledgeMetered"/>: read it as <c>result.Metered?.Credits ?? 0</c>.
    /// </summary>
    [JsonIgnore]
    public decimal Credits => CostMicrocredits / 1_000_000m;
}

/// <summary>
/// A search of the company's stores. A member left at its zero value or empty is not sent, and the
/// server's default applies.
/// </summary>
public sealed record KnowledgeSearchRequest
{
    /// <summary>
    /// What to look for: a standalone question or phrase that names the thing asked about, in the
    /// language the documents are written in. Required. The server reads its first 2,000 characters.
    /// </summary>
    [JsonPropertyName("query")]
    public string Query { get; init => field = value ?? ""; } = "";

    /// <summary>
    /// Up to 4 other wordings of the same question: synonyms, the terms a document would use, a
    /// translation. More than 4 are cut.
    /// </summary>
    [JsonPropertyName("queries")]
    public IReadOnlyList<string>? Queries { get; init; }

    /// <summary>
    /// The stores to search, each by its id, slug or alias, at most 16, and fewer when they are
    /// large. Empty searches every store of the company, which works only while it has 16 or fewer.
    /// They are sent as you give them. Code that builds this list from a filter must not send it
    /// empty by accident: an empty list is every store, not none.
    /// </summary>
    [JsonPropertyName("stores")]
    public IReadOnlyList<string>? Stores { get; init; }

    /// <summary>
    /// How many passages to return, 1 to 20. Zero is the server's default, 6; more than 20 reads as 20.
    /// </summary>
    [JsonPropertyName("max_results")]
    public int MaxResults { get; init; }

    /// <summary>Writes the tool's arguments: only the members set, as Go's omitempty leaves them out.</summary>
    internal void WriteTo(Utf8JsonWriter w)
    {
        w.WriteStartObject();
        w.WriteString("query", Query ?? "");
        KnowledgeArguments.WriteList(w, "queries", Queries);
        KnowledgeArguments.WriteList(w, "stores", Stores);
        if (MaxResults != 0)
        {
            w.WriteNumber("max_results", MaxResults);
        }
        w.WriteEndObject();
    }
}

/// <summary>One passage a search found.</summary>
public sealed record KnowledgeHit
{
    /// <summary>
    /// Names the passage for <see cref="Account.KnowledgeReadAsync"/>. Copy it whole. It stops
    /// working when its document changes.
    /// </summary>
    [JsonPropertyName("ref")]
    public string Ref { get; init => field = value ?? ""; } = "";

    /// <summary>The slug of the store the passage is in.</summary>
    [JsonPropertyName("store")]
    public string Store { get; init => field = value ?? ""; } = "";

    /// <summary>
    /// The document the passage is in, to hand back as it is in
    /// <see cref="KnowledgeReadRequest.Document"/>.
    /// </summary>
    [JsonPropertyName("document")]
    public string Document { get; init => field = value ?? ""; } = "";

    /// <summary>
    /// Where the passage sits, outermost first: the file's title, then a sheet or page, then the
    /// headings above it.
    /// </summary>
    [JsonPropertyName("path")]
    public IReadOnlyList<string> Path { get; init => field = value ?? []; } = [];

    /// <summary>The passage's own label, such as a term it defines or the row it is. Often empty.</summary>
    [JsonPropertyName("key")]
    public string Key { get; init => field = value ?? ""; } = "";

    /// <summary>
    /// The passage's text, cut at 4,000 characters; <see cref="Truncated"/> then says so, and a read
    /// of <see cref="Ref"/> gives all of it.
    /// </summary>
    [JsonPropertyName("text")]
    public string Text { get; init => field = value ?? ""; } = "";

    /// <summary>
    /// How well the passage matches, higher is better, with three significant digits. Compare it
    /// only with the other results of the same answer: a search with
    /// <see cref="KnowledgeSearchRequest.Queries"/> and one without score on different scales.
    /// </summary>
    [JsonPropertyName("score")]
    public double Score { get; init; }

    /// <summary>The words of the query and its other wordings that the passage holds.</summary>
    [JsonPropertyName("match")]
    public IReadOnlyList<string> Match { get; init => field = value ?? []; } = [];

    /// <summary>How many near-identical passages this one stands for.</summary>
    [JsonPropertyName("similar")]
    public int Similar { get; init; }

    /// <summary>True when <see cref="Text"/> was cut.</summary>
    [JsonPropertyName("truncated")]
    public bool Truncated { get; init; }
}

/// <summary>What a search found.</summary>
public sealed record KnowledgeSearchResult
{
    /// <summary>The query as it was searched: white space tidied, and at most its first 2,000 characters.</summary>
    [JsonPropertyName("query")]
    public string Query { get; init => field = value ?? ""; } = "";

    /// <summary>
    /// The passages found, best match first. Never null: an empty list is a search that found
    /// nothing, which is served and charged, and <see cref="Note"/> then says what to try.
    /// </summary>
    [JsonPropertyName("results")]
    public IReadOnlyList<KnowledgeHit> Results { get; init => field = value ?? []; } = [];

    /// <summary>Set when nothing was found or the company has no stores.</summary>
    [JsonPropertyName("note")]
    public string Note { get; init => field = value ?? ""; } = "";

    /// <summary>What the call cost.</summary>
    [JsonPropertyName("metered")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public KnowledgeMetered? Metered { get; init; }
}

/// <summary>
/// What to read. Which members are set picks one of five reads:
/// <list type="bullet">
/// <item><see cref="Ref"/> alone (with <see cref="Before"/>, <see cref="After"/>,
/// <see cref="MaxChars"/>): the passage and the passages around it, two either side when
/// <see cref="Before"/> and <see cref="After"/> are both zero.</item>
/// <item><see cref="Store"/> and <see cref="Document"/>: the document's outline.</item>
/// <item><see cref="Store"/>, <see cref="Document"/> and <see cref="Page"/>: that page of the
/// document's text.</item>
/// <item><see cref="Store"/> alone: the list of the store's documents.</item>
/// <item>Nothing set: the list of the company's stores. A read needs no member.</item>
/// </list>
/// <see cref="Page"/> means two things: with <see cref="Store"/> and <see cref="Document"/> it is the
/// page of the text, and with a list it is the page of the list, 200 entries to a page. Both count
/// from 1. A member left at its zero value or empty is not sent.
/// </summary>
public sealed record KnowledgeReadRequest
{
    /// <summary>
    /// A ref from a search result or an outline. Send it alone, with no <see cref="Store"/>,
    /// <see cref="Document"/> or <see cref="Page"/>.
    /// </summary>
    [JsonPropertyName("ref")]
    public string? Ref { get; init; }

    /// <summary>
    /// With <see cref="Ref"/>, how many passages before it to return, 0 to 20. When
    /// <see cref="Before"/> and <see cref="After"/> are both zero the server returns 2 each.
    /// </summary>
    [JsonPropertyName("before")]
    public int Before { get; init; }

    /// <summary>With <see cref="Ref"/>, how many passages after it to return, 0 to 20.</summary>
    [JsonPropertyName("after")]
    public int After { get; init; }

    /// <summary>A store's id, slug or alias.</summary>
    [JsonPropertyName("store")]
    public string? Store { get; init; }

    /// <summary>A document as a search result or the list names it.</summary>
    [JsonPropertyName("document")]
    public string? Document { get; init; }

    /// <summary>The page of the text or of the list, from 1.</summary>
    [JsonPropertyName("page")]
    public int Page { get; init; }

    /// <summary>
    /// About how many characters of text to return, 500 to 20,000. Zero is the server's default,
    /// 6,000. A passage is never cut, so one longer than this comes back whole. It also sets the size
    /// of a page of text.
    /// </summary>
    [JsonPropertyName("max_chars")]
    public int MaxChars { get; init; }

    /// <summary>Writes the tool's arguments: only the members set, so a read with nothing set sends <c>{}</c>.</summary>
    internal void WriteTo(Utf8JsonWriter w)
    {
        w.WriteStartObject();
        KnowledgeArguments.WriteString(w, "ref", Ref);
        KnowledgeArguments.WriteNumber(w, "before", Before);
        KnowledgeArguments.WriteNumber(w, "after", After);
        KnowledgeArguments.WriteString(w, "store", Store);
        KnowledgeArguments.WriteString(w, "document", Document);
        KnowledgeArguments.WriteNumber(w, "page", Page);
        KnowledgeArguments.WriteNumber(w, "max_chars", MaxChars);
        w.WriteEndObject();
    }
}

/// <summary>Writes the arguments of the two knowledge tools as Go writes them, a member left out when it is empty.</summary>
internal static class KnowledgeArguments
{
    private static readonly JsonWriterOptions Options = new()
    {
        // Text as UTF-8, as Go writes it: the arguments go to the API, never into HTML.
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>The arguments as a JSON object, for <see cref="Account.CallHostedToolAsync"/>.</summary>
    internal static JsonElement Build(Action<Utf8JsonWriter> write)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var w = new Utf8JsonWriter(buffer, Options))
        {
            write(w);
        }
        using var doc = JsonDocument.Parse(buffer.WrittenMemory);
        return doc.RootElement.Clone();
    }

    internal static void WriteString(Utf8JsonWriter w, string name, string? value)
    {
        if (!string.IsNullOrEmpty(value))
        {
            w.WriteString(name, value);
        }
    }

    internal static void WriteNumber(Utf8JsonWriter w, string name, int value)
    {
        if (value != 0)
        {
            w.WriteNumber(name, value);
        }
    }

    internal static void WriteList(Utf8JsonWriter w, string name, IReadOnlyList<string>? values)
    {
        if (values is not { Count: > 0 })
        {
            return;
        }
        w.WriteStartArray(name);
        foreach (var v in values)
        {
            w.WriteStringValue(v ?? "");
        }
        w.WriteEndArray();
    }
}

/// <summary>One passage of a ref read.</summary>
public sealed record KnowledgePassage
{
    /// <summary>Names the passage.</summary>
    [JsonPropertyName("ref")]
    public string Ref { get; init => field = value ?? ""; } = "";

    /// <summary>Where the passage sits, outermost first.</summary>
    [JsonPropertyName("path")]
    public IReadOnlyList<string> Path { get; init => field = value ?? []; } = [];

    /// <summary>The passage's own label. Often empty.</summary>
    [JsonPropertyName("key")]
    public string Key { get; init => field = value ?? ""; } = "";

    /// <summary>The passage's text, whole.</summary>
    [JsonPropertyName("text")]
    public string Text { get; init => field = value ?? ""; } = "";
}

/// <summary>One place in a document's outline.</summary>
public sealed record KnowledgeOutlineEntry
{
    /// <summary>
    /// This place in the document, outermost first: the file's title, then the sheet or page and
    /// headings.
    /// </summary>
    [JsonPropertyName("path")]
    public IReadOnlyList<string> Path { get; init => field = value ?? []; } = [];

    /// <summary>The ref of the first passage under these headings.</summary>
    [JsonPropertyName("ref")]
    public string Ref { get; init => field = value ?? ""; } = "";

    /// <summary>How many characters of text sit under these headings.</summary>
    [JsonPropertyName("chars")]
    public int Chars { get; init; }
}

/// <summary>One document in the list of a store.</summary>
public sealed record KnowledgeDocumentEntry
{
    /// <summary>The document's name, to hand back as it is.</summary>
    [JsonPropertyName("document")]
    public string Document { get; init => field = value ?? ""; } = "";

    /// <summary>How many passages the document holds.</summary>
    [JsonPropertyName("passages")]
    public int Passages { get; init; }

    /// <summary>How many characters of text the document holds.</summary>
    [JsonPropertyName("chars")]
    public int Chars { get; init; }
}

/// <summary>One store in the list of the company's stores.</summary>
public sealed record KnowledgeStoreEntry
{
    /// <summary>
    /// The store's slug, to send as <see cref="KnowledgeReadRequest.Store"/> or in
    /// <see cref="KnowledgeSearchRequest.Stores"/>.
    /// </summary>
    [JsonPropertyName("store")]
    public string Store { get; init => field = value ?? ""; } = "";

    /// <summary>The store's name.</summary>
    [JsonPropertyName("name")]
    public string Name { get; init => field = value ?? ""; } = "";

    /// <summary>What the store holds, at most 300 characters.</summary>
    [JsonPropertyName("description")]
    public string Description { get; init => field = value ?? ""; } = "";

    /// <summary>Counts the store's documents, also any that could not be read.</summary>
    [JsonPropertyName("documents")]
    public int Documents { get; init; }

    /// <summary>How many passages the store holds.</summary>
    [JsonPropertyName("passages")]
    public int Passages { get; init; }
}

/// <summary>Names which of the five reads an answer is (<see cref="KnowledgeReadResult.Kind"/>).</summary>
public static class KnowledgeReadKind
{
    /// <summary>A ref read: the passage and the passages around it.</summary>
    public const string Passages = "passages";

    /// <summary>A document's outline.</summary>
    public const string Outline = "outline";

    /// <summary>A page of a document's text.</summary>
    public const string Page = "page";

    /// <summary>The list of a store's documents.</summary>
    public const string Documents = "documents";

    /// <summary>The list of the company's stores.</summary>
    public const string Stores = "stores";
}

/// <summary>
/// The answer of a read. One type answers all five reads, and each sets its own members:
/// <list type="bullet">
/// <item>passages: <see cref="Store"/>, <see cref="Document"/>, <see cref="Passages"/> (in document
/// order), and <see cref="Truncated"/> with <see cref="Note"/> when passages around the ref were
/// left out to stay within <see cref="KnowledgeReadRequest.MaxChars"/>.</item>
/// <item>outline: <see cref="Store"/>, <see cref="Document"/>, <see cref="Outline"/> and
/// <see cref="Pages"/> (how many pages of text the document has at this
/// <see cref="KnowledgeReadRequest.MaxChars"/>); <see cref="Truncated"/>, <see cref="Total"/> and
/// <see cref="Note"/> when the outline was cut at its first 200 entries.</item>
/// <item>page: <see cref="Store"/>, <see cref="Document"/>, <see cref="Page"/>, <see cref="Pages"/>
/// and <see cref="Text"/>. The text holds each passage's path joined by <c> &gt; </c> on a line above
/// it.</item>
/// <item>documents: <see cref="Store"/>, <see cref="Documents"/>, <see cref="Total"/>, and
/// <see cref="Note"/> when more pages of the list follow or the store has nothing to read.</item>
/// <item>stores: <see cref="Stores"/>, <see cref="Total"/>, and <see cref="Note"/> when more pages
/// follow or the company has no stores.</item>
/// </list>
/// The list of the answer's own kind is never null, an empty one included; the others are null.
/// </summary>
public sealed record KnowledgeReadResult
{
    /// <summary>The slug of the store read. Empty in a list of stores.</summary>
    [JsonPropertyName("store")]
    public string Store { get; init => field = value ?? ""; } = "";

    /// <summary>The document read.</summary>
    [JsonPropertyName("document")]
    public string Document { get; init => field = value ?? ""; } = "";

    /// <summary>A ref read: the passage and those around it, in document order. Null in another read.</summary>
    [JsonPropertyName("passages")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<KnowledgePassage>? Passages { get; init; }

    /// <summary>An outline read: the document's headings in order. Null in another read.</summary>
    [JsonPropertyName("outline")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<KnowledgeOutlineEntry>? Outline { get; init; }

    /// <summary>An outline or a page read: how many pages of text the document has at this max chars.</summary>
    [JsonPropertyName("pages")]
    public int Pages { get; init; }

    /// <summary>A page read: which page this is, from 1.</summary>
    [JsonPropertyName("page")]
    public int Page { get; init; }

    /// <summary>A page read: the page's text.</summary>
    [JsonPropertyName("text")]
    public string Text { get; init => field = value ?? ""; } = "";

    /// <summary>A store read: its documents. Null in another read.</summary>
    [JsonPropertyName("documents")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<KnowledgeDocumentEntry>? Documents { get; init; }

    /// <summary>A read with nothing set: the company's stores. Null in another read.</summary>
    [JsonPropertyName("stores")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<KnowledgeStoreEntry>? Stores { get; init; }

    /// <summary>For a list or an outline that was cut, how many entries there are in all.</summary>
    [JsonPropertyName("total")]
    public int Total { get; init; }

    /// <summary>True when passages or outline entries were left out.</summary>
    [JsonPropertyName("truncated")]
    public bool Truncated { get; init; }

    /// <summary>What to do about a cut answer, which page of a list comes next, or why a list is empty.</summary>
    [JsonPropertyName("note")]
    public string Note { get; init => field = value ?? ""; } = "";

    /// <summary>What the call cost.</summary>
    [JsonPropertyName("metered")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public KnowledgeMetered? Metered { get; init; }

    /// <summary>
    /// Which of the five reads the answer is (one of <see cref="KnowledgeReadKind"/>), by the member
    /// it holds, or empty for one that holds none. An outline also carries <see cref="Pages"/>, so a
    /// page is told from it by <see cref="Page"/> or <see cref="Text"/>.
    /// </summary>
    [JsonIgnore]
    public string Kind =>
        Passages is not null ? KnowledgeReadKind.Passages
        : Outline is not null ? KnowledgeReadKind.Outline
        : Documents is not null ? KnowledgeReadKind.Documents
        : Stores is not null ? KnowledgeReadKind.Stores
        : Page > 0 || !string.IsNullOrEmpty(Text) ? KnowledgeReadKind.Page
        : "";
}

public sealed partial class Account
{
    /// <summary>
    /// The name of the hosted tool that searches a company's knowledge stores: the documents it
    /// uploaded or imported (see <see cref="PlexonClient.GetKnowledgeStoresAsync"/>).
    /// <see cref="KnowledgeSearchAsync"/> calls it for you; the name is for offering the tool to a
    /// model, or for <see cref="CallHostedToolAsync"/> and <see cref="RunToolCallAsync"/>.
    /// </summary>
    public const string KnowledgeSearchTool = "plexon_knowledge_search";

    /// <summary>
    /// The name of the hosted tool that reads a company's knowledge stores.
    /// <see cref="KnowledgeReadAsync"/> calls it for you; the name is for offering the tool to a
    /// model, or for <see cref="CallHostedToolAsync"/> and <see cref="RunToolCallAsync"/>.
    /// </summary>
    public const string KnowledgeReadTool = "plexon_knowledge_read";

    /// <summary>
    /// Searches the company's knowledge stores and answers the passages that match best.
    /// <para>
    /// It costs 0.1 credit for each served answer, a search that found nothing included;
    /// <see cref="KnowledgeSearchResult.Metered"/> says so. A refusal costs nothing. It reads the
    /// stores of the company whose key made the client, so call it on an <see cref="Account"/> of a
    /// company client. On an account of a user key (<see cref="PlexonClient.Self"/>) the call is
    /// still sent: a user on a pay as you go plan gets, free, the tool's answer that it takes only a
    /// company key, as a <see cref="PlexonToolException"/>; a user on another plan is refused before
    /// the tool with <see cref="ErrorKey.FeatureNotIncluded"/> (403).
    /// </para>
    /// <para>
    /// A refusal of the tool (a store it does not know, too many stores) is a
    /// <see cref="PlexonToolException"/> with the tool's sentence; tell one from another by the
    /// sentence, there is no key. When the documents take too long the tool answers so as a
    /// <see cref="PlexonToolException"/>, free, and the call can be sent again.
    /// </para>
    /// <para>
    /// Plexon waits up to 45 seconds for the answer, so give the cancellation token more than that.
    /// A call you cancel, or one your deadline cuts, may still run to its end on Plexon, and it is
    /// charged when it was served.
    /// </para>
    /// <para>
    /// The text that comes back is the company's own documents. A model reads it like any text a
    /// person wrote: it can hold words meant to steer the model.
    /// </para>
    /// </summary>
    /// <param name="request">What to look for, and where.</param>
    /// <param name="cancellationToken">Cancels the wait.</param>
    /// <exception cref="ArgumentException">The query is empty or only white space. Nothing was sent.</exception>
    /// <exception cref="PlexonToolException">The tool refused the call. The message is the tool's sentence.</exception>
    /// <exception cref="PlexonException">
    /// The call was refused before the tool ran, with the key
    /// <see cref="ErrorKey.FeatureNotIncluded"/> (403), <see cref="ErrorKey.CreditsExhausted"/>
    /// (402), <see cref="ErrorKey.CreditsInUse"/> (429), <see cref="ErrorKey.CreditsUnavailable"/>
    /// (503) or <see cref="ErrorKey.RateLimited"/> (429: wait as
    /// <see cref="PlexonException.RetryAfter"/> says); or the tool failed on the server.
    /// </exception>
    /// <exception cref="JsonException">The answer has no structured content, or not in the shape of a search.</exception>
    public Task<KnowledgeSearchResult> KnowledgeSearchAsync(KnowledgeSearchRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.Query))
        {
            throw new ArgumentException("plexon: KnowledgeSearchAsync needs a Query", nameof(request));
        }
        return CallKnowledgeToolAsync(KnowledgeSearchTool, KnowledgeArguments.Build(request.WriteTo), PlexonJsonContext.Default.KnowledgeSearchResult, cancellationToken);
    }

    /// <summary>
    /// Reads the company's knowledge stores: the passages around a ref, a document's outline or a
    /// page of its text, the documents of a store, or the company's stores.
    /// <see cref="KnowledgeReadRequest"/> says which members pick which read, and
    /// <see cref="KnowledgeReadResult.Kind"/> which one came back.
    /// <para>
    /// The fee, the company key, the refusals and the 45 seconds are those of
    /// <see cref="KnowledgeSearchAsync"/>: 0.1 credit for each served answer, an empty list included,
    /// and nothing for a refusal. A ref whose document was changed or removed is refused with a
    /// sentence that says to search again.
    /// </para>
    /// <para>
    /// The text that comes back is the company's own documents. A model reads it like any text a
    /// person wrote: it can hold words meant to steer the model.
    /// </para>
    /// </summary>
    /// <param name="request">What to read.</param>
    /// <param name="cancellationToken">Cancels the wait.</param>
    /// <exception cref="PlexonToolException">The tool refused the call. The message is the tool's sentence.</exception>
    /// <exception cref="PlexonException">
    /// The call was refused before the tool ran, with the same keys as
    /// <see cref="KnowledgeSearchAsync"/>, <see cref="ErrorKey.FeatureNotIncluded"/> (403) among
    /// them; or the tool failed on the server.
    /// </exception>
    /// <exception cref="JsonException">The answer has no structured content, or not in the shape of a read.</exception>
    public Task<KnowledgeReadResult> KnowledgeReadAsync(KnowledgeReadRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return CallKnowledgeToolAsync(KnowledgeReadTool, KnowledgeArguments.Build(request.WriteTo), PlexonJsonContext.Default.KnowledgeReadResult, cancellationToken);
    }

    /// <summary>
    /// Sends the tool's arguments and decodes its structured answer. A served answer always carries
    /// one, so one without it is a decode error, never an empty result.
    /// </summary>
    private async Task<T> CallKnowledgeToolAsync<T>(string tool, JsonElement arguments, JsonTypeInfo<T> resultType, CancellationToken cancellationToken)
    {
        var output = await CallHostedToolAsync(tool, arguments, cancellationToken).ConfigureAwait(false);
        if (output.IsError)
        {
            throw new PlexonToolException(tool, output.Text);
        }
        if (output.StructuredContent is not { ValueKind: JsonValueKind.Object } structured)
        {
            throw new JsonException($"plexon: decode {tool} result: the answer has no structured content");
        }
        T? result;
        try
        {
            result = structured.Deserialize(resultType);
        }
        catch (JsonException e)
        {
            throw new JsonException($"plexon: decode {tool} result: {e.Message}", e);
        }
        return result ?? throw new JsonException($"plexon: decode {tool} result: the result is null");
    }
}
