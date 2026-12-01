using System.Globalization;
using System.Text;
using Plexon.Tests.Fake;
using static Plexon.Tests.ErrorTests;

namespace Plexon.Tests;

public class MoneyTests
{
    internal const string CompanyJson = """
        {"company_id": "00000000-0000-4000-8000-00000000c0de", "enabled": true,
         "balance": {"credits": 230000, "usd": 2300, "uc": 230000000000},
         "pool": {"credits": 19999, "usd": 199.99, "uc": 19999574720},
         "start": {"credits": 0, "usd": 0, "uc": 0}, "users": 1, "credits_per_usd": 100}
        """;

    // Go's TestCompanyAndSettings.
    [Fact]
    public async Task CompanyAndSettings()
    {
        using var fs = new FakeServer();
        fs.On("GET /auth/company/payg", FakeServer.Json(200, CompanyJson));
        fs.On("PUT /auth/company/payg/settings", FakeServer.Json(200, CompanyJson));
        using var c = fs.NewClient(CompanyKey);

        var co = await c.GetCompanyAsync();
        Assert.Equal("00000000-0000-4000-8000-00000000c0de", co.CompanyId);
        Assert.Equal(230000, co.Balance.Credits);
        Assert.Equal(19999574720, co.Pool.Microcredits);
        Assert.True(co.Enabled);
        Assert.Equal(1, co.Users);
        Assert.Equal(0, co.Start!.Credits);
        Assert.Equal(100, co.CreditsPerUsd);
        Assert.Null(co.AutoTopUp);
        Assert.Null(fs.Last().Header("X-Plexon-Handle"));
        Assert.Empty(fs.Last().Body);

        await c.SetStartAmountAsync(Usd.Dollars(10));
        Assert.Equal("PUT", fs.Last().Method);
        Assert.Equal("""{"start_usd":10.00}""", fs.Last().BodyText);
        Assert.Equal("application/json", fs.Last().Header("Content-Type"));
    }

    // Go's TestCompanyReadsTheAutoTopUpRule.
    [Fact]
    public async Task CompanyReadsTheAutoTopUpRule()
    {
        using var fs = new FakeServer();
        fs.On("GET /auth/company/payg", FakeServer.Json(200, """
            {"company_id":"c","balance":{"credits":1,"usd":0.01,"uc":1000000},"pool":{"credits":0,"usd":0,"uc":0},"credits_per_usd":100,
             "auto_topup":{"enabled":true,"threshold_usd":20,"amount_usd":100,"monthly_cap_usd":500,"charged_this_month_usd":100,"card":null,"paused":"card_declined","paused_at":"2026-11-28T10:00:00Z","cap_reached":false,"pending":false}}
            """));
        using var c = fs.NewClient(CompanyKey);
        var co = await c.GetCompanyAsync();

        // The reduced shape: no enabled, start or users.
        Assert.Null(co.Enabled);
        Assert.Null(co.Start);
        Assert.Null(co.Users);
        var a = co.AutoTopUp;
        Assert.NotNull(a);
        Assert.True(a.Enabled);
        Assert.Null(a.Card);
        Assert.Equal("card_declined", a.Paused);
        Assert.Equal(new DateTimeOffset(2026, 11, 28, 10, 0, 0, TimeSpan.Zero), a.PausedAt);
        Assert.Equal(100, a.AmountUsd);
        Assert.Equal(20, a.ThresholdUsd);
        Assert.Equal(500, a.MonthlyCapUsd);
        Assert.Equal(100, a.ChargedThisMonthUsd);
    }

    [Fact]
    public async Task CompanyReadsTheSavedCard()
    {
        using var fs = new FakeServer();
        fs.On("GET /auth/company/payg", FakeServer.Json(200, """
            {"company_id":"c","balance":{"credits":0,"usd":0,"uc":0},"pool":{"credits":0,"usd":0,"uc":0},"credits_per_usd":100,
             "auto_topup":{"enabled":true,"threshold_usd":20,"amount_usd":100,"monthly_cap_usd":0,"charged_this_month_usd":0,"card":{"brand":"visa","last4":"4242","exp_month":12,"exp_year":2030},"paused":"","cap_reached":true,"pending":true}}
            """));
        using var c = fs.NewClient(CompanyKey);
        var a = (await c.GetCompanyAsync()).AutoTopUp!;
        Assert.Equal(new Card { Brand = "visa", Last4 = "4242", ExpMonth = 12, ExpYear = 2030 }, a.Card);
        Assert.Null(a.PausedAt);
        Assert.True(a.CapReached);
        Assert.True(a.Pending);
    }

    // Go's TestMovesSendTheIdempotencyKey.
    [Fact]
    public async Task MovesSendTheIdempotencyKey()
    {
        using var fs = new FakeServer();
        fs.On("POST /auth/company/payg/pool/topup",
            FakeServer.Json(200, CompanyJson),
            FakeServer.Json(200, """{"company_id":"c","balance":{"credits":1,"usd":0.01,"uc":1000000},"pool":{"credits":0,"usd":0,"uc":0},"credits_per_usd":100,"replayed":true}"""),
            FakeServer.Error(402, "company_balance_insufficient", "The reserve cannot cover the move."),
            FakeServer.Error(409, "idempotency_key_reused", "The key was used for a different move."));
        using var c = fs.NewClient(CompanyKey);

        var first = await c.TopUpPoolAsync(Usd.FromCents(2050), new MoveOptions { Note = "Opening pool", IdempotencyKey = "move-1" });
        Assert.False(first.Replayed);
        Assert.Equal(19999, first.Pool.Credits);
        var req = fs.Last();
        Assert.Equal("move-1", req.Header("Idempotency-Key"));
        Assert.Equal("""{"amount_usd":20.50,"note":"Opening pool"}""", req.BodyText);

        var second = await c.TopUpPoolAsync(Usd.FromCents(2050), new MoveOptions { IdempotencyKey = "move-1" });
        Assert.True(second.Replayed);
        Assert.Equal("""{"amount_usd":20.50}""", fs.Last().BodyText);

        var e = await Assert.ThrowsAsync<PlexonException>(() => c.TopUpPoolAsync(Usd.Dollars(1)));
        Assert.Equal(ErrorKey.CompanyBalanceInsufficient, e.Key);
        Assert.Null(fs.Last().Header("Idempotency-Key"));

        e = await Assert.ThrowsAsync<PlexonException>(() => c.TopUpPoolAsync(Usd.Dollars(2), new MoveOptions { IdempotencyKey = "move-1" }));
        Assert.Equal(ErrorKey.IdempotencyKeyReused, e.Key);
    }

