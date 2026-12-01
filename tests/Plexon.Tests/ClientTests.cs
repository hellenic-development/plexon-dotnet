using System.Net;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Plexon.Tests.Fake;
using static Plexon.Tests.ErrorTests;

namespace Plexon.Tests;

public class ClientTests
{
    // The balance half of Go's TestVoicesAndBalance.
    [Fact]
    public async Task VoicesAndBalance_Balance()
    {
        using var fs = new FakeServer();
        fs.On("GET /api/v1/balance",
            FakeServer.Json(200, """
                {"plan": "payg", "purchased": {"credits": -2, "usd": -0.02, "uc": -2000000},
                 "pool": {"credits": 19996, "usd": 199.96, "uc": 19996127520}, "available": {"credits": 19996, "usd": 199.96, "uc": 19996127520},
                 "hd_voice": true, "unmetered": true}
                """, "X-Plexon-Marketplaces: "),
            FakeServer.Error(404, "account_not_found", "Nobody has used this handle."));
        using var c = fs.NewClient(CompanyKey);
        var acct = c.Account("cust-4821");

        var bal = await acct.GetBalanceAsync();
        Assert.Equal("cust-4821", fs.Last().Header("X-Plexon-Handle"));
        Assert.Equal("payg", bal.Plan);
        Assert.Equal(-2, bal.Purchased.Credits);
        Assert.Equal(19996127520, bal.Pool.Microcredits);
        Assert.Equal(199.96m, bal.Available.Usd);
        Assert.True(bal.HdVoice);
        Assert.True(bal.Unmetered);
        // An empty header must read as an empty list.
        Assert.NotNull(bal.Marketplaces);
        Assert.Empty(bal.Marketplaces);

        var e = await Assert.ThrowsAsync<PlexonException>(() => acct.GetBalanceAsync());
        Assert.Equal(ErrorKey.AccountNotFound, e.Key);
        Assert.Equal(404, e.Status);
    }

    [Fact]
    public async Task MarketplacesHeaderSplitsEveryLineAndList()
    {
        using var fs = new FakeServer();
        fs.On("GET /api/v1/balance",
            FakeServer.Json(200, "{}"),
            FakeServer.Json(200, "{}", "X-Plexon-Marketplaces: alpha, beta ,", "X-Plexon-Marketplaces: gamma"),
            FakeServer.Json(200, "{}", "X-Plexon-Marketplaces: , ,"));
        using var c = fs.NewClient(CompanyKey);

        Assert.Null((await c.Account("a").GetBalanceAsync()).Marketplaces);
        Assert.Equal(["alpha", "beta", "gamma"], (await c.Account("a").GetBalanceAsync()).Marketplaces!);
        var none = (await c.Account("a").GetBalanceAsync()).Marketplaces;
        Assert.NotNull(none);
        Assert.Empty(none);
    }

    // Go's TestMistakesAreRefusedBeforeARequest, the parts this library has.
    [Fact]
    public void MistakesAreRefusedBeforeARequest()
    {
        using var fs = new FakeServer();
        using var company = fs.NewClient(CompanyKey);
        using var user = fs.NewClient(ErrorTests.UserKey);

        var bad = Assert.Throws<PlexonInvalidHandleException>(() => company.Account("has space"));
        Assert.Equal("handle", bad.ParamName);
        Assert.Throws<PlexonInvalidHandleException>(() => company.Account(new string('a', 129)));
        Assert.Throws<PlexonInvalidHandleException>(() => company.Account(""));
        var broken = Assert.Throws<PlexonInvalidHandleException>(() => company.Account("a\r\nb"));
        Assert.DoesNotContain('\n', broken.Message);
        Assert.DoesNotContain('\r', broken.Message);
        // The line breaks outside ASCII are replaced too.
        var wide = Assert.Throws<PlexonInvalidHandleException>(() => company.Account("a" + (char)0x2028 + "b" + (char)0x2029 + "c" + (char)0x85 + "d"));
        Assert.Contains("\"a?b?c?d\"", wide.Message, StringComparison.Ordinal);
        var badCustomer = Assert.Throws<PlexonInvalidHandleException>(() => company.Account("a", new AccountOptions { Customer = "é" }));
        Assert.Equal("options", badCustomer.ParamName);
        Assert.Throws<PlexonWrongKeyException>(() => company.Self());
        Assert.Throws<PlexonWrongKeyException>(() => user.Account("a"));
        // The wrong kind of key is reported before the handle.
        Assert.Throws<PlexonWrongKeyException>(() => user.Account("has space"));
        Assert.Empty(fs.Requests);
    }

