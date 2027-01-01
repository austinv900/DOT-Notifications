using DotNotify.Core.Data;
using DotNotify.Core.Discord;
using DotNotify.Core.Plugins;
using DotNotify.Sdk;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace DotNotify.Core.Commands;

/// <summary>Knows every command, which are on in each server, and runs them.</summary>
public sealed class CommandRouter(
    IEnumerable<IBotCommand> builtIn, PluginManager plugins, IDbContextFactory<AppDb> dbs, IDiscordGateway discord, ILogger<CommandRouter> log)
{
    static readonly TimeSpan RunTimeout = TimeSpan.FromSeconds(60);
    readonly IReadOnlyList<LoadedCommand> _builtIn = [.. builtIn.Select(c => new LoadedCommand(null, c.Definition, c))];

    public IReadOnlyList<LoadedCommand> All => [.. _builtIn, .. plugins.Commands];

    public async Task<IReadOnlyList<LoadedCommand>> EnabledAsync(ulong guildId, CancellationToken ct)
    {
        await using var db = await dbs.CreateDbContextAsync(ct);
        var off = (await db.DisabledItems.AsNoTracking().Where(d => d.GuildId == guildId).ToListAsync(ct)).Select(d => (d.Type, d.Key)).ToHashSet();
        return [.. All.Where(c => !off.Contains((GuildItemType.Command, c.Definition.Name)) && (c.PluginId is null || !off.Contains((GuildItemType.Plugin, c.PluginId))))];
    }

    public async Task<BotMessage> RunAsync(string name, CommandContext context, CancellationToken ct)
    {
        try
        {
            var command = (await EnabledAsync(context.GuildId, ct)).FirstOrDefault(c => c.Definition.Name == name);
            if (command is null) return BotMessage.FromText("That command is turned off in this server.");
            // Discord's own check can be loosened in server settings, so this one decides.
            if (command.Definition.Permission == CommandPermission.ManageServer
                && await discord.GetAccessAsync(context.GuildId, context.UserId, ct) != GuildAccess.Manage)
                return BotMessage.FromText("You need the Manage Server permission to use this command.");

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(RunTimeout);
            return await command.Command.ExecuteAsync(context, timeout.Token).WaitAsync(RunTimeout + TimeSpan.FromSeconds(2), ct);
        }
        catch (UserErrorException e)
        {
            return BotMessage.FromText(e.Message);
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            log.LogError(e, "/{Command} failed", name);
            return BotMessage.FromText("Something went wrong while running that command. The bot owner can find details in the log.");
        }
    }

    public async Task<IReadOnlyList<CommandChoice>> SuggestAsync(string name, CommandContext context, string option, string typed, CancellationToken ct)
    {
        try
        {
            var command = (await EnabledAsync(context.GuildId, ct)).FirstOrDefault(c => c.Definition.Name == name);
            if (command is null) return [];
            var found = await command.Command.AutocompleteAsync(context, option, typed, ct).WaitAsync(TimeSpan.FromMilliseconds(2500), ct);
            return [.. found.Where(c => c.Value.Length is > 0 and <= 100 && c.Name.Length > 0).Take(25).Select(c => c with { Name = c.Name.Length <= 100 ? c.Name : c.Name[..99] + "…" })];
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            log.LogWarning(e, "Suggestions for /{Command} failed", name);
            return [];
        }
    }
}

/// <summary>Keeps the server list in the database and each server's Discord commands up to date.</summary>
public sealed class GuildSync(CommandRouter router, PluginManager plugins, IDiscordGateway discord, IDbContextFactory<AppDb> dbs, TimeProvider time, ILogger<GuildSync> log) : IHostedService
{
    readonly SemaphoreSlim _gate = new(1);

    public Task StartAsync(CancellationToken ct)
    {
        discord.GuildsChanged += SyncAllAsync;
        plugins.Changed += SyncAllAsync;
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken ct)
    {
        discord.GuildsChanged -= SyncAllAsync;
        plugins.Changed -= SyncAllAsync;
        return Task.CompletedTask;
    }

    public async Task SyncAllAsync()
    {
        if (!discord.Ready) return;
        await _gate.WaitAsync();
        try
        {
            var current = discord.Guilds.ToDictionary(g => g.Id);
            await using (var db = await dbs.CreateDbContextAsync())
            {
                var known = await db.Guilds.ToDictionaryAsync(g => g.Id);
                foreach (var g in current.Values)
                {
                    if (!known.TryGetValue(g.Id, out var row)) db.Guilds.Add(row = new Guild { Id = g.Id, JoinedAt = time.GetUtcNow() });
                    row.Name = g.Name;
                    row.Present = true;
                }
                foreach (var gone in known.Values.Where(g => !current.ContainsKey(g.Id))) gone.Present = false;
                await db.SaveChangesAsync();
            }
            foreach (var id in current.Keys) await SyncCommandsAsync(id);
        }
        finally { _gate.Release(); }
    }

    public async Task SyncCommandsAsync(ulong guildId)
    {
        try
        {
            await discord.SetCommandsAsync(guildId, [.. (await router.EnabledAsync(guildId, default)).Select(c => c.Definition)], default);
        }
        catch (Exception e)
        {
            log.LogError(e, "Updating commands in server {Guild} failed", guildId);
        }
    }
}
