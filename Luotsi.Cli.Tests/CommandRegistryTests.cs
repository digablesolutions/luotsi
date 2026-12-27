using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using Luotsi.Cli.Cli;
using Luotsi.Cli.Cli.Registry;
using Luotsi.Cli.Cli.Routing;
using Luotsi.Cli.Models;
using Luotsi.Cli.View.Contracts;
using Xunit;

namespace Luotsi.Cli.Tests;

public sealed partial class CommandRegistryTests
{
    [Fact]
    public void ValidateRegistry_Passes_With_Zero_Errors_And_No_Duplicate_Or_Conflicting_Definitions()
    {
        var validationErrors = CommandRegistryValidator.ValidateRegistry();
        Assert.Empty(validationErrors);

        var canonicalNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var topLevelTokens = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var optionIsFlag = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

        void RecordOptions(IReadOnlyList<CommandOptionDescriptor> options)
        {
            foreach (var option in options)
            {
                Assert.False(string.IsNullOrWhiteSpace(option.Name));
                if (optionIsFlag.TryGetValue(option.Name, out var existing))
                {
                    Assert.Equal(existing, option.IsFlag);
                }
                else
                {
                    optionIsFlag[option.Name] = option.IsFlag;
                }

                if (!string.IsNullOrWhiteSpace(option.ShortAlias))
                {
                    if (optionIsFlag.TryGetValue(option.ShortAlias, out var existingAlias))
                    {
                        Assert.Equal(existingAlias, option.IsFlag);
                    }
                    else
                    {
                        optionIsFlag[option.ShortAlias] = option.IsFlag;
                    }
                }
            }
        }

        RecordOptions(CommandRegistry.CommonOptions);
        RecordOptions(CommandRegistry.EnvelopeOutputOptions);

        Assert.NotEmpty(CommandRegistry.Commands);
        foreach (var command in CommandRegistry.Commands)
        {
            Assert.True(canonicalNames.Add(command.CanonicalName), $"Duplicate canonical command '{command.CanonicalName}'.");
            Assert.True(topLevelTokens.Add(command.CanonicalName), $"Duplicate top-level token '{command.CanonicalName}'.");
            Assert.True(ActionEffectNames.IsValid(command.EffectClass), $"Invalid effect class '{command.EffectClass}' on '{command.CanonicalName}'.");
            Assert.True(OutputShapeNames.IsValid(command.OutputShape), $"Invalid output shape '{command.OutputShape}' on '{command.CanonicalName}'.");
            Assert.False(string.IsNullOrWhiteSpace(command.Family));
            Assert.False(string.IsNullOrWhiteSpace(command.FamilyId));
            Assert.False(string.IsNullOrWhiteSpace(command.Summary));

            var discoveryEntry = command.ToDiscoveryEntry();
            Assert.Equal(CommandDeviceCapabilities.UnknownUntilProbed, discoveryEntry.DeviceCapabilities);

            foreach (var alias in command.EffectiveAliases)
            {
                Assert.False(string.IsNullOrWhiteSpace(alias));
                if (!alias.Contains(' ', StringComparison.Ordinal))
                {
                    Assert.True(topLevelTokens.Add(alias), $"Duplicate top-level alias '{alias}' on '{command.CanonicalName}'.");
                }
            }

            RecordOptions(command.EffectiveOptions);

            var subcommandTokens = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var subcommand in command.EffectiveSubcommands)
            {
                Assert.True(subcommandTokens.Add(subcommand.Name), $"Duplicate subcommand '{subcommand.Name}' on '{command.CanonicalName}'.");
                Assert.True(ActionEffectNames.IsValid(subcommand.EffectClass));
                Assert.True(OutputShapeNames.IsValid(subcommand.OutputShape));
                foreach (var subAlias in subcommand.EffectiveAliases)
                {
                    Assert.True(subcommandTokens.Add(subAlias), $"Duplicate subcommand alias '{subAlias}' on '{command.CanonicalName}'.");
                }

                RecordOptions(subcommand.EffectiveOptions);
            }
        }

