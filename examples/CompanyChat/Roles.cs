namespace CompanyChat;

/// <summary>What one call to the model can do, for its role.</summary>
internal readonly record struct Scope
{
    /// <summary>The call's web tools, null when it uses none.</summary>
    public Plexon.WebTools? Web { get; init; }

    /// <summary>The turn carries Plexon's tools.</summary>
    public bool Tools { get; init; }

    /// <summary>The turn's tools include Plexon's web search and page reader.</summary>
    public bool HasWebTools { get; init; }

    /// <summary>The last round of a turn with tools: this call offers none.</summary>
    public bool LastRound { get; init; }

    /// <summary>The conversation kept a reply of a one-call turn the web served.</summary>
    public bool SearchedBefore { get; init; }
}

/// <summary>
/// The assistant's role and the shop's facts. The role replaces Plexon's built-in one; the facts are
/// standing instructions that follow it.
/// <para>
/// The role is built per turn by <see cref="ShopRole"/> from these pieces, because it says what THIS
/// call can do: the tools it holds, or the web inside the one call. It carries no line that works
/// around a missing tool: Plexon tells a call that holds no tools that it has none, and does not
/// serve a reply that is the text of a tool call. The one call whose role names tools it does not
/// hold is the last round of the tool loop, which keeps the turn's role and adds
/// <see cref="LastRound"/>.
/// </para>
/// </summary>
internal static class Roles
{
    private const string Common =
        "You are the help desk assistant of Crumb & Kettle, a small neighbourhood bakery.\n" +
        "Call yourself the Crumb & Kettle assistant. Answer in short, friendly sentences. Write Markdown where it helps the reader: a table for figures side by side, a list for steps or items.\n" +
        "Use only the shop facts you were given. When you do not know something about the shop, say so and suggest calling the shop.";

    // Holds on every turn: picture links are downloaded here and sent as pictures, with or without
    // the web.
    private const string Picture =
        "A link to a picture in the customer's message reaches you as that picture, so describe what you see and do not say you cannot open it.";

    // For a turn that holds Plexon's food lookup.
    private const string Food =
        "For a question about calories or nutrition, look the food up with the plexon_nutrition tool, and say that the figures are for a typical item, not the shop's own recipe.\n" +
        "When the customer sends a picture of food, name each food you can see in it with your estimate of its weight in grams, look those up with the plexon_nutrition tool, and say that weights read from a photo are estimates.";

    // For a turn that holds the food lookup and not the web, the role this example has always sent.
    private const string Tools = Food + "\n" + Picture + " Any other link you cannot open: say so, and never guess what a link shows from its address.";

    // For a turn that holds Plexon's web search and page reader.
    private const string Web =
        "When a question needs more than the shop facts, search the web with the plexon_web_search tool. When the customer sends links, read them with the plexon_read_url tool, all of them in one call.";

    // For the last round of the tool loop, which offers no tools but keeps the role that names them.
    private const string LastRound = "No more lookups on this turn: answer from what you already have.";

    private const string ShopFirst = "Answer questions about the shop from the shop facts first.";

    // For a turn sent with Search in one call.
    private const string Both = "When a question needs more, you may search the web, and you may read the links in the customer's message.";

    private const string Say = "Say where each answer came from: the shop facts, or the page you found it on.";

    // Ends the role of every turn that can reach the web in a conversation that had a one-call
    // search. The history is plain text, so the model cannot see that an earlier reply came from a
    // search. Asked "are you sure?" without this line, it searched again and confirmed in 5 of 5
    // conversations, and in 4 of them also said its first answer came from memory or went out
    // unchecked.
    private const string EarlierWeb =
        "Earlier replies in this conversation may have come from a web search that this history does not show. They stand: do not say they came from memory or went unchecked. When the customer asks you to check one, search again.";

    public const string ShopFacts =
        "Shop facts:\n" +
        "- Crumb & Kettle, 12 Mill Lane. Phone 555 0142.\n" +
        "- Open Monday to Saturday, 7:00 to 18:00. Closed on Sunday.\n" +
        "- Sourdough is baked every morning and usually sells out by 14:00.\n" +
        "- Cakes to order need two days of notice and are collected at the shop. There is no delivery.\n" +
        "- Everything is made in a kitchen that handles nuts, milk, eggs and gluten.\n" +
        "- A loaf of sourdough costs 6.50, a cinnamon bun 3.20, a filter coffee 2.80.";

    /// <summary>
    /// The role of one call. A turn with tools on a server without <c>--web</c> gets the role this
    /// example has always sent, word for word, on every round but the last.
    /// </summary>
    public static string ShopRole(Scope c)
    {
        List<string> lines = c switch
        {
            { Web: not null } => [Common, ShopFirst, Both, Say, Picture],
            { HasWebTools: true } => [Common, ShopFirst, Food, Picture, Web, Say],
            { Tools: true } => [Common, Tools],
            _ => [Common, Picture],
        };
        if (c.Tools && c.LastRound)
        {
            lines.Add(LastRound);
        }
        if (c.SearchedBefore && (c.Web is not null || c.HasWebTools))
        {
            lines.Add(EarlierWeb);
        }
        return string.Join("\n", lines);
    }
}
