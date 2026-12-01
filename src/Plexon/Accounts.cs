using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json.Serialization;

namespace Plexon;

/// <summary>
/// One of your company's accounts as the company API reports it. <see cref="Id"/> is Plexon's id
/// for it, which the routes by id take; <see cref="Handle"/> is yours.
/// </summary>
public sealed record AccountInfo
{
    /// <summary>Plexon's id of the account.</summary>
    [JsonPropertyName("id")]
    public string Id { get; init; } = "";

    /// <summary>The account's email address, or empty.</summary>
    [JsonPropertyName("email")]
    public string Email { get; init; } = "";

    /// <summary>The account's first name, or empty.</summary>
    [JsonPropertyName("firstname")]
    public string FirstName { get; init; } = "";

    /// <summary>The account's last name, or empty.</summary>
    [JsonPropertyName("lastname")]
    public string LastName { get; init; } = "";

    /// <summary>Your own id for the user.</summary>
    [JsonPropertyName("handle")]
    public string Handle { get; init; } = "";

    /// <summary>When the account joined pay as you go, or null.</summary>
    [JsonPropertyName("payg_since")]
    public DateTimeOffset? PaygSince { get; init; }

    /// <summary>The account's own credits. It is set in a listing, and null elsewhere.</summary>
    [JsonPropertyName("balance")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Amount? Balance { get; init; }
}

/// <summary>
/// An account to create. An account is also created by its first paid call with a new handle;
/// create one here when it needs an email, a name, a group, a start amount of its own, or a user key.
/// </summary>
public sealed record NewAccount
{
    /// <summary>The account's email address.</summary>
    public string Email { get; init; } = "";

    /// <summary>Your own id for the user. Plexon makes one when empty.</summary>
    public string? Handle { get; init; }

    /// <summary>The account's first name. Optional.</summary>
    public string? FirstName { get; init; }

    /// <summary>The account's last name. Optional.</summary>
    public string? LastName { get; init; }

    /// <summary>One of your company's user groups. Optional.</summary>
    public string? GroupId { get; init; }

    /// <summary>
    /// What the account starts with, taken from the reserve. Null uses the company's start amount.
    /// </summary>
    public Usd? Start { get; init; }

    /// <summary>Also creates a user key for the account (<see cref="CreatedAccount.AccessKey"/>).</summary>
    public bool IssueKey { get; init; }
}

/// <summary>
/// A user key that was just created. <see cref="Token"/> is shown this once: store it now. Printing
/// the record leaves the token out, so it does not end up in a log.
/// </summary>
public sealed record IssuedKey
{
    /// <summary>The key's id, which <see cref="PlexonClient.RevokeUserKeyAsync"/> takes.</summary>
    [JsonPropertyName("id")]
    public string Id { get; init; } = "";

    /// <summary>The start of the key, safe to show, such as <c>plx_u_Ab12Cd</c>.</summary>
    [JsonPropertyName("prefix")]
    public string Prefix { get; init; } = "";

    /// <summary>The whole key. It is a secret, shown this once.</summary>
    [JsonPropertyName("token")]
    public string Token { get; init; } = "";

    // Leaves the token out of ToString.
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("Id = ").Append(Id).Append(", Prefix = ").Append(Prefix);
        return true;
    }
}

/// <summary>The answer to creating an account.</summary>
public sealed record CreatedAccount
{
    /// <summary>The account.</summary>
    [JsonPropertyName("user")]
    public AccountInfo User { get; init; } = new();

    /// <summary>What the account started with.</summary>
    [JsonPropertyName("start")]
    public Amount Start { get; init; } = new();

    /// <summary>The account's user key, set when one was asked for (<see cref="NewAccount.IssueKey"/>).</summary>
    [JsonPropertyName("access_key")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IssuedKey? AccessKey { get; init; }
}

/// <summary>Selects accounts to list. A query with nothing set reads the first page.</summary>
public sealed record AccountsQuery
{
    /// <summary>Up to 500. Zero leaves the server's default of 50.</summary>
    public int Limit { get; init; }

    /// <summary>How many accounts to skip.</summary>
    public int Offset { get; init; }

    /// <summary>Matches email, name and handle without regard to case.</summary>
    public string? Search { get; init; }

