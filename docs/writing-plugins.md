# Writing plugins

A plugin is a .NET 11 class library with one public class that implements `IPlugin`. It can add data sources, slash commands, background work, handlers for road changes, and settings. [`examples/SamplePlugin`](../examples/SamplePlugin) has one of each, so copying it is the quickest start.

## Add a state

Implement `IRoadDataSource` and map the DOT's data to `RoadReport`. The bot does the rest: checking on schedule, finding changes, posting, `/pass`, `/roads` and the dashboard.

```csharp
public sealed class MyPlugin : IPlugin
{
    public PluginInfo Info { get; } = new("oregon", "Oregon (ODOT)", "1.0.0");

    public void Configure(IPluginBuilder builder) => builder
        .AddSetting(new("api_key", "TripCheck key", Secret: true))
        .AddDataSource<TripCheck>();
}

public sealed class TripCheck(HttpClient http, IPluginContext context) : IRoadDataSource
{
    public DataSourceInfo Info { get; } = new("odot-incidents", "ODOT incidents", "OR");

    public async Task<IReadOnlyList<RoadReport>> FetchAsync(CancellationToken ct)
    {
        var key = context.GetSetting("api_key") ?? throw new InvalidOperationException("Enter the TripCheck key in the plugin's settings.");
        // Call the DOT and return one RoadReport for each pass, road or alert.
    }
}
```

Rules that keep notifications right:

- **Keep IDs the same between fetches.** A new ID looks like a new alert, and the old one looks cleared.
- **Throw if any part fails.** The bot then keeps the last data and marks it as possibly out of date. If you return only part of the list, the missing alerts look cleared.
- **Use `RoadStatus.Unknown` for anything you can't interpret.** Never guess `Open`.
- **Leave `UpdatedAt` null** if the DOT doesn't say when it updated the data.
- Use `ReportKind.Alert` for things that end. Only alerts are announced as cleared when they disappear, after two fetches without them.
- Changes to temperature, `UpdatedAt` and `Extra` don't send messages.

Separate feeds that can fail on their own should be separate data sources.

## Add a command

Implement `IBotCommand`. The definition lists the options, or subcommands, and who may use it. Plugins use the SDK's own types, not a Discord library. Set `Permission = CommandPermission.ManageServer` to have the bot check that permission before your code runs.

## Other features

| Use | For |
|---|---|
| `AddChangeHandler<T>()` | Reacting to every change from any source |
| `AddBackgroundTask<T>()` | Work that runs while the plugin is on. It must stop when its token is cancelled |
| `builder.Services` | Your own services |
| `IRoadDataStore` | Reading current data from all sources |
| `IBotMessenger` | Posting and editing messages |
| `IPluginContext` | Settings and a folder for your files |

## Project file

Copy `SamplePlugin.csproj`. Two settings matter: `EnableDynamicLoading`, and a reference to the SDK that is **not** copied to the output, because the bot supplies it. Your own NuGet packages are included and stay separate from other plugins.

## plugin.json

```json
{
  "id": "oregon",
  "name": "Oregon (ODOT)",
  "version": "1.0.0",
  "description": "Incidents from TripCheck.",
  "author": "You",
  "assembly": "OregonPlugin.dll",
  "sdk": "1.0"
}
```

The `id` must match `PluginInfo.Id`. The dashboard shows the name and version from this file.

## Package and install

```bash
dotnet publish examples/SamplePlugin -c Release -o artifacts/sample
cd artifacts/sample && zip -r ../sample.zip .
```

On the dashboard, open **Plugins**, enter the plugin password, choose the zip and check its details. Nothing runs until you press **Start**. Uploading a newer version works the same way, and if it doesn't start, the old version is kept.

If the bot says that old code is still in memory, something outside the plugin still holds on to it, such as a static event or a thread that didn't stop. It does no harm besides using memory until the next restart.
