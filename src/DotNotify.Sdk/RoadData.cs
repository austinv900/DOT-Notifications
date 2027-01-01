namespace DotNotify.Sdk;

public enum ReportKind { MountainPass, RoadCondition, Alert }

/// <summary>Ordered from least to most severe. Use Unknown, never Open, for text you can't interpret.</summary>
public enum RoadStatus { Unknown = 0, Open = 1, Advisory = 2, TractionAdvised = 3, TractionRequired = 4, ChainsRequired = 5, Closed = 6 }

public sealed record TravelRestriction(string Direction, string Text, RoadStatus Status);

/// <summary>One pass, road segment or alert. Every data source maps its state's data to this.</summary>
public sealed record RoadReport
{
    /// <summary>Unique within the source and the same on every fetch. At most 64 characters.</summary>
    public required string Id { get; init; }
    public required ReportKind Kind { get; init; }
    public required string Name { get; init; }
    public required RoadStatus Status { get; init; }

    /// <summary>Set by the host from <see cref="DataSourceInfo"/>.</summary>
    public string SourceId { get; init; } = "";
    /// <summary>Set by the host from <see cref="DataSourceInfo"/>.</summary>
    public string State { get; init; } = "";

    public string? Road { get; init; }
    public double? Latitude { get; init; }
    public double? Longitude { get; init; }
    public int? ElevationFeet { get; init; }

    /// <summary>Shown to people, but a change in temperature alone doesn't send a notification.</summary>
    public double? TemperatureF { get; init; }
    public string? Weather { get; init; }
    public string? RoadCondition { get; init; }
    /// <summary>The full text of an alert.</summary>
    public string? Details { get; init; }
    public IReadOnlyList<TravelRestriction> Restrictions { get; init; } = [];

    /// <summary>When the DOT says it updated this. Leave null if it doesn't say; don't use the current time.</summary>
    public DateTimeOffset? UpdatedAt { get; init; }
    public string? Url { get; init; }

    /// <summary>Anything else worth showing. Changes here don't send a notification.</summary>
    public IReadOnlyDictionary<string, string> Extra { get; init; } = new Dictionary<string, string>();
}

/// <param name="Id">Unique across all plugins: lowercase letters, digits and dashes, at most 32 characters.</param>
/// <param name="State">Two-letter state code.</param>
public sealed record DataSourceInfo(string Id, string Name, string State)
{
    public string? Website { get; init; }
    public TimeSpan PollInterval { get; init; } = TimeSpan.FromMinutes(5);
}

public interface IRoadDataSource
{
    DataSourceInfo Info { get; }

    /// <summary>Returns everything the source currently reports. Throw if any part failed: a partial list
    /// would make the missing alerts look cleared.</summary>
    Task<IReadOnlyList<RoadReport>> FetchAsync(CancellationToken cancellationToken);
}

/// <param name="Stale">The latest fetch failed, so this may be out of date.</param>
public sealed record StoredReport(RoadReport Report, string SourceName, DateTimeOffset LastChecked, bool Stale);

public enum ChangeType { Added, Updated, Cleared }

/// <param name="Old">Null when added.</param>
/// <param name="New">Null when cleared.</param>
public sealed record RoadChange(ChangeType Type, RoadReport? Old, RoadReport? New)
{
    public RoadReport Current => New ?? Old ?? throw new InvalidOperationException("A change needs a report.");
}
