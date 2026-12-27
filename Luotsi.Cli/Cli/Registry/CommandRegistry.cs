using System.Collections.Frozen;
using Luotsi.Cli.Models;

namespace Luotsi.Cli.Cli.Registry;

public sealed record CommandPositionalArgDescriptor(
    string Name,
    bool Required,
    string Description);

public sealed record CommandOptionDiscoveryEntry(
    string Name,
    string? ShortAlias,
    string? ValuePlaceholder,
    bool IsFlag,
    bool Required,
    string Description,
    string? DefaultValue,
    string? EffectClass = null);

public sealed record CommandSubcommandDiscoveryEntry(
    string Name,
    IReadOnlyList<string> Aliases,
    string Summary,
    string EffectClass,
    bool TargetsDevice,
    IReadOnlyList<string> SideEffects,
    string OutputShape,
    IReadOnlyList<string> SupportedOutputModes,
    IReadOnlyList<CommandPositionalArgDescriptor> PositionalArgs,
    IReadOnlyList<CommandOptionDiscoveryEntry> Options);

public sealed record CommandDeviceCapabilities(
    string CapabilityStatus,
    string ScreenState,
    string MediaProjection,
    string UiHierarchy)
{
    public static readonly CommandDeviceCapabilities UnknownUntilProbed = new(
        "unknown_until_probed",
        "unknown",
        "unknown",
        "unknown");
}

public sealed record CommandDiscoveryEntry(
    string Name,
    IReadOnlyList<string> Aliases,
    string Family,
    string FamilyId,
    string Summary,
    string EffectClass,
    bool TargetsDevice,
    bool RequiresDevice,
    IReadOnlyList<string> SideEffects,
    string OutputShape,
    IReadOnlyList<string> SupportedOutputModes,
    CommandDeviceCapabilities DeviceCapabilities,
    string Version,
    IReadOnlyList<CommandPositionalArgDescriptor> PositionalArgs,
    IReadOnlyList<CommandOptionDiscoveryEntry> Options,
    IReadOnlyList<CommandSubcommandDiscoveryEntry> Subcommands);

public sealed record CommandRegistryCoverage(
    int TopLevelCommandCount,
    int AliasCount,
    int SubcommandCount,
    int OptionCount,
    int DeviceTargetingCommandCount);

public sealed record CommandDiscoveryResult(
    string Schema,
    string RegistryVersion,
    int CommandCount,
    CommandRegistryCoverage Coverage,
    IReadOnlyList<CommandDiscoveryEntry> Commands,
    string? FamilyFilter = null,
    string? CommandFilter = null);

internal sealed record CommandOptionDescriptor(
    string Name,
    string? ShortAlias = null,
    string? ValuePlaceholder = null,
    bool IsFlag = false,
    bool Required = false,
    string Description = "",
    string? DefaultValue = null,
    string? EffectClass = null)
{
    public CommandOptionDiscoveryEntry ToDiscoveryEntry() =>
        new(Name, ShortAlias, ValuePlaceholder, IsFlag, Required, Description, DefaultValue, EffectClass);
}

internal sealed record CommandSubcommandDescriptor(
    string Name,
    string Summary,
    string EffectClass,
    bool TargetsDevice,
    string OutputShape = OutputShapeNames.JsonEnvelope,
    IReadOnlyList<string>? SupportedOutputModes = null,
    IReadOnlyList<string>? Aliases = null,
    IReadOnlyList<string>? SideEffects = null,
    IReadOnlyList<CommandPositionalArgDescriptor>? PositionalArgs = null,
    IReadOnlyList<CommandOptionDescriptor>? Options = null)
{
    public IReadOnlyList<string> EffectiveAliases => Aliases ?? [];
    public IReadOnlyList<string> EffectiveSideEffects => SideEffects ?? [];
    public IReadOnlyList<string> EffectiveOutputModes => SupportedOutputModes ?? CommandRegistry.ResolveOutputModes(OutputShape);
    public IReadOnlyList<CommandPositionalArgDescriptor> EffectivePositionalArgs => PositionalArgs ?? [];
    public IReadOnlyList<CommandOptionDescriptor> EffectiveOptions => Options ?? [];

    public CommandSubcommandDiscoveryEntry ToDiscoveryEntry() =>
        new(
            Name,
            EffectiveAliases,
            Summary,
            EffectClass,
            TargetsDevice,
            EffectiveSideEffects,
            OutputShape,
            EffectiveOutputModes,
            EffectivePositionalArgs,
            EffectiveOptions.Select(static option => option.ToDiscoveryEntry()).ToArray());
}

internal sealed record CommandDescriptor(
    string CanonicalName,
    string Family,
    string FamilyId,
    string Summary,
    string EffectClass,
    bool TargetsDevice,
    bool RequiresDevice,
    string OutputShape,
    IReadOnlyList<string> UsageLines,
    IReadOnlyList<string>? Aliases = null,
    IReadOnlyList<string>? SideEffects = null,
    IReadOnlyList<string>? SupportedOutputModes = null,
    IReadOnlyList<CommandPositionalArgDescriptor>? PositionalArgs = null,
    IReadOnlyList<CommandOptionDescriptor>? Options = null,
    IReadOnlyList<CommandSubcommandDescriptor>? Subcommands = null,
    string Version = CommandRegistry.RegistryVersion)
{
    public IReadOnlyList<string> EffectiveAliases => Aliases ?? [];
    public IReadOnlyList<string> EffectiveSideEffects => SideEffects ?? [];
    public IReadOnlyList<string> EffectiveOutputModes => SupportedOutputModes ?? CommandRegistry.ResolveOutputModes(OutputShape);
    public IReadOnlyList<CommandPositionalArgDescriptor> EffectivePositionalArgs => PositionalArgs ?? [];
    public IReadOnlyList<CommandOptionDescriptor> EffectiveOptions => Options ?? [];
    public IReadOnlyList<CommandSubcommandDescriptor> EffectiveSubcommands => Subcommands ?? [];

    public CommandDiscoveryEntry ToDiscoveryEntry() =>
        new(
            CanonicalName,
            EffectiveAliases,
            Family,
            FamilyId,
            Summary,
            EffectClass,
            TargetsDevice,
            RequiresDevice,
            EffectiveSideEffects,
            OutputShape,
            EffectiveOutputModes,
            CommandDeviceCapabilities.UnknownUntilProbed,
            Version,
            EffectivePositionalArgs,
            EffectiveOptions.Select(static option => option.ToDiscoveryEntry()).ToArray(),
            EffectiveSubcommands.Select(static subcommand => subcommand.ToDiscoveryEntry()).ToArray());
}

internal static class CommandRegistry
{
    public const string RegistryVersion = "1.0";

    private static readonly IReadOnlyList<string> JsonEnvelopeModes = ["json", "human", "quiet"];
    private static readonly IReadOnlyList<string> JsonlSessionModes = ["jsonl"];
    private static readonly IReadOnlyList<string> HumanOrJsonlStreamModes = ["human", "json", "jsonl", "quiet"];
    private static readonly IReadOnlyList<string> JsonEnvelopeOrRawModes = ["json", "human", "quiet", "raw_json", "raw_jsonl"];
    private static readonly IReadOnlyList<string> TextModes = ["text"];

    public static IReadOnlyList<string> FamilyOrder { get; } =
    [
        "Device inventory and readiness",
        "ADB server and wireless",
        "Live view and profiles",
        "App and port plumbing",
        "Inspect, interact, and capture",
        "Artifact replay and triage",
        "Install and update",
        "Scenarios and CI reports"
    ];

    public static IReadOnlyList<CommandOptionDescriptor> CommonOptions { get; } =
    [
        new("device", ValuePlaceholder: "<adb serial>", Description: "Target Android device serial or host:port selector."),
        new("device-query", ValuePlaceholder: "<query>", Description: "Exact-match device selection clauses (for example state=online,type=physical,model=Pixel_9)."),
        new("device-pool", ValuePlaceholder: "<pool>", Description: "Require a registered lab inventory pool during lab/run allocation."),
        new("require-capabilities", ValuePlaceholder: "<csv>", Description: "Require registered or inferred capabilities during lab/run allocation."),
        new("adb", ValuePlaceholder: "<adb executable>", Description: "Path to the adb executable.", DefaultValue: CliDefaults.DefaultAdbExecutable),
        new("platform", ValuePlaceholder: "<android>", Description: "Target platform identifier.", DefaultValue: CliDefaults.DefaultPlatform),
        new("adb-timeout-sec", ValuePlaceholder: "<seconds>", Description: "Bounded ADB command timeout in seconds (0 disables).", DefaultValue: "120"),
        new("artifacts", ValuePlaceholder: "<directory>", Description: "Override the artifact root directory for this command or session."),
        new("output-dir", ValuePlaceholder: "<directory>", Description: "Alias for --artifacts."),
        new("poll-artifacts", ValuePlaceholder: "<final|per-attempt|none>", Description: "UI polling artifact capture policy.", DefaultValue: CliDefaults.DefaultPollArtifactsPolicy),
        new("help", ShortAlias: "h", IsFlag: true, Description: "Show help for Luotsi or the selected command.")
    ];

    public static IReadOnlyList<CommandOptionDescriptor> EnvelopeOutputOptions { get; } =
    [
        new("human", IsFlag: true, Description: "Print a concise human-readable summary instead of JSON."),
        new("json", IsFlag: true, Description: "Emit the standard JSON command envelope."),
        new("quiet", IsFlag: true, Description: "Suppress successful command output while still printing failures."),
        new("console-output", ValuePlaceholder: "<human|json|quiet>", Description: "Explicitly choose terminal envelope presentation mode.")
    ];

    private static IReadOnlyList<CommandOptionDescriptor> ViewLaunchOptions { get; } =
    [
        new("profile", ValuePlaceholder: "<name>", Description: "Load defaults from a saved view profile."),
        new("preset", ValuePlaceholder: "<safe|balanced|high-quality|low-latency>", Description: "Select launch tuning preset."),
        new("defaults", IsFlag: true, Description: "Reset launch tuning options to safe preset defaults."),
        new("read-only", IsFlag: true, Description: "Disable interactive input forwarding."),
        new("always-on-top", IsFlag: true, Description: "Keep the live view window above other windows."),
        new("codec", ValuePlaceholder: "<h264|h265>", Description: "Video stream codec.", DefaultValue: CliDefaults.DefaultViewCodec),
        new("decoder", ValuePlaceholder: "<ffmpeg|wmf>", Description: "Host video decoder backend.", DefaultValue: CliDefaults.DefaultViewDecoder),
        new("capture-backend", ValuePlaceholder: "<auto|screenrecord|mediaprojection>", Description: "Device capture backend.", DefaultValue: "auto"),
        new("headless", IsFlag: true, Description: "Run stream capture/decoding without opening a desktop window."),
        new("record", ValuePlaceholder: "<file>", Description: "Record decoded video stream to a file."),
        new("max-size", ValuePlaceholder: "<px>", Description: "Maximum stream dimension in pixels."),
        new("max-fps", ValuePlaceholder: "<fps>", Description: "Maximum stream frame rate."),
        new("video-bit-rate", ValuePlaceholder: "<rate>", Description: "Video bitrate (for example 4M or 12M)."),
        new("stats-interval-ms", ValuePlaceholder: "<ms>", Description: "Stream statistics interval in milliseconds."),
        new("renderer-stats-interval-ms", ValuePlaceholder: "<ms>", Description: "Renderer statistics interval in milliseconds."),
        new("scale-mode", ValuePlaceholder: "<fit|fill>", Description: "Window scaling mode.", DefaultValue: "fit"),
        new("overlay-screen-state", IsFlag: true, Description: "Render screen-state overlay metadata."),
        new("overlay-telemetry", IsFlag: true, Description: "Render device telemetry overlay metadata."),
        new("share-bind", ValuePlaceholder: "<host:port>", Description: "Expose raw TCP relay for trusted lab sharing."),
        new("join-share", ValuePlaceholder: "<host:port>", Description: "Join an existing shared view relay endpoint.")
    ];

