using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Luotsi.Cli.Cli;
using Luotsi.Cli.Cli.Inspect;
using Luotsi.Cli.Errors;
using Luotsi.Cli.Models;
using Xunit;

namespace Luotsi.Cli.Tests;

public sealed partial class SchemaContractTests
{
    private const string Draft202012SchemaUri = "https://json-schema.org/draft/2020-12/schema";
    private const string SchemaIdPrefix = "https://digablesolutions.github.io/luotsi/schemas/";

    private static readonly string[] PublishedSchemaFiles =
    [
        "luotsi-command.v1.schema.json",
        "luotsi-continuation.v1.schema.json",
        "luotsi-inspect-event.v1.schema.json",
        "luotsi-view-event.v1.schema.json",
        "luotsi-run-summary.v1.schema.json",
        "luotsi-run-summary-envelope.v1.schema.json",
        "luotsi-run-summary-check.v1.schema.json",
        "luotsi-artifact-package.v1.schema.json",
        "luotsi-command-discovery.v1.schema.json"
    ];

    [Fact]
    public void Readme_Exists_And_Inventories_All_ResultSchemas_Constants()
    {
        var schemasDir = GetSchemasDirectory();
        var readmePath = Path.Join(schemasDir, "README.md");
        Assert.True(File.Exists(readmePath), $"Expected schema README at '{readmePath}'.");

        var readme = File.ReadAllText(readmePath);
        foreach (var schemaFile in PublishedSchemaFiles)
        {
            Assert.Contains(schemaFile, readme, StringComparison.Ordinal);
        }

        var resultSchemaConstants = typeof(ResultSchemas)
            .GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(static field => field.IsLiteral && !field.IsInitOnly && field.FieldType == typeof(string))
            .Select(static field => (string)field.GetRawConstantValue()!)
            .OrderBy(static value => value, StringComparer.Ordinal)
            .ToArray();

        Assert.NotEmpty(resultSchemaConstants);
        foreach (var schemaId in resultSchemaConstants)
        {
            Assert.Contains(schemaId, readme, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Published_Schemas_Are_Valid_Draft_2020_12_With_Consistent_Ids_And_Additive_Extensibility()
    {
        var schemasDir = GetSchemasDirectory();
        foreach (var schemaFile in PublishedSchemaFiles)
        {
            var path = Path.Join(schemasDir, schemaFile);
            Assert.True(File.Exists(path), $"Expected published schema '{path}'.");

            using var document = JsonDocument.Parse(File.ReadAllText(path));
            var root = document.RootElement;
            Assert.Equal(JsonValueKind.Object, root.ValueKind);
            Assert.Equal(Draft202012SchemaUri, root.GetProperty("$schema").GetString());
            Assert.Equal($"{SchemaIdPrefix}{schemaFile}", root.GetProperty("$id").GetString());
            Assert.Equal("object", root.GetProperty("type").GetString());
            Assert.True(
                root.TryGetProperty("additionalProperties", out var addProps) && addProps.ValueKind == JsonValueKind.True,
                $"Expected '{schemaFile}' root object to allow additive v1 fields via additionalProperties: true.");
        }
    }

    [Fact]
    public void SessionEvent_Schemas_Cover_All_SessionEventTypes_Constants()
    {
        var schemasDir = GetSchemasDirectory();

        AssertSchemaCoversEventConstants(
            Path.Join(schemasDir, "luotsi-inspect-event.v1.schema.json"),
            typeof(SessionEventTypes.Inspect));

        AssertSchemaCoversEventConstants(
            Path.Join(schemasDir, "luotsi-view-event.v1.schema.json"),
            typeof(SessionEventTypes.View));
    }

    [Theory]
    [InlineData("command-legacy-v0.1.0.json", "luotsi-command.v1.schema.json")]
    [InlineData("command-success-v1.json", "luotsi-command.v1.schema.json")]
    [InlineData("command-failure-continuation-v1.json", "luotsi-command.v1.schema.json")]
    [InlineData("command-policy-denied-v1.json", "luotsi-command.v1.schema.json")]
    [InlineData("command-additive-fields-v1.json", "luotsi-command.v1.schema.json")]
    [InlineData("run-summary-v1.json", "luotsi-run-summary.v1.schema.json")]
    [InlineData("run-summary-envelope-v1.json", "luotsi-run-summary-envelope.v1.schema.json")]
    [InlineData("run-summary-check-v1.json", "luotsi-run-summary-check.v1.schema.json")]
    [InlineData("command-discovery-v1.json", "luotsi-command-discovery.v1.schema.json")]
    public void Compatibility_Json_Fixtures_Match_Published_Schemas(string fixtureFile, string schemaFile)
    {
        var validator = SchemaValidator.Load(GetSchemasDirectory());
        var repoFixturePath = Path.Join(GetFixturesDirectory(), "schemas", fixtureFile);
        var outputFixturePath = Path.Join(AppContext.BaseDirectory, "Fixtures", "schemas", fixtureFile);

        Assert.True(File.Exists(repoFixturePath), $"Missing repository fixture '{repoFixturePath}'.");
        Assert.True(File.Exists(outputFixturePath), $"Fixture '{outputFixturePath}' was not copied to test output.");

        using var document = JsonDocument.Parse(File.ReadAllText(outputFixturePath));
        var errors = validator.Validate(document.RootElement, schemaFile);
        Assert.True(errors.Count == 0, $"Fixture '{fixtureFile}' failed '{schemaFile}':\n{string.Join('\n', errors)}");
    }

    [Theory]
    [InlineData("inspect-events-v1.jsonl", "luotsi-inspect-event.v1.schema.json")]
    [InlineData("view-events-v1.jsonl", "luotsi-view-event.v1.schema.json")]
    public void Compatibility_Jsonl_Fixtures_Match_Published_Schemas(string fixtureFile, string schemaFile)
    {
        var validator = SchemaValidator.Load(GetSchemasDirectory());
        var fixturePath = Path.Join(AppContext.BaseDirectory, "Fixtures", "schemas", fixtureFile);
        Assert.True(File.Exists(fixturePath), $"Missing JSONL fixture '{fixturePath}'.");

        var lines = File.ReadLines(fixturePath)
            .Where(static line => !string.IsNullOrWhiteSpace(line))
            .ToArray();
        Assert.NotEmpty(lines);

        for (var i = 0; i < lines.Length; i++)
        {
            using var document = JsonDocument.Parse(lines[i]);
            var errors = validator.Validate(document.RootElement, schemaFile);
            Assert.True(errors.Count == 0, $"Fixture '{fixtureFile}:{i + 1}' failed '{schemaFile}':\n{string.Join('\n', errors)}");
        }
    }

    [Fact]
    public void Existing_Sanitized_Demo_And_ReplayWorkbench_Fixtures_Match_Schemas()
    {
        var validator = SchemaValidator.Load(GetSchemasDirectory());
        var root = FindRepositoryRoot();

        // Artifact package manifest fixture
        var manifestPath = Path.Join(GetFixturesDirectory(), "artifacts", "package-manifest-v1.json");
        using (var manifestDoc = JsonDocument.Parse(File.ReadAllText(manifestPath)))
        {
            var manifestErrors = validator.Validate(manifestDoc.RootElement, "luotsi-artifact-package.v1.schema.json");
            Assert.True(manifestErrors.Count == 0, string.Join('\n', manifestErrors));
        }

        // ReplayWorkbench failure session timeline
        var timelinePath = Path.Join(GetFixturesDirectory(), "ReplayWorkbench", "failure", "session-timeline.jsonl");
        var timelineLines = File.ReadLines(timelinePath).Where(static line => !string.IsNullOrWhiteSpace(line)).ToArray();
        Assert.NotEmpty(timelineLines);
        foreach (var line in timelineLines)
        {
            using var doc = JsonDocument.Parse(line);
            var errors = validator.Validate(doc.RootElement, "luotsi-view-event.v1.schema.json");
            Assert.True(errors.Count == 0, string.Join('\n', errors));
        }

        // Buggy-controller live demo command envelopes and inspect transcript
        var demoOutputsDir = Path.Join(root, "docs", "assets", "tutorials", "buggy-controller-live-demo", "outputs");
        var envelopeFiles = Directory.GetFiles(demoOutputsDir, "*.json")
            .Where(static path => !string.Equals(Path.GetFileName(path), "deep-tour-report.json", StringComparison.OrdinalIgnoreCase))
            .OrderBy(static path => path, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        Assert.NotEmpty(envelopeFiles);

        foreach (var envelopeFile in envelopeFiles)
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(envelopeFile));
            var errors = validator.Validate(doc.RootElement, "luotsi-command.v1.schema.json");
            Assert.True(errors.Count == 0, $"Demo envelope '{Path.GetFileName(envelopeFile)}' failed:\n{string.Join('\n', errors)}");
        }

        var inspectTranscriptPath = Path.Join(demoOutputsDir, "inspect-failure-transcript.jsonl");
        var inspectLines = File.ReadLines(inspectTranscriptPath).Where(static line => !string.IsNullOrWhiteSpace(line)).ToArray();
        Assert.NotEmpty(inspectLines);
        foreach (var line in inspectLines)
        {
            using var doc = JsonDocument.Parse(line);
            var errors = validator.Validate(doc.RootElement, "luotsi-inspect-event.v1.schema.json");
            Assert.True(errors.Count == 0, string.Join('\n', errors));
        }
    }

    [Theory]
    [InlineData("command-missing-schema-and-ok.json", "luotsi-command.v1.schema.json")]
    [InlineData("command-failure-missing-error.json", "luotsi-command.v1.schema.json")]
    [InlineData("command-invalid-continuation-outcome.json", "luotsi-command.v1.schema.json")]
    [InlineData("command-terminal-with-executable.json", "luotsi-command.v1.schema.json")]
    [InlineData("run-summary-missing-verdict.json", "luotsi-run-summary.v1.schema.json")]
    [InlineData("run-summary-envelope-missing-artifact-root.json", "luotsi-run-summary-envelope.v1.schema.json")]
    [InlineData("run-summary-check-missing-execution-evidence.json", "luotsi-run-summary-check.v1.schema.json")]
    [InlineData("inspect-event-invalid-type.json", "luotsi-inspect-event.v1.schema.json")]
    [InlineData("view-event-missing-session-id.json", "luotsi-view-event.v1.schema.json")]
    [InlineData("command-discovery-invalid-effect-class.json", "luotsi-command-discovery.v1.schema.json")]
    [InlineData("artifact-package-invalid-sha256.json", "luotsi-artifact-package.v1.schema.json")]
    public void Negative_Fixtures_Are_Rejected_By_Schemas(string invalidFixtureFile, string schemaFile)
    {
        var validator = SchemaValidator.Load(GetSchemasDirectory());
        var fixturePath = Path.Join(AppContext.BaseDirectory, "Fixtures", "schemas", "invalid", invalidFixtureFile);
        Assert.True(File.Exists(fixturePath), $"Missing negative fixture '{fixturePath}'.");

        using var document = JsonDocument.Parse(File.ReadAllText(fixturePath));
        var errors = validator.Validate(document.RootElement, schemaFile);
        Assert.NotEmpty(errors);
    }

    [Fact]
    public void Continuation_And_DateTime_Edge_Cases_Are_Rejected()
    {
        var validator = SchemaValidator.Load(GetSchemasDirectory());
        var fixturePath = Path.Join(AppContext.BaseDirectory, "Fixtures", "schemas", "command-failure-continuation-v1.json");
        var baseJson = File.ReadAllText(fixturePath);

        static JsonDocument MutateCommand(string json, Action<JsonObject> mutate)
        {
            var obj = JsonNode.Parse(json)!.AsObject();
            mutate(obj);
            return JsonDocument.Parse(obj.ToJsonString());
        }

        // Whitespace-only continuation.reason must fail
        using (var doc = MutateCommand(baseJson, static root => root["continuation"]!["reason"] = "   "))
        {
            Assert.NotEmpty(validator.Validate(doc.RootElement, "luotsi-command.v1.schema.json"));
        }

        // Forbidden characters or whitespace-only arguments must fail
        foreach (var badArg in new[] { "<", "a<b", "a>b", "{", "a\0b", "packet\n", "   " })
        {
            using var doc = MutateCommand(baseJson, root =>
            {
                root["continuation"]!["arguments"] = new JsonArray("replay", badArg);
            });
            Assert.NotEmpty(validator.Validate(doc.RootElement, "luotsi-command.v1.schema.json"));
        }

        // Invalid date-time strings (non-date and impossible calendar date) must fail
        foreach (var badDate in new[] { "not-a-date", "2026-02-30T12:00:00Z" })
        {
            using var doc = MutateCommand(baseJson, root => root["started_at"] = badDate);
            Assert.NotEmpty(validator.Validate(doc.RootElement, "luotsi-command.v1.schema.json"));
        }

        // ok: false with null error must fail
        using (var doc = MutateCommand(baseJson, static root => root["error"] = null))
        {
            Assert.NotEmpty(validator.Validate(doc.RootElement, "luotsi-command.v1.schema.json"));
        }
    }

    [Fact]
    public async Task Live_App_Serialized_Outputs_Match_Schemas()
    {
        var validator = SchemaValidator.Load(GetSchemasDirectory());
        var timeProvider = new ManualTimeProvider(DateTimeOffset.Parse("2026-06-01T12:00:00Z", CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind));

        // 1. luotsi commands + luotsi version
        {
            var console = new FakeConsole();
            var files = new FakeFileSystem();
            using var app = new App(new AppDependencies { Console = console, FileSystem = files, TimeProvider = timeProvider });

            var commandsRoot = Path.GetFullPath("live-commands-artifacts");
            Assert.Equal(0, await app.RunAsync(["commands", "--artifacts", commandsRoot]));
            using (var commandsDoc = console.ParseSingleOutputAsJson())
            {
                AssertValid(validator, commandsDoc.RootElement, "luotsi-command.v1.schema.json", "luotsi commands envelope");
                AssertValid(validator, commandsDoc.RootElement.GetProperty("data"), "luotsi-command-discovery.v1.schema.json", "luotsi commands data");
            }

            console.OutputLines.Clear();
            var versionRoot = Path.GetFullPath("live-version-artifacts");
            Assert.Equal(0, await app.RunAsync(["version", "--artifacts", versionRoot]));
            using (var versionDoc = console.ParseSingleOutputAsJson())
            {
                AssertValid(validator, versionDoc.RootElement, "luotsi-command.v1.schema.json", "luotsi version envelope");
            }
        }

        // 2. luotsi replay packet + --check + --check --strict
        {
            var console = new FakeConsole();
            var files = new FakeFileSystem();
            using var app = new App(new AppDependencies { Console = console, FileSystem = files, TimeProvider = timeProvider });

            var root = Path.GetFullPath("live-packet-artifacts");
            var startedAt = timeProvider.GetUtcNow().AddSeconds(-10);
            var endedAt = timeProvider.GetUtcNow().AddSeconds(-5);
            const string target = "smoke.json";
            const string capture = "proof-screen-state.json";
            var screenStateJson = """{"elements":[{"text":"READY"}]}""";
            var timeline = string.Join(
                "\n",
                JsonSerializer.Serialize(new { type = "scenario_run_started", path = target, occurred_at = startedAt }),
                JsonSerializer.Serialize(new
                {
                    type = "scenario_step_passed",
                    action = "waitVisible",
                    step = "confirm",
                    file = target,
                    occurred_at = startedAt.AddSeconds(1),
                    status = "passed",
                    evidence = new { expected_text_sha256 = Sha256Hex("READY"), visibility_timeout = false }
                }),
                JsonSerializer.Serialize(new
                {
                    type = "scenario_step_passed",
                    action = "captureArtifacts",
                    file = target,
                    occurred_at = startedAt.AddSeconds(2),
                    status = "passed",
                    evidence = new { screen_state = capture }
                }),
                JsonSerializer.Serialize(new { type = "scenario_run_ended", path = target, occurred_at = endedAt, status = "passed" }));

            files.CreateDirectory(root);
            files.AddFile(Path.Join(root, "session-timeline.jsonl"), timeline);
            files.AddFile(Path.Join(root, "session-replay.json"), JsonSerializer.Serialize(new
            {
                schema = "luotsi-session-replay.v1",
                sessionKind = "run",
                sessionId = "live-schema-run",
                startedAt,
                endedAt,
                target,
                reason = "passed",
                exitCode = 0,
                timelineFileName = "session-timeline.jsonl",
                eventCount = 4
            }));
            files.AddFile(Path.Join(root, capture), screenStateJson);
            files.AddFile("strict-policy.json", JsonSerializer.Serialize(new
            {
                target,
                assertion = "confirm",
                max_age_seconds = 300,
                timeline_sha256 = Sha256Hex(timeline),
                screen_state = capture,
                screen_sha256 = Sha256Hex(screenStateJson),
                expected_text = "READY"
            }));

            Assert.Equal(0, await app.RunAsync(["replay", "packet", "--artifacts", root]));
            using (var packetDoc = console.ParseSingleOutputAsJson())
            {
                AssertValid(validator, packetDoc.RootElement, "luotsi-command.v1.schema.json", "replay packet envelope");
                AssertValid(validator, packetDoc.RootElement.GetProperty("data"), "luotsi-run-summary-envelope.v1.schema.json", "replay packet data");
            }

            var persistedRunSummaryPath = Path.Join(root, "run-summary.json");
            Assert.True(files.FileExists(persistedRunSummaryPath));
            using (var persistedDoc = JsonDocument.Parse(await files.ReadAllTextAsync(persistedRunSummaryPath)))
            {
                AssertValid(validator, persistedDoc.RootElement, "luotsi-run-summary.v1.schema.json", "persisted run-summary.json");
            }

            console.OutputLines.Clear();
            Assert.Equal(0, await app.RunAsync(["replay", "packet", "--check", "--artifacts", root]));
            using (var checkDoc = console.ParseSingleOutputAsJson())
            {
                AssertValid(validator, checkDoc.RootElement, "luotsi-command.v1.schema.json", "replay packet --check envelope");
                AssertValid(validator, checkDoc.RootElement.GetProperty("data"), "luotsi-run-summary-check.v1.schema.json", "replay packet --check data");
            }

            console.OutputLines.Clear();
            Assert.Equal(0, await app.RunAsync(["replay", "packet", "--check", "--strict", "strict-policy.json", "--artifacts", root]));
            using (var strictDoc = console.ParseSingleOutputAsJson())
            {
                AssertValid(validator, strictDoc.RootElement, "luotsi-command.v1.schema.json", "replay packet --check --strict envelope");
                AssertValid(validator, strictDoc.RootElement.GetProperty("data"), "luotsi-run-summary-check.v1.schema.json", "replay packet --check --strict data");
            }
        }

        // 3. luotsi artifacts pack (default lab-safe + --redact support) -> luotsi-artifact-package.v1
        {
            var console = new FakeConsole();
            var files = new FakeFileSystem();
            using var app = new App(new AppDependencies { Console = console, FileSystem = files, TimeProvider = timeProvider });

            var packRoot = Path.GetFullPath("live-pack-source");
            var packDefaultZip = Path.GetFullPath("live-pack-default.zip");
            var packSupportZip = Path.GetFullPath("live-pack-export.zip");
            files.AddFile(Path.Join(packRoot, "session-timeline.jsonl"), """{"type":"view_started","session_id":"s1","started_at":"2026-06-01T12:00:00Z"}""");
            files.AddFile(Path.Join(packRoot, "session-replay.json"), """{"schema":"luotsi-session-replay.v1","sessionKind":"view","sessionId":"s1","startedAt":"2026-06-01T12:00:00Z","endedAt":"2026-06-01T12:00:01Z","reason":"completed","exitCode":0,"timelineFileName":"session-timeline.jsonl","eventCount":1,"eventTypes":["view_started"]}""");

            Assert.Equal(0, await app.RunAsync(["artifacts", "pack", packRoot, "--output", packDefaultZip]));
            using (var packDefaultDoc = console.ParseSingleOutputAsJson())
            {
                AssertValid(validator, packDefaultDoc.RootElement, "luotsi-command.v1.schema.json", "artifacts pack default envelope");
                AssertValid(validator, packDefaultDoc.RootElement.GetProperty("data").GetProperty("manifest"), "luotsi-artifact-package.v1.schema.json", "artifacts pack default manifest");
            }

            console.OutputLines.Clear();
            Assert.Equal(0, await app.RunAsync(["artifacts", "pack", packRoot, "--output", packSupportZip, "--redact", "support"]));
            using var packDoc = console.ParseSingleOutputAsJson();
            AssertValid(validator, packDoc.RootElement, "luotsi-command.v1.schema.json", "artifacts pack support envelope");
            AssertValid(validator, packDoc.RootElement.GetProperty("data").GetProperty("manifest"), "luotsi-artifact-package.v1.schema.json", "artifacts pack support manifest");
        }

        // 4. Error envelopes: usage_error and policy_denied
        {
            var console = new FakeConsole();
            var files = new FakeFileSystem();
            var host = new FakeDeviceHost();
            using var app = new App(new AppDependencies
            {
                Console = console,
                FileSystem = files,
                TimeProvider = timeProvider,
                DeviceHostFactory = new FakeDeviceHostFactory(host)
            });

            var errorRoot = Path.GetFullPath("live-error-artifacts");
            Assert.Equal(2, await app.RunAsync(["commands", "--family", "nonexistent-family", "--artifacts", errorRoot]));
            using (var usageErrorDoc = console.ParseSingleOutputAsJson())
            {
                AssertValid(validator, usageErrorDoc.RootElement, "luotsi-command.v1.schema.json", "usage_error envelope");
                Assert.Equal("usage_error", usageErrorDoc.RootElement.GetProperty("error").GetProperty("category").GetString());
            }

            console.OutputLines.Clear();
            var scenarioPath = Path.GetFullPath("live-restricted-scenario.json");
            files.AddFile(scenarioPath, """
            {
              "name": "restricted-clear-app",
              "steps": [
                { "action": "clearApp", "package": "com.example.app" }
              ]
            }
            """);
            Assert.Equal(1, await app.RunAsync(["run", "--file", scenarioPath, "--restricted", "--device", "emulator-5554", "--artifacts", errorRoot]));
            using (var policyDeniedDoc = console.ParseSingleOutputAsJson())
            {
                AssertValid(validator, policyDeniedDoc.RootElement, "luotsi-command.v1.schema.json", "policy_denied envelope");
                Assert.Equal("policy_denied", policyDeniedDoc.RootElement.GetProperty("error").GetProperty("category").GetString());
                Assert.Equal("needs_input", policyDeniedDoc.RootElement.GetProperty("continuation").GetProperty("outcome").GetString());
            }
        }

        // 5. InspectSessionProtocol live serialized JSONL lines
        {
            var console = new FakeConsole();
            var protocol = new InspectSessionProtocol(console);
            var previous = new ScreenState(
                timeProvider.GetUtcNow(),
                1,
                [new ScreenElement("Sign in", null, "com.example.app:id/sign_in", "android.widget.Button", true, true, 10, 20, 110, 60)]);
            var current = new ScreenState(
                timeProvider.GetUtcNow().AddSeconds(1),
                1,
                [new ScreenElement("Welcome", null, "com.example.app:id/welcome", "android.widget.TextView", true, false, 10, 20, 210, 60)]);
            var delta = InspectScreenStateDelta.Create(previous, current);

            protocol.WriteSessionStarted("live-inspect", timeProvider.GetUtcNow());
            protocol.WriteStateSnapshot("live-inspect", "req-1", previous);
            protocol.WriteCommandResult(
                "live-inspect",
                "req-2",
                "tap_text",
                ok: true,
                timeProvider.GetUtcNow(),
                timeProvider.GetUtcNow().AddMilliseconds(50),
                data: new { x = 60, y = 40 },
                selector: new ScreenElementSelector(Text: "Sign in", TextMatch: ScreenElementMatchModes.Exact));
            protocol.WriteStateSnapshot("live-inspect", "req-2", current, delta);
            protocol.WriteProtocolError("live-inspect", timeProvider.GetUtcNow(), "Invalid command", "{}");
            protocol.WriteSessionError(timeProvider.GetUtcNow(), new UsageException("Invalid inspect option."), "live-inspect", "req-3", "/tmp/live-inspect");
            protocol.WriteSessionEnded("live-inspect", "req-4", timeProvider.GetUtcNow().AddSeconds(2), "eof", "/tmp/live-inspect");

            Assert.Equal(7, console.OutputLines.Count);
            foreach (var line in console.OutputLines)
            {
                using var lineDoc = JsonDocument.Parse(line);
                AssertValid(validator, lineDoc.RootElement, "luotsi-inspect-event.v1.schema.json", "live InspectSessionProtocol line");
            }
        }
    }

    [Fact]
    public void Incompatible_Schema_Mutations_Break_Legacy_Or_Additive_Fixtures()
    {
        var validator = SchemaValidator.Load(GetSchemasDirectory());
        var fixturesDir = Path.Join(AppContext.BaseDirectory, "Fixtures", "schemas");

        // Disallowing additionalProperties on luotsi-command.v1 must break additive-field compatibility
        var closedCommandSchema = MutateSchema(
            Path.Join(GetSchemasDirectory(), "luotsi-command.v1.schema.json"),
            static root => root["additionalProperties"] = false);
        using (var additiveDoc = JsonDocument.Parse(File.ReadAllText(Path.Join(fixturesDir, "command-additive-fields-v1.json"))))
        {
            var errors = validator.ValidateWithOverride(additiveDoc.RootElement, "luotsi-command.v1.schema.json", closedCommandSchema.RootElement);
            Assert.NotEmpty(errors);
        }

        // Requiring `continuation` on luotsi-command.v1 must break legacy v0.1.0 envelopes
        var requireContinuationSchema = MutateSchema(
            Path.Join(GetSchemasDirectory(), "luotsi-command.v1.schema.json"),
            static root => root["required"]!.AsArray().Add("continuation"));
        using (var legacyDoc = JsonDocument.Parse(File.ReadAllText(Path.Join(fixturesDir, "command-legacy-v0.1.0.json"))))
        {
            var errors = validator.ValidateWithOverride(legacyDoc.RootElement, "luotsi-command.v1.schema.json", requireContinuationSchema.RootElement);
            Assert.NotEmpty(errors);
        }

        // Disallowing additionalProperties on luotsi-run-summary.v1 must break additive-field run-summary fixtures
        var closedRunSummarySchema = MutateSchema(
            Path.Join(GetSchemasDirectory(), "luotsi-run-summary.v1.schema.json"),
            static root => root["additionalProperties"] = false);
        using (var summaryDoc = JsonDocument.Parse(File.ReadAllText(Path.Join(fixturesDir, "run-summary-v1.json"))))
        {
            var errors = validator.ValidateWithOverride(summaryDoc.RootElement, "luotsi-run-summary.v1.schema.json", closedRunSummarySchema.RootElement);
            Assert.NotEmpty(errors);
        }
    }

    private static void AssertValid(SchemaValidator validator, JsonElement instance, string schemaFile, string label)
    {
        var errors = validator.Validate(instance, schemaFile);
        Assert.True(errors.Count == 0, $"{label} failed '{schemaFile}':\n{string.Join('\n', errors)}");
    }

    private static void AssertSchemaCoversEventConstants(string schemaPath, Type eventConstantsType)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(schemaPath));
        var enumValues = doc.RootElement
            .GetProperty("properties")
            .GetProperty("type")
            .GetProperty("enum")
            .EnumerateArray()
            .Select(static element => element.GetString()!)
            .ToHashSet(StringComparer.Ordinal);

        var constantValues = eventConstantsType
            .GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(static field => field.IsLiteral && !field.IsInitOnly && field.FieldType == typeof(string))
            .Select(static field => (string)field.GetRawConstantValue()!)
            .ToArray();

        Assert.NotEmpty(constantValues);
        foreach (var constant in constantValues)
        {
            Assert.True(enumValues.Contains(constant), $"Schema '{Path.GetFileName(schemaPath)}' is missing event type '{constant}'.");
        }

        Assert.Equal(constantValues.Length, enumValues.Count);
    }

