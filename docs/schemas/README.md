# Luotsi Versioned JSON Schemas

This directory contains the machine-readable JSON Schema (Draft 2020-12)
contracts and schema guides for Luotsi CLI envelopes, session streams,
command discovery metadata, replay packets, and artifact packages.

## Published JSON Schema Definitions (`docs/schemas/`)

The following schemas are published as versioned JSON Schema Draft 2020-12
files and validated in CI against sanitized fixtures and live serialized
outputs:

| Schema Identifier | Schema File | Casing / Serialization | Scope & Notes |
|---|---|---|---|
| `luotsi-command.v1` | [luotsi-command.v1.schema.json](luotsi-command.v1.schema.json) | `snake_case`, null-omitting (`AppCommandJson`) | Standard one-shot CLI JSON envelope, including `error.category` (`"policy_denied"`, `"usage_error"`, etc., open string-extensible) and optional `continuation`. |
| `luotsi-continuation.v1` | [luotsi-continuation.v1.schema.json](luotsi-continuation.v1.schema.json) | `snake_case`, null-omitting (`AppCommandJson`) | Typed next-step handoff (`outcome`: `runnable` \| `needs_input` \| `terminal`) embedded on `luotsi-command.v1` envelopes and `inspect` events. |
| `luotsi-inspect-event.v1` | [luotsi-inspect-event.v1.schema.json](luotsi-inspect-event.v1.schema.json) | `snake_case`, null-omitting (`InspectSessionProtocol`) | JSONL events emitted by `luotsi inspect` across all `SessionEventTypes.Inspect` types (`session_started`, `session_ended`, `protocol_error`, `command_result`, `session_error`, `screen_snapshot`, `screen_delta`), with optional `continuation` on `command_result`, `session_ended`, and `session_error`. |
| `luotsi-view-event.v1` | [luotsi-view-event.v1.schema.json](luotsi-view-event.v1.schema.json) | `snake_case`, null-omitting (`ViewSession`) | JSONL events emitted by `luotsi view` / `luotsi reconnect` and persisted to `session-timeline.jsonl` across all 27 `SessionEventTypes.View` types. |
| `luotsi-run-summary.v1` (persisted) | [luotsi-run-summary.v1.schema.json](luotsi-run-summary.v1.schema.json) | `camelCase` (`AppJson`) | Persisted `run-summary.json` written by `luotsi replay packet` and `luotsi replay open --write-json`. Guide: [luotsi-run-summary-v1.md](luotsi-run-summary-v1.md). |
| `luotsi-run-summary.v1` (envelope `data`) | [luotsi-run-summary-envelope.v1.schema.json](luotsi-run-summary-envelope.v1.schema.json) | `snake_case`, null-omitting (`AppCommandJson`) | Command-envelope `data` payload returned on stdout by `luotsi replay packet`. |
| `luotsi-run-summary-check.v1` | [luotsi-run-summary-check.v1.schema.json](luotsi-run-summary-check.v1.schema.json) | `snake_case`, null-omitting (`AppCommandJson`) | Command-envelope `data` payload returned by `luotsi replay packet --check` and `--check --strict`. |
| `luotsi-artifact-package.v1` | [luotsi-artifact-package.v1.schema.json](luotsi-artifact-package.v1.schema.json) | `snake_case`, null-omitting (`ArtifactPackageJson`) | Package manifest `luotsi-artifact-package.json` written inside `luotsi artifacts pack` archives, including `redaction` and `support_export`. Guide: [luotsi-artifact-package-v1.md](luotsi-artifact-package-v1.md). |
| `luotsi-command-discovery.v1` | [luotsi-command-discovery.v1.schema.json](luotsi-command-discovery.v1.schema.json) | `snake_case`, null-omitting (`AppCommandJson`) | Command-envelope `data` payload returned by `luotsi commands`, exposing the single command registry, effect classes, options, and `"unknown"` static device capability placeholders. |

An additional published schema lives alongside the journey intake examples:

- `luotsi-journey-intake.v1`: [examples/journey-intake/luotsi-journey-intake.schema.json](../../examples/journey-intake/luotsi-journey-intake.schema.json) (`camelCase`, `AppJson`) — non-executable handoff contract validated by `luotsi journey-intake validate`.

