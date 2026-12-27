# `luotsi-run-summary.v1`

Machine-readable JSON Schemas (Draft 2020-12):
- Persisted `camelCase` packet (`run-summary.json`): [luotsi-run-summary.v1.schema.json](luotsi-run-summary.v1.schema.json)
- `snake_case` `luotsi replay packet` command-envelope `data`: [luotsi-run-summary-envelope.v1.schema.json](luotsi-run-summary-envelope.v1.schema.json)
- `snake_case` `luotsi replay packet --check` command-envelope `data` (`luotsi-run-summary-check.v1`): [luotsi-run-summary-check.v1.schema.json](luotsi-run-summary-check.v1.schema.json)
- Full schema inventory & versioning policy: [README.md](README.md)

`run-summary.json` is the durable investigation packet for one Luotsi artifact
root. It is written by `luotsi replay packet --artifacts <artifact-root>` and
by `luotsi replay open --write-json --write-markdown`. Use it as the first file
for CI job summaries, PR comments, and agent loops when a failed run needs to be
understood before opening raw artifacts.

`run-summary.md` is the human-readable companion generated from the same model.
It starts with an At a Glance summary, then a failure snapshot, then focused
evidence files, then a packet validation gate, then a copy-paste command block
followed by a 60-second triage checklist so a new reviewer can see what failed,
which files prove it, prove the packet is current, copy one self-contained
command block, and avoid broad artifact browsing until the focused failure
window is understood.
Agents should prefer `run-summary.json`; humans can start with the Markdown job
summary and then follow the same command fields.

Use `luotsi replay packet --artifacts <artifact-root> --check` when CI, support,
or an agent receives an artifact root and needs to prove that the existing
packet is present, readable, points at the checked artifact root, and has a
Markdown companion before continuing. The check also verifies that the refreshed
artifact index entry points exist and that `run-summary.md` contains the packet
identity values for generated timestamp, artifact root, status, verdict, session
count, and failure count, the `## At a Glance` section with the status,
recommended next command, and focused evidence command when a primary failure
exists, the `## Failure Snapshot` section with the primary failure's session,
reason, target, scenario, step, action, and message values when present, the
`## Evidence Files` section with every structured evidence kind, path, and
description, the existence of each structured evidence file,
`## Packet Gate` section with the exact `luotsi replay packet --artifacts
<artifact-root> --check` command, the copy-paste triage command block, the
packet validation gate command plus non-null checklist commands inside that
block, the 60-second triage checklist,
the `## Commands` section with every structured command and description, and the
same recommended command as `run-summary.json`. When `primaryFailure` is present, the check also requires
`primaryFailure.sourceCommand` to be present in both the structured checklist and
Markdown packet. A successful check returns `luotsi-run-summary-check.v1` with
`recommended_next_action_command`, `recommended_next_action`, `failure_snapshot`,
`evidence_files`, `triage_checklist`, and `primary_failure` copied from the
packet so validation can feed directly into the next agent command.

## Checking for execution

`replay packet --check` preserves its structural exit code. A valid empty or plan-only
packet exits zero with `data.execution_evidence` set to `inconclusive`. The accompanying
`data.execution_evidence_reason` explains the result. Missing or empty referenced
evidence still fails validation.

`observed` requires matching session and failure counts and at least one recognized
event per session in its sibling timeline. Luotsi checks standard `session-replay.json`
files and reads actual events, including scenario step results, successful inspect or discovery
command results or screen snapshots, and view stats with decoded or presented frames,
screenshots or key commands.
A failed step counts as execution. Unrecognized or incomplete evidence can remain
inconclusive. These signals cannot establish completion, authenticity or device success.

For a CI job requiring a successful run, preserve the original runner exit code and
check the packet separately. Use a fresh artifact root for each run.

```bash
set -euo pipefail
test "$run_exit_code" -eq 0
luotsi replay packet --artifacts "$root" --check |
  jq -e '.ok == true and .data.status == "valid" and
         .data.execution_evidence == "observed" and
         .data.packet_status == "passed_or_incomplete" and .data.failure_count == 0'
```

## Top-level fields

