using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text.Json;
using AspNet.Security.OAuth.Discord;
using DotNotify.Core;
using DotNotify.Core.Admin;
using DotNotify.Core.Data;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.EntityFrameworkCore;

namespace DotNotify.Web;

public static class Auth
{
    public static void AddDiscordLogin(this IServiceCollection services, AppOptions options)
    {
        var https = options.PublicUrl.Scheme == "https";
        services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
            .AddCookie(o =>
            {
                o.LoginPath = "/login";
                o.ExpireTimeSpan = TimeSpan.FromDays(7);
                o.SlidingExpiration = true;
                o.Cookie.Name = "dotnotify";
                o.Cookie.HttpOnly = true;
                o.Cookie.SameSite = SameSiteMode.Lax;
                o.Cookie.SecurePolicy = https ? CookieSecurePolicy.Always : CookieSecurePolicy.SameAsRequest;
            })
            .AddDiscord(o =>
            {
                o.ClientId = options.DiscordClientId;
                o.ClientSecret = options.DiscordClientSecret;
                o.Scope.Add("guilds");
                // The access token is used once below and then dropped.
                o.SaveTokens = false;
                o.Events.OnCreatingTicket = SaveGuildsAsync;
                o.Events.OnRemoteFailure = c =>
                {
                    c.HttpContext.RequestServices.GetRequiredService<ILogger<AppOptions>>().LogWarning("Discord login failed: {Reason}", c.Failure?.Message);
                    c.Response.Redirect("/?login=failed");
                    c.HandleResponse();
                    return Task.CompletedTask;
                };
            });
        services.AddAuthorization();
        services.AddCascadingAuthenticationState();
    }

    /// <summary>Remembers which servers the person can manage, to list them. Changes are checked live with Discord instead.</summary>
    static async Task SaveGuildsAsync(Microsoft.AspNetCore.Authentication.OAuth.OAuthCreatingTicketContext c)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://discord.com/api/v10/users/@me/guilds");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", c.AccessToken);
        using var response = await c.Backchannel.SendAsync(request, c.HttpContext.RequestAborted);
        response.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(c.HttpContext.RequestAborted));
        var userId = ulong.Parse(c.Identity!.FindFirst(ClaimTypes.NameIdentifier)!.Value, CultureInfo.InvariantCulture);
        await ReplaceGuildsAsync(c.HttpContext.RequestServices, userId, ManageableGuilds(json.RootElement), c.HttpContext.RequestAborted);
    }

    public static IReadOnlyList<(ulong Id, string Name)> ManageableGuilds(JsonElement guilds)
    {
        const ulong administrator = 1 << 3, manageGuild = 1 << 5;
        return [.. guilds.EnumerateArray()
            .Where(g => g.GetProperty("owner").GetBoolean() || (ulong.Parse(g.GetProperty("permissions").GetString()!, CultureInfo.InvariantCulture) & (administrator | manageGuild)) != 0)
            .Select(g => (ulong.Parse(g.GetProperty("id").GetString()!, CultureInfo.InvariantCulture), g.GetProperty("name").GetString() ?? ""))];
    }

    public static async Task ReplaceGuildsAsync(IServiceProvider services, ulong userId, IReadOnlyList<(ulong Id, string Name)> guilds, CancellationToken ct)
    {
        await using var db = await services.GetRequiredService<IDbContextFactory<AppDb>>().CreateDbContextAsync(ct);
        var known = await db.UserGuilds.Where(g => g.UserId == userId).ToDictionaryAsync(g => g.GuildId, ct);
        foreach (var (id, name) in guilds)
        {
            if (!known.Remove(id, out var row)) db.UserGuilds.Add(row = new UserGuild { UserId = userId, GuildId = id });
            row.Name = name;
        }
        db.UserGuilds.RemoveRange(known.Values);
        await db.SaveChangesAsync(ct);
    }

    public static void MapLogin(this WebApplication app)
    {
        app.MapGet("/login", (string? returnUrl) => Results.Challenge(new AuthenticationProperties { RedirectUri = Local(returnUrl) }, [DiscordAuthenticationDefaults.AuthenticationScheme]));
        // Antiforgery is checked because the form posts data.
        app.MapPost("/logout", async (HttpContext http, Microsoft.AspNetCore.Antiforgery.IAntiforgery antiforgery) =>
        {
            if (!await antiforgery.IsRequestValidAsync(http)) return Results.BadRequest();
            await http.SignOutAsync();
            return Results.Redirect("/");
        });
    }

    /// <summary>Only paths on this site, so a login link can't send people elsewhere.</summary>
    public static string Local(string? url) => url is ['/', ..] && !url.StartsWith("//", StringComparison.Ordinal) && !url.StartsWith("/\\", StringComparison.Ordinal) ? url : "/servers";

    public static Actor? ToActor(this ClaimsPrincipal user) =>
        ulong.TryParse(user.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var id) ? new Actor(id, user.Identity?.Name ?? "Unknown") : null;
}
