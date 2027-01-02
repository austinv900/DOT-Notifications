using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using DotNotify.Sdk;
using Microsoft.Extensions.Logging;

namespace DotNotify.Plugin.Idaho;

/// <summary>Closures, incidents and construction from Idaho 511. Future work is left out.</summary>
public sealed partial class IdahoAlerts(HttpClient http, IPluginContext context, ILogger<IdahoAlerts> log) : IRoadDataSource
{
    public DataSourceInfo Info { get; } = new("idaho-alerts", "Idaho road alerts", "ID") { Website = "https://511.idaho.gov" };

    public async Task<IReadOnlyList<RoadReport>> FetchAsync(CancellationToken ct)
    {
        var client = new IdahoClient(http, context, log);
        // If one list fails, all fail. Otherwise its alerts would look cleared.
        var events = await client.EventsAsync(ct);
        var incidents = await client.IncidentsAsync(ct);
        return Combine(events.Select(e => FromEvent(e)).Concat(incidents.Select(e => FromEvent(e, incident: true))).OfType<RoadReport>());
    }

    public static IReadOnlyList<RoadReport> Combine(IEnumerable<RoadReport> alerts) =>
        [.. alerts.GroupBy(a => a.Id).Select(g => g.OrderByDescending(a => a.Status).First())];

    public static RoadReport? FromEvent(JsonElement e, bool incident = false)
    {
        var layer = e.Text("layerName", "EventType", "eventType") ?? "";
        if (layer.Contains("Future", StringComparison.OrdinalIgnoreCase)) return null;
        var id = e.Number("id", "ID", "Id") ?? throw new JsonException("Idaho 511 listed an alert without an ID.");
        var road = e.Text("roadwayName", "RoadwayName");
        var direction = e.Text("direction", "DirectionOfTravel");
        var category = e.Text("eventSubType", "EventSubType", "type") ?? "Alert";
        var details = PlainText(e.Text("description", "Description") ?? e.Text("comment", "Comment"));
        incident = incident || string.Equals(e.Text("EventType", "eventType"), "accidentsAndIncidents", StringComparison.OrdinalIgnoreCase);
        return new RoadReport
        {
            Id = incident ? $"incident-{((long)id).ToString(CultureInfo.InvariantCulture)}" : ((long)id).ToString(CultureInfo.InvariantCulture),
            Kind = ReportKind.Alert,
            Name = string.Join(" ", new[] { road, direction is "Both" or "Both Directions" ? null : direction }.OfType<string>()) is { Length: > 0 } where
                ? $"{where}: {Readable(category)}" : Readable(category),
            Road = road,
            Status = StatusReader.FromAlert(e.Flag("isFullClosure", "IsFullClosure"), details, e.Text("laneDescription", "LanesAffected")),
            Details = details,
            Latitude = e.Number("Latitude", "latitude"), Longitude = e.Number("Longitude", "longitude"),
            UpdatedAt = e.Unix("LastUpdated"),
            Url = "https://511.idaho.gov",
        };
    }

    static string Readable(string value) => Spaces().Replace(value.Replace('_', ' '), " ").Trim();

    public static string? PlainText(string? html)
    {
        if (html is null) return null;
        var text = Tags().Replace(Breaks().Replace(html, "\n"), "");
        return Blank().Replace(WebUtility.HtmlDecode(text), "\n").Trim();
    }

    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();
    [GeneratedRegex(@"<br\s*/?>|</p>|</div>", RegexOptions.IgnoreCase)] private static partial Regex Breaks();
    [GeneratedRegex(@"</?[a-z][^>]*>", RegexOptions.IgnoreCase)] private static partial Regex Tags();
    [GeneratedRegex(@"\s*\n\s*")] private static partial Regex Blank();
}