| Field | Type | Required | Meaning |
|---|---|---|---|
| `schema` | string | yes | Exact schema identifier. Current value: `luotsi-run-summary.v1`. |
| `generatedAt` | string | yes | RFC 3339 timestamp for when the packet was generated. |
| `artifactRoot` | string | yes | Artifact root the packet describes. |
| `status` | string | yes | Compact triage state: `needs_triage`, `passed_or_incomplete`, or `no_replay_metadata`. |
| `verdict` | string | yes | One-sentence human-readable interpretation of the status. |
| `sessionCount` | integer | yes | Number of replay sessions found in the artifact index. |
| `failureCount` | integer | yes | Number of replay sessions with failure signals. |
| `triageChecklist` | array | yes | Ordered machine-readable version of the 60-second triage checklist. |
| `failureSnapshot` | object or null | yes | Compact first-screen summary copied from `primaryFailure` for agents and human job summaries. |
| `evidenceFiles` | array | yes | Focused evidence files that prove or explain the primary failure. Empty when no primary failure exists. |
| `primaryFailure` | object or null | yes | Best first failure to inspect, or `null` when no primary failure was found. |
| `recommendedNextAction` | object | yes | One best next command for the first minute of triage. |
| `entryPoints` | object | yes | Durable files written for this artifact root. |
| `commands` | array | yes | Additional exact replay commands for deeper inspection. |

## Check Result

`luotsi replay packet --artifacts <artifact-root> --check` returns a normal
Luotsi command envelope whose `data.schema` is `luotsi-run-summary-check.v1`.
The check result is intentionally shaped like a continuation packet: agents can
validate the existing files and keep following `recommended_next_action.command`,
`primary_failure.source_command`, `triage_checklist[].command`, or `commands[]`
without reopening `run-summary.json`.

Because the check result is returned inside the normal Luotsi command envelope,
its `data` fields use snake_case. The persisted `run-summary.json` packet uses
the camelCase fields documented in the rest of this page.

| Field | Type | Meaning |
|---|---|---|
| `schema` | string | Exact schema identifier. Current value: `luotsi-run-summary-check.v1`. |
| `checked_at` | string | RFC 3339 timestamp for when validation ran. |
| `artifact_root` | string | Artifact root that was checked. |
| `packet_path` | string | Validated `run-summary.json` path. |
| `status` | string | Check status. Current success value: `valid`. |
| `packet_status` | string | Original packet `status`, such as `needs_triage`. |
| `session_count` | integer | Session count copied from the packet. |
| `failure_count` | integer | Failure count copied from the packet. |
| `recommended_next_action_command` | string | Convenience copy of `recommended_next_action.command`. |
| `failure_snapshot` | object or null | Compact failure snapshot copied from the packet. |
| `evidence_files` | array | Focused evidence files copied from the packet. |
| `recommended_next_action` | object | Next action copied from the packet. |
| `triage_checklist` | array | Checklist copied from the packet. |
| `primary_failure` | object or null | Primary failure copied from the packet. |
| `commands` | array | Additional exact replay commands copied from the packet. |
| `run_summary_markdown_path` | string | Validated `run-summary.md` path. |

## `status`

`status` has these current values:

- `needs_triage`: failure signals were found; start with `recommendedNextAction.command`.
- `passed_or_incomplete`: replay metadata exists, but no failure signal was found. Inspect the timeline or write a capsule if the run still looks suspicious.
- `no_replay_metadata`: no replay metadata was found. Inspect the artifact index and verify the original command wrote session replay files.

Treat unknown future values as "read `verdict`, then fall back to `commands[]`
or `entryPoints.indexHtmlPath`."

## `triageChecklist`

`triageChecklist` is the structured form of the first Markdown section in
`run-summary.md`. It exists so agents do not need to parse Markdown to follow
the same 60-second path as humans.

