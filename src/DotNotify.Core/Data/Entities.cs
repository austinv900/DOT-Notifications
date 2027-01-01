using DotNotify.Sdk;

namespace DotNotify.Core.Data;

public sealed class Guild
{
    public ulong Id { get; set; }
    public string Name { get; set; } = "";
    /// <summary>False after the bot is removed. Settings are kept in case it comes back.</summary>
    public bool Present { get; set; }
    public DateTimeOffset JoinedAt { get; set; }
}

/// <summary>A row means the command or plugin is off in this server. Everything is on by default.</summary>
public sealed class GuildDisabledItem
{
    public ulong GuildId { get; set; }
    public GuildItemType Type { get; set; }
    public string Key { get; set; } = "";
}

public enum GuildItemType { Command, Plugin }

public enum ChangeDetail { All, StatusOnly }

public sealed class Subscription
{
    public long Id { get; set; }
    public ulong GuildId { get; set; }
    public ulong ChannelId { get; set; }
    public string SourceId { get; set; } = "";
    /// <summary>Empty means everything from the source.</summary>
    public List<string> ReportIds { get; set; } = [];
    /// <summary>Only reports on this road, such as "I-90".</summary>
    public string? Road { get; set; }
    public RoadStatus MinStatus { get; set; }
    public ChangeDetail Detail { get; set; }
    public ulong? PingRoleId { get; set; }
    public bool Paused { get; set; }
    /// <summary>Set when the bot paused it, for example because the channel was deleted.</summary>
    public string? PauseReason { get; set; }
    public ulong CreatedBy { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class StoredRoadReport
{
    public string SourceId { get; set; } = "";
    public string ReportId { get; set; } = "";
    public ReportKind Kind { get; set; }
    public RoadReport Report { get; set; } = null!;
    /// <summary>Good fetches in a row that didn't include this report.</summary>
    public int MissingCount { get; set; }
    public DateTimeOffset LastSeen { get; set; }
    public DateTimeOffset LastChanged { get; set; }
}

public sealed class SourceState
{
    public string SourceId { get; set; } = "";
    public DateTimeOffset? LastAttempt { get; set; }
    public DateTimeOffset? LastSuccess { get; set; }
    public string? LastError { get; set; }
    public int Failures { get; set; }
    public int EmptyResults { get; set; }
}

public sealed class Change
{
    public long Id { get; set; }
    public string SourceId { get; set; } = "";
    public string ReportId { get; set; } = "";
    public ChangeType Type { get; set; }
    public RoadReport? Old { get; set; }
    public RoadReport? New { get; set; }
    public DateTimeOffset At { get; set; }

    public RoadChange ToRoadChange() => new(Type, Old, New);
}

public enum DeliveryState { Pending, Sending, Sent, Failed, Skipped }

/// <summary>One message to one channel. Unique per subscription and change, so a change can't be queued twice.</summary>
public sealed class Delivery
{
    public long Id { get; set; }
    public long SubscriptionId { get; set; }
    public Subscription Subscription { get; set; } = null!;
    public long ChangeId { get; set; }
    public Change Change { get; set; } = null!;
    public ulong GuildId { get; set; }
    public ulong ChannelId { get; set; }
    public string ReportId { get; set; } = "";
    public DeliveryState State { get; set; }
    public int Attempts { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset NextAttempt { get; set; }
    public DateTimeOffset? SentAt { get; set; }
    public ulong? MessageId { get; set; }
    public bool Superseded { get; set; }
    public string? Error { get; set; }
}

public sealed class PluginRecord
{
    public string Id { get; set; } = "";
    public bool Enabled { get; set; }
    /// <summary>Folder of the uploaded version in use. Null means the built-in version.</summary>
    public string? Folder { get; set; }
    public string? Sha256 { get; set; }

    /// <summary>An uploaded version waiting to be switched on.</summary>
    public string? StagedFolder { get; set; }
    public string? StagedSha256 { get; set; }
    public string? StagedName { get; set; }
    public string? StagedVersion { get; set; }
    public DateTimeOffset? StagedAt { get; set; }
}

public sealed class PluginSettingValue
{
    public string PluginId { get; set; } = "";
    public string Key { get; set; } = "";
    public string Value { get; set; } = "";
    public bool Encrypted { get; set; }
}

public sealed class AuditEntry
{
    public long Id { get; set; }
    public DateTimeOffset At { get; set; }
    public ulong UserId { get; set; }
    public string UserName { get; set; } = "";
    public ulong? GuildId { get; set; }
    public string Action { get; set; } = "";
}

/// <summary>Servers a person could manage when they last signed in. Used only to list servers; changes are checked live.</summary>
public sealed class UserGuild
{
    public ulong UserId { get; set; }
    public ulong GuildId { get; set; }
    public string Name { get; set; } = "";
}