    /// <summary>Matches one handle exactly.</summary>
    public string? Handle { get; init; }
}

/// <summary>One page of a list that pages by offset, and how many match in all.</summary>
/// <typeparam name="T">The kind of row.</typeparam>
public sealed record CountedPage<T>
{
    /// <summary>
    /// The page's rows. A row the library could not read is dropped, so when you page by hand,
    /// move the offset by the page size you asked for, or use the walk.
    /// </summary>
    public IReadOnlyList<T> Items { get; init => field = PlexonClient.ReadOnly(value); } = [];

    /// <summary>How many rows match in all.</summary>
    public int Total { get; init; }

    /// <summary>
    /// How many rows the server sent for this page, null rows counted. The offset of a walk moves by
    /// this, so a dropped row is not asked for again.
    /// </summary>
    internal int WireCount { get; init; }
}

/// <summary>One change of an account's credits. Movements of model calls are kept for 90 days.</summary>
public sealed record Movement
{
    /// <summary>The movement's id.</summary>
    [JsonPropertyName("id")]
    public long Id { get; init; }

    /// <summary><c>debit</c> (a call), <c>company</c> (a top up by the company), <c>purchase</c> or <c>grant</c>.</summary>
    [JsonPropertyName("kind")]
    public string Kind { get; init; } = "";

    /// <summary>The whole sum of the movement.</summary>
    [JsonPropertyName("amount")]
    public Amount Amount { get; init; } = new();

    /// <summary>The part of a debit the company pool paid.</summary>
    [JsonPropertyName("pool")]
    public Amount Pool { get; init; } = new();

    /// <summary>The kind of call of a debit, such as <c>text</c>.</summary>
    [JsonPropertyName("task")]
    public string Task { get; init; } = "";

    /// <summary>The note of a top up.</summary>
    [JsonPropertyName("note")]
    public string Note { get; init; } = "";

    /// <summary>The customer the call was recorded with, or empty.</summary>
    [JsonPropertyName("customer")]
    public string Customer { get; init; } = "";

    /// <summary>The user group the call named, or empty.</summary>
    [JsonPropertyName("group_id")]
    public string GroupId { get; init; } = "";

    /// <summary>When the movement was made.</summary>
    [JsonPropertyName("created_at")]
    public DateTimeOffset CreatedAt { get; init; }
}

/// <summary>An account with its balance and a page of its history.</summary>
public sealed record AccountDetail
{
    /// <summary>The account.</summary>
    [JsonPropertyName("user")]
    public AccountInfo User { get; init; } = new();

    /// <summary>The account's own credits.</summary>
    [JsonPropertyName("balance")]
    public Amount Balance { get; init; } = new();

    /// <summary>A page of the account's history, newest first.</summary>
    [JsonPropertyName("ledger")]
    public IReadOnlyList<Movement> Ledger { get; init => field = PlexonClient.ReadOnly(value); } = [];

    /// <summary>The cursor of the next page of the history, empty at the end.</summary>
    [JsonPropertyName("next_cursor")]
    public string NextCursor { get; init => field = value ?? ""; } = "";
}

/// <summary>The answer to topping up one account.</summary>
public sealed record AccountTopUp
{
    /// <summary>The account's Plexon id.</summary>
    [JsonPropertyName("user_id")]
    public string UserId { get; init; } = "";

    /// <summary>The account's own credits after the move. It is null when the account has left the company since.</summary>
    [JsonPropertyName("balance")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Amount? Balance { get; init; }

    /// <summary>The company after the move.</summary>
    [JsonPropertyName("company")]
    public Company Company { get; init; } = new();

    /// <summary>Set when the move's idempotency key had been used for the same move: nothing moved this time.</summary>
    [JsonPropertyName("replayed")]
    public bool Replayed { get; init; }
}

/// <summary>The answer to topping up every account.</summary>
public sealed record AllTopUp
{
    /// <summary>How many accounts were topped up.</summary>
    [JsonPropertyName("users")]
    public int Users { get; init; }

    /// <summary>The sum that moved in all.</summary>
    [JsonPropertyName("total")]
    public Amount Total { get; init; } = new();

    /// <summary>The company after the move.</summary>
    [JsonPropertyName("company")]
    public Company Company { get; init; } = new();

    /// <summary>Set when the move's idempotency key had been used for the same move: nothing moved this time.</summary>
    [JsonPropertyName("replayed")]
    public bool Replayed { get; init; }
}

/// <summary>A user key of an account, without its secret.</summary>
public sealed record UserKey
{
    /// <summary>The key's id.</summary>
    [JsonPropertyName("id")]
    public string Id { get; init; } = "";