## Remaining Internal & Command-Specific Shapes

The following schema identifiers from `Luotsi.Cli/Models/ResultSchemas.cs`,
governance/quickstart artifacts, and support/retention flows (`#300` / `#302`)
are documented in source DTOs and command docs, and do not yet have standalone
`.schema.json` files in `docs/schemas/`:

### `ResultSchemas` Constants Not Yet Published as `.schema.json`

- **Quickstart & readiness**:
  - `luotsi-quickstart.v1` (`ResultSchemas.Quickstart`)
  - `luotsi-quickstart-verify.v1` (`ResultSchemas.QuickstartVerify`)
  - `luotsi-adb-diagnostic.v1` (`ResultSchemas.AdbDiagnostic`)
  - `luotsi-adb-readiness.v1` (`ResultSchemas.AdbReadiness`)
  - `device-fingerprint.v1` (`ResultSchemas.DeviceFingerprint`)
- **Log, telemetry & synchronization primitives**:
  - `luotsi-log-wait.v1` (`ResultSchemas.LogWait`)
  - `luotsi-telemetry-tail.v1` (`ResultSchemas.TelemetryTail`)
  - `luotsi-telemetry-watch.v1` (`ResultSchemas.TelemetryWatch`)
  - `luotsi-wait-step.v1` (`ResultSchemas.WaitStep`)
  - `luotsi-wait-action-ready.v1` (`ResultSchemas.WaitActionReady`)
  - `luotsi-assert-event.v1` (`ResultSchemas.AssertEvent`)
- **Session replay, artifact intake & failure captures**:
  - `luotsi-session-replay.v1` (`ResultSchemas.SessionReplay`)
  - `luotsi-session-replay-summary.v1` (`ResultSchemas.SessionReplaySummary`)
  - `luotsi-artifact-intake.v1` (`ResultSchemas.ArtifactIntake`)
  - `luotsi-failure-bundle.v1` (`ResultSchemas.FailureBundle`)
  - `luotsi-failure-capsule.v1` (`ResultSchemas.FailureCapsule`)
- **Replay workbench views**:
  - `luotsi-replay-open.v1` (`ResultSchemas.ReplayOpen`)
  - `luotsi-scenario-draft.v1` (`ResultSchemas.ScenarioDraft`)
  - `luotsi-replay-search.v1` (`ResultSchemas.ReplaySearch`)
  - `luotsi-replay-capsule.v1` (`ResultSchemas.ReplayCapsule`)
  - `luotsi-replay-timeline.v1` (`ResultSchemas.ReplayTimeline`)
  - `luotsi-replay-scrub.v1` (`ResultSchemas.ReplayScrub`)
  - `luotsi-replay-graph.v1` (`ResultSchemas.ReplayGraph`)
  - `luotsi-replay-clusters.v1` (`ResultSchemas.ReplayClusters`)
- **Autonomous UI discovery**:
  - `luotsi-discovery-result.v1` (`ResultSchemas.DiscoveryResult`)
  - `luotsi-discovery-map.v1` (`ResultSchemas.DiscoveryMap`)
  - `luotsi-discovery-event.v1` (`ResultSchemas.DiscoveryEvent`)

### Other Versioned Artifacts, Support Exports & Retention Shapes

