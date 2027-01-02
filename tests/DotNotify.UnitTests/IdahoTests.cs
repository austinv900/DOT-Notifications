using System.Net;
using DotNotify.Plugin.Idaho;
using DotNotify.Sdk;
using Microsoft.Extensions.Logging.Abstractions;

namespace DotNotify.UnitTests;

/// <summary>The fixtures are real Idaho 511 responses saved on 2027-01-02.</summary>
public class IdahoTests
{
    static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));
    static RoadReport Pass(IEnumerable<RoadReport> all, string name) => all.Single(p => p.Name.Contains(name));

    static HttpClient Idaho(Func<HttpRequestMessage, HttpResponseMessage?>? other = null) => new(new Handler(request =>
    {
        if (other?.Invoke(request) is { } custom) return custom;
        var path = request.RequestUri!.AbsolutePath;
        if (path.Contains("/map/mapIcons/MountainPasses")) return Json(Fixture("idaho-pass-icons.json"));
        if (path.Contains("/List/GetData/mountainpasses", StringComparison.OrdinalIgnoreCase)) return Json(Fixture("idaho-passes.json"));
        if (path.Contains("/List/GetData/WinterRoads")) return Json(Fixture("idaho-winterroads.json"));
        if (path.Contains("/List/GetData/WeatherStations")) return Json(Fixture("idaho-weather.json"));
        if (path.Contains("/List/GetData/Event")) return Json(Fixture("idaho-events.json"));
        if (path.Contains("/List/GetData/Incidents")) return Json(Fixture("idaho-incidents.json"));
        return new HttpResponseMessage(HttpStatusCode.NotFound);
    }));
    static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body) };

    static Task<IReadOnlyList<RoadReport>> Passes(HttpClient http, string? key = null) =>
        new IdahoPasses(http, new Context(key), NullLogger<IdahoPasses>.Instance).FetchAsync(TestContext.Current.CancellationToken);

    [Fact]
    public async Task Reads_every_pass()
    {
        var passes = await Passes(Idaho());
        Assert.Equal(32, passes.Count);
        Assert.Equal(32, passes.Select(p => p.Id).Distinct().Count());

        var lookout = Pass(passes, "Lookout");
        Assert.Equal(("109", "I-90", 4725, RoadStatus.Advisory), (lookout.Id, lookout.Road, lookout.ElevationFeet, lookout.Status));
        Assert.Equal("Icy Patches", lookout.RoadCondition);
        Assert.Equal(28.9, lookout.TemperatureF);
        Assert.InRange(lookout.Latitude!.Value, 47.4, 47.5);

        Assert.Equal(RoadStatus.TractionAdvised, Pass(passes, "Lolo").Status);
        Assert.Equal(25.2, Pass(passes, "Lolo").TemperatureF);
        Assert.Equal(RoadStatus.Advisory, Pass(passes, "Fourth of July").Status);
        Assert.Equal(RoadStatus.Unknown, Pass(passes, "White Bird").Status);
        Assert.Equal(RoadStatus.TractionAdvised, Pass(passes, "Galena").Status);
    }

    [Theory]
    [InlineData("Dry", RoadStatus.Open)]
    [InlineData("Wet", RoadStatus.Advisory)]
    [InlineData("Icy Patches", RoadStatus.Advisory)]
    [InlineData("Slush", RoadStatus.TractionAdvised)]
    [InlineData("Snow Covered", RoadStatus.TractionAdvised)]
    [InlineData("No Report", RoadStatus.Unknown)]
    [InlineData("See the website", RoadStatus.Unknown)]
    [InlineData("", RoadStatus.Unknown)]
    public void Reads_condition_text(string text, RoadStatus expected) => Assert.Equal(expected, StatusReader.FromCondition(text));

    [Fact]
    public async Task Reads_alerts_and_skips_future_work()
    {
        var alerts = await new IdahoAlerts(Idaho(), new Context(null), NullLogger<IdahoAlerts>.Instance).FetchAsync(TestContext.Current.CancellationToken);
        Assert.DoesNotContain(alerts, a => a.Name.Contains("Future", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(alerts, a => a.Status == RoadStatus.Closed);
        Assert.DoesNotContain(alerts, a => a.Details!.Contains("<div") || a.Details.Contains("cellSpacer"));
        Assert.Equal(alerts.Count, alerts.Select(a => a.Id).Distinct().Count());
    }

    [Fact]
    public async Task One_failed_alert_list_fails_the_fetch()
    {
        var http = Idaho(r => r.RequestUri!.AbsolutePath.Contains("Incidents") ? new HttpResponseMessage(HttpStatusCode.BadGateway) : null);
        await Assert.ThrowsAsync<HttpRequestException>(() =>
            new IdahoAlerts(http, new Context(null), NullLogger<IdahoAlerts>.Instance).FetchAsync(TestContext.Current.CancellationToken));
    }

    const string ApiPasses = """[{"Id":109,"Latitude":47.45,"Longitude":-115.7,"Name":"Lookout Pass","Roadway":"I-90","MaxElevation":"4725"}]""";
    const string ApiRoads = """[{"Id":1,"LocationDescription":"Wallace/Montana Line (Lookout Pass) from MP 62 to MP 74","Overall Status":"Icy Patches","Weather Conditions":"Cloudy","RoadwayName":"I-90","LastUpdated":1798848000}]""";
    const string ApiWeather = """[{"Id":639,"Name":"D1 - Lookout Pass","AirTemperature":"28.9","LastUpdated":1798848000}]""";

    [Fact]
    public async Task Uses_the_api_when_there_is_a_key()
    {
        var http = Idaho(r => r.RequestUri!.AbsolutePath switch
        {
            "/api/v2/get/mountainpasses" => Json(ApiPasses),
            "/api/v3/get/winterroads" => Json(ApiRoads),
            "/api/v2/get/weatherstations" => Json(ApiWeather),
            _ => null,
        });
        var pass = Assert.Single(await Passes(http, "abc"));
        Assert.Equal((28.9, RoadStatus.Advisory, "109"), (pass.TemperatureF, pass.Status, pass.Id));
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1798848000), pass.UpdatedAt);
    }

    [Fact]
    public async Task Falls_back_when_the_key_is_refused() =>
        Assert.Equal(32, (await Passes(Idaho(r => r.RequestUri!.Query.Contains("key=") ? new HttpResponseMessage(HttpStatusCode.BadRequest) : null), "bad")).Count);

    [Fact]
    public async Task Missing_key_still_reads_public_lists() => Assert.Equal(32, (await Passes(Idaho())).Count);

    sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => Task.FromResult(answer(request));
    }
    sealed class Context(string? key) : IPluginContext
    {
        public string? GetSetting(string name) => key;
        public string DataDirectory => "";
    }
}