    /// <summary>The kind of key, <c>user</c>.</summary>
    [JsonPropertyName("kind")]
    public string Kind { get; init; } = "";

    /// <summary>The name the key was given, or empty.</summary>
    [JsonPropertyName("name")]
    public string Name { get; init; } = "";

    /// <summary>The start of the key, safe to show.</summary>
    [JsonPropertyName("prefix")]
    public string Prefix { get; init; } = "";

    /// <summary>When the key was made.</summary>
    [JsonPropertyName("created_at")]
    public DateTimeOffset CreatedAt { get; init; }

    /// <summary>Who made the key, such as <c>key:&lt;id&gt;</c>.</summary>
    [JsonPropertyName("created_by")]
    public string CreatedBy { get; init; } = "";

    /// <summary>When the key was last used, or null.</summary>
    [JsonPropertyName("last_used_at")]
    public DateTimeOffset? LastUsedAt { get; init; }

    /// <summary>When the key was revoked, or null while it works.</summary>
    [JsonPropertyName("revoked_at")]
    public DateTimeOffset? RevokedAt { get; init; }
}

/// <summary>The account routes of the company API. They need a company key.</summary>
public sealed partial class PlexonClient
{
    /// <summary>The path of an account by its Plexon id.</summary>
    private static string UserPath(string id) => PaygPath + "/users/" + PathSegment(id, nameof(id));

    /// <summary>
    /// An id as one segment of a path, escaped. An empty id, <c>.</c> and <c>..</c> are refused before
    /// anything is sent: the URI folds <c>.</c> and <c>..</c> away, so the call would reach another route.
    /// </summary>
    internal static string PathSegment(string id, string paramName)
    {
        if (string.IsNullOrEmpty(id) || id is "." or "..")
        {
            throw new ArgumentException("plexon: an id is needed, and it cannot be \".\" or \"..\"", paramName);
        }
        return Uri.EscapeDataString(id);
    }

    /// <summary>
    /// Creates an account. It takes no idempotency key: a second call with the same email answers
    /// <see cref="ErrorKey.EmailTaken"/>, with the same handle <see cref="ErrorKey.HandleTaken"/>.
    /// </summary>
    /// <param name="account">The account to create.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <exception cref="PlexonWrongKeyException">The client has a user key.</exception>
    /// <exception cref="PlexonException">The server refused the call.</exception>
    public async Task<CreatedAccount> CreateAccountAsync(NewAccount account, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(account);
        RequireCompanyKey();
        var body = PlexonJson.Body(w =>
        {
            // Go's struct order; an empty field is left out, as omitempty does.
            w.WriteStartObject();
            w.WriteString("email", account.Email ?? "");
            WriteIfSet(w, "handle", account.Handle);
            WriteIfSet(w, "firstname", account.FirstName);
            WriteIfSet(w, "lastname", account.LastName);
            WriteIfSet(w, "group_id", account.GroupId);
            if (account.Start is { } start)
            {
                PlexonJson.WriteUsd(w, "start_usd", start);
            }
            if (account.IssueKey)
            {
                w.WriteBoolean("issue_key", true);
            }
            w.WriteEndObject();
        });
        var (created, _) = await CallAsync(new PlexonRequest(HttpMethod.Post, PaygPath + "/users") { Content = body }, PlexonJsonContext.Default.CreatedAccount, cancellationToken).ConfigureAwait(false);
        return created;
    }

    private static void WriteIfSet(System.Text.Json.Utf8JsonWriter w, string name, string? value)
    {
        if (!string.IsNullOrEmpty(value))
        {
            w.WriteString(name, value);
        }
    }

    /// <summary>Lists accounts, and how many match in all.</summary>
    /// <param name="query">Which accounts; null reads the first page.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <exception cref="PlexonWrongKeyException">The client has a user key.</exception>
    /// <exception cref="PlexonException">The server refused the call.</exception>
    public async Task<CountedPage<AccountInfo>> GetAccountsPageAsync(AccountsQuery? query = null, CancellationToken cancellationToken = default)
    {
        RequireCompanyKey();
        query ??= new AccountsQuery();
        var v = new List<KeyValuePair<string, string>>();
        if (query.Limit > 0)
        {
            v.Add(new("limit", query.Limit.ToString(CultureInfo.InvariantCulture)));
        }
        if (query.Offset > 0)
        {
            v.Add(new("offset", query.Offset.ToString(CultureInfo.InvariantCulture)));
        }
        if (!string.IsNullOrEmpty(query.Search))
        {
            v.Add(new("search", query.Search));
        }
        if (!string.IsNullOrEmpty(query.Handle))
        {
            v.Add(new("handle", query.Handle));
        }
        var (page, _) = await CallAsync(new PlexonRequest(HttpMethod.Get, PaygPath + "/users") { Query = v }, PlexonJsonContext.Default.AccountsWire, cancellationToken).ConfigureAwait(false);
        return new CountedPage<AccountInfo> { Items = page.Users, Total = page.Total, WireCount = page.WireCount };
    }

