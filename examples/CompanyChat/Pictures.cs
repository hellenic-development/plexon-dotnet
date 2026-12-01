using System.Buffers.Text;
using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;

namespace CompanyChat;

/// <summary>The customer's pictures: the ones the page attaches, and the ones linked in a message's words.</summary>
internal static partial class Pictures
{
    /// <summary>
    /// Pictures in one message, and the size of each after decoding. The page shrinks a photo before
    /// it sends it, so these are a backstop.
    /// </summary>
    public const int MaxImages = 3;

    public const int MaxImageBytes = 5 << 20;

    /// <summary>
    /// How long a picture download may take before it gives up, from the first connection to the
    /// last byte.
    /// </summary>
    private static readonly TimeSpan FetchTimeout = TimeSpan.FromSeconds(15);

    /// <summary>
    /// Downloads linked pictures. A customer chooses the link, so the download must never reach this
    /// server's own network: the connection checks the address it is about to connect to, after the
    /// name is resolved, and a redirect goes through the same check. A redirect to plain http is not
    /// followed, and neither is a fourth one.
    /// </summary>
    private static readonly HttpClient Client = new(NewHandler())
    {
        Timeout = Timeout.InfiniteTimeSpan,
    };

    /// <summary>
    /// The handler of <see cref="Client"/>. A test takes one and points its connection at a local
    /// server, to count the redirects it follows.
    /// </summary>
    internal static SocketsHttpHandler NewHandler() => new()
    {
        ConnectCallback = ConnectPublicAsync,
        ConnectTimeout = TimeSpan.FromSeconds(5),
        AllowAutoRedirect = true,
        MaxAutomaticRedirections = 3,
        UseCookies = false,
        UseProxy = false,
    };

