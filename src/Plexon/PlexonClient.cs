using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace Plexon;

/// <summary>How a <see cref="PlexonClient"/> is built. Every setting is optional.</summary>
public sealed class PlexonClientOptions
{
    /// <summary>
    /// The server, such as a local one: an absolute http or https address. Spaces and a trailing
    /// <c>/</c> are trimmed; empty means <see cref="PlexonClient.DefaultBaseUrl"/>.
    /// </summary>
    public string? BaseUrl { get; set; }

    /// <summary>
    /// Your application's name, sent in front of the library's own in the User-Agent header. Printable
    /// ASCII and spaces only.
    /// </summary>
    public string? UserAgent { get; set; }

    /// <summary>
    /// How long a stream may stay silent before it is given up on. Zero or less turns the check off.
    /// Keep it above 10 seconds, the server's keep-alive interval, and at most about 49.7 days, the
    /// longest a timer waits. Null means <see cref="PlexonClient.DefaultIdleTimeout"/>.
    /// </summary>
    public TimeSpan? IdleTimeout { get; set; }

    /// <summary>
    /// An HttpClient of yours. The library sets its <see cref="HttpClient.Timeout"/> to infinite (a
    /// long call runs for minutes, and a whole-request timeout would cut a call that is still
    /// charged), never touches its default headers or base address, and never disposes it. Bound a
    /// call with its cancellation token instead. To leave a client you share alone, give
    /// <see cref="HttpMessageHandler"/> instead.
    /// <para>
    /// A client from <c>IHttpClientFactory</c> needs care. A resilience handler
    /// (<c>AddStandardResilienceHandler</c>, which the Aspire service defaults add to every client)
    /// repeats a POST the server answered with 429 or a 5xx status, or that timed out, and cuts a call
    /// at 30 seconds. A paid call has no idempotency key, so a repeated one is charged twice, and a
    /// gateway can answer 502 or 504 for a call that did run. Give the client for Plexon its own named
    /// registration with no resilience handler. Where defaults put one on every client, remove it on
    /// that registration, or leave this unset and the library makes its own client.
    /// </para>
    /// </summary>
    public HttpClient? HttpClient { get; set; }

    /// <summary>
    /// A message handler of yours. The library then makes and owns an HttpClient over it, and leaves
    /// the handler itself to you. Give this or <see cref="HttpClient"/>, not both.
    /// </summary>
    public HttpMessageHandler? HttpMessageHandler { get; set; }
}

/// <summary>
/// Talks to the Plexon API with one key. It is safe for concurrent use.
/// <para>
/// A company key (<c>plx_c_...</c>) reaches the model routes through <see cref="Account"/>. A user
/// key (<c>plx_u_...</c>) reaches them through <see cref="Self"/>. The company's money routes (the
/// pool, accounts, top ups, ledgers and desktop access) are on this client and take the company
/// key alone.
/// </para>
/// <para>
/// The library never retries a call: a paid call takes no idempotency key, and a gateway can answer
/// 502 or 504 for a call that did run.
/// </para>
/// </summary>
public sealed partial class PlexonClient : IDisposable
{
    /// <summary>The Plexon server every route of the API lives on.</summary>
    public const string DefaultBaseUrl = "https://server.plexon.ai";

    /// <summary>
    /// How long a stream may stay silent before it is given up on. The server writes a keep-alive
    /// every 10 seconds while a call runs, so a longer silence means the connection is gone.
    /// </summary>
    public static readonly TimeSpan DefaultIdleTimeout = TimeSpan.FromSeconds(45);

    /// <summary>
    /// The version of this library, such as <c>0.1.0</c>, or <c>dev</c> when the build does not say.
    /// It is sent in the User-Agent header.
    /// </summary>
    public static string Version { get; } =
        VersionFrom(typeof(PlexonClient).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion);

    /// <summary>
    /// Bounds a plain answer. The largest is a reading returned whole as base64, a few megabytes;
    /// this leaves room and still stops a runaway body.
    /// </summary>
    internal const long MaxJsonBody = 256L << 20;

    /// <summary>The longest wait a timer takes: <c>uint.MaxValue - 1</c> milliseconds, about 49.7 days.</summary>
    private static readonly TimeSpan MaxIdleTimeout = TimeSpan.FromMilliseconds(uint.MaxValue - 1);

    private const string CompanyKeyPrefix = "plx_c_";
    private const string UserKeyPrefix = "plx_u_";
    private const string MarketplacesHeader = "X-Plexon-Marketplaces";

    private readonly string _key;
    private readonly string _userAgent;
    private readonly bool _ownsHttp;

