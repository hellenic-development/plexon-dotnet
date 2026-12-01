using System.Text.Json;

namespace Plexon.Tests;

public class MessagesTests
{
    private static string Write(Message m) => PlexonJson.ToText(m, PlexonJsonContext.Default.Message);

    private static string Write(Message[] ms) => PlexonJson.ToText(ms, PlexonJsonContext.Default.MessageArray);

    // Go's TestContentReadsEveryShape.
    [Fact]
    public void ContentReadsEveryShape()
    {
        const string input = """
            [{"role":"assistant","content":null,"tool_calls":[{"id":"c","type":"function","function":{"name":"f","arguments":"{}"}}]},
             {"role":"user","content":"plain"},
             {"role":"user","content":[{"type":"text","text":"Describe"},{"type":"image_url","image_url":{"url":"data:image/png;base64,AA=="}}]},
             {"role":"assistant"}]
            """;
        var msgs = JsonSerializer.Deserialize(input, PlexonJsonContext.Default.MessageArray)!;
        Assert.True(msgs[0].Content.IsEmpty);
        Assert.Equal("f", msgs[0].ToolCalls![0].Function.Name);
        Assert.Equal("plain", msgs[1].Content.Text);
        Assert.Null(msgs[1].Content.Parts);
        Assert.Equal(2, msgs[2].Content.Parts!.Count);
        Assert.Equal("Describe", msgs[2].Content.ToString());
        Assert.Equal("data:image/png;base64,AA==", msgs[2].Content.Parts![1].ImageUrl!.Url);
        Assert.True(msgs[3].Content.IsEmpty);

        var b = Write(Message.UserParts(ContentPart.TextPart("Describe"), ContentPart.ImagePart("data:image/png;base64,AA==")));
        Assert.Equal("""{"role":"user","content":[{"type":"text","text":"Describe"},{"type":"image_url","image_url":{"url":"data:image/png;base64,AA=="}}]}""", b);
    }

    // The follow-up turn of Go's TestChatStreamRebuildsToolCalls: an assistant message with no
    // content leaves the field out, and the tool result names its call.
    [Fact]
    public void ToolCallMessagesHaveThePageShape()
    {
        using var items = JsonDocument.Parse("""[{"id":"r1"}]""");
        var calls = new[]
        {
            new ToolCall { Id = "call_a", Type = "function", Function = new FunctionCall { Name = "get_weather", Arguments = """{"city":"Athens"}""" } },
            new ToolCall { Id = "call_b", Type = "function", Function = new FunctionCall { Name = "get_time", Arguments = "{}" } },
        };
        var assistant = new Message { Role = Role.Assistant, ToolCalls = calls, ReasoningItems = items.RootElement.Clone() };
        var got = Write([assistant, Message.ToolResult(calls[0], "18C")]);
        const string want = """[{"role":"assistant","tool_calls":[{"id":"call_a","type":"function","function":{"name":"get_weather","arguments":"{\"city\":\"Athens\"}"}},{"id":"call_b","type":"function","function":{"name":"get_time","arguments":"{}"}}],"reasoning_items":[{"id":"r1"}]},{"role":"tool","content":"18C","name":"get_weather","tool_call_id":"call_a"}]""";
        Assert.Equal(want, got);
    }

    [Fact]
    public void EmptyOptionalFieldsAreLeftOut()
    {
        var m = new Message { Role = Role.Assistant, Content = "", Name = "", ToolCalls = [], ToolCallId = "", Reasoning = "" };
        Assert.Equal("""{"role":"assistant"}""", Write(m));
        Assert.Null(m.ToolCalls);
        Assert.Null(m.Name);
        Assert.Equal("""{"role":"user","content":"Hi"}""", Write(Message.UserText("Hi")));
        Assert.Equal("""{"role":"assistant","content":"Hello.","reasoning":"short"}""", Write(Message.AssistantText("Hello.") with { Reasoning = "short" }));
    }

    [Fact]
    public void ContentConvertsFromAString()
    {
        Content c = "Hi";
        Assert.Equal("Hi", c.Text);
        Assert.False(c.IsEmpty);
        Assert.Equal(default(Content), new Content(""));
        Assert.Equal(default(Content), Content.FromParts());
        Assert.True(Content.FromParts().IsEmpty);
        Assert.Equal("ab", Content.FromParts(ContentPart.TextPart("a"), ContentPart.TextPart("b")).ToString());
        Assert.Equal(Content.FromParts(ContentPart.TextPart("a")), Content.FromParts(ContentPart.TextPart("a")));
        Assert.NotEqual(Content.FromParts(ContentPart.TextPart("a")), new Content("a"));
    }

    [Fact]
    public void ContentRefusesOtherShapes()
    {
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize("""{"role":"user","content":5}""", PlexonJsonContext.Default.Message));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize("""{"role":"user","content":{"a":1}}""", PlexonJsonContext.Default.Message));
    }

    [Fact]
    public void ToolCallDecodesItsArguments()
    {
        var call = new ToolCall { Id = "c", Type = "function", Function = new FunctionCall { Name = "get_weather", Arguments = """{"city":"Athens"}""" } };
        Assert.Equal("Athens", call.DecodeArguments(TestJsonContext.Default.WeatherArgs)!.City);
        Assert.Equal("Athens", call.GetArguments().GetProperty("city").GetString());

        // No arguments read as an empty object.
        var none = call with { Function = call.Function with { Arguments = "  " } };
        Assert.Null(none.DecodeArguments(TestJsonContext.Default.WeatherArgs)!.City);
        Assert.Equal(JsonValueKind.Object, none.GetArguments().ValueKind);

        var bad = call with { Function = call.Function with { Arguments = "{not json" } };
        Assert.ThrowsAny<JsonException>(() => bad.DecodeArguments(TestJsonContext.Default.WeatherArgs));
        Assert.ThrowsAny<JsonException>(() => bad.GetArguments());
    }

    [Fact]
    public void ToolWritesItsSchema()
    {
        using var schema = JsonDocument.Parse("""{"type":"object"}""");
        var tool = new Tool { Name = "get_weather", Description = "The weather in a city.", InputSchema = schema.RootElement.Clone() };
        Assert.Equal("""{"name":"get_weather","description":"The weather in a city.","inputSchema":{"type":"object"}}""",
            JsonSerializer.Serialize(tool, PlexonJsonContext.Default.Tool));
    }

    [Fact]
    public void NamedValuesKeepTheirSpelling()
    {
        Assert.Equal("plexon-1.0", Model.Default);
        Assert.Equal("plexon-1.0-code", Model.Code);
        Assert.Equal("plexon-1.0-clinical", Model.Clinical);
        Assert.Equal("plexon-1.0-image", Model.Image);
        Assert.Equal("ask", Mode.Ask);
        Assert.Equal("summarizer", Mode.Summarizer);
        Assert.Equal("system", Role.System);
        Assert.Equal("tool", Role.Tool);
        Assert.Equal("none", ToolChoice.None);
        Assert.Equal("required", ToolChoice.Required);
        Assert.Equal("auto", ToolChoice.Auto);
    }
}
