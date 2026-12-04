// CompanyChat is a company's own server in front of the Plexon API.
//
// Three parties take part. The customer's browser talks only to this server. This server holds
// the company key, knows who the customer is, keeps each conversation, and calls Plexon. Plexon
// never sees the browser, and the browser never sees the key.
//
//     dotnet run --project examples/CompanyChat -- --key plx_c_...
//
// Then open http://localhost:8090. Run it with --help for the other flags, such as --web and
// --knowledge.

using CompanyChat;
using Plexon;

var (settings, exit) = Settings.Parse(args, Environment.GetEnvironmentVariable, Console.Error);
if (settings is null)
{
    return exit;
}
if (!settings.Key.StartsWith("plx_c_", StringComparison.Ordinal))
{
    Console.Error.WriteLine("A company key is needed: --key plx_c_... or PLEXON_COMPANY_KEY.");
    Settings.Usage(Console.Error);
    return 2;
}

using var client = new PlexonClient(settings.Key, new PlexonClientOptions { BaseUrl = settings.Server, UserAgent = "company-chat-example" });

var builder = WebApplication.CreateBuilder(settings.Rest);
builder.WebHost.UseUrls(Settings.ListenUrl(settings.Addr));
builder.WebHost.ConfigureKestrel(k => k.Limits.RequestHeadersTimeout = TimeSpan.FromSeconds(10));
builder.Services.AddSingleton(client);
builder.Services.AddSingleton<PictureFetcher>(Pictures.FetchPublicPictureAsync);

var app = builder.Build();
app.UseDefaultFiles();
app.UseStaticFiles();

// The client from the services, not the one above: a test host puts a client of its own there.
var plexon = app.Services.GetRequiredService<PlexonClient>();
// --knowledge names one store of the company. It is found once, here, before the server listens,
// and a value that names none ends the program.
DeskStore? store = null;
if (settings.Knowledge.Trim() is { Length: > 0 } knowledge)
{
    (store, var error) = await KnowledgeDesk.FindStoreAsync(plexon, knowledge);
    if (store is null)
    {
        Console.Error.WriteLine(error);
        return 1;
    }
    app.Logger.LogInformation("Reading the knowledge store \"{Name}\" ({Slug})", store.Name, store.Slug);
}
new Shop(
    plexon,
    settings.Web,
    store,
    app.Services.GetRequiredService<PictureFetcher>(),
    app.Services.GetRequiredService<ILogger<Shop>>()).Map(app);

app.Logger.LogInformation("Crumb & Kettle help desk on http://{Addr}", settings.Addr);
await app.RunAsync();
return 0;
