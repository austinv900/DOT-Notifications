using System.Reflection;
using System.Runtime.Loader;
using DotNotify.Sdk;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace DotNotify.Core.Plugins;

public sealed record LoadedSource(string PluginId, DataSourceInfo Info, IRoadDataSource Source);
public sealed record LoadedCommand(string? PluginId, CommandDefinition Definition, IBotCommand Command);

/// <summary>Keeps a plugin's own libraries separate. Only the SDK and what ships with .NET come from the host.</summary>
sealed class PluginLoadContext(string assemblyPath) : AssemblyLoadContext(Path.GetFileNameWithoutExtension(assemblyPath), isCollectible: true)
{
    static readonly string SdkName = typeof(IPlugin).Assembly.GetName().Name!;
    readonly AssemblyDependencyResolver _resolver = new(assemblyPath);

    protected override Assembly? Load(AssemblyName name)
    {
        // The SDK must be the host's copy, or the plugin's IPlugin would be a different type.
        if (name.Name == SdkName) return null;
        return _resolver.ResolveAssemblyToPath(name) is { } path ? LoadFile(path) : null;
    }

    /// <summary>Loads from memory so the file can be deleted while the plugin runs.</summary>
    public Assembly LoadFile(string path)
    {
        using var stream = new MemoryStream(File.ReadAllBytes(path));
        return LoadFromStream(stream);
    }

    protected override IntPtr LoadUnmanagedDll(string name) =>
        _resolver.ResolveUnmanagedDllToPath(name) is { } path ? LoadUnmanagedDllFromPath(path) : IntPtr.Zero;
}

sealed class PluginBuilder : IPluginBuilder
{
    public IServiceCollection Services { get; } = new ServiceCollection();
    public List<PluginSetting> Settings { get; } = [];
    public IPluginBuilder AddDataSource<T>() where T : class, IRoadDataSource { Services.AddSingleton<IRoadDataSource, T>(); return this; }
    public IPluginBuilder AddCommand<T>() where T : class, IBotCommand { Services.AddSingleton<IBotCommand, T>(); return this; }
    public IPluginBuilder AddBackgroundTask<T>() where T : class, IPluginBackgroundTask { Services.AddSingleton<IPluginBackgroundTask, T>(); return this; }
    public IPluginBuilder AddChangeHandler<T>() where T : class, IRoadChangeHandler { Services.AddSingleton<IRoadChangeHandler, T>(); return this; }
    public IPluginBuilder AddSetting(PluginSetting setting)
    {
        if (setting.Key.Length is 0 or > 64 || Settings.Any(s => s.Key == setting.Key)) throw new InvalidOperationException($"The setting key '{setting.Key}' is invalid or used twice.");
        Settings.Add(setting);
        return this;
    }
}

sealed class PluginContext(string dataDirectory, IReadOnlyDictionary<string, string> values, IReadOnlyList<PluginSetting> settings) : IPluginContext
{
    public string DataDirectory => dataDirectory;
    public string? GetSetting(string key) =>
        values.TryGetValue(key, out var v) && v.Length > 0 ? v : settings.FirstOrDefault(s => s.Key == key)?.Default;
}

/// <summary>One running plugin.</summary>
sealed class PluginInstance
{
    PluginLoadContext? _context;
    ServiceProvider? _services;
    HttpClient? _http;
    readonly CancellationTokenSource _stop = new();
    Task _background = Task.CompletedTask;

    public required PluginManifest Manifest { get; init; }
    public IReadOnlyList<PluginSetting> Settings { get; private set; } = [];
    public IReadOnlyList<LoadedSource> Sources { get; private set; } = [];
    public IReadOnlyList<LoadedCommand> Commands { get; private set; } = [];
    public IReadOnlyList<IRoadChangeHandler> Handlers { get; private set; } = [];
    public string? Error { get; set; }

    public static PluginInstance Load(string folder, string dataDirectory, IReadOnlyDictionary<string, string> settings, IServiceProvider host)
    {
        var manifest = PluginManifest.Read(folder);
        var instance = new PluginInstance { Manifest = manifest };
        try
        {
            instance.Start(Path.GetFullPath(Path.Combine(folder, manifest.Assembly)), dataDirectory, settings, host);
        }
        catch (Exception e)
        {
            instance.Error = Describe(e);
            host.GetRequiredService<ILogger<PluginManager>>().LogError(e, "Plugin {Plugin} failed to start", manifest.Id);
        }
        return instance;
    }

