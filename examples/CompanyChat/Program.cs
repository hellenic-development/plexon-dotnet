// CompanyChat is a company's own server in front of the Plexon API.
//
// Three parties take part. The customer's browser talks only to this server. This server holds
// the company key, knows who the customer is, keeps each conversation, and calls Plexon. Plexon
// never sees the browser, and the browser never sees the key.
//
//     dotnet run --project examples/CompanyChat -- --key plx_c_...
//
// Then open http://localhost:8090. Run it with --help for the other flags.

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
builder.Services.AddSingleton(sp => new Shop(
    sp.GetRequiredService<PlexonClient>(),
    settings.Web,
    sp.GetRequiredService<PictureFetcher>(),
    sp.GetRequiredService<ILogger<Shop>>()));

var app = builder.Build();
app.UseDefaultFiles();
app.UseStaticFiles();
app.Services.GetRequiredService<Shop>().Map(app);

app.Logger.LogInformation("Crumb & Kettle help desk on http://{Addr}", settings.Addr);
app.Run();
return 0;
