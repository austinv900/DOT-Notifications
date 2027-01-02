using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using DotNotify.Sdk;
using Microsoft.Extensions.Logging;

namespace DotNotify.Plugin.Oregon;

/// <summary>Incidents, closures, chain conditions and construction from TripCheck.</summary>
public sealed partial class OregonAlerts(HttpClient http, IPluginContext context, ILogger<OregonAlerts> log) : IRoadDataSource
{
    public DataSourceInfo Info { get; } = new("odot-alerts", "ODOT road alerts", "OR") { Website = "https://tripcheck.com" };

    public async Task<IReadOnlyList<RoadReport>> FetchAsync(CancellationToken ct)
    {
        var client = new OregonClient(http, context, log);
        // If one feed fails, all fail. Otherwise its alerts would look cleared.
        var incidents = await client.IncidentsAsync(ct);
        var events = await client.EventsAsync(ct);
        return Combine(incidents.Concat(events).Select(FromFeature));
    }

    public static IReadOnlyList<RoadReport> Combine(IEnumerable<RoadReport> alerts) =>
        [.. alerts.GroupBy(a => a.Id).Select(g => g.OrderByDescending(a => a.Status).First())];

    public static RoadReport FromFeature(JsonElement feature)
    {
        var a = Json.Attr(feature);
        var location = a.TryGetProperty("location", out var loc) && loc.ValueKind == JsonValueKind.Object ? loc : a;
        var start = location.TryGetProperty("start-location", out var s) && s.ValueKind == JsonValueKind.Object ? s : a;
        var id = a.Number("incidentId", "incident-id", "event-id") ?? throw new JsonException("TripCheck listed an alert without an ID.");
        var road = a.Text("route") ?? location.Text("route-id");
        var direction = a.Text("incidentDirection") ?? location.Text("direction");
        var category = a.Text("eventSubTypeName", "headline") ?? a.Text("eventTypeName") ?? "Alert";
        var details = PlainText(string.Join("\n", new[] { a.Text("comments"), a.Text("tmddOther") }.Where(s => !string.IsNullOrWhiteSpace(s)).Distinct()));
        return new RoadReport
        {
            Id = ((long)id).ToString(CultureInfo.InvariantCulture), Kind = ReportKind.Alert,
            Name = string.Join(" ", new[] { road, string.IsNullOrWhiteSpace(direction) ? null : direction }.OfType<string>()) is { Length: > 0 } where
                ? $"{where}: {category}" : category,
            Road = road,
            Status = StatusReader.FromAlert(a.Text("odotSeverityDescript", "impact-desc"), a.Text("comments", "headline"), a.Text("tmddOther")),
            Details = details,
            Latitude = a.Number("startLatitude") ?? start.Number("start-lat"),
            Longitude = a.Number("startLongitude") ?? start.Number("start-long"),
            UpdatedAt = a.Time("lastUpdated", "update-time"),
            Url = "https://tripcheck.com",
        };
    }

    public static string? PlainText(string? html)
    {
        if (html is null) return null;
        var text = Tags().Replace(Breaks().Replace(Comments().Replace(html, ""), "\n"), "");
        return Blank().Replace(WebUtility.HtmlDecode(text), "\n").Trim();
    }

    [GeneratedRegex(@"<br\s*/?>|</p>", RegexOptions.IgnoreCase)] private static partial Regex Breaks();
    [GeneratedRegex(@"</?[a-z][^>]*>", RegexOptions.IgnoreCase)] private static partial Regex Tags();
    [GeneratedRegex(@"<!--.*?-->", RegexOptions.Singleline)] private static partial Regex Comments();
    [GeneratedRegex(@"\s*\n\s*")] private static partial Regex Blank();
}
