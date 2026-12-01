using Plexon;

namespace CompanyChat.Tests;

/// <summary>The pieces tested on their own: the views, the citer, the addresses and the step sentences.</summary>
public sealed class PartTests
{
    [Fact]
    public void TestAnEmptyViewClearsItsSlot()
    {
        var sess = new Session("web-test");
        sess.KeepView(1, new View { Marks = [new Mark(3, 1)], Sources = [new SourceView { N = 1, Url = "https://example.com/a" }] });
        sess.KeepView(1, View.None);
        Assert.True(sess.ViewAt(1).IsEmpty, "an old view survived under its index");
    }

    // The list under a reply shows where each link goes, whatever the page calls itself, and a
    // title from the web is not allowed to run on.
    [Fact]
    public void TestASourceShowsItsHostAndAShortTitle()
    {
        var c = new Citer();
        var got = c.Add([
            new Source { Title = string.Concat(Enumerable.Repeat("Long ", 40)), Url = "https://example.com/a" },
            new Source { Title = "Same", Url = "https://example.com/b", SiteName = "example.com" },
            new Source { Title = "Shop", Url = "https://shop.example/c", SiteName = "Official Bank" },
        ]);
        Assert.Equal([
            new SourceView { Title = string.Concat(Enumerable.Repeat("Long ", 24)) + "...", Url = "https://example.com/a", Site = "example.com" },
            new SourceView { Title = "Same", Url = "https://example.com/b", Site = "example.com" },
            new SourceView { Title = "Shop", Url = "https://shop.example/c", Site = "Official Bank, shop.example" },
        ], got);
    }

    // A citation can name a page that was never among the pages found. Its source reaches the page
    // too, so it gets the same care: the host is shown and the title is cut. A site name is cut as
    // well, like a title.
    [Fact]
    public void TestACitedPageNeverFoundShowsItsHostAndAShortTitle()
    {
        var c = new Citer();
        var (n, first) = c.Cite(new Citation { Url = "https://shop.example/c", Title = string.Concat(Enumerable.Repeat("Long ", 40)) }, 0);
        var want = new SourceView { N = 1, Title = string.Concat(Enumerable.Repeat("Long ", 24)) + "...", Url = "https://shop.example/c", Site = "shop.example" };
        Assert.Equal(1, n);
        Assert.Equal(want, first);
        Assert.Equal([want], c.View(false).Sources!);

        var d = new Citer();
        var got = d.Add([new Source { Title = "Shop", Url = "https://shop.example/c", SiteName = string.Concat(Enumerable.Repeat("Bank ", 30)) }]);
        Assert.Equal(string.Concat(Enumerable.Repeat("Bank ", 12)) + "..., shop.example", Assert.Single(got).Site);
    }

    [Theory]
    [InlineData("https://example.com/a", true)]
    [InlineData("http://example.com", true)]
    [InlineData("https://shop.example@evil.example/", false)]
    [InlineData("https://user:pass@example.com/", false)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("ftp://example.com/a", false)]
    [InlineData("https:///a", false)]
    public void TestAddressesWithUserInfoAndLongHostsStayOut_Addresses(string address, bool ok)
    {
        Assert.Equal(ok, WebPages.WebAddress(address));
    }

    [Fact]
    public void TestAddressesWithUserInfoAndLongHostsStayOut_Steps()
    {
        var host = new string('a', 70) + ".example";
        Assert.Equal("Opening " + new string('a', 60) + "...", WebPages.StepSentence(new WebStep { Action = WebAction.OpenPage, Url = "https://" + host + "/" }));
        Assert.Equal("Reading a page", WebPages.StepSentence(new WebStep { Action = WebAction.ReadLink, Url = "https://user:pass@example.com/" }));
    }
}
