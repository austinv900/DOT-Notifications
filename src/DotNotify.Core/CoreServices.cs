using DotNotify.Core.Admin;
using DotNotify.Core.Commands;
using DotNotify.Core.Data;
using DotNotify.Core.Plugins;
using DotNotify.Core.Roads;
using DotNotify.Sdk;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace DotNotify.Core;

public static class CoreServices
{
    /// <summary>The caller also registers <see cref="Discord.IDiscordGateway"/> and data protection.</summary>
    public static IServiceCollection AddDotNotifyCore(this IServiceCollection services, AppOptions options)
    {
        services.AddSingleton(options);
        services.TryAddSingleton(TimeProvider.System);
        services.AddDbContextFactory<AppDb>(o => o.UseMySql(options.ConnectionString, AppDb.ServerVersion));
        services.AddSingleton<PluginManager>();
        services.AddSingleton<DeliverySignal>();
        services.AddSingleton<IRoadDataStore, RoadDataStore>();
        services.AddSingleton<RoadPoller>();
        services.AddSingleton<DeliveryWorker>();

        services.AddSingleton<IBotCommand, PassCommand>();
        services.AddSingleton<IBotCommand, RoadsCommand>();
        services.AddSingleton<IBotCommand, RefreshCommand>();
        services.AddSingleton<IBotCommand, NotifyCommand>();
        services.AddSingleton<CommandRouter>();
        services.AddSingleton<GuildSync>();
        // /notify uses the admin service, which lists and syncs commands, which include /notify. Lazy breaks the loop.
        services.AddSingleton(sp => new Lazy<CommandRouter>(sp.GetRequiredService<CommandRouter>));
        services.AddSingleton(sp => new Lazy<GuildSync>(sp.GetRequiredService<GuildSync>));
        services.AddSingleton<GuildAdminService>();
        services.AddSingleton<OwnerService>();
        return services;
    }

    /// <summary>Background work, in the order it must start.</summary>
    public static IServiceCollection AddDotNotifyWorkers(this IServiceCollection services)
    {
        services.AddHostedService<StartupWorker>();
        services.AddHostedService(sp => sp.GetRequiredService<GuildSync>());
        services.AddHostedService(sp => sp.GetRequiredService<RoadPoller>());
        services.AddHostedService(sp => sp.GetRequiredService<DeliveryWorker>());
        return services;
    }
}

/// <summary>Updates the database and loads plugins before anything else runs.</summary>
public sealed class StartupWorker(IDbContextFactory<AppDb> dbs, PluginManager plugins, ILogger<StartupWorker> log) : IHostedService
{
    public async Task StartAsync(CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await using var db = await dbs.CreateDbContextAsync(ct);
                await db.Database.MigrateAsync(ct);
                break;
            }
            // MySQL needs a while on its first start. A wrong password won't fix itself.
            catch (Exception e) when (attempt < 30 && !ct.IsCancellationRequested && e.GetBaseException() is not MySqlConnector.MySqlException { ErrorCode: MySqlConnector.MySqlErrorCode.AccessDenied })
            {
                log.LogWarning("The database isn't ready ({Reason}). Trying again in 2 seconds.", e.GetBaseException().Message);
                await Task.Delay(TimeSpan.FromSeconds(2), ct);
            }
        }
        await plugins.StartAsync(ct);
    }

    public Task StopAsync(CancellationToken ct) => plugins.StopAsync();
}
