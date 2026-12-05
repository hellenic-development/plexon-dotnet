using System.Text.Json.Serialization;

namespace Plexon;

/// <summary>
/// Asks the server to search your company's knowledge stores for the question of a chat call and to
/// hand the passages it finds to the model with that question (<see cref="ChatRequest.Knowledge"/>).
/// <para>
/// The passages are added after the question, on the turn's last user message, and never kept in the
/// conversation: nothing comes back for you to send again, and the server searches again on every
/// call that carries the ask, a call that gives a tool's result back included. The model can still
/// hold the two knowledge tools beside it (<see cref="Account.GetHostedToolsAsync"/>), so a question
/// the passages do not answer falls back to a search of its own.
/// </para>
/// <para>
/// It costs 0.1 credit, inside that call's <see cref="ChatResponse.Metered"/>, and only when the
/// search was served and the turn was answered. <see cref="ChatResponse.Knowledge"/> says what was
/// found. The fee is charged once per question, on every call that is not a tool-cycle continuation:
/// a call is a continuation when a tool message follows its last user message, and it searches again
/// for free. A call that ends on a prefilled assistant message pays. A tool cycle that your own code
/// ends with a user-role instruction pays again on that call, and the passages then follow that
/// instruction, so send <see cref="Query"/> with the question on such a call or leave
/// <see cref="ChatRequest.Knowledge"/> out of it.
/// </para>
/// <para>
/// When <see cref="Query"/> is empty and the turn's last user message has no text (a picture alone),
/// nothing is searched: the turn is served, <see cref="ChatResponse.Knowledge"/> comes back not served
/// with <see cref="KnowledgeReason.NoQuery"/>, and no fee is charged.
/// </para>
/// <para>
/// The ask needs a company key. The server refuses it with <see cref="ErrorKey.ValidationError"/>
/// (400), before anything is spent, on a call made with a user key, on a <see cref="Mode.Summarizer"/>
/// call, beside <see cref="ChatRequest.WebTools"/>, on a call with no user message, on a call that
/// makes a picture, with a blank store name, with a value out of range, and when the stores to search
/// are more, or larger, than one search holds (also when <see cref="Stores"/> is left out on a company
/// with more than 16 stores). A store your company does not have is refused with
/// <see cref="ErrorKey.KnowledgeStoreNotFound"/> (404); a store made in the last minute can still
/// answer 404 from another instance, so try again. The library checks none of this: the server's
/// sentence is the one to show.
/// </para>
/// </summary>
public sealed record KnowledgeAsk
{
    /// <summary>
    /// Store ids, slugs or aliases, at most 16, sent as given (a null name goes out empty). A blank
    /// name is refused with <see cref="ErrorKey.ValidationError"/>. Left null or empty, the server
    /// searches every store of your company, so set it from a value you have checked: an empty list
    /// never narrows the search. The library sends a copy, taken when the call is made.
    /// </summary>
    public IReadOnlyList<string>? Stores { get; init; }

    /// <summary>
    /// What to search for. Left null or empty, the server searches for the text of the turn's last
    /// user message. A message with no text needs it for a search to run.
    /// </summary>
    public string? Query { get; init; }

    /// <summary>Caps the passages, 1 to 20. Zero leaves the server's 6.</summary>
    public int MaxResults { get; init; }

    /// <summary>
    /// Caps the passage text handed to the model, 500 to 20,000 characters. Zero leaves the server's
    /// 6,000. The best passage is always handed over, even when it alone is longer.
    /// </summary>
    public int MaxChars { get; init; }

    /// <summary>The <c>knowledge</c> object of the body, as Go's <c>omitempty</c> writes it.</summary>
    internal KnowledgeAskWire ToWire() => new()
    {
        Stores = Stores is { Count: > 0 } stores ? [.. stores.Select(s => s ?? "")] : null,
        Query = string.IsNullOrEmpty(Query) ? null : Query,
        MaxResults = MaxResults,
        MaxChars = MaxChars,
    };
}