    private static JsonDocument MutateSchema(string schemaPath, Action<JsonObject> mutate)
    {
        var node = JsonNode.Parse(File.ReadAllText(schemaPath))!.AsObject();
        mutate(node);
        return JsonDocument.Parse(node.ToJsonString());
    }

    private static string Sha256Hex(string text) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();

    private static string GetSchemasDirectory() =>
        Path.Join(FindRepositoryRoot(), "docs", "schemas");

    private static string GetFixturesDirectory() =>
        Path.Join(FindRepositoryRoot(), "Luotsi.Cli.Tests", "Fixtures");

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

    private sealed class SchemaValidator : IDisposable
    {
        private readonly Dictionary<string, JsonDocument> _documents;
        private readonly Dictionary<string, (string Name, JsonElement Root)> _byId;

        private SchemaValidator(Dictionary<string, JsonDocument> documents)
        {
            _documents = documents;
            _byId = new Dictionary<string, (string Name, JsonElement Root)>(StringComparer.Ordinal);
            foreach (var (name, document) in documents)
            {
                if (document.RootElement.TryGetProperty("$id", out var idElement) &&
                    idElement.ValueKind == JsonValueKind.String &&
                    idElement.GetString() is { } id)
                {
                    _byId[id] = (name, document.RootElement);
                }
            }
        }

