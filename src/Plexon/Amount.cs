using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Plexon;

/// <summary>A sum of credits as the server reports it. One credit is one US cent.</summary>
public sealed record Amount
{
    /// <summary>Whole credits, rounded down.</summary>
    [JsonPropertyName("credits")]
    public long Credits { get; init; }

    /// <summary>The same sum in dollars, rounded down to the cent.</summary>
    [JsonPropertyName("usd")]
    public decimal Usd { get; init; }

    /// <summary>The exact sum: a million to the credit.</summary>
    [JsonPropertyName("uc")]
    public long Microcredits { get; init; }
}

/// <summary>
/// A sum of money you send, held as whole cents so that no rounding reaches the wire. It is written
/// as a JSON number of dollars with two decimals, which is what the API takes.
/// </summary>
[JsonConverter(typeof(UsdJsonConverter))]
public readonly record struct Usd
{
    private Usd(long cents) => Cents = cents;

    /// <summary>The sum in cents.</summary>
    public long Cents { get; }

    /// <summary>Answers <paramref name="n"/> whole dollars.</summary>
    public static Usd Dollars(long n) => new(checked(n * 100));

    /// <summary>Answers <paramref name="n"/> cents.</summary>
    public static Usd FromCents(long n) => new(n);

    /// <summary>Formats the sum as dollars, such as <c>10.50</c>.</summary>
    public override string ToString()
    {
        var n = Cents;
        var sign = "";
        // Unsigned so that long.MinValue still formats.
        var abs = (ulong)n;
        if (n < 0)
        {
            sign = "-";
            abs = (ulong)(-(n + 1)) + 1;
        }
        return string.Create(CultureInfo.InvariantCulture, $"{sign}{abs / 100}.{abs % 100:D2}");
    }
}

/// <summary>Writes a <see cref="Usd"/> as a number of dollars with two decimals, and reads one back.</summary>
internal sealed class UsdJsonConverter : JsonConverter<Usd>
{
    /// <summary>Reads a number of dollars. More than two decimals are rounded, half away from zero.</summary>
    public override Usd Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.Number || !reader.TryGetDecimal(out var dollars))
        {
            throw new JsonException("plexon: an amount must be a number of dollars");
        }
        try
        {
            return Usd.FromCents((long)Math.Round(dollars * 100, MidpointRounding.AwayFromZero));
        }
        catch (OverflowException e)
        {
            throw new JsonException("plexon: an amount of dollars is too large", e);
        }
    }

    /// <summary>Writes the sum as a raw number such as <c>10.50</c>.</summary>
    public override void Write(Utf8JsonWriter writer, Usd value, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);
        writer.WriteRawValue(value.ToString(), skipInputValidation: true);
    }
}

/// <summary>What one call cost and what was left after it.</summary>
public sealed record Metered
{
    /// <summary>Whole credits, rounded to the nearest. A chat turn often rounds to 0: read <see cref="CostMicrocredits"/> for the exact cost.</summary>
    [JsonPropertyName("cost")]
    public long Cost { get; init; }

    /// <summary>The exact cost, a million to the credit.</summary>
    [JsonPropertyName("cost_microcredits")]
    public long CostMicrocredits { get; init; }

    /// <summary>The rate card the call was charged on: <c>flat</c>, <c>peak</c> or <c>off_peak</c>.</summary>
    [JsonPropertyName("rate_card")]
    public string RateCard { get; init; } = "";

    /// <summary>How much of the plan's included use the call drew on.</summary>
    [JsonPropertyName("included_used")]
    public long IncludedUsed { get; init; }

    /// <summary>The plan's included use.</summary>
    [JsonPropertyName("included_limit")]
    public long IncludedLimit { get; init; }

    /// <summary>The account's own credits after the call. It can be negative.</summary>
    [JsonPropertyName("purchased")]
    public long Purchased { get; init; }

    /// <summary>The company pool after the call, rounded down. The server leaves it out when it is zero.</summary>
    [JsonPropertyName("pool")]
    public long Pool { get; init; }

    /// <summary>The exact cost in credits, such as 0.42528.</summary>
    [JsonIgnore]
    public decimal Credits => CostMicrocredits / 1_000_000m;
}
