using System.Text.RegularExpressions;
using DotNotify.Core.Data;
using DotNotify.Sdk;

namespace DotNotify.Core.Roads;

public sealed record FieldChange(string Field, string Old, string New);

/// <summary>Decides what counts as a change and who should hear about it.</summary>
public static partial class ChangeRules
{
    /// <summary>What people would notice: not timestamps, spacing, letter case, a final full stop, or temperature.</summary>
    public static IReadOnlyList<FieldChange> Diff(RoadReport a, RoadReport b)
    {
        var changes = new List<FieldChange>();
        void Compare(string field, string? x, string? y)
        {
            if (!string.Equals(Normal(x), Normal(y), StringComparison.OrdinalIgnoreCase))
                changes.Add(new(field, Tidy(x) is { Length: > 0 } o ? o : "None", Tidy(y) is { Length: > 0 } n ? n : "None"));
        }
        Compare("Status", StatusText(a.Status), StatusText(b.Status));
        Compare("Restrictions", RestrictionText(a), RestrictionText(b));
        Compare("Road", a.RoadCondition, b.RoadCondition);
        Compare("Weather", a.Weather, b.Weather);
        Compare("Details", a.Details, b.Details);
        return changes;
    }

    public static bool Matches(Subscription s, RoadChange change)
    {
        var report = change.Current;
        if (s.ReportIds.Count > 0 && !s.ReportIds.Contains(report.Id)) return false;
        if (!string.IsNullOrWhiteSpace(s.Road) && RoadKey(s.Road) != RoadKey(report.Road ?? "")) return false;

        var diff = change is { Old: { } o, New: { } n } ? Diff(o, n) : null;
        if (s.Detail == ChangeDetail.StatusOnly && diff is not null && !diff.Any(d => d.Field is "Status" or "Restrictions")) return false;

        if (s.MinStatus <= RoadStatus.Open) return true;
        // Either side counts, so people who heard about a closure also hear that it ended.
        if (Worst(change.Old) >= s.MinStatus || Worst(change.New) >= s.MinStatus) return true;
        // Losing or regaining a readable status matters to everyone. Wording changes while it's unreadable don't.
        return change.Old is not null && change.New is not null && change.Old.Status != change.New.Status
            && (change.Old.Status == RoadStatus.Unknown || change.New.Status == RoadStatus.Unknown);
    }

    /// <summary>"I-90", "i 90" and "I90" are the same road.</summary>
    public static string RoadKey(string road) => NotAlphanumeric().Replace(road, "").ToUpperInvariant();

    public static string StatusText(RoadStatus s) => s switch
    {
        RoadStatus.Open => "Open",
        RoadStatus.Advisory => "Advisory",
        RoadStatus.TractionAdvised => "Traction tires advised",
        RoadStatus.TractionRequired => "Traction tires required",
        RoadStatus.ChainsRequired => "Chains required",
        RoadStatus.Closed => "Closed",
        _ => "Unknown",
    };

    public static string RestrictionText(RoadReport r) => string.Join("\n", r.Restrictions.Select(x => $"{x.Direction}: {Tidy(x.Text)}"));

    static RoadStatus Worst(RoadReport? r) => r is null ? RoadStatus.Unknown : r.Restrictions.Select(x => x.Status).Append(r.Status).Max();

    static string Tidy(string? s) => s is null ? "" : Spaces().Replace(s, " ").Trim();
    static string Normal(string? s) => LineEnds().Replace(Tidy(s), "$1").TrimEnd('.', ' ');

    [GeneratedRegex("[ \t\r\f]+")] private static partial Regex Spaces();
    [GeneratedRegex("[. ]+(\n|$)")] private static partial Regex LineEnds();
    [GeneratedRegex("[^A-Za-z0-9]")] private static partial Regex NotAlphanumeric();
}
