using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;

namespace Plexon;

/// <summary>
/// Your company's pay as you go state: the reserve Plexon funds, the pool your accounts draw on,
/// and the amount a new account starts with.
/// </summary>
public record Company
{
    /// <summary>The company's id.</summary>
    [JsonPropertyName("company_id")]
    public string CompanyId { get; init; } = "";

    /// <summary>The reserve. Money moves from it to the pool or to an account, never back.</summary>
    [JsonPropertyName("balance")]
    public Amount Balance { get; init; } = new();

    /// <summary>What every account of the company may draw on.</summary>
    [JsonPropertyName("pool")]
    public Amount Pool { get; init; } = new();

    /// <summary>How many credits one dollar buys.</summary>
    [JsonPropertyName("credits_per_usd")]
    public long CreditsPerUsd { get; init; }

    /// <summary>
    /// Whether pay as you go is on. It is null, as <see cref="Start"/> and <see cref="Users"/> are,
    /// in the rare answer to a money move whose company could not be read again. The move itself
    /// happened.
    /// </summary>
    [JsonPropertyName("enabled")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? Enabled { get; init; }

    /// <summary>What an account created through the company API starts with, or null (see <see cref="Enabled"/>).</summary>
    [JsonPropertyName("start")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Amount? Start { get; init; }

    /// <summary>How many accounts the company has, or null (see <see cref="Enabled"/>).</summary>
    [JsonPropertyName("users")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Users { get; init; }

    /// <summary>
    /// The automatic top up of the pool from a saved card, when one was set up in the company panel;
    /// null otherwise.
    /// </summary>
    [JsonPropertyName("auto_topup")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public AutoTopUp? AutoTopUp { get; init; }

    /// <summary>
    /// The short form of <see cref="PlexonClient.GetDesktopAccessAsync"/>. The server fills it on the
    /// answers of <see cref="PlexonClient.GetCompanyAsync"/> and
    /// <see cref="PlexonClient.SetStartAmountAsync"/> only. It is null on the company a money move
    /// answers, and on a server that has no desktop access: check it before you read it.
    /// </summary>
    [JsonPropertyName("desktop")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CompanyDesktop? Desktop { get; init; }
}

/// <summary>
/// The desktop access switch and this month's two sums: what people's own use drew from the pool,
/// and what your software drew.
/// </summary>
public sealed record CompanyDesktop
{
    /// <summary>The desktop access switch.</summary>
    [JsonPropertyName("enabled")]
    public bool Enabled { get; init; }

    /// <summary>What people's own use drew from the pool this month.</summary>
    [JsonPropertyName("desktop_this_month")]
    public Amount DesktopThisMonth { get; init; } = new();

    /// <summary>What your software drew from the pool this month.</summary>
    [JsonPropertyName("software_this_month")]
    public Amount SoftwareThisMonth { get; init; } = new();
}

/// <summary>
/// The rule that refills the pool from a saved card. It is set in the company panel; a key can only
/// read it. Its sums are whole dollars.
/// </summary>
public sealed record AutoTopUp
{
    /// <summary>Whether the rule is on.</summary>
    [JsonPropertyName("enabled")]
    public bool Enabled { get; init; }

    /// <summary>The pool below which the card is charged, in whole dollars.</summary>
    [JsonPropertyName("threshold_usd")]
    public long ThresholdUsd { get; init; }

    /// <summary>What one charge adds to the pool, in whole dollars.</summary>
    [JsonPropertyName("amount_usd")]
    public long AmountUsd { get; init; }

    /// <summary>The most the rule may charge in a month, in whole dollars.</summary>
    [JsonPropertyName("monthly_cap_usd")]
    public long MonthlyCapUsd { get; init; }

    /// <summary>What the rule charged this month, in whole dollars.</summary>
    [JsonPropertyName("charged_this_month_usd")]
    public long ChargedThisMonthUsd { get; init; }

    /// <summary>The saved card, or null.</summary>
    [JsonPropertyName("card")]
    public Card? Card { get; init; }

    /// <summary>
    /// Empty while the rule runs, or why it stopped: <c>card_declined</c>,
    /// <c>authentication_required</c>, <c>tax_location</c>, <c>stripe_error</c>.
    /// </summary>
    [JsonPropertyName("paused")]
    public string Paused { get; init; } = "";

    /// <summary>When the rule stopped, or null while it runs.</summary>
    [JsonPropertyName("paused_at")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTimeOffset? PausedAt { get; init; }

    /// <summary>Whether this month's cap was reached.</summary>
    [JsonPropertyName("cap_reached")]
    public bool CapReached { get; init; }

    /// <summary>Whether a charge is under way.</summary>
    [JsonPropertyName("pending")]
    public bool Pending { get; init; }
}

/// <summary>The saved card of an automatic top up.</summary>
public sealed record Card
{
    /// <summary>The card's brand, such as <c>visa</c>.</summary>
    [JsonPropertyName("brand")]
    public string Brand { get; init; } = "";

    /// <summary>The card number's last four digits.</summary>
    [JsonPropertyName("last4")]
    public string Last4 { get; init; } = "";

    /// <summary>The month the card expires, 1 to 12.</summary>
    [JsonPropertyName("exp_month")]
    public int ExpMonth { get; init; }

    /// <summary>The year the card expires.</summary>
    [JsonPropertyName("exp_year")]
    public int ExpYear { get; init; }
}

/// <summary>The options of a money move. Both are optional.</summary>
public sealed record MoveOptions
{
    /// <summary>A note of up to 500 characters, kept in the ledger. Empty sends none.</summary>
    public string? Note { get; init; }

    /// <summary>
    /// Names the move, with up to 200 characters, so that sending it again is safe: the same key
    /// with the same move is answered from the first one and moves nothing more. Use one whenever a
    /// move may be sent twice, such as after a timeout. The same key with a different move answers
    /// <see cref="ErrorKey.IdempotencyKeyReused"/>. Empty sends none. It goes out as the
    /// <c>Idempotency-Key</c> header, so printable ASCII and spaces only, and a key that is blank or
    /// starts or ends with a space is refused before anything is sent.
    /// </summary>
    public string? IdempotencyKey { get; init; }
}

/// <summary>The answer to filling the pool: the company after the move.</summary>
public sealed record PoolTopUp : Company
{
    /// <summary>
    /// Set when the move's idempotency key had been used for the same move: nothing moved this time.
    /// </summary>
    [JsonPropertyName("replayed")]
    public bool Replayed { get; init; }
}

/// <summary>One movement of the company's money. Entries are kept for good.</summary>
public sealed record LedgerEntry
{
    /// <summary>The entry's id. Entries are read newest first, so a lower id is older.</summary>
    [JsonPropertyName("id")]
    public long Id { get; init; }

    /// <summary>
    /// <c>fund_admin</c>, <c>fund_stripe</c>, <c>fund_auto</c>, <c>to_pool</c>, <c>to_user</c>,
    /// <c>to_all</c>, <c>start</c> or <c>from_pool</c>.
    /// </summary>
    [JsonPropertyName("kind")]
    public string Kind { get; init; } = "";

    /// <summary>The sum that moved.</summary>
    [JsonPropertyName("amount")]
    public Amount Amount { get; init; } = new();

    /// <summary>The account a move to one account reached, or empty.</summary>
    [JsonPropertyName("user_id")]
    public string UserId { get; init; } = "";

    /// <summary>The email of that account, or empty.</summary>
    [JsonPropertyName("user_email")]
    public string UserEmail { get; init; } = "";

    /// <summary>How many accounts a <c>to_all</c> move reached.</summary>
    [JsonPropertyName("users")]
    public int Users { get; init; }

    /// <summary>The note the move was made with.</summary>
    [JsonPropertyName("note")]
    public string Note { get; init; } = "";

    /// <summary>Who made the move: <c>key:&lt;id&gt;</c>, <c>user:&lt;id&gt;</c>, <c>plexon</c> or <c>stripe</c>.</summary>
    [JsonPropertyName("actor")]
    public string Actor { get; init; } = "";

    /// <summary>What was paid for a funding, in cents.</summary>
    [JsonPropertyName("paid_cents")]
    public long PaidCents { get; init; }

    /// <summary>When the move was made.</summary>
    [JsonPropertyName("created_at")]
    public DateTimeOffset CreatedAt { get; init; }
}

/// <summary>Selects part of a usage history. A query with nothing set reads the newest page.</summary>
public record HistoryQuery
{
    /// <summary>Up to 500. Zero leaves the server's default of 50.</summary>
    public int Limit { get; init; }

    /// <summary>
    /// The <see cref="CursorPage{T}.NextCursor"/> of the page before, sent back exactly as it came
    /// with the same <see cref="From"/> and <see cref="To"/>. Empty reads the newest page.
    /// </summary>
    public string? Cursor { get; init; }

    /// <summary>The earliest time to read, included. Null or the zero time for no bound.</summary>
    public DateTimeOffset? From { get; init; }

    /// <summary>The time to read up to, left out. Null or the zero time for no bound.</summary>
    public DateTimeOffset? To { get; init; }

    /// <summary>Keeps only the calls recorded with that customer id (<see cref="AccountOptions.Customer"/>).</summary>
    public string? Customer { get; init; }

    /// <summary>The query values of a history read, as Go writes them.</summary>
    internal List<KeyValuePair<string, string>> HistoryValues()
    {
        var v = new List<KeyValuePair<string, string>>();
        if (Limit > 0)
        {
            v.Add(new("limit", Limit.ToString(CultureInfo.InvariantCulture)));
        }
        if (!string.IsNullOrEmpty(Cursor))
        {
            v.Add(new("cursor", Cursor));
        }
        // A zero time is left out, as Go leaves out a zero time.Time.
        if (From is { } from && from != default)
        {
            v.Add(new("from", Rfc3339(from)));
        }
        if (To is { } to && to != default)
        {
            v.Add(new("to", Rfc3339(to)));
        }
        if (!string.IsNullOrEmpty(Customer))
        {
            v.Add(new("customer", Customer));
        }
        return v;
    }

    /// <summary>A time in UTC, as Go's RFC3339Nano writes it: the fraction's trailing zeros dropped.</summary>
    private static string Rfc3339(DateTimeOffset t) =>
        t.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'", CultureInfo.InvariantCulture);
}

/// <summary>Which calls a pool usage read keeps (<see cref="PoolUsageQuery.Use"/>).</summary>
public static class PoolUse
{
    /// <summary>Every call. It is the default.</summary>
    public const string All = "";

    /// <summary>
    /// People's own use: the desktop app, and the calls of a user key the person made themselves.
    /// </summary>
    public const string Desktop = "desktop";

    /// <summary>
    /// Your software's calls: every call with your company key, and with a user key your company made.
    /// </summary>
    public const string Software = "software";
}

/// <summary>
/// Selects part of the pool usage. The other histories have no such filter, so it is a type of its
/// own rather than a field they would ignore.
/// </summary>
public sealed record PoolUsageQuery : HistoryQuery
{
    /// <summary>Which calls to keep: one of <see cref="PoolUse"/>. Anything else is refused before sending.</summary>
    public string Use { get; init; } = PoolUse.All;

    /// <summary>The query values of a pool usage read.</summary>
    internal List<KeyValuePair<string, string>> PoolValues()
    {
        var v = HistoryValues();
        switch (Use)
        {
            case PoolUse.Desktop:
                v.Add(new("desktop", "true"));
                break;
            case PoolUse.Software:
                v.Add(new("desktop", "false"));
                break;
        }
        return v;
    }

    /// <summary>Refuses a use that is none of <see cref="PoolUse"/>.</summary>
    internal void Check()
    {
        if (Use is not (PoolUse.All or PoolUse.Desktop or PoolUse.Software))
        {
            throw new ArgumentException($"plexon: pool use \"{Use}\" is not one of desktop or software", "query");
        }
    }
}

/// <summary>One page of a history that pages by cursor.</summary>
/// <typeparam name="T">The kind of row.</typeparam>
public sealed record CursorPage<T>
{
    /// <summary>The page's rows, newest first.</summary>
    public IReadOnlyList<T> Items { get; init => field = PlexonClient.ReadOnly(value); } = [];

    /// <summary>The cursor of the next page, empty at the end.</summary>
    public string NextCursor { get; init; } = "";
}

/// <summary>One call that drew on the pool. Entries are kept for 90 days.</summary>
public sealed record PoolUsageEntry
{
    /// <summary>The entry's id.</summary>
    [JsonPropertyName("id")]
    public long Id { get; init; }

    /// <summary>The account that made the call.</summary>
    [JsonPropertyName("user_id")]
    public string UserId { get; init; } = "";

    /// <summary>The email of that account, or empty.</summary>
    [JsonPropertyName("user_email")]
    public string UserEmail { get; init; } = "";

    /// <summary>What the call drew from the pool.</summary>
    [JsonPropertyName("amount")]
    public Amount Amount { get; init; } = new();

    /// <summary>The kind of call, such as <c>text</c>.</summary>
    [JsonPropertyName("task")]
    public string Task { get; init; } = "";

    /// <summary>The customer the call was recorded with, or empty.</summary>
    [JsonPropertyName("customer")]
    public string Customer { get; init; } = "";

    /// <summary>The user group the call named, or empty.</summary>
    [JsonPropertyName("group_id")]
    public string GroupId { get; init; } = "";

    /// <summary>
    /// Set on a person's own use (the desktop app, or a user key the person made), and false on a
    /// call of your software.
    /// </summary>
    [JsonPropertyName("desktop")]
    public bool Desktop { get; init; }

    /// <summary>When the call was made.</summary>
    [JsonPropertyName("created_at")]
    public DateTimeOffset CreatedAt { get; init; }
}

/// <summary>The company routes: the company, its money moves, its ledger and its pool usage. They need a company key.</summary>
public sealed partial class PlexonClient
{
    internal const string PaygPath = "/auth/company/payg";

    /// <summary>The page size of a ledger walk, the most the server gives.</summary>
    private const int LedgerWalkPage = 200;

    /// <summary>The page size of a cursor or offset walk when the query sets none.</summary>
    private const int WalkPage = 500;

    /// <summary>Refuses a company route with a user key, before a request is sent. An unknown prefix is let through.</summary>
    internal void RequireCompanyKey()
    {
        if (Kind == KeyKind.User)
        {
            throw new PlexonWrongKeyException("the company routes need a company key");
        }
    }

    /// <summary>
    /// A copy of a list that cannot be edited; null reads as empty, and a null row the server sent
    /// is dropped, so no walk or caller meets one.
    /// </summary>
    internal static IReadOnlyList<T> ReadOnly<T>(IReadOnlyList<T>? list)
    {
        if (list is null || list.Count == 0)
        {
            return [];
        }
        var copy = new List<T>(list.Count);
        foreach (var row in list)
        {
            if (row is not null)
            {
                copy.Add(row);
            }
        }
        return copy.AsReadOnly();
    }

    /// <summary>Reads the company.</summary>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <exception cref="PlexonWrongKeyException">The client has a user key.</exception>
    /// <exception cref="PlexonException">The server refused the call.</exception>
    public async Task<Company> GetCompanyAsync(CancellationToken cancellationToken = default)
    {
        RequireCompanyKey();
        var (company, _) = await CallAsync(new PlexonRequest(HttpMethod.Get, PaygPath), PlexonJsonContext.Default.Company, cancellationToken).ConfigureAwait(false);
        return company;
    }

    /// <summary>Sets what a new account starts with: zero, or 1 to 5,000 dollars.</summary>
    /// <param name="start">The start amount.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The company after the change.</returns>
    /// <exception cref="PlexonWrongKeyException">The client has a user key.</exception>
    /// <exception cref="PlexonException">The server refused the call.</exception>
    public async Task<Company> SetStartAmountAsync(Usd start, CancellationToken cancellationToken = default)
    {
        RequireCompanyKey();
        var body = PlexonJson.Body(w =>
        {
            w.WriteStartObject();
            PlexonJson.WriteUsd(w, "start_usd", start);
            w.WriteEndObject();
        });
        var (company, _) = await CallAsync(new PlexonRequest(HttpMethod.Put, PaygPath + "/settings") { Content = body }, PlexonJsonContext.Default.Company, cancellationToken).ConfigureAwait(false);
        return company;
    }

    /// <summary>
    /// Moves money from the reserve to the pool, at least one dollar. A reserve that cannot cover it
    /// answers <see cref="ErrorKey.CompanyBalanceInsufficient"/> and moves nothing.
    /// </summary>
    /// <param name="amount">The sum to move.</param>
    /// <param name="options">A note and an idempotency key, both optional.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <exception cref="PlexonWrongKeyException">The client has a user key.</exception>
    /// <exception cref="ArgumentException">The idempotency key is blank, or starts or ends with a space. Nothing is sent.</exception>
    /// <exception cref="PlexonException">The server refused the move.</exception>
    public async Task<PoolTopUp> TopUpPoolAsync(Usd amount, MoveOptions? options = null, CancellationToken cancellationToken = default)
    {
        RequireCompanyKey();
        var (top, _) = await CallAsync(MoveRequest(PaygPath + "/pool/topup", amount, options), PlexonJsonContext.Default.PoolTopUp, cancellationToken).ConfigureAwait(false);
        return top;
    }

    /// <summary>
    /// The request of a money move. These three moves are the only calls that ever send an
    /// <c>Idempotency-Key</c>, and only when one was given.
    /// </summary>
    internal static PlexonRequest MoveRequest(string path, Usd amount, MoveOptions? options)
    {
        // A server that trims the header would read no key, and a resend would then move the money
        // twice. The key is left out of the message: it may name a payment.
        if (options?.IdempotencyKey is { Length: > 0 } key && (char.IsWhiteSpace(key[0]) || char.IsWhiteSpace(key[^1])))
        {
            throw new ArgumentException("plexon: an idempotency key cannot be blank, or start or end with a space", nameof(options));
        }
        var note = options?.Note;
        var body = PlexonJson.Body(w =>
        {
            w.WriteStartObject();
            PlexonJson.WriteUsd(w, "amount_usd", amount);
            if (!string.IsNullOrEmpty(note))
            {
                w.WriteString("note", note);
            }
            w.WriteEndObject();
        });
        var r = new PlexonRequest(HttpMethod.Post, path) { Content = body };
        if (!string.IsNullOrEmpty(options?.IdempotencyKey))
        {
            r.Headers["Idempotency-Key"] = options.IdempotencyKey;
        }
        return r;
    }

    /// <summary>Reads one page of the company ledger, newest first.</summary>
    /// <param name="limit">Up to 200. Zero leaves the server's default of 50.</param>
    /// <param name="before">The id of an entry to read older than, or zero for the newest page.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <exception cref="PlexonWrongKeyException">The client has a user key.</exception>
    /// <exception cref="PlexonException">The server refused the call.</exception>
    public async Task<IReadOnlyList<LedgerEntry>> GetLedgerPageAsync(int limit = 0, long before = 0, CancellationToken cancellationToken = default)
    {
        RequireCompanyKey();
        return (await LedgerPageAsync(limit, before, cancellationToken).ConfigureAwait(false)).Entries;
    }

    private async Task<LedgerWire> LedgerPageAsync(int limit, long before, CancellationToken cancellationToken)
    {
        var q = new List<KeyValuePair<string, string>>();
        if (limit > 0)
        {
            q.Add(new("limit", limit.ToString(CultureInfo.InvariantCulture)));
        }
        if (before > 0)
        {
            q.Add(new("before", before.ToString(CultureInfo.InvariantCulture)));
        }
        var (page, _) = await CallAsync(new PlexonRequest(HttpMethod.Get, PaygPath + "/ledger") { Query = q }, PlexonJsonContext.Default.LedgerWire, cancellationToken).ConfigureAwait(false);
        return page;
    }

    /// <summary>
    /// Walks the whole company ledger, newest first, a page of 200 at a time. Stop the loop when you
    /// have read enough.
    /// </summary>
    /// <param name="cancellationToken">Cancels the walk.</param>
    /// <exception cref="PlexonWrongKeyException">The client has a user key. It is thrown here, before the walk starts.</exception>
    public IAsyncEnumerable<LedgerEntry> GetLedgerAsync(CancellationToken cancellationToken = default)
    {
        RequireCompanyKey();
        return LedgerWalk(cancellationToken);
    }

    private async IAsyncEnumerable<LedgerEntry> LedgerWalk([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        long before = 0;
        while (true)
        {
            var page = await LedgerPageAsync(LedgerWalkPage, before, cancellationToken).ConfigureAwait(false);
            foreach (var e in page.Entries)
            {
                yield return e;
                before = e.Id;
            }
            // The count as sent: a null row was dropped from the list, and it still filled its place.
            // A page that kept no row leaves the cursor where it was, so asking again would answer
            // the same page for ever: the walk ends there.
            if (page.WireCount < LedgerWalkPage || page.Entries.Count == 0)
            {
                yield break;
            }
        }
    }

    /// <summary>
    /// Walks a history that pages by cursor (Go's <c>pages</c>). A query with no limit asks for pages
    /// of 500. A cursor the server answers twice throws, after the rows of that page were handed out.
    /// </summary>
    internal static async IAsyncEnumerable<T> CursorWalk<T>(HistoryQuery query, Func<HistoryQuery, CancellationToken, Task<CursorPage<T>>> fetch, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        if (query.Limit <= 0)
        {
            query = query with { Limit = WalkPage };
        }
        var seen = new HashSet<string>(StringComparer.Ordinal);
        while (true)
        {
            var page = await fetch(query, cancellationToken).ConfigureAwait(false);
            foreach (var row in page.Items)
            {
                yield return row;
            }
            if (page.NextCursor.Length == 0)
            {
                yield break;
            }
            if (!seen.Add(page.NextCursor))
            {
                throw new InvalidDataException("plexon: the server answered the same cursor twice");
            }
            query = query with { Cursor = page.NextCursor };
        }
    }

    /// <summary>Reads one page of what drew on the pool, newest first, with the cursor of the next page.</summary>
    /// <param name="query">What to read; null reads the newest page of every call.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <exception cref="PlexonWrongKeyException">The client has a user key.</exception>
    /// <exception cref="ArgumentException">The query's use is none of <see cref="PoolUse"/>.</exception>
    /// <exception cref="PlexonException">The server refused the call.</exception>
    public async Task<CursorPage<PoolUsageEntry>> GetPoolUsagePageAsync(PoolUsageQuery? query = null, CancellationToken cancellationToken = default)
    {
        RequireCompanyKey();
        query ??= new PoolUsageQuery();
        query.Check();
        var (page, _) = await CallAsync(new PlexonRequest(HttpMethod.Get, PaygPath + "/pool-usage") { Query = query.PoolValues() }, PlexonJsonContext.Default.PoolUsageWire, cancellationToken).ConfigureAwait(false);
        return new CursorPage<PoolUsageEntry> { Items = page.Entries, NextCursor = page.NextCursor };
    }

    /// <summary>
    /// Walks what drew on the pool, newest first, across pages. Calls made while you read show only
    /// on a fresh read, and a charge still being written can be missing: read the newest pages again
    /// to reconcile.
    /// </summary>
    /// <param name="query">What to read; its cursor is where the walk starts. Null reads every call.</param>
    /// <param name="cancellationToken">Cancels the walk.</param>
    /// <exception cref="PlexonWrongKeyException">The client has a user key. It is thrown here, before the walk starts.</exception>
    /// <exception cref="ArgumentException">The query's use is none of <see cref="PoolUse"/>. It is thrown here too.</exception>
    /// <remarks>The walk throws <see cref="InvalidDataException"/> when the server answers the same cursor twice.</remarks>
    public IAsyncEnumerable<PoolUsageEntry> GetPoolUsageAsync(PoolUsageQuery? query = null, CancellationToken cancellationToken = default)
    {
        RequireCompanyKey();
        query ??= new PoolUsageQuery();
        query.Check();
        return CursorWalk(query, (q, ct) => GetPoolUsagePageAsync((PoolUsageQuery)q, ct), cancellationToken);
    }
}

/// <summary>The answer of the ledger route.</summary>
internal sealed class LedgerWire
{
    [JsonPropertyName("entries")]
    public IReadOnlyList<LedgerEntry> Entries { get; init { WireCount = value?.Count ?? 0; field = PlexonClient.ReadOnly(value); } } = [];

    /// <summary>How many rows the server sent, null rows counted: a walk pages by this.</summary>
    [JsonIgnore]
    public int WireCount { get; private set; }
}

/// <summary>The answer of the pool usage route.</summary>
internal sealed class PoolUsageWire
{
    [JsonPropertyName("entries")]
    public IReadOnlyList<PoolUsageEntry> Entries { get; init => field = PlexonClient.ReadOnly(value); } = [];

    [JsonPropertyName("next_cursor")]
    public string NextCursor { get; init => field = value ?? ""; } = "";
}
