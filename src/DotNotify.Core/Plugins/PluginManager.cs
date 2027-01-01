using System.Runtime.CompilerServices;
using DotNotify.Core.Commands;
using DotNotify.Core.Data;
using DotNotify.Sdk;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace DotNotify.Core.Plugins;

public enum PluginState { Running, Disabled, Failed }

public sealed record PluginView(
    string Id, string Name, string Version, string Description, string Author, bool Uploaded, string? Sha256, PluginState State, string? Error,
    IReadOnlyList<PluginSetting> Settings, IReadOnlyList<DataSourceInfo> Sources, IReadOnlyList<CommandDefinition> Commands, StagedPlugin? Staged);

public sealed record StagedPlugin(string Name, string Version, string Sha256, DateTimeOffset UploadedAt);

/// <summary>Loads, swaps and unloads plugins. Callers must check permissions; see <see cref="Admin.OwnerService"/>.</summary>
public sealed class PluginManager(
    IDbContextFactory<AppDb> dbs, AppOptions options, IDataProtectionProvider protection, IServiceProvider host, TimeProvider time, ILogger<PluginManager> log)
{
    readonly SemaphoreSlim _gate = new(1);
    readonly IDataProtector _secrets = protection.CreateProtector("plugin-settings");
    volatile IReadOnlyDictionary<string, PluginInstance> _plugins = new Dictionary<string, PluginInstance>();

    public IReadOnlyList<LoadedSource> Sources => [.. Running.SelectMany(p => p.Sources), .. ExtraSources];
    /// <summary>Lets tests add a source without building a plugin.</summary>
    internal IReadOnlyList<LoadedSource> ExtraSources { get; set; } = [];
    public IReadOnlyList<LoadedCommand> Commands => [.. Running.SelectMany(p => p.Commands)];
    public IReadOnlyList<(string Id, string Name)> RunningPlugins => [.. Running.Select(p => (p.Manifest.Id, p.Manifest.Name)).OrderBy(p => p.Name)];
    IEnumerable<PluginInstance> Running => _plugins.Values;

    /// <summary>Raised after plugins were added, swapped or removed.</summary>
    public event Func<Task>? Changed;

    readonly Dictionary<string, (string Error, IReadOnlyList<PluginSetting> Settings)> _failed = [];

    public async Task StartAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            await using var db = await dbs.CreateDbContextAsync(ct);
            var records = await db.Plugins.ToDictionaryAsync(p => p.Id, ct);
            foreach (var id in BuiltIn.Keys.Where(id => !records.ContainsKey(id)))
                db.Plugins.Add(records[id] = new PluginRecord { Id = id, Enabled = true });
            await db.SaveChangesAsync(ct);
            foreach (var record in records.Values.Where(r => r.Enabled))
                await LoadAsync(db, record, ct);
        }
        finally { _gate.Release(); }
        await RaiseChangedAsync();
    }

    public async Task StopAsync()
    {
        await _gate.WaitAsync();
        try { foreach (var id in _plugins.Keys.ToList()) await UnloadAsync(id); }
        finally { _gate.Release(); }
    }

    public async Task<IReadOnlyList<PluginView>> ListAsync(CancellationToken ct)
    {
        await using var db = await dbs.CreateDbContextAsync(ct);
        var views = new List<PluginView>();
        foreach (var r in await db.Plugins.AsNoTracking().OrderBy(p => p.Id).ToListAsync(ct))
        {
            var folder = FolderOf(r);
            PluginManifest? manifest = null;
            try { if (folder is not null) manifest = PluginManifest.Read(folder); } catch (Exception e) { log.LogDebug(e, "Unreadable plugin {Id}", r.Id); }
            if (folder is null && r.StagedFolder is null) continue;
            var running = _plugins.GetValueOrDefault(r.Id);
            (string Error, IReadOnlyList<PluginSetting> Settings) failed;
            lock (_failed) failed = _failed.GetValueOrDefault(r.Id);
            views.Add(new PluginView(
                r.Id, manifest?.Name ?? r.StagedName ?? r.Id, manifest?.Version ?? "", manifest?.Description ?? "", manifest?.Author ?? "",
                r.Folder is not null, r.Sha256,
                running is not null ? PluginState.Running : r.Enabled && folder is not null ? PluginState.Failed : PluginState.Disabled,
                running?.Error ?? failed.Error,
                running?.Settings ?? failed.Settings ?? [], running?.Sources.Select(s => s.Info).ToList() ?? [], running?.Commands.Select(c => c.Definition).ToList() ?? [],
                r.StagedFolder is null ? null : new StagedPlugin(r.StagedName!, r.StagedVersion!, r.StagedSha256!, r.StagedAt!.Value)));
        }
        return views;
    }

    /// <summary>Unpacks an upload and keeps it aside. Its code doesn't run until <see cref="EnableAsync"/>.</summary>
    public async Task<PluginManifest> StageAsync(Stream zip, CancellationToken ct)
    {
        var folder = Guid.NewGuid().ToString("n");
        var (manifest, sha) = await PluginPackage.UnpackAsync(zip, UploadPath(folder), ct);
        await _gate.WaitAsync(ct);
        try
        {
            await using var db = await dbs.CreateDbContextAsync(ct);
            var record = await db.Plugins.FindAsync([manifest.Id], ct);
            if (record is null) db.Plugins.Add(record = new PluginRecord { Id = manifest.Id });
            var replaced = record.StagedFolder;
            (record.StagedFolder, record.StagedSha256, record.StagedName, record.StagedVersion, record.StagedAt) =
                (folder, sha, manifest.Name, manifest.Version, time.GetUtcNow());
            await db.SaveChangesAsync(ct);
            DeleteUpload(replaced);
            return manifest;
        }
        finally { _gate.Release(); }
    }

    /// <summary>Switches a plugin on, moving to the uploaded version if one is waiting. If that version fails, the old one comes back.</summary>
    public Task<string> EnableAsync(string id, CancellationToken ct) => ChangeAsync(id, async (db, record) =>
    {
        var previous = (record.Folder, record.Sha256, record.Enabled);
        var hadVersion = FolderOf(record) is not null;
        var staged = record.StagedFolder is not null;
        if (staged)
        {
            (record.Folder, record.Sha256) = (record.StagedFolder, record.StagedSha256);
            (record.StagedFolder, record.StagedSha256, record.StagedName, record.StagedVersion, record.StagedAt) = (null, null, null, null, null);
        }
        if (FolderOf(record) is null) throw new UserErrorException("This plugin has no files. Upload it again.");

        var left = await UnloadAsync(id);
        record.Enabled = true;
        var error = await LoadAsync(db, record, ct);
        if (error is not null && staged && hadVersion)
        {
            var bad = record.Folder;
            (record.Folder, record.Sha256, record.Enabled) = previous;
            if (record.Enabled) await LoadAsync(db, record, ct);
            await db.SaveChangesAsync(ct);
            DeleteUpload(bad);
            throw new UserErrorException($"The new version didn't start, so the previous one was kept. {error}");
        }
        await db.SaveChangesAsync(ct);
        if (staged) DeleteUpload(previous.Folder);
        if (error is not null) throw new UserErrorException($"The plugin didn't start. {error}");
        return "The plugin is running." + left;
    }, ct);

    public Task<string> DisableAsync(string id, CancellationToken ct) => ChangeAsync(id, async (db, record) =>
    {
        var left = await UnloadAsync(id);
        record.Enabled = false;
        await db.SaveChangesAsync(ct);
        return "The plugin is off." + left;
    }, ct);

    /// <summary>Deletes uploaded files. A built-in plugin with the same ID takes over again. Settings and history are kept.</summary>
    public Task<string> RemoveAsync(string id, CancellationToken ct) => ChangeAsync(id, async (db, record) =>
    {
        if (record.Folder is null && record.StagedFolder is null) throw new UserErrorException("Built-in plugins can be turned off but not removed.");
        var left = await UnloadAsync(id);
        var folders = (record.Folder, record.StagedFolder);
        (record.Folder, record.Sha256, record.StagedFolder, record.StagedSha256, record.StagedName, record.StagedVersion, record.StagedAt) = (null, null, null, null, null, null, null);
        var builtIn = BuiltIn.ContainsKey(id);
        if (!builtIn) db.Plugins.Remove(record);
        else if (record.Enabled) await LoadAsync(db, record, ct);
        await db.SaveChangesAsync(ct);
        DeleteUpload(folders.Folder);
        DeleteUpload(folders.StagedFolder);
        return (builtIn ? "The uploaded version is gone, and the built-in one is used again." : "The plugin is removed.") + left;
    }, ct);

    /// <param name="values">Null keeps a value, and an empty string clears it.</param>
    public Task<string> SaveSettingsAsync(string id, IReadOnlyDictionary<string, string?> values, CancellationToken ct) => ChangeAsync(id, async (db, record) =>
    {
        IReadOnlyList<PluginSetting> known;
        lock (_failed) known = _plugins.GetValueOrDefault(id)?.Settings ?? _failed.GetValueOrDefault(id).Settings ?? [];
        foreach (var setting in known)
        {
            if (!values.TryGetValue(setting.Key, out var value) || value is null) continue;
            var row = await db.PluginSettings.FindAsync([id, setting.Key], ct);
            if (value.Length == 0)
            {
                if (row is not null) db.PluginSettings.Remove(row);
                continue;
            }
            if (row is null) db.PluginSettings.Add(row = new PluginSettingValue { PluginId = id, Key = setting.Key });
            row.Encrypted = setting.Secret;
            row.Value = setting.Secret ? _secrets.Protect(value) : value;
        }
        await db.SaveChangesAsync(ct);
        if (!record.Enabled) return "Saved.";
        var left = await UnloadAsync(id);
        if (await LoadAsync(db, record, ct) is { } error) throw new UserErrorException($"Saved, but the plugin didn't start. {error}");
        return "Saved, and the plugin restarted." + left;
    }, ct);

    /// <summary>Current values for the settings form. A secret is only reported as set or not.</summary>
    public async Task<IReadOnlyDictionary<string, string?>> GetSettingsForDisplayAsync(string id, CancellationToken ct)
    {
        await using var db = await dbs.CreateDbContextAsync(ct);
        return await db.PluginSettings.AsNoTracking().Where(s => s.PluginId == id).ToDictionaryAsync(s => s.Key, s => s.Encrypted ? null : s.Value, ct);
    }

    public void NotifyChangeHandlers(IReadOnlyList<RoadChange> changes)
    {
        foreach (var plugin in Running)
            foreach (var handler in plugin.Handlers)
                _ = Task.Run(() => RunHandlerAsync(plugin.Manifest.Id, handler, changes));
    }

    async Task RunHandlerAsync(string plugin, IRoadChangeHandler handler, IReadOnlyList<RoadChange> changes)
    {
        foreach (var change in changes)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            try { await handler.OnChangeAsync(change, timeout.Token); }
            catch (Exception e) { log.LogError(e, "A change handler of plugin {Plugin} failed", plugin); }
        }
    }

    async Task<string> ChangeAsync(string id, Func<AppDb, PluginRecord, Task<string>> change, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            await using var db = await dbs.CreateDbContextAsync(ct);
            var record = await db.Plugins.FindAsync([id], ct) ?? throw new UserErrorException("That plugin no longer exists.");
            return await change(db, record);
        }
        finally
        {
            _gate.Release();
            await RaiseChangedAsync();
        }
    }

    /// <returns>An error message, or null when it is running.</returns>
    async Task<string?> LoadAsync(AppDb db, PluginRecord record, CancellationToken ct)
    {
        lock (_failed) _failed.Remove(record.Id);
        string? error;
        IReadOnlyList<PluginSetting> settings = [];
        try
        {
            if (FolderOf(record) is not { } folder) return null;
            var values = new Dictionary<string, string>();
            foreach (var s in await db.PluginSettings.AsNoTracking().Where(s => s.PluginId == record.Id).ToListAsync(ct))
            {
                try { values[s.Key] = s.Encrypted ? _secrets.Unprotect(s.Value) : s.Value; }
                catch (System.Security.Cryptography.CryptographicException) { log.LogError("The setting {Key} of {Plugin} can't be decrypted. Enter it again.", s.Key, record.Id); }
            }
            var instance = PluginInstance.Load(folder, Path.Combine(options.DataDirectory, "plugin-data", record.Id), values, host);
            settings = instance.Settings;
            error = instance.Error ?? FindConflict(instance);
            if (error is null)
            {
                _plugins = new Dictionary<string, PluginInstance>(_plugins) { [record.Id] = instance };
                instance.StartBackgroundTasks(log);
                log.LogInformation("Plugin {Plugin} {Version} is running", record.Id, instance.Manifest.Version);
                return null;
            }
            await instance.StopAsync(log);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            error = PluginInstance.Describe(e);
        }
        log.LogError("Plugin {Plugin} was not started: {Error}", record.Id, error);
        lock (_failed) _failed[record.Id] = (error, settings);
        return error;
    }

    string? FindConflict(PluginInstance p)
    {
        foreach (var s in p.Sources)
            if (Definitions.SourceProblem(s.Info) is { } problem) return problem;
            else if (p.Sources.Count(o => o.Info.Id == s.Info.Id) > 1 || Sources.Any(o => o.Info.Id == s.Info.Id)) return $"The data source '{s.Info.Id}' already exists.";
        foreach (var c in p.Commands)
            if (Definitions.CommandProblem(c.Definition) is { } problem) return problem;
            else if (Definitions.BuiltInCommands.Contains(c.Definition.Name) || p.Commands.Count(o => o.Definition.Name == c.Definition.Name) > 1 || Commands.Any(o => o.Definition.Name == c.Definition.Name))
                return $"The command /{c.Definition.Name} already exists.";
        return Commands.Count + p.Commands.Count + Definitions.BuiltInCommands.Count > 100 ? "Discord allows at most 100 commands." : null;
    }

    /// <returns>Text to add to the result when old code is still in memory.</returns>
    async Task<string> UnloadAsync(string id)
    {
        var weak = await TakeAndStopAsync(id);
        for (var i = 0; i < 20 && weak is { IsAlive: true }; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            await Task.Delay(50);
        }
        if (weak is not { IsAlive: true }) return "";
        log.LogWarning("The old code of plugin {Plugin} is still in memory", id);
        return " Its old code is still in memory; restart the bot when convenient to free it.";
    }

    // Separate, so that no local in UnloadAsync keeps the instance alive.
    [MethodImpl(MethodImplOptions.NoInlining)]
    Task<WeakReference?> TakeAndStopAsync(string id)
    {
        if (!_plugins.TryGetValue(id, out var instance)) return Task.FromResult<WeakReference?>(null);
        var rest = new Dictionary<string, PluginInstance>(_plugins);
        rest.Remove(id);
        _plugins = rest;
        return instance.StopAsync(log);
    }

    async Task RaiseChangedAsync()
    {
        foreach (var handler in Changed?.GetInvocationList().Cast<Func<Task>>() ?? [])
            try { await handler(); } catch (Exception e) { log.LogError(e, "Reacting to a plugin change failed"); }
    }

    IReadOnlyDictionary<string, string> BuiltIn => field ??= FindBuiltIn();
    Dictionary<string, string> FindBuiltIn()
    {
        var found = new Dictionary<string, string>();
        if (!Directory.Exists(options.BuiltInPluginDirectory)) return found;
        foreach (var folder in Directory.GetDirectories(options.BuiltInPluginDirectory))
            try { found[PluginManifest.Read(folder).Id] = folder; }
            catch (UserErrorException e) { log.LogError("Skipped built-in plugin folder {Folder}: {Error}", folder, e.Message); }
        return found;
    }

    string? FolderOf(PluginRecord r) => r.Folder is { } f ? UploadPath(f) : BuiltIn.GetValueOrDefault(r.Id);
    string UploadPath(string folder) => Path.Combine(options.DataDirectory, "plugins", folder);
    void DeleteUpload(string? folder)
    {
        if (folder is null) return;
        try { Directory.Delete(UploadPath(folder), recursive: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { log.LogWarning(e, "Couldn't delete old plugin files in {Folder}", folder); }
    }
}
