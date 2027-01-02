using System.Text.RegularExpressions;
using DotNotify.Sdk;

namespace DotNotify.Plugin.Oregon;

/// <summary>Turns TripCheck wording into a status. Anything unfamiliar is Unknown, never Open.</summary>
public static partial class StatusReader
{
    public static RoadStatus FromReport(string? pavement, string? chains, double? chainCode)
    {
        if (Closed().IsMatch(pavement ?? "") || Closed().IsMatch(chains ?? "")) return RoadStatus.Closed;
        if (chainCode is 3 || ChainsRequired().IsMatch(chains ?? "")) return RoadStatus.ChainsRequired;
        if (chainCode is 2) return RoadStatus.ChainsRequired;
        if (chainCode is 1 || CarryChains().IsMatch(chains ?? "")) return RoadStatus.TractionAdvised;
        if (string.IsNullOrWhiteSpace(pavement) || NoReport().IsMatch(pavement)) return RoadStatus.Unknown;
        if (IceOrSnow().IsMatch(pavement)) return RoadStatus.Advisory;
        if (Bare().IsMatch(pavement) && (chainCode is 0 or null) && (string.IsNullOrWhiteSpace(chains) || NoRestriction().IsMatch(chains))) return RoadStatus.Open;
        if (Bare().IsMatch(pavement)) return RoadStatus.Advisory;
        return RoadStatus.Unknown;
    }

    public static RoadStatus FromAlert(string? severity, string? comments, string? other)
    {
        var text = $"{severity} {comments} {other}";
        if (SeasonalOrHighwayClosed().IsMatch(text) && !RestArea().IsMatch(comments ?? "")) return RoadStatus.Closed;
        if (string.Equals(severity, "Closure", StringComparison.OrdinalIgnoreCase)) return RoadStatus.Closed;
        if (ChainsRequired().IsMatch(text)) return RoadStatus.ChainsRequired;
        if (CarryChains().IsMatch(text)) return RoadStatus.TractionAdvised;
        return RoadStatus.Advisory;
    }

    const RegexOptions O = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    [GeneratedRegex(@"\b(highway|road|pass) is closed\b|\bclosed for the season\b", O)] private static partial Regex Closed();
    [GeneratedRegex(@"\bchains?\b[^.]*\brequired\b", O)] private static partial Regex ChainsRequired();
    [GeneratedRegex(@"\bcarry chains\b|\btraction tires\b", O)] private static partial Regex CarryChains();
    [GeneratedRegex(@"\bno report\b", O)] private static partial Regex NoReport();
    [GeneratedRegex(@"\b(spots of ice|black ice|packed snow|slush|snow)\b", O)] private static partial Regex IceOrSnow();
    [GeneratedRegex(@"\bbare pavement\b", O)] private static partial Regex Bare();
    [GeneratedRegex(@"<no restriction>|no restriction", O)] private static partial Regex NoRestriction();
    [GeneratedRegex(@"\bseasonal closure\b|\bclosure\b|\bhighway is closed\b|\broad is closed\b", O)] private static partial Regex SeasonalOrHighwayClosed();
    [GeneratedRegex(@"\brest area closed\b", O)] private static partial Regex RestArea();
}