        public static SchemaValidator Load(string schemasDirectory)
        {
            var docs = new Dictionary<string, JsonDocument>(StringComparer.Ordinal);
            foreach (var schemaFile in PublishedSchemaFiles)
            {
                var path = Path.Join(schemasDirectory, schemaFile);
                docs[schemaFile] = JsonDocument.Parse(File.ReadAllText(path));
            }

            return new SchemaValidator(docs);
        }

        public List<string> Validate(JsonElement instance, string schemaFile)
        {
            var root = _documents[schemaFile].RootElement;
            var errors = new List<string>();
            ValidateNode(instance, root, root, schemaFile, "$", errors);
            return errors;
        }

        public List<string> ValidateWithOverride(JsonElement instance, string schemaFile, JsonElement overrideRoot)
        {
            var errors = new List<string>();
            ValidateNode(instance, overrideRoot, overrideRoot, schemaFile, "$", errors);
            return errors;
        }

        public void Dispose()
        {
            foreach (var doc in _documents.Values)
            {
                doc.Dispose();
            }
        }

        private (JsonElement Target, JsonElement NextRoot, string NextName) ResolveRef(string refString, JsonElement currentRoot, string currentName)
        {
            if (refString.StartsWith('#'))
            {
                return (ResolvePointer(currentRoot, refString), currentRoot, currentName);
            }

            var hashIndex = refString.IndexOf('#', StringComparison.Ordinal);
            var filePart = hashIndex >= 0 ? refString[..hashIndex] : refString;
            var fragment = hashIndex >= 0 ? refString[hashIndex..] : "#";

            string targetName;
            JsonElement targetRoot;
            if (_documents.TryGetValue(filePart, out var doc))
            {
                targetName = filePart;
                targetRoot = doc.RootElement;
            }
            else if (_byId.TryGetValue(filePart, out var byId))
            {
                targetName = byId.Name;
                targetRoot = byId.Root;
            }
            else
            {
                throw new InvalidOperationException($"Unresolvable $ref '{refString}' from '{currentName}'.");
            }

            return (ResolvePointer(targetRoot, fragment), targetRoot, targetName);
        }

