using System.Collections.Concurrent;
using DotNotify.Sdk;
using Microsoft.Extensions.DependencyInjection;

namespace SamplePlugin;

public sealed class Plugin : IPlugin
{
    public PluginInfo Info { get; } = new("sample", "Sample plugin", "1.0.0");

    public void Configure(IPluginBuilder builder)
    {
        builder.Services.AddSingleton<ChangeLog>();
        builder
            .AddSetting(new("greeting", "Greeting", "Used by /sample", Default: "Hello"))
            .AddDataSource<SampleSource>()
            .AddCommand<SampleCommand>()
            .AddChangeHandler<ChangeCounter>()
            .AddBackgroundTask<Heartbeat>();
    }
}

/// <summary>A data source maps a state's data to RoadReport. This one makes its data up instead of calling a DOT.</summary>
public sealed class SampleSource(TimeProvider time) : IRoadDataSource
{
    public DataSourceInfo Info { get; } = new("sample-passes", "Sample passes", "XX") { PollInterval = TimeSpan.FromMinutes(5) };

    public Task<IReadOnlyList<RoadReport>> FetchAsync(CancellationToken cancellationToken)
    {
        // Closes every other hour, so there is something to be notified about.
        var closed = time.GetUtcNow().Hour % 2 == 1;
        return Task.FromResult<IReadOnlyList<RoadReport>>(
        [
            new RoadReport
            {
                Id = "example-pass", Kind = ReportKind.MountainPass, Name = "Example Pass", Road = "SR 1", ElevationFeet = 4000,
                Status = closed ? RoadStatus.Closed : RoadStatus.Open,
                RoadCondition = closed ? "Closed for avalanche control" : "Bare and dry",
                Restrictions = [new("Both directions", closed ? "Closed" : "No restrictions", closed ? RoadStatus.Closed : RoadStatus.Open)],
            },
        ]);
    }
}

public sealed class SampleCommand(IPluginContext context, IRoadDataStore store, ChangeLog changes) : IBotCommand
{
    public CommandDefinition Definition { get; } = new("sample", "Show what the sample plugin knows") { Private = true };

    public async Task<BotMessage> ExecuteAsync(CommandContext command, CancellationToken cancellationToken)
    {
        var reports = await store.GetReportsAsync(cancellationToken: cancellationToken);
        return BotMessage.FromText($"{context.GetSetting("greeting")}, {command.UserName}. There are {reports.Count} reports, and {changes.Count} changes since I started.");
    }
}

/// <summary>A change handler hears about every change, from every source.</summary>
public sealed class ChangeCounter(ChangeLog changes) : IRoadChangeHandler
{
    public Task OnChangeAsync(RoadChange change, CancellationToken cancellationToken)
    {
        changes.Add(change);
        return Task.CompletedTask;
    }
}

/// <summary>Background work must end when the token is cancelled.</summary>
public sealed class Heartbeat(IPluginContext context, TimeProvider time) : IPluginBackgroundTask
{
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            await File.WriteAllTextAsync(Path.Combine(context.DataDirectory, "heartbeat.txt"), time.GetUtcNow().ToString("O"), cancellationToken);
            await Task.Delay(TimeSpan.FromMinutes(1), time, cancellationToken);
        }
    }
}

public sealed class ChangeLog
{
    readonly ConcurrentQueue<RoadChange> _changes = new();
    public int Count => _changes.Count;
    public void Add(RoadChange change) => _changes.Enqueue(change);
}
