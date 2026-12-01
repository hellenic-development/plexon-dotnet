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

[JsonSerializable(typeof(Dictionary<string, Usd>))]
[JsonSerializable(typeof(WeatherArgs))]
[JsonSerializable(typeof(Usd))]
[JsonSerializable(typeof(TestFrame))]
internal sealed partial class TestJsonContext : JsonSerializerContext
{
}
