using System.Collections.Concurrent;
using DotNotify.Core.Data;
using DotNotify.Core.Plugins;
using DotNotify.Sdk;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace DotNotify.Core.Roads;

public enum PollOutcome { Updated, Failed, TooSoon, UnknownSource }

/// <summary>Fetches each source on its own schedule, stores changes and queues messages in the same transaction.</summary>
public sealed class RoadPoller(
    IDbContextFactory<AppDb> dbs, PluginManager plugins, DeliverySignal signal, TimeProvider time, ILogger<RoadPoller> log) : BackgroundService
{
    public static readonly TimeSpan MinimumInterval = TimeSpan.FromMinutes(1);
    static readonly TimeSpan FetchTimeout = TimeSpan.FromSeconds(60);
    /// <summary>An empty answer from a source that had at least this many reports is treated as a fault...</summary>
    const int SuspiciousEmptyFrom = 5;
    /// <summary>...until it has been empty this many times in a row.</summary>
    const int EmptyAcceptedAfter = 6;

    readonly ConcurrentDictionary<string, SemaphoreSlim> _locks = new();

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5), time);
        do
        {
            try
            {
                await PollDueAsync(stop);
            }
            catch (Exception e) when (!stop.IsCancellationRequested)
            {
                log.LogError(e, "Polling failed; trying again shortly");
            }
        } while (await timer.WaitForNextTickAsync(stop));
    }

    public async Task PollDueAsync(CancellationToken ct)
    {
        Dictionary<string, DateTimeOffset?> last;
        await using (var db = await dbs.CreateDbContextAsync(ct))
            last = await db.Sources.ToDictionaryAsync(s => s.SourceId, s => s.LastAttempt, ct);

        var now = time.GetUtcNow();
        var due = plugins.Sources.Where(s =>
        {
            var every = s.Info.PollInterval < MinimumInterval ? MinimumInterval : s.Info.PollInterval;
            return last.GetValueOrDefault(s.Info.Id) is not { } at || now - at >= every;
        });
        await Task.WhenAll(due.Select(s => PollAsync(s.Info.Id, ct)));
    }

    /// <summary>Fetches one source now, unless it was tried less than a minute ago by anyone.</summary>
    public async Task<PollOutcome> PollAsync(string sourceId, CancellationToken ct)
    {
        var gate = _locks.GetOrAdd(sourceId, _ => new SemaphoreSlim(1));
        await gate.WaitAsync(ct);
        try
        {
            if (plugins.Sources.FirstOrDefault(s => s.Info.Id == sourceId) is not { } source) return PollOutcome.UnknownSource;

            await using var db = await dbs.CreateDbContextAsync(ct);
            var state = await db.Sources.FindAsync([sourceId], ct);
            if (state is null) db.Sources.Add(state = new SourceState { SourceId = sourceId });
            var now = time.GetUtcNow();
            if (now - state.LastAttempt < MinimumInterval) return PollOutcome.TooSoon;
            state.LastAttempt = now;

            IReadOnlyList<RoadReport> reports;
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(FetchTimeout);
                // WaitAsync also covers a plugin that ignores the token.
                reports = await Task.Run(() => source.Source.FetchAsync(timeout.Token), ct).WaitAsync(FetchTimeout + TimeSpan.FromSeconds(5), ct);
                reports = Validate(reports, source.Info);
                var known = await db.Reports.CountAsync(r => r.SourceId == sourceId, ct);
                if (reports.Count == 0 && known >= SuspiciousEmptyFrom && ++state.EmptyResults < EmptyAcceptedAfter)
                    throw new InvalidOperationException($"The source returned nothing, but had {known} reports before.");
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                log.LogWarning(e, "Fetching {Source} failed", sourceId);
                state.Failures++;
                state.LastError = MessageRenderer.Cut(e is OperationCanceledException or TimeoutException ? "The source took too long to answer." : e.Message, 500);
                await db.SaveChangesAsync(ct);
                return PollOutcome.Failed;
            }

            // Also start over quietly after a long gap, instead of posting days of old news at once.
            var first = state.LastSuccess is not { } success || now - success > TimeSpan.FromHours(24);
            if (reports.Count > 0) state.EmptyResults = 0;
            state.LastSuccess = now;
            state.Failures = 0;
            state.LastError = null;
            var changes = await ApplyAsync(db, source, reports, silent: first, now, ct);
            // One save, so a change and its messages are stored together or not at all.
            await db.SaveChangesAsync(ct);

            if (changes.Count > 0)
            {
                log.LogInformation("{Source}: {Count} changes", sourceId, changes.Count);
                signal.Notify();
                plugins.NotifyChangeHandlers([.. changes.Select(c => c.ToRoadChange())]);
            }
            return PollOutcome.Updated;
        }
        finally
        {
            gate.Release();
        }
    }

    async Task<List<Change>> ApplyAsync(AppDb db, LoadedSource source, IReadOnlyList<RoadReport> reports, bool silent, DateTimeOffset now, CancellationToken ct)
    {
        var id = source.Info.Id;
        var stored = await db.Reports.Where(r => r.SourceId == id).ToDictionaryAsync(r => r.ReportId, ct);
        var changes = new List<Change>();

        foreach (var report in reports)
        {
            if (!stored.Remove(report.Id, out var row))
            {
                db.Reports.Add(new StoredRoadReport { SourceId = id, ReportId = report.Id, Kind = report.Kind, Report = report, LastSeen = now, LastChanged = now });
                changes.Add(new Change { SourceId = id, ReportId = report.Id, Type = ChangeType.Added, New = report, At = now });
                continue;
            }
            if (ChangeRules.Diff(row.Report, report).Count > 0)
            {
                changes.Add(new Change { SourceId = id, ReportId = report.Id, Type = ChangeType.Updated, Old = row.Report, New = report, At = now });
                row.LastChanged = now;
            }
            row.Report = report;
            row.Kind = report.Kind;
            row.LastSeen = now;
            row.MissingCount = 0;
        }

        // Only alerts end by disappearing. A pass that vanishes is a data problem, not good news.
        foreach (var gone in stored.Values)
        {
            if (++gone.MissingCount < 2 || gone.Kind != ReportKind.Alert) continue;
            db.Reports.Remove(gone);
            changes.Add(new Change { SourceId = id, ReportId = gone.ReportId, Type = ChangeType.Cleared, Old = gone.Report, At = now });
        }

        if (silent) return [];
        db.Changes.AddRange(changes);
        if (changes.Count > 0) await QueueAsync(db, source, changes, now, ct);
        return changes;
    }

    static async Task QueueAsync(AppDb db, LoadedSource source, List<Change> changes, DateTimeOffset now, CancellationToken ct)
    {
        var subscriptions = await db.Subscriptions
            .Where(s => s.SourceId == source.Info.Id && !s.Paused)
            .Where(s => db.Guilds.Any(g => g.Id == s.GuildId && g.Present))
            .Where(s => !db.DisabledItems.Any(d => d.GuildId == s.GuildId && d.Type == GuildItemType.Plugin && d.Key == source.PluginId))
            .ToListAsync(ct);
        foreach (var change in changes)
            foreach (var s in subscriptions.Where(s => ChangeRules.Matches(s, change.ToRoadChange())))
                db.Deliveries.Add(new Delivery
                {
                    Subscription = s, Change = change, GuildId = s.GuildId, ChannelId = s.ChannelId, ReportId = change.ReportId,
                    CreatedAt = now, NextAttempt = now,
                });
    }

    static List<RoadReport> Validate(IReadOnlyList<RoadReport> reports, DataSourceInfo info)
    {
        var seen = new HashSet<string>();
        foreach (var r in reports)
        {
            if (string.IsNullOrWhiteSpace(r.Id) || r.Id.Length > 64) throw new InvalidOperationException($"'{r.Name}' has a missing or too long ID.");
            if (!seen.Add(r.Id)) throw new InvalidOperationException($"The ID '{r.Id}' was returned twice.");
        }
        return [.. reports.Select(r => r with { SourceId = info.Id, State = info.State })];
    }
}

