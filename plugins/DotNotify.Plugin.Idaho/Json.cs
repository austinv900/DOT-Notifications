using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DotNotify.Plugin.Idaho;

static partial class Json
{
    public static string? Text(this JsonElement e, params string[] names)
    {
        foreach (var name in names)
            if (e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { } s && !string.IsNullOrWhiteSpace(s))
                return s.Trim();
        return null;
    }

    public static double? Number(this JsonElement e, params string[] names)
    {
        foreach (var name in names)
        {
            if (!e.TryGetProperty(name, out var v)) continue;
            if (v.ValueKind == JsonValueKind.Number) return v.GetDouble();
            if (v.ValueKind == JsonValueKind.String && double.TryParse(v.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var n)) return n;
        }
        return null;
    }

    public static bool Flag(this JsonElement e, params string[] names)
    {
        foreach (var name in names)
            if (e.TryGetProperty(name, out var v) && v.ValueKind is JsonValueKind.True) return true;
        return false;
    }

    public static IReadOnlyList<string> Strings(this JsonElement e, params string[] names)
    {
        foreach (var name in names)
        {
            if (!e.TryGetProperty(name, out var v)) continue;
            if (v.ValueKind == JsonValueKind.Array)
                return [.. v.EnumerateArray().Select(x => x.ValueKind == JsonValueKind.String ? x.GetString() : x.ToString()).OfType<string>().Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim())];
            if (v.ValueKind == JsonValueKind.String && v.GetString() is { } s && !string.IsNullOrWhiteSpace(s)) return [s.Trim()];
        }
        return [];
    }

    public static DateTimeOffset? Unix(this JsonElement e, params string[] names) =>
        e.Number(names) is { } n and > 0 ? DateTimeOffset.FromUnixTimeSeconds((long)n) : null;

    public static string RoadKey(string? road) => road is null ? "" : NotAlphanumeric().Replace(road, "").ToUpperInvariant();

    [GeneratedRegex("[^A-Za-z0-9]")] private static partial Regex NotAlphanumeric();
}
