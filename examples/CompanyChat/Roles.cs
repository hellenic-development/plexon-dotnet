using System.Globalization;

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

    /// <summary>The turn's tools include the knowledge tools, which read the store named <see cref="StoreName"/>.</summary>
    public bool HasKnowledge { get; init; }

    /// <summary>The name of the knowledge store <c>--knowledge</c> named.</summary>
    public string? StoreName { get; init; }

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
/// serve a reply that is the text of a tool call. Every round of a turn sends the same role, the
/// last round of the tool loop too (see <see cref="Shop.LastRoundNote"/>).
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

    // For a turn that holds the knowledge tools; {0} is the store's name. Its first line widens
    // Common's "use only the shop facts": without it the model refuses to answer from the documents.
    // Its second line points at the passages the call's Knowledge field hands over first, so a
    // question they answer takes one call.
    private const string Knowledge =
        "Beside the shop facts you may also use the shop's stored documents, \"{0}\". The shop facts come first.\n" +
        "Passages of the documents found for the customer's message come with it. For any question the shop facts do not answer, answer from those passages when they hold the answer; when they do not, search the documents with the plexon_knowledge_search tool before you answer or say you do not know. Write query as a standalone phrase in the language the documents are written in, and put other wordings in queries.\n" +
        "When a result is cut short or you need the text around it, read around it with the plexon_knowledge_read tool and the result's ref.\n" +
        "When an answer comes from the documents, say which document.";

    // Ends the knowledge lines of a turn without the web.
    private const string KnowledgeEnd = "When the documents do not answer the question either, say so and suggest calling the shop.";

    // Takes Web's place on a turn that also holds the knowledge tools: the documents come before
    // the web.
    private const string WebAfterKnowledge =
        "When neither the shop facts nor the documents answer a question, say so, then search the web with the plexon_web_search tool. When the customer sends links, read them with the plexon_read_url tool, all of them in one call.";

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
    /// example has always sent, word for word, on every round. With <c>--knowledge</c> the knowledge
    /// lines come after the food lookup's and before the web's.
    /// <para>
    /// The role is the same on every round of a turn, the last one included: it opens every call,
    /// so one changed byte here would cost the cached prompt of the whole call.
    /// </para>
    /// </summary>
    public static string ShopRole(Scope c)
    {
        var knowledge = string.Format(CultureInfo.InvariantCulture, Knowledge, string.Join(' ', (c.StoreName ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)));
        List<string> lines = c switch
        {
            { Web: not null } => [Common, ShopFirst, Both, Say, Picture],
            { HasWebTools: true, HasKnowledge: true } => [Common, ShopFirst, Food, Picture, knowledge, WebAfterKnowledge, Say],
            { HasWebTools: true } => [Common, ShopFirst, Food, Picture, Web, Say],
            { HasKnowledge: true } => [Common, Tools, knowledge, KnowledgeEnd],
            { Tools: true } => [Common, Tools],
            _ => [Common, Picture],
        };
        if (c.SearchedBefore && (c.Web is not null || c.HasWebTools))
        {
            lines.Add(EarlierWeb);
        }
        return string.Join("\n", lines);
    }
}