    /// <summary>
    /// Walks every account that matches, across pages. The query's offset is where it starts, and a
    /// query with no limit asks for pages of 500.
    /// </summary>
    /// <param name="query">Which accounts; null walks them all.</param>
    /// <param name="cancellationToken">Cancels the walk.</param>
    /// <exception cref="PlexonWrongKeyException">The client has a user key. It is thrown here, before the walk starts.</exception>
    public IAsyncEnumerable<AccountInfo> GetAccountsAsync(AccountsQuery? query = null, CancellationToken cancellationToken = default)
    {
        RequireCompanyKey();
        query ??= new AccountsQuery();
        return OffsetWalk(query.Offset, query.Limit, (offset, limit, ct) => GetAccountsPageAsync(query with { Offset = offset, Limit = limit }, ct), cancellationToken);
    }

    /// <summary>
    /// Walks a list that pages by offset. A limit of zero or less asks for pages of 500. The walk
    /// stops on an empty page, or when the offset reaches the total.
    /// </summary>
    internal static async IAsyncEnumerable<T> OffsetWalk<T>(int offset, int limit, Func<int, int, CancellationToken, Task<CountedPage<T>>> fetch, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        if (limit <= 0)
        {
            limit = WalkPage;
        }
        while (true)
        {
            var page = await fetch(offset, limit, cancellationToken).ConfigureAwait(false);
            foreach (var row in page.Items)
            {
                yield return row;
            }
            var sent = Math.Max(page.WireCount, page.Items.Count);
            offset += sent;
            if (sent == 0 || offset >= page.Total)
            {
                yield break;
            }
        }
    }

    /// <summary>
    /// Answers the account a handle names. This is how you get from your own id to the Plexon id the
    /// routes by id take.
    /// </summary>
    /// <param name="handle">Your own id for the user.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <exception cref="PlexonInvalidHandleException">The handle has the wrong shape. Nothing is sent.</exception>
    /// <exception cref="PlexonWrongKeyException">The client has a user key.</exception>
    /// <exception cref="PlexonException">
    /// Nobody has used the handle (status 404, key <see cref="ErrorKey.AccountNotFound"/>), or the
    /// server refused the call.
    /// </exception>
    public async Task<AccountInfo> FindAccountAsync(string handle, CancellationToken cancellationToken = default)
    {
        if (!IsValidHandle(handle))
        {
            throw new PlexonInvalidHandleException("handle", handle, nameof(handle));
        }
        var page = await GetAccountsPageAsync(new AccountsQuery { Handle = handle, Limit = 1 }, cancellationToken).ConfigureAwait(false);
        if (page.Items.Count == 0)
        {
            throw new PlexonException(404, ErrorKey.AccountNotFound, "no account has the handle " + handle);
        }
        return page.Items[0];
    }

    /// <summary>
    /// Reads an account by its Plexon id, with one page of its history, newest first. A call that
    /// carried no cost on its answer (a hosted tool, a stream that was cut) shows here as a debit.
    /// </summary>
    /// <param name="id">The account's Plexon id.</param>
    /// <param name="query">Which page of the history; null reads the newest.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <exception cref="PlexonWrongKeyException">The client has a user key.</exception>
    /// <exception cref="ArgumentException">The id is empty, <c>.</c> or <c>..</c>. Nothing is sent.</exception>
    /// <exception cref="PlexonException">The server refused the call.</exception>
    public async Task<AccountDetail> GetAccountAsync(string id, HistoryQuery? query = null, CancellationToken cancellationToken = default)
    {
        RequireCompanyKey();
        RequireId(id);
        var request = new PlexonRequest(HttpMethod.Get, UserPath(id)) { Query = (query ?? new HistoryQuery()).HistoryValues() };
        var (detail, _) = await CallAsync(request, PlexonJsonContext.Default.AccountDetail, cancellationToken).ConfigureAwait(false);
        return detail;
    }

