using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Plexon;

namespace CompanyChat;

/// <summary>
/// Keeps the pages one reply found, numbers the ones it cites and places its citation marks. A
/// source is numbered at its first citation, one number per address, so the marks in a reply read
/// 1, 2, 3 in order and agree with the list under it. A page found and never cited gets no number.
/// <para>
/// Every address here comes from a search result or a page the model read, so it is as untrusted as
/// anything a customer writes. An address that is not a plain http or https one is dropped and never
/// passed on. The page only links to it, opened in a new tab without a referrer; it never loads it.
/// </para>
/// </summary>
internal sealed class Citer
{
    private readonly List<SourceView> _found = [];                          // the pages found, in the order first seen
    private readonly Dictionary<string, int> _seen = new(StringComparer.Ordinal);    // an address's place in _found
    private readonly Dictionary<string, int> _numbers = new(StringComparer.Ordinal); // an address's number, once cited
    private readonly List<SourceView> _cited = [];                          // the cited sources, in number order
    private readonly List<Mark> _marks = [];

    // The numbers marked since the last piece of text, so two citations of one page at one place
    // make one mark.
    private readonly HashSet<int> _here = [];

    /// <summary>
    /// Keeps the pages not seen before and answers them.
    /// <para>
    /// A page's title and site name come from the page itself, so the list under a reply could show
    /// a link whose words hide where it goes. The site shown therefore always names the address's
    /// host: the host alone when the page gave no site name, and the site name followed by the host
    /// when they differ. A title is clipped, so a page cannot fill the list with it.
    /// </para>
    /// </summary>
    public List<SourceView> Add(IEnumerable<Source> src)
    {
        var fresh = new List<SourceView>();
        foreach (var s in src)
        {
            if (_seen.ContainsKey(s.Url) || !WebPages.TryWebUrl(s.Url, out var u))
            {
                continue;
            }
            _seen[s.Url] = _found.Count;
            var r = new SourceView { Title = WebPages.Clip(s.Title ?? "", 120), Url = s.Url, Site = SiteLabel(s.SiteName ?? "", u) };
            _found.Add(r);
            fresh.Add(r);
        }
        return fresh;
    }

    /// <summary>
    /// Answers the number of the citation's mark, placed at the offset <paramref name="at"/>, 0 for
    /// none, and the source with its number when this is its first citation. A page among the
    /// results keeps the title and site the search gave it. One that was never found is shown by its
    /// host, its title cut like any other.
    /// </summary>
    public (int N, SourceView? First) Cite(Citation cit, int at)
    {
        if (!WebPages.TryWebUrl(cit.Url, out var u))
        {
            return (0, null);
        }
        SourceView? first = null;
        if (!_numbers.TryGetValue(cit.Url, out var n))
        {
            n = _cited.Count + 1;
            _numbers[cit.Url] = n;
            var s = new SourceView { N = n, Title = WebPages.Clip(cit.Title ?? "", 120), Url = cit.Url, Site = SiteLabel("", u) };
            if (_seen.TryGetValue(cit.Url, out var i))
            {
                s = s with { Site = _found[i].Site, Title = _found[i].Title ?? s.Title };
            }
            _cited.Add(s);
            first = s;
        }
        if (!_here.Add(n))
        {
            return (0, first);
        }
        _marks.Add(new Mark(at, n));
        return (n, first);
    }

    /// <summary>Tells the citer a piece of text followed its marks.</summary>
    public void Wrote() => _here.Clear();

    /// <summary>What the page needs to show the reply again: its marks, the cited sources and the pages found that it did not cite.</summary>
    public View View(bool noWeb) => new()
    {
        Marks = [.. _marks],
        Sources = [.. _cited],
        Results = [.. _found.Where(r => !_numbers.ContainsKey(r.Url))],
        NoWeb = noWeb,
    };

    /// <summary>
    /// What the list shows beside a link: the address's host, after the name the page gives itself
    /// when that is something else. A page chooses its own name and title, so the host is always
    /// there: the reader sees where the link goes whatever the page calls itself.
    /// </summary>
    private static string SiteLabel(string name, Uri u)
    {
        var host = WebPages.HostName(u);
        return name == "" || name == host ? host : WebPages.Clip(name, 60) + ", " + host;
    }
}

/// <summary>The web's addresses and steps, as the page is shown them.</summary>
internal static class WebPages
{
    // The two tools Plexon runs that reach the web. They are named here, once: a server started
    // without --web leaves them out of every call, and the tool loop words their steps and lists the
    // pages they found.
    public const string ToolWebSearch = "plexon_web_search";
    public const string ToolReadUrl = "plexon_read_url";

    public static bool IsWebTool(string name) => name is ToolWebSearch or ToolReadUrl;