    // Go's TestAccountTopUps.
    [Fact]
    public async Task AccountTopUps()
    {
        using var fs = new FakeServer();
        fs.On("POST /auth/company/payg/users/u-2/topup", FakeServer.Json(200, """{"user_id": "u-2", "balance": {"credits": 3499, "usd": 34.99, "uc": 3499952000}, "company": """ + CompanyJson + "}"));
        fs.On("POST /auth/company/payg/users/topup-all", FakeServer.Json(200, """{"users": 2, "total": {"credits": 1000, "usd": 10, "uc": 1000000000}, "company": """ + CompanyJson + """, "replayed": true}"""));
        using var c = fs.NewClient(CompanyKey);

        var one = await c.TopUpAccountAsync("u-2", Usd.Dollars(5), new MoveOptions { Note = "Monthly allowance", IdempotencyKey = "" });
        Assert.Equal("u-2", one.UserId);
        Assert.Equal(3499, one.Balance!.Credits);
        Assert.Equal(19999, one.Company.Pool.Credits);
        Assert.False(one.Replayed);
        Assert.Equal("""{"amount_usd":5.00,"note":"Monthly allowance"}""", fs.Last().BodyText);
        Assert.Null(fs.Last().Header("Idempotency-Key"));

        var all = await c.TopUpAllAsync(Usd.Dollars(5), new MoveOptions { Note = "", IdempotencyKey = "all-1" });
        Assert.Equal(2, all.Users);
        Assert.Equal(1000, all.Total.Credits);
        Assert.True(all.Replayed);
        Assert.Equal("""{"amount_usd":5.00}""", fs.Last().BodyText);
        Assert.Equal("all-1", fs.Last().Header("Idempotency-Key"));
    }

    [Fact]
    public async Task AnIdInAPathIsEscaped()
    {
        using var fs = new FakeServer();
        fs.On("POST /auth/company/payg/users/a%2Fb/topup", FakeServer.Json(200, """{"user_id":"a/b","company":""" + CompanyJson + "}"));
        using var c = fs.NewClient(CompanyKey);
        await c.TopUpAccountAsync("a/b", Usd.Dollars(1));
        Assert.Equal("/auth/company/payg/users/a%2Fb/topup", fs.Last().Uri.AbsolutePath);
    }

    private static Script LedgerPage(int from, int n)
    {
        var b = new StringBuilder("""{"entries":[""");
        for (var i = 0; i < n; i++)
        {
            if (i > 0)
            {
                b.Append(',');
            }
            b.Append(CultureInfo.InvariantCulture, $$"""{"id":{{from - i}},"kind":"to_pool","amount":{"credits":1,"usd":0.01,"uc":1000000},"actor":"key:k","created_at":"2026-11-28T10:00:00Z"}""");
        }
        return FakeServer.Json(200, b.Append("]}").ToString());
    }

    // Go's TestLedgerPagesByTheLastID.
    [Fact]
    public async Task LedgerPagesByTheLastID()
    {
        using var fs = new FakeServer();
        fs.On("GET /auth/company/payg/ledger", LedgerPage(1000, 200), LedgerPage(800, 200), LedgerPage(600, 7));
        using var c = fs.NewClient(CompanyKey);

        var ids = new List<long>();
        await foreach (var e in c.GetLedgerAsync())
        {
            ids.Add(e.Id);
        }
        Assert.Equal(407, ids.Count);
        Assert.Equal(1000, ids[0]);
        Assert.Equal(594, ids[406]);
        var reqs = fs.Requests;
        Assert.Equal(3, reqs.Count);
        Assert.Equal("limit=200", reqs[0].Query);
        Assert.Equal("before=801&limit=200", reqs[1].Query);
        Assert.Equal("before=601&limit=200", reqs[2].Query);
    }

    [Fact]
    public async Task LedgerPageReadsOneEntryWhole()
    {
        using var fs = new FakeServer();
        fs.On("GET /auth/company/payg/ledger",
            FakeServer.Json(200, """{"entries":[{"id":7,"kind":"to_all","amount":{"credits":1000,"usd":10,"uc":1000000000},"user_id":"","user_email":"","users":2,"note":"Monthly","actor":"stripe","paid_cents":1050,"created_at":"2026-11-28T10:00:00Z"}]}"""),
            FakeServer.Json(200, """{"entries":null}"""));
        using var c = fs.NewClient(CompanyKey);

        var page = await c.GetLedgerPageAsync();
        Assert.Equal("", fs.Last().Query);
        var e = Assert.Single(page);
        Assert.Equal(new LedgerEntry
        {
            Id = 7,
            Kind = "to_all",
            Amount = new Amount { Credits = 1000, Usd = 10, Microcredits = 1000000000 },
            Users = 2,
            Note = "Monthly",
            Actor = "stripe",
            PaidCents = 1050,
            CreatedAt = new DateTimeOffset(2026, 11, 28, 10, 0, 0, TimeSpan.Zero),
        }, e);

        Assert.Empty(await c.GetLedgerPageAsync(50, 3));
        Assert.Equal("before=3&limit=50", fs.Last().Query);
    }

    private static string UsageEntry(int id) =>
        $$"""{"id": {{id}}, "user_id": "u", "user_email": "", "amount": {"credits": 0, "usd": 0, "uc": 425280}, "task": "text", "customer": "order+77", "group_id": "", "created_at": "2026-11-28T10:00:00Z"}""";

