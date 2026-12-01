using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Plexon;

// Desktop access lets the people of your company use the Plexon desktop app from your pool, inside
// amounts you set for each calendar month (UTC).
//
// A person's own use is what they do signed in to the app, and the calls of a user key that person
// made themselves. Every call made with your company key, and with a user key your company made for
// an account, is your software: the amounts never bound it, only the pool does.
//
// What a person may still draw is the smallest of three: the pool, what is left of the share (the
// most all desktop use together may draw in a month), and what is left of their own amount. Their
// amount is the highest among the groups they are in, else your company's own amount, else none.

/// <summary>
/// The desktop access of your company and this month's use. Desktop access lets the people of your
/// company use the Plexon desktop app from your pool, inside amounts you set for each calendar month
/// (UTC). What a person may still draw is the smallest of three: the pool, what is left of the
/// share, and what is left of their own amount. Their amount is the highest among the groups they
/// are in, else your company's own amount, else none.
/// </summary>
public sealed record DesktopAccess
{
    /// <summary>The switch. Off, a person who signs in spends only their own credits; your software is not affected.</summary>
    [JsonPropertyName("enabled")]
    public bool Enabled { get; init; }

    /// <summary>
    /// The most the desktop app as a whole may draw from the pool in a month. Null is no ceiling; an
    /// amount of 0 lets nobody draw.
    /// </summary>
    [JsonPropertyName("monthly_share")]
    public Amount? MonthlyShare { get; init; }

    /// <summary>
    /// The most each person in no group, and each person whose groups set no amount, may draw in a
    /// month. Null is no ceiling.
    /// </summary>
    [JsonPropertyName("member_amount")]
    public Amount? MemberAmount { get; init; }

    /// <summary>When this month's counts start again.</summary>
    [JsonPropertyName("resets_at")]
    public DateTimeOffset ResetsAt { get; init; }

    /// <summary>What people's own use drew from the pool this month.</summary>
    [JsonPropertyName("desktop_this_month")]
    public Amount DesktopThisMonth { get; init; } = new();

    /// <summary>What everything else, your software, drew from the pool this month.</summary>
    [JsonPropertyName("software_this_month")]
    public Amount SoftwareThisMonth { get; init; } = new();

    /// <summary>What is left of the share this month, null with no share.</summary>
    [JsonPropertyName("share_left")]
    public Amount? ShareLeft { get; init; }

    /// <summary>Every user group of the company, with or without an amount.</summary>
    [JsonPropertyName("groups")]
    public IReadOnlyList<DesktopGroup> Groups { get; init => field = PlexonClient.ReadOnly(value); } = [];

    /// <summary>The people in no group.</summary>
    [JsonPropertyName("no_group")]
    public DesktopNoGroup NoGroup { get; init; } = new();
}

/// <summary>One user group and what its members may draw.</summary>
public sealed record DesktopGroup
{
    /// <summary>The group's id.</summary>
    [JsonPropertyName("group_id")]
    public string GroupId { get; init; } = "";

    /// <summary>The group's slug.</summary>
    [JsonPropertyName("slug")]
    public string Slug { get; init; } = "";

    /// <summary>The group's name.</summary>
    [JsonPropertyName("name")]
    public string Name { get; init; } = "";

    /// <summary>The most each member may draw in a month. Null follows the company's own amount.</summary>
    [JsonPropertyName("amount")]
    public Amount? Amount { get; init; }

    /// <summary>
    /// Counts your pay as you go accounts in the group and the people in it whose desktop access you
    /// pay for, each once.
    /// </summary>
    [JsonPropertyName("members")]
    public int Members { get; init; }

    /// <summary>What was drawn this month under this group's amount.</summary>
    [JsonPropertyName("spent")]
    public Amount Spent { get; init; } = new();
}

/// <summary>The people in no group.</summary>
public sealed record DesktopNoGroup
{
    /// <summary>How many people are in no group.</summary>
    [JsonPropertyName("members")]
    public int Members { get; init; }

    /// <summary>
    /// Every draw made this month under the company's own amount, which includes people whose groups
    /// set no amount.
    /// </summary>
    [JsonPropertyName("spent")]
    public Amount Spent { get; init; } = new();
}