The Markdown packet starts with `## At a Glance`, then `## Failure Snapshot`,
then `## Evidence Files`, then `## Packet Gate`, a fenced `bash` block containing the exact
`luotsi replay packet --artifacts <artifact-root> --check` command for this
artifact root. It is followed by `## Copy-Paste Triage Commands`, a fenced
`bash` block that starts with the packet validation gate command, followed by
the non-null checklist commands in order. This is the fastest human handoff
surface. `replay packet --check` verifies that the at-a-glance summary,
snapshot, evidence files, and gate command exist and that the copy-paste block
starts with the packet validation gate command and includes every non-null
checklist command. It also
verifies that the Markdown checklist contains the structured checklist actions and rationales,
that the `## First Action` section repeats the recommended action title, kind,
reason, and command, and that the `## Primary Failure` section carries the
detailed primary failure values or explicitly says that no primary failure was
found.

Each checklist item uses:

| Field | Type | Required | Meaning |
|---|---|---|---|
| `step` | integer | yes | One-based checklist order. |
| `action` | string | yes | Human-readable action for this step. |
| `command` | string or null | yes | Exact command for this step when one exists. |
| `rationale` | string | yes | Why this step belongs in the first minute. |

The first item must use `recommendedNextAction.command` as its `command`.

## `failureSnapshot`

`failureSnapshot` is the compact machine-readable form of the top Markdown
section. It is `null` when `primaryFailure` is `null`; otherwise it repeats the
fields a reviewer needs before choosing a deeper replay surface:

| Field | Meaning |
|---|---|
| `sessionId` | Replay session identifier from `primaryFailure.sessionId`. |
| `reason` | Session completion reason from `primaryFailure.reason`. |
| `target` | Device, package, or other target when known. |
| `scenario` | Scenario name or identifier when known. |
| `step` | Scenario step name or index when known. |
| `action` | Action that was running near the failure. |
| `message` | Failure message or condensed reason. |

`replay packet --check` requires `failureSnapshot` when `primaryFailure` is
present, verifies that it matches `primaryFailure`, and repeats it in
`luotsi-run-summary-check.v1` so an agent can answer "what failed?" directly
from the check envelope.

## `evidenceFiles`

`evidenceFiles` is the explicit first-minute file handoff for the focused
failure. It is empty when `primaryFailure` is `null`. When timeline or failure
capsule paths are present on `primaryFailure`, they must also appear here so
agents do not need to infer which files matter from the larger primary failure
object.

| Field | Type | Required | Meaning |
|---|---|---|---|
| `kind` | string | yes | Stable evidence kind, currently `timeline` or `failure_capsule`. |
| `path` | string | yes | Exact path to the focused evidence file. |
| `description` | string | yes | Why this file belongs in the first-minute packet. |

`replay packet --check` requires `evidenceFiles` to be present, verifies each
listed file exists, verifies that any `primaryFailure.timelinePath` and
`primaryFailure.failureCapsulePath` are represented in the list, repeats the
array in `luotsi-run-summary-check.v1`, and checks that `run-summary.md`
contains a `## Evidence Files` section with every structured kind, path, and
description.

## `primaryFailure`

When present, `primaryFailure` identifies the replay session and the focused
failure evidence:

| Field | Meaning |
|---|---|
| `sessionKind` | Replay session kind, such as `view`, `inspect`, or `scenario`. |
| `sessionId` | Replay session identifier from `session-replay.json`. |
| `startedAt` | RFC 3339 session start timestamp. |
| `endedAt` | RFC 3339 session end timestamp. |
| `reason` | Session completion reason. |
| `exitCode` | Session exit code. |
| `target` | Device, package, or other target when replay metadata knows it. |
| `scenario` | Scenario name or identifier when replay metadata knows it. |
| `step` | Scenario step name or index when available. |
| `action` | Action that was running near the failure. |
| `message` | Failure message or condensed reason. |
| `timelinePath` | Timeline file containing the failure evidence. |
| `failureCapsulePath` | Failure capsule JSON path when the run captured one. |
| `sourceCommand` | Best available command to reopen the focused evidence. Prefer an exact timeline event command when available; otherwise Luotsi falls back to a capsule or timeline command so the primary failure remains actionable. |

When `timelinePath` or `failureCapsulePath` is present, `replay packet --check`
verifies that the evidence file exists before handoff and that the same path is
listed in `evidenceFiles`.

