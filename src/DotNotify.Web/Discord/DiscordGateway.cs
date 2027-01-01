using System.Collections.Concurrent;
using System.Text.Json;
using Discord;
using Discord.Net;
using Discord.WebSocket;
using DotNotify.Core.Commands;
using DotNotify.Core.Discord;
using DotNotify.Core.Roads;
using DotNotify.Sdk;

namespace DotNotify.Web.Discord;

/// <summary>The live connection to Discord. Translates between Discord.Net and the SDK's own types.</summary>
public sealed class DiscordGateway : IDiscordGateway, IHostedService, IAsyncDisposable
{
    readonly DiscordSocketClient _client = new(new DiscordSocketConfig
    {
        GatewayIntents = GatewayIntents.Guilds, // No privileged intents: the bot never reads messages or member lists.
        LogLevel = LogSeverity.Info,
    });
    readonly ConcurrentDictionary<ulong, string> _commands = new();
    readonly CancellationTokenSource _stop = new();
    readonly Core.AppOptions _options;
    readonly Lazy<CommandRouter> _router;
    readonly ILogger<DiscordGateway> _log;
    volatile bool _ready;
    int _refused;

    public DiscordGateway(Core.AppOptions options, Lazy<CommandRouter> router, ILogger<DiscordGateway> log)
    {
        (_options, _router, _log) = (options, router, log);
        _client.Log += m =>
        {
            if (m.Exception is HttpException { HttpCode: System.Net.HttpStatusCode.Unauthorized } && Interlocked.Exchange(ref _refused, 1) == 0)
            {
                _ready = false;
                _log.LogCritical("Discord refused the bot token, so the bot is offline. Correct DISCORD_TOKEN and start the app again.");
                // Discord.Net would keep trying forever.
                return InBackground(_client.StopAsync);
            }
            if (_refused == 1) return Task.CompletedTask;
            _log.Log(m.Severity switch { LogSeverity.Critical or LogSeverity.Error => LogLevel.Error, LogSeverity.Warning => LogLevel.Warning, _ => LogLevel.Debug }, m.Exception, "Discord: {Message}", m.Message);
            return Task.CompletedTask;
        };
        _client.Ready += () =>
        {
            _ready = true;
            _log.LogInformation("Connected to Discord as {Bot} in {Count} servers", _client.CurrentUser.Username, _client.Guilds.Count);
            return RaiseGuildsChanged();
        };
        _client.JoinedGuild += _ => RaiseGuildsChanged();
        _client.LeftGuild += g =>
        {
            _commands.TryRemove(g.Id, out var _);
            return RaiseGuildsChanged();
        };
        _client.SlashCommandExecuted += c => InBackground(() => RunCommandAsync(c));
        _client.AutocompleteExecuted += a => InBackground(() => SuggestAsync(a));
    }

    public event Func<Task>? GuildsChanged;
    public bool Ready => _ready && _client.ConnectionState == ConnectionState.Connected;

    public IReadOnlyList<GuildInfo> Guilds => [.. _client.Guilds.Select(g => new GuildInfo(g.Id, g.Name ?? "Server"))];

    public IReadOnlyList<ChannelInfo> GetChannels(ulong guildId) => _client.GetGuild(guildId) is not { } g ? [] :
    [
        .. g.TextChannels.Where(c => c.GetChannelType() is ChannelType.Text or ChannelType.News).OrderBy(c => c.Category?.Position ?? -1).ThenBy(c => c.Position).Select(c =>
        {
            var p = g.CurrentUser?.GetPermissions(c);
            return new ChannelInfo(c.Id, c.Name, p is { ViewChannel: true, SendMessages: true, EmbedLinks: true });
        }),
    ];

    public IReadOnlyList<RoleInfo> GetRoles(ulong guildId) => _client.GetGuild(guildId) is not { } g ? [] :
        [.. g.Roles.Where(r => !r.IsEveryone && !r.IsManaged).OrderByDescending(r => r.Position).Select(r => new RoleInfo(r.Id, r.Name, r.IsMentionable))];

    public async Task<GuildAccess> GetAccessAsync(ulong guildId, ulong userId, CancellationToken ct)
    {
        if (_client.GetGuild(guildId) is not { } guild) return GuildAccess.None;
        if (guild.OwnerId == userId) return GuildAccess.Manage;
        // Members aren't cached without the privileged intent, so this always asks Discord.
        if (await _client.Rest.GetGuildUserAsync(guildId, userId, new RequestOptions { CancelToken = ct }) is not { } member) return GuildAccess.None;
        var roles = member.RoleIds.ToHashSet();
        var can = guild.Roles.Where(r => r.IsEveryone || roles.Contains(r.Id)).Any(r => r.Permissions.Administrator || r.Permissions.ManageGuild);
        return can ? GuildAccess.Manage : GuildAccess.Member;
    }

