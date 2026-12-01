using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using static CompanyChat.Tests.Wire;

namespace CompanyChat.Tests;

/// <summary>
/// The limits on what a customer can make this server hold: the chat body, an attached picture, a
/// downloaded picture, and the redirects a download follows. Each is tested at its edge.
/// </summary>
public sealed class CapTests
{
    /// <summary>The chat body cap: three pictures of 5 MB as base64, and 64 KB for the rest.</summary>
    private const int MaxBodyBytes = (3 * (5 << 20) * 4 / 3) + (64 << 10);

    [Fact]
    public async Task TestTheChatBodyStopsAtItsCap()
    {
        using var shop = Setup();
        var v = shop.NewVisitor();

        // A body at the cap is read: its empty message is what gets refused.
        Assert.Equal("Write a message first.", await ErrorOf(v, Padded(MaxBodyBytes)));
        // One byte more is not read at all.
        Assert.Equal("The message could not be read. A picture may be too large.", await ErrorOf(v, Padded(MaxBodyBytes + 1)));
        Assert.Empty(ChatRequests(shop.Fake));
    }

    /// <summary>A chat body of exactly <paramref name="size"/> bytes with an empty message.</summary>
    private static string Padded(int size)
    {
        const string head = "{\"message\":\"\",\"pad\":\"", tail = "\"}";
        return head + new string('x', size - head.Length - tail.Length) + tail;
    }

    private static async Task<string> ErrorOf(Visitor v, string body)
    {
        using var res = await v.Http.PostAsync("/api/chat", JsonContent(body));
        Assert.Equal(400, (int)res.StatusCode);
        var answer = JsonSerializer.Deserialize(await res.Content.ReadAsStringAsync(), ShopJson.Default.ErrorAnswer);
        return answer!.Error;
    }

    // The attached picture cap reads the base64 length, as Go's DecodedLen does: a length whose
    // decoded size is at most 5 MB and 2 bytes passes, the next whole length does not.
    [Fact]
    public void TestAnAttachedPictureStopsAtItsCap()
    {
        const int largest = 6990508; // 6990508 / 4 * 3 = 5242881 <= 5242882
        Assert.True(Pictures.ValidPicture("data:image/png;base64," + new string('A', largest)), "the largest picture was refused");
        Assert.False(Pictures.ValidPicture("data:image/png;base64," + new string('A', largest + 4)), "a picture over the cap passed");
    }

    // A download stops at 5 MB: a picture of exactly 5 MB is taken, one byte more is refused.
    [Fact]
    public async Task TestADownloadStopsAtItsCap()
    {
        Assert.StartsWith("data:image/png;base64,", await Download(Pictures.MaxImageBytes), StringComparison.Ordinal);
        var e = await Assert.ThrowsAsync<InvalidDataException>(() => Download(Pictures.MaxImageBytes + 1));
        Assert.Equal("the picture is over 5 MB", e.Message);
    }

    private static async Task<string> Download(int size)
    {
        var png = new byte[size];
        ReadOnlySpan<byte> magic = [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A];
        magic.CopyTo(png);
        using var client = new HttpClient(new Answer(png));
        return await Pictures.FetchPublicPictureAsync(client, "https://pics.test/a.png", CancellationToken.None);
    }

    /// <summary>A handler that answers every request with the same picture, and reaches no network.</summary>
    private sealed class Answer(byte[] body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body) });
    }

    // A download follows three redirects and not a fourth. The download's own handler is used, with
    // its connection pointed at a local server that redirects n times.
    [Fact]
    public async Task TestADownloadFollowsThreeRedirects()
    {
        using var cert = SelfSigned();
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseKestrelHttpsConfiguration();
        builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, 0, l => l.UseHttps(cert)));
        await using var app = builder.Build();
        var hits = 0;
        var png = Convert.FromBase64String(TinyPng["data:image/png;base64,".Length..]);
        app.MapGet("/r/{n:int}/a.png", (int n) =>
        {
            Interlocked.Increment(ref hits);
            return n > 0 ? Results.Redirect($"/r/{n - 1}/a.png") : Results.Bytes(png, "image/png");
        });
        await app.StartAsync();
        var port = new Uri(app.Urls.First()).Port;

        using var handler = Pictures.NewHandler();
        handler.ConnectCallback = async (_, ct) =>
        {
            var socket = new Socket(SocketType.Stream, ProtocolType.Tcp);
            await socket.ConnectAsync(new IPEndPoint(IPAddress.Loopback, port), ct);
            return new NetworkStream(socket, ownsSocket: true);
        };
        handler.SslOptions.RemoteCertificateValidationCallback = (_, _, _, _) => true;
        using var client = new HttpClient(handler);

        Assert.Equal(TinyPng, await Pictures.FetchPublicPictureAsync(client, "https://pics.test/r/3/a.png", CancellationToken.None));
        Assert.Equal(4, hits);

        hits = 0;
        var e = await Assert.ThrowsAsync<HttpRequestException>(() => Pictures.FetchPublicPictureAsync(client, "https://pics.test/r/4/a.png", CancellationToken.None));
        Assert.StartsWith("the link answered 302", e.Message, StringComparison.Ordinal);
        Assert.Equal(4, hits);
        await app.StopAsync();
    }

    /// <summary>A certificate for the local server, made for this test alone.</summary>
    private static X509Certificate2 SelfSigned()
    {
        using var rsa = RSA.Create(2048);
        var req = new CertificateRequest("CN=pics.test", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var made = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddHours(1));
        // On Windows, TLS cannot be served with the key of a certificate made in memory; a PFX round trip stores it.
        return X509CertificateLoader.LoadPkcs12(made.Export(X509ContentType.Pfx), null);
    }
}