/// <summary>
/// Says why a <see cref="KnowledgeUsage"/> was not served (<see cref="KnowledgeUsage.Reason"/>). The
/// server may add a reason; an unknown one is still delivered.
/// </summary>
public static class KnowledgeReason
{
    /// <summary>
    /// A fault on the server: the store could not be read. The turn was answered without the
    /// passages, and no fee was charged.
    /// </summary>
    public const string Unavailable = "unavailable";

    /// <summary>
    /// The search ran out of its time (20 seconds). The turn was answered without the passages, and
    /// no fee was charged.
    /// </summary>
    public const string Busy = "busy";

    /// <summary>
    /// Nothing was searched because <see cref="KnowledgeAsk.Query"/> is empty and the turn's last user
    /// message has no text (a picture alone). The turn was served, and no fee was charged.
    /// </summary>
    public const string NoQuery = "no_query";
}

/// <summary>
/// What a chat call that asked for knowledge (<see cref="ChatRequest.Knowledge"/>) found and handed to
/// the model. <see cref="ChatResponse.Knowledge"/> is null on a call that did not ask.
/// </summary>
public sealed record KnowledgeUsage
{
    /// <summary>
    /// True when the search ran, also when it found nothing (<see cref="Passages"/> is then empty, and
    /// the fee still applies). False means the search could not run: <see cref="Reason"/> says why,
    /// the turn was answered without passages, and no fee was charged.
    /// </summary>
    [JsonPropertyName("served")]
    public bool Served { get; init; }

    /// <summary>The passages handed to the model, best first. Never null.</summary>
    [JsonPropertyName("passages")]
    public IReadOnlyList<KnowledgeUsagePassage> Passages { get; init => field = value ?? []; } = [];

    /// <summary>Counts the characters of passage text handed to the model.</summary>
    [JsonPropertyName("chars")]
    public int Chars { get; init; }

    /// <summary>
    /// Why the search was not served (<see cref="KnowledgeReason"/>). Null when <see cref="Served"/>
    /// is true.
    /// </summary>
    [JsonPropertyName("reason")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Reason { get; init => field = string.IsNullOrEmpty(value) ? null : value; }

    /// <summary>
    /// A copy whose lists, the passages and each passage's path, cannot be edited: a stream hands the
    /// same value to its event and to every response it answers.
    /// </summary>
    internal KnowledgeUsage Frozen() => this with { Passages = [.. Passages.Select(p => p with { Path = [.. p.Path] })] };
}

/// <summary>One passage a chat call handed to the model.</summary>
public sealed record KnowledgeUsagePassage
{
    /// <summary>
    /// Names the passage for <see cref="Account.KnowledgeReadAsync"/>. It stops working when its
    /// document changes.
    /// </summary>
    [JsonPropertyName("ref")]
    public string Ref { get; init => field = value ?? ""; } = "";

    /// <summary>The store's slug.</summary>
    [JsonPropertyName("store")]
    public string Store { get; init => field = value ?? ""; } = "";

    /// <summary>The document the passage is in.</summary>
    [JsonPropertyName("document")]
    public string Document { get; init => field = value ?? ""; } = "";

    /// <summary>The headings above the passage, outermost first. Never null.</summary>
    [JsonPropertyName("path")]
    public IReadOnlyList<string> Path { get; init => field = value ?? []; } = [];

    /// <summary>Counts the characters of the passage's text.</summary>
    [JsonPropertyName("chars")]
    public int Chars { get; init; }
}

/// <summary>The <c>knowledge</c> object of the chat body, each member left out when Go's <c>omitempty</c> leaves it out.</summary>
internal sealed class KnowledgeAskWire
{
    [JsonPropertyName("stores")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? Stores { get; init; }

    [JsonPropertyName("query")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Query { get; init; }

    [JsonPropertyName("max_results")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int MaxResults { get; init; }

    [JsonPropertyName("max_chars")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int MaxChars { get; init; }
}
