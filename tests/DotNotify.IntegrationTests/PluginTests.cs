using DotNotify.Core;
using DotNotify.Core.Data;
using DotNotify.Core.Plugins;
using Microsoft.EntityFrameworkCore;
using static DotNotify.IntegrationTests.TestApp;

namespace DotNotify.IntegrationTests;

public class PluginTests
{
    static async Task<string> RunSample(TestApp app) =>
        (await app.Router.RunAsync("sample", new(GuildId, Channel, Admin, "Sam", null, new Dictionary<string, object>()), Ct)).Text!;

    [Fact]
    public async Task Upload_enable_use_and_unload()
    {
        await using var app = await StartAsync(builtInSample: false);
        await app.OwnerService.UploadAsync(OwnerActor, Password, SampleZip(), Ct);
        var staged = Assert.Single(await app.OwnerService.ListPluginsAsync(OwnerActor, Ct));
        Assert.Equal((PluginState.Disabled, "1.0.0", 64), (staged.State, staged.Staged!.Version, staged.Staged.Sha256.Length));
        Assert.Empty(app.Plugins.Commands); // Uploading runs nothing.

        Assert.Equal("The plugin is running.", await app.OwnerService.EnableAsync(OwnerActor, Password, "sample", Ct));
        Assert.Contains(app.Discord.Commands[GuildId], c => c.Name == "sample");
        Assert.StartsWith("Hello, Sam. There are 0 reports", await RunSample(app));
        await app.PollAfterAsync(TimeSpan.Zero);
        Assert.Contains("There are 1 reports", await RunSample(app));

        // This exact text means the old code left memory.
        Assert.Equal("The plugin is off.", await app.OwnerService.DisableAsync(OwnerActor, Password, "sample", Ct));
        Assert.DoesNotContain(app.Discord.Commands[GuildId], c => c.Name == "sample");
        Assert.Equal("That command is turned off in this server.", await RunSample(app));
        Assert.Empty(await app.Store.GetReportsAsync(cancellationToken: Ct));

        Assert.Equal("The plugin is removed.", await app.OwnerService.RemoveAsync(OwnerActor, Password, "sample", Ct));
        Assert.Empty(Directory.GetDirectories(Path.Combine(app.Options.DataDirectory, "plugins")));
    }

    [Fact]
    public async Task Settings_reach_the_plugin_and_reload_it()
    {
        await using var app = await StartAsync();
        Assert.Equal("Saved, and the plugin restarted.", await app.OwnerService.SaveSettingsAsync(OwnerActor, "sample", new Dictionary<string, string?> { ["greeting"] = "Howdy", ["nonsense"] = "x" }, Ct));
        Assert.StartsWith("Howdy, Sam.", await RunSample(app));
        await using var db = app.Db();
        Assert.Equal("greeting", (await db.PluginSettings.SingleAsync(Ct)).Key);
    }

    [Fact]
    public async Task A_broken_upgrade_keeps_the_old_version()
    {
        await using var app = await StartAsync();
        // The manifest names a different ID than the code does only after a rename, so break the assembly name instead.
        var zip = new MemoryStream();
        using (var a = new System.IO.Compression.ZipArchive(zip, System.IO.Compression.ZipArchiveMode.Create, true))
        {
            await using (var w = new StreamWriter(a.CreateEntry("plugin.json").Open())) await w.WriteAsync("""{"id":"sample","name":"Broken","version":"2.0.0","assembly":"b.dll","sdk":"1.0"}""");
            await using (var w = new StreamWriter(a.CreateEntry("b.dll").Open())) await w.WriteAsync("not a dll");
        }
        zip.Position = 0;
        await app.OwnerService.UploadAsync(OwnerActor, Password, zip, Ct);
        var e = await Assert.ThrowsAsync<UserErrorException>(() => app.OwnerService.EnableAsync(OwnerActor, Password, "sample", Ct));
        Assert.Contains("previous one was kept", e.Message);
        Assert.StartsWith("Hello, Sam.", await RunSample(app));
        var view = Assert.Single(await app.OwnerService.ListPluginsAsync(OwnerActor, Ct));
        Assert.Equal((PluginState.Running, "1.0.0", false), (view.State, view.Version, view.Uploaded));
    }

    [Fact]
    public async Task An_upload_replaces_a_built_in_plugin_until_it_is_removed()
    {
        await using var app = await StartAsync();
        await app.OwnerService.UploadAsync(OwnerActor, Password, SampleZip(j => j.Replace("\"1.0.0\"", "\"1.1.0\"")), Ct);
        await app.OwnerService.EnableAsync(OwnerActor, Password, "sample", Ct);
        Assert.Equal(("1.1.0", true), (await app.OwnerService.ListPluginsAsync(OwnerActor, Ct)) is [var v] ? (v.Version, v.Uploaded) : default);
        await app.OwnerService.RemoveAsync(OwnerActor, Password, "sample", Ct);
        Assert.Equal(("1.0.0", false, PluginState.Running), (await app.OwnerService.ListPluginsAsync(OwnerActor, Ct)) is [var w] ? (w.Version, w.Uploaded, w.State) : default);
    }

    [Fact]
    public async Task Only_the_owner_with_the_password_can_change_plugins()
    {
        await using var app = await StartAsync();
        async Task Refused(string error, Func<Task> action) => Assert.Contains(error, (await Assert.ThrowsAsync<UserErrorException>(action)).Message);
        await Refused("Only the bot owner", () => app.OwnerService.UploadAsync(AdminActor, Password, SampleZip(), Ct));
        await Refused("Only the bot owner", () => app.OwnerService.ListPluginsAsync(AdminActor, Ct));
        for (var i = 0; i < 5; i++) await Refused("isn't right", () => app.OwnerService.DisableAsync(OwnerActor, "wrong", "sample", Ct));
        await Refused("Too many wrong passwords", () => app.OwnerService.DisableAsync(OwnerActor, Password, "sample", Ct));
        Assert.Equal(PluginState.Running, (await app.OwnerService.ListPluginsAsync(OwnerActor, Ct))[0].State);
        app.Time.Advance(TimeSpan.FromMinutes(16));
        await app.OwnerService.DisableAsync(OwnerActor, Password, "sample", Ct);
    }

    [Fact]
    public async Task Commands_can_be_turned_off_per_server()
    {
        await using var app = await StartAsync();
        await app.GuildAdmin.SetSwitchAsync(AdminActor, GuildId, GuildItemType.Command, "roads", false, Ct);
        Assert.DoesNotContain(app.Discord.Commands[GuildId], c => c.Name == "roads");
        Assert.Contains(app.Discord.Commands[OtherGuild], c => c.Name == "roads");
        await app.GuildAdmin.SetSwitchAsync(AdminActor, GuildId, GuildItemType.Command, "roads", true, Ct);
        Assert.Contains(app.Discord.Commands[GuildId], c => c.Name == "roads");
    }
}