    public async Task<ulong> SendAsync(ulong channelId, BotMessage message, CancellationToken ct)
    {
        try
        {
            var channel = await FindChannelAsync(channelId, ct);
            var sent = await channel.SendMessageAsync(Text(message), embeds: Embeds(message), allowedMentions: Mentions(message), options: new RequestOptions { CancelToken = ct });
            return sent.Id;
        }
        catch (HttpException e) when (Explain(e) is { } reason) { throw new ChannelUnavailableException(reason); }
    }

    public async Task EditAsync(ulong channelId, ulong messageId, BotMessage message, CancellationToken ct)
    {
        try
        {
            var channel = await FindChannelAsync(channelId, ct);
            await channel.ModifyMessageAsync(messageId, m =>
            {
                m.Content = Text(message) ?? "";
                m.Embeds = Embeds(message);
                m.AllowedMentions = Mentions(message);
            }, new RequestOptions { CancelToken = ct });
        }
        catch (HttpException e) when (Explain(e) is { } reason) { throw new ChannelUnavailableException(reason); }
    }

    async Task<IMessageChannel> FindChannelAsync(ulong id, CancellationToken ct) =>
        await _client.GetChannelAsync(id, new RequestOptions { CancelToken = ct }) as IMessageChannel ?? throw new ChannelUnavailableException("The channel was deleted, or the bot can't see it.");

    /// <summary>Returns a reason when trying again can't help.</summary>
    static string? Explain(HttpException e) => (int?)e.DiscordCode switch
    {
        10003 => "The channel was deleted.",
        50001 => "The bot can't see the channel. Give it View Channel.",
        50013 => "The bot isn't allowed to post in the channel. Give it Send Messages and Embed Links.",
        _ => null,
    };

    public async Task SetCommandsAsync(ulong guildId, IReadOnlyList<CommandDefinition> commands, CancellationToken ct)
    {
        if (_client.GetGuild(guildId) is not { } guild) return;
        var fingerprint = JsonSerializer.Serialize(commands);
        if (_commands.TryGetValue(guildId, out var last) && last == fingerprint) return;
        await guild.BulkOverwriteApplicationCommandAsync([.. commands.Select(Build)], new RequestOptions { CancelToken = ct });
        _commands[guildId] = fingerprint;
    }

    internal static ApplicationCommandProperties Build(CommandDefinition c)
    {
        var builder = new SlashCommandBuilder().WithName(c.Name).WithDescription(c.Description);
        if (c.Permission == CommandPermission.ManageServer) builder.WithDefaultMemberPermissions(GuildPermission.ManageGuild);
        // Discord wants required options first.
        foreach (var o in c.Options.OrderByDescending(o => o.Required)) builder.AddOption(Build(o));
        foreach (var s in c.Subcommands)
        {
            var sub = new SlashCommandOptionBuilder().WithName(s.Name).WithDescription(s.Description).WithType(ApplicationCommandOptionType.SubCommand);
            foreach (var o in s.Options.OrderByDescending(o => o.Required)) sub.AddOption(Build(o));
            builder.AddOption(sub);
        }
        return builder.Build();
    }

    static SlashCommandOptionBuilder Build(CommandOption o)
    {
        var b = new SlashCommandOptionBuilder().WithName(o.Name).WithDescription(o.Description).WithRequired(o.Required).WithType(o.Type switch
        {
            CommandOptionType.Integer => ApplicationCommandOptionType.Integer,
            CommandOptionType.Number => ApplicationCommandOptionType.Number,
            CommandOptionType.Boolean => ApplicationCommandOptionType.Boolean,
            CommandOptionType.Channel => ApplicationCommandOptionType.Channel,
            CommandOptionType.Role => ApplicationCommandOptionType.Role,
            CommandOptionType.User => ApplicationCommandOptionType.User,
            _ => ApplicationCommandOptionType.String,
        });
        if (o.Autocomplete) b.WithAutocomplete(true);
        if (o.Type == CommandOptionType.Channel) b.ChannelTypes = [ChannelType.Text, ChannelType.News];
        foreach (var c in o.Choices) b.AddChoice(c.Name, c.Value);
        return b;
    }