    private static IReadOnlyList<CommandOptionDescriptor> ScenarioFilterOptions { get; } =
    [
        new("include-tag", ValuePlaceholder: "<tag>", Description: "Include scenarios matching the specified tag."),
        new("tag", ValuePlaceholder: "<tag>", Description: "Alias for --include-tag."),
        new("exclude-tag", ValuePlaceholder: "<tag>", Description: "Exclude scenarios matching the specified tag."),
        new("name", ValuePlaceholder: "<text>", Description: "Filter scenarios by name substring."),
        new("action", ValuePlaceholder: "<action>", Description: "Filter scenarios containing the specified step action.")
    ];

    private static IReadOnlyList<CommandOptionDescriptor> ActionPolicyOptions { get; } =
    [
        new("policy-mode", ValuePlaceholder: "<permissive|restricted|unattended>", Description: "Action permission policy mode enforced at device execution boundaries.", DefaultValue: "permissive"),
        new("restricted", IsFlag: true, Description: "Shorthand for --policy-mode restricted."),
        new("allow-high-impact", IsFlag: true, Description: "Explicitly consent to high-impact actions under restricted or unattended policies."),
        new("allow-packages", ValuePlaceholder: "<csv>", Description: "Comma-separated list of permitted target Android package names."),
        new("allow-actions", ValuePlaceholder: "<csv>", Description: "Comma-separated allowlist of permitted action names."),
        new("deny-actions", ValuePlaceholder: "<csv>", Description: "Comma-separated denylist of blocked action names."),
        new("max-policy-actions", ValuePlaceholder: "<n>", Description: "Maximum mutating device actions allowed in this session or run."),
        new("max-policy-duration-sec", ValuePlaceholder: "<seconds>", Description: "Maximum policy duration budget in seconds."),
        new("action-policy", ValuePlaceholder: "<file.json>", Description: "Load action permission policy defaults from a JSON file.")
    ];

    private static IReadOnlyList<CommandOptionDescriptor> ReplayTimelineFilterOptions { get; } =
    [
        new("failures", IsFlag: true, Description: "Restrict events to failure-relevant entries."),
        new("type", ValuePlaceholder: "<event-type>", Description: "Filter events by exact event type."),
        new("contains", ValuePlaceholder: "<text>", Description: "Filter events whose type or detail contains text."),
        new("source-path", ValuePlaceholder: "<timeline-path>", Description: "Select a specific timeline source path."),
        new("sequence", ValuePlaceholder: "<n>", Description: "Focus a specific 1-based timeline sequence number."),
        new("since", ValuePlaceholder: "<timestamp>", Description: "Include events at or after an ISO-8601 timestamp."),
        new("until", ValuePlaceholder: "<timestamp>", Description: "Include events at or before an ISO-8601 timestamp."),
        new("context", ValuePlaceholder: "<n>", Description: "Include N neighboring events around matched entries.", DefaultValue: "0"),
        new("limit", ValuePlaceholder: "<n>", Description: "Maximum number of events to return.", DefaultValue: "200")
    ];

    public static IReadOnlyList<CommandDescriptor> Commands { get; } = BuildCommands();

    public static FrozenSet<string> TopLevelCommandTokens { get; } = BuildTopLevelCommandTokens();

    public static FrozenSet<string> KnownFlagOptionKeys { get; } = BuildKnownFlagOptionKeys();

    public static FrozenSet<string> AllKnownOptionKeys { get; } = BuildAllKnownOptionKeys();

    private static readonly FrozenDictionary<string, CommandDescriptor> ByCommandToken = BuildCommandTokenLookup();

    public static IReadOnlyList<string> ResolveOutputModes(string outputShape) => outputShape switch
    {
        OutputShapeNames.JsonEnvelope => JsonEnvelopeModes,
        OutputShapeNames.JsonlSession => JsonlSessionModes,
        OutputShapeNames.HumanOrJsonlStream => HumanOrJsonlStreamModes,
        OutputShapeNames.JsonEnvelopeOrRaw => JsonEnvelopeOrRawModes,
        OutputShapeNames.Text => TextModes,
        _ => throw new ArgumentOutOfRangeException(nameof(outputShape), outputShape, "Unknown output shape.")
    };

    public static bool TryResolveCommand(string? commandToken, out CommandDescriptor descriptor)
    {
        if (string.IsNullOrWhiteSpace(commandToken))
        {
            descriptor = null!;
            return false;
        }

        return ByCommandToken.TryGetValue(commandToken.Trim(), out descriptor!);
    }

    public static CommandSubcommandDescriptor? ResolveSubcommand(CommandDescriptor descriptor, IReadOnlyList<string> arguments)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        ArgumentNullException.ThrowIfNull(arguments);

        if (descriptor.EffectiveSubcommands.Count == 0 || arguments.Count == 0)
        {
            return null;
        }

        if (arguments.Count >= 2)
        {
            var twoToken = $"{arguments[0]} {arguments[1]}";
            var twoTokenMatch = descriptor.EffectiveSubcommands.FirstOrDefault(sub =>
                string.Equals(sub.Name, twoToken, StringComparison.OrdinalIgnoreCase)
                || sub.EffectiveAliases.Any(alias => string.Equals(alias, twoToken, StringComparison.OrdinalIgnoreCase)));
            if (twoTokenMatch is not null)
            {
                return twoTokenMatch;
            }
        }

