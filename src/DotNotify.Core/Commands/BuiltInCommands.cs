using DotNotify.Core.Admin;
using DotNotify.Core.Data;
using DotNotify.Core.Plugins;
using DotNotify.Core.Roads;
using DotNotify.Sdk;

namespace DotNotify.Core.Commands;

public sealed class PassCommand(IRoadDataStore store) : IBotCommand
{
    public CommandDefinition Definition { get; } = new("pass", "Show current conditions at a mountain pass")
    {
        Options = [new("name", "Start typing the pass name", CommandOptionType.String) { Required = true, Autocomplete = true }],
    };

    public async Task<BotMessage> ExecuteAsync(CommandContext context, CancellationToken ct)
    {
        var typed = context.GetString("name") ?? "";
        var passes = await store.GetReportsAsync(ReportKind.MountainPass, cancellationToken: ct);
        var found = passes.Where(p => ReportKey.Of(p.Report) == typed).ToList();
        if (found.Count == 0) found = [.. passes.Where(p => p.Report.Name.Contains(typed, StringComparison.OrdinalIgnoreCase))];
        return found switch
        {
            [] => BotMessage.FromText(passes.Count == 0 ? "No pass data has arrived yet. Try again in a minute." : "No pass matches that name."),
            [var one] => new BotMessage { Embeds = [MessageRenderer.Report(one.Report, one.SourceName, one)] },
            _ => BotMessage.FromText("More than one pass matches: " + string.Join(", ", found.Take(10).Select(p => p.Report.Name))),
        };
    }

    public async Task<IReadOnlyList<CommandChoice>> AutocompleteAsync(CommandContext context, string option, string typed, CancellationToken ct) =>
        [.. (await store.GetReportsAsync(ReportKind.MountainPass, cancellationToken: ct))
            .Where(p => p.Report.Name.Contains(typed, StringComparison.OrdinalIgnoreCase))
            .Select(p => new CommandChoice($"{p.Report.Name} ({p.Report.State})", ReportKey.Of(p.Report))).Where(c => c.Value.Length <= 100).Take(25)];
}

public sealed class RoadsCommand(IRoadDataStore store) : IBotCommand
{
    public CommandDefinition Definition { get; } = new("roads", "Show active road alerts")
    {
        Options = [new("road", "Only this road, such as I-90 or SR 20") { Autocomplete = true }],
    };

    public async Task<BotMessage> ExecuteAsync(CommandContext context, CancellationToken ct)
    {
        var road = context.GetString("road");
        var alerts = (await store.GetReportsAsync(cancellationToken: ct)).Where(r => r.Report.Kind != ReportKind.MountainPass)
            .Where(r => string.IsNullOrWhiteSpace(road) || ChangeRules.RoadKey(r.Report.Road ?? "") == ChangeRules.RoadKey(road))
            .OrderByDescending(r => r.Report.Status).ThenByDescending(r => r.Report.UpdatedAt).ToList();
        if (alerts.Count == 0) return BotMessage.FromText(string.IsNullOrWhiteSpace(road) ? "No active road alerts are listed." : $"No active alerts are listed for {road}.");

        // A Discord message may hold 6,000 characters across its embeds.
        var fields = alerts.Take(10).Select(a => new BotField(
            MessageRenderer.Cut($"{(a.Report.Status == RoadStatus.Closed ? "CLOSED · " : "")}{a.Report.Name}", 250),
            MessageRenderer.Cut(a.Report.Details ?? a.Report.RoadCondition ?? ChangeRules.StatusText(a.Report.Status), 300))).ToList();
        var stale = alerts.Any(a => a.Stale) ? " · May be out of date: the latest check failed" : "";
        return new BotMessage
        {
            Embeds = [new BotEmbed
            {
                Title = string.IsNullOrWhiteSpace(road) ? "Active road alerts" : $"Active alerts on {MessageRenderer.Cut(road, 50)}",
                Color = MessageRenderer.Color(alerts[0].Report.Status), Fields = fields,
                Footer = (alerts.Count > 10 ? $"Showing 10 of {alerts.Count}, most serious first" : $"{alerts.Count} {(alerts.Count == 1 ? "alert" : "alerts")}") + stale,
                Timestamp = alerts.Min(a => a.LastChecked),
            }],
        };
    }

    public async Task<IReadOnlyList<CommandChoice>> AutocompleteAsync(CommandContext context, string option, string typed, CancellationToken ct) =>
        [.. (await store.GetReportsAsync(cancellationToken: ct)).Where(r => r.Report.Kind != ReportKind.MountainPass)
            .Select(r => r.Report.Road).OfType<string>().Where(r => r.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(r => ChangeRules.RoadKey(r).Contains(ChangeRules.RoadKey(typed), StringComparison.Ordinal)).Order().Take(25).Select(r => new CommandChoice(r, r))];
}

public sealed class RefreshCommand(PluginManager plugins, RoadPoller poller) : IBotCommand
{
    public CommandDefinition Definition { get; } = new("refresh", "Check the DOT for new conditions now") { Permission = CommandPermission.ManageServer, Private = true };

