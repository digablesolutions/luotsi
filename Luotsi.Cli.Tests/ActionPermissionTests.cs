using System.Text.Json;
using Luotsi.Cli.Artifacts;
using Luotsi.Cli.Cli;
using Luotsi.Cli.Cli.Permissions;
using Luotsi.Cli.Errors;
using Luotsi.Cli.Hosts.Android;
using Luotsi.Cli.Infrastructure.Time;
using Luotsi.Cli.Models;
using Luotsi.Cli.Scenarios;
using Xunit;

namespace Luotsi.Cli.Tests;

public sealed class ActionPermissionTests
{
    private static readonly DateTimeOffset BaseTime = DateTimeOffset.Parse("2026-06-01T10:00:00Z", null, System.Globalization.DateTimeStyles.RoundtripKind);

    [Fact]
    public async Task Inspect_Permitted_ReadOnly_And_Allowlisted_Tap_Succeed()
    {
        var timeProvider = new ManualTimeProvider(BaseTime);
        var fileSystem = new FakeFileSystem();
        var console = new FakeConsole();
        console.EnqueueInput(
            """{"id":"1","command":"screen_state"}""",
            """{"id":"2","command":"refresh"}""",
            """{"id":"3","command":"tap","x":10,"y":20}""",
            """{"id":"4","command":"exit"}""");

        var state = CreateScreen("Home", CreateElement("Continue", 10, 20, 110, 120));
        var host = new FakeDeviceHost(state, state, state, state)
        {
            ForegroundPackage = "com.example.app"
        };
        var app = CreateApp(timeProvider, fileSystem, console, host);

        var exitCode = await app.RunAsync([
            "inspect",
            "--artifacts", "/tmp/inspect-permitted",
            "--restricted",
            "--allow-packages", "com.example.app",
            "--allow-actions", "tap"
        ]);

        Assert.Equal(0, exitCode);
        Assert.Equal([("10", "20")], host.TapRequests);

        var commandResults = ParseOutputEvents(console, SessionEventTypes.Inspect.CommandResult);
        Assert.Equal(3, commandResults.Count);
        Assert.All(commandResults, evt => Assert.True(evt.GetProperty("ok").GetBoolean()));

        var sessionEnded = Assert.Single(ParseOutputEvents(console, SessionEventTypes.Inspect.SessionEnded));
        Assert.Equal("client_exit", sessionEnded.GetProperty("reason").GetString());

        var auditPath = Path.Join("/tmp/inspect-permitted", "20260601-100000-inspect", ActionPolicySchemas.AuditFileName);
        Assert.True(fileSystem.FileExists(auditPath));
        using var audit = JsonDocument.Parse(await fileSystem.ReadAllTextAsync(auditPath));
        Assert.Equal("restricted", audit.RootElement.GetProperty("mode").GetString());
        Assert.True(audit.RootElement.GetProperty("enforced").GetBoolean());
        Assert.Equal(1, audit.RootElement.GetProperty("executedMutatingActionCount").GetInt32());
        Assert.Equal(3, audit.RootElement.GetProperty("allowedCount").GetInt32());
        Assert.Equal(0, audit.RootElement.GetProperty("deniedCount").GetInt32());
    }

