using DotNotify.Core.Data;
using DotNotify.Core.Discord;
using DotNotify.Core.Plugins;
using DotNotify.Sdk;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace DotNotify.Core.Roads;

/// <summary>Wakes the delivery worker when there is something to send.</summary>
public sealed class DeliverySignal
{
    readonly SemaphoreSlim _signal = new(0, 1);
    public void Notify()
    {
        try { _signal.Release(); } catch (SemaphoreFullException) { }
    }
    public Task WaitAsync(TimeSpan timeout, CancellationToken ct) => _signal.WaitAsync(timeout, ct);
}

/// <summary>Sends queued messages in order per channel, then marks the previous message about the same thing as superseded.</summary>
public sealed class DeliveryWorker(
    IDbContextFactory<AppDb> dbs, IDiscordGateway discord, PluginManager plugins, DeliverySignal signal, TimeProvider time, ILogger<DeliveryWorker> log) : BackgroundService
{
    const int MaxAttempts = 10;
    /// <summary>Older news is not worth posting, for example after a long outage.</summary>
    static readonly TimeSpan Expiry = TimeSpan.FromHours(12);
    static readonly TimeSpan Retention = TimeSpan.FromDays(90);
    DateTimeOffset _lastCleanup;

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        var recovered = false;
        while (!stop.IsCancellationRequested)
        {
            try
            {
                if (!recovered)
                {
                    await RecoverAsync(stop);
                    recovered = true;
                }
                if (discord.Ready) while (await SendDueAsync(stop) > 0) { }
                await CleanUpAsync(stop);
            }
            catch (Exception e) when (!stop.IsCancellationRequested)
            {
                log.LogError(e, "Sending notifications failed; trying again shortly");
            }
            await signal.WaitAsync(TimeSpan.FromSeconds(5), stop);
        }
    }

    /// <summary>Messages that were being sent when the app stopped go out again. At worst that repeats one message per channel.</summary>
    public async Task RecoverAsync(CancellationToken ct)
    {
        await using var db = await dbs.CreateDbContextAsync(ct);
        await db.Deliveries.Where(d => d.State == DeliveryState.Sending).ExecuteUpdateAsync(u => u.SetProperty(d => d.State, DeliveryState.Pending), ct);
    }

    public async Task<int> SendDueAsync(CancellationToken ct)
    {
        List<(long Id, ulong Channel)> due;
        await using (var db = await dbs.CreateDbContextAsync(ct))
        {
            var now = time.GetUtcNow();
            // A channel waiting to retry holds back its later messages, so they stay in order.
            var rows = await db.Deliveries
                .Where(d => d.State == DeliveryState.Pending)
                .Where(d => !db.Deliveries.Any(w => w.ChannelId == d.ChannelId && w.State == DeliveryState.Pending && w.NextAttempt > now))
                .OrderBy(d => d.Id).Take(100).Select(d => new { d.Id, d.ChannelId }).ToListAsync(ct);
            due = [.. rows.Select(r => (r.Id, r.ChannelId))];
        }
        await Parallel.ForEachAsync(due.GroupBy(d => d.Channel), new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = ct }, async (channel, token) =>
        {
            foreach (var (id, _) in channel)
                if (!await SendOneAsync(id, token)) break;
        });
        return due.Count;
    }

    /// <returns>False when the rest of the channel should wait.</returns>
    async Task<bool> SendOneAsync(long id, CancellationToken ct)
    {
        await using var db = await dbs.CreateDbContextAsync(ct);
        var d = await db.Deliveries.Include(x => x.Change).Include(x => x.Subscription).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (d is not { State: DeliveryState.Pending }) return true;
        var now = time.GetUtcNow();
        if (d.Subscription.Paused || now - d.CreatedAt > Expiry)
        {
            d.State = DeliveryState.Skipped;
            d.Error = d.Subscription.Paused ? "The notification was paused." : "Too old to send.";
            await db.SaveChangesAsync(ct);
            return true;
        }

        d.State = DeliveryState.Sending;
        d.Attempts++;
        await db.SaveChangesAsync(ct);

        try
        {
            var message = MessageRenderer.Change(d.Change.ToRoadChange(), SourceName(d.Change.SourceId), d.Change.At, d.Subscription.PingRoleId);
            d.MessageId = await discord.SendAsync(d.ChannelId, message, ct);
        }
        catch (ChannelUnavailableException e)
        {
            log.LogWarning("Paused notification {Id}: {Reason}", d.SubscriptionId, e.Message);
            d.State = DeliveryState.Failed;
            d.Error = e.Message;
            d.Subscription.Paused = true;
            d.Subscription.PauseReason = e.Message;
            await db.SaveChangesAsync(ct);
            return true;
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            log.LogWarning(e, "Sending message {Id} failed (attempt {Attempt})", d.Id, d.Attempts);
            d.Error = MessageRenderer.Cut(e.Message, 500);
            d.State = d.Attempts >= MaxAttempts ? DeliveryState.Failed : DeliveryState.Pending;
            d.NextAttempt = now + TimeSpan.FromSeconds(Math.Min(900, 5 * Math.Pow(2, d.Attempts)));
            await db.SaveChangesAsync(ct);
            return false;
        }

        d.State = DeliveryState.Sent;
        d.SentAt = time.GetUtcNow();
        d.Error = null;
        // The message is out, so record it even while shutting down.
        await db.SaveChangesAsync(CancellationToken.None);
        await SupersedeAsync(db, d, ct);
        return true;
    }

    async Task SupersedeAsync(AppDb db, Delivery newer, CancellationToken ct)
    {
        var older = await db.Deliveries.Include(x => x.Change)
            .Where(x => x.SubscriptionId == newer.SubscriptionId && x.ReportId == newer.ReportId && x.Id < newer.Id
                && x.State == DeliveryState.Sent && !x.Superseded && x.ChannelId == newer.ChannelId)
            .OrderBy(x => x.Id).ToListAsync(ct);
        foreach (var o in older)
        {
            try
            {
                var original = MessageRenderer.Change(o.Change.ToRoadChange(), SourceName(o.Change.SourceId), o.Change.At, newer.Subscription.PingRoleId);
                await discord.EditAsync(o.ChannelId, o.MessageId!.Value, MessageRenderer.Superseded(original, o.GuildId, o.ChannelId, newer.MessageId!.Value), ct);
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                // Usually someone deleted it. The new message matters more, so don't retry.
                log.LogInformation("Couldn't mark message {Id} as superseded: {Reason}", o.MessageId, e.Message);
            }
            o.Superseded = true;
        }
        if (older.Count > 0) await db.SaveChangesAsync(CancellationToken.None);
    }

    string SourceName(string id) => plugins.Sources.FirstOrDefault(s => s.Info.Id == id)?.Info.Name ?? id;

    async Task CleanUpAsync(CancellationToken ct)
    {
        var now = time.GetUtcNow();
        if (now - _lastCleanup < TimeSpan.FromHours(6)) return;
        _lastCleanup = now;
        await using var db = await dbs.CreateDbContextAsync(ct);
        var limit = now - Retention;
        await db.Changes.Where(c => c.At < limit).ExecuteDeleteAsync(ct);
    }
}