    // Go's TestHistoryPagesByCursor.
    [Fact]
    public async Task HistoryPagesByCursor()
    {
        using var fs = new FakeServer();
        fs.On("GET /auth/company/payg/pool-usage",
            FakeServer.Json(200, """{"entries": [""" + UsageEntry(3) + "," + UsageEntry(2) + """], "next_cursor": "MTc2NA"}"""),
            FakeServer.Json(200, """{"entries": [""" + UsageEntry(1) + """], "next_cursor": ""}"""));
        using var c = fs.NewClient(CompanyKey);

        var from = new DateTimeOffset(2026, 11, 1, 2, 0, 0, TimeSpan.FromHours(2));
        var ids = new List<long>();
        await foreach (var e in c.GetPoolUsageAsync(new PoolUsageQuery { Limit = 2, From = from, Customer = "order+77" }))
        {
            Assert.Equal(425280, e.Amount.Microcredits);
            Assert.Equal("text", e.Task);
            Assert.Equal("order+77", e.Customer);
            ids.Add(e.Id);
        }
        Assert.Equal([3L, 2L, 1L], ids);
        var reqs = fs.Requests;
        Assert.Equal(2, reqs.Count);
        Assert.Equal("customer=order%2B77&from=2026-11-01T00%3A00%3A00Z&limit=2", reqs[0].Query);
        Assert.Equal("cursor=MTc2NA&customer=order%2B77&from=2026-11-01T00%3A00%3A00Z&limit=2", reqs[1].Query);
    }

