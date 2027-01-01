using DotNotify.Core.Commands;
using DotNotify.Core.Data;
using DotNotify.Core.Discord;
using DotNotify.Core.Plugins;
using DotNotify.Core.Roads;
using DotNotify.Sdk;
using Microsoft.EntityFrameworkCore;

namespace DotNotify.Core.Admin;

public sealed record Actor(ulong UserId, string Name);

public sealed record SubscriptionInput
{
    public ulong ChannelId { get; init; }
    public string SourceId { get; init; } = "";
    public IReadOnlyList<string> ReportIds { get; init; } = [];
    public string? Road { get; init; }
    public RoadStatus MinStatus { get; init; }
    public ChangeDetail Detail { get; init; }
    public ulong? PingRoleId { get; init; }
}

public sealed record DeliveryView(long Id, DateTimeOffset At, string Report, ulong ChannelId, DeliveryState State, string? Error);

/// <summary>Everything a server admin can do, from Discord or the dashboard. Every method first asks Discord whether
/// the person may manage this server, and only touches rows that belong to it.</summary>
public sealed class GuildAdminService(
    IDbContextFactory<AppDb> dbs, IDiscordGateway discord, PluginManager plugins, IRoadDataStore store, TimeProvider time,
    Lazy<CommandRouter> router, Lazy<GuildSync> sync)
{
    public const int MaxSubscriptions = 50;

    public async Task DemandAsync(Actor actor, ulong guildId, CancellationToken ct)
    {
        if (await discord.GetAccessAsync(guildId, actor.UserId, ct) != GuildAccess.Manage)
            throw new UserErrorException("You need the Manage Server permission in that server.");
    }

    public async Task<IReadOnlyList<Subscription>> ListAsync(Actor actor, ulong guildId, CancellationToken ct)
    {
        await DemandAsync(actor, guildId, ct);
        await using var db = await dbs.CreateDbContextAsync(ct);
        return await db.Subscriptions.AsNoTracking().Where(s => s.GuildId == guildId).OrderBy(s => s.Id).ToListAsync(ct);
    }

    /// <param name="id">Null to add a new one.</param>
    public async Task<Subscription> SaveAsync(Actor actor, ulong guildId, long? id, SubscriptionInput input, CancellationToken ct)
    {
        await DemandAsync(actor, guildId, ct);
        if (discord.GetChannels(guildId).FirstOrDefault(c => c.Id == input.ChannelId) is not { } channel) throw new UserErrorException("Choose a text channel in this server.");
        if (!channel.CanPost) throw new UserErrorException($"The bot can't post in #{channel.Name}. Give it View Channel, Send Messages and Embed Links there.");
        if (plugins.Sources.All(s => s.Info.Id != input.SourceId)) throw new UserErrorException("Choose what to post from the list.");
        if (input.ReportIds.Count > 0)
        {
            var known = (await store.GetReportsAsync(sourceId: input.SourceId, cancellationToken: ct)).Select(r => r.Report.Id).ToHashSet();
            if (!input.ReportIds.All(known.Contains)) throw new UserErrorException("One of the chosen passes is no longer listed. Choose again.");
        }
        // The everyone role has the same ID as the server.
        if (input.PingRoleId is { } role && (role == guildId || discord.GetRoles(guildId).All(r => r.Id != role))) throw new UserErrorException("Choose a role in this server. Everyone can't be pinged.");
        var road = string.IsNullOrWhiteSpace(input.Road) ? null : input.Road.Trim();
        if (road is { Length: > 50 }) throw new UserErrorException("The road name is too long.");

        await using var db = await dbs.CreateDbContextAsync(ct);
        Subscription s;
        if (id is { } existing) s = await FindAsync(db, guildId, existing, ct);
        else
        {
            if (await db.Subscriptions.CountAsync(x => x.GuildId == guildId, ct) >= MaxSubscriptions) throw new UserErrorException($"A server can have at most {MaxSubscriptions} notifications.");
            db.Subscriptions.Add(s = new Subscription { GuildId = guildId, CreatedBy = actor.UserId, CreatedAt = time.GetUtcNow() });
        }
        (s.ChannelId, s.SourceId, s.ReportIds, s.Road, s.MinStatus, s.Detail, s.PingRoleId) =
            (input.ChannelId, input.SourceId, [.. input.ReportIds.Distinct()], road, input.MinStatus, input.Detail, input.PingRoleId);
        (s.Paused, s.PauseReason) = (false, null);
        Log(db, actor, guildId, $"{(id is null ? "Added" : "Changed")} a notification for #{channel.Name}");
        await db.SaveChangesAsync(ct);
        return s;
    }

    public async Task SetPausedAsync(Actor actor, ulong guildId, long id, bool paused, CancellationToken ct)
    {
        await DemandAsync(actor, guildId, ct);
        await using var db = await dbs.CreateDbContextAsync(ct);
        var s = await FindAsync(db, guildId, id, ct);
        (s.Paused, s.PauseReason) = (paused, null);
        Log(db, actor, guildId, $"{(paused ? "Paused" : "Resumed")} notification {id}");
        await db.SaveChangesAsync(ct);
    }

    public async Task RemoveAsync(Actor actor, ulong guildId, long id, CancellationToken ct)
    {
        await DemandAsync(actor, guildId, ct);
        await using var db = await dbs.CreateDbContextAsync(ct);
        db.Subscriptions.Remove(await FindAsync(db, guildId, id, ct));
        Log(db, actor, guildId, $"Removed notification {id}");
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Posts the current conditions to the notification's channel, without pinging anyone.</summary>
    public async Task TestAsync(Actor actor, ulong guildId, long id, CancellationToken ct)
    {
        await DemandAsync(actor, guildId, ct);
        await using var db = await dbs.CreateDbContextAsync(ct);
        var s = await FindAsync(db, guildId, id, ct);
        var sample = (await store.GetReportsAsync(sourceId: s.SourceId, cancellationToken: ct)).FirstOrDefault(r => s.ReportIds.Count == 0 || s.ReportIds.Contains(r.Report.Id));
        var message = new BotMessage
        {
            Text = sample is null ? "Test notification. Updates will be posted here." : "Test notification. Updates will look like this:",
            Embeds = sample is null ? [] : [MessageRenderer.Report(sample.Report, sample.SourceName, sample)],
        };
        try { await discord.SendAsync(s.ChannelId, message, ct); }
        catch (ChannelUnavailableException e) { throw new UserErrorException(e.Message); }
    }

    public async Task<IReadOnlyList<(string Type, string Key, string Name, string Description, bool Enabled)>> GetSwitchesAsync(Actor actor, ulong guildId, CancellationToken ct)
    {
        await DemandAsync(actor, guildId, ct);
        await using var db = await dbs.CreateDbContextAsync(ct);
        var off = (await db.DisabledItems.AsNoTracking().Where(d => d.GuildId == guildId).ToListAsync(ct)).Select(d => (d.Type, d.Key)).ToHashSet();
        return
        [
            .. plugins.RunningPlugins.Select(p => (nameof(GuildItemType.Plugin), p.Id, p.Name, "Its data, notifications and commands", !off.Contains((GuildItemType.Plugin, p.Id)))),
            .. router.Value.All.Select(c => (nameof(GuildItemType.Command), c.Definition.Name, "/" + c.Definition.Name, c.Definition.Description, !off.Contains((GuildItemType.Command, c.Definition.Name)))),
        ];
    }

    public async Task SetSwitchAsync(Actor actor, ulong guildId, GuildItemType type, string key, bool enabled, CancellationToken ct)
    {
        await DemandAsync(actor, guildId, ct);
        if (key.Length is 0 or > 64) throw new UserErrorException("Unknown item.");
        await using var db = await dbs.CreateDbContextAsync(ct);
        var row = await db.DisabledItems.FindAsync([guildId, type, key], ct);
        if (enabled && row is not null) db.DisabledItems.Remove(row);
        if (!enabled && row is null) db.DisabledItems.Add(new GuildDisabledItem { GuildId = guildId, Type = type, Key = key });
        Log(db, actor, guildId, $"Turned {(enabled ? "on" : "off")} {type.ToString().ToLowerInvariant()} {key}");
        await db.SaveChangesAsync(ct);
        await sync.Value.SyncCommandsAsync(guildId);
    }

    public async Task<IReadOnlyList<DeliveryView>> GetDeliveriesAsync(Actor actor, ulong guildId, CancellationToken ct)
    {
        await DemandAsync(actor, guildId, ct);
        await using var db = await dbs.CreateDbContextAsync(ct);
        var rows = await db.Deliveries.AsNoTracking().Include(d => d.Change).Where(d => d.GuildId == guildId).OrderByDescending(d => d.Id).Take(25).ToListAsync(ct);
        return [.. rows.Select(d => new DeliveryView(d.Id, d.SentAt ?? d.CreatedAt, d.Change.ToRoadChange().Current.Name, d.ChannelId, d.State, d.Error))];
    }

    static async Task<Subscription> FindAsync(AppDb db, ulong guildId, long id, CancellationToken ct) =>
        await db.Subscriptions.FirstOrDefaultAsync(s => s.Id == id && s.GuildId == guildId, ct) ?? throw new UserErrorException("That notification doesn't exist in this server.");

    void Log(AppDb db, Actor actor, ulong guildId, string action) =>
        db.Audit.Add(new AuditEntry { At = time.GetUtcNow(), UserId = actor.UserId, UserName = MessageRenderer.Cut(actor.Name, 100), GuildId = guildId, Action = MessageRenderer.Cut(action, 500) });
}