    /// <summary>Finds links to pictures in a message's words.</summary>
    // Go's \s is [\t\n\f\r ]; .NET's would take every Unicode space, so the class is written out.
    [GeneratedRegex(@"https://[^\t\n\f\r <>""']+\.(?:jpe?g|png|gif|webp)(?:\?[^\t\n\f\r <>""']*)?", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    public static partial Regex PictureLink();

    /// <summary>
    /// Reports a data URI of a picture the chat route takes, within the size limit. Anything else
    /// from the page is refused: this server passes the value on to Plexon as it is.
    /// </summary>
    public static bool ValidPicture(string? dataUri)
    {
        const string prefix = "data:image/";
        // A JSON null in the list arrives here as null.
        if (dataUri is null || !dataUri.StartsWith(prefix, StringComparison.Ordinal))
        {
            return false;
        }
        var rest = dataUri[prefix.Length..];
        var cut = rest.IndexOf(";base64,", StringComparison.Ordinal);
        if (cut < 0)
        {
            return false;
        }
        var (kind, b64) = (rest[..cut], rest[(cut + ";base64,".Length)..]);
        if (b64 == "" || kind is not ("jpeg" or "png" or "gif" or "webp"))
        {
            return false;
        }
        return b64.Length / 4 * 3 <= MaxImageBytes + 2 && Base64.IsValid(b64);
    }

    /// <summary>
    /// Downloads a linked picture and answers it as a data URI.
    /// <para>
    /// The chat route also takes a picture as a plain https link, and the model's side then fetches
    /// it. Many sites refuse that fetch, and the turn fails with provider_rejected. Downloading here
    /// and sending the bytes always works, and the customer's own server is the one that knows which
    /// links it may follow.
    /// </para>
    /// </summary>
    public static Task<string> FetchPublicPictureAsync(string link, CancellationToken cancellationToken) =>
        FetchPublicPictureAsync(Client, link, cancellationToken);

    /// <summary>The same download through another client: the tests bring one that reaches no network.</summary>
    internal static async Task<string> FetchPublicPictureAsync(HttpClient client, string link, CancellationToken cancellationToken)
    {
        if (!Uri.TryCreate(link, UriKind.Absolute, out var u) || u.Scheme != "https" || u.Host == "")
        {
            throw new ArgumentException("not an https link", nameof(link));
        }
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(FetchTimeout);
        using var req = new HttpRequestMessage(HttpMethod.Get, u);
        req.Headers.Accept.ParseAdd("image/*");
        req.Headers.UserAgent.ParseAdd("Mozilla/5.0 (compatible; company-chat-example)");
        using var resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token);
        if (resp.StatusCode != HttpStatusCode.OK)
        {
            throw new HttpRequestException($"the link answered {(int)resp.StatusCode} {resp.ReasonPhrase}");
        }
        await using var body = await resp.Content.ReadAsStreamAsync(cts.Token);
        var data = new MemoryStream();
        var buf = new byte[81920];
        int n;
        while ((n = await body.ReadAsync(buf, cts.Token)) > 0)
        {
            data.Write(buf, 0, n);
            if (data.Length > MaxImageBytes)
            {
                throw new InvalidDataException("the picture is over 5 MB");
            }
        }
        var bytes = data.ToArray();
        // The type is read from the bytes, not from what the site claims.
        var kind = Sniff(bytes) ?? throw new InvalidDataException("the link holds something that is not a picture");
        return Plexon.Media.DataUri(kind, bytes);
    }

    /// <summary>
    /// Reports an address a download may connect to: a public one, never loopback, private,
    /// link-local, multicast, unspecified or carrier-grade NAT (100.64.0.0/10).
    /// </summary>
    public static bool IsPublic(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6)
        {
            ip = ip.MapToIPv4();
        }
        if (IPAddress.IsLoopback(ip) || ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any))
        {
            return false;
        }
        var b = ip.GetAddressBytes();
        if (ip.AddressFamily == AddressFamily.InterNetwork)
        {
            return !(b[0] == 10
                || (b[0] == 172 && (b[1] & 0xF0) == 16)
                || (b[0] == 192 && b[1] == 168)
                || (b[0] == 169 && b[1] == 254)
                || (b[0] & 0xF0) == 224
                || (b[0] == 100 && (b[1] & 0xC0) == 64));
        }
        return !((b[0] & 0xFE) == 0xFC // fc00::/7, private
            || ip.IsIPv6LinkLocal
            || ip.IsIPv6Multicast);
    }

    /// <summary>Connects to the first public address the host name resolves to, and never to any other.</summary>
    private static async ValueTask<Stream> ConnectPublicAsync(SocketsHttpConnectionContext context, CancellationToken cancellationToken)
    {
        var (host, port) = (context.DnsEndPoint.Host, context.DnsEndPoint.Port);
        var addresses = IPAddress.TryParse(host, out var literal) ? [literal] : await Dns.GetHostAddressesAsync(host, cancellationToken);
        Exception? last = null;
        foreach (var ip in addresses)
        {
            if (!IsPublic(ip))
            {
                last = new HttpRequestException($"{ip} is not a public address");
                continue;
            }
            var socket = new Socket(ip.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await socket.ConnectAsync(new IPEndPoint(ip, port), cancellationToken);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (Exception e) when (e is SocketException or OperationCanceledException)
            {
                socket.Dispose();
                last = e;
            }
        }
        throw last ?? new HttpRequestException("no address for " + host);
    }

    /// <summary>The picture type of the bytes, read the way Go's http.DetectContentType reads it, or null for anything else.</summary>
    private static string? Sniff(ReadOnlySpan<byte> b)
    {
        if (b.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF]))
        {
            return "image/jpeg";
        }
        if (b.StartsWith((ReadOnlySpan<byte>)[0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A]))
        {
            return "image/png";
        }
        if (b.StartsWith("GIF87a"u8) || b.StartsWith("GIF89a"u8))
        {
            return "image/gif";
        }
        if (b.Length >= 14 && b.StartsWith("RIFF"u8) && b[8..14].SequenceEqual("WEBPVP"u8))
        {
            return "image/webp";
        }
        return null;
    }
}