/// <summary>
/// One change of the desktop access (<see cref="PlexonClient.SetDesktopAccessAsync"/>). What no
/// method names is left as it is, so a change that only turns the switch on keeps every amount. A
/// <c>No...</c> method empties an amount. When two calls name the same field, the later one wins.
/// An empty change writes nothing.
/// <code>new DesktopChange().Enabled(true).MonthlyShare(Usd.Dollars(50)).NoMemberAmount()</code>
/// </summary>
public sealed class DesktopChange
{
    private bool? _enabled;
    private Field _share;
    private Field _member;

    /// <summary>
    /// Turns desktop access on or off. On, people who sign in draw your pool inside the amounts you set.
    /// </summary>
    /// <param name="on">True for on.</param>
    /// <returns>This change, for the next call.</returns>
    public DesktopChange Enabled(bool on)
    {
        _enabled = on;
        return this;
    }

    /// <summary>
    /// Sets the most the desktop app as a whole may draw from the pool in a month: 0 or more, at most
    /// 1,000,000 dollars. An amount of 0 lets nobody draw.
    /// </summary>
    /// <param name="amount">The share.</param>
    /// <returns>This change, for the next call.</returns>
    public DesktopChange MonthlyShare(Usd amount)
    {
        _share = new Field(true, amount);
        return this;
    }

    /// <summary>Takes the share away: the desktop app may draw the whole pool.</summary>
    /// <returns>This change, for the next call.</returns>
    public DesktopChange NoMonthlyShare()
    {
        _share = new Field(true, null);
        return this;
    }

    /// <summary>
    /// Sets your company's own amount, the most each person in no group may draw in a month (and each
    /// person whose groups set none). The limits are those of <see cref="MonthlyShare"/>. An amount
    /// of 0 lets none of them draw.
    /// </summary>
    /// <param name="amount">The amount.</param>
    /// <returns>This change, for the next call.</returns>
    public DesktopChange MemberAmount(Usd amount)
    {
        _member = new Field(true, amount);
        return this;
    }

    /// <summary>
    /// Takes your company's own amount away: people it applied to may draw up to the share, or the
    /// whole pool with no share.
    /// </summary>
    /// <returns>This change, for the next call.</returns>
    public DesktopChange NoMemberAmount()
    {
        _member = new Field(true, null);
        return this;
    }

    /// <summary>Writes the body: only the fields named, in the order enabled, monthly_share_usd, member_amount_usd.</summary>
    internal void WriteTo(Utf8JsonWriter w)
    {
        w.WriteStartObject();
        if (_enabled is { } on)
        {
            w.WriteBoolean("enabled", on);
        }
        if (_share.Named)
        {
            PlexonJson.WriteUsd(w, "monthly_share_usd", _share.Value);
        }
        if (_member.Named)
        {
            PlexonJson.WriteUsd(w, "member_amount_usd", _member.Value);
        }
        w.WriteEndObject();
    }

    /// <summary>One amount of the change: not named (left as it is), named with a sum, or named empty.</summary>
    private readonly record struct Field(bool Named, Usd? Value);
}

/// <summary>Where the amount that applies to a person comes from (<see cref="DesktopMember.AmountFrom"/>).</summary>
public static class AmountFrom
{
    /// <summary>The highest amount among the person's groups.</summary>
    public const string Group = "group";

    /// <summary>Your company's own amount.</summary>
    public const string Company = "company";

    /// <summary>No amount: the person may draw up to the share, or the whole pool with no share.</summary>
    public const string None = "none";
}

/// <summary>One person and what they may draw this month.</summary>
public sealed record DesktopMember
{
    /// <summary>The person's Plexon id.</summary>
    [JsonPropertyName("user_id")]
    public string UserId { get; init; } = "";

    /// <summary>The person's email address.</summary>
    [JsonPropertyName("email")]
    public string Email { get; init; } = "";

    /// <summary>The person's first name, or empty.</summary>
    [JsonPropertyName("firstname")]
    public string FirstName { get; init; } = "";

    /// <summary>The person's last name, or empty.</summary>
    [JsonPropertyName("lastname")]
    public string LastName { get; init; } = "";

    /// <summary>Your own id for the person, or empty.</summary>
    [JsonPropertyName("handle")]
    public string Handle { get; init; } = "";

    /// <summary>Every user group of the company the person is in.</summary>
    [JsonPropertyName("groups")]
    public IReadOnlyList<DesktopMemberGroup> Groups { get; init => field = PlexonClient.ReadOnly(value); } = [];

    /// <summary>The amount that applies, null for none.</summary>
    [JsonPropertyName("amount")]
    public Amount? Amount { get; init; }

