using System.Text.Json;
using Plexon.Tests.Fake;

namespace Plexon.Tests;

/// <summary>Account.OcrAsync against the fake server. Go's ocr_test.go, case for case.</summary>
public sealed class OcrTests
{
    private const string CompanyKey = "plx_c_0123456789012345678901234567890123456789abc";
    private const string Route = "POST /api/v1/mcp";

    private static string Golden()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "testdata", "hosted_ocr_result.json")));
        return doc.RootElement.GetRawText();
    }

    // Go's TestOCRSendsTheFileAndDecodesThePages.
    [Fact]
    public async Task SendsTheFileAndDecodesThePages()
    {
        using var fs = new FakeServer();
        fs.On(Route, FakeServer.Json(200, Golden()));
        using var c = fs.NewClient(CompanyKey);

        byte[] file = [0x25, 0x50, 0x44, 0x46, 0xFF, 0xFE, 0x00, 0x7A];
        var res = await c.Account("cust-4821").OcrAsync(new OcrRequest { File = file, FileName = "lab.pdf", MaxChars = 1000 });
        Assert.Equal(3, res.PageCount);
        Assert.Equal(3, res.Pages.Count);
        Assert.Equal(1, res.Pages[0].Page);
        Assert.Equal("Glucose 92 mg/dL", res.Pages[1].Text);
        Assert.False(res.Truncated);
        Assert.Equal("Lab report\nPatient 4821\n\nGlucose 92 mg/dL\n\nSigned", res.Text);

        var sent = fs.Last();
        Assert.Equal("tools/call", sent.Header("Mcp-Method"));
        Assert.Equal("plexon_ocr", sent.Header("Mcp-Name"));
        Assert.Equal("cust-4821", sent.Header("X-Plexon-Handle"));
        var p = sent.Json().GetProperty("params");
        Assert.Equal("plexon_ocr", p.GetProperty("name").GetString());
        var args = p.GetProperty("arguments");
        Assert.Equal(file, args.GetProperty("file").GetBytesFromBase64());
        Assert.Equal("lab.pdf", args.GetProperty("filename").GetString());
        Assert.Equal(1000, args.GetProperty("max_chars").GetInt32());
        Assert.False(args.TryGetProperty("url", out _), "a call with a file must not send url");
    }

    // Go's TestOCRByAddressSendsNoFile.
    [Fact]
    public async Task ByAddressSendsNoFile()
    {
        using var fs = new FakeServer();
        fs.On(Route, FakeServer.Json(200, Golden()));
        using var c = fs.NewClient(CompanyKey);

        await c.Account("a").OcrAsync(new OcrRequest { Url = " https://files.example.com/lab.pdf?sig=1 " });
        var args = fs.Last().Json().GetProperty("params").GetProperty("arguments");
        Assert.Equal("""{"url":"https://files.example.com/lab.pdf?sig=1"}""", args.GetRawText());
    }

    // Go's TestOCRRefusesABadRequestBeforeSending.
    [Fact]
    public async Task RefusesABadRequestBeforeSending()
    {
        using var fs = new FakeServer();
        using var c = fs.NewClient(CompanyKey);
        var acct = c.Account("a");
        await Assert.ThrowsAsync<ArgumentException>(() => acct.OcrAsync(new OcrRequest()));
        await Assert.ThrowsAsync<ArgumentException>(() => acct.OcrAsync(new OcrRequest { File = new byte[] { 1 }, Url = "https://example.com/a.pdf" }));
        await Assert.ThrowsAsync<ArgumentException>(() => acct.OcrAsync(new OcrRequest { File = new byte[Account.MaxOcrFileBytes + 1] }));
        Assert.Empty(fs.Requests);
    }

    // Go's TestOCRToolSentenceIsAToolError.
    [Fact]
    public async Task AToolSentenceIsAToolException()
    {
        const string sentence = "This file could not be read. It may be damaged, protected by a password, longer than 1,000 pages, or not a PDF, Word, PowerPoint or image file.";
        using var fs = new FakeServer();
        fs.On(Route, FakeServer.Json(200, """{"jsonrpc":"2.0","id":1,"result":{"content":[{"type":"text","text":" """.TrimEnd() + sentence + """ "}],"isError":true}}""".TrimStart()));
        using var c = fs.NewClient(CompanyKey);

        var e = await Assert.ThrowsAsync<PlexonToolException>(() => c.Account("a").OcrAsync(new OcrRequest { File = new byte[] { 1 } }));
        Assert.Equal(Account.OcrTool, e.Tool);
        Assert.Equal(sentence, e.Message);
        Assert.Equal(200, e.Status);
        Assert.Equal("", e.Key);
    }

    // Go's TestOCRRefusalBeforeTheToolIsAnError.
    [Fact]
    public async Task ARefusalBeforeTheToolIsAPlexonException()
    {
        using var fs = new FakeServer();
        fs.On(Route, FakeServer.Error(429, "rate_limited", "Too many large files are being read right now. Try again in a few seconds.", "Retry-After: 5"));
        using var c = fs.NewClient(CompanyKey);

        var e = await Assert.ThrowsAsync<PlexonException>(() => c.Account("a").OcrAsync(new OcrRequest { File = new byte[] { 1 } }));
        Assert.IsNotType<PlexonToolException>(e);
        Assert.Equal(ErrorKey.RateLimited, e.Key);
        Assert.Equal(TimeSpan.FromSeconds(5), e.RetryAfter);
    }
}