    void Start(string assemblyPath, string dataDirectory, IReadOnlyDictionary<string, string> settings, IServiceProvider host)
    {
        _context = new PluginLoadContext(assemblyPath);
        var types = _context.LoadFile(assemblyPath).GetExportedTypes().Where(t => typeof(IPlugin).IsAssignableFrom(t) && t is { IsAbstract: false, IsInterface: false }).ToList();
        if (types.Count != 1) throw new InvalidOperationException($"Expected one public class that implements IPlugin, found {types.Count}.");
        var plugin = (IPlugin)Activator.CreateInstance(types[0])!;
        if (plugin.Info.Id != Manifest.Id) throw new InvalidOperationException($"The plugin calls itself '{plugin.Info.Id}', but plugin.json says '{Manifest.Id}'.");

        var builder = new PluginBuilder();
        plugin.Configure(builder);
        Settings = builder.Settings;

        Directory.CreateDirectory(dataDirectory);
        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("DotNotify/1.0");
        var services = builder.Services;
        services.TryAddSingleton(_http);
        services.TryAddSingleton(host.GetRequiredService<TimeProvider>());
        services.TryAddSingleton(host.GetRequiredService<ILoggerFactory>());
        services.TryAddSingleton(typeof(ILogger<>), typeof(Logger<>));
        services.AddSingleton<IPluginContext>(new PluginContext(dataDirectory, settings, Settings));
        // Looked up on first use, because both depend on the plugin manager.
        services.AddSingleton<IRoadDataStore>(new LazyStore(host));
        services.AddSingleton<IBotMessenger>(new LazyMessenger(host));
        _services = services.BuildServiceProvider();

        Sources = [.. _services.GetServices<IRoadDataSource>().Select(s => new LoadedSource(Manifest.Id, s.Info, s))];
        Commands = [.. _services.GetServices<IBotCommand>().Select(c => new LoadedCommand(Manifest.Id, c.Definition, c))];
        Handlers = [.. _services.GetServices<IRoadChangeHandler>()];
    }

    public void StartBackgroundTasks(ILogger log)
    {
        if (_services is null) return;
        var token = _stop.Token;
        _background = Task.WhenAll(_services.GetServices<IPluginBackgroundTask>().Select(t => Task.Run(async () =>
        {
            try { await t.RunAsync(token); }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception e)
            {
                log.LogError(e, "A background task of plugin {Plugin} stopped", Manifest.Id);
                Error = $"A background task stopped: {Describe(e)}";
            }
        })));
    }

    /// <summary>Stops the plugin and returns a reference that dies once its code has left memory.</summary>
    public async Task<WeakReference?> StopAsync(ILogger log)
    {
        await _stop.CancelAsync();
        try { await _background.WaitAsync(TimeSpan.FromSeconds(10)); }
        catch (TimeoutException) { log.LogWarning("Plugin {Plugin} didn't stop its background work in time", Manifest.Id); }
        Sources = []; Commands = []; Handlers = [];
        _background = Task.CompletedTask;
        if (_services is not null)
            try { await _services.DisposeAsync(); } catch (Exception e) { log.LogWarning(e, "Plugin {Plugin} failed while stopping", Manifest.Id); }
        _services = null;
        _http?.Dispose();
        return Unload();
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    WeakReference? Unload()
    {
        if (_context is null) return null;
        var weak = new WeakReference(_context);
        _context.Unload();
        _context = null;
        return weak;
    }

    public static string Describe(Exception e) => e is TargetInvocationException { InnerException: { } inner } ? inner.Message : e.Message;

    sealed class LazyStore(IServiceProvider host) : IRoadDataStore
    {
        public Task<IReadOnlyList<StoredReport>> GetReportsAsync(ReportKind? kind, string? sourceId, CancellationToken ct) =>
            host.GetRequiredService<IRoadDataStore>().GetReportsAsync(kind, sourceId, ct);
    }

    sealed class LazyMessenger(IServiceProvider host) : IBotMessenger
    {
        IBotMessenger Bot => host.GetRequiredService<Discord.IDiscordGateway>();
        public Task<ulong> SendAsync(ulong channelId, BotMessage message, CancellationToken ct) => Bot.SendAsync(channelId, message, ct);
        public Task EditAsync(ulong channelId, ulong messageId, BotMessage message, CancellationToken ct) => Bot.EditAsync(channelId, messageId, message, ct);
    }
}