    [Fact]
    public async Task HistoryWritesFractionsAndTheEnd()
    {
        using var fs = new FakeServer();
        fs.On("GET /auth/company/payg/pool-usage", FakeServer.Json(200, """{"entries": [], "next_cursor": ""}"""));
        using var c = fs.NewClient(CompanyKey);

        var from = new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero).AddTicks(1_234_500);
        var to = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
        var page = await c.GetPoolUsagePageAsync(new PoolUsageQuery { From = from, To = to, Cursor = "abc" });
        Assert.Empty(page.Items);
        Assert.Equal("", page.NextCursor);
        // As Go's RFC3339Nano: in UTC, with the fraction's trailing zeros dropped.
        Assert.Equal("cursor=abc&from=2026-11-01T00%3A00%3A00.12345Z&to=2026-12-01T00%3A00%3A00Z", fs.Last().Query);
    }

    // Go's TestHistoryStopsOnARepeatedCursor.
    [Fact]
    public async Task HistoryStopsOnARepeatedCursor()
    {
        using var fs = new FakeServer();
        // A third answer ends the list, so a walk without the guard would end quietly instead of throwing.
        fs.On("GET /auth/company/payg/pool-usage",
            FakeServer.Json(200, """{"entries": [], "next_cursor": "same"}"""),
            FakeServer.Json(200, """{"entries": [], "next_cursor": "same"}"""),
            FakeServer.Json(200, """{"entries": [], "next_cursor": ""}"""));
        using var c = fs.NewClient(CompanyKey);

        var n = 0;
        var e = await Assert.ThrowsAsync<InvalidDataException>(async () =>
        {
            await foreach (var _ in c.GetPoolUsageAsync())
            {
                Assert.True(++n <= 5, "the loop did not stop");
            }
        });
        Assert.Equal("plexon: the server answered the same cursor twice", e.Message);
        Assert.Equal(2, fs.Requests.Count);
        // With no limit the walk asks for pages of 500.
        Assert.Equal("limit=500", fs.Requests[0].Query);
        Assert.Equal("cursor=same&limit=500", fs.Requests[1].Query);
    }

    [Fact]
    public async Task ARepeatedCursorThrowsAfterItsRows()
    {
        using var fs = new FakeServer();
        fs.On("GET /auth/company/payg/pool-usage",
            FakeServer.Json(200, """{"entries": [""" + UsageEntry(2) + """], "next_cursor": "same"}"""),
            FakeServer.Json(200, """{"entries": [""" + UsageEntry(1) + """], "next_cursor": "same"}"""),
            FakeServer.Json(200, """{"entries": [], "next_cursor": ""}"""));
        using var c = fs.NewClient(CompanyKey);

        var ids = new List<long>();
        await Assert.ThrowsAsync<InvalidDataException>(async () =>
        {
            await foreach (var e in c.GetPoolUsageAsync())
            {
                ids.Add(e.Id);
            }
        });
        Assert.Equal([2L, 1L], ids);
    }

    private static string User(string h) =>
        $$$"""{"id": "id-{{{h}}}", "email": "", "firstname": "", "lastname": "", "handle": "{{{h}}}", "payg_since": null, "balance": {"credits": 0, "usd": 0, "uc": 0}}""";

    // Go's TestAccountsPageByOffset.
    [Fact]
    public async Task AccountsPageByOffset()
    {
        using var fs = new FakeServer();
        fs.On("GET /auth/company/payg/users",
            FakeServer.Json(200, """{"users": [""" + User("a") + "," + User("b") + """], "total": 3}"""),
            FakeServer.Json(200, """{"users": [""" + User("c") + """], "total": 3}"""),
            FakeServer.Json(200, """{"users": [""" + User("cust+1") + """], "total": 1}"""),
            FakeServer.Json(200, """{"users": [], "total": 0}"""));
        using var c = fs.NewClient(CompanyKey);

        var handles = new List<string>();
        await foreach (var u in c.GetAccountsAsync(new AccountsQuery { Limit = 2, Search = "x" }))
        {
            Assert.Null(u.PaygSince);
            Assert.NotNull(u.Balance);
            handles.Add(u.Handle);
        }
        Assert.Equal(["a", "b", "c"], handles);
        var reqs = fs.Requests;
        Assert.Equal("limit=2&search=x", reqs[0].Query);
        Assert.Equal("limit=2&offset=2&search=x", reqs[1].Query);

        var found = await c.FindAccountAsync("cust+1");
        Assert.Equal("id-cust+1", found.Id);
        // A plus sign must travel as %2B.
        Assert.Equal("handle=cust%2B1&limit=1", fs.Last().Query);

        var e = await Assert.ThrowsAsync<PlexonException>(() => c.FindAccountAsync("nobody"));
        Assert.Equal(ErrorKey.AccountNotFound, e.Key);
        Assert.Equal(404, e.Status);
        Assert.Equal("no account has the handle nobody", e.Message);

        var n = fs.Requests.Count;
        await Assert.ThrowsAsync<PlexonInvalidHandleException>(() => c.FindAccountAsync("has space"));
        Assert.Equal(n, fs.Requests.Count);
    }

    [Fact]
    public async Task AccountsPageAnswersTheTotal()
    {
        using var fs = new FakeServer();
        fs.On("GET /auth/company/payg/users", FakeServer.Json(200, """{"users": [""" + User("a") + """], "total": 9}"""));
        using var c = fs.NewClient(CompanyKey);

        var page = await c.GetAccountsPageAsync(new AccountsQuery { Offset = 4, Handle = "a" });
        Assert.Equal(9, page.Total);
        Assert.Equal("a", Assert.Single(page.Items).Handle);
        Assert.Equal("handle=a&offset=4", fs.Last().Query);
        await c.GetAccountsPageAsync();
        Assert.Equal("", fs.Last().Query);
    }

    // Go's TestCreateAccountAndKeys.
    [Fact]
    public async Task CreateAccountAndKeys()
    {
        using var fs = new FakeServer();
        fs.On("POST /auth/company/payg/users", FakeServer.Json(201, """
            {"user": {"id": "u-2", "email": "maria@example.com", "firstname": "Maria", "lastname": "Papadopoulou", "handle": "cust-5107", "payg_since": "2026-11-28T10:00:00Z"},
             "start": {"credits": 1000, "usd": 10, "uc": 1000000000},
             "access_key": {"id": "k-2", "prefix": "plx_u_Ab12Cd", "token": "plx_u_secret"}}
            """));
        fs.On("GET /auth/company/payg/users/u-2", FakeServer.Json(200, """
            {"user": {"id": "u-2", "email": "maria@example.com", "handle": "cust-5107", "payg_since": "2026-11-28T10:00:00Z"}, "balance": {"credits": 1000, "usd": 10, "uc": 1000000000},
             "ledger": [{"id": 90377, "kind": "debit", "amount": {"credits": 0, "usd": 0, "uc": 425280}, "pool": {"credits": 0, "usd": 0, "uc": 425280}, "task": "text", "note": "", "customer": "", "group_id": "", "created_at": "2026-11-28T10:00:00Z"}],
             "next_cursor": ""}
            """));
        fs.On("GET /auth/company/payg/users/u-2/keys", FakeServer.Json(200, """{"keys": [{"id": "k-2", "kind": "user", "name": "", "prefix": "plx_u_Ab12Cd", "created_at": "2026-11-28T10:00:00Z", "created_by": "key:k", "last_used_at": null, "revoked_at": "2026-11-28T11:00:00Z"}]}"""));
        fs.On("POST /auth/company/payg/users/u-2/keys", FakeServer.Json(201, """{"id": "k-3", "prefix": "plx_u_Xy98Zw", "token": "plx_u_other"}"""));
        fs.On("DELETE /auth/company/payg/users/u-2/keys/k-3", FakeServer.Text(204, ""));
        using var c = fs.NewClient(CompanyKey);

        var created = await c.CreateAccountAsync(new NewAccount { Email = "maria@example.com", Handle = "cust-5107", FirstName = "Maria", Start = Usd.Dollars(10), IssueKey = true });
        Assert.Equal("u-2", created.User.Id);
        Assert.Equal("Papadopoulou", created.User.LastName);
        Assert.Equal(1000, created.Start.Credits);
        Assert.Equal("plx_u_secret", created.AccessKey!.Token);
        Assert.NotNull(created.User.PaygSince);
        Assert.Equal("""{"email":"maria@example.com","handle":"cust-5107","firstname":"Maria","start_usd":10.00,"issue_key":true}""", fs.Last().BodyText);
        Assert.Null(fs.Last().Header("Idempotency-Key"));
        // The token is a secret: printing the answer leaves it out.
        Assert.DoesNotContain("plx_u_secret", created.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("plx_u_secret", created.AccessKey.ToString(), StringComparison.Ordinal);
        Assert.Contains("plx_u_Ab12Cd", created.AccessKey.ToString(), StringComparison.Ordinal);

        var kinds = new List<string>();
        await foreach (var m in c.GetAccountHistoryAsync("u-2"))
        {
            kinds.Add(m.Kind);
            Assert.Equal(425280, m.Pool.Microcredits);
        }
        Assert.Equal(["debit"], kinds);
        Assert.Equal("limit=500", fs.Last().Query);

        var detail = await c.GetAccountAsync("u-2");
        Assert.Equal("", fs.Last().Query);
        Assert.Equal(1000, detail.Balance.Credits);
        Assert.Equal(90377, Assert.Single(detail.Ledger).Id);
        Assert.Equal("", detail.NextCursor);

        var keys = await c.GetUserKeysAsync("u-2");
        var key0 = Assert.Single(keys);
        Assert.Null(key0.LastUsedAt);
        Assert.NotNull(key0.RevokedAt);
        Assert.Equal("key:k", key0.CreatedBy);

        var key = await c.CreateUserKeyAsync("u-2", "laptop");
        Assert.Equal("plx_u_other", key.Token);
        Assert.Equal("""{"name":"laptop"}""", fs.Last().BodyText);
        await c.CreateUserKeyAsync("u-2");
        Assert.Equal("{}", fs.Last().BodyText);

        await c.RevokeUserKeyAsync("u-2", "k-3");
        Assert.Equal("DELETE", fs.Last().Method);
    }

    [Fact]
    public async Task CreateAccountWritesOnlyWhatIsSet()
    {
        using var fs = new FakeServer();
        fs.On("POST /auth/company/payg/users", FakeServer.Json(201, """{"user":{"id":"u"},"start":{"credits":0,"usd":0,"uc":0}}"""));
        using var c = fs.NewClient(CompanyKey);

        var created = await c.CreateAccountAsync(new NewAccount { Email = "a@example.com" });
        Assert.Equal("""{"email":"a@example.com"}""", fs.Last().BodyText);
        Assert.Null(created.AccessKey);

        await c.CreateAccountAsync(new NewAccount { Email = "b@example.com", LastName = "B", GroupId = "g-1", Start = Usd.FromCents(0) });
        Assert.Equal("""{"email":"b@example.com","lastname":"B","group_id":"g-1","start_usd":0.00}""", fs.Last().BodyText);
    }

    [Fact]
    public async Task AnEmptyAccountIdIsRefused()
    {
        using var fs = new FakeServer();
        using var c = fs.NewClient(CompanyKey);
        await Assert.ThrowsAsync<ArgumentException>(() => c.GetAccountAsync(""));
        Assert.Throws<ArgumentException>(() => c.GetAccountHistoryAsync(""));
        Assert.Empty(fs.Requests);
    }

    // Go's TestOwnLedgerWithAUserKey.
    [Fact]
    public async Task OwnLedgerWithAUserKey()
    {
        using var fs = new FakeServer();
        fs.On("GET /auth/billing/payg/ledger", FakeServer.Json(200, """{"ledger": [{"id": 90433, "kind": "company", "amount": {"credits": 500, "usd": 5, "uc": 500000000}, "pool": {"credits": 0, "usd": 0, "uc": 0}, "task": "", "note": "Company top-up: Monthly allowance", "customer": "", "group_id": "", "created_at": "2026-11-28T10:00:00Z"}], "next_cursor": ""}"""));
        using var c = fs.NewClient(ErrorTests.UserKey);

        var page = await c.Self().GetHistoryPageAsync(new HistoryQuery { Limit = 10 });
        Assert.Equal("", page.NextCursor);
        var row = Assert.Single(page.Items);
        Assert.Equal("company", row.Kind);
        Assert.Equal(500, row.Amount.Credits);
        Assert.Equal("Company top-up: Monthly allowance", row.Note);
        Assert.Equal("limit=10", fs.Last().Query);
        Assert.Null(fs.Last().Header("X-Plexon-Handle"));

        var all = new List<long>();
        await foreach (var m in c.Self().GetHistoryAsync())
        {
            all.Add(m.Id);
        }
        Assert.Equal([90433L], all);
    }

    [Fact]
    public async Task OwnHistoryNeedsAUserKey()
    {
        using var fs = new FakeServer();
        using var c = fs.NewClient(CompanyKey);
        var acct = c.Account("cust-1");
        var e = await Assert.ThrowsAsync<PlexonWrongKeyException>(() => acct.GetHistoryPageAsync());
        Assert.Contains("an account's own history needs its user key", e.Message, StringComparison.Ordinal);
        Assert.Throws<PlexonWrongKeyException>(() => acct.GetHistoryAsync());
        Assert.Empty(fs.Requests);
    }

    [Fact]
    public async Task CompanyCallsNeedACompanyKey()
    {
        using var fs = new FakeServer();
        using var c = fs.NewClient(ErrorTests.UserKey);
        Func<Task>[] calls =
        [
            () => c.GetCompanyAsync(),
            () => c.SetStartAmountAsync(Usd.Dollars(1)),
            () => c.TopUpPoolAsync(Usd.Dollars(1)),
            () => c.TopUpAccountAsync("u", Usd.Dollars(1)),
            () => c.TopUpAllAsync(Usd.Dollars(1)),
            () => c.GetLedgerPageAsync(),
            () => c.GetPoolUsagePageAsync(),
            () => c.CreateAccountAsync(new NewAccount { Email = "a@example.com" }),
            () => c.GetAccountsPageAsync(),
            () => c.FindAccountAsync("a"),
            () => c.GetAccountAsync("u"),
            () => c.GetUserKeysAsync("u"),
            () => c.CreateUserKeyAsync("u"),
            () => c.RevokeUserKeyAsync("u", "k"),
        ];
        foreach (var call in calls)
        {
            var e = await Assert.ThrowsAsync<PlexonWrongKeyException>(call);
            Assert.Contains("the company routes need a company key", e.Message, StringComparison.Ordinal);
        }
        Assert.Throws<PlexonWrongKeyException>(() => c.GetLedgerAsync());
        Assert.Throws<PlexonWrongKeyException>(() => c.GetPoolUsageAsync());
        Assert.Throws<PlexonWrongKeyException>(() => c.GetAccountsAsync());
        Assert.Throws<PlexonWrongKeyException>(() => c.GetAccountHistoryAsync("u"));
        Assert.Empty(fs.Requests);
    }

    // Only the three money moves ever send Idempotency-Key, and only when one was given.
    [Fact]
    public async Task OnlyTheMovesSendAnIdempotencyKey()
    {
        using var fs = new FakeServer();
        fs.On("GET /auth/company/payg", FakeServer.Json(200, CompanyJson));
        fs.On("PUT /auth/company/payg/settings", FakeServer.Json(200, CompanyJson));
        fs.On("POST /auth/company/payg/pool/topup", FakeServer.Json(200, CompanyJson));
        fs.On("POST /auth/company/payg/users/u/topup", FakeServer.Json(200, """{"user_id":"u","company":""" + CompanyJson + "}"));
        fs.On("POST /auth/company/payg/users/topup-all", FakeServer.Json(200, """{"users":0,"total":{"credits":0,"usd":0,"uc":0},"company":""" + CompanyJson + "}"));
        fs.On("GET /auth/company/payg/ledger", FakeServer.Json(200, """{"entries":[]}"""));
        fs.On("GET /auth/company/payg/pool-usage", FakeServer.Json(200, """{"entries":[],"next_cursor":""}"""));
        fs.On("POST /auth/company/payg/users", FakeServer.Json(201, """{"user":{"id":"u"},"start":{"credits":0,"usd":0,"uc":0}}"""));
        fs.On("GET /auth/company/payg/users", FakeServer.Json(200, """{"users":[""" + User("a") + """],"total":1}"""));
        fs.On("GET /auth/company/payg/users/u", FakeServer.Json(200, """{"user":{"id":"u"},"balance":{"credits":0,"usd":0,"uc":0},"ledger":[],"next_cursor":""}"""));
        fs.On("GET /auth/company/payg/users/u/keys", FakeServer.Json(200, """{"keys":[]}"""));
        fs.On("POST /auth/company/payg/users/u/keys", FakeServer.Json(201, """{"id":"k","prefix":"p","token":"t"}"""));
        fs.On("DELETE /auth/company/payg/users/u/keys/k", FakeServer.Text(204, ""));
        fs.On("GET /auth/company/payg/desktop", FakeServer.Json(200, DesktopTests.DesktopSavedJson));
        fs.On("PUT /auth/company/payg/desktop", FakeServer.Json(200, DesktopTests.DesktopSavedJson));
        fs.On("PUT /auth/company/payg/desktop/groups/g", FakeServer.Json(200, DesktopTests.DesktopGroupJson));
        fs.On("GET /auth/company/payg/desktop/members", FakeServer.Json(200, """{"members":[],"total":0}"""));
        using var c = fs.NewClient(CompanyKey);

        await c.GetCompanyAsync();
        await c.SetStartAmountAsync(Usd.Dollars(1));
        await c.TopUpPoolAsync(Usd.Dollars(1));
        await c.TopUpAccountAsync("u", Usd.Dollars(1), new MoveOptions { Note = "n" });
        await c.TopUpAllAsync(Usd.Dollars(1));
        await c.GetLedgerPageAsync();
        await foreach (var _ in c.GetLedgerAsync())
        {
        }
        await c.GetPoolUsagePageAsync();
        await foreach (var _ in c.GetPoolUsageAsync())
        {
        }
        await c.CreateAccountAsync(new NewAccount { Email = "a@example.com" });
        await c.GetAccountsPageAsync();
        await foreach (var _ in c.GetAccountsAsync())
        {
        }
        await c.FindAccountAsync("a");
        await c.GetAccountAsync("u");
        await foreach (var _ in c.GetAccountHistoryAsync("u"))
        {
        }
        await c.GetUserKeysAsync("u");
        await c.CreateUserKeyAsync("u", "n");
        await c.RevokeUserKeyAsync("u", "k");
        await c.GetDesktopAccessAsync();
        await c.SetDesktopAccessAsync(new DesktopChange().Enabled(true));
        await c.SetGroupAmountAsync("g", Usd.Dollars(1));
        await c.ClearGroupAmountAsync("g");
        await c.GetDesktopMembersPageAsync();
        await foreach (var _ in c.GetDesktopMembersAsync())
        {
        }

        var reqs = fs.Requests;
        Assert.Equal(24, reqs.Count);
        foreach (var r in reqs)
        {
            Assert.True(r.Header("Idempotency-Key") is null, $"{r.Method} {r.Path} carried an Idempotency-Key");
            Assert.Null(r.Header("X-Plexon-Handle"));
        }
    }

    // Every call of an account, and every company call that moves no money, sends no Idempotency-Key.
    [Fact]
    public async Task NoCallButAMoveSendsAnIdempotencyKey()
    {
        using var fs = new FakeServer();
        fs.On("GET /api/v1/balance", FakeServer.Json(200, "{}"));
        fs.On("POST /api/v1/chat",
            FakeServer.Json(200, """{"success":true,"response":"x"}"""),
            FakeServer.Stream("""data:{"type":"content","content":"x","is_done":false}""", "data:[DONE]"));
        fs.On("POST /api/v1/mcp",
            FakeServer.Json(200, """{"jsonrpc":"2.0","id":1,"result":{"tools":[],"ttlMs":0}}"""),
            FakeServer.Json(200, """{"jsonrpc":"2.0","id":1,"result":{"content":[{"type":"text","text":"ok"}]}}"""));
        fs.On("POST /api/v1/image", FakeServer.Stream("""data:{"type":"image_done","url":"https://cdn.example/p.png"}""", "data:[DONE]"));
        fs.On("POST /api/v1/video", FakeServer.Stream("""data:{"type":"video_done","url":"https://cdn.example/v.mp4"}""", "data:[DONE]"));
        fs.On("POST /api/v1/music", FakeServer.Stream("""data:{"type":"music_done","format":"mp3","duration_ms":1}""", "data:[DONE]"));
        fs.On("POST /api/v1/tts",
            FakeServer.Json(200, """{"voice":"v","format":"mp3","audio_base64":""}"""),
            FakeServer.Stream("""data:{"type":"tts_audio","seq":1,"audio_base64":"AQI="}""", "data:[DONE]"));
        fs.On("GET /api/v1/tts/voices", FakeServer.Json(200, """{"voices":[]}"""));
        fs.On("POST /api/v1/transcribe", FakeServer.Json(200, """{"text":"x","duration_seconds":1}"""));
        fs.On("GET /auth/billing/payg/ledger", FakeServer.Json(200, """{"ledger":[],"next_cursor":""}"""));
        fs.On("GET /auth/company/payg", FakeServer.Json(200, CompanyJson));
        fs.On("PUT /auth/company/payg/settings", FakeServer.Json(200, CompanyJson));
        fs.On("GET /auth/company/payg/ledger", FakeServer.Json(200, """{"entries":[]}"""));
        fs.On("GET /auth/company/payg/pool-usage", FakeServer.Json(200, """{"entries":[],"next_cursor":""}"""));
        fs.On("POST /auth/company/payg/users", FakeServer.Json(201, """{"user":{"id":"u"},"start":{"credits":0,"usd":0,"uc":0}}"""));
        fs.On("GET /auth/company/payg/users", FakeServer.Json(200, """{"users":[""" + User("a") + """],"total":1}"""));
        fs.On("GET /auth/company/payg/users/u", FakeServer.Json(200, """{"user":{"id":"u"},"balance":{"credits":0,"usd":0,"uc":0},"ledger":[],"next_cursor":""}"""));
        fs.On("GET /auth/company/payg/users/u/keys", FakeServer.Json(200, """{"keys":[]}"""));
        fs.On("POST /auth/company/payg/users/u/keys", FakeServer.Json(201, """{"id":"k","prefix":"p","token":"t"}"""));
        fs.On("DELETE /auth/company/payg/users/u/keys/k", FakeServer.Text(204, ""));
        fs.On("GET /auth/company/payg/desktop", FakeServer.Json(200, DesktopTests.DesktopSavedJson));
        fs.On("PUT /auth/company/payg/desktop", FakeServer.Json(200, DesktopTests.DesktopSavedJson));
        fs.On("PUT /auth/company/payg/desktop/groups/g", FakeServer.Json(200, DesktopTests.DesktopGroupJson));
        fs.On("GET /auth/company/payg/desktop/members", FakeServer.Json(200, """{"members":[],"total":0}"""));
        using var c = fs.NewClient(CompanyKey);
        using var user = fs.NewClient(ErrorTests.UserKey);
        var acct = c.Account("a", new AccountOptions { Group = "g", Customer = "o-1" });

        await acct.GetBalanceAsync();
        await acct.ChatAsync(new ChatRequest { Messages = [Message.UserText("x")] });
        await using (var s = await acct.ChatStreamAsync(new ChatRequest { Messages = [Message.UserText("x")] }))
        {
            await s.CollectAsync();
        }
        await acct.GetHostedToolsAsync();
        await acct.CallHostedToolAsync("plexon_web_search");
        await acct.ImageAsync(new ImageRequest { Prompt = "x" });
        await acct.VideoAsync(new VideoRequest { Prompt = "x" });
        await acct.MusicAsync(new MusicRequest { Style = "x" });
        await acct.SpeakAsync(new SpeechRequest { Text = "x" });
        await using (var s = await acct.SpeakStreamAsync(new SpeechRequest { Text = "x" }))
        {
            await foreach (var _ in s)
            {
            }
        }
        await acct.GetVoicesAsync();
        await acct.TranscribeAsync(new TranscribeRequest { File = new MemoryStream([1]), Filename = "a.mp3" });
        await user.Self().GetHistoryPageAsync();
        await foreach (var _ in user.Self().GetHistoryAsync())
        {
        }

        await c.GetCompanyAsync();
        await c.SetStartAmountAsync(Usd.Dollars(1));
        await c.GetLedgerPageAsync();
        await foreach (var _ in c.GetLedgerAsync())
        {
        }
        await c.GetPoolUsagePageAsync();
        await foreach (var _ in c.GetPoolUsageAsync())
        {
        }
        await c.CreateAccountAsync(new NewAccount { Email = "a@example.com" });
        await c.GetAccountsPageAsync();
        await foreach (var _ in c.GetAccountsAsync())
        {
        }
        await c.FindAccountAsync("a");
        await c.GetAccountAsync("u");
        await foreach (var _ in c.GetAccountHistoryAsync("u"))
        {
        }
        await c.GetUserKeysAsync("u");
        await c.CreateUserKeyAsync("u", "n");
        await c.RevokeUserKeyAsync("u", "k");
        await c.GetDesktopAccessAsync();
        await c.SetDesktopAccessAsync(new DesktopChange().Enabled(true));
        await c.SetGroupAmountAsync("g", Usd.Dollars(1));
        await c.ClearGroupAmountAsync("g");
        await c.GetDesktopMembersPageAsync();
        await foreach (var _ in c.GetDesktopMembersAsync())
        {
        }

        var reqs = fs.Requests;
        Assert.Equal(35, reqs.Count);
        foreach (var r in reqs)
        {
            Assert.True(r.Header("Idempotency-Key") is null, $"{r.Method} {r.Path} carried an Idempotency-Key");
        }
    }

    // An id of "." or ".." would be folded away by the URI and the call would land on another route.
    [Theory]
    [InlineData("..")]
    [InlineData(".")]
    [InlineData("")]
    public async Task AnIdThatIsNoPathSegmentIsRefusedBeforeSending(string id)
    {
        using var fs = new FakeServer();
        using var c = fs.NewClient(CompanyKey);
        Func<Task>[] calls =
        [
            () => c.GetAccountAsync(id),
            async () =>
            {
                await foreach (var _ in c.GetAccountHistoryAsync(id))
                {
                }
            },
            () => c.TopUpAccountAsync(id, Usd.Dollars(1)),
            () => c.GetUserKeysAsync(id),
            () => c.CreateUserKeyAsync(id),
            () => c.RevokeUserKeyAsync(id, "k"),
            () => c.RevokeUserKeyAsync("u", id),
            () => c.SetGroupAmountAsync(id, Usd.Dollars(1)),
            () => c.ClearGroupAmountAsync(id),
        ];
        for (var i = 0; i < calls.Length; i++)
        {
            var e = await Record.ExceptionAsync(calls[i]);
            Assert.True(e is ArgumentException, $"call {i} with \"{id}\" threw {e?.GetType().Name ?? "nothing"}");
        }
        Assert.Empty(fs.Requests);
    }

    [Fact]
    public async Task AnOrdinaryIdGoesOutEscaped()
    {
        const string Id = "a%2Fb%20c";
        using var fs = new FakeServer();
        fs.On("GET /auth/company/payg/users/" + Id, FakeServer.Json(200, """{"user":{"id":"a/b c"},"balance":{"credits":0,"usd":0,"uc":0},"ledger":[],"next_cursor":""}"""));
        fs.On("POST /auth/company/payg/users/" + Id + "/topup", FakeServer.Json(200, """{"user_id":"a/b c","company":""" + CompanyJson + "}"));
        fs.On("GET /auth/company/payg/users/" + Id + "/keys", FakeServer.Json(200, """{"keys":[]}"""));
        fs.On("POST /auth/company/payg/users/" + Id + "/keys", FakeServer.Json(201, """{"id":"k","prefix":"p","token":"t"}"""));
        fs.On("DELETE /auth/company/payg/users/" + Id + "/keys/" + Id, FakeServer.Text(204, ""));
        fs.On("PUT /auth/company/payg/desktop/groups/" + Id, FakeServer.Json(200, DesktopTests.DesktopGroupJson));
        fs.On("PUT /auth/company/payg/desktop/groups/u-1", FakeServer.Json(200, DesktopTests.DesktopGroupJson));
        using var c = fs.NewClient(CompanyKey);

        await c.GetAccountAsync("a/b c");
        await foreach (var _ in c.GetAccountHistoryAsync("a/b c"))
        {
        }
        await c.TopUpAccountAsync("a/b c", Usd.Dollars(1));
        await c.GetUserKeysAsync("a/b c");
        await c.CreateUserKeyAsync("a/b c");
        await c.RevokeUserKeyAsync("a/b c", "a/b c");
        await c.SetGroupAmountAsync("a/b c", Usd.Dollars(1));
        await c.ClearGroupAmountAsync("u-1");
        Assert.Equal(8, fs.Requests.Count);
    }

    // A key a server would trim reads as no key, and a resend would then move the money twice.
    [Theory]
    [InlineData(" ")]
    [InlineData(" k ")]
    [InlineData("move-7 ")]
    public async Task ABlankOrPaddedIdempotencyKeyIsRefusedBeforeSending(string key)
    {
        using var fs = new FakeServer();
        using var c = fs.NewClient(CompanyKey);
        var o = new MoveOptions { IdempotencyKey = key };
        Func<Task>[] calls =
        [
            () => c.TopUpPoolAsync(Usd.Dollars(1), o),
            () => c.TopUpAccountAsync("u", Usd.Dollars(1), o),
            () => c.TopUpAllAsync(Usd.Dollars(1), o),
        ];
        foreach (var call in calls)
        {
            var e = await Assert.ThrowsAsync<ArgumentException>(call);
            Assert.StartsWith("plexon: an idempotency key cannot be blank, or start or end with a space", e.Message, StringComparison.Ordinal);
            if (key.Trim().Length > 0)
            {
                Assert.DoesNotContain(key, e.Message, StringComparison.Ordinal);
            }
        }
        Assert.Empty(fs.Requests);
    }

    [Fact]
    public async Task ANullRowIsDropped()
    {
        using var fs = new FakeServer();
        fs.On("GET /auth/company/payg/ledger", FakeServer.Json(200, """{"entries":[null,{"id":5,"kind":"to_pool"},null]}"""));
        fs.On("GET /auth/company/payg/pool-usage", FakeServer.Json(200, """{"entries":[null],"next_cursor":""}"""));
        using var c = fs.NewClient(CompanyKey);

        var ids = new List<long>();
        await foreach (var e in c.GetLedgerAsync())
        {
            ids.Add(e.Id);
        }
        Assert.Equal([5L], ids);
        var page = await c.GetPoolUsagePageAsync();
        Assert.Empty(page.Items);
    }

    // A dropped row still counts as a row of its page: the ledger goes on after a full page that
    // held a null, and the offset moves by what the server sent, so no row is handed out twice.
    [Fact]
    public async Task ANullRowStillCountsForTheWalk()
    {
        using var fs = new FakeServer();
        var full = new System.Text.StringBuilder("""{"entries":[null""");
        for (var id = 300; id > 101; id--)
        {
            full.Append(System.Globalization.CultureInfo.InvariantCulture, $$""",{"id":{{id}},"kind":"to_pool"}""");
        }
        full.Append("]}");
        fs.On("GET /auth/company/payg/ledger",
            FakeServer.Json(200, full.ToString()),
            FakeServer.Json(200, """{"entries":[{"id":7,"kind":"to_pool"}]}"""));
        fs.On("GET /auth/company/payg/users",
            FakeServer.Json(200, """{"users":[null,{"id":"a"}],"total":3}"""),
            FakeServer.Json(200, """{"users":[{"id":"b"}],"total":3}"""));
        using var c = fs.NewClient(CompanyKey);

        var count = 0;
        long last = 0;
        await foreach (var e in c.GetLedgerAsync())
        {
            count++;
            last = e.Id;
        }
        Assert.Equal(200, count);
        Assert.Equal(7, last);
        Assert.Equal("before=102&limit=200", fs.Last().Query);

        var ids = new List<string>();
        await foreach (var u in c.GetAccountsAsync(new AccountsQuery { Limit = 2 }))
        {
            ids.Add(u.Id);
        }
        Assert.Equal(["a", "b"], ids);
        Assert.Equal("limit=2&offset=2", fs.Last().Query);

        fs.On("GET /auth/company/payg/desktop/members",
            FakeServer.Json(200, """{"members":[null,{"user_id":"a"}],"total":3}"""),
            FakeServer.Json(200, """{"members":[{"user_id":"b"}],"total":3}"""));
        var members = new List<string>();
        await foreach (var m in c.GetDesktopMembersAsync(new DesktopMembersQuery { Limit = 2 }))
        {
            members.Add(m.UserId);
        }
        Assert.Equal(["a", "b"], members);
        Assert.Equal("limit=2&offset=2", fs.Last().Query);
    }

    // A full ledger page of only null rows keeps no row, so the cursor cannot move: the walk ends
    // there instead of asking for the same page again. The second answer, a short page, is the cap
    // that ends a walk that would go on.
    [Fact]
    public async Task ALedgerPageOfOnlyNullsEndsTheWalk()
    {
        using var fs = new FakeServer();
        fs.On("GET /auth/company/payg/ledger",
            FakeServer.Json(200, """{"entries":[""" + string.Join(",", Enumerable.Repeat("null", 200)) + "]}"),
            FakeServer.Json(200, """{"entries":[{"id":7,"kind":"to_pool"}]}"""));
        using var c = fs.NewClient(CompanyKey);

        var ids = new List<long>();
        await foreach (var e in c.GetLedgerAsync())
        {
            ids.Add(e.Id);
        }
        Assert.Empty(ids);
        Assert.Single(fs.Requests);
    }

    // As Go leaves a zero time out of the query.
    [Fact]
    public async Task AZeroTimeIsLeftOutOfTheQuery()
    {
        using var fs = new FakeServer();
        fs.On("GET /auth/company/payg/pool-usage", FakeServer.Json(200, """{"entries":[],"next_cursor":""}"""));
        fs.On("GET /auth/billing/payg/ledger", FakeServer.Json(200, """{"ledger":[],"next_cursor":""}"""));
        using var c = fs.NewClient(CompanyKey);
        using var user = fs.NewClient(ErrorTests.UserKey);

        await c.GetPoolUsagePageAsync(new PoolUsageQuery { From = default(DateTimeOffset), To = default(DateTimeOffset), Limit = 3 });
        Assert.Equal("limit=3", fs.Last().Query);
        await user.Self().GetHistoryPageAsync(new HistoryQuery { From = default(DateTimeOffset), To = default(DateTimeOffset) });
        Assert.Equal("", fs.Last().Query);
    }
}
