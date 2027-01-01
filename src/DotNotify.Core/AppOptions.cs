using MySqlConnector;

namespace DotNotify.Core;

/// <summary>Everything read from the environment. <see cref="FromConfiguration"/> reports all problems at once.</summary>
public sealed record AppOptions
{
    public required string DiscordToken { get; init; }
    public required string DiscordClientId { get; init; }
    public required string DiscordClientSecret { get; init; }
    public required string ConnectionString { get; init; }
    public required Uri PublicUrl { get; init; }
    public IReadOnlySet<ulong> OwnerIds { get; init; } = new HashSet<ulong>();
    public string? PluginUploadPassword { get; init; }
    public string DataDirectory { get; init; } = "/data";
    public string BuiltInPluginDirectory { get; init; } = Path.Combine(AppContext.BaseDirectory, "plugins");

    public static AppOptions FromConfiguration(Func<string, string?> read)
    {
        var problems = new List<string>();
        string? Value(string key) => read(key) is { } v && !string.IsNullOrWhiteSpace(v) ? v.Trim() : null;
        string Need(string key)
        {
            if (Value(key) is { } v) return v;
            problems.Add($"{key} is not set.");
            return "";
        }

        var token = Need("DISCORD_TOKEN");
        var clientId = Need("DISCORD_CLIENT_ID");
        if (clientId.Length > 0 && !ulong.TryParse(clientId, out _)) problems.Add("DISCORD_CLIENT_ID must be a number.");
        var secret = Need("DISCORD_CLIENT_SECRET");

        var owners = new HashSet<ulong>();
        foreach (var part in (Value("OWNER_IDS") ?? "").Split([',', ' '], StringSplitOptions.RemoveEmptyEntries))
            if (ulong.TryParse(part, out var id)) owners.Add(id);
            else problems.Add($"OWNER_IDS contains '{part}', which is not a Discord user ID.");

        var upload = Value("PLUGIN_UPLOAD_PASSWORD");
        if (upload is { Length: < 12 }) problems.Add("PLUGIN_UPLOAD_PASSWORD must have at least 12 characters, or be empty to turn plugin changes off.");

        if (!Uri.TryCreate(Value("PUBLIC_URL") ?? "http://localhost:8080", UriKind.Absolute, out var url) || url.Scheme is not ("http" or "https"))
            problems.Add("PUBLIC_URL must be a full address such as https://roads.example.com.");

        var port = 3306u;
        if (Value("MYSQL_PORT") is { } p && !uint.TryParse(p, out port)) problems.Add("MYSQL_PORT must be a number.");
        var db = new MySqlConnectionStringBuilder
        {
            Server = Value("MYSQL_HOST") ?? "mysql",
            Port = port,
            Database = Value("MYSQL_DATABASE") ?? "dotnotify",
            UserID = Value("MYSQL_USER") ?? "dotnotify",
            Password = Need("MYSQL_PASSWORD"),
        };

        if (problems.Count > 0)
            throw new InvalidOperationException("Configuration problems:\n - " + string.Join("\n - ", problems));

        var options = new AppOptions
        {
            DiscordToken = token, DiscordClientId = clientId, DiscordClientSecret = secret,
            ConnectionString = db.ConnectionString, PublicUrl = url!, OwnerIds = owners, PluginUploadPassword = upload,
        };
        if (Value("DATA_DIR") is { } data) options = options with { DataDirectory = data };
        if (Value("BUILTIN_PLUGIN_DIR") is { } builtIn) options = options with { BuiltInPluginDirectory = builtIn };
        return options;
    }
}

/// <summary>A problem whose message is safe and useful to show to the person who caused it.</summary>
public sealed class UserErrorException(string message) : Exception(message);
