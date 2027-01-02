using DotNotify.Sdk;

namespace DotNotify.Plugin.Oregon;

public sealed class OregonPlugin : IPlugin
{
    public const string ApiKey = "api_key";

    public PluginInfo Info { get; } = new("oregon", "Oregon (ODOT)", "1.0.0");

    public void Configure(IPluginBuilder builder) => builder
        .AddSetting(new(ApiKey, "TripCheck subscription key",
            "Optional. Uses the TripCheck Data API with the Ocp-Apim-Subscription-Key header. Free from apiportal.odot.state.or.us. Without a key, TripCheck's public map feeds are used.",
            Secret: true))
        .AddDataSource<OregonPasses>()
        .AddDataSource<OregonAlerts>();
}
