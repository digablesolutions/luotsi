using System.Collections.Frozen;
using Luotsi.Cli.Cli.Registry;
using Luotsi.Cli.Errors;

namespace Luotsi.Cli.Cli;

/// <summary>
/// Minimal command-line parser for command plus dash-prefixed options.
/// </summary>
public sealed class CliOptions
{
    private const string ViewCommand = "view";
    private const string ViewSetupCommand = "view-setup";
    private const string ViewSetupAlias = "setup";

    private static readonly FrozenSet<string> KnownCommands = CommandRegistry.TopLevelCommandTokens;

    public static IReadOnlyCollection<string> KnownCommandNames => KnownCommands;

    private static readonly FrozenSet<string> KnownFlagOptions = CommandRegistry.KnownFlagOptionKeys;

    internal static IReadOnlyCollection<string> KnownFlagOptionNames => KnownFlagOptions;

    private readonly Dictionary<string, string?> _values = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _arguments = [];

    private CliOptions(string? command)
    {
        Command = command;
    }

    /// <summary>
    /// Gets the command name.
    /// </summary>
    public string? Command { get; }

    /// <summary>
    /// Gets positional arguments that follow the command token.
    /// </summary>
    public IReadOnlyList<string> Arguments => _arguments;

    internal IEnumerable<string> Keys => _values.Keys;

    /// <summary>
    /// Parses command-line arguments.
    /// </summary>
    /// <param name="args">Command-line arguments.</param>
    /// <returns>Parsed options.</returns>
    public static CliOptions Parse(string[] args)
    {
        var commandMatch = FindCommand(args);
        var parsed = new CliOptions(commandMatch.Command);

        for (var i = 0; i < args.Length; i++)
        {
            var token = args[i];
            if (i == commandMatch.CommandIndex || i == commandMatch.NormalizedArgumentIndex)
            {
                continue;
            }

            if (!token.StartsWith("-", StringComparison.Ordinal))
            {
                parsed._arguments.Add(token);
                continue;
            }

            var key = token.TrimStart('-');
            var value = "true";
            if (!KnownFlagOptions.Contains(key) && i + 1 < args.Length && IsOptionValueToken(args[i + 1]))
            {
                value = args[++i];
            }

            parsed._values[key] = value;
        }

        return parsed;
    }

    private static CommandMatch FindCommand(string[] args)
    {
        for (var i = 0; i < args.Length; i++)
        {
            var token = args[i];
            if (token.StartsWith("-", StringComparison.Ordinal))
            {
                var key = token.TrimStart('-');
                if (!KnownFlagOptions.Contains(key) && i + 1 < args.Length && IsOptionValueToken(args[i + 1]))
                {
                    i++;
                }

                continue;
            }

            if (KnownCommands.Contains(token))
            {
                if (string.Equals(token, ViewCommand, StringComparison.OrdinalIgnoreCase)
                    && TryFindNormalizedViewArgumentIndex(args, i, out var normalizedArgumentIndex))
                {
                    return new CommandMatch(ViewSetupCommand, i, normalizedArgumentIndex);
                }

                return new CommandMatch(token, i, -1);
            }
        }

        return new CommandMatch(null, -1, -1);
    }

    private static bool TryFindNormalizedViewArgumentIndex(string[] args, int commandIndex, out int normalizedArgumentIndex)
    {
        for (var i = commandIndex + 1; i < args.Length; i++)
        {
            var token = args[i];
            if (token.StartsWith("-", StringComparison.Ordinal))
            {
                var key = token.TrimStart('-');
                if (!KnownFlagOptions.Contains(key) && i + 1 < args.Length && IsOptionValueToken(args[i + 1]))
                {
                    i++;
                }

                continue;
            }

            if (string.Equals(token, ViewSetupAlias, StringComparison.OrdinalIgnoreCase))
            {
                normalizedArgumentIndex = i;
                return true;
            }

            break;
        }

        normalizedArgumentIndex = -1;
        return false;
    }

    private static bool IsOptionValueToken(string token) =>
        !token.StartsWith("-", StringComparison.Ordinal) || IsNumericLiteral(token);

    private static bool IsNumericLiteral(string token) =>
        token.Length >= 2
        && token[0] == '-'
        && (char.IsAsciiDigit(token[1]) || (token[1] == '.' && token.Length >= 3 && char.IsAsciiDigit(token[2])));

    /// <summary>
    /// Gets an optional option value.
    /// </summary>
    /// <param name="key">Option name.</param>
    /// <returns>The option value, if supplied.</returns>
    public string? Get(string key) => _values.GetValueOrDefault(key);

    /// <summary>
    /// Applies default values for options that were not supplied on the command line.
    /// </summary>
    /// <param name="defaults">Default option values keyed by option name.</param>
    public void ApplyDefaults(IReadOnlyDictionary<string, string?> defaults)
    {
        foreach (var (key, value) in defaults)
        {
            _values.TryAdd(key, value);
        }
    }

    /// <summary>
    /// Gets whether a flag was supplied.
    /// </summary>
    /// <param name="key">Flag name.</param>
    /// <returns>True when the flag was supplied.</returns>
    public bool HasFlag(string key) => _values.ContainsKey(key);

    /// <summary>
    /// Gets a required option.
    /// </summary>
    /// <param name="key">Option name.</param>
    /// <returns>The option value.</returns>
    public string Require(string key) => Get(key) ?? throw new UsageException($"Missing required option --{key}.");

    /// <summary>
    /// Gets an integer option.
    /// </summary>
    /// <param name="key">Option name.</param>
    /// <param name="defaultValue">Default value.</param>
    /// <returns>The parsed integer.</returns>
    public int Int(string key, int defaultValue)
    {
        var value = Get(key);
        if (value is null)
        {
            return defaultValue;
        }

        return int.TryParse(value, out var parsed) ? parsed : throw new UsageException($"Option --{key} must be an integer.");
    }

    private readonly record struct CommandMatch(string? Command, int CommandIndex, int NormalizedArgumentIndex);
}
