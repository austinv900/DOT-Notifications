using DotNotify.Core;
using DotNotify.Core.Admin;
using DotNotify.Core.Data;
using DotNotify.Core.Discord;
using DotNotify.Core.Roads;
using DotNotify.Sdk;
using Microsoft.EntityFrameworkCore;
using static DotNotify.IntegrationTests.TestApp;

namespace DotNotify.IntegrationTests;

public class NotificationTests
{
    static readonly TimeSpan Hour = TimeSpan.FromHours(1);

    [Fact]
    public async Task A_change_posts_once_and_marks_the_previous_message()
    {
        await using var app = await StartAsync();
        await app.PollAfterAsync(TimeSpan.Zero);
        await app.SubscribeAsync(new() { ChannelId = Channel, SourceId = "sample-passes", PingRoleId = Role });
        await app.Worker.SendDueAsync(Ct);
        Assert.Empty(app.Discord.Sent); // The first fetch is only a starting point.

        await app.PollAfterAsync(Hour);
        await app.Worker.SendDueAsync(Ct);
        await app.Worker.SendDueAsync(Ct);
        var closed = Assert.Single(app.Discord.Sent);
        Assert.Equal((Channel, Role), (closed.Channel, closed.Message.PingRoleId!.Value));
        Assert.Contains("Open → **Closed**", closed.Message.Embeds[0].Description);
        Assert.Empty(app.Discord.Edits);

        await app.PollAfterAsync(TimeSpan.FromMinutes(5)); // Nothing changed.
        await app.PollAfterAsync(Hour);
        await app.Worker.SendDueAsync(Ct);
        Assert.Equal(2, app.Discord.Sent.Count);
        var edit = Assert.Single(app.Discord.Edits);
        Assert.Equal(closed.Id, edit.Id);
        Assert.Contains($"/{GuildId}/{Channel}/{app.Discord.Sent[1].Id}", edit.Message.Embeds[0].Description);
    }

    [Fact]
    public async Task Messages_interrupted_by_a_restart_are_sent_again()
    {
        await using var app = await StartAsync();
        await app.SubscribeAsync();
        await app.PollAfterAsync(TimeSpan.Zero);
        await app.PollAfterAsync(Hour);
        await using (var db = app.Db()) await db.Deliveries.ExecuteUpdateAsync(u => u.SetProperty(d => d.State, DeliveryState.Sending), Ct);

        await app.Worker.SendDueAsync(Ct);
        Assert.Empty(app.Discord.Sent);
        await app.Worker.RecoverAsync(Ct);
        await app.Worker.SendDueAsync(Ct);
        Assert.Single(app.Discord.Sent);
    }

    [Fact]
    public async Task Temporary_failures_retry_and_keep_the_order()
    {
        await using var app = await StartAsync();
        await app.SubscribeAsync();
        await app.PollAfterAsync(TimeSpan.Zero);
        await app.PollAfterAsync(Hour);
        app.Discord.FailSend = _ => new HttpRequestException("Discord is down");
        await app.Worker.SendDueAsync(Ct);
        await app.PollAfterAsync(Hour);
        // The first message is due again by now and fails again, so the second has to wait.
        await app.Worker.SendDueAsync(Ct);
        app.Discord.FailSend = _ => null;
        Assert.Equal(0, await app.Worker.SendDueAsync(Ct));

        app.Time.Advance(TimeSpan.FromMinutes(1));
        await app.Worker.SendDueAsync(Ct);
        Assert.Equal(["Open → **Closed**", "Closed → **Open**"], app.Discord.Sent.Select(s => s.Message.Embeds[0].Description!.Split('\n')[0].Replace("**Status:** ", "")));
    }

