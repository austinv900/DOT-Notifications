using System.Collections.Concurrent;
using System.Text.Json;
using Discord;
using Discord.Net;
using Discord.Rest;
using Discord.WebSocket;
using DotNotify.Core.Commands;
using DotNotify.Core.Discord;
using DotNotify.Core.Roads;
using DotNotify.Sdk;
using ChannelInfo = DotNotify.Core.Discord.ChannelInfo;
using GuildInfo = DotNotify.Core.Discord.GuildInfo;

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
    readonly ConcurrentDictionary<ulong, string> _knownGuilds = new();
    readonly ConcurrentDictionary<ulong, IReadOnlyList<ChannelInfo>> _restChannels = new();
    readonly ConcurrentDictionary<ulong, IReadOnlyList<RoleInfo>> _restRoles = new();
    readonly SemaphoreSlim _guildRefresh = new(1);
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
            RememberSocketGuilds();
            _log.LogInformation("Connected to Discord as {Bot} in {Count} servers", _client.CurrentUser.Username, Guilds.Count);
            return RaiseGuildsChanged();
        };
        // GUILD_CREATE after READY is GuildAvailable, not JoinedGuild. The servers page has to hear about both.
        _client.GuildAvailable += g =>
        {
            Remember(g.Id, g.Name);
            return RaiseGuildsChanged();
        };
        _client.JoinedGuild += g =>
        {
            Remember(g.Id, g.Name);
            return RaiseGuildsChanged();
        };
        _client.LeftGuild += g =>
        {
            Forget(g.Id);
            return RaiseGuildsChanged();
        };
        _client.SlashCommandExecuted += c => InBackground(() => RunCommandAsync(c));
        _client.AutocompleteExecuted += a => InBackground(() => SuggestAsync(a));
    }

    public event Func<Task>? GuildsChanged;
    public bool Ready => _ready && _client.ConnectionState == ConnectionState.Connected;

    public IReadOnlyList<GuildInfo> Guilds => [.. _knownGuilds.Select(g => new GuildInfo(g.Key, g.Value))];

    public IReadOnlyList<ChannelInfo> GetChannels(ulong guildId)
    {
        if (SocketGuild(guildId) is { } g)
            return
            [
                .. g.TextChannels.Where(c => c.GetChannelType() is ChannelType.Text or ChannelType.News).OrderBy(c => c.Category?.Position ?? -1).ThenBy(c => c.Position).Select(c =>
                {
                    var p = g.CurrentUser?.GetPermissions(c);
                    return new ChannelInfo(c.Id, c.Name, p is { ViewChannel: true, SendMessages: true, EmbedLinks: true });
                }),
            ];
        return _restChannels.GetValueOrDefault(guildId) ?? [];
    }

    public IReadOnlyList<RoleInfo> GetRoles(ulong guildId)
    {
        if (SocketGuild(guildId) is { } g)
            return [.. g.Roles.Where(r => !r.IsEveryone && !r.IsManaged).OrderByDescending(r => r.Position).Select(r => new RoleInfo(r.Id, r.Name, r.IsMentionable))];
        return _restRoles.GetValueOrDefault(guildId) ?? [];
    }

    public async Task RefreshGuildsAsync(CancellationToken ct)
    {
        await _guildRefresh.WaitAsync(ct);
        try
        {
            var rest = await FetchRestGuildsAsync(ct);
            if (rest is not null)
            {
                foreach (var g in rest) Remember(g.Id, g.Name);
                foreach (var id in _knownGuilds.Keys.ToArray())
                    if (rest.All(g => g.Id != id) && _client.GetGuild(id) is null) Forget(id);
            }
            RememberSocketGuilds();
            foreach (var id in _knownGuilds.Keys.ToArray())
                if (SocketGuild(id) is null) await CacheRestGuildAsync(id, ct);
        }
        finally { _guildRefresh.Release(); }
    }

    public async Task<GuildAccess> GetAccessAsync(ulong guildId, ulong userId, CancellationToken ct)
    {
        var options = new RequestOptions { CancelToken = ct };
        ulong ownerId;
        IEnumerable<IRole> guildRoles;
        if (SocketGuild(guildId) is { } guild)
        {
            ownerId = guild.OwnerId;
            guildRoles = guild.Roles;
        }
        else
        {
            RestGuild? rest;
            try { rest = await _client.Rest.GetGuildAsync(guildId, options); }
            catch (HttpException e) when (e.HttpCode == System.Net.HttpStatusCode.NotFound) { return GuildAccess.None; }
            if (rest is null) return GuildAccess.None;
            ownerId = rest.OwnerId;
            guildRoles = rest.Roles;
        }
        if (ownerId == userId) return GuildAccess.Manage;
        // Members aren't cached without the privileged intent, so this always asks Discord.
        if (await _client.Rest.GetGuildUserAsync(guildId, userId, options) is not { } member) return GuildAccess.None;
        var roles = member.RoleIds.ToHashSet();
        var can = guildRoles.Where(r => r.Id == guildId || roles.Contains(r.Id)).Any(r => r.Permissions.Administrator || r.Permissions.ManageGuild);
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
        var fingerprint = JsonSerializer.Serialize(commands);
        if (_commands.TryGetValue(guildId, out var last) && last == fingerprint) return;
        var built = commands.Select(Build).ToArray();
        var options = new RequestOptions { CancelToken = ct };
        if (_client.GetGuild(guildId) is { } guild)
            await guild.BulkOverwriteApplicationCommandAsync(built, options);
        else if (await _client.Rest.GetGuildAsync(guildId, options) is { } rest)
            await rest.BulkOverwriteApplicationCommandsAsync(built, options);
        else return;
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

    Task RaiseGuildsChanged() => InBackground(async () =>
    {
        try { await RefreshGuildsAsync(_stop.Token); }
        catch (OperationCanceledException) { }
        await (GuildsChanged?.Invoke() ?? Task.CompletedTask);
    });

    void Remember(ulong id, string? name) => _knownGuilds[id] = string.IsNullOrWhiteSpace(name) ? "Server" : name;

    void RememberSocketGuilds()
    {
        foreach (var g in _client.Guilds) Remember(g.Id, g.Name);
    }

    void Forget(ulong id)
    {
        _knownGuilds.TryRemove(id, out _);
        _restChannels.TryRemove(id, out _);
        _restRoles.TryRemove(id, out _);
        _commands.TryRemove(id, out _);
    }

    /// <summary>A connected socket guild has channels and roles. Unavailable guilds stay in the cache with neither.</summary>
    SocketGuild? SocketGuild(ulong guildId) => _client.GetGuild(guildId) is { IsConnected: true } g ? g : null;

    async Task<List<GuildInfo>?> FetchRestGuildsAsync(CancellationToken ct)
    {
        try
        {
            var guilds = new List<GuildInfo>();
            await foreach (var page in _client.Rest.GetGuildSummariesAsync(new RequestOptions { CancelToken = ct }))
                foreach (var g in page) guilds.Add(new GuildInfo(g.Id, g.Name ?? "Server"));
            return guilds;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _log.LogWarning(e, "Couldn't list the servers the bot is in");
            return null;
        }
    }

    async Task CacheRestGuildAsync(ulong guildId, CancellationToken ct)
    {
        var options = new RequestOptions { CancelToken = ct };
        try
        {
            if (await _client.Rest.GetGuildAsync(guildId, options) is not { } guild) return;
            Remember(guild.Id, guild.Name);
            var me = await guild.GetCurrentUserAsync(options);
            var channels = await guild.GetTextChannelsAsync(options);
            _restChannels[guildId] =
            [
                .. channels.Where(c => c.GetChannelType() is ChannelType.Text or ChannelType.News)
                    .OrderBy(c => c.CategoryId is null ? -1 : 0).ThenBy(c => c.Position)
                    .Select(c =>
                    {
                        var p = me?.GetPermissions(c);
                        return new ChannelInfo(c.Id, c.Name, p is { ViewChannel: true, SendMessages: true, EmbedLinks: true });
                    }),
            ];
            _restRoles[guildId] = [.. guild.Roles.Where(r => !r.IsEveryone && !r.IsManaged).OrderByDescending(r => r.Position).Select(r => new RoleInfo(r.Id, r.Name, r.IsMentionable))];
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _log.LogWarning(e, "Couldn't load channels for server {Guild}", guildId);
        }
    }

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
            // REST can list the bot's servers before the gateway cache is filled.
            await RefreshGuildsAsync(ct);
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
