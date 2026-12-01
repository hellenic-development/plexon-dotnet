using Plexon.Tests.Fake;
using static Plexon.Tests.ErrorTests;

namespace Plexon.Tests;

// The answers below are the server's own, from the routes' test rig (100 credits to the dollar),
// with whole ids in place of the ones it made, as in plexon-go's desktop_test.go.
public class DesktopTests
{
    private const string GroupA = "31f0fe02-0000-4000-8000-00000000000a";
    private const string GroupB = "270b436c-0000-4000-8000-00000000000b";

    private const string DesktopViewJson = """
        {"enabled":true,"monthly_share":{"credits":50,"usd":0.5,"uc":50000000},"member_amount":null,"resets_at":"2026-12-01T00:00:00Z",
         "desktop_this_month":{"credits":7,"usd":0.07,"uc":7000000},"software_this_month":{"credits":5,"usd":0.05,"uc":5000000},"share_left":{"credits":43,"usd":0.43,"uc":43000000},
         "groups":[{"group_id":"31f0fe02-0000-4000-8000-00000000000a","slug":"desk-views-a","name":"Front desk","amount":{"credits":30,"usd":0.3,"uc":30000000},"members":1,"spent":{"credits":4,"usd":0.04,"uc":4000000}},
          {"group_id":"270b436c-0000-4000-8000-00000000000b","slug":"desk-views-b","name":"Night shift","amount":null,"members":2,"spent":{"credits":0,"usd":0,"uc":0}}],
         "no_group":{"members":1,"spent":{"credits":3,"usd":0.03,"uc":3000000}}}
        """;

    internal const string DesktopSavedJson = """
        {"enabled":true,"monthly_share":{"credits":100000000,"usd":1000000,"uc":100000000000000},"member_amount":{"credits":250,"usd":2.5,"uc":250000000},"resets_at":"2026-12-01T00:00:00Z",
         "desktop_this_month":{"credits":0,"usd":0,"uc":0},"software_this_month":{"credits":0,"usd":0,"uc":0},"share_left":{"credits":100000000,"usd":1000000,"uc":100000000000000},
         "groups":[{"group_id":"538c9a57-0000-4000-8000-000000000001","slug":"desk-api-staff","name":"desk-api-staff","amount":null,"members":0,"spent":{"credits":0,"usd":0,"uc":0}}],
         "no_group":{"members":0,"spent":{"credits":0,"usd":0,"uc":0}}}
        """;

    internal const string DesktopGroupJson = """{"group_id":"4c791c41-0000-4000-8000-000000000002","slug":"desk-api-staff","name":"desk-api-staff","amount":{"credits":2000,"usd":20,"uc":2000000000},"members":0,"spent":{"credits":0,"usd":0,"uc":0}}""";

    // One row of the members list. With from "none" the person has no amount, as the server writes
    // it: amount null, no amount_group_id.
    private static string DesktopMember(string id, string from)
    {
        var (amount, groupId) = from == "none" ? ("null", "") : ("""{"credits":30,"usd":0.3,"uc":30000000}""", GroupA);
        return $$$"""
            {"user_id":"{{{id}}}","email":"m1@views.test","firstname":"Ada","lastname":"Byron","handle":"ada.b","groups":[{"group_id":"{{{GroupA}}}","slug":"desk-views-a","name":"Front desk"},{"group_id":"{{{GroupB}}}","slug":"desk-views-b","name":"Night shift"}],
             "amount":{{{amount}}},"amount_from":"{{{from}}}","amount_group_id":"{{{groupId}}}","drawn":{"credits":4,"usd":0.04,"uc":4000000},"left":{"credits":26,"usd":0.26,"uc":26000000}}
            """;
    }

