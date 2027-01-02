using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using DotNotify.Sdk;
using Microsoft.Extensions.Logging;

namespace DotNotify.Plugin.Idaho;

/// <summary>Mountain passes, with the matching winter-road report and a nearby weather station when one exists.</summary>
public sealed partial class IdahoPasses(HttpClient http, IPluginContext context, ILogger<IdahoPasses> log) : IRoadDataSource
{
    public const string Page = "https://511.idaho.gov/list/mountainpasses";

    public DataSourceInfo Info { get; } = new("idaho-passes", "Idaho mountain passes", "ID") { Website = Page };

    public async Task<IReadOnlyList<RoadReport>> FetchAsync(CancellationToken ct)
    {
        var client = new IdahoClient(http, context, log);
        var passes = await client.PassesAsync(ct);
        var roads = await client.WinterRoadsAsync(ct);
        var weather = await client.WeatherAsync(ct);
        var locations = await client.PassLocationsAsync(ct);
        return [.. passes.Select(p => FromPass(p, roads, weather, locations))];
    }

    public static RoadReport FromPass(JsonElement pass, IReadOnlyList<JsonElement> roads, IReadOnlyList<JsonElement> weather,
        IReadOnlyDictionary<string, (double Latitude, double Longitude)> locations)
    {
        var id = pass.Text("DT_RowId", "Id", "ID") ?? pass.Number("Id", "ID")?.ToString(CultureInfo.InvariantCulture)
            ?? throw new JsonException("Idaho 511 listed a pass without an ID.");
        var name = pass.Text("name", "Name") ?? throw new JsonException("Idaho 511 listed a pass without a name.");
        var road = NormalizeRoad(pass.Text("roadway", "Roadway"));
        var mile = pass.Number("milepost", "Milepost");
        var match = MatchRoad(road, mile, name, roads);
        var station = MatchWeather(name, weather);
        var condition = match is { } roadMatch ? roadMatch.Text("primaryCondition", "Overall Status", "OverallStatus") : null;
        var weatherText = match is { } weatherMatch ? string.Join(", ", weatherMatch.Strings("weatherConditions", "Weather Conditions", "WeatherConditions")) : null;
        var special = match is { } specialMatch ? string.Join(", ", specialMatch.Strings("specialConditions", "Special Conditions", "SpecialConditions")) : null;
        var status = StatusReader.FromCondition(condition);
        var restrictions = new List<TravelRestriction>();
        if (!string.IsNullOrWhiteSpace(condition)) restrictions.Add(new("Travel", condition, status));
        if (!string.IsNullOrWhiteSpace(special)) restrictions.Add(new("Travel", special, RoadStatus.Advisory));
        if (restrictions.Count > 0) status = restrictions.Max(r => r.Status);

        double? lat = pass.Number("Latitude", "latitude"), lon = pass.Number("Longitude", "longitude");
        if ((lat is null || lon is null) && locations.TryGetValue(id, out var point)) (lat, lon) = point;

        return new RoadReport
        {
            Id = id, Kind = ReportKind.MountainPass, Name = name, Road = road, Status = status,
            ElevationFeet = (int?)pass.Number("elevation", "MaxElevation", "Elevation"),
            Latitude = lat, Longitude = lon,
            TemperatureF = station is { } wx ? wx.Number("airTemperature", "AirTemperature") : null,
            Weather = string.IsNullOrWhiteSpace(weatherText) ? (station is { } w ? w.Text("precipitation", "Precipitation") : null) : weatherText,
            RoadCondition = condition, Restrictions = restrictions, Url = Page,
            UpdatedAt = (match is { } roadUpdated ? roadUpdated.Unix("LastUpdated") : null) ?? (station is { } wxUpdated ? wxUpdated.Unix("LastUpdated") : null),
            Details = match is { } detailsMatch ? detailsMatch.Text("description", "LocationDescription") : null,
        };
    }

    static JsonElement? MatchRoad(string? road, double? mile, string name, IReadOnlyList<JsonElement> roads)
    {
        var key = Json.RoadKey(road);
        JsonElement? best = null;
        var bestScore = double.MaxValue;
        foreach (var row in roads)
        {
            if (Json.RoadKey(row.Text("roadway", "RoadwayName", "Roadway")) != key) continue;
            var desc = row.Text("description", "LocationDescription") ?? "";
            if (mile is { } mp && Range().Match(desc) is { Success: true } range)
            {
                var a = double.Parse(range.Groups[1].Value, CultureInfo.InvariantCulture);
                var b = double.Parse(range.Groups[2].Value, CultureInfo.InvariantCulture);
                var lo = Math.Min(a, b); var hi = Math.Max(a, b);
                var score = mp < lo ? lo - mp : mp > hi ? mp - hi : 0;
                if (score < bestScore) { best = row; bestScore = score; }
            }
            else if (desc.Contains(name, StringComparison.OrdinalIgnoreCase) || NameBits(name).Any(bit => desc.Contains(bit, StringComparison.OrdinalIgnoreCase)))
            {
                if (bestScore > 0.6) { best = row; bestScore = 0.6; }
            }
        }
        return bestScore <= 1.5 ? best : null;
    }

    static JsonElement? MatchWeather(string name, IReadOnlyList<JsonElement> weather)
    {
        foreach (var alias in WeatherNames(name))
            foreach (var station in weather)
            {
                var stationName = station.Text("name", "Name", "filterAndOrderProperty1") ?? "";
                if (stationName.Contains(alias, StringComparison.OrdinalIgnoreCase)) return station;
            }
        return null;
    }

    static IEnumerable<string> WeatherNames(string name)
    {
        yield return name;
        if (name.Contains("Fourth of July", StringComparison.OrdinalIgnoreCase)) yield return "4th of July";
        if (name.Contains("Targee", StringComparison.OrdinalIgnoreCase)) yield return "Targhee";
        foreach (var bit in NameBits(name)) yield return bit;
    }

    static IEnumerable<string> NameBits(string name) =>
        name.Replace("Pass", "", StringComparison.OrdinalIgnoreCase).Replace("Hill", "", StringComparison.OrdinalIgnoreCase)
            .Replace("Summit", "", StringComparison.OrdinalIgnoreCase).Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(w => w.Length > 3);

    static string? NormalizeRoad(string? road) => road?.Replace("US ", "US-", StringComparison.OrdinalIgnoreCase).Replace("SH ", "SH-", StringComparison.OrdinalIgnoreCase).Trim();

    [GeneratedRegex(@"MP\s*([0-9]+(?:\.[0-9]+)?)\s*to\s*MP\s*([0-9]+(?:\.[0-9]+)?)", RegexOptions.IgnoreCase)]
    private static partial Regex Range();
}