    /// <summary>
    /// Parses a plain http or https address with a host. An address that carries a user name or a
    /// password is refused: the page would show it, and a link like
    /// <c>https://shop.example@other.example/</c> hides where it goes.
    /// </summary>
    public static bool TryWebUrl(string? address, [NotNullWhen(true)] out Uri? uri)
    {
        uri = null;
        if (address is null || !Uri.TryCreate(address, UriKind.Absolute, out var u) || (u.Scheme != "https" && u.Scheme != "http") || HostName(u) == "")
        {
            return false;
        }
        // Any @ in the authority, even with nothing before it, is a user part.
        var start = address.IndexOf("//", StringComparison.Ordinal) + 2;
        var end = address.IndexOfAny(['/', '?', '#'], start);
        if (u.UserInfo != "" || address[start..(end < 0 ? address.Length : end)].Contains('@', StringComparison.Ordinal))
        {
            return false;
        }
        uri = u;
        return true;
    }

    public static bool WebAddress(string address) => TryWebUrl(address, out _);

    /// <summary>The host of an address, without the brackets of an IPv6 one.</summary>
    public static string HostName(Uri u) => u.HostNameType == UriHostNameType.IPv6 ? u.Host.Trim('[', ']') : u.Host;

    /// <summary>Cuts <paramref name="s"/> to <paramref name="n"/> characters, marking the cut.</summary>
    public static string Clip(string s, int n)
    {
        var runes = s.EnumerateRunes().ToList();
        if (runes.Count <= n)
        {
            return s;
        }
        var b = new StringBuilder();
        foreach (var r in runes.Take(n))
        {
            b.Append(r.ToString());
        }
        return b.Append("...").ToString();
    }

    /// <summary>
    /// Words one step on the web for the page. It names the host of a page, never its whole
    /// address: the sentence is for reading at a glance.
    /// </summary>
    public static string StepSentence(WebStep step)
    {
        var host = "a page";
        if (TryWebUrl(step.Url, out var u))
        {
            host = Clip(HostName(u), 60);
        }
        // The model wrote the query: one line, and not too long to read.
        var query = Clip(string.Join(' ', (step.Query ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)), 80);
        return step.Action switch
        {
            WebAction.Search => "Searching the web for \"" + query + "\"",
            WebAction.OpenPage => "Opening " + host,
            WebAction.FindInPage => "Looking in " + host + " for \"" + query + "\"",
            WebAction.ReadLink => "Reading " + host,
            _ => "Looking on the web",
        };
    }

    /// <summary>
    /// Words a call to one of the web tools for the page, as <see cref="StepSentence"/> words a step
    /// of the one-call path. The model wrote the arguments; ones that do not decode still get a
    /// sentence.
    /// </summary>
    public static string ToolStep(ToolCall call)
    {
        WebToolArgs args;
        var ok = true;
        try
        {
            args = call.DecodeArguments(ShopJson.Default.WebToolArgs) ?? new();
        }
        catch (JsonException)
        {
            (args, ok) = (new(), false);
        }
        var isSearch = call.Function.Name == ToolWebSearch;
        return (isSearch, ok, args.Urls?.Count ?? 0) switch
        {
            (true, true, _) when !string.IsNullOrWhiteSpace(args.Query) =>
                StepSentence(new WebStep { Action = WebAction.Search, Query = args.Query }),
            (true, _, _) => "Searching the web",
            (false, true, 1) => StepSentence(new WebStep { Action = WebAction.ReadLink, Url = args.Urls![0] }),
            (false, true, > 1 and var n) => string.Create(CultureInfo.InvariantCulture, $"Reading {n} pages"),
            _ => "Reading a page",
        };
    }

    /// <summary>
    /// The pages a web tool's answer holds, for the list under the reply: a search's results, and
    /// the pages a read returned. A page that could not be read is left out. Text that does not
    /// decode, such as a sentence that says what was wrong with the call, holds no pages.
    /// <para>
    /// The addresses are as untrusted as the one-call path's: <see cref="Citer.Add"/> drops any that
    /// is not a plain web address.
    /// </para>
    /// </summary>
    public static List<Source> ToolPages(string text)
    {
        WebToolAnswer? answer;
        try
        {
            answer = JsonSerializer.Deserialize(text, ShopJson.Default.WebToolAnswer);
        }
        catch (JsonException)
        {
            return [];
        }
        var pages = new List<Source>();
        // A null row is skipped: the tool call is in the history already, so a throw here would
        // fail the turn after the fact.
        foreach (var r in answer?.Results ?? [])
        {
            if (r is null)
            {
                continue;
            }
            pages.Add(new Source { Title = r.Title, Url = r.Url ?? "", SiteName = r.SiteName });
        }
        foreach (var p in answer?.Pages ?? [])
        {
            if (p is not null && string.IsNullOrEmpty(p.Error))
            {
                pages.Add(new Source { Title = p.Title, Url = p.Url ?? "" });
            }
        }
        return pages;
    }

    /// <summary>
    /// A reply's text as the page shows it, without the two characters the page builds its marks
    /// from. It is the one place they are removed: the text passed on, the text a mark's place is
    /// counted in and the text the history gives back are all this text, so a mark lands where it
    /// was put.
    /// </summary>
    public static string ShownText(string s) => s.Replace("\uE000", "", StringComparison.Ordinal).Replace("\uE001", "", StringComparison.Ordinal);
}
