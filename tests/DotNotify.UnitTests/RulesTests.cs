using System.IO.Compression;
using DotNotify.Core;
using DotNotify.Core.Commands;
using DotNotify.Core.Data;
using DotNotify.Core.Plugins;
using DotNotify.Core.Roads;
using DotNotify.Sdk;

namespace DotNotify.UnitTests;

public class RulesTests
{
    static RoadReport Pass(RoadStatus status, string road = "Wet", string weather = "Clear", double? temp = null) => new()
    {
        Id = "1", Kind = ReportKind.MountainPass, Name = "Test Pass", Road = "I-90", Status = status, RoadCondition = road, Weather = weather, TemperatureF = temp,
        Restrictions = [new("Eastbound", ChangeRules.StatusText(status), status)],
    };
    static RoadChange Update(RoadReport a, RoadReport b) => new(ChangeType.Updated, a, b);

    [Fact]
    public void Ignores_what_nobody_would_notice()
    {
        var a = Pass(RoadStatus.Open, "Bare and wet.", "Overcast. ", 30);
        var b = Pass(RoadStatus.Open, "Bare  and wet", "overcast", 12) with { UpdatedAt = DateTimeOffset.UtcNow, Extra = new Dictionary<string, string> { ["Wind"] = "5" } };
        Assert.Empty(ChangeRules.Diff(a, b));
    }

    [Fact]
    public void Lists_old_and_new()
    {
        var diff = ChangeRules.Diff(Pass(RoadStatus.Open), Pass(RoadStatus.Closed, "Slide"));
        Assert.Equal(["Status", "Restrictions", "Road"], diff.Select(d => d.Field));
        Assert.Equal(new FieldChange("Status", "Open", "Closed"), diff[0]);
    }

    [Theory]
    [InlineData(RoadStatus.Open, RoadStatus.Closed, true)]
    [InlineData(RoadStatus.Closed, RoadStatus.Open, true)]      // People must hear that it reopened.
    [InlineData(RoadStatus.Open, RoadStatus.Advisory, false)]
    [InlineData(RoadStatus.Open, RoadStatus.Unknown, true)]     // The status became unreadable: don't stay silent.
    public void Applies_the_level(RoadStatus from, RoadStatus to, bool expected) =>
        Assert.Equal(expected, ChangeRules.Matches(new Subscription { MinStatus = RoadStatus.Closed }, Update(Pass(from), Pass(to))));

    [Fact]
    public void Wording_changes_while_unknown_are_not_serious() =>
        Assert.False(ChangeRules.Matches(new Subscription { MinStatus = RoadStatus.Closed }, Update(Pass(RoadStatus.Unknown, "Snow"), Pass(RoadStatus.Unknown, "Ice"))));

    [Fact]
    public void Status_only_skips_weather()
    {
        var s = new Subscription { Detail = ChangeDetail.StatusOnly };
        Assert.False(ChangeRules.Matches(s, Update(Pass(RoadStatus.Open), Pass(RoadStatus.Open, weather: "Snow"))));
        Assert.True(ChangeRules.Matches(s, Update(Pass(RoadStatus.Open), Pass(RoadStatus.Closed))));
        Assert.True(ChangeRules.Matches(s, new(ChangeType.Added, null, Pass(RoadStatus.Open))));
    }

    [Theory]
    [InlineData("i 90", true)]
    [InlineData("I90", true)]
    [InlineData("I-9", false)]
    public void Matches_roads_however_they_are_typed(string road, bool expected) =>
        Assert.Equal(expected, ChangeRules.Matches(new Subscription { Road = road }, new(ChangeType.Added, null, Pass(RoadStatus.Open))));

    [Fact]
    public void Renders_a_change_and_its_superseded_form()
    {
        var m = MessageRenderer.Change(Update(Pass(RoadStatus.Open), Pass(RoadStatus.Closed)), "WSDOT", DateTimeOffset.UnixEpoch, 77);
        Assert.Equal(("<@&77>", 77UL), (m.Text, m.PingRoleId));
        Assert.Contains("**Status:** Open → **Closed**", m.Embeds[0].Description);
        Assert.DoesNotContain(m.Embeds[0].Fields, f => f.Name == "Status");

        var old = MessageRenderer.Superseded(m, 1, 2, 3);
        Assert.StartsWith("**Superseded** by [a newer update](https://discord.com/channels/1/2/3)", old.Embeds[0].Description);
        Assert.Contains("Open → **Closed**", old.Embeds[0].Description);
    }

    [Theory]
    [InlineData("pass", true)]
    [InlineData("Bad Name", false)]
    [InlineData("", false)]
    public void Checks_command_names(string name, bool valid) => Assert.Equal(valid, Definitions.CommandProblem(new(name, "Does a thing")) is null);

    [Fact]
    public void Reports_all_configuration_problems_at_once()
    {
        var e = Assert.Throws<InvalidOperationException>(() => AppOptions.FromConfiguration(k => k switch { "PLUGIN_UPLOAD_PASSWORD" => "short", "OWNER_IDS" => "1, bob", _ => null }));
        foreach (var part in new[] { "DISCORD_TOKEN", "DISCORD_CLIENT_ID", "MYSQL_PASSWORD", "12 characters", "'bob'" }) Assert.Contains(part, e.Message);
    }

    const string Manifest = """{"id":"x","name":"X","version":"1","assembly":"x.dll","sdk":"1.0"}""";

    [Theory]
    [InlineData("../evil.dll", "unsafe path")]
    [InlineData("/etc/evil", "unsafe path")]
    [InlineData("..\\evil.dll", "unsafe path")]
    public async Task Refuses_paths_outside_the_folder(string name, string error) => await Refused(error, ("plugin.json", Manifest), ("x.dll", ""), (name, "x"));

    [Fact] public async Task Refuses_a_missing_manifest() => await Refused("plugin.json is missing", ("x.dll", ""));
    [Fact] public async Task Refuses_a_newer_sdk() => await Refused("built for SDK 1.9", ("plugin.json", Manifest.Replace("1.0", "1.9")), ("x.dll", ""));
    [Fact] public async Task Refuses_an_assembly_elsewhere() => await Refused("name the plugin's .dll", ("plugin.json", Manifest.Replace("x.dll", "../x.dll")), ("x.dll", ""));
    [Fact] public async Task Refuses_a_zip_bomb() => await Refused("more than 100 MB", ("plugin.json", Manifest), ("x.dll", new string('0', 101 * 1024 * 1024)));

    [Fact]
    public async Task Refuses_something_that_is_not_a_zip()
    {
        var folder = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("n"));
        var e = await Assert.ThrowsAsync<UserErrorException>(() => PluginPackage.UnpackAsync(new MemoryStream([1, 2, 3]), folder, TestContext.Current.CancellationToken));
        Assert.Contains("valid zip", e.Message);
    }

    static async Task Refused(string error, params (string Name, string Body)[] files)
    {
        var zip = new MemoryStream();
        using (var a = new ZipArchive(zip, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var (name, body) in files)
            {
                using var w = new StreamWriter(a.CreateEntry(name).Open());
                w.Write(body);
            }
        zip.Position = 0;
        var folder = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("n"));
        var e = await Assert.ThrowsAsync<UserErrorException>(() => PluginPackage.UnpackAsync(zip, folder, TestContext.Current.CancellationToken));
        Assert.Contains(error, e.Message);
        Assert.False(Directory.Exists(folder));
    }
}