public sealed class RoadDataStore(IDbContextFactory<AppDb> dbs, PluginManager plugins, TimeProvider time) : IRoadDataStore
{
    public async Task<IReadOnlyList<StoredReport>> GetReportsAsync(ReportKind? kind = null, string? sourceId = null, CancellationToken cancellationToken = default)
    {
        await using var db = await dbs.CreateDbContextAsync(cancellationToken);
        var active = plugins.Sources.ToDictionary(s => s.Info.Id);
        var ids = active.Keys.Where(k => sourceId is null || k == sourceId).ToList();
        var states = await db.Sources.AsNoTracking().Where(s => ids.Contains(s.SourceId)).ToDictionaryAsync(s => s.SourceId, cancellationToken);
        var rows = await db.Reports.AsNoTracking().Where(r => ids.Contains(r.SourceId) && (kind == null || r.Kind == kind)).ToListAsync(cancellationToken);
        var now = time.GetUtcNow();
        return [.. rows.Select(r =>
        {
            var info = active[r.SourceId].Info;
            var tooOld = now - r.LastSeen > info.PollInterval * 3 + TimeSpan.FromMinutes(1);
            return new StoredReport(r.Report, info.Name, r.LastSeen, tooOld || r.MissingCount > 0 || states.GetValueOrDefault(r.SourceId)?.LastError is not null);
        }).OrderBy(r => r.Report.Name, StringComparer.OrdinalIgnoreCase)];
    }
}
