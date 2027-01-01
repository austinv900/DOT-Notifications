using System.Text.Json;
using Discord;
using DotNotify.Core.Commands;
using DotNotify.Sdk;
using DotNotify.Web;
using DotNotify.Web.Discord;
using Microsoft.AspNetCore.Http;

namespace DotNotify.UnitTests;

/// <summary>Discord.Net checks commands and embeds against Discord's rules when it builds them.</summary>
public class DiscordTests
{
    [Fact]
    public void Built_in_commands_are_valid()
    {
        IBotCommand[] all = [new PassCommand(null!), new RoadsCommand(null!), new RefreshCommand(null!, null!), new NotifyCommand(null!, null!, null!)];
        Assert.Equal(Definitions.BuiltInCommands.Order(), all.Select(c => c.Definition.Name).Order());
        foreach (var c in all)
        {
            Assert.Null(Definitions.CommandProblem(c.Definition));
            var built = (SlashCommandProperties)DiscordGateway.Build(c.Definition);
            Assert.Equal(c.Definition.Permission == CommandPermission.ManageServer, built.DefaultMemberPermissions.IsSpecified && built.DefaultMemberPermissions.Value == GuildPermission.ManageGuild);
        }
        var add = ((SlashCommandProperties)DiscordGateway.Build(all[3].Definition)).Options.Value.Single(o => o.Name == "add");
        Assert.Equal(["what", "channel", "level", "road", "ping", "status_only"], add.Options.Select(o => o.Name));
        Assert.True(add.Options[0].IsAutocomplete);
    }

    [Fact]
    public void Oversized_messages_are_cut_instead_of_refused()
    {
        var long_ = new string('x', 9000);
        var embeds = DiscordGateway.Embeds(new BotMessage
        {
            Embeds = [.. Enumerable.Range(0, 12).Select(_ => new BotEmbed { Title = long_, Description = long_, Footer = long_, Fields = [.. Enumerable.Range(0, 30).Select(_ => new BotField(long_, long_))] })],
        });
        Assert.InRange(embeds.Sum(e => e.Length), 5000, 6000);
    }

    [Fact]
    public void Empty_parts_are_left_out()
    {
        var e = Assert.Single(DiscordGateway.Embeds(new BotMessage { Embeds = [new BotEmbed { Title = "T", Description = " ", Fields = [new("A", "")] }, new BotEmbed()] }));
        Assert.Empty(e.Fields);
    }

    [Fact]
    public void Lists_servers_where_the_person_can_manage()
    {
        using var json = JsonDocument.Parse("""
            [{"id":"1","name":"Owner","owner":true,"permissions":"0"},{"id":"2","name":"Manager","owner":false,"permissions":"32"},
             {"id":"3","name":"Admin","owner":false,"permissions":"8"},{"id":"4","name":"Member","owner":false,"permissions":"2048"}]
            """);
        Assert.Equal([1UL, 2UL, 3UL], Auth.ManageableGuilds(json.RootElement).Select(g => g.Id));
    }

    [Theory]
    [InlineData("/servers/1", "/servers/1")]
    [InlineData("https://evil.example", "/servers")]
    [InlineData("//evil.example", "/servers")]
    [InlineData("/\\evil.example", "/servers")]
    [InlineData(null, "/servers")]
    public void Login_only_returns_to_this_site(string? url, string expected) => Assert.Equal(expected, Auth.Local(url));

    [Theory]
    [InlineData("https://dot-notifications.vandersluis.club", "dot-notifications.vandersluis.club")]
    [InlineData("https://dot-notifications.vandersluis.club/", "dot-notifications.vandersluis.club")]
    [InlineData("https://dot-notifications.vandersluis.club:443", "dot-notifications.vandersluis.club")]
    [InlineData("http://example.com", "example.com")]
    [InlineData("http://example.com:80", "example.com")]
    [InlineData("http://localhost:8080", "localhost:8080")]
    [InlineData("https://example.com:8443", "example.com:8443")]
    public void Public_host_omits_the_default_port(string url, string expected) =>
        Assert.Equal(expected, PublicOrigin.Host(new Uri(url)).Value);

    [Fact]
    public void FromUriComponent_is_why_the_default_port_leaked_into_redirects()
    {
        // HostString.FromUriComponent(Uri) always appends the port, including 443.
        Assert.Equal("dot-notifications.vandersluis.club:443", HostString.FromUriComponent(new Uri("https://dot-notifications.vandersluis.club")).Value);
        Assert.Equal("dot-notifications.vandersluis.club", PublicOrigin.Host(new Uri("https://dot-notifications.vandersluis.club")).Value);
    }
}