When `primaryFailure` is present, `run-summary.md` also starts with
`## At a Glance`, `## Failure Snapshot`, and `## Evidence Files` so a human
reviewer sees the status, next command, focused evidence command, session,
reason, target, scenario, step, action, message, and evidence file paths before
broader command lists. `replay packet --check` verifies that every non-empty
value in that snapshot and evidence list appears in the Markdown companion.

## `recommendedNextAction`

`recommendedNextAction` is the highest-signal next command. It uses:

| Field | Type | Required | Meaning |
|---|---|---|---|
| `kind` | string | yes | Stable machine-readable action kind, such as `scrub_failure` or `write_capsule`. |
| `title` | string | yes | Short human-readable label. |
| `reason` | string | yes | Why this command is the best next move. |
| `command` | string | yes | Exact command to run next. |

Agents should try `recommendedNextAction.command` before scanning the rest of the
packet.

## `entryPoints`

`entryPoints` uses these path fields:

| Field | Type | Required | Meaning |
|---|---|---|---|
| `indexHtmlPath` | string | yes | Refreshed artifact browser HTML entry point. |
| `indexMarkdownPath` | string | yes | Refreshed artifact index Markdown entry point. |
| `replayOpenJsonPath` | string or null | yes | Persisted `replay-open-summary.json` path when `replay open --write-json` wrote one. |
| `replayOpenMarkdownPath` | string or null | yes | Persisted `replay-open.md` path when `replay open --write-markdown` wrote one. |
| `runSummaryJsonPath` | string or null | yes | Persisted `run-summary.json` path when JSON was written. |
| `runSummaryMarkdownPath` | string or null | yes | Persisted `run-summary.md` path when Markdown was written. |

`replay packet` writes both run-summary paths. `replay open` only fills them
when `--write-json` and `--write-markdown` are supplied.

## `commands`

Each command item uses:

| Field | Type | Required | Meaning |
|---|---|---|---|
| `kind` | string | yes | Stable command kind. |
| `description` | string | yes | Short explanation of the command. |
| `command` | string | yes | Exact CLI command to run. |

The recommended action is intentionally duplicated as a command when it also
belongs in the broader command list. Consumers should still prefer
`recommendedNextAction.command`.

## Example

```json
{
  "schema": "luotsi-run-summary.v1",
  "generatedAt": "2026-06-10T12:00:00Z",
  "artifactRoot": "artifacts/luotsi-lab",
  "status": "needs_triage",
  "verdict": "Failure signals found. Start with the recommended next action before broad artifact browsing.",
  "sessionCount": 1,
  "failureCount": 1,
  "triageChecklist": [
    {
      "step": 1,
      "action": "Run the recommended packet command",
      "command": "luotsi replay scrub --artifacts artifacts/luotsi-lab --failures --context 3 --write-markdown",
      "rationale": "This is the highest-signal next command computed from replay metadata."
    },
    {
      "step": 2,
      "action": "Read the primary failure fields before opening broad artifacts",
      "command": "luotsi replay scrub --source-path session-timeline.jsonl --sequence 42 --context 3",
      "rationale": "Session identity and focused timeline evidence should be understood before broad artifact browsing."
    },
    {
      "step": 3,
      "action": "Use the commands section only after the focused failure window is understood",
      "command": null,
      "rationale": "Follow-up commands are useful after the first failure window is clear."
    }
  ],
  "failureSnapshot": {
    "sessionId": "checkout-20260610",
    "reason": "failed",
    "target": "emulator-5554",
    "scenario": "checkout",
    "step": "submit payment",
    "action": "tap",
    "message": "Expected confirmation text was not visible."
  },
  "evidenceFiles": [
    {
      "kind": "timeline",
      "path": "session-timeline.jsonl",
      "description": "Ordered replay events around the primary failure."
    },
    {
      "kind": "failure_capsule",
      "path": "failure-capsule.json",
      "description": "Focused failure capsule with failed scenario, step, artifacts, and error."
    }
  ],
  "primaryFailure": {
    "sessionKind": "scenario",
    "sessionId": "checkout-20260610",
    "startedAt": "2026-06-10T11:59:30Z",
    "endedAt": "2026-06-10T12:00:00Z",
    "reason": "failed",
    "exitCode": 1,
    "target": "emulator-5554",
    "scenario": "checkout",
    "step": "submit payment",
    "action": "tap",
    "message": "Expected confirmation text was not visible.",
    "timelinePath": "session-timeline.jsonl",
    "failureCapsulePath": "failure-capsule.json",
    "sourceCommand": "luotsi replay scrub --source-path session-timeline.jsonl --sequence 42 --context 3"
  },
  "recommendedNextAction": {
    "kind": "scrub_failure",
    "title": "Scrub the primary failure",
    "reason": "Failure metadata points at one timeline event.",
    "command": "luotsi replay scrub --artifacts artifacts/luotsi-lab --failures --context 3 --write-markdown"
  },
  "entryPoints": {
    "indexHtmlPath": "artifacts/luotsi-lab/index.html",
    "indexMarkdownPath": "artifacts/luotsi-lab/index.md",
    "replayOpenJsonPath": null,
    "replayOpenMarkdownPath": null,
    "runSummaryJsonPath": "artifacts/luotsi-lab/run-summary.json",
    "runSummaryMarkdownPath": "artifacts/luotsi-lab/run-summary.md"
  },
  "commands": [
    {
      "kind": "scrub",
      "description": "Open a focused previous/current/next event view around the failure.",
      "command": "luotsi replay scrub --artifacts artifacts/luotsi-lab --failures --context 3 --write-markdown"
    },
    {
      "kind": "capsule",
      "description": "Write a shareable failure capsule summary.",
      "command": "luotsi replay capsule --artifacts artifacts/luotsi-lab --write-readme --write-json"
    }
  ]
}
```