        private static JsonElement ResolvePointer(JsonElement root, string pointer)
        {
            if (string.IsNullOrEmpty(pointer) || pointer == "#")
            {
                return root;
            }

            if (!pointer.StartsWith("#/", StringComparison.Ordinal))
            {
                throw new InvalidOperationException($"Unsupported JSON pointer '{pointer}'.");
            }

            var current = root;
            foreach (var rawSegment in pointer[2..].Split('/'))
            {
                var segment = rawSegment.Replace("~1", "/", StringComparison.Ordinal).Replace("~0", "~", StringComparison.Ordinal);
                if (current.ValueKind != JsonValueKind.Object || !current.TryGetProperty(segment, out var next))
                {
                    throw new InvalidOperationException($"Unresolvable JSON pointer '{pointer}'.");
                }

                current = next;
            }

            return current;
        }

        private void ValidateNode(JsonElement instance, JsonElement schema, JsonElement rootSchema, string schemaName, string path, List<string> errors)
        {
            if (schema.ValueKind == JsonValueKind.True)
            {
                return;
            }

            if (schema.ValueKind == JsonValueKind.False)
            {
                errors.Add($"{path}: schema is false");
                return;
            }

            if (schema.TryGetProperty("$ref", out var refElement) && refElement.GetString() is { } refString)
            {
                var (target, nextRoot, nextName) = ResolveRef(refString, rootSchema, schemaName);
                ValidateNode(instance, target, nextRoot, nextName, path, errors);
            }

            if (schema.TryGetProperty("const", out var constElement) && !JsonElementEquals(instance, constElement))
            {
                errors.Add($"{path}: expected const {constElement}, got {instance}");
            }

            if (schema.TryGetProperty("enum", out var enumElement))
            {
                var matched = false;
                foreach (var allowed in enumElement.EnumerateArray())
                {
                    if (JsonElementEquals(instance, allowed))
                    {
                        matched = true;
                        break;
                    }
                }

                if (!matched)
                {
                    errors.Add($"{path}: value {instance} is not in enum {enumElement}");
                }
            }

            if (schema.TryGetProperty("type", out var typeElement))
            {
                var matchedType = typeElement.ValueKind == JsonValueKind.Array
                    ? typeElement.EnumerateArray().Any(item => MatchesType(instance, item.GetString()!))
                    : MatchesType(instance, typeElement.GetString()!);

                if (!matchedType)
                {
                    errors.Add($"{path}: expected type {typeElement}, got {instance.ValueKind}");
                    return;
                }
            }

            if (instance.ValueKind == JsonValueKind.String)
            {
                var str = instance.GetString()!;
                if (schema.TryGetProperty("minLength", out var minLengthElement) && str.Length < minLengthElement.GetInt32())
                {
                    errors.Add($"{path}: string length {str.Length} < minLength {minLengthElement.GetInt32()}");
                }

                if (schema.TryGetProperty("pattern", out var patternElement) &&
                    patternElement.GetString() is { } pattern &&
                    !Regex.IsMatch(str, pattern))
                {
                    errors.Add($"{path}: string '{str}' does not match pattern '{pattern}'");
                }

                if (schema.TryGetProperty("format", out var formatElement) &&
                    string.Equals(formatElement.GetString(), "date-time", StringComparison.Ordinal) &&
                    !IsValidRfc3339DateTime(str))
                {
                    errors.Add($"{path}: string '{str}' is not a valid RFC 3339 date-time");
                }
            }

            if (instance.ValueKind == JsonValueKind.Number && schema.TryGetProperty("minimum", out var minElement))
            {
                if (instance.GetDouble() < minElement.GetDouble())
                {
                    errors.Add($"{path}: number {instance} < minimum {minElement}");
                }
            }

            if (instance.ValueKind == JsonValueKind.Object)
            {
                if (schema.TryGetProperty("required", out var requiredElement))
                {
                    foreach (var req in requiredElement.EnumerateArray())
                    {
                        var reqName = req.GetString()!;
                        if (!instance.TryGetProperty(reqName, out _))
                        {
                            errors.Add($"{path}: missing required property '{reqName}'");
                        }
                    }
                }

                var hasProperties = schema.TryGetProperty("properties", out var propertiesElement) && propertiesElement.ValueKind == JsonValueKind.Object;
                var hasAdditional = schema.TryGetProperty("additionalProperties", out var additionalElement);

                foreach (var property in instance.EnumerateObject())
                {
                    if (hasProperties && propertiesElement.TryGetProperty(property.Name, out var propSchema))
                    {
                        ValidateNode(property.Value, propSchema, rootSchema, schemaName, $"{path}.{property.Name}", errors);
                    }
                    else if (hasAdditional)
                    {
                        if (additionalElement.ValueKind == JsonValueKind.False)
                        {
                            errors.Add($"{path}: additional property '{property.Name}' is disallowed");
                        }
                        else if (additionalElement.ValueKind == JsonValueKind.Object)
                        {
                            ValidateNode(property.Value, additionalElement, rootSchema, schemaName, $"{path}.{property.Name}", errors);
                        }
                    }
                }
            }

            if (instance.ValueKind == JsonValueKind.Array)
            {
                var items = instance.EnumerateArray().ToArray();
                if (schema.TryGetProperty("minItems", out var minItemsElement) && items.Length < minItemsElement.GetInt32())
                {
                    errors.Add($"{path}: array length {items.Length} < minItems {minItemsElement.GetInt32()}");
                }

                var startIndex = 0;
                if (schema.TryGetProperty("prefixItems", out var prefixItemsElement) && prefixItemsElement.ValueKind == JsonValueKind.Array)
                {
                    var prefixSchemas = prefixItemsElement.EnumerateArray().ToArray();
                    for (var i = 0; i < prefixSchemas.Length && i < items.Length; i++)
                    {
                        ValidateNode(items[i], prefixSchemas[i], rootSchema, schemaName, $"{path}[{i}]", errors);
                    }

                    startIndex = prefixSchemas.Length;
                }

                if (schema.TryGetProperty("items", out var itemsSchema))
                {
                    for (var i = startIndex; i < items.Length; i++)
                    {
                        ValidateNode(items[i], itemsSchema, rootSchema, schemaName, $"{path}[{i}]", errors);
                    }
                }
            }

            if (schema.TryGetProperty("allOf", out var allOfElement))
            {
                foreach (var sub in allOfElement.EnumerateArray())
                {
                    ValidateNode(instance, sub, rootSchema, schemaName, path, errors);
                }
            }

            if (schema.TryGetProperty("anyOf", out var anyOfElement))
            {
                var anyMatched = false;
                foreach (var sub in anyOfElement.EnumerateArray())
                {
                    var subErrors = new List<string>();
                    ValidateNode(instance, sub, rootSchema, schemaName, path, subErrors);
                    if (subErrors.Count == 0)
                    {
                        anyMatched = true;
                        break;
                    }
                }

                if (!anyMatched)
                {
                    errors.Add($"{path}: did not match anyOf");
                }
            }

            if (schema.TryGetProperty("oneOf", out var oneOfElement))
            {
                var matchCount = 0;
                foreach (var sub in oneOfElement.EnumerateArray())
                {
                    var subErrors = new List<string>();
                    ValidateNode(instance, sub, rootSchema, schemaName, path, subErrors);
                    if (subErrors.Count == 0)
                    {
                        matchCount++;
                    }
                }

                if (matchCount != 1)
                {
                    errors.Add($"{path}: expected exactly 1 oneOf match, got {matchCount}");
                }
            }

            if (schema.TryGetProperty("not", out var notElement))
            {
                var subErrors = new List<string>();
                ValidateNode(instance, notElement, rootSchema, schemaName, path, subErrors);
                if (subErrors.Count == 0)
                {
                    errors.Add($"{path}: matched disallowed 'not' schema");
                }
            }

            if (schema.TryGetProperty("if", out var ifElement))
            {
                var ifErrors = new List<string>();
                ValidateNode(instance, ifElement, rootSchema, schemaName, path, ifErrors);
                if (ifErrors.Count == 0)
                {
                    if (schema.TryGetProperty("then", out var thenElement))
                    {
                        ValidateNode(instance, thenElement, rootSchema, schemaName, path, errors);
                    }
                }
                else if (schema.TryGetProperty("else", out var elseElement))
                {
                    ValidateNode(instance, elseElement, rootSchema, schemaName, path, errors);
                }
            }
        }