    private static void RequireId(string id) => PathSegment(id, nameof(id));

    /// <summary>Walks an account's history, newest first, across pages.</summary>
    /// <param name="id">The account's Plexon id.</param>
    /// <param name="query">What to read; its cursor is where the walk starts. Null reads it all.</param>
    /// <param name="cancellationToken">Cancels the walk.</param>
    /// <exception cref="PlexonWrongKeyException">The client has a user key. It is thrown here, before the walk starts.</exception>
    /// <exception cref="ArgumentException">The id is empty, <c>.</c> or <c>..</c>. It is thrown here too.</exception>
    /// <remarks>The walk throws <see cref="InvalidDataException"/> when the server answers the same cursor twice.</remarks>
    public IAsyncEnumerable<Movement> GetAccountHistoryAsync(string id, HistoryQuery? query = null, CancellationToken cancellationToken = default)
    {
        RequireCompanyKey();
        RequireId(id);
        return CursorWalk(query ?? new HistoryQuery(), async (q, ct) =>
        {
            var d = await GetAccountAsync(id, q, ct).ConfigureAwait(false);
            return new CursorPage<Movement> { Items = d.Ledger, NextCursor = d.NextCursor };
        }, cancellationToken);
    }

    /// <summary>
    /// Moves money from the reserve to one account's own credits, at least one dollar.
    /// </summary>
    /// <param name="id">The account's Plexon id.</param>
    /// <param name="amount">The sum to move.</param>
    /// <param name="options">A note and an idempotency key, both optional.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <exception cref="PlexonWrongKeyException">The client has a user key.</exception>
    /// <exception cref="ArgumentException">
    /// The id is empty, <c>.</c> or <c>..</c>, or the idempotency key is blank or starts or ends with a
    /// space. Nothing is sent.
    /// </exception>
    /// <exception cref="PlexonException">The server refused the move.</exception>
    public async Task<AccountTopUp> TopUpAccountAsync(string id, Usd amount, MoveOptions? options = null, CancellationToken cancellationToken = default)
    {
        RequireCompanyKey();
        var (top, _) = await CallAsync(MoveRequest(UserPath(id) + "/topup", amount, options), PlexonJsonContext.Default.AccountTopUp, cancellationToken).ConfigureAwait(false);
        return top;
    }

    /// <summary>
    /// Moves the same amount from the reserve to every account of the company. It is all or nothing.
    /// </summary>
    /// <param name="each">The sum each account gets.</param>
    /// <param name="options">A note and an idempotency key, both optional.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <exception cref="PlexonWrongKeyException">The client has a user key.</exception>
    /// <exception cref="ArgumentException">The idempotency key is blank, or starts or ends with a space. Nothing is sent.</exception>
    /// <exception cref="PlexonException">The server refused the move.</exception>
    public async Task<AllTopUp> TopUpAllAsync(Usd each, MoveOptions? options = null, CancellationToken cancellationToken = default)
    {
        RequireCompanyKey();
        var (top, _) = await CallAsync(MoveRequest(PaygPath + "/users/topup-all", each, options), PlexonJsonContext.Default.AllTopUp, cancellationToken).ConfigureAwait(false);
        return top;
    }

    /// <summary>Lists an account's user keys, newest first, revoked ones too.</summary>
    /// <param name="id">The account's Plexon id.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <exception cref="PlexonWrongKeyException">The client has a user key.</exception>
    /// <exception cref="PlexonException">The server refused the call.</exception>
    public async Task<IReadOnlyList<UserKey>> GetUserKeysAsync(string id, CancellationToken cancellationToken = default)
    {
        RequireCompanyKey();
        var (keys, _) = await CallAsync(new PlexonRequest(HttpMethod.Get, UserPath(id) + "/keys"), PlexonJsonContext.Default.KeysWire, cancellationToken).ConfigureAwait(false);
        return keys.Keys;
    }

