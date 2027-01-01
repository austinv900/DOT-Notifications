using DotNotify.Sdk;

namespace DotNotify.Core.Roads;

public static class MessageRenderer
{
    const uint Grey = 0x8A8F98;

    public static uint Color(RoadStatus s) => s switch
    {
        RoadStatus.Open => 0x2E9E5B,
        RoadStatus.Advisory => 0xE0A800,
        RoadStatus.TractionAdvised or RoadStatus.TractionRequired => 0xE07B00,
        RoadStatus.ChainsRequired => 0xD9480F,
        RoadStatus.Closed => 0xC92A2A,
        _ => Grey,
    };

    public static BotMessage Change(RoadChange change, string sourceName, DateTimeOffset at, ulong? pingRoleId = null)
    {
        var report = change.Current;
        BotEmbed embed;
        if (change.Type == ChangeType.Cleared)
        {
            embed = new BotEmbed
            {
                Title = Cut($"Cleared: {report.Name}", 256), Url = SafeUrl(report.Url), Color = Color(RoadStatus.Open),
                Description = Cut(report.Details ?? "This is no longer listed.", 2000),
                Footer = Footer(report, sourceName), Timestamp = at,
            };
        }
        else
        {
            embed = Report(report, sourceName, null);
            var diff = change.Old is { } old ? ChangeRules.Diff(old, report) : [];
            if (diff.Count > 0)
            {
                var lines = diff.Select(d => $"**{d.Field}:** {Cut(d.Old.ReplaceLineEndings(", "), 300)} → **{Cut(d.New.ReplaceLineEndings(", "), 300)}**");
                embed = embed with { Description = Cut(string.Join("\n", lines), 3000) };
                // The description already shows these, so don't repeat them as fields.
                embed = embed with { Fields = [.. embed.Fields.Where(f => !diff.Any(d => d.Field == f.Name))] };
            }
            embed = embed with { Timestamp = at };
        }
        return new BotMessage { Text = pingRoleId is { } role ? $"<@&{role}>" : null, Embeds = [embed], PingRoleId = pingRoleId };
    }

    public static BotEmbed Report(RoadReport r, string sourceName, StoredReport? stored)
    {
        var fields = new List<BotField> { new("Status", ChangeRules.StatusText(r.Status), true) };
        void Add(string name, string? value, bool inline)
        {
            if (!string.IsNullOrWhiteSpace(value)) fields.Add(new(name, Cut(value.Trim(), 1000), inline));
        }
        Add("Temperature", r.TemperatureF is { } t ? $"{t:0}°F" : null, true);
        Add("Elevation", r.ElevationFeet is > 0 ? $"{r.ElevationFeet:N0} ft" : null, true);
        Add("Restrictions", ChangeRules.RestrictionText(r), false);
        Add("Road", r.RoadCondition, false);
        Add("Weather", r.Weather, false);
        foreach (var (k, v) in r.Extra.Take(5)) Add(Cut(k, 200), v, true);

        return new BotEmbed
        {
            Title = Cut(r.Name, 256), Url = SafeUrl(r.Url), Color = Color(r.Status),
            Description = r.Details is { } d ? Cut(d, 3000) : null,
            Fields = fields,
            Footer = Footer(r, sourceName) + (stored is { Stale: true } ? " · May be out of date: the latest check failed" : ""),
            Timestamp = stored?.LastChecked,
        };
    }

    /// <summary>The same message after a newer one was posted.</summary>
    public static BotMessage Superseded(BotMessage original, ulong guildId, ulong channelId, ulong newerMessageId) => original with
    {
        Embeds = [.. original.Embeds.Select(e => e with
        {
            Color = Grey,
            Description = $"**Superseded** by [a newer update](https://discord.com/channels/{guildId}/{channelId}/{newerMessageId})\n{e.Description}".Trim(),
        })],
    };

    static string Footer(RoadReport r, string sourceName) =>
        Cut($"{sourceName}{(r.UpdatedAt is { } u ? $" · DOT updated {u.UtcDateTime:yyyy-MM-dd HH:mm} UTC" : "")}", 1500);

    static string? SafeUrl(string? url) => Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme is "https" or "http" ? url : null;

    public static string Cut(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + "…";
}
