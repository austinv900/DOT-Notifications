using System.Text.Json;

namespace DotNotify.Plugin.Wsdot;

/// <summary>Reads WSDOT's public map layers, which need no key.</summary>
static class ArcGis
{
    const string Root = "https://data.wsdot.wa.gov/arcgis/rest/services/TravelInformation/";
    const int MaxPages = 20;

    public static async Task<List<JsonElement>> ReadLayerAsync(HttpClient http, string layer, CancellationToken ct)
    {
        var features = new List<JsonElement>();
        for (var page = 0; page < MaxPages; page++)
        {
            var url = $"{Root}{layer}/query?where=1%3D1&outFields=*&outSR=4326&orderByFields=OBJECTID&resultOffset={features.Count}&f=json";
            using var response = await http.GetAsync(url, ct);
            response.EnsureSuccessStatusCode();
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            var root = json.RootElement;
            // ArcGIS reports errors with status 200.
            if (root.TryGetProperty("error", out var error))
                throw new HttpRequestException($"WSDOT returned an error: {(error.TryGetProperty("message", out var m) ? m.ToString() : "no details")}");
            if (!root.TryGetProperty("features", out var list)) throw new HttpRequestException("WSDOT's answer has no data.");

            features.AddRange(list.EnumerateArray().Select(f => f.Clone()));
            var more = root.TryGetProperty("exceededTransferLimit", out var limit) && limit.ValueKind == JsonValueKind.True;
            if (!more) return features;
            if (list.GetArrayLength() == 0) break;
        }
        throw new HttpRequestException("WSDOT's answer is incomplete.");
    }

    public static string? Text(this JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { } s && !string.IsNullOrWhiteSpace(s) ? s.Trim() : null;

    public static double? Number(this JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;

    public static DateTimeOffset? Date(this JsonElement e, string name) =>
        e.Number(name) is { } ms ? DateTimeOffset.FromUnixTimeMilliseconds((long)ms) : null;

    public static (double? Latitude, double? Longitude) Point(JsonElement feature) =>
        feature.TryGetProperty("geometry", out var g) && g.ValueKind == JsonValueKind.Object ? (g.Number("y"), g.Number("x")) : (null, null);
}
