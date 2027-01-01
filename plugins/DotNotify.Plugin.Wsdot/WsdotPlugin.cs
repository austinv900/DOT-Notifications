using DotNotify.Sdk;

namespace DotNotify.Plugin.Wsdot;

public sealed class WsdotPlugin : IPlugin
{
    public const string AccessCode = "access_code";

    public PluginInfo Info { get; } = new("wsdot", "Washington (WSDOT)", "1.0.0");

    public void Configure(IPluginBuilder builder) => builder
        .AddSetting(new(AccessCode, "WSDOT access code", "Optional. Adds temperature and update times to passes. Free from wsdot.wa.gov/traffic/api.", Secret: true))
        .AddDataSource<WsdotPasses>()
        .AddDataSource<WsdotAlerts>();
}