    public async Task<BotMessage> ExecuteAsync(CommandContext context, CancellationToken ct)
    {
        var sources = plugins.Sources;
        if (sources.Count == 0) return BotMessage.FromText("No data sources are running.");
        var results = await Task.WhenAll(sources.Select(async s => (s.Info.Name, Outcome: await poller.PollAsync(s.Info.Id, ct))));
        return BotMessage.FromText(string.Join("\n", results.Select(r => $"{r.Name}: " + r.Outcome switch
        {
            PollOutcome.Updated => "checked. Any changes are being posted now.",
            PollOutcome.TooSoon => "already checked less than a minute ago.",
            _ => "couldn't be reached. Showing the last known data.",
        })));
    }
}

public sealed class NotifyCommand(GuildAdminService admin, PluginManager plugins, IRoadDataStore store) : IBotCommand
{
    static readonly IReadOnlyList<CommandChoice> Levels =
    [
        new("Everything", nameof(RoadStatus.Unknown)), new("Advisory or worse", nameof(RoadStatus.Advisory)), new("Traction tires advised or worse", nameof(RoadStatus.TractionAdvised)),
        new("Chains required or closed", nameof(RoadStatus.ChainsRequired)), new("Closures only", nameof(RoadStatus.Closed)),
    ];

    public CommandDefinition Definition { get; } = new("notify", "Choose which pass and road updates are posted where")
    {
        Permission = CommandPermission.ManageServer, Private = true,
        Subcommands =
        [
            new("add", "Post updates to a channel")
            {
                Options =
                [
                    new("what", "A pass, or everything from a source") { Required = true, Autocomplete = true },
                    new("channel", "Where to post. Default: this channel", CommandOptionType.Channel),
                    new("level", "How serious it must be") { Choices = Levels },
                    new("road", "Only this road, such as I-90"),
                    new("ping", "Role to ping", CommandOptionType.Role),
                    new("status_only", "Skip weather and wording changes", CommandOptionType.Boolean),
                ],
            },
            new("list", "Show this server's notifications"),
            new("remove", "Remove a notification") { Options = [new("id", "Number from /notify list", CommandOptionType.Integer) { Required = true }] },
            new("test", "Post a test message") { Options = [new("id", "Number from /notify list", CommandOptionType.Integer) { Required = true }] },
        ],
    };

    public async Task<BotMessage> ExecuteAsync(CommandContext c, CancellationToken ct)
    {
        var actor = new Actor(c.UserId, c.UserName);
        var id = c.Get<long>("id") ?? 0;
        switch (c.Subcommand)
        {
            case "add":
                var (source, report) = ReportKey.Parse(c.GetString("what") ?? "");
                var added = await admin.SaveAsync(actor, c.GuildId, null, new SubscriptionInput
                {
                    ChannelId = c.Get<ulong>("channel") ?? c.ChannelId, SourceId = source, ReportIds = report is null ? [] : [report], Road = c.GetString("road"),
                    MinStatus = Enum.TryParse<RoadStatus>(c.GetString("level"), out var level) ? level : RoadStatus.Unknown,
                    Detail = c.Get<bool>("status_only") == true ? ChangeDetail.StatusOnly : ChangeDetail.All,
                    PingRoleId = c.Get<ulong>("ping"),
                }, ct);
                return BotMessage.FromText($"Added notification {added.Id}: {await DescribeAsync(added, ct)}\nRun `/notify test id:{added.Id}` to check that it can post.");
            case "list":
                var all = await admin.ListAsync(actor, c.GuildId, ct);
                if (all.Count == 0) return BotMessage.FromText("No notifications yet. Add one with `/notify add`.");
                var lines = new List<string>();
                foreach (var s in all) lines.Add($"**{s.Id}** · {await DescribeAsync(s, ct)}{(s.Paused ? $" · paused{(s.PauseReason is { } r ? $": {r}" : "")}" : "")}");
                return BotMessage.FromText(MessageRenderer.Cut(string.Join("\n", lines), 1900));
            case "remove":
                await admin.RemoveAsync(actor, c.GuildId, id, ct);
                return BotMessage.FromText($"Removed notification {id}.");
            case "test":
                await admin.TestAsync(actor, c.GuildId, id, ct);
                return BotMessage.FromText("Test message posted.");
            default:
                return BotMessage.FromText("Unknown subcommand.");
        }
    }

    async Task<string> DescribeAsync(Subscription s, CancellationToken ct)
    {
        var names = s.ReportIds.Count == 0 ? [] : (await store.GetReportsAsync(sourceId: s.SourceId, cancellationToken: ct)).Where(r => s.ReportIds.Contains(r.Report.Id)).Select(r => r.Report.Name).ToList();
        var what = names.Count switch { 0 => plugins.Sources.FirstOrDefault(x => x.Info.Id == s.SourceId)?.Info.Name ?? s.SourceId, <= 3 => string.Join(", ", names), _ => $"{names.Count} passes" };
        return $"{what}{(s.Road is { } road ? $" on {road}" : "")} → <#{s.ChannelId}>";
    }

    public async Task<IReadOnlyList<CommandChoice>> AutocompleteAsync(CommandContext context, string option, string typed, CancellationToken ct)
    {
        var sources = plugins.Sources.Select(s => new CommandChoice($"Everything from {s.Info.Name}", s.Info.Id));
        var passes = (await store.GetReportsAsync(ReportKind.MountainPass, cancellationToken: ct)).Select(p => new CommandChoice($"{p.Report.Name} ({p.Report.State})", ReportKey.Of(p.Report)));
        return [.. sources.Concat(passes).Where(c => c.Name.Contains(typed, StringComparison.OrdinalIgnoreCase)).Take(25)];
    }
}

/// <summary>"source|report", used as an option value.</summary>
public static class ReportKey
{
    public static string Of(RoadReport r) => $"{r.SourceId}|{r.Id}";
    public static (string Source, string? Report) Parse(string key) => key.Split('|', 2) is [var s, var r] ? (s, r) : (key, null);
}
