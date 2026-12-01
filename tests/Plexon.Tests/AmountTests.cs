using System.Globalization;
using System.Text.Json;

namespace Plexon.Tests;

public class AmountTests
{
    [Theory]
    [InlineData(1000L, "10.00")]
    [InlineData(1050L, "10.50")]
    [InlineData(5L, "0.05")]
    [InlineData(0L, "0.00")]
    [InlineData(1999L, "19.99")]
    [InlineData(-250L, "-2.50")]
    [InlineData(100_000_000L, "1000000.00")]
    public void USDWritesDollarsWithTwoDecimals(long cents, string want)
    {
        var body = new Dictionary<string, Usd> { ["amount_usd"] = Usd.FromCents(cents) };
        var got = JsonSerializer.Serialize(body, TestJsonContext.Default.DictionaryStringUsd);
        Assert.Equal("{\"amount_usd\":" + want + "}", got);
        Assert.Equal(want, Usd.FromCents(cents).ToString());
    }

    [Fact]
    public void USDWritesDollarsWithTwoDecimals_DollarsAndCentsAgree()
    {
        Assert.Equal(Usd.FromCents(1000), Usd.Dollars(10));
        Assert.Equal(Usd.FromCents(100_000_000), Usd.Dollars(1_000_000));
    }

    [Theory]
    [InlineData("19.99", 1999L)]
    [InlineData("10", 1000L)]
    [InlineData("0.005", 1L)]
    [InlineData("-0.005", -1L)]
    [InlineData("-2.5", -250L)]
    public void USDWritesDollarsWithTwoDecimals_ReadsBackWithoutLosingACent(string json, long cents)
    {
        // 19.99 is not exact as a float: reading it back must not lose a cent.
        var u = JsonSerializer.Deserialize(json, TestJsonContext.Default.Usd);
        Assert.Equal(cents, u.Cents);
    }

    [Fact]
    public void USDReadRefusesAString()
    {
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize("\"10\"", TestJsonContext.Default.Usd));
    }

    [Fact]
    public void MeteredCreditsIsTheExactCost()
    {
        var m = JsonSerializer.Deserialize(
            """{"cost":0,"cost_microcredits":425280,"rate_card":"peak","included_used":0,"included_limit":0,"purchased":0,"pool":19999}""",
            PlexonJsonContext.Default.Metered)!;
        Assert.Equal(0.42528m, m.Credits);
        Assert.Equal(19999, m.Pool);
        Assert.Equal("peak", m.RateCard);
    }

    // Go holds these as int, which is 64 bits: a pool of 30 million dollars is past 2^31 credits.
    [Fact]
    public void MeteredHoldsCountsPastTwoToTheThirtyOne()
    {
        var m = JsonSerializer.Deserialize(
            """{"cost":3000000001,"cost_microcredits":1,"rate_card":"flat","included_used":3000000002,"included_limit":3000000003,"purchased":-3000000004,"pool":3000000000}""",
            PlexonJsonContext.Default.Metered)!;
        Assert.Equal(3_000_000_001L, m.Cost);
        Assert.Equal(3_000_000_002L, m.IncludedUsed);
        Assert.Equal(3_000_000_003L, m.IncludedLimit);
        Assert.Equal(-3_000_000_004L, m.Purchased);
        Assert.Equal(3_000_000_000L, m.Pool);
    }

    // A comma for a decimal point must never reach the wire, nor be expected on it.
    [Theory]
    [InlineData("el-GR")]
    [InlineData("de-DE")]
    public void USDIgnoresTheCurrentCulture(string culture)
    {
        var saved = (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture);
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = new CultureInfo(culture);
            var body = new Dictionary<string, Usd> { ["amount_usd"] = Usd.FromCents(-123456789) };
            Assert.Equal("{\"amount_usd\":-1234567.89}", JsonSerializer.Serialize(body, TestJsonContext.Default.DictionaryStringUsd));
            Assert.Equal("1234567.89", Usd.FromCents(123456789).ToString());
            Assert.Equal(123456789L, JsonSerializer.Deserialize("1234567.89", TestJsonContext.Default.Usd).Cents);
            Assert.Equal(-1999L, JsonSerializer.Deserialize("-19.99", TestJsonContext.Default.Usd).Cents);
        }
        finally
        {
            (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture) = saved;
        }
    }

    [Fact]
    public void AmountReadsCreditsDollarsAndMicrocredits()
    {
        var a = JsonSerializer.Deserialize("""{"credits": 19996, "usd": 199.96, "uc": 19996127520}""", PlexonJsonContext.Default.Amount)!;
        Assert.Equal(19996, a.Credits);
        Assert.Equal(199.96m, a.Usd);
        Assert.Equal(19996127520, a.Microcredits);
    }
}
