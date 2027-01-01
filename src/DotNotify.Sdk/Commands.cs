namespace DotNotify.Sdk;

public enum CommandPermission { Everyone, ManageServer }

public enum CommandOptionType { String, Integer, Number, Boolean, Channel, Role, User }

public sealed record CommandChoice(string Name, string Value);

public sealed record CommandOption(string Name, string Description, CommandOptionType Type = CommandOptionType.String)
{
    public bool Required { get; init; }
    /// <summary>Calls <see cref="IBotCommand.AutocompleteAsync"/> while the person types. String options only.</summary>
    public bool Autocomplete { get; init; }
    public IReadOnlyList<CommandChoice> Choices { get; init; } = [];
}

public sealed record Subcommand(string Name, string Description)
{
    public IReadOnlyList<CommandOption> Options { get; init; } = [];
}

/// <summary>A slash command. Give it either options or subcommands, not both.</summary>
public sealed record CommandDefinition(string Name, string Description)
{
    public IReadOnlyList<CommandOption> Options { get; init; } = [];
    public IReadOnlyList<Subcommand> Subcommands { get; init; } = [];
    public CommandPermission Permission { get; init; } = CommandPermission.Everyone;
    /// <summary>Only the person who ran the command sees the reply.</summary>
    public bool Private { get; init; }
}

public interface IBotCommand
{
    CommandDefinition Definition { get; }

    Task<BotMessage> ExecuteAsync(CommandContext context, CancellationToken cancellationToken);

    /// <summary>Returns up to 25 suggestions. Discord drops answers that take longer than 3 seconds.</summary>
    Task<IReadOnlyList<CommandChoice>> AutocompleteAsync(CommandContext context, string option, string typed, CancellationToken cancellationToken)
        => Task.FromResult<IReadOnlyList<CommandChoice>>([]);
}

/// <summary>Values hold string, long, double, bool, or a ulong ID for channels, roles and users.</summary>
public sealed record CommandContext(ulong GuildId, ulong ChannelId, ulong UserId, string UserName, string? Subcommand, IReadOnlyDictionary<string, object> Values)
{
    public string? GetString(string name) => Values.TryGetValue(name, out var v) ? v as string : null;
    public T? Get<T>(string name) where T : struct => Values.TryGetValue(name, out var v) && v is T t ? t : null;
}

public sealed record BotMessage
{
    public string? Text { get; init; }
    public IReadOnlyList<BotEmbed> Embeds { get; init; } = [];
    /// <summary>The only role this message may ping. Other mentions in the text are shown but never notify anyone.</summary>
    public ulong? PingRoleId { get; init; }

    public static BotMessage FromText(string text) => new() { Text = text };
}

public sealed record BotEmbed
{
    public string? Title { get; init; }
    public string? Url { get; init; }
    public string? Description { get; init; }
    /// <summary>RGB, such as 0xD93025.</summary>
    public uint? Color { get; init; }
    public IReadOnlyList<BotField> Fields { get; init; } = [];
    public string? Footer { get; init; }
    public DateTimeOffset? Timestamp { get; init; }
}

public sealed record BotField(string Name, string Value, bool Inline = false);
