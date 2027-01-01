using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using DotNotify.Sdk;
using Microsoft.Extensions.Logging;

namespace DotNotify.Plugin.Wsdot;

/// <summary>Uses the Traveler Information API when there is an access code, and the public map layer otherwise or if that fails.</summary>
public sealed partial class WsdotPasses(HttpClient http, IPluginContext context, ILogger<WsdotPasses> log) : IRoadDataSource
{
    public const string Page = "https://wsdot.com/travel/real-time/mountainpasses";

    public DataSourceInfo Info { get; } = new("wsdot-passes", "WSDOT mountain passes", "WA") { Website = Page };

    public async Task<IReadOnlyList<RoadReport>> FetchAsync(CancellationToken ct)
    {
        if (context.GetSetting(WsdotPlugin.AccessCode) is { } code)
        {
            try
            {
                return await FetchApiAsync(code, ct);
            }
            catch (Exception e) when (e is HttpRequestException or JsonException or TaskCanceledException && !ct.IsCancellationRequested)
            {
                // Not the exception itself: its text could include the address, which holds the access code.
                log.LogWarning("WSDOT's API failed ({Status}), so the public map layer is used without temperatures. Check the access code if this continues.",
                    (e as HttpRequestException)?.StatusCode?.ToString() ?? e.GetType().Name);
            }
        }
        return [.. (await ArcGis.ReadLayerAsync(http, "TravelInfoMtPassReports/FeatureServer/0", ct)).Select(FromLayer)];
    }

    async Task<IReadOnlyList<RoadReport>> FetchApiAsync(string code, CancellationToken ct)
    {
        using var response = await http.GetAsync(
            $"https://wsdot.wa.gov/Traffic/api/MountainPassConditions/MountainPassConditionsREST.svc/GetMountainPassConditionsAsJson?AccessCode={Uri.EscapeDataString(code)}", ct);
        response.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        if (json.RootElement.ValueKind != JsonValueKind.Array) throw new JsonException("Expected a list of passes.");
        return [.. json.RootElement.EnumerateArray().Select(FromApi)];
    }

    public static RoadReport FromLayer(JsonElement feature)
    {
        var a = feature.GetProperty("attributes");
        var (latitude, longitude) = ArcGis.Point(feature);
        return Build(a.Number("OBJECTID"), a.Text("PassName"), a.Text("Weather"), a.Text("RoadCondition"),
            [(a.Text("TravelDirection1"), a.Text("PublicMessage1")), (a.Text("TravelDirection2"), a.Text("PublicMessage2"))], advisory: false)
            with { ElevationFeet = (int?)a.Number("Elevation"), UpdatedAt = a.Date("DisplayDate"), Latitude = latitude, Longitude = longitude };
    }

    public static RoadReport FromApi(JsonElement p)
    {
        (string?, string?) Restriction(string name) =>
            p.TryGetProperty(name, out var r) && r.ValueKind == JsonValueKind.Object ? (r.Text("TravelDirection"), r.Text("RestrictionText")) : (null, null);
        return Build(p.Number("MountainPassId"), p.Text("MountainPassName"), p.Text("WeatherCondition"), p.Text("RoadCondition"),
            [Restriction("RestrictionOne"), Restriction("RestrictionTwo")], p.TryGetProperty("TravelAdvisoryActive", out var t) && t.ValueKind == JsonValueKind.True)
            with
            {
                ElevationFeet = (int?)p.Number("ElevationInFeet"), TemperatureF = p.Number("TemperatureInFahrenheit"),
                UpdatedAt = ParseDate(p.Text("DateUpdated")), Latitude = p.Number("Latitude"), Longitude = p.Number("Longitude"),
            };
    }

    static RoadReport Build(double? id, string? name, string? weather, string? road, IEnumerable<(string? Direction, string? Text)> restrictions, bool advisory)
    {
        if (id is null || name is null) throw new JsonException("WSDOT listed a pass without an ID or name.");
        name = Spaces().Replace(name, " ");
        var list = restrictions.Where(r => r.Text is not null).Select(r => new TravelRestriction(r.Direction ?? "Travel", r.Text!, StatusReader.FromRestriction(r.Text))).ToList();
        return new RoadReport
        {
            Id = ((long)id).ToString(CultureInfo.InvariantCulture), Kind = ReportKind.MountainPass, Name = name,
            Road = Road().Match(name) is { Success: true } m ? $"{m.Groups[1].Value} {m.Groups[2].Value}" : null,
            Status = StatusReader.Overall(list, road, advisory),
            Weather = weather, RoadCondition = road, Restrictions = list, Url = Page,
        };
    }

    /// <summary>WSDOT writes dates as /Date(1735689600000-0800)/. The number is already UTC.</summary>
    public static DateTimeOffset? ParseDate(string? text) =>
        text is not null && JsonDate().Match(text) is { Success: true } m ? DateTimeOffset.FromUnixTimeMilliseconds(long.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)) : null;

    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();
    [GeneratedRegex(@"\b(I|US|SR)[- ]?(\d+)\b")] private static partial Regex Road();
    [GeneratedRegex(@"^/Date\((-?\d+)")] private static partial Regex JsonDate();
}