    [Theory]
    [InlineData("a", true)]
    [InlineData("cust-4821", true)]
    [InlineData("order+77", true)]
    [InlineData("A.b_c-d:e@f+g", true)]
    [InlineData("", false)]
    [InlineData("has space", false)]
    [InlineData("é", false)]
    [InlineData("a/b", false)]
    public void IsValidHandle(string handle, bool want) => Assert.Equal(want, PlexonClient.IsValidHandle(handle));

    [Fact]
    public void IsValidHandleCountsTo128()
    {
        Assert.True(PlexonClient.IsValidHandle(new string('a', 128)));
        Assert.False(PlexonClient.IsValidHandle(new string('a', 129)));
        Assert.False(PlexonClient.IsValidHandle(null!));
    }

    // Go's TestUserKeySendsNoAccountHeaders, through a plain route.
    [Fact]
    public async Task UserKeySendsNoAccountHeaders()
    {
        using var fs = new FakeServer();
        fs.On("GET /api/v1/balance", FakeServer.Json(200, "{}"));
        using var c = fs.NewClient(ErrorTests.UserKey);
        await c.Self().GetBalanceAsync();

        var req = fs.Last();
        Assert.Equal("plexon-dotnet/" + PlexonClient.Version, req.Header("User-Agent"));
        Assert.NotEqual("", PlexonClient.Version);
        Assert.Null(req.Header("X-Plexon-Handle"));
        Assert.Null(req.Header("X-Plexon-Group"));
        Assert.Null(req.Header("X-Plexon-Customer"));
        Assert.Equal("Bearer " + ErrorTests.UserKey, req.Header("Authorization"));
        Assert.Equal("application/json", req.Header("Accept"));
        Assert.Equal("", c.Self().Handle);
    }

    [Fact]
    public async Task AccountSendsItsThreeHeaders()
    {
        using var fs = new FakeServer();
        fs.On("GET /api/v1/balance", FakeServer.Json(200, "{}"));
        using var c = fs.NewClient(" " + CompanyKey + " ", new PlexonClientOptions { UserAgent = " acme-shop/2.1 " });

        await c.Account("cust-4821", new AccountOptions { Group = "staff", Customer = "order+77" }).GetBalanceAsync();
        var req = fs.Last();
        Assert.Equal("Bearer " + CompanyKey, req.Header("Authorization"));
        Assert.Equal("cust-4821", req.Header("X-Plexon-Handle"));
        Assert.Equal("staff", req.Header("X-Plexon-Group"));
        Assert.Equal("order+77", req.Header("X-Plexon-Customer"));
        Assert.Equal("acme-shop/2.1 plexon-dotnet/" + PlexonClient.Version, req.Header("User-Agent"));
        Assert.Equal("GET", req.Method);
        Assert.Empty(req.Body);

        // Empty optional values send no header.
        await c.Account("a", new AccountOptions { Group = "", Customer = "" }).GetBalanceAsync();
        Assert.Null(fs.Last().Header("X-Plexon-Group"));
        Assert.Null(fs.Last().Header("X-Plexon-Customer"));
    }

    [Fact]
    public async Task AnEmptyKeyFailsTheFirstCall()
    {
        using var fs = new FakeServer();
        using var c = fs.NewClient("  ");
        var acct = c.Account("a");
        var e = await Assert.ThrowsAsync<InvalidOperationException>(() => acct.GetBalanceAsync());
        Assert.IsNotType<PlexonWrongKeyException>(e);
        Assert.Empty(fs.Requests);
    }