    // Go's TestDesktopAccessReadsTheSettingsAndTheMonth.
    [Fact]
    public async Task DesktopAccessReadsTheSettingsAndTheMonth()
    {
        using var fs = new FakeServer();
        fs.On("GET /auth/company/payg/desktop", FakeServer.Json(200, DesktopViewJson),
            FakeServer.Json(200, """{"enabled":false,"monthly_share":{"credits":0,"usd":0,"uc":0},"member_amount":null,"share_left":{"credits":0,"usd":0,"uc":0},"groups":[],"no_group":{"members":0,"spent":{"credits":0,"usd":0,"uc":0}}}"""));
        using var c = fs.NewClient(CompanyKey);

        var d = await c.GetDesktopAccessAsync();
        var r = fs.Last();
        Assert.Equal("GET", r.Method);
        Assert.Equal("/auth/company/payg/desktop", r.Path);
        Assert.Empty(r.Body);
        Assert.True(d.Enabled);
        Assert.Equal(50, d.MonthlyShare!.Credits);
        Assert.Null(d.MemberAmount);
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero), d.ResetsAt);
        Assert.Equal(7000000, d.DesktopThisMonth.Microcredits);
        Assert.Equal(5, d.SoftwareThisMonth.Credits);
        Assert.Equal(43, d.ShareLeft!.Credits);
        Assert.Equal(2, d.Groups.Count);
        var g = d.Groups[0];
        Assert.Equal(GroupA, g.GroupId);
        Assert.Equal("desk-views-a", g.Slug);
        Assert.Equal("Front desk", g.Name);
        Assert.Equal(30, g.Amount!.Credits);
        Assert.Equal(1, g.Members);
        Assert.Equal(4, g.Spent.Credits);
        g = d.Groups[1];
        Assert.Equal("Night shift", g.Name);
        Assert.Null(g.Amount);
        Assert.Equal(2, g.Members);
        Assert.Equal(1, d.NoGroup.Members);
        Assert.Equal(3, d.NoGroup.Spent.Credits);

        // An amount of 0 is a real amount, told apart from one that is not set, and a share of 0
        // leaves 0, not null.
        d = await c.GetDesktopAccessAsync();
        Assert.NotNull(d.MonthlyShare);
        Assert.Equal(0, d.MonthlyShare.Microcredits);
        Assert.NotNull(d.ShareLeft);
        Assert.Equal(0, d.ShareLeft.Microcredits);
        Assert.Empty(d.Groups);
    }

    [Fact]
    public async Task DesktopAccessReadsANullListAsEmpty()
    {
        using var fs = new FakeServer();
        fs.On("GET /auth/company/payg/desktop", FakeServer.Json(200, """{"enabled":false,"groups":null}"""), FakeServer.Json(200, "{}"));
        using var c = fs.NewClient(CompanyKey);
        Assert.Empty((await c.GetDesktopAccessAsync()).Groups);
        Assert.Empty((await c.GetDesktopAccessAsync()).Groups);
    }

    public static TheoryData<string, Func<DesktopChange, DesktopChange>, string> Changes => new()
    {
        { "nothing", d => d, "{}" },
        { "every field", d => d.Enabled(true).MonthlyShare(Usd.Dollars(1_000_000)).MemberAmount(Usd.FromCents(250)), """{"enabled":true,"monthly_share_usd":1000000.00,"member_amount_usd":2.50}""" },
        { "the switch off", d => d.Enabled(false), """{"enabled":false}""" },
        { "an amount of 0", d => d.MemberAmount(Usd.FromCents(0)), """{"member_amount_usd":0.00}""" },
        { "both emptied", d => d.NoMonthlyShare().NoMemberAmount(), """{"monthly_share_usd":null,"member_amount_usd":null}""" },
        { "the last word wins", d => d.MonthlyShare(Usd.Dollars(5)).NoMonthlyShare(), """{"monthly_share_usd":null}""" },
        { "set after empty", d => d.NoMemberAmount().MemberAmount(Usd.Dollars(3)), """{"member_amount_usd":3.00}""" },
        { "the switch named twice", d => d.Enabled(true).Enabled(false), """{"enabled":false}""" },
    };

    // Go's TestSetDesktopAccessSendsOnlyWhatItChanges, one case per row. The keys go out in the
    // order enabled, monthly_share_usd, member_amount_usd (Go's map writes them sorted).
    [Theory]
    [MemberData(nameof(Changes))]
    public async Task SetDesktopAccessSendsOnlyWhatItChanges(string name, Func<DesktopChange, DesktopChange> change, string want)
    {
        using var fs = new FakeServer();
        fs.On("PUT /auth/company/payg/desktop", FakeServer.Json(200, DesktopSavedJson));
        using var c = fs.NewClient(CompanyKey);

        var d = await c.SetDesktopAccessAsync(change(new DesktopChange()));
        var r = fs.Last();
        Assert.Equal("PUT", r.Method);
        Assert.Equal("/auth/company/payg/desktop", r.Path);
        Assert.True(want == r.BodyText, $"{name}: sent {r.BodyText}, want {want}");
        Assert.True(d.Enabled);
        Assert.Equal(1_000_000m, d.MonthlyShare!.Usd);
        Assert.Equal(250000000, d.MemberAmount!.Microcredits);
        Assert.Null(Assert.Single(d.Groups).Amount);
    }

    // The refused amount of Go's TestSetDesktopAccessSendsOnlyWhatItChanges.
    [Fact]
    public async Task SetDesktopAccessSendsOnlyWhatItChanges_ARefusedAmount()
    {
        using var fs = new FakeServer();
        fs.On("PUT /auth/company/payg/desktop", FakeServer.Error(400, "invalid_amount", "An amount is at most $1,000,000."));
        using var c = fs.NewClient(CompanyKey);

        var e = await Assert.ThrowsAsync<PlexonException>(() => c.SetDesktopAccessAsync(new DesktopChange().MonthlyShare(Usd.FromCents(100_000_001))));
        Assert.Equal(400, e.Status);
        Assert.Equal(ErrorKey.InvalidAmount, e.Key);
        Assert.Equal("""{"monthly_share_usd":1000000.01}""", fs.Last().BodyText);
    }

    // Go's TestSetGroupAmountSetsAndEmpties.
    [Fact]
    public async Task SetGroupAmountSetsAndEmpties()
    {
        using var fs = new FakeServer();
        const string id = "4c791c41-0000-4000-8000-000000000002";
        fs.On("PUT /auth/company/payg/desktop/groups/" + id, FakeServer.Json(200, DesktopGroupJson));
        using var c = fs.NewClient(CompanyKey);

        var g = await c.SetGroupAmountAsync(id, Usd.Dollars(20));
        Assert.Equal("PUT", fs.Last().Method);
        Assert.Equal("""{"amount_usd":20.00}""", fs.Last().BodyText);
        Assert.Equal(id, g.GroupId);
        Assert.Equal(2000, g.Amount!.Credits);
        Assert.Equal(0, g.Members);

        await c.SetGroupAmountAsync(id, Usd.FromCents(0));
        Assert.Equal("""{"amount_usd":0.00}""", fs.Last().BodyText);
        await c.ClearGroupAmountAsync(id);
        Assert.Equal("""{"amount_usd":null}""", fs.Last().BodyText);

        fs.On("PUT /auth/company/payg/desktop/groups/nobody", FakeServer.Error(404, "group_not_found", "Your company has no user group with this id."));
        var e = await Assert.ThrowsAsync<PlexonException>(() => c.SetGroupAmountAsync("nobody", Usd.Dollars(1)));
        Assert.Equal(ErrorKey.GroupNotFound, e.Key);
        e = await Assert.ThrowsAsync<PlexonException>(() => c.ClearGroupAmountAsync("nobody"));
        Assert.Equal(ErrorKey.GroupNotFound, e.Key);

        var n = fs.Requests.Count;
        await Assert.ThrowsAsync<ArgumentException>(() => c.SetGroupAmountAsync("", Usd.Dollars(1)));
        await Assert.ThrowsAsync<ArgumentException>(() => c.ClearGroupAmountAsync(""));
        Assert.Equal(n, fs.Requests.Count);
    }

    // Go's TestDesktopMembersPageByOffset.
    [Fact]
    public async Task DesktopMembersPageByOffset()
    {
        using var fs = new FakeServer();
        fs.On("GET /auth/company/payg/desktop/members",
            FakeServer.Json(200, """{"members":[""" + DesktopMember("m1", "group") + "," + DesktopMember("m2", "company") + """],"total":3}"""),
            FakeServer.Json(200, """{"members":[""" + DesktopMember("m3", "none") + """],"total":3}"""),
            FakeServer.Json(200, """{"members":[],"total":0}"""));
        using var c = fs.NewClient(CompanyKey);

        var ids = new List<string>();
        var from = new List<string>();
        await foreach (var m in c.GetDesktopMembersAsync(new DesktopMembersQuery { GroupId = GroupA, Limit = 2 }))
        {
            ids.Add(m.UserId);
            from.Add(m.AmountFrom);
            Assert.Equal("m1@views.test", m.Email);
            Assert.Equal("Ada", m.FirstName);
            Assert.Equal("Byron", m.LastName);
            Assert.Equal("ada.b", m.Handle);
            Assert.Equal(2, m.Groups.Count);
            Assert.Equal("Front desk", m.Groups[0].Name);
            Assert.Equal("desk-views-b", m.Groups[1].Slug);
            Assert.Equal("Night shift", m.Groups[1].Name);
            Assert.Equal(4, m.Drawn.Credits);
            Assert.Equal(26000000, m.Left.Microcredits);
            if (m.AmountFrom == AmountFrom.None)
            {
                Assert.Null(m.Amount);
                Assert.Equal("", m.AmountGroupId);
            }
            else
            {
                Assert.Equal(30, m.Amount!.Credits);
                Assert.Equal(GroupA, m.AmountGroupId);
            }
        }
        Assert.Equal(["m1", "m2", "m3"], ids);
        Assert.Equal(["group", "company", "none"], from);
        var reqs = fs.Requests;
        Assert.Equal(2, reqs.Count);
        Assert.Equal("group_id=" + GroupA + "&limit=2", reqs[0].Query);
        Assert.Equal("group_id=" + GroupA + "&limit=2&offset=2", reqs[1].Query);

        var page = await c.GetDesktopMembersPageAsync();
        Assert.Empty(page.Items);
        Assert.Equal(0, page.Total);
        Assert.Equal("", fs.Last().Query);
    }

    // The second half of Go's TestDesktopMembersPageByOffset: an empty page ends the loop even
    // when total says more are left (a person left the company between two pages), and with no
    // Limit the walk asks for pages of 500. The second answer is there only to end a loop that
    // asked again.
    [Fact]
    public async Task DesktopMembersPageByOffset_AnEmptyPageEndsTheWalk()
    {
        using var fs = new FakeServer();
        fs.On("GET /auth/company/payg/desktop/members", FakeServer.Json(200, """{"members":[],"total":7}"""),
            FakeServer.Json(200, """{"members":[""" + DesktopMember("m4", "none") + """],"total":4}"""));
        using var c = fs.NewClient(CompanyKey);

        await foreach (var m in c.GetDesktopMembersAsync(new DesktopMembersQuery { Offset = 3 }))
        {
            Assert.Fail("an empty page yielded " + m.UserId);
        }
        var r = Assert.Single(fs.Requests);
        Assert.Equal("limit=500&offset=3", r.Query);
        Assert.Equal("group", AmountFrom.Group);
        Assert.Equal("company", AmountFrom.Company);
        Assert.Equal("none", AmountFrom.None);
    }

    // Go's TestPoolUsageFiltersByUse.
    [Fact]
    public async Task PoolUsageFiltersByUse()
    {
        using var fs = new FakeServer();
        static string Entry(int id, bool desktop) =>
            $$"""{"id": {{id}}, "user_id": "u", "user_email": "", "amount": {"credits": 1, "usd": 0.01, "uc": 1419360}, "task": "text", "customer": "", "group_id": "", "desktop": {{(desktop ? "true" : "false")}}, "created_at": "2026-11-30T10:00:00Z"}""";
        fs.On("GET /auth/company/payg/pool-usage",
            FakeServer.Json(200, """{"entries": [""" + Entry(3, true) + """], "next_cursor": "Mg"}"""),
            FakeServer.Json(200, """{"entries": [""" + Entry(2, true) + """], "next_cursor": ""}"""),
            FakeServer.Json(200, """{"entries": [""" + Entry(1, false) + """], "next_cursor": ""}"""),
            FakeServer.Json(200, """{"entries": [""" + Entry(1, false) + "," + Entry(2, true) + """], "next_cursor": ""}"""));
        using var c = fs.NewClient(CompanyKey);

        var desktop = new List<bool>();
        await foreach (var e in c.GetPoolUsageAsync(new PoolUsageQuery { Limit = 1, Use = PoolUse.Desktop }))
        {
            desktop.Add(e.Desktop);
        }
        Assert.Equal([true, true], desktop);
        var rows = await c.GetPoolUsagePageAsync(new PoolUsageQuery { Use = PoolUse.Software });
        Assert.False(Assert.Single(rows.Items).Desktop);
        await c.GetPoolUsagePageAsync(new PoolUsageQuery());

        var reqs = fs.Requests;
        string[] want = ["desktop=true&limit=1", "cursor=Mg&desktop=true&limit=1", "desktop=false", ""];
        for (var i = 0; i < want.Length; i++)
        {
            Assert.Equal(want[i], reqs[i].Query);
        }
        // The zero value must read every row.
        Assert.Equal("", PoolUse.All);
        Assert.Equal("", new PoolUsageQuery().Use);

        await Assert.ThrowsAsync<ArgumentException>(() => c.GetPoolUsagePageAsync(new PoolUsageQuery { Use = "Desktop" }));
        Assert.Throws<ArgumentException>(() => c.GetPoolUsageAsync(new PoolUsageQuery { Use = "Desktop" }));
        Assert.Equal(4, fs.Requests.Count);
    }

    // Go's TestCompanyCarriesTheDesktopSummary.
    [Fact]
    public async Task CompanyCarriesTheDesktopSummary()
    {
        using var fs = new FakeServer();
        var withBlock = MoneyTests.CompanyJson.TrimEnd()[..^1] + """, "desktop":{"enabled":true,"desktop_this_month":{"credits":7,"usd":0.07,"uc":7000000},"software_this_month":{"credits":5,"usd":0.05,"uc":5000000}}}""";
        fs.On("GET /auth/company/payg", FakeServer.Json(200, withBlock), FakeServer.Json(200, MoneyTests.CompanyJson));
        using var c = fs.NewClient(CompanyKey);

        var co = await c.GetCompanyAsync();
        var d = co.Desktop;
        Assert.NotNull(d);
        Assert.True(d.Enabled);
        Assert.Equal(7, d.DesktopThisMonth.Credits);
        Assert.Equal(5000000, d.SoftwareThisMonth.Microcredits);
        // An older server sends no block.
        Assert.Null((await c.GetCompanyAsync()).Desktop);
    }

    // Go's TestMoveAnswersCarryNoDesktopSummary: the answer to a money move carries the company
    // without the desktop block, as the server writes it.
    [Fact]
    public async Task MoveAnswersCarryNoDesktopSummary()
    {
        using var fs = new FakeServer();
        fs.On("POST /auth/company/payg/pool/topup", FakeServer.Json(200, MoneyTests.CompanyJson));
        fs.On("POST /auth/company/payg/users/u-2/topup", FakeServer.Json(200, """{"user_id": "u-2", "company": """ + MoneyTests.CompanyJson + "}"));
        fs.On("POST /auth/company/payg/users/topup-all", FakeServer.Json(200, """{"users": 2, "total": {"credits": 1000, "usd": 10, "uc": 1000000000}, "company": """ + MoneyTests.CompanyJson + "}"));
        using var c = fs.NewClient(CompanyKey);

        Assert.Null((await c.TopUpPoolAsync(Usd.Dollars(1))).Desktop);
        var one = await c.TopUpAccountAsync("u-2", Usd.Dollars(1));
        Assert.Null(one.Company.Desktop);
        Assert.Null(one.Balance);
        Assert.Null((await c.TopUpAllAsync(Usd.Dollars(1))).Company.Desktop);
    }

    // Go's TestDesktopCallsNeedACompanyKey.
    [Fact]
    public async Task DesktopCallsNeedACompanyKey()
    {
        using var fs = new FakeServer();
        using var c = fs.NewClient(ErrorTests.UserKey);
        Func<Task>[] calls =
        [
            () => c.GetDesktopAccessAsync(),
            () => c.SetDesktopAccessAsync(new DesktopChange().Enabled(true)),
            () => c.SetGroupAmountAsync("g", Usd.Dollars(1)),
            () => c.ClearGroupAmountAsync("g"),
            () => c.GetDesktopMembersPageAsync(),
            () => c.GetPoolUsagePageAsync(new PoolUsageQuery { Use = PoolUse.Desktop }),
        ];
        foreach (var call in calls)
        {
            await Assert.ThrowsAsync<PlexonWrongKeyException>(call);
        }
        Assert.Throws<PlexonWrongKeyException>(() => c.GetDesktopMembersAsync());
        Assert.Empty(fs.Requests);
    }

    [Fact]
    public async Task AnUnknownKeyIsLetThrough()
    {
        using var fs = new FakeServer();
        fs.On("GET /auth/company/payg/desktop", FakeServer.Json(200, DesktopSavedJson));
        using var c = fs.NewClient("some_other_key");
        await c.GetDesktopAccessAsync();
        Assert.Single(fs.Requests);
    }
}