    /// <summary>
    /// Creates a user key for an account: a key the account's own software can hold, which reaches
    /// the model routes as that account and nothing else.
    /// </summary>
    /// <param name="id">The account's Plexon id.</param>
    /// <param name="name">A name for the key, up to 100 characters. Optional.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The key, with its secret shown this once.</returns>
    /// <exception cref="PlexonWrongKeyException">The client has a user key.</exception>
    /// <exception cref="PlexonException">The server refused the call.</exception>
    public async Task<IssuedKey> CreateUserKeyAsync(string id, string? name = null, CancellationToken cancellationToken = default)
    {
        RequireCompanyKey();
        var body = PlexonJson.Body(w =>
        {
            w.WriteStartObject();
            WriteIfSet(w, "name", name);
            w.WriteEndObject();
        });
        var (key, _) = await CallAsync(new PlexonRequest(HttpMethod.Post, UserPath(id) + "/keys") { Content = body }, PlexonJsonContext.Default.IssuedKey, cancellationToken).ConfigureAwait(false);
        return key;
    }

    /// <summary>Revokes a user key. It stops working within a minute.</summary>
    /// <param name="id">The account's Plexon id.</param>
    /// <param name="keyId">The key's id.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <exception cref="PlexonWrongKeyException">The client has a user key.</exception>
    /// <exception cref="PlexonException">The server refused the call.</exception>
    public async Task RevokeUserKeyAsync(string id, string keyId, CancellationToken cancellationToken = default)
    {
        RequireCompanyKey();
        await CallAsync(new PlexonRequest(HttpMethod.Delete, UserPath(id) + "/keys/" + PathSegment(keyId, nameof(keyId))), cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>An account's own history, read with its user key.</summary>
public sealed partial class Account
{
    /// <summary>
    /// Reads one page of the account's own history, newest first, with the cursor of the next page.
    /// It needs a user key (<see cref="PlexonClient.Self"/>); a company reads an account's history
    /// with <see cref="PlexonClient.GetAccountHistoryAsync"/>.
    /// </summary>
    /// <param name="query">Which page; null reads the newest.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <exception cref="PlexonWrongKeyException">The client has a company key.</exception>
    /// <exception cref="PlexonException">The server refused the call.</exception>
    public async Task<CursorPage<Movement>> GetHistoryPageAsync(HistoryQuery? query = null, CancellationToken cancellationToken = default)
    {
        RequireUserKey();
        var request = new PlexonRequest(HttpMethod.Get, "/auth/billing/payg/ledger") { Query = (query ?? new HistoryQuery()).HistoryValues() };
        var (page, _) = await CallAsync(request, PlexonJsonContext.Default.HistoryWire, cancellationToken).ConfigureAwait(false);
        return new CursorPage<Movement> { Items = page.Ledger, NextCursor = page.NextCursor };
    }

    /// <summary>Walks the account's own history, newest first, across pages. It needs a user key.</summary>
    /// <param name="query">What to read; its cursor is where the walk starts. Null reads it all.</param>
    /// <param name="cancellationToken">Cancels the walk.</param>
    /// <exception cref="PlexonWrongKeyException">The client has a company key. It is thrown here, before the walk starts.</exception>
    /// <remarks>The walk throws <see cref="InvalidDataException"/> when the server answers the same cursor twice.</remarks>
    public IAsyncEnumerable<Movement> GetHistoryAsync(HistoryQuery? query = null, CancellationToken cancellationToken = default)
    {
        RequireUserKey();
        return PlexonClient.CursorWalk(query ?? new HistoryQuery(), GetHistoryPageAsync, cancellationToken);
    }

    private void RequireUserKey()
    {
        if (Client.Kind == KeyKind.Company)
        {
            throw new PlexonWrongKeyException("an account's own history needs its user key");
        }
    }
}

/// <summary>The answer of the accounts list.</summary>
internal sealed class AccountsWire
{
    [JsonPropertyName("users")]
    public IReadOnlyList<AccountInfo> Users { get; init { WireCount = value?.Count ?? 0; field = PlexonClient.ReadOnly(value); } } = [];

    /// <summary>How many rows the server sent, null rows counted: a walk pages by this.</summary>
    [JsonIgnore]
    public int WireCount { get; private set; }

    [JsonPropertyName("total")]
    public int Total { get; init; }
}

/// <summary>The answer of the user keys list.</summary>
internal sealed class KeysWire
{
    [JsonPropertyName("keys")]
    public IReadOnlyList<UserKey> Keys { get; init => field = PlexonClient.ReadOnly(value); } = [];
}

/// <summary>The answer of an account's own history.</summary>
internal sealed class HistoryWire
{
    [JsonPropertyName("ledger")]
    public IReadOnlyList<Movement> Ledger { get; init => field = PlexonClient.ReadOnly(value); } = [];

    [JsonPropertyName("next_cursor")]
    public string NextCursor { get; init => field = value ?? ""; } = "";
}
