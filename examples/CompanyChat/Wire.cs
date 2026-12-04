using System.Text.Json.Serialization;

namespace CompanyChat;

// This example's own wire between this server and its page. It is not Plexon's: the page needs
// these shapes and learns nothing else. Every field the Go example leaves out when empty is left
// out here too, so the page reads the same values from either server.

/// <summary>What the page sends with a message.</summary>
internal sealed class ChatInput
{
    [JsonPropertyName("message")]
    public string? Message { get; set; }

    /// <summary>Pictures the customer attached, as data URIs.</summary>
    [JsonPropertyName("images")]
    public List<string>? Images { get; set; }

    /// <summary>
    /// The visitor's choice of web switches for this message: Search in one call, and Deep search
    /// with it. Without <c>--web</c> it is not read at all.
    /// </summary>
    [JsonPropertyName("web")]
    public WebSwitches? Web { get; set; }
}

/// <summary>The two web switches of the composer.</summary>
internal sealed class WebSwitches
{
    [JsonPropertyName("one_call")]
    public bool OneCall { get; set; }

    [JsonPropertyName("deep")]
    public bool Deep { get; set; }
}

/// <summary>
/// One event this server sends its page, in nine kinds: picture, delta, tool, step, results,
/// passages, cite, done, error. A tool is the food lookup running; a step is a sentence this server
/// words about one step on the web or in the company's documents; results are pages the turn found
/// that the page had not been sent yet, with no number; passages are passages of the company's
/// documents the turn found that the page had not been sent yet; a cite is a mark, by number, for
/// the end of the text written so far, and carries its source, numbered, on its first citation.
/// </summary>
internal sealed record Event
{
    [JsonPropertyName("type")]
    public string Type { get; init; } = "";

