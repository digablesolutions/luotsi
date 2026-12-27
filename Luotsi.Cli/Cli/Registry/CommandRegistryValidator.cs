using Luotsi.Cli.Cli.Envelope;
using Luotsi.Cli.Errors;
using Luotsi.Cli.Models;

namespace Luotsi.Cli.Cli.Registry;

internal static class CommandRegistryValidator
{
    public static IReadOnlyList<string> ValidateRegistry()
    {
        var errors = new List<string>();
        var seenCommandTokens = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var optionKinds = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

        RecordOptionKinds(CommandRegistry.CommonOptions, optionKinds, errors);
        RecordOptionKinds(CommandRegistry.EnvelopeOutputOptions, optionKinds, errors);

        foreach (var command in CommandRegistry.Commands)
        {
            if (string.IsNullOrWhiteSpace(command.CanonicalName))
            {
                errors.Add("Command has empty CanonicalName.");
                continue;
            }

            if (!seenCommandTokens.Add(command.CanonicalName))
            {
                errors.Add($"Duplicate command token '{command.CanonicalName}'.");
            }

            foreach (var alias in command.EffectiveAliases)
            {
                if (string.IsNullOrWhiteSpace(alias))
                {
                    errors.Add($"Command '{command.CanonicalName}' has an empty alias.");
                    continue;
                }

                if (!alias.Contains(' ', StringComparison.Ordinal) && !seenCommandTokens.Add(alias))
                {
                    errors.Add($"Duplicate top-level command alias '{alias}'.");
                }
            }

            if (!ActionEffectNames.IsValid(command.EffectClass))
            {
                errors.Add($"Command '{command.CanonicalName}' has invalid effect class '{command.EffectClass}'.");
            }

            if (!OutputShapeNames.IsValid(command.OutputShape))
            {
                errors.Add($"Command '{command.CanonicalName}' has invalid output shape '{command.OutputShape}'.");
            }

            if (string.IsNullOrWhiteSpace(command.Family) || string.IsNullOrWhiteSpace(command.Summary))
            {
                errors.Add($"Command '{command.CanonicalName}' must have non-empty Family and Summary.");
            }

            RecordOptionKinds(command.EffectiveOptions, optionKinds, errors);

            var seenSubcommands = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var subcommand in command.EffectiveSubcommands)
            {
                if (!seenSubcommands.Add(subcommand.Name))
                {
                    errors.Add($"Command '{command.CanonicalName}' has duplicate subcommand '{subcommand.Name}'.");
                }

                foreach (var subAlias in subcommand.EffectiveAliases)
                {
                    if (!seenSubcommands.Add(subAlias))
                    {
                        errors.Add($"Command '{command.CanonicalName}' has duplicate subcommand alias '{subAlias}'.");
                    }
                }

                if (!ActionEffectNames.IsValid(subcommand.EffectClass))
                {
                    errors.Add($"Subcommand '{command.CanonicalName} {subcommand.Name}' has invalid effect class '{subcommand.EffectClass}'.");
                }

                if (!OutputShapeNames.IsValid(subcommand.OutputShape))
                {
                    errors.Add($"Subcommand '{command.CanonicalName} {subcommand.Name}' has invalid output shape '{subcommand.OutputShape}'.");
                }

                RecordOptionKinds(subcommand.EffectiveOptions, optionKinds, errors);
            }
        }

        return errors;
    }

    public static void ValidateRuntime(CliOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        if (string.IsNullOrWhiteSpace(options.Command))
        {
            return;
        }

        if (!CommandRegistry.TryResolveCommand(options.Command, out var descriptor))
        {
            throw new UsageException($"Unknown command '{options.Command}'.");
        }

        var subcommand = CommandRegistry.ResolveSubcommand(descriptor, options.Arguments);
        ValidateOutputModes(options, descriptor, subcommand);
        ValidateOptionKeys(options, descriptor, subcommand);
    }

    private static void ValidateOutputModes(CliOptions options, CommandDescriptor descriptor, CommandSubcommandDescriptor? subcommand)
    {
        var commandLabel = subcommand is null
            ? options.Command!
            : $"{options.Command} {subcommand.Name}";

        switch (descriptor.OutputShape)
        {
            case OutputShapeNames.JsonlSession:
                foreach (var flag in new[] { "human", "json", "quiet", "console-output", "format" })
                {
                    if (options.HasFlag(flag))
                    {
                        throw new UsageException($"Command '{commandLabel}' streams JSONL and does not support --{flag}.");
                    }
                }

                break;

            case OutputShapeNames.HumanOrJsonlStream:
                foreach (var flag in new[] { "human", "console-output", "format" })
                {
                    if (options.HasFlag(flag))
                    {
                        throw new UsageException($"Command '{commandLabel}' uses human or JSONL stream output and does not support --{flag}.");
                    }
                }

                break;

            default:
                if (options.HasFlag("format"))
                {
                    if (!CommandRegistry.SupportsFormatOption(descriptor, subcommand))
                    {
                        throw new UsageException($"Command '{commandLabel}' does not support --format.");
                    }

                    if (options.HasFlag("human") || options.HasFlag("quiet") || options.HasFlag("json") || !string.IsNullOrWhiteSpace(options.Get("console-output")))
                    {
                        throw new UsageException($"{commandLabel} --format is a raw output mode; do not combine it with --human, --quiet, --json, or --console-output.");
                    }
                }

                _ = AppCommandConsoleOutputModeResolver.Resolve(options);
                break;
        }
    }

    private static void ValidateOptionKeys(CliOptions options, CommandDescriptor descriptor, CommandSubcommandDescriptor? subcommand)
    {
        var commandLabel = subcommand is null
            ? options.Command!
            : $"{options.Command} {subcommand.Name}";

        foreach (var key in options.Keys)
        {
            if (!CommandRegistry.IsKnownOptionForCommand(descriptor, subcommand, key))
            {
                throw new UsageException($"Unknown option '--{key}' for command '{commandLabel}'.");
            }
        }
    }

    private static void RecordOptionKinds(
        IReadOnlyList<CommandOptionDescriptor> options,
        Dictionary<string, bool> optionKinds,
        List<string> errors)
    {
        foreach (var option in options)
        {
            RecordOptionKind(option.Name, option.IsFlag, optionKinds, errors);
            if (!string.IsNullOrWhiteSpace(option.ShortAlias))
            {
                RecordOptionKind(option.ShortAlias, option.IsFlag, optionKinds, errors);
            }
        }
    }

    private static void RecordOptionKind(
        string key,
        bool isFlag,
        Dictionary<string, bool> optionKinds,
        List<string> errors)
    {
        if (optionKinds.TryGetValue(key, out var existingIsFlag))
        {
            if (existingIsFlag != isFlag)
            {
                errors.Add($"Option '{key}' is registered as both flag and value option.");
            }
        }
        else
        {
            optionKinds[key] = isFlag;
        }
    }
}