- `luotsi-action-policy-denial.v1` (`ActionPermissionEvaluator.Denial` in `Luotsi.Cli/Cli/Permissions/ActionPermissionEvaluator.cs`) — structured `policy_denied` denial payload (`ActionPolicyDenialResult`) embedded in `luotsi-command.v1` `data` and `inspect` `command_result` events.
- `luotsi-action-policy-audit.v1` (`ActionPermissionEvaluator.Audit` in `Luotsi.Cli/Cli/Permissions/ActionPermissionEvaluator.cs`) — redacted per-run/per-session permission audit log (`action-policy-audit.json`) persisted when a device-boundary action policy is active.
- `luotsi-device-health.v1` (`ScenarioDeviceHealthSnapshot` / `ScenarioDeviceHealthRecord` in `Luotsi.Cli/Scenarios/ScenarioGovernancePolicy.cs`) — rolling per-device health ledger (`device-health.json`) persisted by `run` governance tracking.
- `luotsi-device-inventory.v1` (`LabDeviceInventoryStore` in `Luotsi.Cli/Cli/Routing/LabDeviceInventoryStore.cs`) — durable host-side lab inventory registration records (`pool`, `capabilities`, `owner`).
- `luotsi-device-telemetry.v1` (`TelemetryContracts.CurrentSchema` in `Luotsi.Cli/Telemetry/TelemetryContracts.cs`) — structured device telemetry log line schema parsed by `telemetry-tail`, `telemetry-watch`, `wait-step`, and `wait-action-ready`.
- `luotsi-evaluation-proof-pack.v1` (`QuickstartProofPackResult` in `Luotsi.Cli/Cli/Routing/QuickstartCommand.cs`) — evaluation proof checklist embedded in `quickstart` results and written to `evaluation-proof-pack.json`.
- `luotsi-replay-demo.v1` (`ReplayDemo.Schema` in `Luotsi.Cli/Artifacts/ReplayDemo.cs`) — device-free comparison manifest returned by `luotsi replay demo`.
- `luotsi-scenario-progress.v1` (`ScenarioProgressEventSink` in `Luotsi.Cli/Scenarios/ScenarioProgressEventSink.cs`) — stderr JSONL progress event wrapper emitted by `run --progress jsonl` and `scenario-validate --progress jsonl`.
- `luotsi-scenario-run-report.v1` (`ScenarioRunReportFactory` in `Luotsi.Cli/Scenarios/ScenarioRunReportFactory.cs`) — JSON run/validation report written by `--report-json <file>`.
- **Support export (`#300`)**: `support-summary.json` (`SupportSummary` inside `luotsi artifacts pack --redact support`) and the `support_export` (`SupportExport`) disclosure block embedded in `luotsi-artifact-package.json` (validated structurally by [luotsi-artifact-package.v1.schema.json](luotsi-artifact-package.v1.schema.json)).
- **Evidence retention (`#302`)**: `RetentionResult` / `RetentionItem` (`Luotsi.Cli/Artifacts/EvidenceRetention.cs`) returned inside `luotsi-command.v1` `data` by `luotsi artifacts prune`, plus the append-only `.luotsi-prune-*.jsonl` audit journal written when `--apply-plan <digest>` runs.

## Versioning & Deprecation Policy

1. **Additive-only evolution within `.v1`**:
   - Published `.v1` schemas use `"additionalProperties": true` on extensible objects so producers can introduce additive optional fields without breaking existing readers.
   - Consumers MUST ignore unknown fields and MUST NOT hardcode closed enums for extensible string fields such as `error.category` or `status`.
2. **Breaking changes require `.v2`**:
   - Removing or renaming a required field, narrowing an existing property type, or changing the meaning of an existing required field requires minting a new `.v2` schema identifier (for example `luotsi-command.v2`) and a new `*.v2.schema.json` file rather than mutating `.v1` in place.
3. **Deprecation window**:
   - Deprecating a schema, field, or behavior requires an explicit deprecation notice in this `docs/schemas/README.md` inventory (and the relevant schema guide) and maintaining compatibility across at least one minor release before removal.
4. **Casing rules**:
   - CLI stdout envelopes (`luotsi-command.v1`), `inspect`/`view` JSONL events, `luotsi-artifact-package.json`, and command-envelope `data` payloads serialize in `snake_case` with null fields omitted (`AppCommandJson` / `ArtifactPackageJson`).
   - Persisted run-summary and replay artifact files (`run-summary.json`, `session-replay.json`, `failure-capsule.json`) serialize in `camelCase` (`AppJson`). Consumers that ingest both persisted `run-summary.json` and `luotsi replay packet` `data` should consult both [luotsi-run-summary.v1.schema.json](luotsi-run-summary.v1.schema.json) and [luotsi-run-summary-envelope.v1.schema.json](luotsi-run-summary-envelope.v1.schema.json).

## Local Validation

Validate all published schemas, compatibility fixtures, and Python/Node reference extractors locally with:

```bash
python3 examples/agents/test-continuations.py
python3 examples/agents/test-schemas.py
```