    [JsonPropertyName("text")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Text { get; init => field = string.IsNullOrEmpty(value) ? null : value; }

    [JsonPropertyName("n")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int N { get; init; }

    [JsonPropertyName("source")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SourceView? Source { get; init; }

    [JsonPropertyName("sources")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<SourceView>? Sources { get; init => field = value is { Count: 0 } ? null : value; }

    /// <summary>Set on done when the turn asked for the web and the model that answered runs no web tools.</summary>
    [JsonPropertyName("no_web")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool NoWeb { get; init; }

    /// <summary>A passages event: the name of the store the passages came from.</summary>
    [JsonPropertyName("store")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Store { get; init => field = string.IsNullOrEmpty(value) ? null : value; }

    /// <summary>A passages event: the passages of the store the page had not been sent yet.</summary>
    [JsonPropertyName("passages")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<PassageView>? Passages { get; init => field = value is { Count: 0 } ? null : value; }

    [JsonPropertyName("tokens")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int Tokens { get; init; }

    [JsonPropertyName("cost_credits")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public double Cost { get; init; }
}

/// <summary>
/// One citation mark. <see cref="At"/> is where it sits in the reply's text, counted the way the
/// page's strings count (UTF-16 code units, which is how a .NET string counts too).
/// </summary>
internal readonly record struct Mark(
    [property: JsonPropertyName("at")] int At,
    [property: JsonPropertyName("n")] int N);

/// <summary>A page a reply found or read. N is the number its marks use, set only on a source the reply cited.</summary>
internal sealed record SourceView
{
    [JsonPropertyName("n")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int N { get; init; }

    [JsonPropertyName("title")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Title { get; init => field = string.IsNullOrEmpty(value) ? null : value; }

    [JsonPropertyName("url")]
    public string Url { get; init; } = "";

    [JsonPropertyName("site")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Site { get; init => field = string.IsNullOrEmpty(value) ? null : value; }
}

/// <summary>
/// A passage of the company's documents, as the page lists it under a reply. Its text is clipped:
/// the page shows a taste of it, and the model read the whole of it.
/// </summary>
internal sealed record PassageView
{
    /// <summary>The passage's ref. It is for this server alone, to list a passage once, and never goes to the page.</summary>
    [JsonIgnore]
    public string Ref { get; init; } = "";

    [JsonPropertyName("document")]
    public string Document { get; init; } = "";

    /// <summary>The headings above the passage, outermost first.</summary>
    [JsonPropertyName("path")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? Path { get; init => field = value is { Count: 0 } ? null : value; }

    [JsonPropertyName("key")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Key { get; init => field = string.IsNullOrEmpty(value) ? null : value; }

    [JsonPropertyName("text")]
    public string Text { get; init; } = "";
}

/// <summary>
/// What the page needs to show a reply again, beside its plain text: where its citation marks sit,
/// the sources they number, the other results the web turn found, whether the web was not
/// available, and the passages of the company's documents the turn found.
/// </summary>
internal sealed record View
{
    /// <summary>The view of a reply that used no web and no documents.</summary>
    public static readonly View None = new();

    public IReadOnlyList<Mark>? Marks { get; init => field = value is { Count: 0 } ? null : value; }

    /// <summary>The cited sources, in the order of their numbers.</summary>
    public IReadOnlyList<SourceView>? Sources { get; init => field = value is { Count: 0 } ? null : value; }

    /// <summary>The pages the turn found and the reply did not cite, in the order found, with no number.</summary>
    public IReadOnlyList<SourceView>? Results { get; init => field = value is { Count: 0 } ? null : value; }

    public bool NoWeb { get; init; }

    /// <summary>The name of the knowledge store the <see cref="Passages"/> came from.</summary>
    public string? Store { get; init => field = string.IsNullOrEmpty(value) ? null : value; }

    /// <summary>The passages of the company's documents the turn's knowledge tools found or read, each listed once.</summary>
    public IReadOnlyList<PassageView>? Passages { get; init => field = value is { Count: 0 } ? null : value; }

    public bool IsEmpty => Marks is null && Sources is null && Results is null && !NoWeb && Passages is null;
}

/// <summary>One line of the transcript the page shows after a reload: the words, the pictures, and the view of a reply.</summary>
internal sealed record Line
{
    [JsonPropertyName("role")]
    public string Role { get; init; } = "";

    [JsonPropertyName("text")]
    public string Text { get; set; } = "";

    [JsonPropertyName("images")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? Images { get; init; }

    [JsonPropertyName("marks")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<Mark>? Marks { get; set; }

    [JsonPropertyName("sources")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<SourceView>? Sources { get; set; }

    [JsonPropertyName("results")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<SourceView>? Results { get; set; }

    [JsonPropertyName("no_web")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool NoWeb { get; set; }

    [JsonPropertyName("store")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Store { get; set; }

    [JsonPropertyName("passages")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<PassageView>? Passages { get; set; }

    /// <summary>True when the line carries no view of the web and no passages.</summary>
    [JsonIgnore]
    public bool ViewIsEmpty => Marks is not { Count: > 0 } && Sources is not { Count: > 0 } && Results is not { Count: > 0 } && !NoWeb && Passages is not { Count: > 0 };

    /// <summary>Puts a reply's view on the line.</summary>
    public void SetView(View v)
    {
        Marks = v.Marks;
        Sources = v.Sources;
        Results = v.Results;
        NoWeb = v.NoWeb;
        Store = v.Store;
        Passages = v.Passages;
    }
}

internal sealed class HistoryAnswer
{
    [JsonPropertyName("messages")]
    public IReadOnlyList<Line> Messages { get; init; } = [];
}

/// <summary>
/// What this server offers the page: the web switches, shown only when it was started with
/// <c>--web</c>, and the name of the knowledge store it reads, sent only when it was started with
/// <c>--knowledge</c>.
/// </summary>
internal sealed class ConfigAnswer
{
    [JsonPropertyName("web")]
    public bool Web { get; init; }

    [JsonPropertyName("knowledge")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Knowledge { get; init; }
}

internal sealed class ErrorAnswer
{
    [JsonPropertyName("error")]
    public string Error { get; init; } = "";
}

internal sealed class OkAnswer
{
    [JsonPropertyName("ok")]
    public bool Ok { get; init; }
}

internal sealed class BalanceAnswer
{
    [JsonPropertyName("available_credits")]
    public long AvailableCredits { get; init; }
}

internal sealed class NewAccountAnswer
{
    [JsonPropertyName("new")]
    public bool New { get; init; }
}

/// <summary>The arguments of a call to one of the web tools, as far as a step sentence needs them.</summary>
internal sealed class WebToolArgs
{
    [JsonPropertyName("query")]
    public string? Query { get; set; }

    [JsonPropertyName("urls")]
    public List<string>? Urls { get; set; }
}

/// <summary>A web tool's answer, as far as the list under a reply needs it.</summary>
internal sealed class WebToolAnswer
{
    [JsonPropertyName("results")]
    public List<WebToolResult>? Results { get; set; }

    [JsonPropertyName("pages")]
    public List<WebToolPage>? Pages { get; set; }
}

internal sealed class WebToolResult
{
    [JsonPropertyName("title")]
    public string? Title { get; set; }

    [JsonPropertyName("url")]
    public string? Url { get; set; }

    [JsonPropertyName("site_name")]
    public string? SiteName { get; set; }
}

internal sealed class WebToolPage
{
    [JsonPropertyName("url")]
    public string? Url { get; set; }

    [JsonPropertyName("title")]
    public string? Title { get; set; }

    [JsonPropertyName("error")]
    public string? Error { get; set; }
}

/// <summary>The arguments of a call to one of the knowledge tools, as far as a step sentence needs them.</summary>
internal sealed class KnowledgeToolArgs
{
    [JsonPropertyName("query")]
    public string? Query { get; set; }

    [JsonPropertyName("ref")]
    public string? Ref { get; set; }

    [JsonPropertyName("document")]
    public string? Document { get; set; }
}

/// <summary>Every JSON shape of this example, read and written without reflection.</summary>
[JsonSerializable(typeof(ChatInput))]
[JsonSerializable(typeof(Event))]
[JsonSerializable(typeof(HistoryAnswer))]
[JsonSerializable(typeof(List<Line>))]
[JsonSerializable(typeof(ConfigAnswer))]
[JsonSerializable(typeof(ErrorAnswer))]
[JsonSerializable(typeof(OkAnswer))]
[JsonSerializable(typeof(BalanceAnswer))]
[JsonSerializable(typeof(NewAccountAnswer))]
[JsonSerializable(typeof(WebToolArgs))]
[JsonSerializable(typeof(WebToolAnswer))]
[JsonSerializable(typeof(KnowledgeToolArgs))]
[JsonSerializable(typeof(Plexon.KnowledgeSearchRequest))]
[JsonSerializable(typeof(Plexon.KnowledgeReadRequest))]
internal sealed partial class ShopJson : JsonSerializerContext;
