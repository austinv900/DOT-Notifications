using System.Security.Cryptography;
using System.Text;
using DotNotify.Core.Data;
using DotNotify.Core.Plugins;
using DotNotify.Core.Roads;
using Microsoft.EntityFrameworkCore;

namespace DotNotify.Core.Admin;

public sealed record SourceHealth(string Id, string Name, DateTimeOffset? LastSuccess, string? Error, int Reports);

/// <summary>Owner-only actions. Anything that runs or removes plugin code also needs the upload password.</summary>
public sealed class OwnerService(AppOptions options, PluginManager plugins, IDbContextFactory<AppDb> dbs, TimeProvider time)
{
    const int MaxFailures = 5;
    static readonly TimeSpan Lockout = TimeSpan.FromMinutes(15);
    readonly Lock _lock = new();
    int _failures;
    DateTimeOffset _lockedUntil;

    public bool IsOwner(ulong userId) => options.OwnerIds.Contains(userId);
    public bool PluginChangesAllowed => options.PluginUploadPassword is not null;

    void Demand(Actor actor)
    {
        if (!IsOwner(actor.UserId)) throw new UserErrorException("Only the bot owner can do this.");
    }

    public void DemandPassword(Actor actor, string? password)
    {
        Demand(actor);
        if (options.PluginUploadPassword is not { } expected) throw new UserErrorException("Plugin changes are off. Set PLUGIN_UPLOAD_PASSWORD to allow them.");
        lock (_lock)
        {
            var now = time.GetUtcNow();
            if (now < _lockedUntil) throw new UserErrorException("Too many wrong passwords. Try again in 15 minutes.");
            // Hashing first makes the lengths equal, so the comparison takes the same time for any input.
            if (CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(password ?? "")), SHA256.HashData(Encoding.UTF8.GetBytes(expected))))
            {
                _failures = 0;
                return;
            }
            if (++_failures >= MaxFailures) (_failures, _lockedUntil) = (0, now + Lockout);
        }
        throw new UserErrorException("That password isn't right.");
    }

    public async Task<IReadOnlyList<PluginView>> ListPluginsAsync(Actor actor, CancellationToken ct)
    {
        Demand(actor);
        return await plugins.ListAsync(ct);
    }

    public async Task<PluginManifest> UploadAsync(Actor actor, string? password, Stream zip, CancellationToken ct)
    {
        DemandPassword(actor, password);
        var manifest = await plugins.StageAsync(zip, ct);
        await LogAsync(actor, $"Uploaded plugin {manifest.Id} {manifest.Version}");
        return manifest;
    }

    public Task<string> EnableAsync(Actor actor, string? password, string id, CancellationToken ct) => RunAsync(actor, password, $"Started plugin {id}", () => plugins.EnableAsync(id, ct));
    public Task<string> DisableAsync(Actor actor, string? password, string id, CancellationToken ct) => RunAsync(actor, password, $"Turned off plugin {id}", () => plugins.DisableAsync(id, ct));
    public Task<string> RemoveAsync(Actor actor, string? password, string id, CancellationToken ct) => RunAsync(actor, password, $"Removed plugin {id}", () => plugins.RemoveAsync(id, ct));

    async Task<string> RunAsync(Actor actor, string? password, string action, Func<Task<string>> run)
    {
        DemandPassword(actor, password);
        try
        {
            var result = await run();
            await LogAsync(actor, action);
            return result;
        }
        catch (UserErrorException e)
        {
            await LogAsync(actor, $"{action}: failed. {e.Message}");
            throw;
        }
    }

    public async Task<string> SaveSettingsAsync(Actor actor, string id, IReadOnlyDictionary<string, string?> values, CancellationToken ct)
    {
        Demand(actor);
        var result = await plugins.SaveSettingsAsync(id, values, ct);
        await LogAsync(actor, $"Changed settings of plugin {id}");
        return result;
    }

    public Task<IReadOnlyDictionary<string, string?>> GetSettingsAsync(Actor actor, string id, CancellationToken ct)
    {
        Demand(actor);
        return plugins.GetSettingsForDisplayAsync(id, ct);
    }

    public async Task<IReadOnlyList<SourceHealth>> GetSourcesAsync(Actor actor, CancellationToken ct)
    {
        Demand(actor);
        await using var db = await dbs.CreateDbContextAsync(ct);
        var states = await db.Sources.AsNoTracking().ToDictionaryAsync(s => s.SourceId, ct);
        var counts = await db.Reports.GroupBy(r => r.SourceId).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count, ct);
        return [.. plugins.Sources.Select(s => new SourceHealth(s.Info.Id, s.Info.Name, states.GetValueOrDefault(s.Info.Id)?.LastSuccess, states.GetValueOrDefault(s.Info.Id)?.LastError, counts.GetValueOrDefault(s.Info.Id)))];
    }

    public async Task<IReadOnlyList<AuditEntry>> GetAuditAsync(Actor actor, CancellationToken ct)
    {
        Demand(actor);
        await using var db = await dbs.CreateDbContextAsync(ct);
        return await db.Audit.AsNoTracking().OrderByDescending(a => a.Id).Take(30).ToListAsync(ct);
    }

    async Task LogAsync(Actor actor, string action)
    {
        await using var db = await dbs.CreateDbContextAsync();
        db.Audit.Add(new AuditEntry { At = time.GetUtcNow(), UserId = actor.UserId, UserName = MessageRenderer.Cut(actor.Name, 100), Action = MessageRenderer.Cut(action, 500) });
        await db.SaveChangesAsync();
    }
}