    [Fact]
    public async Task BaseUrlIsTrimmed()
    {
        using var fs = new FakeServer();
        fs.On("GET /api/v1/balance", FakeServer.Json(200, "{}"));
        using var c = new PlexonClient(CompanyKey, new PlexonClientOptions { BaseUrl = "  http://plexon.fake/base/  ", HttpMessageHandler = fs.Handler });
        Assert.Equal("http://plexon.fake/base", c.BaseUrl);
        fs.On("GET /base/api/v1/balance", FakeServer.Json(200, "{}"));
        await c.Account("a").GetBalanceAsync();
        Assert.Equal("http://plexon.fake/base/api/v1/balance", fs.Last().Uri.ToString());

        using var d = new PlexonClient(CompanyKey, new PlexonClientOptions { BaseUrl = "  ", HttpMessageHandler = fs.Handler });
        Assert.Equal(PlexonClient.DefaultBaseUrl, d.BaseUrl);
        Assert.Equal("https://server.plexon.ai", PlexonClient.DefaultBaseUrl);
        Assert.Equal(TimeSpan.FromSeconds(45), PlexonClient.DefaultIdleTimeout);
    }

    [Fact]
    public async Task AnInjectedHttpClientIsLeftAsItWas()
    {
        using var fs = new FakeServer();
        fs.On("GET /api/v1/balance", FakeServer.Json(200, "{}"));
        using var hc = new HttpClient(fs.Handler, disposeHandler: false) { BaseAddress = new Uri("http://elsewhere.example/") };
        hc.DefaultRequestHeaders.Add("X-Mine", "1");
        using (var c = new PlexonClient(CompanyKey, new PlexonClientOptions { BaseUrl = FakeServer.BaseUrl, HttpClient = hc }))
        {
            Assert.Equal(Timeout.InfiniteTimeSpan, hc.Timeout);
            await c.Account("a").GetBalanceAsync();
            // The call set its headers on the request, never on the client.
            Assert.Equal(new Uri("http://elsewhere.example/"), hc.BaseAddress);
            Assert.Equal(["X-Mine"], hc.DefaultRequestHeaders.Select(h => h.Key));
            Assert.Equal(["1"], hc.DefaultRequestHeaders.GetValues("X-Mine"));
            Assert.Null(hc.DefaultRequestHeaders.Authorization);
            Assert.Equal("Bearer " + CompanyKey, fs.Last().Header("Authorization"));
            Assert.Equal("1", fs.Last().Header("X-Mine"));
        }
        Assert.Equal(new Uri("http://elsewhere.example/"), hc.BaseAddress);
        Assert.Equal("http://plexon.fake/api/v1/balance", fs.Last().Uri.ToString());
        // Disposing the PlexonClient left the injected client usable.
        var resp = await hc.GetAsync(FakeServer.BaseUrl + "/api/v1/balance");
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
    }

    [Fact]
    public async Task AnInjectedHttpClientAlreadyUsedWithATimeoutIsRefused()
    {
        using var fs = new FakeServer();
        fs.On("GET /x", FakeServer.Json(200, "{}"));
        using var hc = new HttpClient(fs.Handler, disposeHandler: false) { Timeout = TimeSpan.FromSeconds(100) };
        await hc.GetAsync(FakeServer.BaseUrl + "/x");
        var e = Assert.Throws<ArgumentException>(() => new PlexonClient(CompanyKey, new PlexonClientOptions { HttpClient = hc }));
        Assert.Contains("Timeout", e.Message, StringComparison.Ordinal);

        // A used client whose timeout is already infinite is fine.
        using var ok = new HttpClient(fs.Handler, disposeHandler: false) { Timeout = Timeout.InfiniteTimeSpan };
        await ok.GetAsync(FakeServer.BaseUrl + "/x");
        using var c = new PlexonClient(CompanyKey, new PlexonClientOptions { HttpClient = ok });
    }

    [Fact]
    public void AnHttpClientAndAHandlerTogetherAreRefused()
    {
        using var fs = new FakeServer();
        using var hc = new HttpClient(fs.Handler, disposeHandler: false);
        Assert.Throws<ArgumentException>(() => new PlexonClient(CompanyKey, new PlexonClientOptions { HttpClient = hc, HttpMessageHandler = fs.Handler }));
    }

    [Fact]
    public void ALibraryMadeHttpClientHasNoTimeout()
    {
        using var c = new PlexonClient(CompanyKey);
        Assert.Equal(Timeout.InfiniteTimeSpan, c.Http.Timeout);
        using var fs = new FakeServer();
        using var d = fs.NewClient(CompanyKey);
        Assert.Equal(Timeout.InfiniteTimeSpan, d.Http.Timeout);
    }

