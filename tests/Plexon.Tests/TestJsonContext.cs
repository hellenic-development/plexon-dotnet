using System.Text.Json.Serialization;

namespace Plexon.Tests;

/// <summary>A test event: what a stream test decodes its events into.</summary>
internal sealed record TestEvent(string Type, string Text);

internal sealed class TestFrame
{
    [JsonPropertyName("type")]
    public string Type { get; set; } = "";

    [JsonPropertyName("content")]
    public string Content { get; set; } = "";
}

internal sealed class WeatherArgs
{
    [JsonPropertyName("city")]
    public string? City { get; set; }
}

/// <summary>The README's order status, decoded by the schema tests.</summary>
internal sealed class OrderStatusDoc
{
    [JsonPropertyName("status")]
    public string? Status { get; set; }

    [JsonPropertyName("eta_days")]
    public int? EtaDays { get; set; }
}

/// <summary>The document of the live response format test.</summary>
internal sealed class OpeningHours
{
    [JsonPropertyName("opens")]
    public string? Opens { get; set; }

    [JsonPropertyName("days")]
    public int? Days { get; set; }
}

[JsonSerializable(typeof(OrderStatusDoc))]
[JsonSerializable(typeof(OpeningHours))]
[JsonSerializable(typeof(Dictionary<string, Usd>))]
[JsonSerializable(typeof(WeatherArgs))]
[JsonSerializable(typeof(Usd))]
[JsonSerializable(typeof(TestFrame))]
[JsonSerializable(typeof(OpenAiImport))]
internal sealed partial class TestJsonContext : JsonSerializerContext
{
}
