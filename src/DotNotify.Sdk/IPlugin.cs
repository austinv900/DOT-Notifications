using Microsoft.Extensions.DependencyInjection;

namespace DotNotify.Sdk;

public static class SdkInfo
{
    /// <summary>A plugin loads when its major version matches and its minor version is not newer.</summary>
    public static readonly Version Version = new(1, 0);
}

/// <summary>The entry point of a plugin. The assembly must contain exactly one public implementation with a parameterless constructor.</summary>
public interface IPlugin
{
    PluginInfo Info { get; }

    /// <summary>Registers everything the plugin adds. Runs each time the plugin is loaded, so don't start work here.</summary>
    void Configure(IPluginBuilder builder);
}

/// <param name="Id">Lowercase letters, digits and dashes. Must match the id in plugin.json.</param>
public sealed record PluginInfo(string Id, string Name, string Version)
{
    public string Description { get; init; } = "";
    public string Author { get; init; } = "";
}

public interface IPluginBuilder
{
    /// <summary>The plugin's own services. The host already provides HttpClient, TimeProvider, ILogger&lt;T&gt;,
    /// <see cref="IPluginContext"/>, <see cref="IRoadDataStore"/> and <see cref="IBotMessenger"/>.</summary>
    IServiceCollection Services { get; }

    IPluginBuilder AddDataSource<T>() where T : class, IRoadDataSource;
    IPluginBuilder AddCommand<T>() where T : class, IBotCommand;
    IPluginBuilder AddBackgroundTask<T>() where T : class, IPluginBackgroundTask;
    IPluginBuilder AddChangeHandler<T>() where T : class, IRoadChangeHandler;

    /// <summary>Declares a value the bot owner can set on the dashboard.</summary>
    IPluginBuilder AddSetting(PluginSetting setting);
}

/// <param name="Secret">Stored encrypted and never shown again after saving.</param>
public sealed record PluginSetting(string Key, string Label, string Description = "", bool Secret = false, string? Default = null);

public interface IPluginContext
{
    /// <summary>A setting's value, its default, or null. Saving settings reloads the plugin, so values don't change while it runs.</summary>
    string? GetSetting(string key);

    /// <summary>A folder the plugin may write to. It is kept across restarts and upgrades.</summary>
    string DataDirectory { get; }
}

/// <summary>Runs from when the plugin is loaded until the token is cancelled. Return soon after cancellation, or the plugin can't be unloaded.</summary>
public interface IPluginBackgroundTask
{
    Task RunAsync(CancellationToken cancellationToken);
}

/// <summary>Called after each change has been stored, for every source, including other plugins' sources.</summary>
public interface IRoadChangeHandler
{
    Task OnChangeAsync(RoadChange change, CancellationToken cancellationToken);
}

/// <summary>Read access to the latest data from every source.</summary>
public interface IRoadDataStore
{
    Task<IReadOnlyList<StoredReport>> GetReportsAsync(ReportKind? kind = null, string? sourceId = null, CancellationToken cancellationToken = default);
}

/// <summary>Sends and edits messages as the bot.</summary>
public interface IBotMessenger
{
    /// <returns>The ID of the new message.</returns>
    Task<ulong> SendAsync(ulong channelId, BotMessage message, CancellationToken cancellationToken = default);
    Task EditAsync(ulong channelId, ulong messageId, BotMessage message, CancellationToken cancellationToken = default);
}