    [Fact]
    public async Task APlainAnswerOverTheCapIsRefused()
    {
        using var fs = new FakeServer();
        fs.On("GET /api/v1/balance", FakeServer.Json(200, """{"plan":"payg","hd_voice":false}"""));
        using var c = fs.NewClient(CompanyKey);
        Assert.Equal(256L << 20, PlexonClient.MaxJsonBody);
        c.MaxJsonBodyForTests = 10;
        await Assert.ThrowsAsync<InvalidDataException>(() => c.Account("a").GetBalanceAsync());
    }

    [Fact]
    public async Task APlainAnswerThatIsNotJsonFailsToDecode()
    {
        using var fs = new FakeServer();
        fs.On("GET /api/v1/balance", FakeServer.Text(200, "hello"));
        using var c = fs.NewClient(CompanyKey);
        var e = await Assert.ThrowsAsync<System.Text.Json.JsonException>(() => c.Account("a").GetBalanceAsync());
        Assert.StartsWith("plexon: decode /api/v1/balance", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ACancelledCallIsACancellation()
    {
        using var fs = new FakeServer();
        fs.On("GET /api/v1/balance", FakeServer.Json(200, "{}"));
        using var c = fs.NewClient(CompanyKey);
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => c.Account("a").GetBalanceAsync(cts.Token));
    }

    private const string Injection = "\r\nX-Plexon-Handle: victim";

    // A line break in a header value would put a header of the caller's choosing on the wire.
    [Fact]
    public void AGroupALineBreakOrANonAsciiCharacterIsRefused()
    {
        using var fs = new FakeServer();
        using var c = fs.NewClient(CompanyKey);
        foreach (var group in new[] { "staff" + Injection, "staff\n", "ομάδα", "a\u007F" })
        {
            var e = Assert.Throws<ArgumentException>(() => c.Account("a", new AccountOptions { Group = group }));
            Assert.Contains("X-Plexon-Group", e.Message, StringComparison.Ordinal);
            Assert.Equal("options", e.ParamName);
        }
        Assert.Empty(fs.Requests);
    }

    [Fact]
    public void AUserAgentWithALineBreakIsRefused()
    {
        using var fs = new FakeServer();
        var e = Assert.Throws<ArgumentException>(() => fs.NewClient(CompanyKey, new PlexonClientOptions { UserAgent = "acme" + Injection }));
        Assert.Contains("User-Agent", e.Message, StringComparison.Ordinal);
        Assert.Empty(fs.Requests);
    }

    // The central check: the key is a header value too, and its value is never repeated.
    [Fact]
    public async Task AKeyWithALineBreakIsRefusedBeforeARequest()
    {
        using var fs = new FakeServer();
        using var c = fs.NewClient(CompanyKey + Injection);
        var e = await Assert.ThrowsAsync<ArgumentException>(() => c.Account("a").GetBalanceAsync());
        Assert.Contains("Authorization", e.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(CompanyKey, e.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("victim", e.Message, StringComparison.Ordinal);
        Assert.Empty(fs.Requests);
    }

    [Fact]
    public async Task EveryHeaderIsCheckedBeforeARequest()
    {
        using var fs = new FakeServer();
        fs.On("GET /api/v1/balance", FakeServer.Json(200, "{}"));
        using var c = fs.NewClient(CompanyKey);
        foreach (var value in new[] { "a\r\nb", "a\nb", "a\tb", "a\u0000", "a\u007F", "aé" })
        {
            var bad = new PlexonRequest(HttpMethod.Get, "/api/v1/balance");
            bad.Headers["X-Plexon-Handle"] = value;
            var e = await Assert.ThrowsAsync<ArgumentException>(() => c.SendAsync(bad, CancellationToken.None));
            Assert.Contains("X-Plexon-Handle", e.Message, StringComparison.Ordinal);
        }
        // A header a request cannot carry: TryAddWithoutValidation answers false.
        var refused = new PlexonRequest(HttpMethod.Get, "/api/v1/balance");
        refused.Headers["Content-Type"] = "application/json";
        var r = await Assert.ThrowsAsync<ArgumentException>(() => c.SendAsync(refused, CancellationToken.None));
        Assert.Contains("Content-Type", r.Message, StringComparison.Ordinal);
        Assert.Empty(fs.Requests);

        // Printable ASCII with spaces goes through.
        var ok = new PlexonRequest(HttpMethod.Get, "/api/v1/balance");
        ok.Headers["X-Plexon-Group"] = "a b~!";
        using (await c.SendAsync(ok, CancellationToken.None))
        {
        }
        Assert.Equal("a b~!", fs.Last().Header("X-Plexon-Group"));
    }

    // A 307 on a paid POST would be sent again, body and all; and the key is dropped on a redirect.
    [Fact]
    public void ALibraryMadeHttpClientFollowsNoRedirect()
    {
        using var c = new PlexonClient(CompanyKey);
        Assert.NotNull(c.OwnHandler);
        Assert.False(c.OwnHandler.AllowAutoRedirect);
    }

    [Fact]
    public void AnIdleTimeoutATimerCannotTakeIsRefused()
    {
        var max = TimeSpan.FromMilliseconds(uint.MaxValue - 1);
        using var fs = new FakeServer();
        using (var ok = fs.NewClient(CompanyKey, new PlexonClientOptions { IdleTimeout = max }))
        {
            Assert.Equal(max, ok.IdleTimeout);
        }
        Assert.Throws<ArgumentOutOfRangeException>(() => fs.NewClient(CompanyKey, new PlexonClientOptions { IdleTimeout = max + TimeSpan.FromMilliseconds(1) }));
        Assert.Throws<ArgumentOutOfRangeException>(() => fs.NewClient(CompanyKey, new PlexonClientOptions { IdleTimeout = TimeSpan.MaxValue }));
        // Zero or less still turns the check off.
        using var off = fs.NewClient(CompanyKey, new PlexonClientOptions { IdleTimeout = TimeSpan.MinValue });
    }

    [Theory]
    [InlineData("not a url")]
    [InlineData("plexon.fake")]
    [InlineData("ftp://plexon.fake")]
    [InlineData("file:///c:/plexon")]
    [InlineData("/api")]
    public void ABaseUrlThatIsNotAnHttpAddressIsRefused(string url)
    {
        var e = Assert.Throws<ArgumentException>(() => new PlexonClient(CompanyKey, new PlexonClientOptions { BaseUrl = url }));
        Assert.Equal("options", e.ParamName);
    }

    [Fact]
    public void BalanceIsARecord()
    {
        const string body = """{"plan":"payg","purchased":{"credits":1,"usd":0.01,"uc":1000000},"hd_voice":true}""";
        var a = System.Text.Json.JsonSerializer.Deserialize(body, PlexonJsonContext.Default.Balance)!;
        var b = System.Text.Json.JsonSerializer.Deserialize(body, PlexonJsonContext.Default.Balance)!;
        Assert.Equal(a, b);
        Assert.NotEqual(a, b with { Plan = "other" });
    }

    // Go's TestVersionComesFromTheBuild.
    [Theory]
    [InlineData("0.1.0+3f2a9c1d", "0.1.0")]
    [InlineData("0.2.0-beta.1", "0.2.0-beta.1")]
    [InlineData("", "dev")]
    [InlineData(null, "dev")]
    [InlineData("+abc", "dev")]
    public void VersionComesFromTheBuild(string? informational, string want) =>
        Assert.Equal(want, PlexonClient.VersionFrom(informational));

    [Fact]
    public void VersionIsThePackageVersion() => Assert.Equal("0.0.1", PlexonClient.Version);

    // The README's registration with IHttpClientFactory, run once: the client it registers carries
    // the configured key and sends through the named client. The test only puts the fake under it.
    [Fact]
    public async Task ReadmeHttpClientSampleRuns()
    {
        using var fs = new FakeServer();
        fs.On("GET /auth/company/payg", FakeServer.Json(200, MoneyTests.CompanyJson));
        var config = new ConfigurationBuilder().AddInMemoryCollection([new("Plexon:CompanyKey", CompanyKey)]).Build();
        var builder = new SampleBuilder(config);
        ReadmeSamples.NamedHttpClient(builder);
        builder.Services.AddHttpClient("plexon").ConfigurePrimaryHttpMessageHandler(() => fs.Handler);

        using var sp = builder.Services.BuildServiceProvider();
        var client = sp.GetRequiredService<PlexonClient>();
        Assert.Same(client, sp.GetRequiredService<PlexonClient>());
        var co = await client.GetCompanyAsync();
        Assert.Equal(230000, co.Balance.Credits);
        Assert.Equal("Bearer " + CompanyKey, fs.Last().Header("Authorization"));
    }
}
