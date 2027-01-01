using System.IO.Compression;
using System.Reflection;
using DotNotify.Core;
using DotNotify.Core.Admin;
using DotNotify.Core.Commands;
using DotNotify.Core.Data;
using DotNotify.Core.Discord;
using DotNotify.Core.Plugins;
using DotNotify.Core.Roads;
using DotNotify.Sdk;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using MySqlConnector;

namespace DotNotify.IntegrationTests;

/// <summary>The real app on a real MySQL database of its own, with a fake Discord and a clock the test moves.</summary>
public sealed class TestApp : IAsyncDisposable
{
    public const ulong GuildId = 100, OtherGuild = 200, Channel = 101, Channel2 = 102, OtherChannel = 201, Role = 103, Admin = 1, OtherAdmin = 2, Owner = 9;
    public const string Password = "correct horse battery";
    public static readonly Actor AdminActor = new(Admin, "admin"), OtherActor = new(OtherAdmin, "other"), OwnerActor = new(Owner, "owner");
    public static CancellationToken Ct => TestContext.Current.CancellationToken;

    public required FakeDiscord Discord { get; init; }
    public required FakeTimeProvider Time { get; init; }
    public required ServiceProvider Services { get; init; }
    public required AppOptions Options { get; init; }

    public PluginManager Plugins => Services.GetRequiredService<PluginManager>();
    public RoadPoller Poller => Services.GetRequiredService<RoadPoller>();
    public DeliveryWorker Worker => Services.GetRequiredService<DeliveryWorker>();
    public GuildAdminService GuildAdmin => Services.GetRequiredService<GuildAdminService>();
    public OwnerService OwnerService => Services.GetRequiredService<OwnerService>();
    public CommandRouter Router => Services.GetRequiredService<CommandRouter>();
    public IRoadDataStore Store => Services.GetRequiredService<IRoadDataStore>();
    public AppDb Db() => Services.GetRequiredService<IDbContextFactory<AppDb>>().CreateDbContext();

    /// <param name="builtInSample">Ship the sample plugin as built in, so there is data from the start.</param>
    public static async Task<TestApp> StartAsync(bool builtInSample = true)
    {
        var server = Environment.GetEnvironmentVariable("TEST_MYSQL")
            ?? throw new InvalidOperationException("TEST_MYSQL is not set. Run: docker compose -f docker-compose.test.yml run --rm tests");
        var root = Directory.CreateTempSubdirectory("dotnotify-").FullName;
        var options = new AppOptions
        {
            DiscordToken = "t", DiscordClientId = "1", DiscordClientSecret = "s", PublicUrl = new("http://localhost"),
            ConnectionString = new MySqlConnectionStringBuilder(server) { Database = "t_" + Guid.NewGuid().ToString("n") }.ConnectionString,
            OwnerIds = new HashSet<ulong> { Owner }, PluginUploadPassword = Password,
            DataDirectory = Path.Combine(root, "data"), BuiltInPluginDirectory = Path.Combine(root, "builtin"),
        };
        if (builtInSample) CopySample(Path.Combine(options.BuiltInPluginDirectory, "sample"));

        var discord = new FakeDiscord();
        // An even hour, so the sample pass starts open.
        var time = new FakeTimeProvider(new DateTimeOffset(2027, 1, 1, 10, 0, 0, TimeSpan.Zero));
        var services = new ServiceCollection();
        services.AddLogging(l => l.SetMinimumLevel(LogLevel.Warning));
        services.AddDataProtection().UseEphemeralDataProtectionProvider();
        services.AddSingleton<TimeProvider>(time);
        services.AddSingleton<IDiscordGateway>(discord);
        services.AddDotNotifyCore(options);
        var provider = services.BuildServiceProvider();
        var app = new TestApp { Services = provider, Options = options, Discord = discord, Time = time };
        await ActivatorUtilities.CreateInstance<StartupWorker>(provider).StartAsync(Ct);
        var sync = provider.GetRequiredService<GuildSync>();
        await sync.StartAsync(Ct);
        await sync.SyncAllAsync();
        return app;
    }

    public Task<Subscription> SubscribeAsync(SubscriptionInput? input = null) =>
        GuildAdmin.SaveAsync(AdminActor, GuildId, null, input ?? new() { ChannelId = Channel, SourceId = "sample-passes" }, Ct);

