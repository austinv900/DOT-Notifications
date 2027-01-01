using System.Text.RegularExpressions;
using DotNotify.Sdk;

namespace DotNotify.Plugin.Wsdot;

/// <summary>Turns WSDOT's wording into a status. Anything unfamiliar is Unknown, never Open.</summary>
public static partial class StatusReader
{
    public static RoadStatus FromRestriction(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return RoadStatus.Unknown;
        if (ClosedToSome().IsMatch(text)) return RoadStatus.Advisory;
        if (Closed().IsMatch(text)) return RoadStatus.Closed;
        if (Negated().IsMatch(text)) return RoadStatus.Unknown;
        if (ChainsRequired().IsMatch(text)) return RoadStatus.ChainsRequired;
        if (TractionRequired().IsMatch(text)) return RoadStatus.TractionRequired;
        if (TractionAdvised().IsMatch(text)) return RoadStatus.TractionAdvised;
        if (Prohibited().IsMatch(text)) return RoadStatus.Advisory;
        return NoRestrictions().IsMatch(text) ? RoadStatus.Open : RoadStatus.Unknown;
    }

    /// <summary>The road text is only used when no direction has a restriction, as for passes closed all winter.</summary>
    public static RoadStatus Overall(IReadOnlyList<TravelRestriction> restrictions, string? roadCondition, bool advisory)
    {
        if (restrictions.Count == 0 && roadCondition is not null && RoadIsClosed().IsMatch(roadCondition) && !ClosedToSome().IsMatch(roadCondition)) return RoadStatus.Closed;
        var worst = restrictions.Select(r => r.Status).DefaultIfEmpty(RoadStatus.Unknown).Max();
        if (advisory && worst < RoadStatus.Advisory) return RoadStatus.Advisory;
        // One direction being fine says nothing about the other.
        return worst == RoadStatus.Open && restrictions.Any(r => r.Status == RoadStatus.Unknown) ? RoadStatus.Unknown : worst;
    }

    const RegexOptions O = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    [GeneratedRegex(@"\bclosed\b", O)] private static partial Regex Closed();
    [GeneratedRegex(@"\bclosed to (all )?(oversize|over-size|trucks?|commercial|semi|trailers?|vehicles over)", O)] private static partial Regex ClosedToSome();
    [GeneratedRegex(@"\b(is|are|remains?|currently|temporarily) closed\b", O)] private static partial Regex RoadIsClosed();
    [GeneratedRegex(@"\b(not|no longer) (be )?(required|advised)\b|\bno (chains?|traction tires?)\b", O)] private static partial Regex Negated();
    [GeneratedRegex(@"\b(tire )?chains?\b[^.]*\brequired\b", O)] private static partial Regex ChainsRequired();
    [GeneratedRegex(@"\btraction (tires?|devices?)\b[^.]*\brequired\b", O)] private static partial Regex TractionRequired();
    [GeneratedRegex(@"\b(traction (tires?|devices?)|chains?)\b[^.]*\b(advised|recommended)\b", O)] private static partial Regex TractionAdvised();
    [GeneratedRegex(@"\bprohibited\b", O)] private static partial Regex Prohibited();
    [GeneratedRegex(@"^\s*no restrictions?\.?\s*$", O)] private static partial Regex NoRestrictions();
}