    /// <summary>Where the amount comes from: one of <see cref="Plexon.AmountFrom"/>.</summary>
    [JsonPropertyName("amount_from")]
    public string AmountFrom { get; init; } = "";

    /// <summary>The group whose amount applies, when <see cref="AmountFrom"/> is <see cref="Plexon.AmountFrom.Group"/>.</summary>
    [JsonPropertyName("amount_group_id")]
    public string AmountGroupId { get; init; } = "";

    /// <summary>What the person's own use drew from the pool this month.</summary>
    [JsonPropertyName("drawn")]
    public Amount Drawn { get; init; } = new();

    /// <summary>What the person's own use may still draw this month: 0 while the switch is off.</summary>
    [JsonPropertyName("left")]
    public Amount Left { get; init; } = new();
}

/// <summary>Names one group of a <see cref="DesktopMember"/>.</summary>
public sealed record DesktopMemberGroup
{
    /// <summary>The group's id.</summary>
    [JsonPropertyName("group_id")]
    public string GroupId { get; init; } = "";

    /// <summary>The group's slug.</summary>
    [JsonPropertyName("slug")]
    public string Slug { get; init; } = "";

    /// <summary>The group's name.</summary>
    [JsonPropertyName("name")]
    public string Name { get; init; } = "";
}

/// <summary>Selects people to list. A query with nothing set reads the first page.</summary>
public sealed record DesktopMembersQuery
{
    /// <summary>Keeps the members of one group. A group that is not your company's lists nobody.</summary>
    public string? GroupId { get; init; }

    /// <summary>Up to 500. Zero leaves the server's default of 50.</summary>
    public int Limit { get; init; }

    /// <summary>How many people to skip.</summary>
    public int Offset { get; init; }
}

/// <summary>The desktop access routes. They need a company key.</summary>
public sealed partial class PlexonClient
{
    private const string DesktopPath = PaygPath + "/desktop";

    /// <summary>
    /// Reads your company's desktop access: the switch, the share, the company's own amount, this
    /// month's use and every group.
    /// </summary>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <exception cref="PlexonWrongKeyException">The client has a user key.</exception>
    /// <exception cref="PlexonException">The server refused the call.</exception>
    public async Task<DesktopAccess> GetDesktopAccessAsync(CancellationToken cancellationToken = default)
    {
        RequireCompanyKey();
        var (access, _) = await CallAsync(new PlexonRequest(HttpMethod.Get, DesktopPath), PlexonJsonContext.Default.DesktopAccess, cancellationToken).ConfigureAwait(false);
        return access;
    }

    /// <summary>
    /// Changes the switch, the share or your company's own amount, and answers the desktop access
    /// after the change. What the change does not name is left as it is. The server checks every
    /// field before it writes any: an amount it refuses answers 400 <see cref="ErrorKey.InvalidAmount"/>
    /// and changes nothing.
    /// </summary>
    /// <param name="change">The change.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <exception cref="PlexonWrongKeyException">The client has a user key.</exception>
    /// <exception cref="PlexonException">The server refused the change.</exception>
    public async Task<DesktopAccess> SetDesktopAccessAsync(DesktopChange change, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(change);
        RequireCompanyKey();
        var request = new PlexonRequest(HttpMethod.Put, DesktopPath) { Content = PlexonJson.Body(change.WriteTo) };
        var (access, _) = await CallAsync(request, PlexonJsonContext.Default.DesktopAccess, cancellationToken).ConfigureAwait(false);
        return access;
    }

    /// <summary>
    /// Sets the most each member of a user group may draw in a month: 0 or more, at most 1,000,000
    /// dollars. An amount of 0 lets none of the group's members draw. A person in several groups gets
    /// the highest of their amounts. A group that is not your company's answers
    /// <see cref="ErrorKey.GroupNotFound"/>.
    /// </summary>
    /// <param name="groupId">The group's id.</param>
    /// <param name="amount">The amount.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <exception cref="PlexonWrongKeyException">The client has a user key.</exception>
    /// <exception cref="ArgumentException">The group id is empty, <c>.</c> or <c>..</c>. Nothing is sent.</exception>
    /// <exception cref="PlexonException">The server refused the call.</exception>
    public Task<DesktopGroup> SetGroupAmountAsync(string groupId, Usd amount, CancellationToken cancellationToken = default) =>
        GroupAmountAsync(groupId, amount, cancellationToken);