    /// <summary>Moves the clock and polls. The sample pass closes in odd hours.</summary>
    public async Task PollAfterAsync(TimeSpan time)
    {
        Time.Advance(time);
        Assert.Equal(PollOutcome.Updated, await Poller.PollAsync("sample-passes", Ct));
    }

    static string SampleFolder => typeof(TestApp).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(a => a.Key == "SamplePlugin").Value!;
    static void CopySample(string to)
    {
        Directory.CreateDirectory(to);
        foreach (var f in Directory.GetFiles(SampleFolder)) File.Copy(f, Path.Combine(to, Path.GetFileName(f)));
    }

    public static MemoryStream SampleZip(Func<string, string>? manifest = null)
    {
        var zip = new MemoryStream();
        using (var a = new ZipArchive(zip, ZipArchiveMode.Create, leaveOpen: true))
        {
            a.CreateEntryFromFile(Path.Combine(SampleFolder, "SamplePlugin.dll"), "SamplePlugin.dll");
            a.CreateEntryFromFile(Path.Combine(SampleFolder, "SamplePlugin.deps.json"), "SamplePlugin.deps.json");
            using var w = new StreamWriter(a.CreateEntry("plugin.json").Open());
            var json = File.ReadAllText(Path.Combine(SampleFolder, "plugin.json"));
            w.Write(manifest?.Invoke(json) ?? json);
        }
        zip.Position = 0;
        return zip;
    }

    public async ValueTask DisposeAsync()
    {
        await Plugins.StopAsync();
        await using (var db = Db()) await db.Database.EnsureDeletedAsync();
        await Services.DisposeAsync();
        Directory.Delete(Path.GetDirectoryName(Options.DataDirectory)!, recursive: true);
    }
}

public sealed class FakeDiscord : IDiscordGateway
{
    ulong _next = 1000;
    public List<(ulong Channel, ulong Id, BotMessage Message)> Sent { get; } = [];
    public List<(ulong Channel, ulong Id, BotMessage Message)> Edits { get; } = [];
    public Dictionary<ulong, IReadOnlyList<CommandDefinition>> Commands { get; } = [];
    public Func<ulong, Exception?> FailSend { get; set; } = _ => null;
    public HashSet<(ulong Guild, ulong User)> Managers { get; } = [(TestApp.GuildId, TestApp.Admin), (TestApp.OtherGuild, TestApp.OtherAdmin)];

    public bool Ready { get; set; } = true;
    public List<GuildInfo> GuildList { get; } = [new(TestApp.GuildId, "Main"), new(TestApp.OtherGuild, "Other")];
    public IReadOnlyList<GuildInfo> Guilds => GuildList;
    public IReadOnlyList<ChannelInfo> GetChannels(ulong guildId) => guildId == TestApp.GuildId
        ? [new(TestApp.Channel, "roads", true), new(TestApp.Channel2, "passes", true), new(104, "locked", false)] : [new(TestApp.OtherChannel, "other", true)];
    public IReadOnlyList<RoleInfo> GetRoles(ulong guildId) => guildId == TestApp.GuildId ? [new(TestApp.Role, "Drivers", true)] : [];
    public Task RefreshGuildsAsync(CancellationToken ct) => Task.CompletedTask;
    public Task<GuildAccess> GetAccessAsync(ulong guildId, ulong userId, CancellationToken ct) =>
        Task.FromResult(Managers.Contains((guildId, userId)) ? GuildAccess.Manage : GuildAccess.None);
    public Task SetCommandsAsync(ulong guildId, IReadOnlyList<CommandDefinition> commands, CancellationToken ct)
    {
        Commands[guildId] = commands;
        return Task.CompletedTask;
    }
    public Task<ulong> SendAsync(ulong channelId, BotMessage message, CancellationToken ct)
    {
        if (FailSend(channelId) is { } e) throw e;
        lock (Sent)
        {
            Sent.Add((channelId, ++_next, message));
            return Task.FromResult(_next);
        }
    }
    public Task EditAsync(ulong channelId, ulong messageId, BotMessage message, CancellationToken ct)
    {
        lock (Sent) Edits.Add((channelId, messageId, message));
        return Task.CompletedTask;
    }
    public event Func<Task>? GuildsChanged;
    public Task RaiseGuildsChangedAsync() => GuildsChanged?.Invoke() ?? Task.CompletedTask;
}