    /// <summary>Makes a client for the key: a company key (<c>plx_c_...</c>) or a user key (<c>plx_u_...</c>).</summary>
    /// <param name="key">The key. Spaces around it are trimmed. An empty key fails the first call.</param>
    /// <param name="options">Optional settings.</param>
    /// <exception cref="ArgumentException">
    /// Both an HttpClient and a handler were given, the HttpClient was already used and its timeout
    /// is not infinite, the base URL is not an absolute http or https address, or the user agent holds
    /// a character a header cannot carry (anything but printable ASCII and spaces).
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// The idle timeout is longer than a timer can wait, about 49.7 days.
    /// </exception>
    public PlexonClient(string key, PlexonClientOptions? options = null)
    {
        options ??= new PlexonClientOptions();
        _key = (key ?? "").Trim();
        Kind = _key.StartsWith(CompanyKeyPrefix, StringComparison.Ordinal) ? KeyKind.Company
            : _key.StartsWith(UserKeyPrefix, StringComparison.Ordinal) ? KeyKind.User
            : KeyKind.Unknown;

        var baseUrl = (options.BaseUrl ?? "").Trim().TrimEnd('/');
        BaseUrl = baseUrl.Length > 0 ? baseUrl : DefaultBaseUrl;
        if (!Uri.TryCreate(BaseUrl, UriKind.Absolute, out var parsed) || (parsed.Scheme != Uri.UriSchemeHttp && parsed.Scheme != Uri.UriSchemeHttps))
        {
            // The value is left out: an address can hold a user name and a password.
            throw new ArgumentException("plexon: the base URL is not an absolute http or https address", nameof(options));
        }

        var ua = (options.UserAgent ?? "").Trim();
        _userAgent = (ua.Length > 0 ? ua + " " : "") + "plexon-dotnet/" + Version;
        CheckHeaderValue("User-Agent", _userAgent, nameof(options));

        IdleTimeout = options.IdleTimeout ?? DefaultIdleTimeout;
        if (IdleTimeout > MaxIdleTimeout)
        {
            throw new ArgumentOutOfRangeException(nameof(options), IdleTimeout,
                "plexon: the idle timeout is longer than a timer can wait, about 49.7 days. Zero or less turns the check off.");
        }

        if (options.HttpClient is not null && options.HttpMessageHandler is not null)
        {
            throw new ArgumentException("Give PlexonClientOptions.HttpClient or PlexonClientOptions.HttpMessageHandler, not both.", nameof(options));
        }
        if (options.HttpClient is { } hc)
        {
            try
            {
                hc.Timeout = Timeout.InfiniteTimeSpan;
            }
            catch (InvalidOperationException e) when (hc.Timeout != Timeout.InfiniteTimeSpan)
            {
                throw new ArgumentException(
                    "The HttpClient was already used, so its Timeout can no longer be set, and it is not infinite. " +
                    "A whole-request timeout would cut a long call that is still charged: give a fresh HttpClient, " +
                    "or one whose Timeout is Timeout.InfiniteTimeSpan.", nameof(options), e);
            }
            catch (InvalidOperationException)
            {
                // Already used, and already infinite: nothing to change.
            }
            Http = hc;
        }
        else if (options.HttpMessageHandler is { } handler)
        {
            Http = new HttpClient(handler, disposeHandler: false) { Timeout = Timeout.InfiniteTimeSpan };
            _ownsHttp = true;
        }
        else
        {
            var sockets = new SocketsHttpHandler
            {
                AutomaticDecompression = DecompressionMethods.All,
                PooledConnectionLifetime = TimeSpan.FromMinutes(5),
                // A redirect of a paid POST would send it again, body and all, and the key is
                // dropped on a redirect, so it could never succeed anyway.
                AllowAutoRedirect = false,
            };
            Http = new HttpClient(sockets, disposeHandler: true) { Timeout = Timeout.InfiniteTimeSpan };
            OwnHandler = sockets;
            _ownsHttp = true;
        }
    }

    /// <summary>The handler the library made for its own HttpClient, or null when it was given one. A test reads it.</summary>
    internal SocketsHttpHandler? OwnHandler { get; }

    /// <summary>The server this client talks to, without a trailing <c>/</c>.</summary>
    public string BaseUrl { get; }

    /// <summary>How long a stream may stay silent; zero or less means no limit.</summary>
    public TimeSpan IdleTimeout { get; }

    internal KeyKind Kind { get; }

    internal HttpClient Http { get; }

    /// <summary>Lets a test lower the cap on a plain answer.</summary>
    internal long MaxJsonBodyForTests { get; set; } = MaxJsonBody;

    /// <summary>The clock the hosted tools list is kept by. A test replaces it.</summary>
    internal TimeProvider Time { get; set; } = TimeProvider.System;