        var expectedFlags = optionIsFlag
            .Where(static pair => pair.Value)
            .Select(static pair => pair.Key)
            .OrderBy(static key => key, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var cliFlags = CliOptions.KnownFlagOptionNames
            .OrderBy(static key => key, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var registryFlags = CommandRegistry.KnownFlagOptionKeys
            .OrderBy(static key => key, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        Assert.Equal(expectedFlags, cliFlags, StringComparer.OrdinalIgnoreCase);
        Assert.Equal(expectedFlags, registryFlags, StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void Registry_Covers_All_Parser_Classifier_Dispatcher_Host_And_Help_Command_Surfaces()
    {
        // CliOptions.KnownCommandNames <-> CommandRegistry.TopLevelCommandTokens
        foreach (var knownCommand in CliOptions.KnownCommandNames)
        {
            Assert.True(CommandRegistry.TryResolveCommand(knownCommand, out _), $"CliOptions.KnownCommandNames '{knownCommand}' is not in CommandRegistry.");
        }

        foreach (var token in CommandRegistry.TopLevelCommandTokens)
        {
            Assert.True(CliOptions.KnownCommandNames.Contains(token, StringComparer.OrdinalIgnoreCase), $"CommandRegistry token '{token}' is not in CliOptions.KnownCommandNames.");
        }

        // AppCommandFamilyClassifier + ViewDiagnosticInvocation known commands
        string[] classifierCommands =
        [
            "profile-list",
            "profile-delete",
            "artifacts",
            "inspect",
            "doctor",
            "replay",
            "view",
            "reconnect",
            "view-setup",
            "view-doctor"
        ];
        foreach (var command in classifierCommands)
        {
            Assert.True(CommandRegistry.TryResolveCommand(command, out _), $"Classifier command '{command}' is missing from CommandRegistry.");
            var classification = AppCommandFamilyClassifier.Classify(CliOptions.Parse([command]));
            Assert.NotEqual(AppCommandFamily.HostedCommand, classification.Family);
        }

        // AppCommandDispatcher top-level hosted commands
        string[] hostedCommands =
        [
            "commands", "adb", "quickstart", "quickstart-verify", "version", "update",
            "devices", "device-status", "device-wait", "wait-for-device", "preflight",
            "wireless", "wireless-scan", "wireless-pair", "wireless-connect",
            "forward-list", "forward", "forward-remove", "reverse-list", "reverse", "reverse-remove",
            "start-app", "start-uri", "force-stop", "clear", "clear-app",
            "wait-for-activity", "wait-for-not-activity", "is-app-installed", "lab",
            "list-installed-packages", "grant-permission", "revoke-permission",
            "scenario-list", "scenario-init", "scenario-validate", "scenario-explain",
            "journey-intake", "discover", "screen-state", "telemetry-tail", "telemetry-watch",
            "wait-step", "wait-action-ready", "tap", "tap-text", "wait-visible",
            "type-text", "keyevent", "logcat", "wait-log", "record", "run"
        ];
        foreach (var command in hostedCommands)
        {
            Assert.True(CommandRegistry.TryResolveCommand(command, out _), $"Hosted command '{command}' is missing from CommandRegistry.");
        }

        // ReplayCommandHost subcommands
        Assert.True(CommandRegistry.TryResolveCommand("replay", out var replayDescriptor));
        foreach (var sub in new[] { "demo", "open", "packet", "triage", "summarize", "capsule", "timeline", "scrub", "graph", "cluster", "scenario-draft", "draft-scenario", "search" })
        {
            Assert.NotNull(CommandRegistry.ResolveSubcommand(replayDescriptor, [sub]));
        }

        // ArtifactCommandHost subcommands
        Assert.True(CommandRegistry.TryResolveCommand("artifacts", out var artifactsDescriptor));
        foreach (var sub in new[] { "list", "prune", "info", "open", "pack", "verify", "unpack", "intake" })
        {
            Assert.NotNull(CommandRegistry.ResolveSubcommand(artifactsDescriptor, [sub]));
        }

        // AdbSubcommandDispatcher subcommands
        Assert.True(CommandRegistry.TryResolveCommand("adb", out var adbDescriptor));
        foreach (var sub in new[] { "server-status", "version", "features", "mdns check", "wait-for-device", "device-wait", "reconnect" })
        {
            Assert.NotNull(CommandRegistry.ResolveSubcommand(adbDescriptor, sub.Split(' ')));
        }

        // LabCommandResolver / AppCommandDispatcher.ExecuteLabAsync subcommands
        Assert.True(CommandRegistry.TryResolveCommand("lab", out var labDescriptor));
        foreach (var sub in new[]
                 {
                     "status", "doctor", "plan", "claim", "release", "extend",
                     "leases", "queue", "quarantine", "unquarantine", "quarantines",
                     "inventory list", "inventory set", "inventory clear"
                 })
        {
            Assert.NotNull(CommandRegistry.ResolveSubcommand(labDescriptor, sub.Split(' ')));
        }

        // JourneyIntakeValidationService subcommands
        Assert.True(CommandRegistry.TryResolveCommand("journey-intake", out var journeyDescriptor));
        foreach (var sub in new[] { "init", "validate", "draft-scenario" })
        {
            Assert.NotNull(CommandRegistry.ResolveSubcommand(journeyDescriptor, [sub]));
        }

        // Help.TopicTexts command paths
        var multiWordAliases = CommandRegistry.Commands
            .SelectMany(static command => command.EffectiveAliases)
            .Where(static alias => alias.Contains(' ', StringComparison.Ordinal))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var helpPath in ExtractHelpTopicCommandPaths())
        {
            if (multiWordAliases.Contains(helpPath))
            {
                continue;
            }

            var tokens = helpPath.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            Assert.True(CommandRegistry.TryResolveCommand(tokens[0], out var descriptor), $"Help path '{helpPath}' lead command '{tokens[0]}' is not registered in CommandRegistry.");
            if (tokens.Length > 1 && descriptor.EffectiveSubcommands.Count > 0)
            {
                Assert.NotNull(CommandRegistry.ResolveSubcommand(descriptor, tokens[1..]));
            }
        }
    }

    [Fact]
    public void Source_Option_Accessors_Are_All_Registered_In_CommandRegistry()
    {
        var cliRoot = Path.Join(FindRepositoryRoot(), "Luotsi.Cli");
        var sourceFiles = Directory.GetFiles(cliRoot, "*.cs", SearchOption.AllDirectories)
            .Where(file => !IsBuildOutputPath(cliRoot, file))
            .OrderBy(static file => file, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        Assert.NotEmpty(sourceFiles);

        var discoveredKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in sourceFiles)
        {
            var text = File.ReadAllText(file);
            foreach (Match match in OptionAccessorRegex().Matches(text))
            {
                discoveredKeys.Add(match.Groups["key"].Value);
            }
        }

        Assert.NotEmpty(discoveredKeys);
        var missingKeys = discoveredKeys
            .Where(key => !CommandRegistry.AllKnownOptionKeys.Contains(key))
            .OrderBy(static key => key, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        Assert.Empty(missingKeys);
    }

    [Fact]
    public void Commands_Markdown_Inventory_Matches_CommandRegistryRenderer()
    {
        var markdownPath = Path.Join(FindRepositoryRoot(), "docs", "commands.md");
        var markdown = File.ReadAllText(markdownPath).Replace("\r\n", "\n", StringComparison.Ordinal);

        var startIndex = markdown.IndexOf(CommandRegistryRenderer.BeginInventoryMarker, StringComparison.Ordinal);
        var endIndex = markdown.IndexOf(CommandRegistryRenderer.EndInventoryMarker, StringComparison.Ordinal);

        Assert.True(startIndex >= 0, $"Expected {markdownPath} to contain '{CommandRegistryRenderer.BeginInventoryMarker}'.");
        Assert.True(endIndex > startIndex, $"Expected {markdownPath} to contain '{CommandRegistryRenderer.EndInventoryMarker}' after begin marker.");

        var actualInventory = markdown[startIndex..(endIndex + CommandRegistryRenderer.EndInventoryMarker.Length)];
        var expectedInventory = CommandRegistryRenderer.RenderMarkdownInventory();

        Assert.Equal(expectedInventory, actualInventory);
    }

    [Fact]
    public async Task RunAsync_Commands_Emits_Discovery_Envelope_With_Unknown_Device_Capabilities()
    {
        var console = new FakeConsole();
        using var app = new App(new AppDependencies { Console = console });

        var exitCode = await app.RunAsync(["commands"]);
        using var envelope = console.ParseSingleOutputAsJson();

        Assert.Equal(0, exitCode);
        Assert.Empty(console.ErrorLines);
        Assert.True(envelope.RootElement.GetProperty("ok").GetBoolean());
        Assert.Equal(ResultSchemas.CommandEnvelope, envelope.RootElement.GetProperty("schema").GetString());
        Assert.Equal("commands", envelope.RootElement.GetProperty("command").GetString());

        var data = envelope.RootElement.GetProperty("data");
        Assert.Equal(ResultSchemas.CommandDiscovery, data.GetProperty("schema").GetString());
        Assert.Equal(CommandRegistry.RegistryVersion, data.GetProperty("registry_version").GetString());
        var commandCount = data.GetProperty("command_count").GetInt32();
        Assert.True(commandCount > 0);
        Assert.Equal(CommandRegistry.Commands.Count, commandCount);

        var commands = data.GetProperty("commands").EnumerateArray().ToArray();
        Assert.Equal(commandCount, commands.Length);

        var returnedNames = commands.Select(static entry => entry.GetProperty("name").GetString()!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var descriptor in CommandRegistry.Commands)
        {
            Assert.True(returnedNames.Contains(descriptor.CanonicalName), $"Missing command '{descriptor.CanonicalName}' from `luotsi commands` output.");
        }

        foreach (var entry in commands)
        {
            var caps = entry.GetProperty("device_capabilities");
            Assert.Equal("unknown_until_probed", caps.GetProperty("capability_status").GetString());
            Assert.Equal("unknown", caps.GetProperty("screen_state").GetString());
            Assert.Equal("unknown", caps.GetProperty("media_projection").GetString());
            Assert.Equal("unknown", caps.GetProperty("ui_hierarchy").GetString());
        }
    }

    [Fact]
    public async Task RunAsync_Commands_Filters_By_Family_And_Command()
    {
        var familyConsole = new FakeConsole();
        using var familyApp = new App(new AppDependencies { Console = familyConsole });

        var familyExitCode = await familyApp.RunAsync(["commands", "--family", "replay"]);
        using var familyEnvelope = familyConsole.ParseSingleOutputAsJson();

        Assert.Equal(0, familyExitCode);
        Assert.True(familyEnvelope.RootElement.GetProperty("ok").GetBoolean());
        var familyData = familyEnvelope.RootElement.GetProperty("data");
        Assert.Equal("replay", familyData.GetProperty("family_filter").GetString());
        Assert.True(familyData.GetProperty("command_count").GetInt32() > 0);
        var familyEntries = familyData.GetProperty("commands").EnumerateArray().ToArray();
        Assert.All(familyEntries, static entry => Assert.Equal("replay_artifacts", entry.GetProperty("family_id").GetString()));
        Assert.Contains(familyEntries, static entry => entry.GetProperty("name").GetString() == "replay");
        Assert.Contains(familyEntries, static entry => entry.GetProperty("name").GetString() == "artifacts");

        var runFamilyConsole = new FakeConsole();
        using var runFamilyApp = new App(new AppDependencies { Console = runFamilyConsole });

        var runFamilyExitCode = await runFamilyApp.RunAsync(["commands", "--family", "run"]);
        using var runFamilyEnvelope = runFamilyConsole.ParseSingleOutputAsJson();

        Assert.Equal(0, runFamilyExitCode);
        Assert.True(runFamilyEnvelope.RootElement.GetProperty("ok").GetBoolean());
        var runFamilyData = runFamilyEnvelope.RootElement.GetProperty("data");
        Assert.Equal("run", runFamilyData.GetProperty("family_filter").GetString());
        Assert.True(runFamilyData.GetProperty("command_count").GetInt32() > 0);
        var runFamilyEntries = runFamilyData.GetProperty("commands").EnumerateArray().ToArray();
        Assert.All(runFamilyEntries, static entry => Assert.Equal("scenarios_ci", entry.GetProperty("family_id").GetString()));
        Assert.Contains(runFamilyEntries, static entry => entry.GetProperty("name").GetString() == "run");
        Assert.Contains(runFamilyEntries, static entry => entry.GetProperty("name").GetString() == "scenario-validate");

        var commandConsole = new FakeConsole();
        using var commandApp = new App(new AppDependencies { Console = commandConsole });

        var commandExitCode = await commandApp.RunAsync(["commands", "--command", "inspect"]);
        using var commandEnvelope = commandConsole.ParseSingleOutputAsJson();

        Assert.Equal(0, commandExitCode);
        Assert.True(commandEnvelope.RootElement.GetProperty("ok").GetBoolean());
        var commandData = commandEnvelope.RootElement.GetProperty("data");
        Assert.Equal("inspect", commandData.GetProperty("command_filter").GetString());
        Assert.Equal(1, commandData.GetProperty("command_count").GetInt32());
        var inspectEntry = Assert.Single(commandData.GetProperty("commands").EnumerateArray());
        Assert.Equal("inspect", inspectEntry.GetProperty("name").GetString());
        Assert.Equal(ActionEffectNames.AppOrDeviceChange, inspectEntry.GetProperty("effect_class").GetString());
        Assert.True(inspectEntry.GetProperty("targets_device").GetBoolean());
        Assert.Equal(OutputShapeNames.JsonlSession, inspectEntry.GetProperty("output_shape").GetString());

        var doctorConsole = new FakeConsole();
        using var doctorApp = new App(new AppDependencies { Console = doctorConsole });

        var doctorExitCode = await doctorApp.RunAsync(["commands", "--command", "doctor"]);
        using var doctorEnvelope = doctorConsole.ParseSingleOutputAsJson();

        Assert.Equal(0, doctorExitCode);
        Assert.True(doctorEnvelope.RootElement.GetProperty("ok").GetBoolean());
        var doctorData = doctorEnvelope.RootElement.GetProperty("data");
        Assert.Equal("doctor", doctorData.GetProperty("command_filter").GetString());
        var doctorEntry = Assert.Single(doctorData.GetProperty("commands").EnumerateArray());
        Assert.Equal(ActionEffectNames.ReadOnly, doctorEntry.GetProperty("effect_class").GetString());
        var fixOption = Assert.Single(
            doctorEntry.GetProperty("options").EnumerateArray(),
            static option => string.Equals(option.GetProperty("name").GetString(), "fix", StringComparison.Ordinal));
        Assert.Equal(ActionEffectNames.AppOrDeviceChange, fixOption.GetProperty("effect_class").GetString());
    }

    [Theory]
    [InlineData("--family", "nonexistent-family")]
    [InlineData("--command", "nonexistent-command")]
    public async Task RunAsync_Commands_Rejects_Unknown_Filter_With_Usage_Error(string flag, string value)
    {
        var console = new FakeConsole();
        using var app = new App(new AppDependencies { Console = console });

        var exitCode = await app.RunAsync(["commands", flag, value]);
        using var envelope = console.ParseSingleOutputAsJson();

        Assert.Equal(2, exitCode);
        Assert.False(envelope.RootElement.GetProperty("ok").GetBoolean());
        Assert.Equal("usage_error", envelope.RootElement.GetProperty("error").GetProperty("category").GetString());
    }

    [Theory]
    [InlineData(new string[] { "inspect", "--human" }, true)]
    [InlineData(new string[] { "inspect", "--json" }, false)]
    [InlineData(new string[] { "inspect", "--quiet" }, false)]
    [InlineData(new string[] { "view", "--human" }, true)]
    [InlineData(new string[] { "view", "--format", "json" }, false)]
    [InlineData(new string[] { "replay", "summarize", "--format", "json", "--human" }, true)]
    [InlineData(new string[] { "devices", "--bogus-flag" }, false)]
    public async Task RunAsync_Rejects_Incompatible_Output_Modes_And_Unknown_Options_With_Usage_Error(string[] args, bool expectsHumanFailureOutput)
    {
        var console = new FakeConsole();
        using var app = new App(new AppDependencies { Console = console });

        var exitCode = await app.RunAsync(args);

        Assert.Equal(2, exitCode);
        if (expectsHumanFailureOutput)
        {
            Assert.Contains(console.OutputLines, static line => line.StartsWith("FAIL ", StringComparison.Ordinal));
            Assert.Contains(console.OutputLines, static line => line.Contains("usage_error:", StringComparison.Ordinal));
        }
        else
        {
            using var envelope = console.ParseSingleOutputAsJson();
            Assert.False(envelope.RootElement.GetProperty("ok").GetBoolean());
            Assert.Equal("usage_error", envelope.RootElement.GetProperty("error").GetProperty("category").GetString());
        }
    }

    [Fact]
    public async Task RunAsync_View_Output_Jsonl_Json_Quiet_Remains_Compatible()
    {
        var timeProvider = new ManualTimeProvider(DateTimeOffset.Parse("2026-05-15T12:00:00Z", null, System.Globalization.DateTimeStyles.RoundtripKind));
        var console = new FakeConsole();
        var host = new FakeDeviceHost(new ScreenState(timeProvider.GetUtcNow(), 0, []));
        var session = new FakeViewSession(0);
        using var app = new App(new AppDependencies
        {
            Console = console,
            TimeProvider = timeProvider,
            DeviceHostFactory = new FakeDeviceHostFactory(host),
            ViewSessionFactory = new FakeViewSessionFactory(session),
            ViewProfileStore = new FakeViewProfileStore()
        });

        var exitCode = await app.RunAsync([
            "view",
            "--device", "192.168.0.134:5555",
            "--output", "jsonl",
            "--json",
            "--quiet"]);

        Assert.Equal(0, exitCode);
        var resolved = Assert.Single(session.Options);
        Assert.Equal(ViewConsoleOutputModes.Quiet, resolved.ConsoleOutput);
    }

    private static IReadOnlyList<string> ExtractHelpTopicCommandPaths()
    {
        var field = typeof(Help).GetField("TopicTexts", BindingFlags.Static | BindingFlags.NonPublic);
        Assert.NotNull(field);
        var topicTexts = Assert.IsAssignableFrom<IReadOnlyDictionary<string, string>>(field.GetValue(null));

        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var text in topicTexts.Values)
        {
            foreach (var line in text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                         .Where(static line => line.StartsWith("luotsi ", StringComparison.Ordinal)))
            {
                var remaining = line[7..].TrimStart();
                var tokens = new List<string>();
                foreach (var rawToken in remaining.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    var token = rawToken.Trim(',', '.', ';', ':');
                    if (!CommandTokenRegex().IsMatch(token))
                    {
                        break;
                    }

                    tokens.Add(token);
                }

                if (tokens.Count > 0)
                {
                    paths.Add(string.Join(' ', tokens));
                }
            }
        }

        return paths.OrderBy(static path => path, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static bool IsBuildOutputPath(string root, string file)
    {
        var segments = Path.GetRelativePath(root, file).Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
        return segments.Any(static segment =>
            string.Equals(segment, "obj", StringComparison.OrdinalIgnoreCase)
            || string.Equals(segment, "bin", StringComparison.OrdinalIgnoreCase));
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Join(directory.FullName, "Luotsi.sln")) &&
                Directory.Exists(Path.Join(directory.FullName, "docs")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException("Could not find repository root containing Luotsi.sln and docs.");
    }

    [GeneratedRegex(@"\boptions\.(?:Get|HasFlag|Require|Int)\(\s*""(?<key>[^""]+)""", RegexOptions.Compiled)]
    private static partial Regex OptionAccessorRegex();

    [GeneratedRegex("^[a-z][a-z0-9-]*$", RegexOptions.Compiled)]
    private static partial Regex CommandTokenRegex();
}