        var oneToken = arguments[0];
        return descriptor.EffectiveSubcommands.FirstOrDefault(sub =>
            string.Equals(sub.Name, oneToken, StringComparison.OrdinalIgnoreCase)
            || sub.EffectiveAliases.Any(alias => string.Equals(alias, oneToken, StringComparison.OrdinalIgnoreCase)));
    }

    public static bool IsKnownOptionForCommand(CommandDescriptor descriptor, CommandSubcommandDescriptor? subcommand, string optionKey)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        if (string.IsNullOrWhiteSpace(optionKey))
        {
            return false;
        }

        if (MatchesAny(CommonOptions, optionKey))
        {
            return true;
        }

        if (descriptor.OutputShape is OutputShapeNames.JsonEnvelope or OutputShapeNames.JsonEnvelopeOrRaw
            && MatchesAny(EnvelopeOutputOptions, optionKey))
        {
            return true;
        }

        if (MatchesAny(descriptor.EffectiveOptions, optionKey))
        {
            return true;
        }

        if (subcommand is not null)
        {
            return MatchesAny(subcommand.EffectiveOptions, optionKey);
        }

        return descriptor.EffectiveSubcommands.Any(sub => MatchesAny(sub.EffectiveOptions, optionKey));
    }

    public static bool SupportsFormatOption(CommandDescriptor descriptor, CommandSubcommandDescriptor? subcommand)
    {
        ArgumentNullException.ThrowIfNull(descriptor);

        if (subcommand is not null)
        {
            return string.Equals(subcommand.OutputShape, OutputShapeNames.JsonEnvelopeOrRaw, StringComparison.Ordinal)
                || MatchesAny(subcommand.EffectiveOptions, "format");
        }

        return string.Equals(descriptor.OutputShape, OutputShapeNames.JsonEnvelopeOrRaw, StringComparison.Ordinal)
            && descriptor.EffectiveSubcommands.Count == 0;
    }

    public static CommandRegistryCoverage ComputeCoverage(IReadOnlyList<CommandDescriptor>? commands = null)
    {
        var items = commands ?? Commands;
        var aliasCount = items.Sum(static item => item.EffectiveAliases.Count);
        var subcommandCount = items.Sum(static item => item.EffectiveSubcommands.Count);
        var optionKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var option in CommonOptions)
        {
            optionKeys.Add(option.Name);
        }

        foreach (var option in EnvelopeOutputOptions)
        {
            optionKeys.Add(option.Name);
        }

        foreach (var command in items)
        {
            foreach (var option in command.EffectiveOptions)
            {
                optionKeys.Add(option.Name);
            }

            foreach (var subcommand in command.EffectiveSubcommands)
            {
                foreach (var option in subcommand.EffectiveOptions)
                {
                    optionKeys.Add(option.Name);
                }
            }
        }

        var deviceTargetingCount = items.Count(static item => item.TargetsDevice);
        return new CommandRegistryCoverage(
            items.Count,
            aliasCount,
            subcommandCount,
            optionKeys.Count,
            deviceTargetingCount);
    }

    private static bool MatchesAny(IReadOnlyList<CommandOptionDescriptor> options, string key) =>
        options.Any(option =>
            string.Equals(option.Name, key, StringComparison.OrdinalIgnoreCase)
            || (!string.IsNullOrWhiteSpace(option.ShortAlias) && string.Equals(option.ShortAlias, key, StringComparison.OrdinalIgnoreCase)));

    private static FrozenSet<string> BuildTopLevelCommandTokens()
    {
        var tokens = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var command in Commands)
        {
            tokens.Add(command.CanonicalName);
            foreach (var alias in command.EffectiveAliases)
            {
                if (!alias.Contains(' ', StringComparison.Ordinal))
                {
                    tokens.Add(alias);
                }
            }
        }

        return tokens.ToFrozenSet(StringComparer.OrdinalIgnoreCase);
    }

    private static FrozenSet<string> BuildKnownFlagOptionKeys()
    {
        var flags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        CollectFlagKeys(CommonOptions, flags);
        CollectFlagKeys(EnvelopeOutputOptions, flags);
        foreach (var command in Commands)
        {
            CollectFlagKeys(command.EffectiveOptions, flags);
            foreach (var subcommand in command.EffectiveSubcommands)
            {
                CollectFlagKeys(subcommand.EffectiveOptions, flags);
            }
        }

        return flags.ToFrozenSet(StringComparer.OrdinalIgnoreCase);
    }

    private static FrozenSet<string> BuildAllKnownOptionKeys()
    {
        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        CollectAllKeys(CommonOptions, keys);
        CollectAllKeys(EnvelopeOutputOptions, keys);
        foreach (var command in Commands)
        {
            CollectAllKeys(command.EffectiveOptions, keys);
            foreach (var subcommand in command.EffectiveSubcommands)
            {
                CollectAllKeys(subcommand.EffectiveOptions, keys);
            }
        }

        return keys.ToFrozenSet(StringComparer.OrdinalIgnoreCase);
    }

    private static FrozenDictionary<string, CommandDescriptor> BuildCommandTokenLookup()
    {
        var map = new Dictionary<string, CommandDescriptor>(StringComparer.OrdinalIgnoreCase);
        foreach (var command in Commands)
        {
            map[command.CanonicalName] = command;
            foreach (var alias in command.EffectiveAliases)
            {
                if (!alias.Contains(' ', StringComparison.Ordinal))
                {
                    map[alias] = command;
                }
            }
        }

        return map.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
    }

    private static void CollectFlagKeys(IReadOnlyList<CommandOptionDescriptor> options, HashSet<string> target)
    {
        foreach (var option in options)
        {
            if (!option.IsFlag)
            {
                continue;
            }

            target.Add(option.Name);
            if (!string.IsNullOrWhiteSpace(option.ShortAlias))
            {
                target.Add(option.ShortAlias);
            }
        }
    }

    private static void CollectAllKeys(IReadOnlyList<CommandOptionDescriptor> options, HashSet<string> target)
    {
        foreach (var option in options)
        {
            target.Add(option.Name);
            if (!string.IsNullOrWhiteSpace(option.ShortAlias))
            {
                target.Add(option.ShortAlias);
            }
        }
    }

    private static IReadOnlyList<CommandDescriptor> BuildCommands() =>
    [
        // Device inventory and readiness
        new(
            "devices",
            "Device inventory and readiness",
            "device_inventory",
            "List adb-visible devices and availability metadata.",
            ActionEffectNames.ReadOnly,
            TargetsDevice: true,
            RequiresDevice: false,
            OutputShapeNames.JsonEnvelope,
            ["devices"]),
        new(
            "lab",
            "Device inventory and readiness",
            "device_inventory",
            "Inspect lab device readiness, leases, queues, quarantines, and inventory admission rules.",
            ActionEffectNames.ReadOnly,
            TargetsDevice: true,
            RequiresDevice: false,
            OutputShapeNames.JsonEnvelope,
            [
                "lab status [--device-query <query>] [--device-pool <pool>] [--require-capabilities <csv>]",
                "lab doctor [--device-query <query>] [--fix] [--device-pool <pool>] [--require-capabilities <csv>]",
                "lab plan [--device-query <query>] [--device-pool <pool>] [--require-capabilities <csv>]",
                "lab claim [--device-query <query>] [--owner <name>] [--ttl-sec 3600] [--claim-wait-sec 60] [--device-pool <pool>] [--require-capabilities <csv>]",
                "lab leases",
                "lab queue",
                "lab release (--lease <lease-id> | --serial <adb serial>)",
                "lab extend (--lease <lease-id> | --serial <adb serial>) [--ttl-sec 3600]",
                "lab quarantine [--device-query <query>] --reason <text> [--owner <name>]",
                "lab quarantines",
                "lab unquarantine --serial <adb serial>",
                "lab inventory list",
                "lab inventory set (--serial <adb serial> | --device-query <query>) [--pool <pool>] [--capabilities <csv>] [--owner <name>]",
                "lab inventory clear --serial <adb serial>"
            ],
            Subcommands:
            [
                new("status", "Summarize attached-device availability, selection decisions, and ADB probe retries.", ActionEffectNames.ReadOnly, TargetsDevice: true),
                new("doctor", "Diagnose stale, offline, or ambiguous lab state and optionally apply safe host fixes.", ActionEffectNames.ReadOnly, TargetsDevice: true,
                    SideEffects: ["Default invocation is read-only; --fix applies safe host-side recovery actions (app_or_device_change)"],
                    Options: [new("fix", IsFlag: true, Description: "Apply safe host-side recovery actions.", EffectClass: ActionEffectNames.AppOrDeviceChange)]),
                new("plan", "Dry-run lab allocation and explain which device would be selected or why selection is blocked.", ActionEffectNames.ReadOnly, TargetsDevice: true),
                new("claim", "Claim one selected device with a host-side lease token or wait in the durable queue.", ActionEffectNames.AppOrDeviceChange, TargetsDevice: true,
                    SideEffects: ["Writes host-side lease and queue state"],
                    Options:
                    [
                        new("owner", ValuePlaceholder: "<name>", Description: "Owner identifier recorded on the lease."),
                        new("ttl-sec", ValuePlaceholder: "<seconds>", Description: "Lease time-to-live in seconds.", DefaultValue: "3600"),
                        new("claim-wait-sec", ValuePlaceholder: "<seconds>", Description: "Maximum queue wait duration in seconds.", DefaultValue: "0")
                    ]),
                new("leases", "List active host-side device leases.", ActionEffectNames.ReadOnly, TargetsDevice: false),
                new("queue", "List active queued claim waiters for the lab scheduler.", ActionEffectNames.ReadOnly, TargetsDevice: false),
                new("release", "Release a host-side device lease by lease id or serial.", ActionEffectNames.AppOrDeviceChange, TargetsDevice: false,
                    SideEffects: ["Deletes host-side lease file"],
                    Options:
                    [
                        new("lease", ValuePlaceholder: "<lease-id>", Description: "Lease identifier to release."),
                        new("serial", ValuePlaceholder: "<adb serial>", Description: "Device serial whose lease should be released.")
                    ]),
                new("extend", "Renew an active host-side device lease.", ActionEffectNames.AppOrDeviceChange, TargetsDevice: false,
                    SideEffects: ["Updates host-side lease expiration"],
                    Options:
                    [
                        new("lease", ValuePlaceholder: "<lease-id>", Description: "Lease identifier to extend."),
                        new("serial", ValuePlaceholder: "<adb serial>", Description: "Device serial whose lease should be extended."),
                        new("ttl-sec", ValuePlaceholder: "<seconds>", Description: "New lease TTL in seconds.", DefaultValue: "3600")
                    ]),
                new("quarantine", "Mark one selected device unavailable until explicitly unquarantined.", ActionEffectNames.HighImpact, TargetsDevice: true,
                    SideEffects: ["Writes host-side quarantine marker"],
                    Options:
                    [
                        new("reason", ValuePlaceholder: "<text>", Required: true, Description: "Reason for quarantining the device."),
                        new("owner", ValuePlaceholder: "<name>", Description: "Operator or job recording the quarantine.")
                    ]),
                new("quarantines", "List quarantined lab devices.", ActionEffectNames.ReadOnly, TargetsDevice: false),
                new("unquarantine", "Remove a device quarantine.", ActionEffectNames.HighImpact, TargetsDevice: false,
                    SideEffects: ["Removes host-side quarantine marker"],
                    Options: [new("serial", ValuePlaceholder: "<adb serial>", Required: true, Description: "Quarantined device serial.")]),
                new("inventory list", "List the durable lab inventory registry merged with currently attached devices.", ActionEffectNames.ReadOnly, TargetsDevice: true),
                new("inventory set", "Register durable pool and capability metadata for a lab device.", ActionEffectNames.HighImpact, TargetsDevice: true,
                    SideEffects: ["Updates host-side lab inventory file"],
                    Options:
                    [
                        new("serial", ValuePlaceholder: "<adb serial>", Description: "Device serial to register."),
                        new("pool", ValuePlaceholder: "<pool>", Description: "Pool name assigned to the device."),
                        new("capabilities", ValuePlaceholder: "<csv>", Description: "Comma-separated device capabilities."),
                        new("owner", ValuePlaceholder: "<name>", Description: "Owner label for the inventory record.")
                    ]),
                new("inventory clear", "Remove a device's durable lab inventory registration.", ActionEffectNames.HighImpact, TargetsDevice: false,
                    SideEffects: ["Deletes host-side lab inventory entry"],
                    Options: [new("serial", ValuePlaceholder: "<adb serial>", Required: true, Description: "Device serial to clear.")])
            ]),
        new(
            "device-status",
            "Device inventory and readiness",
            "device_inventory",
            "Read selected device inventory metadata and current readiness details.",
            ActionEffectNames.ReadOnly,
            TargetsDevice: true,
            RequiresDevice: true,
            OutputShapeNames.JsonEnvelope,
            ["device-status [--device <adb serial> | --device-query <query>]"]),
        new(
            "wait-for-device",
            "Device inventory and readiness",
            "device_inventory",
            "Wait for device readiness and verify adb shell responsiveness.",
            ActionEffectNames.ReadOnly,
            TargetsDevice: true,
            RequiresDevice: true,
            OutputShapeNames.JsonEnvelope,
            [
                "wait-for-device [--timeout-sec 15]",
                "device-wait [--timeout-sec 15]"
            ],
            Aliases: ["device-wait"],
            Options: [new("timeout-sec", ValuePlaceholder: "<seconds>", Description: "Maximum seconds to wait for readiness.", DefaultValue: "15")]),
        new(
            "preflight",
            "Device inventory and readiness",
            "device_inventory",
            "Run device and optional target-package preflight readiness checks.",
            ActionEffectNames.ReadOnly,
            TargetsDevice: true,
            RequiresDevice: true,
            OutputShapeNames.JsonEnvelope,
            ["preflight [--package <app.id>]"],
            SideEffects: ["Writes device-fingerprint.json artifact"],
            Options: [new("package", ValuePlaceholder: "<app.id>", Description: "Optional Android application package name.")]),
        new(
            "doctor",
            "Device inventory and readiness",
            "device_inventory",
            "Provide device-selection guidance or run unified ADB, package, and live-view diagnostics.",
            ActionEffectNames.ReadOnly,
            TargetsDevice: true,
            RequiresDevice: false,
            OutputShapeNames.JsonEnvelope,
            ["doctor [--device <adb serial> | --device-query <query>] [--package <app.id>] [--profile <name>] [--preset safe|balanced|high-quality|low-latency] [--defaults] [--read-only] [--decoder ffmpeg|wmf] [--capture-backend auto|screenrecord|mediaprojection] [--record <file>] [--fix]"],
            SideEffects: ["Default invocation is read-only; --fix stages FFmpeg and modifies host/helper setup (app_or_device_change)"],
            Options:
            [
                new("package", ValuePlaceholder: "<app.id>", Description: "Optional target package for preflight checks."),
                new("fix", IsFlag: true, Description: "Apply Luotsi-owned host/helper setup repairs.", EffectClass: ActionEffectNames.AppOrDeviceChange),
                .. ViewLaunchOptions
            ]),

        // ADB server and wireless
        new(
            "adb",
            "ADB server and wireless",
            "adb_wireless",
            "Run host-side ADB readiness checks and transport reconnects.",
            ActionEffectNames.ReadOnly,
            TargetsDevice: true,
            RequiresDevice: false,
            OutputShapeNames.JsonEnvelope,
            [
                "adb server-status",
                "adb version",
                "adb features",
                "adb mdns check",
                "adb wait-for-device [--timeout-sec 15]",
                "adb reconnect [offline|device]"
            ],
            Subcommands:
            [
                new("server-status", "Query host ADB server status.", ActionEffectNames.ReadOnly, TargetsDevice: true),
                new("version", "Query host ADB version.", ActionEffectNames.ReadOnly, TargetsDevice: true),
                new("features", "Query ADB features supported for the selected device.", ActionEffectNames.ReadOnly, TargetsDevice: true),
                new("mdns check", "Check host ADB mDNS service discovery availability.", ActionEffectNames.ReadOnly, TargetsDevice: true),
                new("wait-for-device", "Wait for the selected device to respond to ADB shell probes.", ActionEffectNames.ReadOnly, TargetsDevice: true,
                    Aliases: ["device-wait"],
                    Options: [new("timeout-sec", ValuePlaceholder: "<seconds>", Description: "Timeout in seconds.", DefaultValue: "15")]),
                new("reconnect", "Reconnect an offline or active ADB device transport.", ActionEffectNames.HighImpact, TargetsDevice: true,
                    PositionalArgs: [new("[offline|device]", false, "Reconnect target mode (default offline).")],
                    Options: [new("target", ValuePlaceholder: "<offline|device>", Description: "Optional reconnect target mode.", DefaultValue: "offline")])
            ]),
        new(
            "wireless",
            "ADB server and wireless",
            "adb_wireless",
            "Enable legacy ADB-over-TCP mode on a USB-attached device.",
            ActionEffectNames.HighImpact,
            TargetsDevice: true,
            RequiresDevice: true,
            OutputShapeNames.JsonEnvelope,
            ["wireless --device <usb serial> [--host <ip-or-host>] [--port 5555]"],
            SideEffects: ["Reconfigures device ADB TCP/IP transport"],
            Options:
            [
                new("host", ValuePlaceholder: "<ip-or-host>", Description: "Device IP or hostname."),
                new("port", ValuePlaceholder: "<port>", Description: "ADB TCP port.", DefaultValue: "5555")
            ]),
        new(
            "wireless-scan",
            "ADB server and wireless",
            "adb_wireless",
            "Scan mDNS services for ADB wireless pairing and connect endpoints.",
            ActionEffectNames.ReadOnly,
            TargetsDevice: true,
            RequiresDevice: false,
            OutputShapeNames.JsonEnvelope,
            ["wireless-scan"]),
        new(
            "wireless-pair",
            "ADB server and wireless",
            "adb_wireless",
            "Pair with an Android 11+ wireless debugging endpoint using a pairing code.",
            ActionEffectNames.HighImpact,
            TargetsDevice: true,
            RequiresDevice: false,
            OutputShapeNames.JsonEnvelope,
            ["wireless-pair (--endpoint <host:port> | --service <mdns-service>) --code <pairing-code>"],
            SideEffects: ["Pairs host ADB keys with device"],
            Options:
            [
                new("endpoint", ValuePlaceholder: "<host:port>", Description: "Pairing host:port endpoint."),
                new("host", ValuePlaceholder: "<ip-or-host>", Description: "Pairing host."),
                new("port", ValuePlaceholder: "<port>", Description: "Pairing port."),
                new("service", ValuePlaceholder: "<mdns-service>", Description: "mDNS pairing service name."),
                new("code", ValuePlaceholder: "<pairing-code>", Description: "6-digit wireless pairing code."),
                new("pairing-code", ValuePlaceholder: "<pairing-code>", Description: "Alias for --code.")
            ]),
        new(
            "wireless-connect",
            "ADB server and wireless",
            "adb_wireless",
            "Connect to a paired Android wireless ADB endpoint and optionally save a view profile.",
            ActionEffectNames.HighImpact,
            TargetsDevice: true,
            RequiresDevice: false,
            OutputShapeNames.JsonEnvelope,
            ["wireless-connect [--endpoint <host:port> | --service <mdns-service>] [--save-profile <name>]"],
            SideEffects: ["Connects host ADB to wireless endpoint"],
            Options:
            [
                new("endpoint", ValuePlaceholder: "<host:port>", Description: "Connect host:port endpoint."),
                new("host", ValuePlaceholder: "<ip-or-host>", Description: "Connect host."),
                new("port", ValuePlaceholder: "<port>", Description: "Connect port."),
                new("service", ValuePlaceholder: "<mdns-service>", Description: "mDNS connect service name."),
                new("save-profile", ValuePlaceholder: "<name>", Description: "Save connected device as a view profile.")
            ]),

        // Live view and profiles
        new(
            "view",
            "Live view and profiles",
            "live_view",
            "Open a live streaming mirror window or JSONL view event stream.",
            ActionEffectNames.AppOrDeviceChange,
            TargetsDevice: true,
            RequiresDevice: false,
            OutputShapeNames.HumanOrJsonlStream,
            ["view (--device <adb serial> | --join-share <host:port> | --last) [--profile <name>] [--save-profile <name>] [--share-bind <host:port>] [--preset safe|balanced|high-quality|low-latency] [--defaults] [--read-only] [--always-on-top] [--codec h264|h265] [--decoder ffmpeg|wmf] [--capture-backend auto|screenrecord|mediaprojection] [--headless] [--record <file>] [--stats-interval-ms <ms>] [--renderer-stats-interval-ms <ms>] [-o|--output human|json|jsonl] [--json] [--quiet]"],
            SideEffects: ["Streams device video", "Optionally forwards input and records files"],
            Options:
            [
                .. ViewLaunchOptions,
                new("last", IsFlag: true, Description: "Reopen using the last successful view profile."),
                new("save-profile", ValuePlaceholder: "<name>", Description: "Save resolved launch settings as a view profile."),
                new("output", ShortAlias: "o", ValuePlaceholder: "<human|json|jsonl>", Description: "Console output mode (json is treated as jsonl).", DefaultValue: "human"),
                new("json", IsFlag: true, Description: "Stream JSONL view events to stdout."),
                new("quiet", IsFlag: true, Description: "Print only diagnostics and errors.")
            ]),
        new(
            "reconnect",
            "Live view and profiles",
            "live_view",
            "Reconnect live view using the last successful or specified profile.",
            ActionEffectNames.AppOrDeviceChange,
            TargetsDevice: true,
            RequiresDevice: false,
            OutputShapeNames.HumanOrJsonlStream,
            ["reconnect [--profile <name>] [--device <adb serial> | --join-share <host:port>] [--save-profile <name>] [--share-bind <host:port>] [--preset safe|balanced|high-quality|low-latency] [--defaults] [--read-only] [--always-on-top] [--codec h264|h265] [--decoder ffmpeg|wmf] [--capture-backend auto|screenrecord|mediaprojection] [--headless] [--record <file>] [--stats-interval-ms <ms>] [--renderer-stats-interval-ms <ms>] [-o|--output human|json|jsonl] [--json] [--quiet]"],
            SideEffects: ["Streams device video", "Optionally forwards input and records files"],
            Options:
            [
                .. ViewLaunchOptions,
                new("save-profile", ValuePlaceholder: "<name>", Description: "Save resolved launch settings as a view profile."),
                new("output", ShortAlias: "o", ValuePlaceholder: "<human|json|jsonl>", Description: "Console output mode (json is treated as jsonl).", DefaultValue: "human"),
                new("json", IsFlag: true, Description: "Stream JSONL view events to stdout."),
                new("quiet", IsFlag: true, Description: "Print only diagnostics and errors.")
            ]),
        new(
            "view-setup",
            "Live view and profiles",
            "live_view",
            "Provision and verify live-view helper, decoder, backend, and recording prerequisites.",
            ActionEffectNames.AppOrDeviceChange,
            TargetsDevice: true,
            RequiresDevice: true,
            OutputShapeNames.JsonEnvelope,
            [
                "view setup --device <adb serial> [--profile <name>] [--preset safe|balanced|high-quality|low-latency] [--defaults] [--decoder ffmpeg|wmf] [--capture-backend auto|screenrecord|mediaprojection] [--dry-run]",
                "view-setup --device <adb serial> [--profile <name>] [--preset safe|balanced|high-quality|low-latency] [--defaults] [--decoder ffmpeg|wmf] [--capture-backend auto|screenrecord|mediaprojection] [--dry-run]"
            ],
            Aliases: ["view setup"],
            SideEffects: ["Installs or verifies Android view helper and host decoder assets"],
            Options:
            [
                .. ViewLaunchOptions,
                new("dry-run", IsFlag: true, Description: "Check setup steps without modifying host or device state."),
                new("fix", IsFlag: true, Description: "Explicitly request setup repairs.")
            ]),
        new(
            "view-doctor",
            "Live view and profiles",
            "live_view",
            "Diagnose decoder, helper APK, capture backend, MediaProjection, and recording readiness.",
            ActionEffectNames.ReadOnly,
            TargetsDevice: true,
            RequiresDevice: true,
            OutputShapeNames.JsonEnvelope,
            ["view-doctor --device <adb serial> [--profile <name>] [--preset safe|balanced|high-quality|low-latency] [--defaults] [--read-only] [--decoder ffmpeg|wmf] [--capture-backend auto|screenrecord|mediaprojection] [--record <file>] [--fix]"],
            SideEffects: ["Default invocation is read-only; --fix stages FFmpeg and modifies host/helper setup (app_or_device_change)"],
            Options:
            [
                .. ViewLaunchOptions,
                new("fix", IsFlag: true, Description: "Apply live-view setup repairs.", EffectClass: ActionEffectNames.AppOrDeviceChange)
            ]),
        new(
            "profile-list",
            "Live view and profiles",
            "live_view",
            "List saved view profiles.",
            ActionEffectNames.ReadOnly,
            TargetsDevice: false,
            RequiresDevice: false,
            OutputShapeNames.JsonEnvelope,
            ["profile-list"]),
        new(
            "profile-delete",
            "Live view and profiles",
            "live_view",
            "Delete a saved view profile.",
            ActionEffectNames.AppOrDeviceChange,
            TargetsDevice: false,
            RequiresDevice: false,
            OutputShapeNames.JsonEnvelope,
            ["profile-delete --name <profile>"],
            SideEffects: ["Deletes saved host profile file"],
            Options: [new("name", ValuePlaceholder: "<profile>", Required: true, Description: "Profile name to delete.")]),

        // App and port plumbing
        new(
            "forward-list",
            "App and port plumbing",
            "app_ports",
            "List active ADB host-to-device port forwards.",
            ActionEffectNames.ReadOnly,
            TargetsDevice: true,
            RequiresDevice: true,
            OutputShapeNames.JsonEnvelope,
            ["forward-list"]),
        new(
            "forward",
            "App and port plumbing",
            "app_ports",
            "Forward a host endpoint to a device endpoint over ADB.",
            ActionEffectNames.HighImpact,
            TargetsDevice: true,
            RequiresDevice: true,
            OutputShapeNames.JsonEnvelope,
            ["forward --local <adb-endpoint> --remote <adb-endpoint> [--no-rebind]"],
            SideEffects: ["Creates host-to-device ADB port forward"],
            Options:
            [
                new("local", ValuePlaceholder: "<adb-endpoint>", Required: true, Description: "Host endpoint (for example tcp:9222)."),
                new("remote", ValuePlaceholder: "<adb-endpoint>", Required: true, Description: "Device endpoint (for example localabstract:devtools)."),
                new("no-rebind", IsFlag: true, Description: "Fail if the local endpoint is already forwarded.")
            ]),
        new(
            "forward-remove",
            "App and port plumbing",
            "app_ports",
            "Remove a host-to-device ADB port forward.",
            ActionEffectNames.HighImpact,
            TargetsDevice: true,
            RequiresDevice: true,
            OutputShapeNames.JsonEnvelope,
            ["forward-remove --local <adb-endpoint>"],
            SideEffects: ["Removes host-to-device ADB port forward"],
            Options: [new("local", ValuePlaceholder: "<adb-endpoint>", Required: true, Description: "Local endpoint to remove.")]),
        new(
            "reverse-list",
            "App and port plumbing",
            "app_ports",
            "List active ADB device-to-host reverse forwards.",
            ActionEffectNames.ReadOnly,
            TargetsDevice: true,
            RequiresDevice: true,
            OutputShapeNames.JsonEnvelope,
            ["reverse-list"]),
        new(
            "reverse",
            "App and port plumbing",
            "app_ports",
            "Reverse-forward a device endpoint to a host endpoint over ADB.",
            ActionEffectNames.HighImpact,
            TargetsDevice: true,
            RequiresDevice: true,
            OutputShapeNames.JsonEnvelope,
            ["reverse --remote <adb-endpoint> --local <adb-endpoint> [--no-rebind]"],
            SideEffects: ["Creates device-to-host ADB reverse forward"],
            Options:
            [
                new("remote", ValuePlaceholder: "<adb-endpoint>", Required: true, Description: "Device endpoint (for example tcp:8080)."),
                new("local", ValuePlaceholder: "<adb-endpoint>", Required: true, Description: "Host endpoint (for example tcp:8080)."),
                new("no-rebind", IsFlag: true, Description: "Fail if the remote endpoint is already reversed.")
            ]),
        new(
            "reverse-remove",
            "App and port plumbing",
            "app_ports",
            "Remove a device-to-host ADB reverse forward.",
            ActionEffectNames.HighImpact,
            TargetsDevice: true,
            RequiresDevice: true,
            OutputShapeNames.JsonEnvelope,
            ["reverse-remove --remote <adb-endpoint>"],
            SideEffects: ["Removes device-to-host ADB reverse forward"],
            Options: [new("remote", ValuePlaceholder: "<adb-endpoint>", Required: true, Description: "Remote endpoint to remove.")]),
        new(
            "start-app",
            "App and port plumbing",
            "app_ports",
            "Launch an Android application package or specific activity.",
            ActionEffectNames.AppOrDeviceChange,
            TargetsDevice: true,
            RequiresDevice: true,
            OutputShapeNames.JsonEnvelope,
            ["start-app --package <app.id> [--activity <activity>] [--wait]"],
            SideEffects: ["Launches Android activity on device"],
            Options:
            [
                new("package", ValuePlaceholder: "<app.id>", Required: true, Description: "Android package name."),
                new("activity", ValuePlaceholder: "<activity>", Description: "Optional activity name."),
                new("wait", IsFlag: true, Description: "Wait for launch completion.")
            ]),
        new(
            "start-uri",
            "App and port plumbing",
            "app_ports",
            "Launch an Android intent URI.",
            ActionEffectNames.HighImpact,
            TargetsDevice: true,
            RequiresDevice: true,
            OutputShapeNames.JsonEnvelope,
            ["start-uri --uri <uri> [--package <app.id>] [--activity <activity>] [--action android.intent.action.VIEW] [--wait]"],
            SideEffects: ["Dispatches Android URI intent on device"],
            Options:
            [
                new("uri", ValuePlaceholder: "<uri>", Required: true, Description: "Intent URI to launch."),
                new("package", ValuePlaceholder: "<app.id>", Description: "Optional target package name."),
                new("activity", ValuePlaceholder: "<activity>", Description: "Optional target activity."),
                new("action", ValuePlaceholder: "<intent-action>", Description: "Intent action string."),
                new("wait", IsFlag: true, Description: "Wait for launch completion.")
            ]),
        new(
            "force-stop",
            "App and port plumbing",
            "app_ports",
            "Force-stop an Android application package.",
            ActionEffectNames.HighImpact,
            TargetsDevice: true,
            RequiresDevice: true,
            OutputShapeNames.JsonEnvelope,
            ["force-stop --package <app.id>"],
            SideEffects: ["Terminates app process on device"],
            Options: [new("package", ValuePlaceholder: "<app.id>", Required: true, Description: "Android package name.")]),
        new(
            "clear",
            "App and port plumbing",
            "app_ports",
            "Clear application data and state for a package.",
            ActionEffectNames.HighImpact,
            TargetsDevice: true,
            RequiresDevice: true,
            OutputShapeNames.JsonEnvelope,
            ["clear --package <app.id> (alias: clear-app)"],
            Aliases: ["clear-app"],
            SideEffects: ["Deletes app local storage and caches on device"],
            Options: [new("package", ValuePlaceholder: "<app.id>", Required: true, Description: "Android package name.")]),
        new(
            "wait-for-activity",
            "App and port plumbing",
            "app_ports",
            "Wait until the specified activity or pattern is in the foreground.",
            ActionEffectNames.ReadOnly,
            TargetsDevice: true,
            RequiresDevice: true,
            OutputShapeNames.JsonEnvelope,
            ["wait-for-activity --activity <activity-or-pattern> [--timeout-sec 15]"],
            Options:
            [
                new("activity", ValuePlaceholder: "<activity-or-pattern>", Required: true, Description: "Activity name or pattern."),
                new("timeout-sec", ValuePlaceholder: "<seconds>", Description: "Wait timeout in seconds.", DefaultValue: "15")
            ]),
        new(
            "wait-for-not-activity",
            "App and port plumbing",
            "app_ports",
            "Wait until the specified activity or pattern leaves the foreground.",
            ActionEffectNames.ReadOnly,
            TargetsDevice: true,
            RequiresDevice: true,
            OutputShapeNames.JsonEnvelope,
            ["wait-for-not-activity --activity <activity-or-pattern> [--timeout-sec 15]"],
            Options:
            [
                new("activity", ValuePlaceholder: "<activity-or-pattern>", Required: true, Description: "Activity name or pattern."),
                new("timeout-sec", ValuePlaceholder: "<seconds>", Description: "Wait timeout in seconds.", DefaultValue: "15")
            ]),
        new(
            "is-app-installed",
            "App and port plumbing",
            "app_ports",
            "Check whether an Android package is installed on the device.",
            ActionEffectNames.ReadOnly,
            TargetsDevice: true,
            RequiresDevice: true,
            OutputShapeNames.JsonEnvelope,
            ["is-app-installed --package <app.id>"],
            Options: [new("package", ValuePlaceholder: "<app.id>", Required: true, Description: "Android package name.")]),
        new(
            "list-installed-packages",
            "App and port plumbing",
            "app_ports",
            "List installed Android packages on the device.",
            ActionEffectNames.ReadOnly,
            TargetsDevice: true,
            RequiresDevice: true,
            OutputShapeNames.JsonEnvelope,
            ["list-installed-packages [--third-party]"],
            Options: [new("third-party", IsFlag: true, Description: "List only third-party packages.")]),
        new(
            "grant-permission",
            "App and port plumbing",
            "app_ports",
            "Grant a runtime Android permission to a package.",
            ActionEffectNames.HighImpact,
            TargetsDevice: true,
            RequiresDevice: true,
            OutputShapeNames.JsonEnvelope,
            ["grant-permission --package <app.id> --permission <permission>"],
            SideEffects: ["Modifies app runtime permission grant on device"],
            Options:
            [
                new("package", ValuePlaceholder: "<app.id>", Required: true, Description: "Android package name."),
                new("permission", ValuePlaceholder: "<permission>", Required: true, Description: "Android permission name.")
            ]),
        new(
            "revoke-permission",
            "App and port plumbing",
            "app_ports",
            "Revoke a runtime Android permission from a package.",
            ActionEffectNames.HighImpact,
            TargetsDevice: true,
            RequiresDevice: true,
            OutputShapeNames.JsonEnvelope,
            ["revoke-permission --package <app.id> --permission <permission>"],
            SideEffects: ["Revokes app runtime permission grant on device"],
            Options:
            [
                new("package", ValuePlaceholder: "<app.id>", Required: true, Description: "Android package name."),
                new("permission", ValuePlaceholder: "<permission>", Required: true, Description: "Android permission name.")
            ]),

        // Inspect, interact, and capture
        new(
            "screen-state",
            "Inspect, interact, and capture",
            "inspect_capture",
            "Capture current device UI hierarchy and screen-state snapshot.",
            ActionEffectNames.ReadOnly,
            TargetsDevice: true,
            RequiresDevice: true,
            OutputShapeNames.JsonEnvelope,
            ["screen-state"]),
        new(
            "inspect",
            "Inspect, interact, and capture",
            "inspect_capture",
            "Open a stateful JSONL stdin/stdout inspection and control session.",
            ActionEffectNames.AppOrDeviceChange,
            TargetsDevice: true,
            RequiresDevice: true,
            OutputShapeNames.JsonlSession,
            ["inspect"],
            SideEffects: ["Executes interactive JSONL session commands on device", "Writes session-replay.json and session-timeline.jsonl"],
            Options: [.. ActionPolicyOptions]),
        new(
            "discover",
            "Inspect, interact, and capture",
            "inspect_capture",
            "Explore visible real-device UI state on a bounded budget and emit scenario candidates.",
            ActionEffectNames.AppOrDeviceChange,
            TargetsDevice: true,
            RequiresDevice: true,
            OutputShapeNames.JsonEnvelope,
            ["discover --package <app.id> [--activity <activity>] [--budget 5m] [--max-actions 25] [--max-depth 2] [--allow-text <patterns>] [--deny-text <patterns>]"],
            SideEffects: ["Launches and taps UI elements in target package", "Writes discovery and replay artifacts"],
            Options:
            [
                new("package", ValuePlaceholder: "<app.id>", Required: true, Description: "Target Android package name."),
                new("activity", ValuePlaceholder: "<activity>", Description: "Optional initial activity."),
                new("budget", ValuePlaceholder: "<duration>", Description: "Discovery time budget.", DefaultValue: "5m"),
                new("max-actions", ValuePlaceholder: "<n>", Description: "Maximum tap actions to attempt.", DefaultValue: "25"),
                new("max-depth", ValuePlaceholder: "<n>", Description: "Maximum navigation depth.", DefaultValue: "2"),
                new("post-tap-delay-ms", ValuePlaceholder: "<ms>", Description: "Delay after taps before re-reading screen state.", DefaultValue: "500"),
                new("allow-text", ValuePlaceholder: "<patterns>", Description: "Allowed candidate text patterns."),
                new("deny-text", ValuePlaceholder: "<patterns>", Description: "Denied candidate text patterns."),
                new("deny-resource-id", ValuePlaceholder: "<patterns>", Description: "Denied candidate resource-id patterns."),
                new("deny-class", ValuePlaceholder: "<patterns>", Description: "Denied candidate class patterns."),
                new("no-start", IsFlag: true, Description: "Do not launch the target app before exploring."),
                new("wait", IsFlag: true, Description: "Wait for launch completion when starting activity."),
                .. ActionPolicyOptions
            ]),
        new(
            "telemetry-tail",
            "Inspect, interact, and capture",
            "inspect_capture",
            "Snapshot recent LUOTSI_DEVICE_TELEMETRY logcat events.",
            ActionEffectNames.ReadOnly,
            TargetsDevice: true,
            RequiresDevice: true,
            OutputShapeNames.JsonEnvelope,
            ["telemetry-tail [--tail 200]"],
            Options: [new("tail", ValuePlaceholder: "<n>", Description: "Number of recent logcat lines to inspect.", DefaultValue: "200")]),
        new(
            "telemetry-watch",
            "Inspect, interact, and capture",
            "inspect_capture",
            "Collect LUOTSI_DEVICE_TELEMETRY events over a bounded window.",
            ActionEffectNames.ReadOnly,
            TargetsDevice: true,
            RequiresDevice: true,
            OutputShapeNames.JsonEnvelope,
            ["telemetry-watch [--timeout-sec 15]"],
            Options: [new("timeout-sec", ValuePlaceholder: "<seconds>", Description: "Watch window duration in seconds.", DefaultValue: "15")]),
        new(
            "wait-step",
            "Inspect, interact, and capture",
            "inspect_capture",
            "Wait for a named LUOTSI_DEVICE_TELEMETRY step event.",
            ActionEffectNames.ReadOnly,
            TargetsDevice: true,
            RequiresDevice: true,
            OutputShapeNames.JsonEnvelope,
            ["wait-step --step <STEP_NAME> [--timeout-sec 15]"],
            Options:
            [
                new("step", ValuePlaceholder: "<STEP_NAME>", Required: true, Description: "Expected telemetry step name."),
                new("timeout-sec", ValuePlaceholder: "<seconds>", Description: "Timeout in seconds.", DefaultValue: "15")
            ]),
        new(
            "wait-action-ready",
            "Inspect, interact, and capture",
            "inspect_capture",
            "Wait for a named LUOTSI_DEVICE_TELEMETRY action-ready event.",
            ActionEffectNames.ReadOnly,
            TargetsDevice: true,
            RequiresDevice: true,
            OutputShapeNames.JsonEnvelope,
            ["wait-action-ready --action <name> [--step <STEP_NAME>] [--timeout-sec 15]"],
            Options:
            [
                new("action", ValuePlaceholder: "<name>", Required: true, Description: "Expected telemetry action name."),
                new("step", ValuePlaceholder: "<STEP_NAME>", Description: "Optional telemetry step name."),
                new("timeout-sec", ValuePlaceholder: "<seconds>", Description: "Timeout in seconds.", DefaultValue: "15")
            ]),
        new(
            "wait-visible",
            "Inspect, interact, and capture",
            "inspect_capture",
            "Wait until a visible text selector appears on screen.",
            ActionEffectNames.ReadOnly,
            TargetsDevice: true,
            RequiresDevice: true,
            OutputShapeNames.JsonEnvelope,
            ["wait-visible --text <label> [--timeout-sec 15]"],
            Options:
            [
                new("text", ValuePlaceholder: "<label>", Required: true, Description: "Visible UI text to wait for."),
                new("timeout-sec", ValuePlaceholder: "<seconds>", Description: "Timeout in seconds.", DefaultValue: "15")
            ]),
        new(
            "tap-text",
            "Inspect, interact, and capture",
            "inspect_capture",
            "Tap a visible UI element matching the given text.",
            ActionEffectNames.AppOrDeviceChange,
            TargetsDevice: true,
            RequiresDevice: true,
            OutputShapeNames.JsonEnvelope,
            ["tap-text --text <label> [--timeout-sec 15]"],
            SideEffects: ["Sends touch tap input to device"],
            Options:
            [
                new("text", ValuePlaceholder: "<label>", Required: true, Description: "Visible UI text to tap."),
                new("timeout-sec", ValuePlaceholder: "<seconds>", Description: "Wait timeout in seconds.", DefaultValue: "15")
            ]),
        new(
            "tap",
            "Inspect, interact, and capture",
            "inspect_capture",
            "Tap an absolute screen coordinate on the device.",
            ActionEffectNames.AppOrDeviceChange,
            TargetsDevice: true,
            RequiresDevice: true,
            OutputShapeNames.JsonEnvelope,
            ["tap --x <px> --y <px>"],
            SideEffects: ["Sends coordinate touch tap input to device"],
            Options:
            [
                new("x", ValuePlaceholder: "<px>", Required: true, Description: "Horizontal coordinate in pixels."),
                new("y", ValuePlaceholder: "<px>", Required: true, Description: "Vertical coordinate in pixels.")
            ]),
        new(
            "type-text",
            "Inspect, interact, and capture",
            "inspect_capture",
            "Type text input into the currently focused field on the device.",
            ActionEffectNames.HighImpact,
            TargetsDevice: true,
            RequiresDevice: true,
            OutputShapeNames.JsonEnvelope,
            ["type-text --text <value>"],
            SideEffects: ["Sends text input events to focused device field"],
            Options: [new("text", ValuePlaceholder: "<value>", Required: true, Description: "Text to type.")]),
        new(
            "keyevent",
            "Inspect, interact, and capture",
            "inspect_capture",
            "Send an Android key event code to the device.",
            ActionEffectNames.AppOrDeviceChange,
            TargetsDevice: true,
            RequiresDevice: true,
            OutputShapeNames.JsonEnvelope,
            ["keyevent --code <code>"],
            SideEffects: ["Sends Android keyevent input to device"],
            Options: [new("code", ValuePlaceholder: "<code>", Required: true, Description: "Android keycode name or integer.")]),
        new(
            "logcat",
            "Inspect, interact, and capture",
            "inspect_capture",
            "Capture recent raw logcat lines from the device.",
            ActionEffectNames.ReadOnly,
            TargetsDevice: true,
            RequiresDevice: true,
            OutputShapeNames.JsonEnvelope,
            ["logcat [--tail 200]"],
            Options: [new("tail", ValuePlaceholder: "<n>", Description: "Number of recent logcat lines.", DefaultValue: "200")]),
        new(
            "wait-log",
            "Inspect, interact, and capture",
            "inspect_capture",
            "Wait for a logcat line matching a substring.",
            ActionEffectNames.ReadOnly,
            TargetsDevice: true,
            RequiresDevice: true,
            OutputShapeNames.JsonEnvelope,
            ["wait-log --contains <text> [--timeout-sec 15]"],
            Options:
            [
                new("contains", ValuePlaceholder: "<text>", Required: true, Description: "Substring expected in logcat."),
                new("timeout-sec", ValuePlaceholder: "<seconds>", Description: "Timeout in seconds.", DefaultValue: "15")
            ]),
        new(
            "record",
            "Inspect, interact, and capture",
            "inspect_capture",
            "Record the device screen to a host video file using ADB screenrecord.",
            ActionEffectNames.AppOrDeviceChange,
            TargetsDevice: true,
            RequiresDevice: true,
            OutputShapeNames.JsonEnvelope,
            ["record --output <file.mp4> [--time-limit-sec 30]"],
            SideEffects: ["Writes screen recording file on host"],
            Options:
            [
                new("output", ValuePlaceholder: "<file.mp4>", Required: true, Description: "Output MP4 file path."),
                new("time-limit-sec", ValuePlaceholder: "<seconds>", Description: "Maximum recording duration in seconds.", DefaultValue: "30")
            ]),

        // Artifact replay and triage
        new(
            "artifacts",
            "Artifact replay and triage",
            "replay_artifacts",
            "List, inspect, pack, verify, unpack, intake, open, and prune local artifact roots.",
            ActionEffectNames.ReadOnly,
            TargetsDevice: false,
            RequiresDevice: false,
            OutputShapeNames.JsonEnvelope,
            [
                "artifacts list [--artifacts <directory>] [--limit 20]",
                "artifacts prune <directory> [--days <n>] [--max-bytes <n>] [--dry-run | --apply-plan <digest>]",
                "artifacts info (<artifact-root-or-run-id-or-package.zip> | --last [--artifacts <directory>])",
                "artifacts open (<artifact-root-or-run-id> | --last [--artifacts <directory>]) [--dry-run]",
                "artifacts pack <artifact-root-or-run-id> [--output <file.zip>] [--force] [--dry-run] [--redact lab-safe|off|support] [--approve-media-sha256 <hex>]",
                "artifacts verify <artifact.zip> [--output <directory>] [--require-lab-safe] [--sha256 <digest>]",
                "artifacts unpack <artifact.zip> [--output <directory>] [--force] [--dry-run] [--require-lab-safe] [--sha256 <digest>]",
                "artifacts intake <artifact.zip> [--output <directory>] [--force] [--dry-run] [--require-lab-safe] [--sha256 <digest>] [--write-json] [--write-readme] [--open]"
            ],
            Subcommands:
            [
                new("list", "List recent artifact roots and run ids.", ActionEffectNames.ReadOnly, TargetsDevice: false,
                    Options: [new("limit", ValuePlaceholder: "<n>", Description: "Maximum runs to list.", DefaultValue: "20")]),
                new("prune", "Preview local evidence retention or apply a reviewed prune plan.", ActionEffectNames.HighImpact, TargetsDevice: false,
                    PositionalArgs: [new("<directory>", true, "Dedicated local artifact directory to prune.")],
                    Options:
                    [
                        new("days", ValuePlaceholder: "<n>", Description: "Retain runs newer than N whole 24-hour days."),
                        new("max-bytes", ValuePlaceholder: "<n>", Description: "Target maximum retained byte budget."),
                        new("dry-run", IsFlag: true, Description: "Preview retention plan without deleting files."),
                        new("apply-plan", ValuePlaceholder: "<digest>", Description: "Reviewed plan digest authorizing deletion.")
                    ]),
                new("info", "Summarize one artifact root, run id, or package zip without changing files.", ActionEffectNames.ReadOnly, TargetsDevice: false,
                    PositionalArgs: [new("<artifact-root-or-run-id-or-package.zip>", false, "Target root, run id, or zip package.")],
                    Options: [new("last", IsFlag: true, Description: "Select the latest local artifact root.")]),
                new("open", "Refresh and open the local artifact index in a browser or file manager.", ActionEffectNames.AppOrDeviceChange, TargetsDevice: false,
                    PositionalArgs: [new("<artifact-root-or-run-id>", false, "Target artifact root or run id.")],
                    Options:
                    [
                        new("last", IsFlag: true, Description: "Select the latest local artifact root."),
                        new("dry-run", IsFlag: true, Description: "Refresh index and return command without launching browser.")
                    ]),
                new("pack", "Pack an artifact root into a zip with luotsi-artifact-package.json.", ActionEffectNames.AppOrDeviceChange, TargetsDevice: false,
                    PositionalArgs: [new("<artifact-root-or-run-id>", true, "Source artifact root or run id.")],
                    Options:
                    [
                        new("output", ValuePlaceholder: "<file.zip>", Description: "Output zip file path."),
                        new("force", IsFlag: true, Description: "Overwrite an existing output zip."),
                        new("dry-run", IsFlag: true, Description: "Preview manifest and entry count without writing."),
                        new("redact", ValuePlaceholder: "<lab-safe|off|support>", Description: "Package redaction mode."),
                        new("approve-media-sha256", ValuePlaceholder: "<hex>", Description: "Approve one reviewed media file SHA-256 in support export.")
                    ]),
                new("verify", "Validate a packed artifact bundle manifest, entries, redaction mode, and SHA-256.", ActionEffectNames.ReadOnly, TargetsDevice: false,
                    PositionalArgs: [new("<artifact.zip>", true, "Package zip path.")],
                    Options:
                    [
                        new("output", ValuePlaceholder: "<directory>", Description: "Suggested output directory."),
                        new("require-lab-safe", IsFlag: true, Description: "Require lab-safe redaction metadata."),
                        new("sha256", ValuePlaceholder: "<digest>", Description: "Expected package SHA-256 digest.")
                    ]),
                new("unpack", "Extract a packed artifact bundle with zip-slip, manifest, and SHA-256 checks.", ActionEffectNames.AppOrDeviceChange, TargetsDevice: false,
                    PositionalArgs: [new("<artifact.zip>", true, "Package zip path.")],
                    Options:
                    [
                        new("output", ValuePlaceholder: "<directory>", Description: "Destination artifact root directory."),
                        new("force", IsFlag: true, Description: "Overwrite destination files."),
                        new("dry-run", IsFlag: true, Description: "Validate package without writing files."),
                        new("require-lab-safe", IsFlag: true, Description: "Reject unredacted packages before extraction."),
                        new("sha256", ValuePlaceholder: "<digest>", Description: "Expected package SHA-256 digest.")
                    ]),
                new("intake", "Validate and restore a received package zip with optional audit artifacts.", ActionEffectNames.AppOrDeviceChange, TargetsDevice: false,
                    PositionalArgs: [new("<artifact.zip>", true, "Package zip path.")],
                    Options:
                    [
                        new("output", ValuePlaceholder: "<directory>", Description: "Destination artifact root directory."),
                        new("force", IsFlag: true, Description: "Overwrite destination files."),
                        new("dry-run", IsFlag: true, Description: "Validate package without writing files."),
                        new("require-lab-safe", IsFlag: true, Description: "Reject unredacted packages before extraction."),
                        new("sha256", ValuePlaceholder: "<digest>", Description: "Expected package SHA-256 digest."),
                        new("open", IsFlag: true, Description: "Open refreshed index after successful restore."),
                        new("write-json", IsFlag: true, Description: "Persist artifact-intake-summary.json."),
                        new("write-readme", IsFlag: true, Description: "Persist artifact-intake.md.")
                    ])
            ]),
        new(
            "replay",
            "Artifact replay and triage",
            "replay_artifacts",
            "Build, validate, open, summarize, timeline, scrub, graph, cluster, search, and draft from replay bundles.",
            ActionEffectNames.ReadOnly,
            TargetsDevice: false,
            RequiresDevice: false,
            OutputShapeNames.JsonEnvelopeOrRaw,
            [
                "replay summarize --artifacts <artifact-root> [--format json|jsonl]",
                "replay capsule --artifacts <artifact-root> [--write-readme] [--write-json]",
                "replay timeline --artifacts <artifact-root> [--failures] [--type <event-type>] [--contains <text>] [--since <timestamp>] [--until <timestamp>] [--context <n>] [--limit 200] [--format json|jsonl] [--write-json] [--write-jsonl] [--write-markdown]",
                "replay scrub --artifacts <artifact-root> [--failures] [--source-path <timeline-path>] [--sequence <n>] [--context <n>] [--write-json] [--write-markdown]",
                "replay graph --artifacts <artifact-root> [--failed] [--node-kind <kind>] [--edge-kind <kind>] [--action <text>] [--selector <text>] [--contains <text>] [--insight <kind>] [--severity info|warning|error] [--evidence <kind>] [--fact <text>] [--node <id> --depth 1] [--limit 200] [--format json|jsonl] [--write-json] [--write-jsonl] [--write-markdown]",
                "replay cluster --artifacts <artifact-root> [--write-json] [--write-markdown]",
                "replay packet (--artifacts <artifact-root> | --last [--artifacts <directory>]) [--check]",
                "replay open (--artifacts <artifact-root> | --last [--artifacts <directory>]) [--dry-run] [--write-json] [--write-markdown]",
                "replay scenario-draft --artifacts <artifact-root> [--output <scenario.json>|--file <scenario.json>] [--name <name>] [--validate] [--write-json] [--write-markdown]",
                "replay search --artifacts <artifact-root> --contains <text> [--limit 50]",
                "replay demo [--artifacts <parent-directory>] [--human]"
            ],
            Subcommands:
            [
                new("demo", "Create an offline replay demo comparing recorded failure and synthetic pass.", ActionEffectNames.AppOrDeviceChange, TargetsDevice: false),
                new("open", "Refresh replay index, emit front-door triage summary, and optionally launch index.html.", ActionEffectNames.AppOrDeviceChange, TargetsDevice: false,
                    Options:
                    [
                        new("last", IsFlag: true, Description: "Use the latest local artifact root."),
                        new("dry-run", IsFlag: true, Description: "Do not launch local browser."),
                        new("write-json", IsFlag: true, Description: "Write replay-open-summary.json and run-summary.json."),
                        new("write-markdown", IsFlag: true, Description: "Write replay-open.md and run-summary.md.")
                    ]),
                new("packet", "Write or validate run-summary.json and run-summary.md triage packet.", ActionEffectNames.AppOrDeviceChange, TargetsDevice: false,
                    Aliases: ["triage"],
                    Options:
                    [
                        new("last", IsFlag: true, Description: "Use the latest local artifact root."),
                        new("check", IsFlag: true, Description: "Validate existing run-summary packet without rewriting."),
                        new("strict", ValuePlaceholder: "<policy.json>", Description: "Enforce strict UI visibility evidence gate policy.")
                    ]),
                new("summarize", "Summarize replay sessions and failure capsules from an artifact root.", ActionEffectNames.ReadOnly, TargetsDevice: false,
                    OutputShape: OutputShapeNames.JsonEnvelopeOrRaw,
                    Options: [new("format", ValuePlaceholder: "<json|jsonl>", Description: "Raw machine output mode without command envelope.")]),
                new("capsule", "Build compact replay capsule summary and artifact manifest.", ActionEffectNames.ReadOnly, TargetsDevice: false,
                    Options:
                    [
                        new("write-readme", IsFlag: true, Description: "Write replay-capsule.md."),
                        new("write-json", IsFlag: true, Description: "Write replay-capsule-summary.json.")
                    ]),
                new("timeline", "Query ordered session-timeline.jsonl events.", ActionEffectNames.ReadOnly, TargetsDevice: false,
                    OutputShape: OutputShapeNames.JsonEnvelopeOrRaw,
                    Options:
                    [
                        .. ReplayTimelineFilterOptions,
                        new("format", ValuePlaceholder: "<json|jsonl>", Description: "Raw machine output mode without command envelope."),
                        new("write-json", IsFlag: true, Description: "Write normalized timeline JSON."),
                        new("write-jsonl", IsFlag: true, Description: "Write normalized timeline JSONL."),
                        new("write-markdown", IsFlag: true, Description: "Write replay-timeline.md.")
                    ]),
                new("scrub", "Return focused previous/current/next timeline scrub view.", ActionEffectNames.ReadOnly, TargetsDevice: false,
                    Options:
                    [
                        .. ReplayTimelineFilterOptions,
                        new("write-json", IsFlag: true, Description: "Write replay-scrub.json."),
                        new("write-markdown", IsFlag: true, Description: "Write replay-scrub.md.")
                    ]),
                new("graph", "Build or query semantic replay graph over sessions, failures, selectors, and evidence.", ActionEffectNames.ReadOnly, TargetsDevice: false,
                    OutputShape: OutputShapeNames.JsonEnvelopeOrRaw,
                    Options:
                    [
                        new("failed", IsFlag: true, Description: "Focus subgraph on failure nodes."),
                        new("node-kind", ValuePlaceholder: "<kind>", Description: "Filter graph by node kind."),
                        new("edge-kind", ValuePlaceholder: "<kind>", Description: "Filter graph by edge kind."),
                        new("action", ValuePlaceholder: "<text>", Description: "Filter graph by action text."),
                        new("selector", ValuePlaceholder: "<text>", Description: "Filter graph by selector text."),
                        new("contains", ValuePlaceholder: "<text>", Description: "Filter graph nodes/edges containing text."),
                        new("insight", ValuePlaceholder: "<kind>", Description: "Filter graph insights by kind."),
                        new("severity", ValuePlaceholder: "<info|warning|error>", Description: "Filter graph insights by severity."),
                        new("evidence", ValuePlaceholder: "<kind>", Description: "Filter graph by evidence kind."),
                        new("fact", ValuePlaceholder: "<text>", Description: "Filter graph by fact predicate/text."),
                        new("node", ValuePlaceholder: "<id>", Description: "Focus subgraph around a node id."),
                        new("depth", ValuePlaceholder: "<n>", Description: "Traversal depth around --node.", DefaultValue: "1"),
                        new("limit", ValuePlaceholder: "<n>", Description: "Maximum nodes/edges to return.", DefaultValue: "200"),
                        new("format", ValuePlaceholder: "<json|jsonl>", Description: "Raw machine output mode without command envelope."),
                        new("write-json", IsFlag: true, Description: "Write replay-graph.json."),
                        new("write-jsonl", IsFlag: true, Description: "Write replay-graph.jsonl."),
                        new("write-markdown", IsFlag: true, Description: "Write replay-graph.md.")
                    ]),
                new("cluster", "Cluster failed replay bundles by normalized failure shape.", ActionEffectNames.ReadOnly, TargetsDevice: false,
                    Options:
                    [
                        new("min-count", ValuePlaceholder: "<n>", Description: "Minimum session count per cluster.", DefaultValue: "1"),
                        new("similarity", ValuePlaceholder: "<same_failure_shape|likely_same_cause|same_bucket>", Description: "Cluster similarity level."),
                        new("contains", ValuePlaceholder: "<text>", Description: "Filter clusters containing text."),
                        new("write-json", IsFlag: true, Description: "Write replay-clusters.json."),
                        new("write-markdown", IsFlag: true, Description: "Write replay-clusters.md.")
                    ]),
                new("scenario-draft", "Convert inspect/replay events into a review-required starter scenario.", ActionEffectNames.AppOrDeviceChange, TargetsDevice: false,
                    Aliases: ["draft-scenario"],
                    Options:
                    [
                        new("output", ValuePlaceholder: "<scenario.json>", Description: "Output scenario path."),
                        new("file", ValuePlaceholder: "<scenario.json>", Description: "Alias for --output."),
                        new("name", ValuePlaceholder: "<name>", Description: "Scenario name."),
                        new("validate", IsFlag: true, Description: "Run static scenario validation on the generated draft."),
                        new("write-json", IsFlag: true, Description: "Write scenario-draft-summary.json."),
                        new("write-markdown", IsFlag: true, Description: "Write scenario-draft.md.")
                    ]),
                new("search", "Search replay timelines and text-like artifacts for a query substring.", ActionEffectNames.ReadOnly, TargetsDevice: false,
                    Options:
                    [
                        new("contains", ValuePlaceholder: "<text>", Description: "Case-insensitive search substring."),
                        new("text", ValuePlaceholder: "<text>", Description: "Alias for --contains."),
                        new("query", ValuePlaceholder: "<text>", Description: "Alias for --contains."),
                        new("limit", ValuePlaceholder: "<n>", Description: "Maximum matching lines.", DefaultValue: "50")
                    ])
            ]),

        // Install and update
        new(
            "commands",
            "Install and update",
            "install_update",
            "Emit machine-readable command registry metadata, effect classes, options, and output contracts.",
            ActionEffectNames.ReadOnly,
            TargetsDevice: false,
            RequiresDevice: false,
            OutputShapeNames.JsonEnvelope,
            ["commands [--family <name>] [--command <name>]"],
            Options:
            [
                new("family", ValuePlaceholder: "<name>", Description: "Filter discovered commands by family name or family id."),
                new("command", ValuePlaceholder: "<name>", Description: "Filter discovered commands to a single canonical command or alias.")
            ]),
        new(
            "help",
            "Install and update",
            "install_update",
            "Show CLI help or topic-specific command usage guidance.",
            ActionEffectNames.ReadOnly,
            TargetsDevice: false,
            RequiresDevice: false,
            OutputShapeNames.Text,
            ["help [<topic>]"],
            PositionalArgs: [new("[<topic>]", false, "Optional help topic or command name.")]),
        new(
            "quickstart",
            "Install and update",
            "install_update",
            "Generate a structured five-minute onboarding plan and evaluation proof checklist.",
            ActionEffectNames.ReadOnly,
            TargetsDevice: false,
            RequiresDevice: false,
            OutputShapeNames.JsonEnvelope,
            ["quickstart [--device <adb serial>] [--package <app.id>] [--artifacts <directory>] [--write-json] [--write-markdown]"],
            Options:
            [
                new("package", ValuePlaceholder: "<app.id>", Description: "Optional target package name."),
                new("path", ValuePlaceholder: "<scenarios>", Description: "Optional scenario directory path."),
                new("file", ValuePlaceholder: "<scenario.json>", Description: "Optional scenario file path."),
                new("write-json", IsFlag: true, Description: "Persist quickstart-plan.json and evaluation-proof-pack.json."),
                new("write-markdown", IsFlag: true, Description: "Persist quickstart-plan.md and evaluation-proof-pack.md.")
            ]),
        new(
            "quickstart-verify",
            "Install and update",
            "install_update",
            "Group quickstart proof checks into ready, blocked, and artifact-gated checks.",
            ActionEffectNames.ReadOnly,
            TargetsDevice: false,
            RequiresDevice: false,
            OutputShapeNames.JsonEnvelope,
            ["quickstart-verify [--device <adb serial>] [--package <app.id>] [--artifacts <directory>]"],
            Options:
            [
                new("package", ValuePlaceholder: "<app.id>", Description: "Optional target package name."),
                new("path", ValuePlaceholder: "<scenarios>", Description: "Optional scenario directory path."),
                new("file", ValuePlaceholder: "<scenario.json>", Description: "Optional scenario file path.")
            ]),
        new(
            "version",
            "Install and update",
            "install_update",
            "Return runtime, installed tag, install root, and bundled asset metadata.",
            ActionEffectNames.ReadOnly,
            TargetsDevice: false,
            RequiresDevice: false,
            OutputShapeNames.JsonEnvelope,
            ["version"]),
        new(
            "update",
            "Install and update",
            "install_update",
            "Re-run the recorded release installer to update Luotsi.",
            ActionEffectNames.HighImpact,
            TargetsDevice: false,
            RequiresDevice: false,
            OutputShapeNames.JsonEnvelope,
            ["update [--version <tag>] [--channel stable|prerelease] [--dry-run] [--detach]"],
            SideEffects: ["Replaces installed Luotsi runtime files when not in --dry-run"],
            Options:
            [
                new("version", ValuePlaceholder: "<tag>", Description: "Explicit release tag (for example v0.1.0-rc.4)."),
                new("channel", ValuePlaceholder: "<stable|prerelease>", Description: "Release channel.", DefaultValue: "stable"),
                new("dry-run", IsFlag: true, Description: "Inspect installer command without executing update."),
                new("detach", IsFlag: true, Description: "Launch detached updater process (required on Windows non-dry-run).")
            ]),

        // Scenarios and CI reports
        new(
            "journey-intake",
            "Scenarios and CI reports",
            "scenarios_ci",
            "Create, validate, and draft scenarios from non-executable Android CLI Journey intake handoffs.",
            ActionEffectNames.ReadOnly,
            TargetsDevice: false,
            RequiresDevice: false,
            OutputShapeNames.JsonEnvelope,
            [
                "journey-intake init [--output <journey-intake.json>] [--name <name>] [--package <app.id>] [--activity <activity>] [--device <serial>] [--device-query <query>] [--scenario <scenario.json>] [--artifacts <directory>] [--run-artifacts <directory>] [--write-markdown] [--force]",
                "journey-intake validate --file <journey-intake.json>",
                "journey-intake draft-scenario --file <journey-intake.json> --output <scenario.json> [--force]"
            ],
            Subcommands:
            [
                new("init", "Write a non-executable luotsi-journey-intake.v1 handoff file.", ActionEffectNames.AppOrDeviceChange, TargetsDevice: false,
                    Options:
                    [
                        new("output", ValuePlaceholder: "<journey-intake.json>", Description: "Output intake JSON path."),
                        new("file", ValuePlaceholder: "<journey-intake.json>", Description: "Alias for --output."),
                        new("name", ValuePlaceholder: "<name>", Description: "Journey intake name."),
                        new("package", ValuePlaceholder: "<app.id>", Description: "Target Android package name."),
                        new("activity", ValuePlaceholder: "<activity>", Description: "Target Android activity."),
                        new("scenario", ValuePlaceholder: "<scenario.json>", Description: "Planned drafted scenario path."),
                        new("scenario-file", ValuePlaceholder: "<scenario.json>", Description: "Alias for --scenario."),
                        new("run-artifacts", ValuePlaceholder: "<directory>", Description: "Planned run artifact root."),
                        new("write-markdown", IsFlag: true, Description: "Also write journey-intake.md."),
                        new("write-readme", IsFlag: true, Description: "Rejected alias; journey-intake init requires --write-markdown."),
                        new("force", IsFlag: true, Description: "Overwrite existing intake files."),
                        new("overwrite", IsFlag: true, Description: "Alias for --force.")
                    ]),
                new("validate", "Validate a luotsi-journey-intake.v1 JSON file.", ActionEffectNames.ReadOnly, TargetsDevice: false,
                    Options: [new("file", ValuePlaceholder: "<journey-intake.json>", Required: true, Description: "Intake JSON file path.")]),
                new("draft-scenario", "Draft a review-required scenario skeleton from a validated intake file.", ActionEffectNames.AppOrDeviceChange, TargetsDevice: false,
                    Options:
                    [
                        new("file", ValuePlaceholder: "<journey-intake.json>", Required: true, Description: "Validated intake JSON path."),
                        new("output", ValuePlaceholder: "<scenario.json>", Description: "Output scenario path."),
                        new("scenario", ValuePlaceholder: "<scenario.json>", Description: "Alias for --output."),
                        new("scenario-file", ValuePlaceholder: "<scenario.json>", Description: "Alias for --output."),
                        new("force", IsFlag: true, Description: "Overwrite an existing scenario file."),
                        new("overwrite", IsFlag: true, Description: "Alias for --force.")
                    ])
            ]),
        new(
            "scenario-init",
            "Scenarios and CI reports",
            "scenarios_ci",
            "Generate a starter scenario JSON playbook with metadata, setup, steps, and teardown.",
            ActionEffectNames.AppOrDeviceChange,
            TargetsDevice: false,
            RequiresDevice: false,
            OutputShapeNames.JsonEnvelope,
            ["scenario-init [--file <scenario.json>] [--name <name>] [--package <app.id>] [--activity <activity>] [--width <px>] [--height <px>] [--orientation <name>] [--force]"],
            SideEffects: ["Writes starter scenario JSON file"],
            Options:
            [
                new("file", ValuePlaceholder: "<scenario.json>", Description: "Output scenario file path.", DefaultValue: "scenarios/smoke.json"),
                new("output", ValuePlaceholder: "<scenario.json>", Description: "Alias for --file."),
                new("name", ValuePlaceholder: "<name>", Description: "Scenario display name."),
                new("package", ValuePlaceholder: "<app.id>", Description: "Target Android package name."),
                new("activity", ValuePlaceholder: "<activity>", Description: "Target Android activity."),
                new("model", ValuePlaceholder: "<model>", Description: "Target device model metadata."),
                new("android-release", ValuePlaceholder: "<release>", Description: "Target Android release metadata."),
                new("sdk", ValuePlaceholder: "<sdk>", Description: "Target Android SDK level metadata."),
                new("width", ValuePlaceholder: "<px>", Description: "Target screen width metadata."),
                new("height", ValuePlaceholder: "<px>", Description: "Target screen height metadata."),
                new("orientation", ValuePlaceholder: "<name>", Description: "Target screen orientation metadata."),
                new("force", IsFlag: true, Description: "Overwrite existing scenario file."),
                new("overwrite", IsFlag: true, Description: "Alias for --force.")
            ]),
        new(
            "scenario-list",
            "Scenarios and CI reports",
            "scenarios_ci",
            "Discover scenario files and summarize matched names, tags, and actions.",
            ActionEffectNames.ReadOnly,
            TargetsDevice: false,
            RequiresDevice: false,
            OutputShapeNames.JsonEnvelope,
            ["scenario-list --path <scenario-file-or-directory-or-glob> [--include-tag <tag>] [--exclude-tag <tag>] [--name <text>] [--action <action>]"],
            Options:
            [
                new("path", ValuePlaceholder: "<scenario-file-or-directory-or-glob>", Description: "Scenario file, directory, or glob pattern."),
                new("file", ValuePlaceholder: "<scenario.json>", Description: "Single scenario file path."),
                .. ScenarioFilterOptions
            ]),
        new(
            "scenario-validate",
            "Scenarios and CI reports",
            "scenarios_ci",
            "Validate one or many scenario files statically without creating a device host.",
            ActionEffectNames.ReadOnly,
            TargetsDevice: false,
            RequiresDevice: false,
            OutputShapeNames.JsonEnvelope,
            ["scenario-validate (--file <scenario.json> | --path <scenario-file-or-directory-or-glob>) [--events-jsonl <file>] [--report-json <file>] [--report-junit <file>]"],
            Options:
            [
                new("file", ValuePlaceholder: "<scenario.json>", Description: "Scenario file path."),
                new("path", ValuePlaceholder: "<scenario-file-or-directory-or-glob>", Description: "Scenario file, directory, or glob pattern."),
                .. ScenarioFilterOptions,
                new("events-jsonl", ValuePlaceholder: "<file>", Description: "Write JSONL scenario lifecycle events."),
                new("report-json", ValuePlaceholder: "<file>", Description: "Write JSON validation report."),
                new("report-junit", ValuePlaceholder: "<file>", Description: "Write JUnit XML validation report."),
                new("progress", ValuePlaceholder: "<auto|line|plain|quiet|jsonl>", Description: "Stderr progress stream mode.")
            ]),
        new(
            "scenario-explain",
            "Scenarios and CI reports",
            "scenarios_ci",
            "Summarize scenario metadata, lifecycle step counts, actions, and suggested commands.",
            ActionEffectNames.ReadOnly,
            TargetsDevice: false,
            RequiresDevice: false,
            OutputShapeNames.JsonEnvelope,
            ["scenario-explain --file <scenario.json>"],
            Options: [new("file", ValuePlaceholder: "<scenario.json>", Required: true, Description: "Scenario file path.")]),
        new(
            "run",
            "Scenarios and CI reports",
            "scenarios_ci",
            "Execute or dry-run/validate one or many Android automation scenario playbooks.",
            ActionEffectNames.AppOrDeviceChange,
            TargetsDevice: true,
            RequiresDevice: true,
            OutputShapeNames.JsonEnvelope,
            [
                "run --file <scenario.json> [--validate-only] [--claim-device] [--owner <name>] [--ttl-sec 3600] [--claim-wait-sec 60] [--device-pool <pool>] [--require-capabilities <csv>] [--no-require-device-ready] [--device-ready-timeout-sec 15] [--package <app.id>] [--ci-policy off|advisory|enforced] [--device-health-window-days 30] [--retry-budget 2] [--pass-threshold 2] [--events-jsonl <file>] [--report-json <file>] [--report-junit <file>] [--capture-on failure|never] [--attach-artifacts never|on-failure|always] [--progress auto|line|plain|quiet|jsonl] [--output-dir <directory>]",
                "run --path <scenario-file-or-directory-or-glob> [--dry-run|--validate-only] [--claim-device] [--owner <name>] [--ttl-sec 3600] [--claim-wait-sec 60] [--device-pool <pool>] [--require-capabilities <csv>] [--no-require-device-ready] [--device-ready-timeout-sec 15] [--package <app.id>] [--ci-policy off|advisory|enforced] [--device-health-window-days 30] [--retry-budget 2] [--pass-threshold 2] [--events-jsonl <file>] [--report-json <file>] [--report-junit <file>] [--capture-on failure|never] [--attach-artifacts never|on-failure|always] [--progress auto|line|plain|quiet|jsonl] [--output-dir <directory>] [--include-tag <tag>] [--exclude-tag <tag>] [--name <text>] [--action <action>] [--shard-count <n> --shard-index <zero-based>] [--shard-strategy index|hash]"
            ],
            SideEffects: ["Executes scenario steps on device", "Writes run artifacts and reports"],
            Options:
            [
                new("file", ValuePlaceholder: "<scenario.json>", Description: "Single scenario file path."),
                new("path", ValuePlaceholder: "<scenario-file-or-directory-or-glob>", Description: "Scenario file, directory, or glob pattern."),
                .. ScenarioFilterOptions,
                new("dry-run", IsFlag: true, Description: "Filter and shard --path selection without validating or executing."),
                new("validate-only", IsFlag: true, Description: "Validate scenario(s) without creating a device host."),
                new("claim-device", IsFlag: true, Description: "Claim a host-side lab lease for the selected device during execution."),
                new("owner", ValuePlaceholder: "<name>", Description: "Lease owner name for --claim-device."),
                new("ttl-sec", ValuePlaceholder: "<seconds>", Description: "Lease TTL in seconds for --claim-device.", DefaultValue: "3600"),
                new("claim-wait-sec", ValuePlaceholder: "<seconds>", Description: "Queue wait timeout in seconds for --claim-device.", DefaultValue: "0"),
                new("no-require-device-ready", IsFlag: true, Description: "Skip wait-for-device readiness check before execution."),
                new("device-ready-timeout-sec", ValuePlaceholder: "<seconds>", Description: "Device readiness timeout in seconds.", DefaultValue: "15"),
                new("package", ValuePlaceholder: "<app.id>", Description: "Override target Android package name."),
                new("ci-policy", ValuePlaceholder: "<off|advisory|enforced>", Description: "CI disposition policy evaluation mode.", DefaultValue: "advisory"),
                new("device-health-window-days", ValuePlaceholder: "<days>", Description: "Rolling device health window in days.", DefaultValue: "30"),
                new("retry-budget", ValuePlaceholder: "<n>", Description: "Infrastructure failure count before auto-quarantine.", DefaultValue: "2"),
                new("pass-threshold", ValuePlaceholder: "<n>", Description: "Clean run passes required for auto-quarantined recovery.", DefaultValue: "2"),
                new("events-jsonl", ValuePlaceholder: "<file>", Description: "Write JSONL scenario lifecycle events."),
                new("report-json", ValuePlaceholder: "<file>", Description: "Write JSON run report."),
                new("report-junit", ValuePlaceholder: "<file>", Description: "Write JUnit XML run report."),
                new("capture-on", ValuePlaceholder: "<failure|never>", Description: "Failure artifact capture policy.", DefaultValue: "failure"),
                new("attach-artifacts", ValuePlaceholder: "<never|on-failure|always>", Description: "Report artifact attachment policy.", DefaultValue: "on-failure"),
                new("progress", ValuePlaceholder: "<auto|line|plain|quiet|jsonl>", Description: "Stderr progress stream mode.", DefaultValue: "auto"),
                new("shard-count", ValuePlaceholder: "<n>", Description: "Total shard count for parallel catalog runs."),
                new("shard-index", ValuePlaceholder: "<zero-based>", Description: "Zero-based shard index."),
                new("shard-strategy", ValuePlaceholder: "<index|hash>", Description: "Scenario sharding strategy.", DefaultValue: "index"),
                .. ActionPolicyOptions
            ])
    ];
}
