using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using DotNotify.Sdk;

namespace DotNotify.Plugin.Wsdot;

/// <summary>Combines WSDOT's three public alert layers: points, road sections and closures.</summary>
public sealed partial class WsdotAlerts(HttpClient http) : IRoadDataSource
{
    public DataSourceInfo Info { get; } = new("wsdot-alerts", "WSDOT road alerts", "WA") { Website = "https://wsdot.com/travel/real-time" };

    public async Task<IReadOnlyList<RoadReport>> FetchAsync(CancellationToken ct)
    {
        // If one layer fails, all fail. Otherwise its alerts would look cleared.
        var layers = await Task.WhenAll(new[] { 0, 1, 2 }.Select(n => ArcGis.ReadLayerAsync(http, $"TravelInfoRoadAlerts/FeatureServer/{n}", ct)));
        return Combine(layers.SelectMany(l => l).Select(FromLayer));
    }

    /// <summary>Keeps the most serious entry when layers repeat an alert.</summary>
    public static IReadOnlyList<RoadReport> Combine(IEnumerable<RoadReport> alerts) =>
        [.. alerts.GroupBy(a => a.Id).Select(g => g.OrderByDescending(a => a.Status).First())];

    public static RoadReport FromLayer(JsonElement feature)
    {
        var a = feature.GetProperty("attributes");
        var id = a.Number("OBJECTID") ?? throw new JsonException("WSDOT listed an alert without an ID.");
        var (latitude, longitude) = ArcGis.Point(feature);
        var road = a.Text("Road");
        var direction = a.Text("RoadDirection");
        var category = a.Text("EventCategoryDescription") ?? a.Text("EventCategoryTypeDescription") ?? "Alert";
        return new RoadReport
        {
            Id = ((long)id).ToString(CultureInfo.InvariantCulture), Kind = ReportKind.Alert,
            Name = string.Join(" ", new[] { road, direction is "Both Directions" ? null : direction?.ToLowerInvariant() }.OfType<string>()) is { Length: > 0 } where ? $"{where}: {category}" : category,
            Road = road,
            // Only WSDOT's own flag counts as closed. Headlines also say "closed" about ramps, overpasses and future work.
            Status = a.Number("RoadClosedFlag") == 1 ? RoadStatus.Closed : RoadStatus.Advisory,
            Details = PlainText(a.Text("HeadlineMessage")),
            UpdatedAt = a.Date("LastModifiedDate"), Latitude = latitude, Longitude = longitude,
            Url = "https://wsdot.com/travel/real-time",
        };
    }

    public static string? PlainText(string? html)
    {
        if (html is null) return null;
        var text = Tags().Replace(Breaks().Replace(html, "\n"), "");
        return Blank().Replace(WebUtility.HtmlDecode(text), "\n").Trim();
    }

    [GeneratedRegex(@"<br\s*/?>|</p>", RegexOptions.IgnoreCase)] private static partial Regex Breaks();
    [GeneratedRegex(@"</?[a-z][^>]*>", RegexOptions.IgnoreCase)] private static partial Regex Tags();
    [GeneratedRegex(@"\s*\n\s*")] private static partial Regex Blank();
}
