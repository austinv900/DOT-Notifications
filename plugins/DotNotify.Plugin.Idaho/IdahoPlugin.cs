using DotNotify.Sdk;

namespace DotNotify.Plugin.Idaho;

public sealed class IdahoPlugin : IPlugin
{
    public const string ApiKey = "api_key";

    public PluginInfo Info { get; } = new("idaho", "Idaho (ITD)", "1.0.0");

    public void Configure(IPluginBuilder builder) => builder
        .AddSetting(new(ApiKey, "Idaho 511 API key",
            "Optional. Uses Idaho 511's documented developer API. Free from 511.idaho.gov/developers/doc. Without a key, the public 511 lists are used.",
            Secret: true))
        .AddDataSource<IdahoPasses>()
        .AddDataSource<IdahoAlerts>();
}