## Compatibility rules

- Referenced evidence files must exist and contain at least one byte. A packet with no evidence sessions remains structurally valid; an empty file cited as failure evidence does not. This bounded check does not parse all evidence content, detect partial truncation, or authenticate extracted files. Verify the original ZIP against an independently supplied expected SHA-256 for package byte integrity.
- After moving or restoring an artifact root, explicitly regenerate its packet before checking it. Regenerated summaries are local navigation metadata; preserve the original package as source evidence.

- Unknown fields must be ignored.
- New required semantics should use a new `schema` value rather than changing the meaning of existing required fields in place.
- Consumers should accept both camelCase artifact JSON fields and snake_case command-envelope fields when they parse either persisted `run-summary.json` or the `data` object returned by `luotsi replay packet`.
- Consumers should check `schema` first, then use `recommendedNextAction.command` / `recommended_next_action.command` as the first next command.
- If `primaryFailure` is `null`, do not assume the run passed. Check `status`, `verdict`, and `sessionCount`.
- If `primaryFailure.sourceCommand` is present, use it as the focused evidence command after `recommendedNextAction.command`. It should not be treated as broad artifact browsing; it is the packet's best path back to the failure evidence.
- If `runSummaryJsonPath` or `runSummaryMarkdownPath` is `null`, the packet was returned in-memory by a command path that did not persist both files. Run `luotsi replay packet --artifacts <artifact-root>` to write them.
- A successful `luotsi-run-summary-check.v1` result repeats `recommended_next_action`, `recommended_next_action_command`, `failure_snapshot`, `evidence_files`, `triage_checklist`, `primary_failure`, and `commands` from the packet so consumers can continue from the check envelope without reopening `run-summary.json`.
- `replay packet --check` is the contract gate for an existing packet. It must exit non-zero for missing JSON, invalid JSON, unsupported schema, stale `artifactRoot`, missing or invalid `generatedAt`, missing index entry points, missing `triageChecklist`, missing `commands`, missing `evidenceFiles`, a first checklist item that does not point at `recommendedNextAction.command`, missing `recommendedNextAction.command`, a primary failure without `failureSnapshot`, a `failureSnapshot` that does not match `primaryFailure`, a primary failure without `primaryFailure.sourceCommand`, a primary failure whose `primaryFailure.timelinePath` or `primaryFailure.failureCapsulePath` points at a missing evidence file or is omitted from `evidenceFiles`, a checklist that omits `primaryFailure.sourceCommand`, missing `entryPoints.runSummaryJsonPath`, missing `entryPoints.runSummaryMarkdownPath`, a missing Markdown companion, Markdown without packet identity values for generated timestamp, artifact root, status, verdict, session count, or failure count, Markdown without the at-a-glance summary, Markdown whose at-a-glance summary omits the recommended command or primary failure evidence command, Markdown without the failure snapshot, Markdown without the evidence files section or any structured evidence file value, Markdown without the packet validation gate command, Markdown without the copy-paste triage command block, a copy-paste block that omits the packet validation gate command, a copy-paste block that omits any non-null checklist command, Markdown without the 60-second triage checklist, a Markdown checklist that omits structured checklist actions or rationales, Markdown without the commands section or any structured command value, Markdown without the first action explanation or any recommended action value in that section, Markdown without the primary failure detail section or required primary failure detail values, Markdown that omits the JSON packet's recommended command, or Markdown that omits `primaryFailure.sourceCommand`.

