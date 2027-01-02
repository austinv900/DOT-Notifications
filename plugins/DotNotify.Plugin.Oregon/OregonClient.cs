using System.Net.Http.Headers;
using System.Text.Json;
using DotNotify.Sdk;
using Microsoft.Extensions.Logging;

namespace DotNotify.Plugin.Oregon;

/// <summary>Reads TripCheck. The public map feeds need no key. The documented API is used when a key is saved.</summary>
sealed class OregonClient(HttpClient http, IPluginContext context, ILogger log)
{
    public const string Map = "https://tripcheck.com/Scripts/map/data";
    public const string Api = "https://api.odot.state.or.us/tripcheck";

    public string? Key => context.GetSetting(OregonPlugin.ApiKey);
    bool _fallback;

    public Task<IReadOnlyList<JsonElement>> ReportsAsync(CancellationToken ct) =>
        ReadAsync("RW.js", "RW/Reports", "road-weather-report", ct);

    public Task<IReadOnlyList<JsonElement>> IncidentsAsync(CancellationToken ct) =>
        ReadAsync("INCD.js", "Incidents", "incident", ct);

    public Task<IReadOnlyList<JsonElement>> EventsAsync(CancellationToken ct) =>
        Key is null || _fallback ? MapFeaturesAsync("EVENT.js", ct) : Task.FromResult<IReadOnlyList<JsonElement>>([]);

    async Task<IReadOnlyList<JsonElement>> ReadAsync(string mapFile, string apiPath, string apiItem, CancellationToken ct)
    {
        if (Key is { } key)
        {
            try
            {
                return await ApiListAsync(apiPath, apiItem, key, ct);
            }
            catch (Exception e) when (e is HttpRequestException or JsonException or TaskCanceledException && !ct.IsCancellationRequested)
            {
                _fallback = true;
                log.LogWarning("TripCheck's API failed ({Status}), so the public map feeds are used. Check the subscription key if this continues.",
                    (e as HttpRequestException)?.StatusCode?.ToString() ?? e.GetType().Name);
            }
        }
        return await MapFeaturesAsync(mapFile, ct);
    }

    async Task<IReadOnlyList<JsonElement>> MapFeaturesAsync(string file, CancellationToken ct)
    {
        using var response = await http.GetAsync($"{Map}/{file}", ct);
        response.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        if (!json.RootElement.TryGetProperty("features", out var features) || features.ValueKind != JsonValueKind.Array)
            throw new HttpRequestException($"TripCheck's {file} feed has no data.");
        return [.. features.EnumerateArray().Select(e => e.Clone())];
    }

    async Task<IReadOnlyList<JsonElement>> ApiListAsync(string path, string itemName, string key, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{Api}/{path}");
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.TryAddWithoutValidation("Ocp-Apim-Subscription-Key", key);
        using var response = await http.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        var root = json.RootElement;
        if (root.ValueKind == JsonValueKind.Array) return [.. root.EnumerateArray().Select(e => e.Clone())];
        if (root.TryGetProperty("features", out var features) && features.ValueKind == JsonValueKind.Array)
            return [.. features.EnumerateArray().Select(e => e.Clone())];
        foreach (var container in new[] { "road-weather-reports", "incidents", "RWReports", "Incidents" })
        {
            if (!root.TryGetProperty(container, out var list)) continue;
            if (list.ValueKind == JsonValueKind.Array) return [.. list.EnumerateArray().Select(e => e.Clone())];
            if (list.TryGetProperty(itemName, out var items))
            {
                if (items.ValueKind == JsonValueKind.Array) return [.. items.EnumerateArray().Select(e => e.Clone())];
                if (items.ValueKind == JsonValueKind.Object) return [items.Clone()];
            }
        }
        throw new JsonException("TripCheck's API answer has no data.");
    }
}
