using System.Net.Http.Headers;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace Plexon;

/// <summary>The optional headers of an account's calls.</summary>
public sealed class AccountOptions
{
    /// <summary>
    /// One of your company's user groups, by id or slug. The group picks the marketplaces the call
    /// is served with. Printable ASCII and spaces only.
    /// </summary>
    public string? Group { get; init; }

    /// <summary>
    /// Your own id of whoever the call is for, such as an order or a tenant. It is kept for
    /// attribution only and shows in the histories (<see cref="PlexonClient.GetAccountHistoryAsync"/>,
    /// <see cref="PlexonClient.GetPoolUsageAsync"/>), which can be filtered by it. It has the shape of
    /// a handle.
    /// </summary>
    public string? Customer { get; init; }
}

/// <summary>
/// One of your users on the model routes: chat, pictures, clips, songs, speech, transcription, the
/// hosted tools and the balance. Make one with <see cref="PlexonClient.Account"/> (a company key and
/// your handle) or <see cref="PlexonClient.Self"/> (a user key). It is a small value: make one per
/// request.
/// </summary>
public sealed partial class Account
{
    private readonly PlexonClient _client;

    internal Account(PlexonClient client, string handle, AccountOptions? options)
    {
        _client = client;
        Handle = handle;
        Group = string.IsNullOrEmpty(options?.Group) ? null : options.Group;
        if (Group is not null)
        {
            PlexonClient.CheckHeaderValue("X-Plexon-Group", Group, nameof(options));
        }
        Customer = string.IsNullOrEmpty(options?.Customer) ? null : options.Customer;
        if (Customer is not null && !PlexonClient.IsValidHandle(Customer))
        {
            throw new PlexonInvalidHandleException("customer", Customer, nameof(options));
        }
    }

    /// <summary>The handle the account was made with, empty for <see cref="PlexonClient.Self"/>.</summary>
    public string Handle { get; }

    /// <summary>The group the account's calls name, or null.</summary>
    public string? Group { get; }

    /// <summary>The customer the account's calls are recorded for, or null.</summary>
    public string? Customer { get; }

    internal PlexonClient Client => _client;

    /// <summary>
    /// Reads the account's balance. It is free. A handle nobody has used answers
    /// <see cref="ErrorKey.AccountNotFound"/>: reading never creates an account.
    /// </summary>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <exception cref="PlexonException">The server refused the call.</exception>
    public async Task<Balance> GetBalanceAsync(CancellationToken cancellationToken = default)
    {
        var (balance, headers) = await CallAsync(new PlexonRequest(HttpMethod.Get, "/api/v1/balance"), PlexonJsonContext.Default.Balance, cancellationToken).ConfigureAwait(false);
        balance.Marketplaces = PlexonClient.Marketplaces(headers);
        return balance;
    }

    /// <summary>Puts the account's headers on a request, under any the request already set.</summary>
    internal PlexonRequest WithHeaders(PlexonRequest request)
    {
        if (Handle.Length > 0)
        {
            request.Headers.TryAdd("X-Plexon-Handle", Handle);
        }
        if (Group is not null)
        {
            request.Headers.TryAdd("X-Plexon-Group", Group);
        }
        if (Customer is not null)
        {
            request.Headers.TryAdd("X-Plexon-Customer", Customer);
        }
        return request;
    }

    /// <summary>The client's call with the account's headers on it.</summary>
    internal Task<HttpResponseHeaders> CallAsync(PlexonRequest request, CancellationToken cancellationToken) =>
        _client.CallAsync(WithHeaders(request), cancellationToken);

    /// <summary>The client's call with the account's headers on it, decoding a JSON answer.</summary>
    internal Task<(T Value, HttpResponseHeaders Headers)> CallAsync<T>(PlexonRequest request, JsonTypeInfo<T> typeInfo, CancellationToken cancellationToken) =>
        _client.CallAsync(WithHeaders(request), typeInfo, cancellationToken);

    /// <summary>
    /// Sends a POST that answers in events and hands back the open response, for a
    /// <see cref="PlexonStream{TEvent}"/> to read. An error before the stream opens is thrown here.
    /// </summary>
    internal async Task<StreamOpening> OpenStreamAsync(string path, HttpContent? body, CancellationToken cancellationToken)
    {
        var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        HttpResponseMessage? resp = null;
        try
        {
            var request = WithHeaders(new PlexonRequest(HttpMethod.Post, path) { Content = body, Stream = true });
            resp = await _client.SendAsync(request, cts.Token).ConfigureAwait(false);
            var stream = await resp.Content.ReadAsStreamAsync(cts.Token).ConfigureAwait(false);
            return new StreamOpening(path, resp, stream, cts, cancellationToken, _client.IdleTimeout, _client.MaxJsonBodyForTests);
        }
        catch
        {
            resp?.Dispose();
            cts.Dispose();
            throw;
        }
    }
}

/// <summary>What an account can spend.</summary>
public sealed record Balance
{
    /// <summary><c>payg</c> for a pay as you go account.</summary>
    [JsonPropertyName("plan")]
    public string Plan { get; init; } = "";

    /// <summary>The account's own credits. It can be negative after a call that cost more than was left.</summary>
    [JsonPropertyName("purchased")]
    public Amount Purchased { get; init; } = new();

    /// <summary>The company pool the account may draw on.</summary>
    [JsonPropertyName("pool")]
    public Amount Pool { get; init; } = new();

    /// <summary>What a call can use now, never below zero.</summary>
    [JsonPropertyName("available")]
    public Amount Available { get; init; } = new();

    /// <summary>Whether the account may use the HD voices.</summary>
    [JsonPropertyName("hd_voice")]
    public bool HdVoice { get; init; }

    /// <summary>Whether the account's calls are not metered.</summary>
    [JsonPropertyName("unmetered")]
    public bool Unmetered { get; init; }

    /// <summary>
    /// The marketplaces the account is served with, from the X-Plexon-Marketplaces header: null when
    /// the server sent none, empty when it sent an empty one.
    /// </summary>
    [JsonIgnore]
    public IReadOnlyList<string>? Marketplaces { get; internal set; }
}
