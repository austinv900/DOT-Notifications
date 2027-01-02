using System.Net;
using DotNotify.Plugin.Oregon;
using DotNotify.Sdk;
using Microsoft.Extensions.Logging.Abstractions;

namespace DotNotify.UnitTests;

/// <summary>The fixtures are real TripCheck map feeds saved on 2027-01-02.</summary>
public class OregonTests
{
    static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));
    static RoadReport Pass(IEnumerable<RoadReport> all, string name) => all.Single(p => p.Name.Contains(name));

    static HttpClient Oregon(Func<Uri, HttpResponseMessage?>? other = null) => new(new Handler(uri => other?.Invoke(uri) ?? uri.AbsolutePath switch
    {
        var p when p.EndsWith("/RW.js", StringComparison.OrdinalIgnoreCase) => Json(Fixture("oregon-rw.json")),
        var p when p.EndsWith("/INCD.js", StringComparison.OrdinalIgnoreCase) => Json(Fixture("oregon-incidents.json")),
        var p when p.EndsWith("/EVENT.js", StringComparison.OrdinalIgnoreCase) => Json(Fixture("oregon-events.json")),
        _ => new HttpResponseMessage(HttpStatusCode.NotFound),
    }));
    static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body) };

    static Task<IReadOnlyList<RoadReport>> Passes(HttpClient http, string? key = null) =>
        new OregonPasses(http, new Context(key), NullLogger<OregonPasses>.Instance).FetchAsync(TestContext.Current.CancellationToken);

    [Fact]
    public async Task Reads_named_passes()
    {
        var passes = await Passes(Oregon());
        Assert.Equal(["santiam", "willamette", "siskiyou", "cabbage-hill", "mt-hood", "diamond-lake", "sexton"], passes.Select(p => p.Id));

        var santiam = Pass(passes, "Santiam");
        Assert.Equal(("US 20", 4817, RoadStatus.TractionAdvised), (santiam.Road, santiam.ElevationFeet, santiam.Status));
        Assert.Contains("SANTIAM PASS SMT", santiam.RoadCondition);
        Assert.Equal(26, santiam.TemperatureF);

        Assert.Equal(RoadStatus.ChainsRequired, Pass(passes, "Mt Hood").Status);
        Assert.Equal(RoadStatus.ChainsRequired, Pass(passes, "Diamond Lake").Status);
        Assert.Equal(RoadStatus.TractionAdvised, Pass(passes, "Siskiyou").Status);
        Assert.Equal(RoadStatus.TractionAdvised, Pass(passes, "Cabbage").Status);
        Assert.InRange(santiam.Latitude!.Value, 44.3, 44.5);
    }

    [Theory]
    [InlineData("Bare Pavement", "<No Restriction>", 0, RoadStatus.Open)]
    [InlineData("Spots of Ice", "Carry Chains or Traction Tires", 1, RoadStatus.TractionAdvised)]
    [InlineData("Packed Snow", "Chains Required. Traction tires allowed in place of chains on vehicles under 10,000 GVW and not towing.", 3, RoadStatus.ChainsRequired)]
    [InlineData("No Report", "", 0, RoadStatus.Unknown)]
    [InlineData("See the website", "", null, RoadStatus.Unknown)]
    public void Reads_report_status(string pavement, string chains, int? code, RoadStatus expected) =>
        Assert.Equal(expected, StatusReader.FromReport(pavement, chains, code));

    [Fact]
    public async Task Reads_incidents_closures_and_construction()
    {
        var alerts = await new OregonAlerts(Oregon(), new Context(null), NullLogger<OregonAlerts>.Instance).FetchAsync(TestContext.Current.CancellationToken);
        Assert.Equal(alerts.Count, alerts.Select(a => a.Id).Distinct().Count());
        Assert.Contains(alerts, a => a is { Id: "829516", Status: RoadStatus.Closed });
        Assert.Contains(alerts, a => a is { Id: "776079", Status: RoadStatus.Closed });
        Assert.Contains(alerts, a => a is { Id: "839863", Status: RoadStatus.ChainsRequired });
        Assert.Contains(alerts, a => a.Id == "831542" && a.Status == RoadStatus.Advisory); // Rest area closed, highway open.
        Assert.Contains(alerts, a => a.Id == "690736" && a.Status == RoadStatus.Advisory);
        Assert.DoesNotContain(alerts, a => a.Details!.Contains("<!--"));
    }

    [Fact]
    public async Task One_failed_alert_feed_fails_the_fetch()
    {
        var http = Oregon(u => u.AbsolutePath.EndsWith("/EVENT.js", StringComparison.OrdinalIgnoreCase) ? new HttpResponseMessage(HttpStatusCode.BadGateway) : null);
        await Assert.ThrowsAsync<HttpRequestException>(() =>
            new OregonAlerts(http, new Context(null), NullLogger<OregonAlerts>.Instance).FetchAsync(TestContext.Current.CancellationToken));
    }

    const string ApiReports = """
        {"road-weather-reports":{"road-weather-report":[
          {"station-id":140,"location":{"location-name":"SANTIAM PASS SMT","route-id":"US20","start-location":{"start-lat":44.42,"start-long":-121.85}},
           "air-temperature":26,"entry-time":"2027-01-01T15:20:24-08:00","comments":"Carry Chains or Traction Tires"}
        ]}}
        """;

    [Fact]
    public async Task Uses_the_api_when_there_is_a_key()
    {
        var http = Oregon(u => u.AbsolutePath.Contains("/tripcheck/RW/Reports") ? Json(ApiReports) : null);
        var passes = await Passes(http, "abc");
        var santiam = Pass(passes, "Santiam");
        Assert.Equal(RoadStatus.TractionAdvised, santiam.Status);
        Assert.Equal(7, passes.Count);
        Assert.Equal(RoadStatus.Unknown, Pass(passes, "Siskiyou").Status);
    }

    [Fact]
    public async Task Falls_back_when_the_key_is_refused() =>
        Assert.Equal(7, (await Passes(Oregon(u => u.Host.Contains("api.odot") ? new HttpResponseMessage(HttpStatusCode.Unauthorized) : null), "bad")).Count);

    [Fact]
    public async Task Missing_key_still_reads_public_feeds() => Assert.Equal(7, (await Passes(Oregon())).Count);

    sealed class Handler(Func<Uri, HttpResponseMessage> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => Task.FromResult(answer(request.RequestUri!));
    }
    sealed class Context(string? key) : IPluginContext
    {
        public string? GetSetting(string name) => key;
        public string DataDirectory => "";
    }
}