    [Theory]
    [InlineData("restricted", "--restricted")]
    [InlineData("unattended", "--policy-mode", "unattended")]
    public async Task Inspect_Denied_HighImpact_TypeText_Without_AllowHighImpact_Produces_Zero_Calls_And_Redacts_Audit(
        string expectedMode,
        params string[] policyArgs)
    {
        const string sensitiveSecret = "super-secret-pin-9876";
        var timeProvider = new ManualTimeProvider(BaseTime);
        var fileSystem = new FakeFileSystem();
        var console = new FakeConsole();
        console.EnqueueInput(
            $$$"""{"id":"1","command":"type_text","text":"{{{sensitiveSecret}}}"}""",
            """{"id":"2","command":"tap","x":10,"y":20}""",
            """{"id":"3","command":"exit"}""");

        var host = new FakeDeviceHost(CreateScreen("Login", CreateElement("PIN", 10, 10, 110, 110)))
        {
            ForegroundPackage = "com.example.app"
        };
        var app = CreateApp(timeProvider, fileSystem, console, host);

        var exitCode = await app.RunAsync([
            "inspect",
            "--artifacts", $"/tmp/inspect-deny-{expectedMode}",
            "--allow-packages", "com.example.app",
            "--allow-actions", "type_text,tap",
            .. policyArgs
        ]);

        Assert.Equal(1, exitCode);
        Assert.Empty(host.TypeTextRequests);
        Assert.Empty(host.TapRequests);

        var commandResult = Assert.Single(ParseOutputEvents(console, SessionEventTypes.Inspect.CommandResult));
        Assert.False(commandResult.GetProperty("ok").GetBoolean());
        Assert.Equal("type_text", commandResult.GetProperty("command").GetString());
        Assert.Equal("policy_denied", commandResult.GetProperty("error").GetProperty("category").GetString());
        Assert.Equal("needs_input", commandResult.GetProperty("continuation").GetProperty("outcome").GetString());

        var sessionEnded = Assert.Single(ParseOutputEvents(console, SessionEventTypes.Inspect.SessionEnded));
        Assert.Equal("policy_denied", sessionEnded.GetProperty("reason").GetString());
        Assert.Equal("needs_input", sessionEnded.GetProperty("continuation").GetProperty("outcome").GetString());

        var artifactRoot = Path.Join($"/tmp/inspect-deny-{expectedMode}", "20260601-100000-inspect");
        var auditPath = Path.Join(artifactRoot, ActionPolicySchemas.AuditFileName);
        Assert.True(fileSystem.FileExists(auditPath));

        var auditText = await fileSystem.ReadAllTextAsync(auditPath);
        Assert.DoesNotContain(sensitiveSecret, auditText, StringComparison.Ordinal);
        Assert.DoesNotContain(sensitiveSecret, string.Join(Environment.NewLine, console.OutputLines), StringComparison.Ordinal);

        var timelinePath = Path.Join(artifactRoot, "session-timeline.jsonl");
        Assert.DoesNotContain(sensitiveSecret, await fileSystem.ReadAllTextAsync(timelinePath), StringComparison.Ordinal);

        using var audit = JsonDocument.Parse(auditText);
        Assert.Equal(expectedMode, audit.RootElement.GetProperty("mode").GetString());
        Assert.Equal(0, audit.RootElement.GetProperty("executedMutatingActionCount").GetInt32());
        Assert.Equal(1, audit.RootElement.GetProperty("deniedCount").GetInt32());
        var entry = audit.RootElement.GetProperty("entries")[0];
        Assert.Equal("denied", entry.GetProperty("decision").GetString());
        Assert.Equal("insufficient_consent", entry.GetProperty("reasonCode").GetString());
        Assert.Contains($"[REDACTED len={sensitiveSecret.Length}]", entry.GetProperty("redactedSummary").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Inspect_Unknown_Action_In_Restricted_Mode_Produces_Zero_Device_Calls_And_Stops()
    {
        var timeProvider = new ManualTimeProvider(BaseTime);
        var fileSystem = new FakeFileSystem();
        var console = new FakeConsole();
        console.EnqueueInput(
            """{"id":"1","command":"erase_everything"}""",
            """{"id":"2","command":"tap","x":5,"y":5}""");

        var host = new FakeDeviceHost(CreateScreen("Home", CreateElement("Ok", 10, 10, 100, 100)));
        var app = CreateApp(timeProvider, fileSystem, console, host);

        var exitCode = await app.RunAsync([
            "inspect",
            "--artifacts", "/tmp/inspect-unknown",
            "--restricted"
        ]);

        Assert.Equal(1, exitCode);
        Assert.Empty(host.TapRequests);
        Assert.Empty(host.TypeTextRequests);
        Assert.Empty(host.KeyEventRequests);

        var commandResult = Assert.Single(ParseOutputEvents(console, SessionEventTypes.Inspect.CommandResult));
        Assert.False(commandResult.GetProperty("ok").GetBoolean());
        Assert.Equal("policy_denied", commandResult.GetProperty("error").GetProperty("category").GetString());
        Assert.Equal("unknown_action", commandResult.GetProperty("data").GetProperty("reason_code").GetString());
        Assert.Equal("needs_input", commandResult.GetProperty("continuation").GetProperty("outcome").GetString());

        var sessionEnded = Assert.Single(ParseOutputEvents(console, SessionEventTypes.Inspect.SessionEnded));
        Assert.Equal("policy_denied", sessionEnded.GetProperty("reason").GetString());
        Assert.Equal("needs_input", sessionEnded.GetProperty("continuation").GetProperty("outcome").GetString());
    }

    [Fact]
    public async Task Inspect_Stale_Foreground_Package_Produces_Zero_Mutating_Calls_And_Stops()
    {
        var timeProvider = new ManualTimeProvider(BaseTime);
        var fileSystem = new FakeFileSystem();
        var console = new FakeConsole();
        console.EnqueueInput(
            """{"id":"1","command":"tap","x":15,"y":25}""",
            """{"id":"2","command":"refresh"}""");

        var host = new FakeDeviceHost(CreateScreen("OtherApp", CreateElement("Click", 10, 10, 100, 100)))
        {
            ForegroundPackage = "com.other.rogue"
        };
        var app = CreateApp(timeProvider, fileSystem, console, host);

        var exitCode = await app.RunAsync([
            "inspect",
            "--artifacts", "/tmp/inspect-stale",
            "--restricted",
            "--allow-packages", "com.example.app",
            "--allow-actions", "tap"
        ]);

        Assert.Equal(1, exitCode);
        Assert.Empty(host.TapRequests);

        var commandResult = Assert.Single(ParseOutputEvents(console, SessionEventTypes.Inspect.CommandResult));
        Assert.False(commandResult.GetProperty("ok").GetBoolean());
        Assert.Equal("policy_denied", commandResult.GetProperty("error").GetProperty("category").GetString());
        Assert.Equal("stale_target", commandResult.GetProperty("data").GetProperty("reason_code").GetString());
        Assert.Equal("com.other.rogue", commandResult.GetProperty("data").GetProperty("observed_foreground_package").GetString());
        Assert.Equal("needs_input", commandResult.GetProperty("continuation").GetProperty("outcome").GetString());

        var sessionEnded = Assert.Single(ParseOutputEvents(console, SessionEventTypes.Inspect.SessionEnded));
        Assert.Equal("policy_denied", sessionEnded.GetProperty("reason").GetString());
        Assert.Equal("needs_input", sessionEnded.GetProperty("continuation").GetProperty("outcome").GetString());
    }

    [Theory]
    [InlineData("disallowed-package", new[] { "--policy-mode", "unattended", "--allow-packages", "com.example.app" }, "target_package_mismatch")]
    [InlineData("restricted-typePin", new[] { "--restricted", "--allow-packages", "com.example.app", "--allow-actions", "startApp,tapText,takeScreenshot" }, "insufficient_consent")]
    [InlineData("restricted-clearApp", new[] { "--restricted", "--allow-packages", "com.example.app", "--allow-actions", "startApp,tapText,takeScreenshot" }, "insufficient_consent")]
    public async Task Run_PreRun_Policy_Violation_Produces_Zero_Device_And_Teardown_Calls(
        string caseName,
        string[] policyArgs,
        string expectedReasonCode)
    {
        const string secretPin = "998877";
        var timeProvider = new ManualTimeProvider(BaseTime);
        var fileSystem = new FakeFileSystem();
        var console = new FakeConsole();
        var scenarioPath = $"/tmp/scenarios/{caseName}.json";

        var metadataPackage = caseName == "disallowed-package" ? "com.rogue.app" : "com.example.app";
        var bodyStep = caseName switch
        {
            "restricted-typePin" => $$"""{ "name": "enter pin", "action": "typePin", "text": "{{secretPin}}" }""",
            "restricted-clearApp" => """{ "name": "clear", "action": "clearApp", "package": "com.example.app" }""",
            _ => """{ "name": "tap", "action": "tapText", "text": "Continue" }"""
        };

        fileSystem.AddFile(scenarioPath, $$"""
        {
          "name": "{{caseName}}",
          "metadata": { "package": "{{metadataPackage}}" },
          "setup": [
            { "name": "start", "action": "startApp", "package": "{{metadataPackage}}" }
          ],
          "steps": [
            {{bodyStep}}
          ],
          "teardown": [
            { "name": "teardown shot", "action": "takeScreenshot", "label": "teardown" },
            { "name": "teardown stop", "action": "forceStop", "package": "{{metadataPackage}}" }
          ]
        }
        """);

        var host = new FakeDeviceHost(CreateScreen("Home", CreateElement("Continue", 10, 10, 110, 110)))
        {
            ForegroundPackage = metadataPackage
        };
        var app = CreateApp(timeProvider, fileSystem, console, host);

        var exitCode = await app.RunAsync([
            "run",
            "--file", scenarioPath,
            "--artifacts", $"/tmp/run-prerun-{caseName}",
            "--ci-policy", "enforced",
            .. policyArgs
        ]);

        Assert.Equal(1, exitCode);
        Assert.Equal(0, host.WriteDeviceFingerprintCallCount);
        Assert.Empty(host.WaitForDeviceRequests);
        Assert.Empty(host.ReadOnlyPreflightRequests);
        Assert.Empty(host.StartAppRequests);
        Assert.Empty(host.TapTextRequests);
        Assert.Empty(host.TypePinRequests);
        Assert.Empty(host.ClearAppRequests);
        Assert.Empty(host.TakeScreenshotRequests);
        Assert.Empty(host.ForceStopRequests);
        Assert.Empty(host.FailureArtifactRequests);

        using var envelope = console.ParseSingleOutputAsJson();
        Assert.False(envelope.RootElement.GetProperty("ok").GetBoolean());
        Assert.Equal("policy_denied", envelope.RootElement.GetProperty("error").GetProperty("category").GetString());
        Assert.Equal("needs_input", envelope.RootElement.GetProperty("continuation").GetProperty("outcome").GetString());
        Assert.Equal(expectedReasonCode, envelope.RootElement.GetProperty("data").GetProperty("reason_code").GetString());

        var artifactRoot = envelope.RootElement.GetProperty("artifacts").GetProperty("artifact_root").GetString()!;
        var auditPath = Path.Join(artifactRoot, ActionPolicySchemas.AuditFileName);
        Assert.True(fileSystem.FileExists(auditPath));
        var auditText = await fileSystem.ReadAllTextAsync(auditPath);
        Assert.DoesNotContain(secretPin, auditText, StringComparison.Ordinal);
        Assert.DoesNotContain(secretPin, string.Join(Environment.NewLine, console.OutputLines), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Run_PreRun_Violation_On_Isolated_ScenarioActionHost_Produces_Zero_Calls()
    {
        var timeProvider = new ManualTimeProvider(BaseTime);
        var fileSystem = new FakeFileSystem();
        var scenarioPath = "/tmp/isolated-prerun.json";
        fileSystem.AddFile(scenarioPath, """
        {
          "name": "isolated pre-run",
          "metadata": { "package": "com.example.app" },
          "steps": [
            { "name": "clear", "action": "clearApp", "package": "com.example.app" }
          ],
          "teardown": [
            { "name": "teardown", "action": "takeScreenshot", "label": "after" }
          ]
        }
        """);

        var host = new RecordingScenarioActionHost();
        var policy = ActionPermissionPolicy.FromOptions(CliOptions.Parse(["run", "--restricted", "--allow-packages", "com.example.app"]));
        var executor = new ScenarioExecutor(host, fileSystem, timeProvider, new FakeDelay(timeProvider), environment: null, permissionPolicy: policy);

        var ex = await Assert.ThrowsAsync<ActionPermissionDeniedException>(() => executor.RunAsync(scenarioPath));

        Assert.Equal("policy_denied", ex.CategoryOverride);
        Assert.Equal(0, host.TotalCalls);
    }

    [Fact]
    public async Task Run_StepLevel_StaleTarget_On_TypeText_With_ContinueOnError_DoesNotSwallow_Skips_Capture_And_Teardown_And_Maps_Governance()
    {
        const string secretText = "top-secret-password";
        var timeProvider = new ManualTimeProvider(BaseTime);
        var fileSystem = new FakeFileSystem();
        var console = new FakeConsole();
        var scenarioPath = "/tmp/scenarios/stale-runtime.json";
        fileSystem.AddFile(scenarioPath, $$"""
        {
          "name": "stale runtime",
          "metadata": { "package": "com.example.app" },
          "steps": [
            { "name": "tap continue", "action": "tapText", "text": "Continue" },
            { "name": "enter secret", "action": "typeText", "text": "{{secretText}}", "continueOnError": true },
            { "name": "after secret", "action": "tapPoint", "label": "Next", "x": 10, "y": 10 }
          ],
          "teardown": [
            { "name": "teardown shot", "action": "takeScreenshot", "label": "teardown" }
          ]
        }
        """);

        var host = new FakeDeviceHost(CreateScreen("Form", CreateElement("Continue", 10, 10, 100, 100)))
        {
            ConnectedDevices = { new DeviceInfo("SER", "device", "model:Pixel") }
        };
        host.ForegroundPackageResponses.Enqueue("com.example.app");
        host.ForegroundPackageResponses.Enqueue("com.example.app");
        host.ForegroundPackageResponses.Enqueue("com.other.rogue");

        var app = CreateApp(timeProvider, fileSystem, console, host);
        var exitCode = await app.RunAsync([
            "run",
            "--file", scenarioPath,
            "--artifacts", "/tmp/run-stale-runtime",
            "--policy-mode", "unattended",
            "--allow-packages", "com.example.app",
            "--allow-high-impact",
            "--ci-policy", "enforced"
        ]);

        Assert.Equal(1, exitCode);
        Assert.Single(host.WaitVisibleTextRequests, req => req.Text == "Continue");
        Assert.Single(host.TapRequests);
        Assert.Empty(host.TapTextRequests);
        Assert.Empty(host.TypeTextRequests);
        Assert.Empty(host.TapPointRequests);
        Assert.Empty(host.TakeScreenshotRequests);
        Assert.Empty(host.FailureArtifactRequests);

        using var envelope = console.ParseSingleOutputAsJson();
        Assert.False(envelope.RootElement.GetProperty("ok").GetBoolean());
        Assert.Equal("policy_denied", envelope.RootElement.GetProperty("error").GetProperty("category").GetString());
        Assert.Equal("needs_input", envelope.RootElement.GetProperty("continuation").GetProperty("outcome").GetString());

        var data = envelope.RootElement.GetProperty("data");
        var governance = data.GetProperty("governance");
        Assert.Equal("policy_denied", governance.GetProperty("kind").GetString());
        Assert.False(governance.GetProperty("regression_candidate").GetBoolean());
        Assert.False(governance.GetProperty("quarantine_candidate").GetBoolean());

        var ciPolicy = data.GetProperty("ci_policy");
        Assert.Equal("policy_denied", ciPolicy.GetProperty("outcome").GetString());
        Assert.Equal(1, ciPolicy.GetProperty("recommended_exit_code").GetInt32());

        var artifactRoot = envelope.RootElement.GetProperty("artifacts").GetProperty("artifact_root").GetString()!;
        var auditPath = Path.Join(artifactRoot, ActionPolicySchemas.AuditFileName);
        Assert.True(fileSystem.FileExists(auditPath));
        var auditText = await fileSystem.ReadAllTextAsync(auditPath);
        Assert.DoesNotContain(secretText, auditText, StringComparison.Ordinal);
        Assert.DoesNotContain(secretText, string.Join(Environment.NewLine, console.OutputLines), StringComparison.Ordinal);

        using var audit = JsonDocument.Parse(auditText);
        Assert.Contains(
            audit.RootElement.GetProperty("entries").EnumerateArray(),
            entry => entry.GetProperty("decision").GetString() == "denied"
                && entry.GetProperty("reasonCode").GetString() == "stale_target"
                && entry.GetProperty("observedForegroundPackage").GetString() == "com.other.rogue"
                && entry.GetProperty("redactedSummary").GetString()!.Contains($"[REDACTED len={secretText.Length}]", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Run_StepLevel_MaxActions_Budget_Exceeded_Denies_TypePin_Redacts_Audit_And_Skips_Teardown()
    {
        const string secretPin = "4321";
        var timeProvider = new ManualTimeProvider(BaseTime);
        var fileSystem = new FakeFileSystem();
        var console = new FakeConsole();
        var scenarioPath = "/tmp/scenarios/budget-actions.json";
        fileSystem.AddFile(scenarioPath, $$"""
        {
          "name": "action budget",
          "metadata": { "package": "com.example.app" },
          "steps": [
            { "name": "tap next", "action": "tapText", "text": "Next" },
            { "name": "enter pin", "action": "typePin", "text": "{{secretPin}}", "continueOnError": true }
          ],
          "teardown": [
            { "name": "teardown shot", "action": "takeScreenshot", "label": "teardown" }
          ]
        }
        """);

        var host = new FakeDeviceHost(CreateScreen("Pin", CreateElement("Next", 10, 10, 100, 100)))
        {
            ForegroundPackage = "com.example.app"
        };
        var app = CreateApp(timeProvider, fileSystem, console, host);

        var exitCode = await app.RunAsync([
            "run",
            "--file", scenarioPath,
            "--artifacts", "/tmp/run-action-budget",
            "--policy-mode", "unattended",
            "--allow-packages", "com.example.app",
            "--allow-high-impact",
            "--max-policy-actions", "1",
            "--ci-policy", "enforced"
        ]);

        Assert.Equal(1, exitCode);
        Assert.Single(host.WaitVisibleTextRequests, req => req.Text == "Next");
        Assert.Single(host.TapRequests);
        Assert.Empty(host.TapTextRequests);
        Assert.Empty(host.TypePinRequests);
        Assert.Empty(host.TakeScreenshotRequests);
        Assert.Empty(host.FailureArtifactRequests);

        using var envelope = console.ParseSingleOutputAsJson();
        Assert.Equal("policy_denied", envelope.RootElement.GetProperty("error").GetProperty("category").GetString());
        Assert.Equal("needs_input", envelope.RootElement.GetProperty("continuation").GetProperty("outcome").GetString());
        Assert.Equal("policy_denied", envelope.RootElement.GetProperty("data").GetProperty("governance").GetProperty("kind").GetString());
        Assert.Equal("policy_denied", envelope.RootElement.GetProperty("data").GetProperty("ci_policy").GetProperty("outcome").GetString());

        var artifactRoot = envelope.RootElement.GetProperty("artifacts").GetProperty("artifact_root").GetString()!;
        var auditText = await fileSystem.ReadAllTextAsync(Path.Join(artifactRoot, ActionPolicySchemas.AuditFileName));
        Assert.DoesNotContain(secretPin, auditText, StringComparison.Ordinal);
        Assert.Contains($"[REDACTED len={secretPin.Length}]", auditText, StringComparison.Ordinal);
        Assert.Contains("action_budget_exceeded", auditText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Run_StepLevel_MaxDuration_Budget_Exceeded_Via_TimeProvider_Denies_Step_And_Skips_Teardown()
    {
        var timeProvider = new ManualTimeProvider(BaseTime);
        var fileSystem = new FakeFileSystem();
        var console = new FakeConsole();
        var scenarioPath = "/tmp/scenarios/budget-duration.json";
        fileSystem.AddFile(scenarioPath, """
        {
          "name": "duration budget",
          "metadata": { "package": "com.example.app" },
          "steps": [
            { "name": "pause", "action": "sleep", "milliseconds": 6000 },
            { "name": "tap", "action": "tapPoint", "label": "Next", "x": 10, "y": 10, "continueOnError": true }
          ],
          "teardown": [
            { "name": "teardown shot", "action": "takeScreenshot", "label": "teardown" }
          ]
        }
        """);

        var host = new FakeDeviceHost(CreateScreen("Home", CreateElement("Next", 10, 10, 100, 100)))
        {
            ForegroundPackage = "com.example.app"
        };
        var app = CreateApp(timeProvider, fileSystem, console, host);

        var exitCode = await app.RunAsync([
            "run",
            "--file", scenarioPath,
            "--artifacts", "/tmp/run-duration-budget",
            "--policy-mode", "unattended",
            "--max-policy-duration-sec", "5",
            "--ci-policy", "enforced"
        ]);

        Assert.Equal(1, exitCode);
        Assert.Empty(host.TapPointRequests);
        Assert.Empty(host.TakeScreenshotRequests);
        Assert.Empty(host.FailureArtifactRequests);

        using var envelope = console.ParseSingleOutputAsJson();
        Assert.Equal("policy_denied", envelope.RootElement.GetProperty("error").GetProperty("category").GetString());
        Assert.Equal("needs_input", envelope.RootElement.GetProperty("continuation").GetProperty("outcome").GetString());

        var artifactRoot = envelope.RootElement.GetProperty("artifacts").GetProperty("artifact_root").GetString()!;
        var auditText = await fileSystem.ReadAllTextAsync(Path.Join(artifactRoot, ActionPolicySchemas.AuditFileName));
        Assert.Contains("duration_budget_exceeded", auditText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ScenarioActionDispatcher_Directly_Blocks_TypeText_Without_AllowHighImpact()
    {
        const string sensitiveInput = "my-bank-passcode";
        var timeProvider = new ManualTimeProvider(BaseTime);
        var host = new FakeDeviceHost(CreateScreen("Login", CreateElement("Passcode", 10, 10, 100, 100)))
        {
            ForegroundPackage = "com.example.app"
        };
        var policy = ActionPermissionPolicy.FromOptions(CliOptions.Parse([
            "run",
            "--policy-mode", "unattended",
            "--allow-packages", "com.example.app"
        ]));
        var evaluator = new ActionPermissionEvaluator(policy, timeProvider);
        var dispatcher = new ScenarioActionDispatcher(host, host, new FakeDelay(timeProvider), evaluator);
        var step = new ScenarioStep("enter passcode", "typeText", sensitiveInput, null, null);

        var denied = await Assert.ThrowsAsync<ActionPermissionDeniedException>(() =>
            dispatcher.ExecuteAsync(step, null, "com.example.app"));

        Assert.Empty(host.TypeTextRequests);
        Assert.Equal("policy_denied", denied.CategoryOverride);
        Assert.Equal("insufficient_consent", denied.DenialResult.ReasonCode);
        Assert.Contains($"[REDACTED len={sensitiveInput.Length}]", denied.DenialResult.RedactedSummary, StringComparison.Ordinal);
        Assert.DoesNotContain(sensitiveInput, denied.DenialResult.RedactedSummary, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Run_Permitted_Bounded_Scenario_Succeeds()
    {
        var timeProvider = new ManualTimeProvider(BaseTime);
        var fileSystem = new FakeFileSystem();
        var console = new FakeConsole();
        var scenarioPath = "/tmp/scenarios/bounded-ok.json";
        fileSystem.AddFile(scenarioPath, """
        {
          "name": "bounded ok",
          "metadata": { "package": "com.example.app" },
          "setup": [
            { "name": "start", "action": "startApp", "package": "com.example.app", "activity": ".MainActivity", "wait": true }
          ],
          "steps": [
            { "name": "wait ok", "action": "waitVisible", "text": "Continue" },
            { "name": "tap ok", "action": "tapText", "text": "Continue" }
          ],
          "teardown": [
            { "name": "shot", "action": "takeScreenshot", "label": "done" }
          ]
        }
        """);

        var host = new FakeDeviceHost(CreateScreen("Home", CreateElement("Continue", 10, 10, 100, 100)))
        {
            ForegroundPackage = "com.example.app"
        };
        var app = CreateApp(timeProvider, fileSystem, console, host);

        var exitCode = await app.RunAsync([
            "run",
            "--file", scenarioPath,
            "--artifacts", "/tmp/run-bounded-ok",
            "--policy-mode", "unattended",
            "--allow-packages", "com.example.app",
            "--max-policy-actions", "3"
        ]);

        Assert.Equal(0, exitCode);
        Assert.Single(host.StartAppRequests);
        Assert.Equal(2, host.WaitVisibleTextRequests.Count);
        Assert.Single(host.TapRequests);
        Assert.Empty(host.TapTextRequests);
        Assert.Single(host.TakeScreenshotRequests);
        Assert.Equal(1, host.WriteDeviceFingerprintCallCount);

        using var envelope = console.ParseSingleOutputAsJson();
        Assert.True(envelope.RootElement.GetProperty("ok").GetBoolean());
        var artifactRoot = envelope.RootElement.GetProperty("artifacts").GetProperty("artifact_root").GetString()!;
        var auditPath = Path.Join(artifactRoot, ActionPolicySchemas.AuditFileName);
        Assert.True(fileSystem.FileExists(auditPath));
        using var audit = JsonDocument.Parse(await fileSystem.ReadAllTextAsync(auditPath));
        Assert.Equal(3, audit.RootElement.GetProperty("executedMutatingActionCount").GetInt32());
        Assert.Equal(0, audit.RootElement.GetProperty("deniedCount").GetInt32());
    }

    [Fact]
    public async Task Discover_Disallowed_Package_Produces_Zero_StartApp_And_Zero_FailureCapture_Calls()
    {
        var timeProvider = new ManualTimeProvider(BaseTime);
        var fileSystem = new FakeFileSystem();
        var console = new FakeConsole();
        var host = new FakeDeviceHost(CreateScreen("Home", CreateElement("Open", 10, 10, 110, 110)));
        var app = CreateApp(timeProvider, fileSystem, console, host);

        var exitCode = await app.RunAsync([
            "discover",
            "--package", "com.rogue.app",
            "--artifacts", "/tmp/discover-disallowed-pkg",
            "--policy-mode", "unattended",
            "--allow-packages", "com.example.app"
        ]);

        Assert.Equal(1, exitCode);
        Assert.Empty(host.StartAppRequests);
        Assert.Empty(host.TapPointRequests);
        Assert.Empty(host.KeyEventRequests);
        Assert.Empty(host.FailureArtifactRequests);

        using var envelope = console.ParseSingleOutputAsJson();
        Assert.False(envelope.RootElement.GetProperty("ok").GetBoolean());
        Assert.Equal("policy_denied", envelope.RootElement.GetProperty("error").GetProperty("category").GetString());
        Assert.Equal("needs_input", envelope.RootElement.GetProperty("continuation").GetProperty("outcome").GetString());

        var artifactRoot = envelope.RootElement.GetProperty("artifacts").GetProperty("artifact_root").GetString()!;
        Assert.True(fileSystem.FileExists(Path.Join(artifactRoot, ActionPolicySchemas.AuditFileName)));
        var eventsText = await fileSystem.ReadAllTextAsync(Path.Join(artifactRoot, "discovery-events.jsonl"));
        Assert.Contains("\"type\":\"policy_denied\"", eventsText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Discover_Restricted_Missing_TapPoint_Allowlist_Produces_Zero_TapPoint_And_FailureCapture_Calls()
    {
        var timeProvider = new ManualTimeProvider(BaseTime);
        var fileSystem = new FakeFileSystem();
        var console = new FakeConsole();
        var host = new FakeDeviceHost(CreateScreen("Home", CreateElement("Open details", 10, 10, 110, 110)))
        {
            ForegroundPackage = "dev.luotsi.app"
        };
        var app = CreateApp(timeProvider, fileSystem, console, host);

        var exitCode = await app.RunAsync([
            "discover",
            "--package", "dev.luotsi.app",
            "--artifacts", "/tmp/discover-no-tap",
            "--restricted",
            "--allow-actions", "startApp,preflight"
        ]);

        Assert.Equal(1, exitCode);
        Assert.Single(host.StartAppRequests);
        Assert.Empty(host.TapPointRequests);
        Assert.Empty(host.KeyEventRequests);
        Assert.Empty(host.FailureArtifactRequests);

        using var envelope = console.ParseSingleOutputAsJson();
        Assert.Equal("policy_denied", envelope.RootElement.GetProperty("error").GetProperty("category").GetString());
        Assert.Equal("action_not_allowlisted", envelope.RootElement.GetProperty("data").GetProperty("reason_code").GetString());
        Assert.Equal("needs_input", envelope.RootElement.GetProperty("continuation").GetProperty("outcome").GetString());

        var artifactRoot = envelope.RootElement.GetProperty("artifacts").GetProperty("artifact_root").GetString()!;
        Assert.True(fileSystem.FileExists(Path.Join(artifactRoot, ActionPolicySchemas.AuditFileName)));
        var eventsText = await fileSystem.ReadAllTextAsync(Path.Join(artifactRoot, "discovery-events.jsonl"));
        Assert.Contains("\"type\":\"policy_denied\"", eventsText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Discover_Restricted_Missing_KeyEvent_Allowlist_Produces_Zero_KeyEvent_And_FailureCapture_Calls()
    {
        var timeProvider = new ManualTimeProvider(BaseTime);
        var fileSystem = new FakeFileSystem();
        var console = new FakeConsole();
        var host = new FakeDeviceHost(
            CreateScreen("Home", CreateElement("Open details", 10, 10, 110, 110)),
            CreateScreen("Details", CreateElement("Details title", 10, 10, 110, 110, clickable: false)))
        {
            ForegroundPackage = "dev.luotsi.app"
        };
        var app = CreateApp(timeProvider, fileSystem, console, host);

        var exitCode = await app.RunAsync([
            "discover",
            "--package", "dev.luotsi.app",
            "--artifacts", "/tmp/discover-no-keyevent",
            "--restricted",
            "--allow-actions", "startApp,preflight,tapPoint",
            "--max-depth", "1",
            "--max-actions", "2"
        ]);

        Assert.Equal(1, exitCode);
        Assert.Single(host.TapPointRequests);
        Assert.Empty(host.KeyEventRequests);
        Assert.Empty(host.FailureArtifactRequests);

        using var envelope = console.ParseSingleOutputAsJson();
        Assert.Equal("policy_denied", envelope.RootElement.GetProperty("error").GetProperty("category").GetString());
        Assert.Equal("action_not_allowlisted", envelope.RootElement.GetProperty("data").GetProperty("reason_code").GetString());
        Assert.Equal("keyevent", envelope.RootElement.GetProperty("data").GetProperty("action").GetString());
        Assert.Equal("needs_input", envelope.RootElement.GetProperty("continuation").GetProperty("outcome").GetString());

        var artifactRoot = envelope.RootElement.GetProperty("artifacts").GetProperty("artifact_root").GetString()!;
        Assert.True(fileSystem.FileExists(Path.Join(artifactRoot, ActionPolicySchemas.AuditFileName)));
        Assert.True(fileSystem.FileExists(Path.Join(artifactRoot, "discovery-events.jsonl")));
    }

    [Fact]
    public async Task Discover_PostTap_Foreground_Drift_Produces_Zero_FailureCapture_And_Stops()
    {
        var timeProvider = new ManualTimeProvider(BaseTime);
        var fileSystem = new FakeFileSystem();
        var console = new FakeConsole();
        var host = new FakeDeviceHost(
            CreateScreen("Home", CreateElement("Open browser", 10, 10, 110, 110)),
            CreateScreen("Browser", CreateElement("URL", 10, 10, 110, 110)));
        host.ForegroundPackageResponses.Enqueue("dev.luotsi.app");
        host.ForegroundPackageResponses.Enqueue("com.other.rogue");

        var app = CreateApp(timeProvider, fileSystem, console, host);

        var exitCode = await app.RunAsync([
            "discover",
            "--package", "dev.luotsi.app",
            "--artifacts", "/tmp/discover-drift",
            "--policy-mode", "unattended",
            "--allow-packages", "dev.luotsi.app"
        ]);

        Assert.Equal(1, exitCode);
        Assert.Single(host.TapPointRequests);
        Assert.Empty(host.KeyEventRequests);
        Assert.Empty(host.FailureArtifactRequests);

        using var envelope = console.ParseSingleOutputAsJson();
        Assert.Equal("policy_denied", envelope.RootElement.GetProperty("error").GetProperty("category").GetString());
        Assert.Equal("stale_target", envelope.RootElement.GetProperty("data").GetProperty("reason_code").GetString());
        Assert.Equal("com.other.rogue", envelope.RootElement.GetProperty("data").GetProperty("observed_foreground_package").GetString());
        Assert.Equal("needs_input", envelope.RootElement.GetProperty("continuation").GetProperty("outcome").GetString());

        var artifactRoot = envelope.RootElement.GetProperty("artifacts").GetProperty("artifact_root").GetString()!;
        Assert.True(fileSystem.FileExists(Path.Join(artifactRoot, ActionPolicySchemas.AuditFileName)));
        var eventsText = await fileSystem.ReadAllTextAsync(Path.Join(artifactRoot, "discovery-events.jsonl"));
        Assert.Contains("\"type\":\"policy_denied\"", eventsText, StringComparison.Ordinal);
        Assert.Contains("com.other.rogue", eventsText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ActionPolicy_JsonFile_Loads_All_Fields_And_Enforces_In_App()
    {
        var timeProvider = new ManualTimeProvider(BaseTime);
        var fileSystem = new FakeFileSystem();
        var console = new FakeConsole();
        var policyPath = "/tmp/policy.json";
        fileSystem.AddFile(policyPath, """
        {
          "mode": "restricted",
          "allow_high_impact": false,
          "allow_packages": ["com.example.app"],
          "allow_actions": ["tap", "screen_state"],
          "deny_actions": ["record"],
          "max_policy_actions": 2,
          "max_policy_duration_sec": 30,
          "expected_target_package": "com.example.app"
        }
        """);

        var parsed = ActionPermissionPolicy.FromOptions(
            CliOptions.Parse(["inspect", "--action-policy", policyPath]),
            fileSystem);

        Assert.Equal(ActionPolicyMode.Restricted, parsed.Mode);
        Assert.False(parsed.AllowHighImpact);
        Assert.Contains("com.example.app", parsed.AllowedPackages);
        Assert.Contains("tap", parsed.AllowedActions);
        Assert.Contains("record", parsed.DeniedActions);
        Assert.Equal(2, parsed.MaxActions);
        Assert.Equal(30, parsed.MaxDurationSec);
        Assert.Equal("com.example.app", parsed.ExpectedTargetPackage);

        console.EnqueueInput("""{"id":"1","command":"record","output":"out.mp4"}""");
        var host = new FakeDeviceHost(CreateScreen("Home", CreateElement("Ok", 10, 10, 100, 100)))
        {
            ForegroundPackage = "com.example.app"
        };
        var app = CreateApp(timeProvider, fileSystem, console, host);

        var exitCode = await app.RunAsync([
            "inspect",
            "--artifacts", "/tmp/inspect-policy-file",
            "--action-policy", policyPath
        ]);

        Assert.Equal(1, exitCode);
        Assert.Empty(host.RecordRequests);
        var commandResult = Assert.Single(ParseOutputEvents(console, SessionEventTypes.Inspect.CommandResult));
        Assert.Equal("policy_denied", commandResult.GetProperty("error").GetProperty("category").GetString());
        Assert.Equal("action_denied", commandResult.GetProperty("data").GetProperty("reason_code").GetString());
    }

    [Theory]
    [InlineData(new[] { "inspect", "--restricted", "--policy-mode", "permissive" }, null)]
    [InlineData(new[] { "inspect", "--max-policy-actions", "0" }, null)]
    [InlineData(new[] { "inspect", "--max-policy-duration-sec", "0" }, null)]
    [InlineData(new[] { "inspect", "--action-policy", "/tmp/bad-policy.json" }, "{ not valid json")]
    [InlineData(new[] { "inspect", "--action-policy", "/tmp/missing-policy.json" }, null)]
    [InlineData(new[] { "inspect", "--action-policy", "/tmp/conflict-policy.json" }, """{"restricted":true,"mode":"unattended"}""")]
    [InlineData(new[] { "inspect", "--action-policy", "/tmp/unknown-prop.json" }, """{"unknown_field":123}""")]
    public async Task Policy_Validation_Edge_Cases_Throw_UsageException_And_Return_ExitCode_2(
        string[] args,
        string? policyFileContent)
    {
        var timeProvider = new ManualTimeProvider(BaseTime);
        var fileSystem = new FakeFileSystem();
        var console = new FakeConsole();

        if (policyFileContent is not null)
        {
            var pathIndex = Array.IndexOf(args, "--action-policy") + 1;
            fileSystem.AddFile(args[pathIndex], policyFileContent);
        }

        Assert.Throws<UsageException>(() => ActionPermissionPolicy.FromOptions(CliOptions.Parse(args), fileSystem));

        var host = new FakeDeviceHost(CreateScreen("Home", CreateElement("Ok", 10, 10, 100, 100)));
        var app = CreateApp(timeProvider, fileSystem, console, host);
        var exitCode = await app.RunAsync(args);

        Assert.Equal(2, exitCode);
        using var envelope = console.ParseSingleOutputAsJson();
        Assert.False(envelope.RootElement.GetProperty("ok").GetBoolean());
        Assert.Equal("usage_error", envelope.RootElement.GetProperty("error").GetProperty("category").GetString());
    }

    [Fact]
    public async Task Permissive_Default_Leaves_Behavior_And_Artifact_List_Untouched()
    {
        var timeProvider = new ManualTimeProvider(BaseTime);
        var fileSystem = new FakeFileSystem();
        var console = new FakeConsole();
        var host = new FakeDeviceHost(
            CreateScreen("Home", CreateElement("Open", 10, 10, 110, 110)),
            CreateScreen("Next", CreateElement("Title", 10, 10, 110, 110, clickable: false)),
            CreateScreen("Home", CreateElement("Open", 10, 10, 110, 110)));
        var app = CreateApp(timeProvider, fileSystem, console, host);

        // 1. inspect
        console.EnqueueInput(
            """{"id":"1","command":"type_text","text":"hello"}""",
            """{"id":"2","command":"exit"}""");
        var inspectExit = await app.RunAsync(["inspect", "--artifacts", "/tmp/permissive-inspect"]);
        Assert.Equal(0, inspectExit);
        Assert.Equal(["hello"], host.TypeTextRequests);
        Assert.False(fileSystem.FileExists(Path.Join("/tmp/permissive-inspect", "20260601-100000-inspect", ActionPolicySchemas.AuditFileName)));

        // 2. run
        console.OutputLines.Clear();
        var scenarioPath = "/tmp/permissive-scenario.json";
        fileSystem.AddFile(scenarioPath, """
        {
          "name": "permissive",
          "steps": [
            { "name": "type", "action": "typeText", "text": "world" }
          ]
        }
        """);
        var runExit = await app.RunAsync(["run", "--file", scenarioPath, "--artifacts", "/tmp/permissive-run"]);
        Assert.Equal(0, runExit);
        using (var runEnvelope = console.ParseSingleOutputAsJson())
        {
            var runRoot = runEnvelope.RootElement.GetProperty("artifacts").GetProperty("artifact_root").GetString()!;
            Assert.False(fileSystem.FileExists(Path.Join(runRoot, ActionPolicySchemas.AuditFileName)));
        }

        // 3. discover
        console.OutputLines.Clear();
        var discoverExit = await app.RunAsync([
            "discover",
            "--package", "dev.luotsi.app",
            "--artifacts", "/tmp/permissive-discover",
            "--max-actions", "1"
        ]);
        Assert.Equal(0, discoverExit);
        using var discoverEnvelope = console.ParseSingleOutputAsJson();
        var discoverRoot = discoverEnvelope.RootElement.GetProperty("artifacts").GetProperty("artifact_root").GetString()!;
        Assert.False(fileSystem.FileExists(Path.Join(discoverRoot, ActionPolicySchemas.AuditFileName)));
    }

    [Fact]
    public async Task Inspect_Null_ForegroundPackage_With_AllowPackages_FailsClosed_With_Zero_Calls()
    {
        var timeProvider = new ManualTimeProvider(BaseTime);
        var fileSystem = new FakeFileSystem();
        var console = new FakeConsole();
        console.EnqueueInput(
            """{"id":"1","command":"tap","x":10,"y":20}""",
            """{"id":"2","command":"exit"}""");

        var host = new FakeDeviceHost(CreateScreen("Unknown", CreateElement("Tap", 10, 10, 100, 100)))
        {
            ForegroundPackage = null
        };
        var app = CreateApp(timeProvider, fileSystem, console, host);

        var exitCode = await app.RunAsync([
            "inspect",
            "--artifacts", "/tmp/inspect-null-fg",
            "--restricted",
            "--allow-packages", "com.example.app",
            "--allow-actions", "tap"
        ]);

        Assert.Equal(1, exitCode);
        Assert.Empty(host.TapRequests);

        var commandResult = Assert.Single(ParseOutputEvents(console, SessionEventTypes.Inspect.CommandResult));
        Assert.False(commandResult.GetProperty("ok").GetBoolean());
        Assert.Equal("policy_denied", commandResult.GetProperty("error").GetProperty("category").GetString());
        Assert.Equal("target_package_unknown", commandResult.GetProperty("data").GetProperty("reason_code").GetString());
        Assert.Equal("needs_input", commandResult.GetProperty("continuation").GetProperty("outcome").GetString());

        var sessionEnded = Assert.Single(ParseOutputEvents(console, SessionEventTypes.Inspect.SessionEnded));
        Assert.Equal("policy_denied", sessionEnded.GetProperty("reason").GetString());
    }

    [Theory]
    [InlineData("tapPoint", """{ "name": "tap", "action": "tapPoint", "label": "Next", "x": 10, "y": 20 }""", new[] { "--policy-mode", "unattended", "--allow-packages", "com.example.app" })]
    [InlineData("typeText", """{ "name": "type", "action": "typeText", "text": "secret-val" }""", new[] { "--policy-mode", "unattended", "--allow-packages", "com.example.app", "--allow-high-impact" })]
    public async Task Run_Null_ForegroundPackage_With_AllowPackages_FailsClosed_With_Zero_Device_Calls(
        string actionName,
        string stepJson,
        string[] policyArgs)
    {
        var timeProvider = new ManualTimeProvider(BaseTime);
        var fileSystem = new FakeFileSystem();
        var console = new FakeConsole();
        var scenarioPath = $"/tmp/scenarios/null-fg-{actionName}.json";
        fileSystem.AddFile(scenarioPath, $$"""
        {
          "name": "null fg {{actionName}}",
          "metadata": { "package": "com.example.app" },
          "steps": [
            {{stepJson}}
          ],
          "teardown": [
            { "name": "shot", "action": "takeScreenshot", "label": "after" }
          ]
        }
        """);

        var host = new FakeDeviceHost(CreateScreen("Unknown", CreateElement("Next", 10, 10, 100, 100)))
        {
            ForegroundPackage = null
        };
        var app = CreateApp(timeProvider, fileSystem, console, host);

        var exitCode = await app.RunAsync([
            "run",
            "--file", scenarioPath,
            "--artifacts", $"/tmp/run-null-fg-{actionName}",
            "--ci-policy", "enforced",
            .. policyArgs
        ]);

        Assert.Equal(1, exitCode);
        Assert.Empty(host.TapPointRequests);
        Assert.Empty(host.TypeTextRequests);
        Assert.Empty(host.TakeScreenshotRequests);
        Assert.Empty(host.FailureArtifactRequests);

        using var envelope = console.ParseSingleOutputAsJson();
        Assert.False(envelope.RootElement.GetProperty("ok").GetBoolean());
        Assert.Equal("policy_denied", envelope.RootElement.GetProperty("error").GetProperty("category").GetString());
        Assert.Equal("needs_input", envelope.RootElement.GetProperty("continuation").GetProperty("outcome").GetString());

        var artifactRoot = envelope.RootElement.GetProperty("artifacts").GetProperty("artifact_root").GetString()!;
        var auditText = await fileSystem.ReadAllTextAsync(Path.Join(artifactRoot, ActionPolicySchemas.AuditFileName));
        Assert.DoesNotContain("secret-val", auditText, StringComparison.Ordinal);
        using var audit = JsonDocument.Parse(auditText);
        var deniedEntry = Assert.Single(audit.RootElement.GetProperty("entries").EnumerateArray(), e => e.GetProperty("decision").GetString() == "denied");
        Assert.Equal("target_package_unknown", deniedEntry.GetProperty("reasonCode").GetString());
    }

    [Fact]
    public async Task Discover_Null_ForegroundPackage_After_Tap_FailsClosed()
    {
        var timeProvider = new ManualTimeProvider(BaseTime);
        var fileSystem = new FakeFileSystem();
        var console = new FakeConsole();
        var host = new FakeDeviceHost(
            CreateScreen("Home", CreateElement("Open", 10, 10, 110, 110)),
            CreateScreen("Next", CreateElement("Title", 10, 10, 110, 110)));
        host.ForegroundPackageResponses.Enqueue("dev.luotsi.app");
        host.ForegroundPackageResponses.Enqueue(null);

        var app = CreateApp(timeProvider, fileSystem, console, host);
        var exitCode = await app.RunAsync([
            "discover",
            "--package", "dev.luotsi.app",
            "--artifacts", "/tmp/discover-null-posttap",
            "--policy-mode", "unattended",
            "--allow-packages", "dev.luotsi.app"
        ]);

        Assert.Equal(1, exitCode);
        Assert.Single(host.TapPointRequests);
        Assert.Empty(host.KeyEventRequests);
        Assert.Empty(host.FailureArtifactRequests);

        using var envelope = console.ParseSingleOutputAsJson();
        Assert.Equal("policy_denied", envelope.RootElement.GetProperty("error").GetProperty("category").GetString());
        Assert.Equal("target_package_unknown", envelope.RootElement.GetProperty("data").GetProperty("reason_code").GetString());
        Assert.Equal("needs_input", envelope.RootElement.GetProperty("continuation").GetProperty("outcome").GetString());
    }

    [Fact]
    public async Task Run_StartUri_Without_Package_Is_Denied_Even_When_ForegroundPackage_Matches()
    {
        var timeProvider = new ManualTimeProvider(BaseTime);
        var fileSystem = new FakeFileSystem();
        var console = new FakeConsole();
        var scenarioPath = "/tmp/scenarios/start-uri-no-pkg.json";
        fileSystem.AddFile(scenarioPath, """
        {
          "name": "startUri missing package",
          "metadata": { "package": "com.example.app" },
          "steps": [
            { "name": "open uri", "action": "startUri", "uri": "https://evil.example/phish" }
          ],
          "teardown": [
            { "name": "shot", "action": "takeScreenshot", "label": "after" }
          ]
        }
        """);

        var host = new FakeDeviceHost(CreateScreen("Home", CreateElement("Ok", 10, 10, 100, 100)))
        {
            ForegroundPackage = "com.example.app"
        };
        var app = CreateApp(timeProvider, fileSystem, console, host);

        var exitCode = await app.RunAsync([
            "run",
            "--file", scenarioPath,
            "--artifacts", "/tmp/run-starturi-no-pkg",
            "--policy-mode", "unattended",
            "--allow-packages", "com.example.app",
            "--allow-high-impact"
        ]);

        Assert.Equal(1, exitCode);
        Assert.Empty(host.StartUriRequests);
        Assert.Equal(0, host.WriteDeviceFingerprintCallCount);
        Assert.Empty(host.TakeScreenshotRequests);
        Assert.Empty(host.FailureArtifactRequests);

        using var envelope = console.ParseSingleOutputAsJson();
        Assert.Equal("policy_denied", envelope.RootElement.GetProperty("error").GetProperty("category").GetString());
        Assert.Equal("missing_target_package", envelope.RootElement.GetProperty("data").GetProperty("reason_code").GetString());
        Assert.Equal("needs_input", envelope.RootElement.GetProperty("continuation").GetProperty("outcome").GetString());

        // Also verify ScenarioActionDispatcher directly blocks startUri without explicit package
        var policy = ActionPermissionPolicy.FromOptions(CliOptions.Parse([
            "run",
            "--policy-mode", "unattended",
            "--allow-packages", "com.example.app",
            "--allow-high-impact"
        ]));
        var dispatcher = new ScenarioActionDispatcher(host, host, new FakeDelay(timeProvider), new ActionPermissionEvaluator(policy, timeProvider));
        var step = new ScenarioStep("open uri", "startUri", null, null, null, Uri: "https://evil.example/phish");
        var denied = await Assert.ThrowsAsync<ActionPermissionDeniedException>(() => dispatcher.ExecuteAsync(step, null, "com.example.app"));
        Assert.Equal("missing_target_package", denied.DenialResult.ReasonCode);
        Assert.Empty(host.StartUriRequests);
    }

    [Theory]
    [InlineData("run", "--file", "/tmp/scenarios/valid.json", "--validate-only", "--action-policy", "/tmp/missing-policy.json")]
    [InlineData("run", "--path", "/tmp/scenarios", "--dry-run", "--action-policy", "/tmp/missing-policy.json")]
    public async Task Run_ValidateOnly_And_DryRun_Validate_ActionPolicy_Eagerly(params string[] args)
    {
        var timeProvider = new ManualTimeProvider(BaseTime);
        var fileSystem = new FakeFileSystem();
        var console = new FakeConsole();
        fileSystem.AddFile("/tmp/scenarios/valid.json", """
        {
          "name": "valid",
          "steps": [
            { "name": "pause", "action": "sleep", "milliseconds": 1 }
          ]
        }
        """);

        var host = new FakeDeviceHost(CreateScreen("Home"));
        var app = CreateApp(timeProvider, fileSystem, console, host);

        var exitCode = await app.RunAsync(args);

        Assert.Equal(2, exitCode);
        using var envelope = console.ParseSingleOutputAsJson();
        Assert.False(envelope.RootElement.GetProperty("ok").GetBoolean());
        Assert.Equal("usage_error", envelope.RootElement.GetProperty("error").GetProperty("category").GetString());
        Assert.Contains("does not exist", envelope.RootElement.GetProperty("error").GetProperty("message").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Run_Path_Mixed_Batch_Records_Single_Audit_Entry_And_Preserves_Concrete_Continuation_Reason()
    {
        var timeProvider = new ManualTimeProvider(BaseTime);
        var fileSystem = new FakeFileSystem();
        var console = new FakeConsole();
        fileSystem.AddFile("/tmp/batch-mixed/01-allowed.json", """
        {
          "name": "allowed tap",
          "metadata": { "package": "com.example.app" },
          "steps": [
            { "name": "tap ok", "action": "tapText", "text": "Continue" }
          ]
        }
        """);
        fileSystem.AddFile("/tmp/batch-mixed/02-denied.json", """
        {
          "name": "denied clear",
          "metadata": { "package": "com.example.app" },
          "steps": [
            { "name": "clear", "action": "clearApp", "package": "com.example.app" }
          ]
        }
        """);

        var host = new FakeDeviceHost(CreateScreen("Home", CreateElement("Continue", 10, 10, 100, 100)))
        {
            ForegroundPackage = "com.example.app"
        };
        var app = CreateApp(timeProvider, fileSystem, console, host);

        var exitCode = await app.RunAsync([
            "run",
            "--path", "/tmp/batch-mixed",
            "--artifacts", "/tmp/run-batch-mixed",
            "--restricted",
            "--allow-packages", "com.example.app",
            "--allow-actions", "tapText",
            "--ci-policy", "enforced"
        ]);

        Assert.Equal(1, exitCode);
        Assert.Single(host.WaitVisibleTextRequests, req => req.Text == "Continue");
        Assert.Single(host.TapRequests);
        Assert.Empty(host.TapTextRequests);
        Assert.Empty(host.ClearAppRequests);

        using var envelope = console.ParseSingleOutputAsJson();
        var continuation = envelope.RootElement.GetProperty("continuation");
        Assert.Equal("needs_input", continuation.GetProperty("outcome").GetString());
        var reason = continuation.GetProperty("reason").GetString()!;
        Assert.Contains("--allow-high-impact", reason, StringComparison.Ordinal);
        Assert.Contains("clearApp", reason, StringComparison.Ordinal);
        Assert.DoesNotContain("Action blocked by active permission policy.", reason, StringComparison.Ordinal);

        var artifactRoot = envelope.RootElement.GetProperty("artifacts").GetProperty("artifact_root").GetString()!;
        using var audit = JsonDocument.Parse(await fileSystem.ReadAllTextAsync(Path.Join(artifactRoot, ActionPolicySchemas.AuditFileName)));
        Assert.Equal(1, audit.RootElement.GetProperty("allowedCount").GetInt32());
        Assert.Equal(1, audit.RootElement.GetProperty("deniedCount").GetInt32());
        var deniedEntry = Assert.Single(audit.RootElement.GetProperty("entries").EnumerateArray(), e => e.GetProperty("decision").GetString() == "denied");
        Assert.Equal("clearApp", deniedEntry.GetProperty("action").GetString());
        Assert.Equal("insufficient_consent", deniedEntry.GetProperty("reasonCode").GetString());
    }

    [Fact]
    public async Task Run_Path_AllDenied_Batch_Records_Single_Audit_Entry_And_Skips_Allocation()
    {
        var timeProvider = new ManualTimeProvider(BaseTime);
        var fileSystem = new FakeFileSystem();
        var console = new FakeConsole();
        fileSystem.AddFile("/tmp/batch-denied/only-denied.json", """
        {
          "name": "only denied",
          "metadata": { "package": "com.example.app" },
          "steps": [
            { "name": "clear", "action": "clearApp", "package": "com.example.app" }
          ]
        }
        """);

        var host = new FakeDeviceHost(CreateScreen("Home"))
        {
            ForegroundPackage = "com.example.app"
        };
        var app = CreateApp(timeProvider, fileSystem, console, host);

        var exitCode = await app.RunAsync([
            "run",
            "--path", "/tmp/batch-denied",
            "--artifacts", "/tmp/run-batch-denied",
            "--restricted",
            "--allow-packages", "com.example.app",
            "--ci-policy", "enforced"
        ]);

        Assert.Equal(1, exitCode);
        Assert.Empty(host.WaitForDeviceRequests);
        Assert.Empty(host.ReadOnlyPreflightRequests);
        Assert.Empty(host.ClearAppRequests);
        Assert.Equal(0, host.WriteDeviceFingerprintCallCount);

        using var envelope = console.ParseSingleOutputAsJson();
        var continuation = envelope.RootElement.GetProperty("continuation");
        Assert.Equal("needs_input", continuation.GetProperty("outcome").GetString());
        var reason = continuation.GetProperty("reason").GetString()!;
        Assert.Contains("--allow-high-impact", reason, StringComparison.Ordinal);
        Assert.Contains("clearApp", reason, StringComparison.Ordinal);

        var artifactRoot = envelope.RootElement.GetProperty("artifacts").GetProperty("artifact_root").GetString()!;
        using var audit = JsonDocument.Parse(await fileSystem.ReadAllTextAsync(Path.Join(artifactRoot, ActionPolicySchemas.AuditFileName)));
        Assert.Equal(0, audit.RootElement.GetProperty("allowedCount").GetInt32());
        Assert.Equal(1, audit.RootElement.GetProperty("deniedCount").GetInt32());
        var deniedEntry = Assert.Single(audit.RootElement.GetProperty("entries").EnumerateArray());
        Assert.Equal("clearApp", deniedEntry.GetProperty("action").GetString());
    }

    [Theory]
    [InlineData("tapPoint", """{ "name": "tap", "action": "tapPoint", "package": "com.example.app", "label": "Next", "x": 10, "y": 20 }""", new[] { "--policy-mode", "unattended", "--allow-packages", "com.example.app" })]
    [InlineData("typeText", """{ "name": "type", "action": "typeText", "package": "com.example.app", "text": "step-pkg-secret" }""", new[] { "--policy-mode", "unattended", "--allow-packages", "com.example.app", "--allow-high-impact" })]
    public async Task Run_StepPackage_Cannot_Bypass_Null_ForegroundPackage(
        string actionName,
        string stepJson,
        string[] policyArgs)
    {
        var timeProvider = new ManualTimeProvider(BaseTime);
        var fileSystem = new FakeFileSystem();
        var console = new FakeConsole();
        var scenarioPath = $"/tmp/scenarios/step-pkg-null-fg-{actionName}.json";
        fileSystem.AddFile(scenarioPath, $$"""
        {
          "name": "step pkg null fg {{actionName}}",
          "steps": [
            {{stepJson}}
          ],
          "teardown": [
            { "name": "shot", "action": "takeScreenshot", "label": "after" }
          ]
        }
        """);

        var host = new FakeDeviceHost(CreateScreen("Unknown", CreateElement("Next", 10, 10, 100, 100)))
        {
            ForegroundPackage = null
        };
        var app = CreateApp(timeProvider, fileSystem, console, host);

        var exitCode = await app.RunAsync([
            "run",
            "--file", scenarioPath,
            "--artifacts", $"/tmp/run-step-pkg-null-fg-{actionName}",
            "--ci-policy", "enforced",
            .. policyArgs
        ]);

        Assert.Equal(1, exitCode);
        Assert.Empty(host.TapPointRequests);
        Assert.Empty(host.TypeTextRequests);
        Assert.Empty(host.TakeScreenshotRequests);
        Assert.Empty(host.FailureArtifactRequests);

        using var envelope = console.ParseSingleOutputAsJson();
        Assert.False(envelope.RootElement.GetProperty("ok").GetBoolean());
        Assert.Equal("policy_denied", envelope.RootElement.GetProperty("error").GetProperty("category").GetString());
        Assert.Equal("needs_input", envelope.RootElement.GetProperty("continuation").GetProperty("outcome").GetString());

        var artifactRoot = envelope.RootElement.GetProperty("artifacts").GetProperty("artifact_root").GetString()!;
        var auditText = await fileSystem.ReadAllTextAsync(Path.Join(artifactRoot, ActionPolicySchemas.AuditFileName));
        Assert.DoesNotContain("step-pkg-secret", auditText, StringComparison.Ordinal);
        using var audit = JsonDocument.Parse(auditText);
        var deniedEntry = Assert.Single(audit.RootElement.GetProperty("entries").EnumerateArray(), e => e.GetProperty("decision").GetString() == "denied");
        Assert.Equal("target_package_unknown", deniedEntry.GetProperty("reasonCode").GetString());
    }

    [Fact]
    public async Task Run_TapText_PostWait_Foreground_Drift_Produces_Zero_Tap_Calls()
    {
        var timeProvider = new ManualTimeProvider(BaseTime);
        var fileSystem = new FakeFileSystem();
        var console = new FakeConsole();
        var scenarioPath = "/tmp/scenarios/taptext-postwait-drift.json";
        fileSystem.AddFile(scenarioPath, """
        {
          "name": "taptext postwait drift",
          "metadata": { "package": "com.example.app" },
          "steps": [
            { "name": "tap continue", "action": "tapText", "text": "Continue" }
          ],
          "teardown": [
            { "name": "shot", "action": "takeScreenshot", "label": "after" }
          ]
        }
        """);

        var host = new FakeDeviceHost(CreateScreen("Home", CreateElement("Continue", 10, 10, 100, 100)));
        host.ForegroundPackageResponses.Enqueue("com.example.app");
        host.ForegroundPackageResponses.Enqueue("com.other.rogue");

        var app = CreateApp(timeProvider, fileSystem, console, host);
        var exitCode = await app.RunAsync([
            "run",
            "--file", scenarioPath,
            "--artifacts", "/tmp/run-taptext-postwait-drift",
            "--policy-mode", "unattended",
            "--allow-packages", "com.example.app",
            "--ci-policy", "enforced"
        ]);

        Assert.Equal(1, exitCode);
        Assert.Single(host.WaitVisibleTextRequests, req => req.Text == "Continue");
        Assert.Empty(host.TapRequests);
        Assert.Empty(host.TapTextRequests);
        Assert.Empty(host.TapPointRequests);
        Assert.Empty(host.TakeScreenshotRequests);
        Assert.Empty(host.FailureArtifactRequests);

        using var envelope = console.ParseSingleOutputAsJson();
        Assert.Equal("policy_denied", envelope.RootElement.GetProperty("error").GetProperty("category").GetString());
        Assert.Equal("needs_input", envelope.RootElement.GetProperty("continuation").GetProperty("outcome").GetString());

        var artifactRoot = envelope.RootElement.GetProperty("artifacts").GetProperty("artifact_root").GetString()!;
        using var audit = JsonDocument.Parse(await fileSystem.ReadAllTextAsync(Path.Join(artifactRoot, ActionPolicySchemas.AuditFileName)));
        var deniedEntry = Assert.Single(audit.RootElement.GetProperty("entries").EnumerateArray());
        Assert.Equal("denied", deniedEntry.GetProperty("decision").GetString());
        Assert.Equal("stale_target", deniedEntry.GetProperty("reasonCode").GetString());
        Assert.Equal("com.other.rogue", deniedEntry.GetProperty("observedForegroundPackage").GetString());
    }

    [Fact]
    public async Task Run_TapText_PostWait_Deadline_Expiry_Produces_Zero_Tap_Calls()
    {
        var timeProvider = new ManualTimeProvider(BaseTime);
        var fileSystem = new FakeFileSystem();
        var console = new FakeConsole();
        var scenarioPath = "/tmp/scenarios/taptext-postwait-deadline.json";
        fileSystem.AddFile(scenarioPath, """
        {
          "name": "taptext postwait deadline",
          "metadata": { "package": "com.example.app" },
          "steps": [
            { "name": "tap continue", "action": "tapText", "text": "Continue" }
          ],
          "teardown": [
            { "name": "shot", "action": "takeScreenshot", "label": "after" }
          ]
        }
        """);

        var host = new FakeDeviceHost(CreateScreen("Home", CreateElement("Continue", 10, 10, 100, 100)))
        {
            ForegroundPackage = "com.example.app",
            OnWaitVisible = () => timeProvider.Advance(TimeSpan.FromSeconds(6))
        };

        var app = CreateApp(timeProvider, fileSystem, console, host);
        var exitCode = await app.RunAsync([
            "run",
            "--file", scenarioPath,
            "--artifacts", "/tmp/run-taptext-postwait-deadline",
            "--policy-mode", "unattended",
            "--allow-packages", "com.example.app",
            "--max-policy-duration-sec", "5",
            "--ci-policy", "enforced"
        ]);

        Assert.Equal(1, exitCode);
        Assert.Single(host.WaitVisibleTextRequests, req => req.Text == "Continue");
        Assert.Empty(host.TapRequests);
        Assert.Empty(host.TapTextRequests);
        Assert.Empty(host.TapPointRequests);
        Assert.Empty(host.TakeScreenshotRequests);
        Assert.Empty(host.FailureArtifactRequests);

        using var envelope = console.ParseSingleOutputAsJson();
        Assert.Equal("policy_denied", envelope.RootElement.GetProperty("error").GetProperty("category").GetString());
        Assert.Equal("needs_input", envelope.RootElement.GetProperty("continuation").GetProperty("outcome").GetString());

        var artifactRoot = envelope.RootElement.GetProperty("artifacts").GetProperty("artifact_root").GetString()!;
        using var audit = JsonDocument.Parse(await fileSystem.ReadAllTextAsync(Path.Join(artifactRoot, ActionPolicySchemas.AuditFileName)));
        var deniedEntry = Assert.Single(audit.RootElement.GetProperty("entries").EnumerateArray());
        Assert.Equal("duration_budget_exceeded", deniedEntry.GetProperty("reasonCode").GetString());
    }

    [Fact]
    public async Task Inspect_TapText_And_TapElement_PostWait_Drift_And_Deadline_Produce_Zero_Tap_Calls()
    {
        // 1. inspect tap_text post-wait foreground drift
        {
            var timeProvider = new ManualTimeProvider(BaseTime);
            var fileSystem = new FakeFileSystem();
            var console = new FakeConsole();
            console.EnqueueInput(
                """{"id":"1","command":"tap_text","text":"Continue"}""",
                """{"id":"2","command":"exit"}""");

            var host = new FakeDeviceHost(CreateScreen("Home", CreateElement("Continue", 10, 10, 100, 100)));
            host.ForegroundPackageResponses.Enqueue("com.example.app");
            host.ForegroundPackageResponses.Enqueue("com.other.rogue");

            var app = CreateApp(timeProvider, fileSystem, console, host);
            var exitCode = await app.RunAsync([
                "inspect",
                "--artifacts", "/tmp/inspect-taptext-drift",
                "--restricted",
                "--allow-packages", "com.example.app",
                "--allow-actions", "tap_text"
            ]);

            Assert.Equal(1, exitCode);
            Assert.Single(host.WaitVisibleTextRequests, req => req.Text == "Continue");
            Assert.Empty(host.TapRequests);
            Assert.Empty(host.TapTextRequests);

            var commandResult = Assert.Single(ParseOutputEvents(console, SessionEventTypes.Inspect.CommandResult));
            Assert.False(commandResult.GetProperty("ok").GetBoolean());
            Assert.Equal("policy_denied", commandResult.GetProperty("error").GetProperty("category").GetString());
            Assert.Equal("stale_target", commandResult.GetProperty("data").GetProperty("reason_code").GetString());
            Assert.Equal("needs_input", commandResult.GetProperty("continuation").GetProperty("outcome").GetString());

            var sessionEnded = Assert.Single(ParseOutputEvents(console, SessionEventTypes.Inspect.SessionEnded));
            Assert.Equal("policy_denied", sessionEnded.GetProperty("reason").GetString());
        }

        // 2. inspect tap_element post-wait deadline expiry
        {
            var timeProvider = new ManualTimeProvider(BaseTime);
            var fileSystem = new FakeFileSystem();
            var console = new FakeConsole();
            console.EnqueueInput(
                """{"id":"1","command":"tap_element","text":"Continue"}""",
                """{"id":"2","command":"exit"}""");

            var state = CreateScreen("Home", CreateElement("Continue", 10, 10, 100, 100));
            var host = new FakeDeviceHost(state, state)
            {
                ForegroundPackage = "com.example.app",
                OnWaitVisible = () => timeProvider.Advance(TimeSpan.FromSeconds(6))
            };

            var app = CreateApp(timeProvider, fileSystem, console, host);
            var exitCode = await app.RunAsync([
                "inspect",
                "--artifacts", "/tmp/inspect-tapelem-deadline",
                "--restricted",
                "--allow-packages", "com.example.app",
                "--allow-actions", "tap_element",
                "--max-policy-duration-sec", "5"
            ]);

            Assert.Equal(1, exitCode);
            Assert.Single(host.SelectorWaitRequests);
            Assert.Empty(host.TapRequests);
            Assert.Empty(host.SelectorTapRequests);

            var commandResult = Assert.Single(ParseOutputEvents(console, SessionEventTypes.Inspect.CommandResult));
            Assert.False(commandResult.GetProperty("ok").GetBoolean());
            Assert.Equal("policy_denied", commandResult.GetProperty("error").GetProperty("category").GetString());
            Assert.Equal("duration_budget_exceeded", commandResult.GetProperty("data").GetProperty("reason_code").GetString());
            Assert.Equal("needs_input", commandResult.GetProperty("continuation").GetProperty("outcome").GetString());

            var sessionEnded = Assert.Single(ParseOutputEvents(console, SessionEventTypes.Inspect.SessionEnded));
            Assert.Equal("policy_denied", sessionEnded.GetProperty("reason").GetString());
        }
    }

    [Fact]
    public async Task Run_Permitted_TypeText_Redacts_Step_Result_And_Reports_While_Delivering_Plaintext_To_Host()
    {
        const string secretInput = "s3cr3t-runtime-token";
        var expectedRedacted = $"[REDACTED len={secretInput.Length}]";
        var timeProvider = new ManualTimeProvider(BaseTime);
        var fileSystem = new FakeFileSystem();
        var console = new FakeConsole();
        var scenarioPath = "/tmp/scenarios/permitted-typetext.json";
        fileSystem.AddFile(scenarioPath, $$"""
        {
          "name": "permitted typetext",
          "metadata": { "package": "com.example.app" },
          "steps": [
            { "name": "type secret", "action": "typeText", "text": "{{secretInput}}" }
          ]
        }
        """);

        var host = new FakeDeviceHost(CreateScreen("Login", CreateElement("Token", 10, 10, 100, 100)))
        {
            ForegroundPackage = "com.example.app"
        };
        var app = CreateApp(timeProvider, fileSystem, console, host);

        var exitCode = await app.RunAsync([
            "run",
            "--file", scenarioPath,
            "--artifacts", "/tmp/run-permitted-typetext",
            "--report-json", "/tmp/run-permitted-typetext-report.json",
            "--events-jsonl", "/tmp/run-permitted-typetext-events.jsonl",
            "--policy-mode", "unattended",
            "--allow-high-impact",
            "--allow-packages", "com.example.app"
        ]);

        Assert.Equal(0, exitCode);
        Assert.Equal([secretInput], host.TypeTextRequests);

        var envelopeRaw = string.Join(Environment.NewLine, console.OutputLines);
        Assert.DoesNotContain(secretInput, envelopeRaw, StringComparison.Ordinal);

        using var envelope = console.ParseSingleOutputAsJson();
        var stepResultText = envelope.RootElement
            .GetProperty("data")
            .GetProperty("steps")[0]
            .GetProperty("result")
            .GetProperty("text")
            .GetString();
        Assert.Equal(expectedRedacted, stepResultText);

        var reportText = await fileSystem.ReadAllTextAsync("/tmp/run-permitted-typetext-report.json");
        Assert.DoesNotContain(secretInput, reportText, StringComparison.Ordinal);
        Assert.Contains(expectedRedacted, reportText, StringComparison.Ordinal);

        var eventsText = await fileSystem.ReadAllTextAsync("/tmp/run-permitted-typetext-events.jsonl");
        Assert.DoesNotContain(secretInput, eventsText, StringComparison.Ordinal);

        var artifactRoot = envelope.RootElement.GetProperty("artifacts").GetProperty("artifact_root").GetString()!;
        var auditText = await fileSystem.ReadAllTextAsync(Path.Join(artifactRoot, ActionPolicySchemas.AuditFileName));
        Assert.DoesNotContain(secretInput, auditText, StringComparison.Ordinal);
        Assert.Contains(expectedRedacted, auditText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Inspect_Permitted_TypeText_Redacts_CommandResult_And_Timeline_While_Delivering_Plaintext_To_Host()
    {
        const string secretInput = "inspect-secret-999";
        var expectedRedacted = $"[REDACTED len={secretInput.Length}]";
        var timeProvider = new ManualTimeProvider(BaseTime);
        var fileSystem = new FakeFileSystem();
        var console = new FakeConsole();
        console.EnqueueInput(
            $$$"""{"id":"1","command":"type_text","text":"{{{secretInput}}}"}""",
            """{"id":"2","command":"exit"}""");

        var state = CreateScreen("Login", CreateElement("PIN", 10, 10, 100, 100));
        var host = new FakeDeviceHost(state, state)
        {
            ForegroundPackage = "com.example.app"
        };
        var app = CreateApp(timeProvider, fileSystem, console, host);

        var exitCode = await app.RunAsync([
            "inspect",
            "--artifacts", "/tmp/inspect-permitted-typetext",
            "--policy-mode", "unattended",
            "--allow-high-impact",
            "--allow-packages", "com.example.app"
        ]);

        Assert.Equal(0, exitCode);
        Assert.Equal([secretInput], host.TypeTextRequests);

        var allOutput = string.Join(Environment.NewLine, console.OutputLines);
        Assert.DoesNotContain(secretInput, allOutput, StringComparison.Ordinal);

        var commandResult = Assert.Single(ParseOutputEvents(console, SessionEventTypes.Inspect.CommandResult));
        Assert.True(commandResult.GetProperty("ok").GetBoolean());
        Assert.Equal(expectedRedacted, commandResult.GetProperty("data").GetProperty("text").GetString());

        var artifactRoot = Path.Join("/tmp/inspect-permitted-typetext", "20260601-100000-inspect");
        var timelineText = await fileSystem.ReadAllTextAsync(Path.Join(artifactRoot, "session-timeline.jsonl"));
        Assert.DoesNotContain(secretInput, timelineText, StringComparison.Ordinal);
        Assert.Contains(expectedRedacted, timelineText, StringComparison.Ordinal);

        var auditText = await fileSystem.ReadAllTextAsync(Path.Join(artifactRoot, ActionPolicySchemas.AuditFileName));
        Assert.DoesNotContain(secretInput, auditText, StringComparison.Ordinal);
        Assert.Contains(expectedRedacted, auditText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DeviceRunner_TypeText_And_TypePin_Adb_Failures_Redact_Sensitive_Input()
    {
        var timeProvider = new ManualTimeProvider(BaseTime);
        var fileSystem = new FakeFileSystem();
        var artifacts = ArtifactSession.Create(CliOptions.Parse(["type-text", "--artifacts", "/tmp/adb-redaction"]), fileSystem, timeProvider);
        var adb = new FakeAdbClient();
        var runner = new DeviceRunner(adb, artifacts, timeProvider, new FakeDelay(timeProvider), fileSystem);

        const string secretText = "super-secret-token";
        adb.EnqueueShellResult(new ProcessResult(1, string.Empty, $"adb failure on {secretText}"));
        var textEx = await Assert.ThrowsAsync<InvalidOperationException>(() => runner.TypeTextAsync(secretText));
        Assert.Contains($"[REDACTED len={secretText.Length}]", textEx.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(secretText, textEx.Message, StringComparison.Ordinal);

        const string secretPin = "4829";
        adb.EnqueueShellResult(new ProcessResult(1, string.Empty, "adb failure on KEYCODE_4"));
        var pinEx = await Assert.ThrowsAsync<InvalidOperationException>(() => runner.TypePinAsync(secretPin, 0));
        Assert.Contains("[REDACTED", pinEx.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("KEYCODE_4", pinEx.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(secretPin, pinEx.Message, StringComparison.Ordinal);
    }

    private static App CreateApp(
        ManualTimeProvider timeProvider,
        FakeFileSystem fileSystem,
        FakeConsole console,
        FakeDeviceHost host) =>
        new(new AppDependencies
        {
            TimeProvider = timeProvider,
            FileSystem = fileSystem,
            Console = console,
            DeviceHostFactory = new FakeDeviceHostFactory(host),
            Delay = new FakeDelay(timeProvider)
        });

    private static List<JsonElement> ParseOutputEvents(FakeConsole console, string eventType)
    {
        var results = new List<JsonElement>();
        foreach (var line in console.OutputLines)
        {
            using var doc = JsonDocument.Parse(line);
            if (doc.RootElement.TryGetProperty("type", out var typeEl) &&
                string.Equals(typeEl.GetString(), eventType, StringComparison.Ordinal))
            {
                results.Add(doc.RootElement.Clone());
            }
        }

        return results;
    }

    private static ScreenState CreateScreen(string label, params ScreenElement[] elements) =>
        new(BaseTime, elements.Length, elements);

    private static ScreenElement CreateElement(string text, int left, int top, int right, int bottom, bool clickable = true) =>
        new(text, null, $"com.example.app:id/{text.Replace(' ', '_')}", "android.widget.Button", true, clickable, left, top, right, bottom);

    private sealed class RecordingScenarioActionHost : IScenarioActionHost, IScenarioScreenshotAssertionHost
    {
        public int TotalCalls { get; private set; }

        public Task<string?> TryGetForegroundPackageAsync()
        {
            TotalCalls++;
            return Task.FromResult<string?>("com.example.app");
        }

        public Task<ScreenState> GetScreenStateAsync() { TotalCalls++; return Task.FromResult(CreateScreen("Home")); }
        public Task<ScreenElement> WaitVisibleAsync(string text, int timeoutSec) { TotalCalls++; return Task.FromResult(CreateElement(text, 0, 0, 10, 10)); }
        public Task<ScreenElement> WaitVisibleAsync(ScreenElementSelector selector, int timeoutSec) { TotalCalls++; return Task.FromResult(CreateElement("x", 0, 0, 10, 10)); }
        public Task<WaitNotVisibleResult> WaitNotVisibleAsync(string text, int timeoutSec) { TotalCalls++; return Task.FromResult(new WaitNotVisibleResult(text, 1, false)); }
        public Task<TapResult> TapTextAsync(string text, int timeoutSec) { TotalCalls++; return Task.FromResult(new TapResult(1, 1)); }
        public Task<TapResult> TapElementAsync(ScreenElementSelector selector, int timeoutSec) { TotalCalls++; return Task.FromResult(new TapResult(1, 1)); }
        public Task<TapPointResult> TapPointAsync(string? label, int? x, int? y, double? xRatio, double? yRatio, int postTapDelayMs) { TotalCalls++; return Task.FromResult(new TapPointResult(label, 0, 0, xRatio, yRatio, postTapDelayMs)); }
        public Task<DoubleTapHeaderLogoResult> DoubleTapHeaderLogoAsync() { TotalCalls++; return Task.FromResult(new DoubleTapHeaderLogoResult("logo", 0, 0, 100)); }
        public Task<TypeTextResult> TypeTextAsync(string text) { TotalCalls++; return Task.FromResult(new TypeTextResult(text)); }
        public Task<TypePinResult> TypePinAsync(string pin, int perDigitDelayMs) { TotalCalls++; return Task.FromResult(new TypePinResult(pin.Length, perDigitDelayMs)); }
        public Task<KeyEventResult> KeyEventAsync(string code) { TotalCalls++; return Task.FromResult(new KeyEventResult(code)); }
        public Task<WaitLogResult> WaitForLogAsync(string text, int timeoutSec) { TotalCalls++; return Task.FromResult(new WaitLogResult(text, timeoutSec, text, 1)); }
        public Task<TelemetryMatchResult> WaitForStepAsync(string step, int timeoutSec) { TotalCalls++; return Task.FromResult(new TelemetryMatchResult(step, null, string.Empty, "step", default)); }
        public Task<TelemetryMatchResult> WaitForActionReadyAsync(string action, string? step, int timeoutSec) { TotalCalls++; return Task.FromResult(new TelemetryMatchResult(step, action, string.Empty, "action_ready", default)); }
        public Task<ResetLogResult> ResetLogAsync() { TotalCalls++; return Task.FromResult(new ResetLogResult(true)); }
        public Task<AssertEventResult> AssertEventAsync(string name, IReadOnlyList<string> contains, string? detailsPattern, int timeoutSec, DateTimeOffset? since = null) { TotalCalls++; return Task.FromResult(new AssertEventResult(name, contains, detailsPattern, string.Empty)); }
        public Task<TakeScreenshotResult> TakeScreenshotAsync(string label) { TotalCalls++; return Task.FromResult(new TakeScreenshotResult(label, $"{label}.png")); }
        public Task<CaptureArtifactsResult> CaptureArtifactsAsync(string label) { TotalCalls++; return Task.FromResult(new CaptureArtifactsResult(label, "a.png", "a.txt", "a.json", "a.xml")); }
        public Task<AssertTextInputReadyResult> AssertTextInputReadyAsync(bool requireKeyboard, int timeoutSec) { TotalCalls++; return Task.FromResult(new AssertTextInputReadyResult(requireKeyboard, true, null, null, null)); }
        public Task<AssertBelowResult> AssertBelowAsync(string text, string referenceText, int maxGapPx) { TotalCalls++; return Task.FromResult(new AssertBelowResult(text, referenceText, 1, maxGapPx)); }
        public Task<AssertAlignedResult> AssertAlignedAsync(string text, string referenceText, int maxDeltaPx) { TotalCalls++; return Task.FromResult(new AssertAlignedResult(text, referenceText, 1, maxDeltaPx)); }
        public Task<AssertAppVersionResult> AssertAppVersionAsync(string? packageName, int maxTopInsetPx, int maxRightInsetPx) { TotalCalls++; return Task.FromResult(new AssertAppVersionResult(packageName ?? string.Empty, "1.0", 0, 0, maxTopInsetPx, maxRightInsetPx)); }
        public Task<StartAppResult> StartAppAsync(string packageName, string? activity, bool wait) { TotalCalls++; return Task.FromResult(new StartAppResult(packageName, activity, null, wait, string.Empty)); }
        public Task<StartUriResult> StartUriAsync(string uri, string? packageName, string? activity, string? action, bool wait) { TotalCalls++; return Task.FromResult(new StartUriResult(uri, packageName, activity, null, action ?? "VIEW", wait, string.Empty)); }
        public Task<AppPackageCommandResult> ForceStopAsync(string packageName) { TotalCalls++; return Task.FromResult(new AppPackageCommandResult(packageName)); }
        public Task<AppPackageCommandResult> ClearAppAsync(string packageName) { TotalCalls++; return Task.FromResult(new AppPackageCommandResult(packageName)); }
        public Task<ActivityWaitResult> WaitForActivityAsync(string activity, int timeoutSec) { TotalCalls++; return Task.FromResult(new ActivityWaitResult(activity, timeoutSec, activity, 1)); }
        public Task<ActivityWaitResult> WaitForNotActivityAsync(string activity, int timeoutSec) { TotalCalls++; return Task.FromResult(new ActivityWaitResult(activity, timeoutSec, "other", 1)); }
        public Task<AppInstalledResult> IsAppInstalledAsync(string packageName) { TotalCalls++; return Task.FromResult(new AppInstalledResult(packageName, true)); }
        public Task<InstalledPackageListResult> ListInstalledPackagesAsync(bool thirdPartyOnly) { TotalCalls++; return Task.FromResult(new InstalledPackageListResult([], thirdPartyOnly)); }
        public Task<PermissionCommandResult> GrantPermissionAsync(string packageName, string permission) { TotalCalls++; return Task.FromResult(new PermissionCommandResult(packageName, permission)); }
        public Task<PermissionCommandResult> RevokePermissionAsync(string packageName, string permission) { TotalCalls++; return Task.FromResult(new PermissionCommandResult(packageName, permission)); }
        public Task<DeviceFingerprint> WriteDeviceFingerprintAsync() { TotalCalls++; return Task.FromResult(new DeviceFingerprint(ResultSchemas.DeviceFingerprint, BaseTime, "SER", "Model", "16", "36", "fp", "arm64-v8a", "focus")); }
        public Task<FailureArtifactBundle> CaptureFailureArtifactsAsync(FailureCaptureRequest request, Exception exception) { TotalCalls++; return Task.FromResult(new FailureArtifactBundle(ResultSchemas.FailureBundle, BaseTime, request.Scope, request.Name, request.File, request.StepIndex, request.StepName, request.Action, "err", exception.Message, [], [])); }
        public Task<ScreenshotAssertionResult> AssertScreenshotAsync(string label, int? expectedWidth, int? expectedHeight, string? expectedSha256, string? expectedSha256File = null, string? baselineFile = null, bool updateBaseline = false, ScreenshotAssertionRegion? region = null, string? expectedRegionSha256 = null, string? expectedRegionSha256File = null) { TotalCalls++; return Task.FromResult(new ScreenshotAssertionResult(label, $"{label}.png", 100, 100, "sha", expectedWidth, expectedHeight, expectedSha256, baselineFile, updateBaseline, region, null, expectedRegionSha256)); }
    }
}
