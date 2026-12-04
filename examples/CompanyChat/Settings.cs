using System.Globalization;
using Plexon;

namespace CompanyChat;

/// <summary>
/// The program's settings: <c>--key</c>, <c>--addr</c>, <c>--server</c>, <c>--web</c> and
/// <c>--knowledge</c>, each written with one dash or two, as <c>--key value</c> or
/// <c>--key=value</c>. The key, the address, the server and the knowledge store default to
/// environment variables, so a deployment can keep the key out of its command line. A flag wins
/// over its variable. <c>--web</c> has no variable: the web is switched on where the server starts.
/// </summary>
/// <param name="Key">The company key, <c>plx_c_...</c>.</param>
/// <param name="Addr">The address this server listens on.</param>
/// <param name="Server">The Plexon server.</param>
/// <param name="Web">Whether the help desk may search the web and read links.</param>
/// <param name="Knowledge">
/// The knowledge store of the company the help desk may search and read, by its id, slug or alias.
/// Empty for none.
/// </param>
/// <param name="Rest">
/// Every other argument, handed on to ASP.NET Core as its own command line (such as
/// <c>--environment</c>, or the settings a test host passes).
/// </param>
internal sealed record Settings(string Key, string Addr, string Server, bool Web, string Knowledge, string[] Rest)
{
    private const string Help = """
        Usage: dotnet run --project examples/CompanyChat -- [flags]

          --key string
                your company key, plx_c_... (default $PLEXON_COMPANY_KEY)
          --addr string
                the address this server listens on (default $ADDR, else "localhost:8090")
          --server string
                the Plexon server (default $PLEXON_BASE_URL, else "https://server.plexon.ai")
          --web
                let the help desk search the web and read links (each search or page read costs credits)
          --knowledge string
                let the help desk search and read this knowledge store of the company, by its id, slug or alias (each search or read costs credits; default $PLEXON_KNOWLEDGE_STORE)

        Any other argument goes to ASP.NET Core as it is.
        """;

    /// <summary>Writes how to run the program.</summary>
    public static void Usage(TextWriter w) => w.WriteLine(Help);

    /// <summary>
    /// Reads the command line and the environment. A wrong flag, or <c>-h</c>, writes the usage to
    /// <paramref name="err"/> and answers no settings, with the exit code to end with: 2 for a
    /// mistake, 0 for help.
    /// </summary>
    public static (Settings? Settings, int Exit) Parse(string[] args, Func<string, string?> env, TextWriter err)
    {
        string EnvOr(string name, string def) => env(name) is { Length: > 0 } v ? v : def;
        var key = env("PLEXON_COMPANY_KEY") ?? "";
        var addr = EnvOr("ADDR", "localhost:8090");
        var server = EnvOr("PLEXON_BASE_URL", PlexonClient.DefaultBaseUrl);
        var web = false;
        var knowledge = env("PLEXON_KNOWLEDGE_STORE") ?? "";
        var rest = new List<string>();

        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (arg.Length < 2 || arg[0] != '-')
            {
                rest.Add(arg);
                continue;
            }
            var flag = arg.TrimStart('-');
            string? value = null;
            if (flag.IndexOf('=', StringComparison.Ordinal) is var eq and >= 0)
            {
                (flag, value) = (flag[..eq], flag[(eq + 1)..]);
            }
            switch (flag)
            {
                case "h" or "help":
                    Usage(err);
                    return (null, 0);
                case "web":
                    if (value is null)
                    {
                        web = true;
                    }
                    else if (!TryBool(value, out web))
                    {
                        return Fail(err, $"invalid value \"{value}\" for flag -web");
                    }
                    break;
                case "key" or "addr" or "server" or "knowledge":
                    if (value is null)
                    {
                        if (i + 1 >= args.Length)
                        {
                            return Fail(err, "flag needs an argument: -" + flag);
                        }
                        value = args[++i];
                    }
                    _ = flag switch
                    {
                        "key" => key = value,
                        "addr" => addr = value,
                        "server" => server = value,
                        _ => knowledge = value,
                    };
                    break;
                default:
                    rest.Add(arg);
                    break;
            }
        }
        return (new Settings(key, addr, server, web, knowledge, [.. rest]), 0);
    }

    /// <summary>
    /// The URL Kestrel listens on for an address written the Go way: <c>localhost:8090</c>, or
    /// <c>:8090</c> for every interface. A full URL is taken as it is.
    /// </summary>
    public static string ListenUrl(string addr) =>
        addr.Contains("://", StringComparison.Ordinal) ? addr
        : addr.StartsWith(':') ? "http://*" + addr
        : "http://" + addr;

    private static bool TryBool(string s, out bool b)
    {
        switch (s.ToLower(CultureInfo.InvariantCulture))
        {
            case "1" or "t" or "true":
                b = true;
                return true;
            case "0" or "f" or "false":
                b = false;
                return true;
            default:
                b = false;
                return false;
        }
    }

    private static (Settings?, int) Fail(TextWriter err, string message)
    {
        err.WriteLine(message);
        Usage(err);
        return (null, 2);
    }
}