    /// <summary>
    /// Takes a group's amount away: its members follow your company's own amount. A group that is not
    /// your company's answers <see cref="ErrorKey.GroupNotFound"/>.
    /// </summary>
    /// <param name="groupId">The group's id.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <exception cref="PlexonWrongKeyException">The client has a user key.</exception>
    /// <exception cref="ArgumentException">The group id is empty, <c>.</c> or <c>..</c>. Nothing is sent.</exception>
    /// <exception cref="PlexonException">The server refused the call.</exception>
    public Task<DesktopGroup> ClearGroupAmountAsync(string groupId, CancellationToken cancellationToken = default) =>
        GroupAmountAsync(groupId, null, cancellationToken);

    /// <summary>
    /// Writes one group's amount. Null is sent as null, which empties it; the public calls keep the
    /// two apart so that no caller sends a null by accident.
    /// </summary>
    private async Task<DesktopGroup> GroupAmountAsync(string groupId, Usd? amount, CancellationToken cancellationToken)
    {
        RequireCompanyKey();
        var path = DesktopPath + "/groups/" + PathSegment(groupId, nameof(groupId));
        var body = PlexonJson.Body(w =>
        {
            w.WriteStartObject();
            PlexonJson.WriteUsd(w, "amount_usd", amount);
            w.WriteEndObject();
        });
        var request = new PlexonRequest(HttpMethod.Put, path) { Content = body };
        var (group, _) = await CallAsync(request, PlexonJsonContext.Default.DesktopGroup, cancellationToken).ConfigureAwait(false);
        return group;
    }

    /// <summary>
    /// Lists your pay as you go accounts and the people whose desktop access you pay for, each once,
    /// with what applies to each this month, and how many match in all.
    /// </summary>
    /// <param name="query">Which people; null reads the first page.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <exception cref="PlexonWrongKeyException">The client has a user key.</exception>
    /// <exception cref="PlexonException">The server refused the call.</exception>
    public async Task<CountedPage<DesktopMember>> GetDesktopMembersPageAsync(DesktopMembersQuery? query = null, CancellationToken cancellationToken = default)
    {
        RequireCompanyKey();
        query ??= new DesktopMembersQuery();
        var v = new List<KeyValuePair<string, string>>();
        if (!string.IsNullOrEmpty(query.GroupId))
        {
            v.Add(new("group_id", query.GroupId));
        }
        if (query.Limit > 0)
        {
            v.Add(new("limit", query.Limit.ToString(CultureInfo.InvariantCulture)));
        }
        if (query.Offset > 0)
        {
            v.Add(new("offset", query.Offset.ToString(CultureInfo.InvariantCulture)));
        }
        var (page, _) = await CallAsync(new PlexonRequest(HttpMethod.Get, DesktopPath + "/members") { Query = v }, PlexonJsonContext.Default.MembersWire, cancellationToken).ConfigureAwait(false);
        return new CountedPage<DesktopMember> { Items = page.Members, Total = page.Total, WireCount = page.WireCount };
    }

    /// <summary>
    /// Walks every person that matches, across pages. The query's offset is where it starts, and a
    /// query with no limit asks for pages of 500.
    /// </summary>
    /// <param name="query">Which people; null walks them all.</param>
    /// <param name="cancellationToken">Cancels the walk.</param>
    /// <exception cref="PlexonWrongKeyException">The client has a user key. It is thrown here, before the walk starts.</exception>
    public IAsyncEnumerable<DesktopMember> GetDesktopMembersAsync(DesktopMembersQuery? query = null, CancellationToken cancellationToken = default)
    {
        RequireCompanyKey();
        query ??= new DesktopMembersQuery();
        return OffsetWalk(query.Offset, query.Limit, (offset, limit, ct) => GetDesktopMembersPageAsync(query with { Offset = offset, Limit = limit }, ct), cancellationToken);
    }
}

/// <summary>The answer of the desktop members list.</summary>
internal sealed class MembersWire
{
    [JsonPropertyName("members")]
    public IReadOnlyList<DesktopMember> Members { get; init { WireCount = value?.Count ?? 0; field = PlexonClient.ReadOnly(value); } } = [];

    /// <summary>How many rows the server sent, null rows counted: a walk pages by this.</summary>
    [JsonIgnore]
    public int WireCount { get; private set; }

    [JsonPropertyName("total")]
    public int Total { get; init; }
}
