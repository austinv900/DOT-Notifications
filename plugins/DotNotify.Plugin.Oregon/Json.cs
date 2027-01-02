using System.Globalization;
using System.Text.Json;

namespace DotNotify.Plugin.Oregon;

static class Json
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
        {
            if (!e.TryGetProperty(name, out var v)) continue;
            if (v.ValueKind == JsonValueKind.True) return true;
            if (v.ValueKind == JsonValueKind.String && bool.TryParse(v.GetString(), out var b) && b) return true;
        }
        return false;
    }

    public static DateTimeOffset? Time(this JsonElement e, params string[] names)
    {
        foreach (var name in names)
        {
            var text = e.Text(name);
            if (text is not null && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var t)) return t;
        }
        return null;
    }

    public static JsonElement Attr(JsonElement feature) =>
        feature.TryGetProperty("attributes", out var a) && a.ValueKind == JsonValueKind.Object ? a : feature;
}
