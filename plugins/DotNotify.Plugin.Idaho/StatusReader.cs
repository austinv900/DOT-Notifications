using System.Text.RegularExpressions;
using DotNotify.Sdk;

namespace DotNotify.Plugin.Idaho;

/// <summary>Turns Idaho 511 wording into a status. Anything unfamiliar is Unknown, never Open.</summary>
public static partial class StatusReader
{
    public static RoadStatus FromCondition(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return RoadStatus.Unknown;
        if (Closed().IsMatch(text) && !ClosedToSome().IsMatch(text)) return RoadStatus.Closed;
        if (Dry().IsMatch(text)) return RoadStatus.Open;
        if (IceOrSnow().IsMatch(text)) return RoadStatus.TractionAdvised;
        if (WetOrIcy().IsMatch(text)) return RoadStatus.Advisory;
        if (NoReport().IsMatch(text)) return RoadStatus.Unknown;
        return RoadStatus.Unknown;
    }

    public static RoadStatus FromAlert(bool fullClosure, string? description, string? lanes)
    {
        var text = $"{description} {lanes}";
        if (fullClosure || (Closed().IsMatch(text) && !LaneOrRamp().IsMatch(text) && !ClosedToSome().IsMatch(text))) return RoadStatus.Closed;
        return RoadStatus.Advisory;
    }

    const RegexOptions O = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    [GeneratedRegex(@"\bclosed\b", O)] private static partial Regex Closed();
    [GeneratedRegex(@"\bclosed to (all )?(oversize|over-size|trucks?|commercial)", O)] private static partial Regex ClosedToSome();
    [GeneratedRegex(@"\b(lane|ramp|shoulder)s?\b.{0,20}\bclosed\b|\bclosed\b.{0,20}\b(lane|ramp|shoulder)", O)] private static partial Regex LaneOrRamp();
    [GeneratedRegex(@"^\s*dry\s*$", O)] private static partial Regex Dry();
    [GeneratedRegex(@"\b(snow covered|packed snow|slush|ice)\b", O)] private static partial Regex IceOrSnow();
    [GeneratedRegex(@"\b(wet|icy patches|packed snow patches|black ice)\b", O)] private static partial Regex WetOrIcy();
    [GeneratedRegex(@"\bno report\b", O)] private static partial Regex NoReport();
}
