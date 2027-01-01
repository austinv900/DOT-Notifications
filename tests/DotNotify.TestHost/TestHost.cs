using System.Runtime.Loader;
using System.Security.Claims;
using DotNotify.Core.Data;
using DotNotify.Core.Discord;
using DotNotify.Sdk;
using DotNotify.TestHost;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

[assembly: HostingStartup(typeof(TestHostStartup))]

/// <summary>Lets the unchanged app image find this assembly. See tests/browser/run.sh.</summary>
internal static class StartupHook
{
    public static void Initialize()
    {
        var path = Environment.GetEnvironmentVariable("DOTNET_STARTUP_HOOKS")!;
        AssemblyLoadContext.Default.Resolving += (context, name) => name.Name == "DotNotify.TestHost" ? context.LoadFromAssemblyPath(path) : null;
    }
}

namespace DotNotify.TestHost
{
    /// <summary>Replaces Discord with a fake and adds /test-login?user=ID. This is never part of the app image.</summary>
    public sealed class TestHostStartup : IHostingStartup, IStartupFilter
    {
        public void Configure(IWebHostBuilder builder) => builder.ConfigureServices(s =>
        {
            s.AddSingleton<IDiscordGateway, FakeDiscord>();
            s.AddSingleton<IStartupFilter>(this);
        });

        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            // Not app.Map: that changes the path base, which would limit the cookie to /test-login.
            app.Use(async (http, rest) =>
            {
                if (http.Request.Path != "/test-login")
                {
                    await rest(http);
                    return;
                }
                var user = ulong.Parse(http.Request.Query["user"]!);
                await using (var db = await http.RequestServices.GetRequiredService<IDbContextFactory<AppDb>>().CreateDbContextAsync())
                {
                    await db.UserGuilds.Where(g => g.UserId == user).ExecuteDeleteAsync();
                    db.UserGuilds.AddRange(FakeDiscord.Managed(user).Select(g => new UserGuild { UserId = user, GuildId = g.Id, Name = g.Name }));
                    if (user == 1) db.UserGuilds.Add(new UserGuild { UserId = 1, GuildId = 300, Name = "Ski Club" });
                    await db.SaveChangesAsync();
                }
                var identity = new ClaimsIdentity([new(ClaimTypes.NameIdentifier, user.ToString()), new(ClaimTypes.Name, user == 1 ? "casey" : "someone else")], "test");
                await http.SignInAsync(new ClaimsPrincipal(identity));
                http.Response.Redirect("/servers");
            });
            app.Map("/test-sent", sent => sent.Run(http => http.Response.WriteAsJsonAsync(((FakeDiscord)http.RequestServices.GetRequiredService<IDiscordGateway>()).Sent)));
            next(app);
        };
    }

    public sealed class FakeDiscord : IDiscordGateway
    {
        public List<string> Sent { get; } = [];
        public static IEnumerable<GuildInfo> Managed(ulong user) => user == 1 ? [new(100, "Cascade Overlanders")] : [new(200, "Other Server")];
        public bool Ready => true;
        public IReadOnlyList<GuildInfo> Guilds { get; } = [new(100, "Cascade Overlanders"), new(200, "Other Server")];
        public IReadOnlyList<ChannelInfo> GetChannels(ulong guildId) => [new(guildId + 1, "pass-reports", true), new(guildId + 2, "general", true), new(guildId + 3, "staff", false)];
        public IReadOnlyList<RoleInfo> GetRoles(ulong guildId) => [new(guildId + 50, "Drivers", true), new(guildId + 51, "Mods", false)];
        public Task RefreshGuildsAsync(CancellationToken ct) => Task.CompletedTask;
        public Task<GuildAccess> GetAccessAsync(ulong guildId, ulong userId, CancellationToken ct) =>
            Task.FromResult(Managed(userId).Any(g => g.Id == guildId) ? GuildAccess.Manage : GuildAccess.None);
        public Task SetCommandsAsync(ulong guildId, IReadOnlyList<CommandDefinition> commands, CancellationToken ct) => Task.CompletedTask;
        public Task<ulong> SendAsync(ulong channelId, BotMessage message, CancellationToken ct)
        {
            Sent.Add($"{channelId}: {message.Text} {message.Embeds.FirstOrDefault()?.Title}");
            return Task.FromResult((ulong)Sent.Count);
        }
        public Task EditAsync(ulong channelId, ulong messageId, BotMessage message, CancellationToken ct) => Task.CompletedTask;
        public event Func<Task>? GuildsChanged { add { value?.Invoke(); } remove { } }
    }
}
