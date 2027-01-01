using System.Net;
using System.Text.Json;
using DotNotify.Plugin.Wsdot;
using DotNotify.Sdk;
using Microsoft.Extensions.Logging.Abstractions;

namespace DotNotify.UnitTests;

/// <summary>The fixtures are real WSDOT responses saved on 2027-01-01.</summary>
public class WsdotTests
{
    static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));
    static RoadReport Pass(IEnumerable<RoadReport> all, string name) => all.Single(p => p.Name.Contains(name));

    static HttpClient Wsdot(Func<Uri, HttpResponseMessage?>? other = null) => new(new Handler(uri => other?.Invoke(uri) ?? uri.AbsolutePath switch
    {
        var p when p.Contains("MtPassReports") => Json(Fixture("wsdot-passes.json")),
        var p when p.Contains("RoadAlerts/FeatureServer/0") => Json(Fixture("wsdot-alerts-points.json")),
        var p when p.Contains("RoadAlerts/FeatureServer/1") => Json(Fixture("wsdot-alerts-lines.json")),
        var p when p.Contains("RoadAlerts/FeatureServer/2") => Json(Fixture("wsdot-alerts-closures.json")),
        _ => new HttpResponseMessage(HttpStatusCode.NotFound),
    }));
    static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body) };

    static Task<IReadOnlyList<RoadReport>> Passes(HttpClient http, string? code = null) =>
        new WsdotPasses(http, new Context(code), NullLogger<WsdotPasses>.Instance).FetchAsync(TestContext.Current.CancellationToken);

    [Fact]
    public async Task Reads_every_pass()
    {
        var passes = await Passes(Wsdot());
        Assert.Equal(16, passes.Count);
        Assert.Equal(16, passes.Select(p => p.Id).Distinct().Count());

        var blewett = Pass(passes, "Blewett");
        Assert.Equal(("1", "US 97", 4102, RoadStatus.Open), (blewett.Id, blewett.Road, blewett.ElevationFeet, blewett.Status));
        Assert.Equal("Bare and wet, slush in places.", blewett.RoadCondition);
        Assert.InRange(blewett.Latitude!.Value, 47.3, 47.4);
        Assert.InRange(blewett.Longitude!.Value, -120.6, -120.5);
        Assert.Equal("White Pass US 12", Pass(passes, "White Pass").Name);
        Assert.Equal("SR 18", Pass(passes, "Tiger").Road);
    }

    [Theory]
    [InlineData("North Cascade", RoadStatus.Closed)] // No restriction text at all; only the road text says it is closed.
    [InlineData("Chinook", RoadStatus.Closed)]
    [InlineData("Sherman", RoadStatus.TractionAdvised)]
    [InlineData("Loup Loup", RoadStatus.Unknown)]   // "Compact snow and ice" and no restrictions given: not known to be open.
    public async Task Reads_status(string pass, RoadStatus expected) => Assert.Equal(expected, Pass(await Passes(Wsdot()), pass).Status);

    [Theory]
    [InlineData("No restrictions", RoadStatus.Open)]
    [InlineData("Traction Tires Advised, Oversize Vehicles Prohibited.", RoadStatus.TractionAdvised)]
    [InlineData("Traction Tires Required, Oversize Vehicles Prohibited.", RoadStatus.TractionRequired)]
    [InlineData("Chains Required on all vehicles except all wheel drive.", RoadStatus.ChainsRequired)]
    [InlineData("Traction Tires Required. Chains required on vehicles over 10,000 GVW.", RoadStatus.ChainsRequired)]
    [InlineData("Oversize Vehicles Prohibited.", RoadStatus.Advisory)]
    [InlineData("Closed for the season", RoadStatus.Closed)]
    [InlineData("Pass Closed", RoadStatus.Closed)]
    [InlineData("Closed to oversize vehicles", RoadStatus.Advisory)]
    [InlineData("Chains no longer required", RoadStatus.Unknown)]
    [InlineData("See the website", RoadStatus.Unknown)]
    [InlineData("No restrictions except for trucks", RoadStatus.Unknown)]
    [InlineData("", RoadStatus.Unknown)]
    public void Reads_restriction_text(string text, RoadStatus expected) => Assert.Equal(expected, StatusReader.FromRestriction(text));

    [Fact]
    public void One_unreadable_direction_means_the_pass_is_not_known_to_be_open()
    {
        TravelRestriction[] r = [new("East", "No restrictions", RoadStatus.Open), new("West", "???", RoadStatus.Unknown)];
        Assert.Equal(RoadStatus.Unknown, StatusReader.Overall(r, null, advisory: false));
    }

    [Fact]
    public async Task Combines_alert_layers()
    {
        var alerts = await new WsdotAlerts(Wsdot()).FetchAsync(TestContext.Current.CancellationToken);
        Assert.Equal(alerts.Count, alerts.Select(a => a.Id).Distinct().Count());
        Assert.Contains(alerts, a => a is { Id: "728151", Status: RoadStatus.Closed, Name: "SR 20: Pass Closure" });

        // An overpass is closed, not I-90 itself. The headline has HTML in it.
        var overpass = alerts.Single(a => a.Id == "687259");
        Assert.Equal(RoadStatus.Advisory, overpass.Status);
        Assert.EndsWith("SR 281 Spur.\nContact: North Central Region communications 509-667-2815", overpass.Details);
        Assert.DoesNotContain(alerts, a => a.Details!.Contains("<br") || a.Details.Contains("href"));
    }

    [Fact]
    public async Task One_failed_alert_layer_fails_the_fetch()
    {
        var http = Wsdot(u => u.AbsolutePath.Contains("FeatureServer/2") ? Json("""{"error":{"code":500,"message":"Service down"}}""") : null);
        var e = await Assert.ThrowsAsync<HttpRequestException>(() => new WsdotAlerts(http).FetchAsync(TestContext.Current.CancellationToken));
        Assert.Contains("Service down", e.Message);
    }

    // Built from WSDOT's field documentation; the API needs a key, so this isn't a saved response.
    const string Api = """
        [{"MountainPassId":11,"MountainPassName":"Snoqualmie Pass I-90","Latitude":47.4,"Longitude":-121.4,"DateUpdated":"/Date(1798848000000-0800)/",
          "TemperatureInFahrenheit":28,"ElevationInFeet":3022,"WeatherCondition":"Snowing","RoadCondition":"Snow","TravelAdvisoryActive":true,
          "RestrictionOne":{"TravelDirection":"Eastbound","RestrictionText":"No restrictions"},"RestrictionTwo":{"TravelDirection":"Westbound","RestrictionText":"No restrictions"}}]
        """;

    [Fact]
    public async Task Uses_the_api_when_there_is_a_code()
    {
        var pass = Assert.Single(await Passes(Wsdot(u => u.Query == "?AccessCode=abc" ? Json(Api) : null), "abc"));
        Assert.Equal((28, RoadStatus.Advisory), (pass.TemperatureF, pass.Status));
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(1798848000000), pass.UpdatedAt);
        Assert.Equal(pass.Id, Pass(await Passes(Wsdot()), "Snoqualmie").Id);
    }

    [Fact]
    public async Task Falls_back_when_the_code_is_refused() =>
        Assert.Equal(16, (await Passes(Wsdot(u => u.Query.Contains("AccessCode") ? new HttpResponseMessage(HttpStatusCode.Unauthorized) : null), "bad")).Count);

    sealed class Handler(Func<Uri, HttpResponseMessage> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => Task.FromResult(answer(request.RequestUri!));
    }
    sealed class Context(string? code) : IPluginContext
    {
        public string? GetSetting(string key) => code;
        public string DataDirectory => "";
    }
}