        private static bool MatchesType(JsonElement instance, string expectedType) => expectedType switch
        {
            "null" => instance.ValueKind == JsonValueKind.Null,
            "boolean" => instance.ValueKind is JsonValueKind.True or JsonValueKind.False,
            "integer" => instance.ValueKind == JsonValueKind.Number && IsWholeNumber(instance),
            "number" => instance.ValueKind == JsonValueKind.Number,
            "string" => instance.ValueKind == JsonValueKind.String,
            "array" => instance.ValueKind == JsonValueKind.Array,
            "object" => instance.ValueKind == JsonValueKind.Object,
            _ => throw new InvalidOperationException($"Unsupported JSON Schema type '{expectedType}'.")
        };

        private static bool IsWholeNumber(JsonElement element)
        {
            if (element.TryGetInt64(out _))
            {
                return true;
            }

            return element.TryGetDouble(out var d) && double.IsFinite(d) && Math.Truncate(d) == d;
        }

        private static bool IsValidRfc3339DateTime(string value) =>
            Rfc3339DateTimeRegex().IsMatch(value) &&
            DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out _);

        private static bool JsonElementEquals(JsonElement left, JsonElement right)
        {
            if (left.ValueKind != right.ValueKind)
            {
                return false;
            }

            switch (left.ValueKind)
            {
                case JsonValueKind.Null:
                case JsonValueKind.True:
                case JsonValueKind.False:
                    return true;
                case JsonValueKind.String:
                    return string.Equals(left.GetString(), right.GetString(), StringComparison.Ordinal);
                case JsonValueKind.Number:
                    if (left.TryGetDecimal(out var leftDec) && right.TryGetDecimal(out var rightDec))
                    {
                        return leftDec == rightDec;
                    }

                    return left.GetDouble().Equals(right.GetDouble());
                case JsonValueKind.Array:
                {
                    if (left.GetArrayLength() != right.GetArrayLength())
                    {
                        return false;
                    }

                    var leftEnum = left.EnumerateArray();
                    var rightEnum = right.EnumerateArray();
                    while (leftEnum.MoveNext() && rightEnum.MoveNext())
                    {
                        if (!JsonElementEquals(leftEnum.Current, rightEnum.Current))
                        {
                            return false;
                        }
                    }

                    return true;
                }
                case JsonValueKind.Object:
                {
                    var leftProps = left.EnumerateObject().ToDictionary(static p => p.Name, static p => p.Value, StringComparer.Ordinal);
                    var rightProps = right.EnumerateObject().ToDictionary(static p => p.Name, static p => p.Value, StringComparer.Ordinal);
                    if (leftProps.Count != rightProps.Count)
                    {
                        return false;
                    }

                    foreach (var (name, leftVal) in leftProps)
                    {
                        if (!rightProps.TryGetValue(name, out var rightVal) || !JsonElementEquals(leftVal, rightVal))
                        {
                            return false;
                        }
                    }

                    return true;
                }
                default:
                    return false;
            }
        }
    }

    [GeneratedRegex(@"^\d{4}-\d{2}-\d{2}[Tt ]\d{2}:\d{2}:\d{2}(?:\.\d+)?(?:[Zz]|[+-]\d{2}:\d{2})$")]
    private static partial Regex Rfc3339DateTimeRegex();
}
