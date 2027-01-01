using System.Text.RegularExpressions;
using DotNotify.Sdk;

namespace DotNotify.Core.Commands;

/// <summary>Checks plugin definitions against Discord's rules, so one bad command can't block the whole list.</summary>
public static partial class Definitions
{
    public static readonly IReadOnlySet<string> BuiltInCommands = new HashSet<string> { "pass", "roads", "refresh", "notify" };

    public static string? SourceProblem(DataSourceInfo s) =>
        !SourceId().IsMatch(s.Id) ? $"The data source ID '{s.Id}' must be lowercase letters, digits and dashes, at most 32 characters."
        : s.Name is not { Length: > 0 and <= 60 } ? $"The data source '{s.Id}' needs a name of at most 60 characters." : null;

    public static string? CommandProblem(CommandDefinition c)
    {
        if (!Name().IsMatch(c.Name)) return $"The command name '{c.Name}' must be lowercase letters, digits, dashes or underscores, at most 32 characters.";
        if (!Described(c.Description)) return $"/{c.Name} needs a description of at most 100 characters.";
        if (c.Options.Count > 0 && c.Subcommands.Count > 0) return $"/{c.Name} can have options or subcommands, not both.";
        if (c.Subcommands.Count > 25) return $"/{c.Name} has more than 25 subcommands.";
        foreach (var s in c.Subcommands)
            if (!Name().IsMatch(s.Name) || !Described(s.Description)) return $"The subcommand '{c.Name} {s.Name}' has an invalid name or description.";
        return new[] { c.Options }.Concat(c.Subcommands.Select(s => s.Options)).Select(o => OptionsProblem(c.Name, o)).FirstOrDefault(p => p is not null);
    }

    static string? OptionsProblem(string command, IReadOnlyList<CommandOption> options)
    {
        if (options.Count > 25) return $"/{command} has more than 25 options.";
        if (options.Select(o => o.Name).Distinct().Count() != options.Count) return $"/{command} uses an option name twice.";
        foreach (var o in options)
        {
            if (!Name().IsMatch(o.Name) || !Described(o.Description)) return $"The option '{o.Name}' of /{command} has an invalid name or description.";
            if (o.Choices.Count > 25 || o.Choices.Any(x => x.Name.Length is 0 or > 100 || x.Value.Length is 0 or > 100)) return $"The option '{o.Name}' of /{command} has too many or too long choices.";
            if (o.Type != CommandOptionType.String && (o.Autocomplete || o.Choices.Count > 0)) return $"The option '{o.Name}' of /{command} must be a string to have suggestions.";
        }
        return null;
    }

    static bool Described(string? s) => s is { Length: > 0 and <= 100 };
    [GeneratedRegex("^[a-z0-9_-]{1,32}$")] private static partial Regex Name();
    [GeneratedRegex("^[a-z0-9][a-z0-9-]{0,31}$")] private static partial Regex SourceId();
}