    async Task RunCommandAsync(SocketSlashCommand command)
    {
        if (command.GuildId is not { } guildId)
        {
            await command.RespondAsync("Use this command in a server.", ephemeral: true);
            return;
        }
        // Answer within Discord's 3-second limit, then take the time needed.
        var definition = _router.Value.All.FirstOrDefault(c => c.Definition.Name == command.CommandName)?.Definition;
        await command.DeferAsync(ephemeral: definition?.Private ?? true);

        var options = command.Data.Options;
        string? subcommand = null;
        if (options.FirstOrDefault(o => o.Type == ApplicationCommandOptionType.SubCommand) is { } sub) (subcommand, options) = (sub.Name, sub.Options);
        var values = options.ToDictionary(o => o.Name, o => o.Value is ISnowflakeEntity e ? e.Id : o.Value);
        var context = new CommandContext(guildId, command.ChannelId ?? 0, command.User.Id, command.User.GlobalName ?? command.User.Username, subcommand, values);
        var reply = await _router.Value.RunAsync(command.CommandName, context, _stop.Token);
        await command.FollowupAsync(Text(reply), Embeds(reply), ephemeral: definition?.Private ?? true, allowedMentions: AllowedMentions.None);
    }

    async Task SuggestAsync(SocketAutocompleteInteraction a)
    {
        if (a.GuildId is not { } guildId) return;
        var values = a.Data.Options.Where(o => o.Value is not null && o.Type != ApplicationCommandOptionType.SubCommand).GroupBy(o => o.Name).ToDictionary(g => g.Key, g => g.First().Value);
        var context = new CommandContext(guildId, a.ChannelId ?? 0, a.User.Id, a.User.Username, a.Data.Options.FirstOrDefault(o => o.Type == ApplicationCommandOptionType.SubCommand)?.Name, values);
        var found = await _router.Value.SuggestAsync(a.Data.CommandName, context, a.Data.Current.Name, a.Data.Current.Value?.ToString() ?? "", _stop.Token);
        await a.RespondAsync(found.Select(c => new AutocompleteResult(c.Name, c.Value)));
    }

    /// <summary>Discord.Net's event thread must not wait for our work.</summary>
    Task InBackground(Func<Task> work)
    {
        _ = Task.Run(async () =>
        {
            try { await work(); }
            catch (Exception e) when (!_stop.IsCancellationRequested) { _log.LogError(e, "Handling a Discord event failed"); }
            catch (OperationCanceledException) { }
        });
        return Task.CompletedTask;
    }

    Task RaiseGuildsChanged() => InBackground(() => GuildsChanged?.Invoke() ?? Task.CompletedTask);

    static AllowedMentions Mentions(BotMessage m) => m.PingRoleId is { } role ? new AllowedMentions(AllowedMentionTypes.None) { RoleIds = [role] } : AllowedMentions.None;

    /// <summary>Cuts text to Discord's limits, including 6,000 characters for all embeds together. A message that is refused
    /// for its size would otherwise be retried and hold up its channel.</summary>
    internal static Embed[] Embeds(BotMessage message)
    {
        var left = 5900;
        string? Take(string? s, int max)
        {
            max = Math.Min(max, left);
            if (string.IsNullOrWhiteSpace(s) || max < 2) return null;
            s = MessageRenderer.Cut(s, max);
            left -= s.Length;
            return s;
        }
        var embeds = new List<Embed>();
        foreach (var e in message.Embeds.Take(10))
        {
            var b = new EmbedBuilder { Title = Take(e.Title, 256), Url = e.Url, Timestamp = e.Timestamp };
            if (e.Color is { } color) b.Color = new Color(color);
            if (Take(e.Footer, 1000) is { } footer) b.WithFooter(footer);
            b.Description = Take(e.Description, 4096);
            foreach (var f in e.Fields.Take(25))
                if (Take(f.Name, 256) is { } name && Take(f.Value, 1024) is { } value) b.AddField(name, value, f.Inline);
            if (b.Length > 0) embeds.Add(b.Build());
        }
        return [.. embeds];
    }

    static string? Text(BotMessage m) => m.Text is { } t ? MessageRenderer.Cut(t, 2000) : null;

    public async Task StartAsync(CancellationToken ct)
    {
        try
        {
            await _client.LoginAsync(TokenType.Bot, _options.DiscordToken);
            await _client.StartAsync();
        }
        catch (Exception e)
        {
            // Keep the dashboard up: it shows that the bot is offline.
            _log.LogCritical("Couldn't sign in to Discord, so the bot is offline. Check DISCORD_TOKEN and restart. ({Reason})", e.Message);
        }
    }

    public async Task StopAsync(CancellationToken ct)
    {
        await _stop.CancelAsync();
        await _client.StopAsync();
    }

    public async ValueTask DisposeAsync() => await _client.DisposeAsync();
}
