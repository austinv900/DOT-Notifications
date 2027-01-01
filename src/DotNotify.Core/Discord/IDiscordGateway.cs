using DotNotify.Sdk;

namespace DotNotify.Core.Discord;

public enum GuildAccess { None, Member, Manage }

public sealed record GuildInfo(ulong Id, string Name);
public sealed record ChannelInfo(ulong Id, string Name, bool CanPost);
public sealed record RoleInfo(ulong Id, string Name, bool Mentionable);

/// <summary>Everything the app needs from Discord, so the rest can be tested without it.</summary>
public interface IDiscordGateway : IBotMessenger
{
    bool Ready { get; }
    IReadOnlyList<GuildInfo> Guilds { get; }
    IReadOnlyList<ChannelInfo> GetChannels(ulong guildId);
    IReadOnlyList<RoleInfo> GetRoles(ulong guildId);

    /// <summary>Asks Discord which servers the bot is in, including joins the gateway cache has not shown yet.</summary>
    Task RefreshGuildsAsync(CancellationToken cancellationToken = default);

    /// <summary>Asks Discord now instead of using anything remembered.</summary>
    Task<GuildAccess> GetAccessAsync(ulong guildId, ulong userId, CancellationToken cancellationToken);

    /// <summary>Replaces the server's commands with this list.</summary>
    Task SetCommandsAsync(ulong guildId, IReadOnlyList<CommandDefinition> commands, CancellationToken cancellationToken);

    event Func<Task>? GuildsChanged;
}

/// <summary>Retrying won't help: the channel is gone or the bot may not post there.</summary>
public sealed class ChannelUnavailableException(string message) : Exception(message);