## Strict UI evidence check

Development builds after v0.2.0-rc.1 support an optional gate for one scenario file with one named `waitVisible` result. The ordinary `--check` remains a structural check. To require a UI observation in CI, save a policy outside the evidence directory at capture time. Pin the expected scenario path, step name and text from the test definition. Compute the hashes from the original trusted run before transferring it. Keep the policy in trusted storage. Recomputing the hashes from an untrusted download defeats the integrity check.

```bash
set -euo pipefail
# Immediately after the runner returns, with ROOT set to its artifact_root.
jq -n --arg target "$SCENARIO" \
  --arg timeline "$(sha256sum "$ROOT/session-timeline.jsonl" | cut -d' ' -f1)" \
  --arg screen "$(sha256sum "$ROOT/proof-screen-state.json" | cut -d' ' -f1)" \
  '{target:$target, assertion:"verify confirmation", expected_text:"CONFIRMED",
    max_age_seconds:600, timeline_sha256:$timeline,
    screen_state:"proof-screen-state.json", screen_sha256:$screen}' > policy.json

# After disconnect, regenerate the packet if the root moved.
luotsi replay packet --artifacts "$ROOT"
luotsi replay packet --artifacts "$ROOT" --check --strict policy.json
```

The target is the exact scenario path recorded by `run --file`. It does not identify a phone or app build. The screen-state file must be a root-level name ending in `-screen-state.json` with ASCII letters, digits, periods, underscores or hyphens. The check compares a complete element's text exactly. It does not inspect screenshots. Only the timeline and requested screen state have digest coverage. Preserve the original runner outcome separately.

New scenario replay timelines include an `evidence` object on visibility results and capture steps. The visibility result records a SHA-256 of the UTF-8 expected text and whether the visibility wait timed out after reading a screen. Treat hashes of predictable text as sensitive. The check matches this digest against the policy, then requires a later successful `captureArtifacts` event naming the requested file. Transport timeouts and older timelines without these fields are inconclusive. Keep the original timeline if redaction changes its bytes.

Read `data.evidence_gate` for `structure`, `execution`, `timeline_integrity`, `screen_integrity`, `target`, `freshness`, `assertion_outcome`, `required_evidence`, `verdict` and `reason`. The gate names the step and files. Unperformed checks are marked unavailable. The top-level packet status still describes structure.

| Exit | Meaning |
| --- | --- |
| 0 | A fresh, clean run passed the requested step and the independently hashed capture confirms the text. |
| 1 | The matched assertion timed out. A failed run may omit `screen_sha256` when it never reached capture. A missing capture cannot turn a witnessed failure into a pass. |
| 2 | Usage, policy or structural validation error. Read the error envelope. |
| 3 | Inconclusive. Examples include missing or ambiguous assertions, mismatched targets or hashes, stale or incomplete runs and unreadable captures. |

Only a passing gate returns `ok: true`. The check runs offline. It cannot authenticate the original runner or certify a fix across devices.
