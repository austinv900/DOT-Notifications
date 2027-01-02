using System.Text.Json;
using DotNotify.Sdk;
using Microsoft.Extensions.Logging;

namespace DotNotify.Plugin.Oregon;

/// <summary>Named mountain passes built from TripCheck road-and-weather reports.</summary>
public sealed class OregonPasses(HttpClient http, IPluginContext context, ILogger<OregonPasses> log) : IRoadDataSource
{
    public const string Page = "https://tripcheck.com/Pages/Mountain-Passes";

    public DataSourceInfo Info { get; } = new("odot-passes", "ODOT mountain passes", "OR") { Website = Page };

    static readonly PassDef[] Passes =
    [
        new("santiam", "Santiam Pass", "US 20", 4817, ["SANTIAM PASS SMT", "TOMBSTONE"]),
        new("willamette", "Willamette Pass", "OR 58", 5128, ["WILLAMETTE PASS", "WILLAMETTE PASS EAST"]),
        new("siskiyou", "Siskiyou Summit", "I-5", 4310, ["SISKIYOU SUMMIT SB", "SISKIYOU SUMMIT NB"]),
        new("cabbage-hill", "Cabbage Hill / Deadman Pass", "I-84", 4193, ["CABBAGE HILL EB", "CABBAGE HILL WB", "MEACHAM EB", "MEACHAM WB"]),
        new("mt-hood", "Government Camp / Mt Hood", "US 26", 4025, ["GOVERNMENT CAMP", "BENNETT PASS/MT HOOD MEADOWS", "TIMBERLINE LODGE", "WHITE RIVER", "PARKDALE"]),
        new("diamond-lake", "Diamond Lake", "OR 138", 5183, ["E DIAMOND LAKE SMT", "TOKETEE"]),
        new("sexton", "Sexton Pass", "I-5", 1960, ["SEXTON PASS TO STAGE PASS SB", "SEXTON PASS TO STAGE PASS NB"]),
    ];

    public async Task<IReadOnlyList<RoadReport>> FetchAsync(CancellationToken ct)
    {
        var reports = await new OregonClient(http, context, log).ReportsAsync(ct);
        return [.. Passes.Select(p => FromPass(p, reports))];
    }

    public static RoadReport FromPass(PassDef pass, IReadOnlyList<JsonElement> reports)
    {
        var segments = reports.Select(Report).Where(r => pass.Stations.Contains(r.Name, StringComparer.OrdinalIgnoreCase)).ToList();
        if (segments.Count == 0)
        {
            return new RoadReport
            {
                Id = pass.Id, Kind = ReportKind.MountainPass, Name = pass.Name, Road = pass.Road, Status = RoadStatus.Unknown,
                ElevationFeet = pass.Elevation, Url = Page, Details = "TripCheck has no current report for this pass.",
            };
        }

        var restrictions = segments.Select(s =>
        {
            var text = s.Chains ?? s.Pavement ?? "No report";
            return new TravelRestriction(s.Name, text, StatusReader.FromReport(s.Pavement, s.Chains, s.ChainCode));
        }).ToList();

        var worst = restrictions.Max(r => r.Status);
        if (worst == RoadStatus.Open && restrictions.Any(r => r.Status == RoadStatus.Unknown)) worst = RoadStatus.Unknown;
        var summit = segments[0];
        return new RoadReport
        {
            Id = pass.Id, Kind = ReportKind.MountainPass, Name = pass.Name, Road = pass.Road, Status = worst,
            ElevationFeet = pass.Elevation, Latitude = summit.Latitude, Longitude = summit.Longitude,
            TemperatureF = summit.Temperature, Weather = summit.Weather,
            RoadCondition = string.Join("; ", segments.Select(s => $"{s.Name}: {s.Pavement ?? "No report"}")),
            Restrictions = restrictions, Url = Page,
            UpdatedAt = segments.Select(s => s.UpdatedAt).Where(t => t is not null).Max(),
        };
    }

    static Segment Report(JsonElement feature)
    {
        var a = Json.Attr(feature);
        var location = a.TryGetProperty("location", out var loc) && loc.ValueKind == JsonValueKind.Object ? loc : a;
        var start = location.TryGetProperty("start-location", out var s) && s.ValueKind == JsonValueKind.Object ? s : location;
        var (lat, lon) = Point(feature, start);
        return new(
            a.Text("locationName") ?? location.Text("location-name") ?? "Travel",
            a.Text("pavementConditionDesc"),
            a.Text("chainRestrictionDesc", "comments"),
            a.Number("chainRestrictionCode"),
            a.Number("tempCurr", "air-temperature"),
            a.Text("weatherConditionDesc"),
            a.Time("entryTime", "entry-time"),
            lat, lon);
    }

    static (double? Latitude, double? Longitude) Point(JsonElement feature, JsonElement start)
    {
        if (start.Number("start-lat") is { } lat && start.Number("start-long") is { } lon) return (lat, lon);
        if (!feature.TryGetProperty("geometry", out var g)) return (null, null);
        if (g.Number("y") is { } y && g.Number("x") is { } x)
        {
            // TripCheck's map feed uses Web Mercator.
            var lon2 = x / 20037508.34 * 180;
            var lat2 = Math.Atan(Math.Exp(y / 20037508.34 * Math.PI)) * 360 / Math.PI - 90;
            return (lat2, lon2);
        }
        return (null, null);
    }

    public sealed record PassDef(string Id, string Name, string Road, int Elevation, string[] Stations);
    sealed record Segment(string Name, string? Pavement, string? Chains, double? ChainCode, double? Temperature, string? Weather, DateTimeOffset? UpdatedAt, double? Latitude, double? Longitude);
}
