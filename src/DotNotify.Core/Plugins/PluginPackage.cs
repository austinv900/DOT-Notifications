using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using DotNotify.Sdk;

namespace DotNotify.Core.Plugins;

/// <summary>plugin.json at the root of a plugin folder or zip.</summary>
public sealed partial record PluginManifest(string Id, string Name, string Version, string Assembly, string Sdk)
{
    public string Description { get; init; } = "";
    public string Author { get; init; } = "";

    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    public static PluginManifest Read(string folder)
    {
        var file = Path.Combine(folder, "plugin.json");
        if (!File.Exists(file)) throw new UserErrorException("plugin.json is missing. It must be at the top level of the zip.");
        PluginManifest? m;
        try { m = JsonSerializer.Deserialize<PluginManifest>(File.ReadAllText(file), Json); }
        catch (JsonException e) { throw new UserErrorException($"plugin.json isn't valid: {e.Message}"); }

        if (m is null || !IdPattern().IsMatch(m.Id ?? "")) throw new UserErrorException("plugin.json needs an id of lowercase letters, digits and dashes, at most 64 characters.");
        if (m.Name is not { Length: > 0 and <= 100 }) throw new UserErrorException("plugin.json needs a name of at most 100 characters.");
        if (m.Version is not { Length: > 0 and <= 50 }) throw new UserErrorException("plugin.json needs a version of at most 50 characters.");
        if (string.IsNullOrEmpty(m.Assembly) || Path.GetFileName(m.Assembly) != m.Assembly || !m.Assembly.EndsWith(".dll", StringComparison.Ordinal) || !File.Exists(Path.Combine(folder, m.Assembly)))
            throw new UserErrorException("plugin.json must name the plugin's .dll, and that file must be next to it.");
        if (!System.Version.TryParse(m.Sdk, out var sdk)) throw new UserErrorException("plugin.json needs the sdk version it was built for, such as \"1.0\".");
        if (sdk.Major != SdkInfo.Version.Major || sdk.Minor > SdkInfo.Version.Minor)
            throw new UserErrorException($"The plugin was built for SDK {sdk}, but this bot has SDK {SdkInfo.Version}.");
        return m;
    }

    [GeneratedRegex("^[a-z0-9][a-z0-9-]{0,63}$")] private static partial Regex IdPattern();
}

public static class PluginPackage
{
    public const long MaxZipBytes = 20 * 1024 * 1024;
    const long MaxUnpackedBytes = 100 * 1024 * 1024;
    const int MaxFiles = 300;

    /// <summary>Unpacks an uploaded zip into a new folder and checks it. Nothing from it is run.</summary>
    public static async Task<(PluginManifest Manifest, string Sha256)> UnpackAsync(Stream zip, string folder, CancellationToken ct)
    {
        using var buffer = new MemoryStream();
        await CopyLimitedAsync(zip, buffer, MaxZipBytes, "The zip is larger than 20 MB.", ct);
        var sha = Convert.ToHexStringLower(SHA256.HashData(buffer.GetBuffer().AsSpan(0, (int)buffer.Length)));
        buffer.Position = 0;

        Directory.CreateDirectory(folder);
        try
        {
            using var archive = new ZipArchive(buffer, ZipArchiveMode.Read);
            if (archive.Entries.Count > MaxFiles) throw new UserErrorException($"The zip holds more than {MaxFiles} files.");
            var root = Path.GetFullPath(folder) + Path.DirectorySeparatorChar;
            var left = MaxUnpackedBytes;
            foreach (var entry in archive.Entries)
            {
                var target = Path.GetFullPath(Path.Combine(root, entry.FullName.Replace('\\', '/')));
                if (!target.StartsWith(root, StringComparison.Ordinal)) throw new UserErrorException($"The zip contains an unsafe path: {entry.FullName}");
                if (entry.FullName.EndsWith('/')) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                await using var from = entry.Open();
                await using var to = new FileStream(target, FileMode.CreateNew);
                // Counts real bytes, because the size a zip declares can be false.
                left -= await CopyLimitedAsync(from, to, left, "The zip unpacks to more than 100 MB.", ct);
            }
            return (PluginManifest.Read(folder), sha);
        }
        catch (Exception e)
        {
            Directory.Delete(folder, recursive: true);
            if (e is InvalidDataException or IOException) throw new UserErrorException("That file isn't a valid zip.");
            throw;
        }
    }

    static async Task<long> CopyLimitedAsync(Stream from, Stream to, long limit, string error, CancellationToken ct)
    {
        var chunk = new byte[81920];
        long total = 0;
        int n;
        while ((n = await from.ReadAsync(chunk, ct)) > 0)
        {
            if ((total += n) > limit) throw new UserErrorException(error);
            await to.WriteAsync(chunk.AsMemory(0, n), ct);
        }
        return total;
    }
}
