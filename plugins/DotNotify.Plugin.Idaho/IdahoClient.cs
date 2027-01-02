using System.Text.Json;
using DotNotify.Sdk;
using Microsoft.Extensions.Logging;

namespace DotNotify.Plugin.Idaho;

/// <summary>Reads Idaho 511. The public lists need no key. The documented API is used when a key is saved.</summary>
sealed class IdahoClient(HttpClient http, IPluginContext context, ILogger log)
{
    public const string Site = "https://511.idaho.gov";
    const int PageSize = 100;
    const int MaxPages = 20;

    public string? Key => context.GetSetting(IdahoPlugin.ApiKey);
    bool _fallback;

    public async Task<IReadOnlyList<JsonElement>> PassesAsync(CancellationToken ct) =>
        await ReadAsync("mountainpasses", "v2", ct);

    public async Task<IReadOnlyList<JsonElement>> WinterRoadsAsync(CancellationToken ct) =>
        await ReadAsync("winterroads", "v3", ct);

    public async Task<IReadOnlyList<JsonElement>> WeatherAsync(CancellationToken ct) =>
        await ReadAsync("weatherstations", "v2", ct);

    public async Task<IReadOnlyList<JsonElement>> EventsAsync(CancellationToken ct) =>
        await ReadAsync("event", "v2", ct);

    public async Task<IReadOnlyList<JsonElement>> IncidentsAsync(CancellationToken ct)
    {
        // The public site lists incidents separately. The documented events call already includes them.
        if (Key is not null && !_fallback) return [];
        return await ListAsync("Incidents", ct);
    }

    public async Task<Dictionary<string, (double Latitude, double Longitude)>> PassLocationsAsync(CancellationToken ct)
    {
        try
        {
            using var response = await http.GetAsync($"{Site}/map/mapIcons/MountainPasses", ct);
            response.EnsureSuccessStatusCode();
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            var found = new Dictionary<string, (double, double)>();
            if (!json.RootElement.TryGetProperty("item2", out var items)) return found;
            foreach (var item in items.EnumerateArray())
            {
                var id = item.Text("itemId");
                if (id is null || !item.TryGetProperty("location", out var loc) || loc.GetArrayLength() < 2) continue;
                found[id] = (loc[0].GetDouble(), loc[1].GetDouble());
            }
            return found;
        }
        catch (Exception e) when (e is HttpRequestException or JsonException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            log.LogWarning("Idaho 511 pass locations could not be read ({Reason}). Passes are still reported.", e.GetType().Name);
            return [];
        }
    }

    async Task<IReadOnlyList<JsonElement>> ReadAsync(string resource, string version, CancellationToken ct)
    {
        if (Key is { } key)
        {
            try
            {
                return await ApiAsync(resource, version, key, ct);
            }
            catch (Exception e) when (e is HttpRequestException or JsonException or TaskCanceledException && !ct.IsCancellationRequested)
            {
                _fallback = true;
                // The address holds the key, so the exception text is not logged.
                log.LogWarning("Idaho 511's API failed ({Status}), so the public lists are used. Check the API key if this continues.",
                    (e as HttpRequestException)?.StatusCode?.ToString() ?? e.GetType().Name);
            }
        }
        return await ListAsync(ListName(resource), ct);
    }

    static string ListName(string resource) => resource switch
    {
        "mountainpasses" => "mountainpasses",
        "winterroads" => "WinterRoads",
        "weatherstations" => "WeatherStations",
        "event" => "Event",
        _ => resource,
    };

    async Task<IReadOnlyList<JsonElement>> ApiAsync(string resource, string version, string key, CancellationToken ct)
    {
        using var response = await http.GetAsync($"{Site}/api/{version}/get/{resource}?key={Uri.EscapeDataString(key)}&format=json", ct);
        response.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        if (json.RootElement.ValueKind != JsonValueKind.Array) throw new JsonException("Idaho 511's API did not return a list.");
        return [.. json.RootElement.EnumerateArray().Select(e => e.Clone())];
    }

    public async Task<IReadOnlyList<JsonElement>> ListAsync(string name, CancellationToken ct)
    {
        var rows = new List<JsonElement>();
        int? total = null;
        for (var page = 0; page < MaxPages; page++)
        {
            using var content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["draw"] = (page + 1).ToString(),
                ["start"] = rows.Count.ToString(),
                ["length"] = PageSize.ToString(),
            });
            using var request = new HttpRequestMessage(HttpMethod.Post, $"{Site}/List/GetData/{name}") { Content = content };
            request.Headers.TryAddWithoutValidation("X-Requested-With", "XMLHttpRequest");
            using var response = await http.SendAsync(request, ct);
            response.EnsureSuccessStatusCode();
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            var root = json.RootElement;
            if (!root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
                throw new HttpRequestException($"Idaho 511's {name} list has no data.");
            total ??= (int?)root.Number("recordsTotal") ?? data.GetArrayLength();
            var before = rows.Count;
            rows.AddRange(data.EnumerateArray().Select(e => e.Clone()));
            if (rows.Count >= total || rows.Count == before) return rows;
        }
        throw new HttpRequestException($"Idaho 511's {name} list is incomplete.");
    }
}