    [Fact]
    public async Task A_missing_channel_pauses_the_notification_with_a_reason()
    {
        await using var app = await StartAsync();
        await app.SubscribeAsync();
        await app.SubscribeAsync(new() { ChannelId = Channel2, SourceId = "sample-passes" });
        await app.PollAfterAsync(TimeSpan.Zero);
        await app.PollAfterAsync(Hour);
        app.Discord.FailSend = c => c == Channel ? new ChannelUnavailableException("The channel was deleted.") : null;
        await app.Worker.SendDueAsync(Ct);

        Assert.Equal(Channel2, Assert.Single(app.Discord.Sent).Channel);
        var all = await app.GuildAdmin.ListAsync(AdminActor, GuildId, Ct);
        Assert.Equal((true, "The channel was deleted."), (all[0].Paused, all[0].PauseReason));
        Assert.False(all[1].Paused);
    }

    [Fact]
    public async Task Turning_the_plugin_off_or_removing_the_bot_stops_messages()
    {
        await using var app = await StartAsync();
        await app.SubscribeAsync();
        await app.GuildAdmin.SaveAsync(OtherActor, OtherGuild, null, new() { ChannelId = OtherChannel, SourceId = "sample-passes" }, Ct);
        await app.PollAfterAsync(TimeSpan.Zero);
        await app.GuildAdmin.SetSwitchAsync(AdminActor, GuildId, GuildItemType.Plugin, "sample", false, Ct);
        app.Discord.GuildList.RemoveAll(g => g.Id == OtherGuild);
        await app.Discord.RaiseGuildsChangedAsync();

        await app.PollAfterAsync(Hour);
        await app.Worker.SendDueAsync(Ct);
        Assert.Empty(app.Discord.Sent);
    }

    [Fact]
    public async Task Failed_fetches_keep_old_data_and_mark_it_stale()
    {
        await using var app = await StartAsync();
        var source = new ScriptedSource();
        await using var poller = new PollerWith(app, source);
        source.Next = [Alert("a"), Alert("b"), Alert("c"), Alert("d"), Alert("e")];
        await poller.PollAsync();

        source.Next = null; // Throws.
        Assert.Equal(PollOutcome.Failed, await poller.PollAsync());
        source.Next = []; // Everything gone at once looks like a fault.
        Assert.Equal(PollOutcome.Failed, await poller.PollAsync());
        await using (var db = app.Db())
        {
            Assert.Equal(5, await db.Reports.CountAsync(r => r.SourceId == "scripted", Ct));
            Assert.Contains("returned nothing", (await db.Sources.SingleAsync(s => s.SourceId == "scripted", Ct)).LastError);
        }

        source.Next = [Alert("a"), Alert("b"), Alert("c"), Alert("d")];
        await poller.PollAsync();
        await using (var db = app.Db()) Assert.Empty(await db.Changes.ToListAsync(Ct)); // Missing once isn't enough.
        await poller.PollAsync();
        await using (var db = app.Db()) Assert.Equal((ChangeType.Cleared, "e"), await db.Changes.Select(c => new ValueTuple<ChangeType, string>(c.Type, c.ReportId)).SingleAsync(Ct));
    }

    [Fact]
    public async Task Refreshing_twice_in_a_minute_asks_the_dot_once()
    {
        await using var app = await StartAsync();
        Assert.Equal(PollOutcome.Updated, await app.Poller.PollAsync("sample-passes", Ct));
        Assert.Equal(PollOutcome.TooSoon, await app.Poller.PollAsync("sample-passes", Ct));
        Assert.Equal(PollOutcome.UnknownSource, await app.Poller.PollAsync("nope", Ct));
    }