    /// <summary>The hosted tools list, kept for as long as the server allows. Shared by every account of the client.</summary>
    internal HostedToolsCache HostedTools { get; } = new();

    /// <summary>
    /// Reports whether <paramref name="value"/> has the shape of a handle or a customer id: 1 to 128
    /// characters of ASCII letters, digits and <c>. _ - : @ +</c>. Handles are compared exactly, so
    /// "Cust-1" and "cust-1" are two accounts.
    /// </summary>
    public static bool IsValidHandle(string value)
    {
        if (value is null || value.Length < 1 || value.Length > 128)
        {
            return false;
        }
        foreach (var c in value)
        {
            var ok = c is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or (>= '0' and <= '9')
                or '.' or '_' or '-' or ':' or '@' or '+';
            if (!ok)
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>
    /// The account your handle names: one of your users on the model routes. It needs a company
    /// key. The first paid call with a new handle creates the account and draws on the company pool.
    /// An Account is a small value: make one per request.
    /// </summary>
    /// <param name="handle">Your own id for the user. Handles are compared exactly.</param>
    /// <param name="options">The group and the customer of the account's calls.</param>
    /// <exception cref="PlexonWrongKeyException">The client has a user key.</exception>
    /// <exception cref="PlexonInvalidHandleException">The handle or the customer has the wrong shape.</exception>
    /// <exception cref="ArgumentException">The group holds a character a header cannot carry (anything but printable ASCII and spaces).</exception>
    public Account Account(string handle, AccountOptions? options = null)
    {
        if (Kind == KeyKind.User)
        {
            throw new PlexonWrongKeyException("an account by handle needs a company key");
        }
        if (!IsValidHandle(handle))
        {
            throw new PlexonInvalidHandleException("handle", handle, nameof(handle));
        }
        return new Account(this, handle, options);
    }

    /// <summary>The account a user key belongs to. It needs a user key.</summary>
    /// <exception cref="PlexonWrongKeyException">The client has a company key.</exception>
    public Account Self()
    {
        if (Kind == KeyKind.Company)
        {
            throw new PlexonWrongKeyException("Self needs a user key, use Account with a handle");
        }
        return new Account(this, "", null);
    }

    /// <summary>Disposes the HttpClient when the library made it. An injected one is left to you.</summary>
    public void Dispose()
    {
        if (_ownsHttp)
        {
            Http.Dispose();
        }
    }

    /// <summary>Answers the version in an informational version string: the part before any <c>+</c>, or <c>dev</c>.</summary>
    internal static string VersionFrom(string? informational)
    {
        var v = informational ?? "";
        var plus = v.IndexOf('+', StringComparison.Ordinal);
        if (plus >= 0)
        {
            v = v[..plus];
        }
        v = v.Trim();
        return v.Length > 0 ? v : "dev";
    }

    /// <summary>
    /// Performs the request and answers the response of a 2xx status. Any other status is read and
    /// thrown as a <see cref="PlexonException"/>. The caller disposes the response.
    /// </summary>
    internal async Task<HttpResponseMessage> SendAsync(PlexonRequest request, CancellationToken cancellationToken)
    {
        if (_key.Length == 0)
        {
            throw new InvalidOperationException("plexon: no key was given to PlexonClient");
        }
        using var msg = new HttpRequestMessage(request.Method, BuildUri(request));
        msg.Content = request.Content;
        // Every value is checked here, before anything is sent: a line break in one would put a
        // header of someone else's choosing on the wire.
        SetHeader(msg, "Authorization", "Bearer " + _key);
        SetHeader(msg, "User-Agent", _userAgent);
        SetHeader(msg, "Accept", request.Stream ? "text/event-stream, application/json" : "application/json");
        foreach (var (name, value) in request.Headers)
        {
            SetHeader(msg, name, value);
        }

        var resp = await Http.SendAsync(msg, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        if ((int)resp.StatusCode is < 200 or > 299)
        {
            using (resp)
            {
                throw await PlexonErrors.FromResponseAsync(resp, cancellationToken).ConfigureAwait(false);
            }
        }
        return resp;
    }

    /// <summary>Performs a request whose answer has no body of use, and answers the response headers.</summary>
    internal async Task<HttpResponseHeaders> CallAsync(PlexonRequest request, CancellationToken cancellationToken)
    {
        using var resp = await SendAsync(request, cancellationToken).ConfigureAwait(false);
        return resp.Headers;
    }

    /// <summary>Performs the request and decodes its JSON answer. It answers the response headers too.</summary>
    internal async Task<(T Value, HttpResponseHeaders Headers)> CallAsync<T>(PlexonRequest request, JsonTypeInfo<T> typeInfo, CancellationToken cancellationToken)
    {
        using var resp = await SendAsync(request, cancellationToken).ConfigureAwait(false);
        var max = MaxJsonBodyForTests;
        var body = await PlexonErrors.ReadCappedAsync(resp.Content, (int)Math.Min(max + 1, int.MaxValue), cancellationToken).ConfigureAwait(false);
        if (body.Length > max)
        {
            throw new InvalidDataException(string.Create(CultureInfo.InvariantCulture, $"plexon: read {request.Path}: the answer is larger than {max} bytes"));
        }
        T? value;
        try
        {
            value = JsonSerializer.Deserialize(body, typeInfo);
        }
        catch (JsonException e)
        {
            throw new JsonException($"plexon: decode {request.Path}: {e.Message}", e);
        }
        if (value is null)
        {
            throw new JsonException($"plexon: decode {request.Path}: the answer is null");
        }
        return (value, resp.Headers);
    }

    /// <summary>
    /// Reads the X-Plexon-Marketplaces header: null when the server sent none, an empty list when it
    /// sent an empty one. Several header lines and comma lists both split, and each name is trimmed.
    /// </summary>
    internal static IReadOnlyList<string>? Marketplaces(HttpResponseHeaders headers)
    {
        if (!headers.NonValidated.TryGetValues(MarketplacesHeader, out var values))
        {
            return null;
        }
        var list = new List<string>();
        foreach (var v in values)
        {
            foreach (var part in v.Split(','))
            {
                var s = part.Trim();
                if (s.Length > 0)
                {
                    list.Add(s);
                }
            }
        }
        return list.AsReadOnly();
    }

    /// <summary>
    /// Refuses a header value with a character below 0x20, 0x7F, or above 0x7E: printable ASCII and
    /// the space only. The message names the header and never repeats the value, which may be a key.
    /// </summary>
    internal static void CheckHeaderValue(string name, string value, string? paramName = null)
    {
        foreach (var c in value)
        {
            if (c is < (char)0x20 or > (char)0x7E)
            {
                throw new ArgumentException($"plexon: the {name} header holds a character a header cannot carry: only printable ASCII and spaces are sent", paramName);
            }
        }
    }

    /// <summary>Sets one header of a request in place of any it had, after checking its value.</summary>
    private static void SetHeader(HttpRequestMessage msg, string name, string value)
    {
        CheckHeaderValue(name, value);
        bool added;
        try
        {
            msg.Headers.Remove(name);
            added = msg.Headers.TryAddWithoutValidation(name, value);
        }
        catch (Exception e) when (e is InvalidOperationException or FormatException)
        {
            // A content header, or a name a header cannot have.
            added = false;
        }
        if (!added)
        {
            throw new ArgumentException($"plexon: the {name} header cannot be set on a request");
        }
    }

    private Uri BuildUri(PlexonRequest request)
    {
        var b = new StringBuilder(BaseUrl).Append(request.Path);
        if (request.Query is { Count: > 0 } query)
        {
            var sep = '?';
            // Sorted by key, as Go's url.Values.Encode writes them.
            foreach (var (k, v) in query.OrderBy(p => p.Key, StringComparer.Ordinal))
            {
                b.Append(sep).Append(Uri.EscapeDataString(k)).Append('=').Append(Uri.EscapeDataString(v));
                sep = '&';
            }
        }
        return new Uri(b.ToString(), UriKind.Absolute);
    }
}

/// <summary>What the key's prefix says about it.</summary>
internal enum KeyKind
{
    Unknown,
    Company,
    User,
}

/// <summary>
/// One HTTP call. <see cref="Content"/> is the body: JSON from <see cref="JsonBody"/>, a multipart
/// form, or null for none. A content is sent once; the library never resends a request.
/// </summary>
internal sealed class PlexonRequest(HttpMethod method, string path)
{
    public HttpMethod Method { get; } = method;

    /// <summary>The path from the server's root, such as <c>/api/v1/balance</c>.</summary>
    public string Path { get; } = path;

    /// <summary>Query values, written sorted by key. Null or empty for none.</summary>
    public IReadOnlyList<KeyValuePair<string, string>>? Query { get; init; }

    /// <summary>Headers of this call, set over the client's own (the account's headers go here).</summary>
    public Dictionary<string, string> Headers { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The body, or null.</summary>
    public HttpContent? Content { get; init; }

    /// <summary>Asks for an event stream: the Accept header then names text/event-stream first.</summary>
    public bool Stream { get; init; }

    /// <summary>A JSON body of <c>application/json</c>, written through the library's JSON context.</summary>
    public static HttpContent JsonBody<T>(T value, JsonTypeInfo<T> typeInfo)
    {
        var content = new ByteArrayContent(PlexonJson.ToUtf8(value, typeInfo));
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        return content;
    }
}
