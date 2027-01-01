using DotNotify.Core;
using DotNotify.Core.Data;
using DotNotify.Core.Discord;
using DotNotify.Web;
using DotNotify.Web.Components;
using DotNotify.Web.Discord;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using MudBlazor.Services;

// The container has no curl, so the app checks itself.
if (args is ["--healthcheck"])
{
    try
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(4) };
        var port = Environment.GetEnvironmentVariable("ASPNETCORE_HTTP_PORTS")?.Split(';')[0] ?? "8080";
        return (await http.GetAsync($"http://127.0.0.1:{port}/healthz")).IsSuccessStatusCode ? 0 : 1;
    }
    catch (Exception) { return 1; }
}

var builder = WebApplication.CreateBuilder(args);
AppOptions options;
try
{
    options = AppOptions.FromConfiguration(key => builder.Configuration[key]);
}
catch (InvalidOperationException e)
{
    Console.Error.WriteLine(e.Message);
    return 1;
}

builder.Services.AddDataProtection().SetApplicationName("DotNotify").PersistKeysToFileSystem(Directory.CreateDirectory(Path.Combine(options.DataDirectory, "keys")));
builder.Services.AddDotNotifyCore(options);
builder.Services.AddDotNotifyWorkers();
// A test host may already have supplied a fake Discord.
if (builder.Services.All(s => s.ServiceType != typeof(IDiscordGateway)))
{
    builder.Services.AddSingleton<DiscordGateway>();
    builder.Services.AddSingleton<IDiscordGateway>(sp => sp.GetRequiredService<DiscordGateway>());
    builder.Services.AddHostedService(sp => sp.GetRequiredService<DiscordGateway>());
}
builder.Services.AddDiscordLogin(options);
builder.Services.AddRazorComponents().AddInteractiveServerComponents();
builder.Services.AddMudServices(c => c.SnackbarConfiguration.PositionClass = MudBlazor.Defaults.Classes.Position.BottomCenter);

var app = builder.Build();
app.Use((http, next) =>
{
    if (http.Request.Path != "/healthz")
    {
        // Behind a proxy the request looks like plain http on an internal name. The public address is known, so use it for
        // login redirects instead of trusting headers.
        http.Request.Scheme = options.PublicUrl.Scheme;
        http.Request.Host = HostString.FromUriComponent(options.PublicUrl);
    }
    var h = http.Response.Headers;
    h.ContentSecurityPolicy = "default-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data:; connect-src 'self' ws: wss:; object-src 'none'; base-uri 'self'; frame-ancestors 'none'";
    h.XContentTypeOptions = "nosniff";
    h["Referrer-Policy"] = "same-origin";
    return next(http);
});
app.UseExceptionHandler("/error", createScopeForErrors: true);
app.UseAuthentication();
app.UseAuthorization();
app.UseAntiforgery();
app.MapStaticAssets();
app.MapLogin();
app.MapGet("/healthz", async (IDbContextFactory<AppDb> dbs, CancellationToken ct) =>
{
    await using var db = await dbs.CreateDbContextAsync(ct);
    return await db.Database.CanConnectAsync(ct) ? Results.Ok("ok") : Results.StatusCode(503);
});
app.MapRazorComponents<App>().AddInteractiveServerRenderMode();

await app.RunAsync();
return 0;
