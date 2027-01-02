using System.Globalization;
using System.Reflection;
using System.Text.Json;
using Discord;
using Discord.Rest;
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

    [Theory]
    [InlineData("en-US")]
    [InlineData("en-GB")]
    [InlineData("zh-TW")]
    public void Discord_guild_locales_can_be_created(string locale) =>
        Assert.Equal(locale, new CultureInfo(locale).Name);

    [Fact]
    public void Rest_guild_update_loads_locale_roles_without_culture_errors()
    {
        // Discord.Net builds CultureInfo from preferred_locale while hydrating a guild, which is what loads roles.
        var rest = typeof(RestGuild).Assembly;
        var client = new DiscordRestClient();
        var guild = (RestGuild)Activator.CreateInstance(typeof(RestGuild), BindingFlags.Instance | BindingFlags.NonPublic, null, [client, 1UL], null)!;
        var model = Activator.CreateInstance(rest.GetType("Discord.API.Guild", throwOnError: true)!, nonPublic: true)!;
        Set(model, "Id", 1UL);
        Set(model, "Name", "Cascade");
        Set(model, "PreferredLocale", "en-US");
        Set(model, "OwnerId", 2UL);
        var role = Activator.CreateInstance(rest.GetType("Discord.API.Role", throwOnError: true)!, nonPublic: true)!;
        Set(role, "Id", 1UL);
        Set(role, "Name", "@everyone");
        Set(role, "Permissions", "0");
        Set(model, "Roles", Array.CreateInstance(role.GetType(), 1));
        ((Array)model.GetType().GetProperty("Roles", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!.GetValue(model)!).SetValue(role, 0);
        typeof(RestGuild).GetMethod("Update", BindingFlags.Instance | BindingFlags.NonPublic, [model.GetType()])!.Invoke(guild, [model]);
        Assert.Equal("en-US", guild.PreferredCulture.Name);
        Assert.Equal("Cascade", guild.Name);
        Assert.Contains(guild.Roles, r => r.Name == "@everyone");
    }

    static void Set(object target, string name, object value)
    {
        var prop = target.GetType().GetProperty(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException(name);
        prop.SetValue(target, value);
    }
}