    [Fact]
    public async Task Admins_only_reach_their_own_server()
    {
        await using var app = await StartAsync();
        var s = await app.SubscribeAsync();
        await Refused(() => app.GuildAdmin.ListAsync(OtherActor, GuildId, Ct), "Manage Server");
        await Refused(() => app.GuildAdmin.RemoveAsync(OtherActor, GuildId, s.Id, Ct), "Manage Server");
        // Allowed in their own server, but the notification belongs to another one.
        await Refused(() => app.GuildAdmin.RemoveAsync(OtherActor, OtherGuild, s.Id, Ct), "doesn't exist");
        await Refused(() => app.GuildAdmin.SaveAsync(OtherActor, OtherGuild, null, new() { ChannelId = Channel, SourceId = "sample-passes" }, Ct), "channel in this server");

        // Losing the permission counts straight away.
        app.Discord.Managers.Remove((GuildId, Admin));
        await Refused(() => app.GuildAdmin.SetPausedAsync(AdminActor, GuildId, s.Id, true, Ct), "Manage Server");
    }

    [Theory]
    [InlineData(104UL, null, "can't post in #locked")]
    [InlineData(Channel, GuildId, "Everyone can't be pinged")]
    [InlineData(Channel, 999UL, "Choose a role")]
    public async Task Checks_channels_and_roles(ulong channel, ulong? role, string error)
    {
        await using var app = await StartAsync();
        await Refused(() => app.SubscribeAsync(new() { ChannelId = channel, SourceId = "sample-passes", PingRoleId = role }), error);
    }

    [Fact]
    public async Task The_notify_command_works_end_to_end()
    {
        await using var app = await StartAsync();
        await app.PollAfterAsync(TimeSpan.Zero);
        async Task<string> Run(string sub, ulong user = Admin, params (string, object)[] values) =>
            (await app.Router.RunAsync("notify", new(GuildId, Channel, user, "admin", sub, values.ToDictionary(v => v.Item1, v => v.Item2)), Ct)).Text!;

        var choices = await app.Router.SuggestAsync("notify", new(GuildId, Channel, Admin, "admin", "add", new Dictionary<string, object>()), "what", "example", Ct);
        Assert.Equal("sample-passes|example-pass", Assert.Single(choices).Value);
        Assert.Contains("You need the Manage Server permission", await Run("add", OtherAdmin, ("what", "sample-passes")));
        Assert.Contains("Added notification 1: Example Pass → <#102>", await Run("add", Admin, ("what", choices[0].Value), ("channel", Channel2), ("level", "Closed")));
        Assert.Contains("**1** · Example Pass", await Run("list"));
        Assert.Equal("Test message posted.", await Run("test", Admin, ("id", 1L)));
        Assert.Equal(Channel2, Assert.Single(app.Discord.Sent).Channel);
        Assert.Equal("Removed notification 1.", await Run("remove", Admin, ("id", 1L)));
        Assert.Contains("No notifications yet", await Run("list"));
    }

    static RoadReport Alert(string id) => new() { Id = id, Kind = ReportKind.Alert, Name = id, Status = RoadStatus.Advisory, Details = "x" };
    static async Task Refused(Func<Task> action, string error) => Assert.Contains(error, (await Assert.ThrowsAsync<UserErrorException>(action)).Message);

    sealed class ScriptedSource : IRoadDataSource
    {
        public IReadOnlyList<RoadReport>? Next { get; set; }
        public DataSourceInfo Info { get; } = new("scripted", "Scripted", "XX");
        public Task<IReadOnlyList<RoadReport>> FetchAsync(CancellationToken ct) => Next is { } n ? Task.FromResult(n) : throw new HttpRequestException("DOT is down");
    }

    /// <summary>Adds a source that the test controls, and moves past the one-minute limit before each poll.</summary>
    sealed class PollerWith : IAsyncDisposable
    {
        readonly TestApp _app;
        public PollerWith(TestApp app, IRoadDataSource source)
        {
            _app = app;
            app.Plugins.ExtraSources = [new("test", source.Info, source)];
        }
        public Task<PollOutcome> PollAsync()
        {
            _app.Time.Advance(TimeSpan.FromMinutes(2));
            return _app.Poller.PollAsync("scripted", Ct);
        }
        public ValueTask DisposeAsync()
        {
            _app.Plugins.ExtraSources = [];
            return default;
        }
    }
}
