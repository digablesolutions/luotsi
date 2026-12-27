using System.Text;
using Luotsi.Cli.Errors;
using Luotsi.Cli.Models;

namespace Luotsi.Cli.Cli.Registry;

internal static class CommandRegistryRenderer
{
    public const string BeginInventoryMarker = "<!-- BEGIN GENERATED: COMMAND_INVENTORY -->";
    public const string EndInventoryMarker = "<!-- END GENERATED: COMMAND_INVENTORY -->";

    public static CommandDiscoveryResult BuildDiscoveryResult(string? familyFilter = null, string? commandFilter = null)
    {
        IEnumerable<CommandDescriptor> query = CommandRegistry.Commands;

        string? normalizedFamily = null;
        if (!string.IsNullOrWhiteSpace(familyFilter))
        {
            normalizedFamily = familyFilter.Trim();
            query = query.Where(command => MatchesFamily(command, normalizedFamily)).ToArray();
            if (!query.Any())
            {
                throw new UsageException($"Unknown command family '{normalizedFamily}'.");
            }
        }

        string? normalizedCommand = null;
        if (!string.IsNullOrWhiteSpace(commandFilter))
        {
            normalizedCommand = commandFilter.Trim();
            query = query.Where(command =>
                string.Equals(command.CanonicalName, normalizedCommand, StringComparison.OrdinalIgnoreCase)
                || command.EffectiveAliases.Any(alias => string.Equals(alias, normalizedCommand, StringComparison.OrdinalIgnoreCase)))
                .ToArray();
            if (!query.Any())
            {
                throw new UsageException($"Unknown command '{normalizedCommand}'.");
            }
        }

        var selected = query.ToArray();
        var entries = selected.Select(static command => command.ToDiscoveryEntry()).ToArray();
        return new CommandDiscoveryResult(
            ResultSchemas.CommandDiscovery,
            CommandRegistry.RegistryVersion,
            entries.Length,
            CommandRegistry.ComputeCoverage(selected),
            entries,
            normalizedFamily,
            normalizedCommand);
    }

    public static string RenderHelpCommandGroups()
    {
        var builder = new StringBuilder();
        var byFamily = CommandRegistry.Commands
            .GroupBy(static command => command.Family, StringComparer.Ordinal)
            .ToDictionary(static group => group.Key, static group => group.ToArray(), StringComparer.Ordinal);

        for (var familyIndex = 0; familyIndex < CommandRegistry.FamilyOrder.Count; familyIndex++)
        {
            var family = CommandRegistry.FamilyOrder[familyIndex];
            if (!byFamily.TryGetValue(family, out var commands))
            {
                continue;
            }

            if (familyIndex > 0)
            {
                builder.Append('\n');
            }

            builder.Append("  ").Append(family).Append('\n');
            foreach (var command in commands)
            {
                if (string.Equals(command.CanonicalName, "help", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                foreach (var usageLine in command.UsageLines)
                {
                    builder.Append("    ").Append(usageLine).Append('\n');
                }
            }
        }

        return builder.ToString().TrimEnd('\n');
    }

    public static string RenderMarkdownInventory()
    {
        var builder = new StringBuilder();
        builder.Append(BeginInventoryMarker).Append('\n');
        builder.Append("| Command | Family | Effect | Targets Device | Output Shape | Aliases & Subcommands |\n");
        builder.Append("|---|---|---|---|---|---|\n");

        foreach (var command in CommandRegistry.Commands)
        {
            var relatedPaths = new List<string>();
            foreach (var alias in command.EffectiveAliases)
            {
                relatedPaths.Add($"`luotsi {alias}`");
            }

            foreach (var subcommand in command.EffectiveSubcommands)
            {
                relatedPaths.Add($"`luotsi {command.CanonicalName} {subcommand.Name}`");
                foreach (var subAlias in subcommand.EffectiveAliases)
                {
                    relatedPaths.Add($"`luotsi {command.CanonicalName} {subAlias}`");
                }
            }

            var relatedCell = relatedPaths.Count == 0 ? "—" : string.Join(", ", relatedPaths);
            builder.Append("| `luotsi ")
                .Append(EscapeCell(command.CanonicalName))
                .Append("` | ")
                .Append(EscapeCell(command.Family))
                .Append(" | `")
                .Append(EscapeCell(command.EffectClass))
                .Append("` | ")
                .Append(command.TargetsDevice ? "yes" : "no")
                .Append(" | `")
                .Append(EscapeCell(command.OutputShape))
                .Append("` | ")
                .Append(relatedCell)
                .Append(" |\n");
        }

        builder.Append(EndInventoryMarker);
        return builder.ToString();
    }

    private static bool MatchesFamily(CommandDescriptor command, string filter)
    {
        if (string.Equals(command.Family, filter, StringComparison.OrdinalIgnoreCase)
            || string.Equals(command.FamilyId, filter, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var normalized = filter.Trim().ToLowerInvariant();
        return (command.FamilyId, normalized) switch
        {
            ("device_inventory", "device" or "devices" or "lab" or "doctor" or "readiness" or "inventory") => true,
            ("adb_wireless", "adb" or "wireless") => true,
            ("live_view", "view" or "profiles" or "reconnect") => true,
            ("app_ports", "app" or "ports") => true,
            ("inspect_capture", "inspect" or "discover" or "capture" or "telemetry") => true,
            ("replay_artifacts", "replay" or "artifacts" or "triage") => true,
            ("install_update", "install" or "update" or "discovery" or "commands" or "quickstart" or "help") => true,
            ("scenarios_ci", "scenario" or "scenarios" or "ci" or "journey-intake" or "run") => true,
            _ => false
        };
    }

    private static string EscapeCell(string value) =>
        value.Replace("|", "\\|", StringComparison.Ordinal)
            .Replace("\r", " ", StringComparison.Ordinal)
            .Replace("\n", " ", StringComparison.Ordinal);
}
