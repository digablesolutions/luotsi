# Command Reference

All commands run on the host machine and return a single JSON envelope unless noted as an interactive session, an explicit raw replay output mode, or a one-shot command invoked with `--human`, `--quiet`, `--console-output human`, or `--console-output quiet`. Human mode keeps the same command surface but now renders failed `run` and replay front-door flows as compact triage capsules that surface the primary failure, evidence counts, and the best next command.

```
luotsi [--device <serial> | --device-query <query>] [--platform android] [--adb <path>] [--adb-timeout-sec <n>] <command> [flags]
luotsi commands [--family <name>] [--command <name>]
luotsi quickstart [--device <serial>] [--package <app.id>] [--artifacts <directory>] [--write-json] [--write-markdown]
luotsi quickstart-verify [--device <serial>] [--package <app.id>] [--artifacts <directory>]
luotsi --version
luotsi version
luotsi update [--version <tag>] [--channel stable|prerelease] [--dry-run] [--detach]
```

**ADB path.** If `adb` is not on `PATH` (common in WSL), pass `--adb /path/to/adb` or set `LUOTSI_ADB`. Bounded ADB commands default to a 120-second timeout; override with `--adb-timeout-sec <n>` or `LUOTSI_ADB_TIMEOUT_SEC`. Use `0` to disable.

**Retry policy.** Safe reads (diagnostics, UI dumps, log snapshots, read-only shell probes) get one visible retry after known transient transport errors (protocol faults, missing/offline/connecting devices). Mutating commands (tap, type, install, push, key events) are not retried. Setup/download repair work and lab probes use separate named retry policies; lab status/doctor expose probe `attempt_count` and `retry_count`.

**Artifacts.**
- Use `--artifacts <directory>` to override the artifact root for the current command or session. Scenario `run` also accepts `--output-dir <directory>` as a clearer alias for the same root.
- Without an explicit override, `run` writes to Luotsi's default user-local artifact home (`%LOCALAPPDATA%\Luotsi\artifacts` on Windows, `~/.local/share/luotsi/artifacts` on Linux/macOS, with temp-folder fallback when unavailable).
- Discover and inspect artifacts:
  - `luotsi artifacts list [--artifacts <directory>] [--limit 20]` lists recent run ids.
  - `luotsi artifacts info <artifact-root-or-run-id-or-package.zip>` or `luotsi artifacts info --last [--artifacts <directory>]` summarizes one bundle without opening or changing it.
- Package and redaction:
  - `artifacts pack` writes `luotsi-artifact-package.json` into the zip (schema/version, run id, created timestamp, category counts, recommended unpack-time commands, and packed file paths).
  - Preview a reduced summary with `luotsi artifacts pack ./run --output support.zip --redact support --dry-run`. Review [support disclosure and limits](schemas/luotsi-artifact-package-v1.md#support-export) before adding `--approve-media-sha256 <hex>` or writing the package.
  - Packages are exact copies by default. `--redact lab-safe` opt-in redacts obvious secrets from text-like entries, leaves source artifacts and binary media unchanged, and records redaction counts in the manifest. Check `data.manifest.redaction.unreviewed_media_count` and `other_uninspected_count` before sharing. Older manifests can have unknown coverage. `--require-lab-safe` checks the declared mode only. Review screenshots, recordings and other copied files yourself.
- Validation and safety gates:
  - `luotsi artifacts verify <package.zip> [--require-lab-safe]` validates a received package without writing files.
  - `artifacts verify` and `artifacts info <package.zip>` require the manifest, check archive entries against it, report SHA-256 plus lab-safe redaction status, and return checksum-verified unpack plus `replay packet --check` handoff commands without extracting.
  - `--require-lab-safe` makes verify, unpack, or intake an enforcing CI/support handoff gate. Verify reports `status: blocked` for unredacted packages; unpack/intake reject them before extraction.
- Restore workflows:
  - `artifacts unpack` performs the same validation, supports `--sha256 <digest>` before extraction, and refreshes `index.html` for non-dry-run restores.
  - `luotsi artifacts intake <package.zip> [--require-lab-safe] [--write-json] [--write-readme] [--sha256 <digest>]` validates and restores a shared package locally.
  - `artifacts intake` also reports received-package status and exact info/packet-check/open/replay commands, supports `--open` to launch the refreshed index, and can persist `artifact-intake-summary.json` and `artifact-intake.md` with `--write-json --write-readme`.
- `artifacts pack`, `artifacts unpack`, and `artifacts intake` all support `--dry-run` for safe handoff previews.

**Version and update.** `luotsi --version` prints the CLI version. `luotsi version` returns a JSON envelope with runtime version, installed tag/version, install root, command path, bundled helper APK presence, and installer-managed view extras status when available. `luotsi update` reruns the installer recorded in the installed manifest; use `--dry-run` to inspect the exact command. Stable updates target the latest non-prerelease release. Prerelease updates currently require `--version <tag>` and should use `--channel prerelease`. Luotsi does not auto-update silently. Custom install roots are discovered from `LUOTSI_INSTALL_ROOT`, the running `current` directory, or the platform default install root. On Windows, non-dry-run update requires `--detach` and returns `update_started` after launching a background updater so the running executable can exit before the install directory is replaced.

## Workflow quickstart

Use these entry points when you want the shortest path into a real Luotsi workflow instead of scanning the full command surface.

For a machine-readable five-minute plan, run `luotsi quickstart`. Add `--human` when you want the same plan as compact terminal text. Without `--device`, the plan starts with `luotsi doctor` so device selection and the exact selected-device next command come from live guidance. Pass `--device`, `--package`, and `--artifacts` when you already know the target and want the output to contain concrete commands for a specific app. The output includes `proof_checks`, a compact install/device/artifact/device-truth/replay checklist for deciding whether the first five minutes produced usable evidence; every proof check reports a status such as `ready_to_run`, `needs_input`, or `ready_after_artifact`. Run `luotsi quickstart-verify` with the same inputs when you want those checks grouped into ready, blocked, and later proof commands before starting the first-run path; it also writes the local plan/proof-pack handoff artifacts and reports the local proofs that passed. Add `--write-json --write-markdown` to persist `quickstart-plan.json`, `quickstart-plan.md`, `evaluation-proof-pack.json`, and `evaluation-proof-pack.md` in the artifact root for a copy-paste handoff. For the human help topic, run `luotsi help quickstart` or jump directly to a command family with `luotsi help <topic>`.

When `doctor --device <serial> --package <app.id>` reports `readiness_plan.status: ready`, the `next_command` now routes to `discover` first so a ready app immediately becomes review-required scenario candidates. The same `recommended_commands` list still includes package preflight, inspect, screen-state, persisted quickstart handoff, scenario validation, run, and live view commands.

| Goal | Command |
|---|---|
| Get a five-minute first-run plan | `luotsi quickstart` or `luotsi quickstart --device <serial> --package <app.id> --artifacts artifacts/first-run` |
| Read the first-run plan in the terminal | `luotsi quickstart --human` |
| Check whether the proof path is runnable | `luotsi quickstart-verify --device <serial> --package <app.id> --artifacts artifacts/first-run` |
| Persist a first-run handoff | `luotsi quickstart --artifacts artifacts/first-run --write-json --write-markdown` |
| Confirm Luotsi can see your device | `luotsi devices` |
| Choose a device and diagnose first-run issues | `luotsi doctor` then `luotsi doctor --device <serial>` |
| Prepare or repair live-view prerequisites | `luotsi view setup --device <serial>` |
| Open a live mirror | `luotsi view --device <serial>` |
| Snapshot current UI state | `luotsi screen-state --device <serial>` |
| Start an agent-driven inspection session | `luotsi inspect --device <serial>` |
| Map an app and generate scenario candidates | `luotsi discover --device <serial> --package <app.id> --budget 5m` |
| Generate a starter scenario | `luotsi scenario-init --file scenarios/smoke.json --name "smoke"` |
| Validate scenarios without using a device | `luotsi scenario-validate --path scenarios` |
| Run scenarios with CI output | `luotsi run --path scenarios --device <serial> --report-junit junit.xml` |
| Write the latest local triage packet | `luotsi replay packet --last --artifacts artifacts` |
| Validate the latest local triage packet | `luotsi replay packet --last --artifacts artifacts --check` |
| Resume the latest local triage bundle | `luotsi replay open --last --artifacts artifacts --dry-run` |
| Check install metadata | `luotsi version` |
| Update explicit install | `luotsi update --dry-run` then `luotsi update` |

The CLI includes the same flow-oriented summary in `luotsi help quickstart`.

---

## Device & ADB

| Command | Description |
|---|---|
| `commands [--family <name>] [--command <name>]` | Emit machine-readable command discovery metadata (`luotsi-command-discovery.v1`) from the command registry |
| `version` | Return Luotsi runtime/install metadata as a JSON envelope |
| `update [--version <tag>] [--channel stable|prerelease] [--dry-run] [--detach]` | Re-run the release installer for the recorded install root |
| `devices` | List adb-visible devices |
| `lab status [--device-query <query>] [--device-pool <pool>] [--require-capabilities <csv>]` | Summarize attached-device availability, explain selection decisions, and include ADB probe attempt/retry counts |
| `lab doctor [--device-query <query>] [--fix] [--device-pool <pool>] [--require-capabilities <csv>]` | Detect stale/offline/ambiguous lab state, retry transient probes, and return concrete remediation commands |
| `lab plan [--device-query <query>] [--device-pool <pool>] [--require-capabilities <csv>]` | Dry-run lab allocation and explain the selected or rejected devices, including recommended claim/run commands |
| `lab claim [--device-query <query>] [--owner <name>] [--ttl-sec 3600] [--claim-wait-sec 60] [--device-pool <pool>] [--require-capabilities <csv>]` | Claim exactly one selected device with a host-side lease token, or join the scheduler queue and wait fairly |
| `lab leases` | List active host-side device leases |
| `lab queue` | List active queued claim waiters for the lab scheduler |
| `lab release (--lease <lease-id> | --serial <adb serial>)` | Release a host-side device lease |
| `lab extend (--lease <lease-id> | --serial <adb serial>) [--ttl-sec 3600]` | Renew an active host-side device lease |
| `lab quarantine [--device-query <query>] --reason <text> [--owner <name>]` | Mark exactly one selected device unavailable until explicitly unquarantined |
| `lab quarantines` | List quarantined lab devices |
| `lab unquarantine --serial <adb serial>` | Remove a device quarantine |
| `lab inventory list` | List the durable lab inventory registry merged with currently attached devices |
| `lab inventory set (--serial <adb serial> | --device-query <query>) [--pool <pool>] [--capabilities <csv>] [--owner <name>]` | Register durable pool/capability metadata for one lab device |
| `lab inventory clear --serial <adb serial>` | Remove a device's durable lab inventory registration |
| `device-status (--device <serial> | --device-query <query>)` | Read selected device inventory metadata plus current readiness details |
| `adb server-status` | Host ADB server status |
| `adb version` | ADB binary version |
| `adb features --device <serial>` | ADB feature set for a device |
| `adb mdns check` | mDNS availability check |
| `wait-for-device --device <serial> --timeout-sec <n>` | Wait for device readiness; verifies `adb shell echo ping` before returning |
| `adb reconnect offline` | Reconnect an offline ADB transport (separate from `reconnect` view command) |
| `adb reconnect device` | Reconnect a device transport without changing the active view/profile state |
| `preflight --device <serial> --package <app.id>` | Device preflight check; writes `device-fingerprint.json` |
| `doctor [--device <serial> | --device-query <query>] [--package <app.id>] [options]` | Device-selection guidance, or unified onboarding diagnostics for adb, optional package preflight, and live-view readiness |
| `screen-state --device <serial>` | Dump current screen state |

`wait-for-device` is also available as `device-wait` or `adb wait-for-device`.
Active `lab claim` leases are honored by `--device-query` selection so CI and agent workflows do not accidentally target an already claimed device. `--claim-wait-sec` lets an operator or agent join a durable queue for the selected serial instead of failing immediately, and `lab queue` exposes that wait state for diagnostics. Stale leases can be released by lease id or directly by serial with `lab release --serial <adb serial>`. By default Luotsi stores leases, queue entries, quarantines, inventory, and device-health state under the local workspace; set `LUOTSI_LAB_STATE_ROOT` to point that shared lab contract at a central path.
Long-running jobs can renew an active lease with `lab extend --serial <adb serial> --ttl-sec <seconds>`.
Active quarantines are also honored by `--device-query`; use them for unhealthy hardware that should stay out of local and CI allocation until repaired.
`lab inventory` persists per-device pool and capability metadata in the Luotsi workspace. `--device-pool` and `--require-capabilities` let `lab status`, `lab doctor`, `lab plan`, `lab claim`, and `run` require that durable inventory registration before allocating a device.
When `lab plan` is ready, `recommended_commands` includes both an explicit `lab claim` command and a direct `run --path <scenarios> --claim-device ...` command for agents or CI jobs that want allocation and execution in one step. Blocked plans now also return additive scheduler hints such as `blocked_reason`, `next_capacity_at`, `suggested_wait_sec`, and `queue_depth`.

`doctor` is the first-run entry point. Without `--device` or `--device-query`, it lists adb-visible devices and returns `status`, `blockers`, `next_command`, and `recommended_commands` for selecting the next doctor command. With one selected device, it reuses the existing adb/version checks, optional package-specific preflight, and the same live-view readiness report exposed by `view-doctor`. The selected-device result includes a `readiness_plan` with `status`, `blockers`, `next_command`, and `recommended_commands` so operators and agents can see whether the machine is ready, what still blocks it, and which exact command to run next. When a package-aware report is ready, `next_command` points to `discover`; the same recommendation list includes package preflight, inspect, screen-state, persisted quickstart handoff, scenario validation, run, and live view commands. `doctor --fix` stages Luotsi-owned FFmpeg native libraries when the requested decoder is missing them, retrying transient setup/download failures before reporting a final setup result, then routes through the same helper/install readiness path as `view setup`. Published Luotsi bundles include those repair assets; source checkouts continue to resolve them from the repository layout.

---

## View & Profiles

See [view-session.md](view-session.md) for the full view reference (presets, backends, hotkeys, output modes, JSONL events, sharing).

| Command | Description |
|---|---|
| `view --device <serial> [options]` | Open live streaming mirror; human output by default, `-o jsonl`/`--json` for raw events |
| `view --profile <name>` | Open view using a saved profile |
| `view --last` | Reopen the last successful view session |
| `reconnect` | Reconnect using the last successful profile |
| `reconnect --profile <name>` | Reconnect using a specific profile |
| `view setup --device <serial> [options]` | Resolve helper, decoder, backend, and recording prerequisites without opening a stream (alias: `view-setup`) |
| `view-doctor --device <serial> [options]` | Diagnostic report: decoder, helper, backend, preflight, MediaProjection, recording |
| `profile-list` | List saved view profiles |
| `profile-delete --name <name>` | Delete a saved view profile |

View screenshots and operator-triggered recordings are written to the artifact root. By default that root is a timestamped directory under the host temp folder, such as `%TEMP%\luotsi\<timestamp>-view` on Windows or `/tmp/luotsi/<timestamp>-view` on Linux/macOS. Pass `--artifacts <directory>` to choose it. F12/toolbar screenshot writes `view-window-001-screenshot.png`; F9/toolbar record writes `view-window-record-001.h264` unless `--record <file.h264|file.mp4|file.mkv>` supplies a preferred output path. F7/toolbar open-folder opens the artifact root.

---

## Replay & Artifact Triage

`replay cluster` now adds cross-run failure intelligence to each cluster: similarity class/score, likely cause, best replay artifact root, and graph/scrub commands for the best representative bundle.

`replay graph` exposes `facts`, `causal_chains`, and `hypotheses` in addition to raw graph nodes and edges. Facts are compact subject-predicate-object statements for agents that need failure paths, transitions, selectors, actions, and evidence without traversing the full graph. Causal chains summarize the shortest transition path into each failure node. Hypotheses rank likely-cause hints with confidence, support IDs, and a follow-up command.

| Command | Description |
|---|---|
| `artifacts prune <directory> [--days <n>] [--max-bytes <n>] [--dry-run \| --apply-plan <digest>]` | [Preview local retention and apply a reviewed plan](#evidence-retention) |
| `artifacts list [--artifacts <directory>] [--limit 20]` | List artifact roots and run ids under the default Luotsi run-artifact home or `--artifacts <directory>` |
| `artifacts info (<artifact-root-or-run-id-or-package.zip> \| --last [--artifacts <directory>])` | Summarize one artifact root or run id, including index/replay flags, restored package intake audit when present, file categories, and next commands, without mutating the bundle; when given a package zip, validate the manifest and report redaction metadata, SHA-256, and unpack/packet-check/replay commands without extracting files; `--last` resolves the latest root under the default Luotsi run-artifact home or `--artifacts <directory>` |
| `artifacts open (<artifact-root-or-run-id> \| --last [--artifacts <directory>]) [--dry-run]` | Refresh/open the artifact index for a root or run id; run-id lookup and `--last` resolution search the default Luotsi run-artifact home or `--artifacts <directory>` |
| `artifacts pack <artifact-root-or-run-id> [--output <file.zip>] [--force] [--dry-run] [--redact lab-safe\|off\|support] [--approve-media-sha256 <hex>]` | Pack an artifact root into a zip with relative entries plus `luotsi-artifact-package.json` for sharing, upload, or local handoff; successful writes report SHA-256, `--redact lab-safe` redacts obvious secrets from text-like zip entries without mutating source artifacts, and `--dry-run` reports the output path, manifest, redaction metadata, and entry count without writing |
| `artifacts verify <artifact.zip> [--output <directory>] [--require-lab-safe]` | Validate a packed artifact bundle without writing files; reports manifest metadata, package SHA-256, lab-safe redaction status, entry count, the suggested unpack directory, and exact unpack/packet-check/replay commands; `--require-lab-safe` turns this into a non-zero handoff gate for packages that were not packed with `--redact lab-safe` |
| `artifacts unpack <artifact.zip> [--output <directory>] [--force] [--dry-run] [--require-lab-safe] [--sha256 <digest>]` | Extract a packed artifact bundle into a local root with zip-slip protection, required manifest validation, and package SHA-256 reporting; `--require-lab-safe` rejects unredacted packages before extraction, `--sha256` rejects checksum mismatches before writing, and `--dry-run` validates entries and the manifest without writing |
| `artifacts intake <artifact.zip> [--output <directory>] [--force] [--dry-run] [--require-lab-safe] [--sha256 <digest>] [--write-json] [--write-readme] [--open]` | One-step received-package handoff for support, CI, and agents; applies the same package validation and lab-safe/SHA gates as unpack, restores the artifact root, returns exact info/packet-check/open/replay commands, can persist schema-backed `artifact-intake-summary.json` / `artifact-intake.md`, and can open the refreshed index after a successful restore |
| `replay summarize --artifacts <artifact-root> [--format json|jsonl]` | Read `session-replay.json` and `session-timeline.jsonl` under an existing artifact root and emit condensed replay summaries, including failure-capsule linkage for failed scenario runs |
| `replay capsule --artifacts <artifact-root> [--write-readme] [--write-json]` | Write the replay capsule with session counts, primary failure, artifact counts, intake audit/package safety summary when present, recommended next steps, and suggested commands |
| `replay timeline --artifacts <artifact-root> [--failures] [--type <event-type>] [--contains <text>] [--source-path <timeline-path>] [--sequence <n>] [--since <timestamp>] [--until <timestamp>] [--context <n>] [--limit 200] [--format json|jsonl] [--write-json] [--write-jsonl] [--write-markdown]` | Read ordered replay timeline events with stable details and optional failure/type/text/source/time filtering |
| `replay scrub --artifacts <artifact-root> [--failures] [--source-path <timeline-path>] [--sequence <n>] [--context <n>] [--limit 200] [--write-json] [--write-markdown]` | Create a local previous/focused/next event scrub view with exact commands for moving through replay evidence |
| `replay graph --artifacts <artifact-root> [--failed] [--node-kind <kind>] [--edge-kind <kind>] [--action <text>] [--selector <text>] [--contains <text>] [--insight <kind>] [--severity info|warning|error] [--evidence <kind>] [--fact <text>] [--node <id> --depth 1] [--limit 200] [--format json|jsonl] [--write-json] [--write-jsonl] [--write-markdown]` | Build or query a stable node/edge model over sessions, timeline events, failures, scenarios, artifacts, actions, selectors, screen observations, telemetry signals, and scenario-draft provenance |
| `replay cluster --artifacts <artifact-root> [--min-count <n>] [--similarity same_failure_shape\|likely_same_cause\|same_bucket] [--contains <text>] [--write-json] [--write-markdown]` | Group failed replay sessions by normalized failure shape and emit triage intelligence, likely-cause hints, best replay commands, and replay/search commands |
| `replay demo [--artifacts <parent-directory>] [--human]` | Create a unique offline example under `./luotsi-demo` or the given parent. The default JSON envelope includes the recorded screen-state error, a separate fallback screenshot and paths to the recorded and synthetic logs and timelines. Use `--human` for terminal output. Reopen with `replay open --artifacts "<artifact-root>" --dry-run` or view `index.html`. The synthetic pass cannot prove a device fix. |
| `replay open (--artifacts <artifact-root> \| --last [--artifacts <directory>]) [--dry-run] [--write-json] [--write-markdown]` | Return the canonical replay front-door summary with session counts, primary failure, recommended next action, and follow-up commands before raw artifact browsing; refreshes the artifact index and, without `--dry-run`, opens `index.html` locally; `--last` reopens the latest local triage bundle without re-copying the path |
| `replay packet (--artifacts <artifact-root> \| --last [--artifacts <directory>]) [--check]` | Write `run-summary.json` and `run-summary.md`, return the `luotsi-run-summary.v1` packet with status, failure snapshot, focused evidence files, recommended next action, 60-second checklist, and follow-up commands, and avoid launching a browser; use this when CI or an agent wants the durable investigation packet directly; `--human` prints the same first-minute triage path inline; `--check` validates an existing packet without rewriting artifacts and returns the same next action/evidence/checklist handoff for continuation; `--last` resolves the latest local triage bundle |
| `replay scenario-draft --artifacts <artifact-root> [--output <scenario.json>\|--file <scenario.json>] [--name <name>] [--validate] [--write-json] [--write-markdown]` | Convert inspect/replay action events into a conservative starter scenario with review items, warnings, inserted pre-tap waits, cleanup normalizations, and optional immediate static validation |
| `replay search --artifacts <artifact-root> --contains <text> [--limit 50]` | Search replay timelines and text-like artifacts for errors, labels, telemetry, or log lines |

Artifact command quick guide:

- Use `replay packet --check --strict policy.json` for the [strict UI evidence check](schemas/luotsi-run-summary-v1.md#strict-ui-evidence-check). It checks the named visibility assertion, run age, scenario path, file digests and captured text offline. A valid `replay packet --check` can still have `data.execution_evidence` set to `inconclusive`. Read `data.execution_evidence_reason` for context. Require `observed` and the original run result in CI. A failed step also demonstrates execution.

- After restoring a package to a different directory, run `luotsi replay packet --artifacts <restored-root>` before `luotsi replay packet --artifacts <restored-root> --check`. This regenerates local navigation metadata; retain the original ZIP and its independently supplied expected SHA-256 as the source evidence. Intake/unpack recommendations include this preparation step; they do not execute it automatically.
- Packet checking rejects missing and zero-byte referenced evidence files, but does not parse every evidence payload or authenticate extracted contents. Non-empty does not mean complete or valid. Use `artifacts verify --sha256 <expected-digest>` on the original ZIP for byte-integrity verification; a packet with no evidence sessions can still be structurally valid.

- `artifacts list` is the discovery step for local runs. It returns run ids, roots, file counts, index presence, replay metadata presence, and exact info/open/pack commands.
- Use `artifacts open --last` for the latest generic artifact browser.
- Use `replay open --last` for the latest replay-specific next actions.
- `run-summary.json` uses the `luotsi-run-summary.v1` contract documented in `docs/schemas/luotsi-run-summary-v1.md`; use `replay packet --check` as the CI/agent gate for an existing packet. The gate verifies the Markdown companion, failure snapshot, focused evidence files, packet gate, copy-paste commands, checklist, first action, primary failure details, and command section. `replay packet --human` and `replay packet --check --human` print status, primary failure evidence, evidence files, the best next command, a `copy_paste` block that starts with the packet validation gate command, checklist commands, and packet paths without requiring a JSON reader.
- `artifacts info` is the non-mutating check for one artifact root or package zip:
  - For roots, it reports index/replay flags plus artifact category counts, next commands, and any persisted intake audit status/share-safety/SHA verification.
  - For package zips, it validates the manifest and entries, reports redaction metadata plus SHA-256, and returns checksum-verified unpack plus `replay packet --check` commands without creating files.
- `artifacts verify` is the explicit received-package gate. It reports `share_safety` (`lab_safe` or `not_redacted`), checks every archive entry against the manifest, and with `--require-lab-safe` returns `status: blocked`, blockers, redaction-repair commands, and exit code 1 for unredacted packages.
- `artifacts pack` writes a zip with relative paths, reports the package SHA-256, recommends an unpack command with `--sha256`, carries `--require-lab-safe` on lab-safe package handoff commands, and refuses to overwrite unless `--force` is supplied.
- `artifacts unpack` extracts the zip into a local artifact root, reports the source package SHA-256, rejects unsafe entries, rejects `--require-lab-safe` failures and `--sha256` mismatches before writing files, and supports `--dry-run` for the same package validation without creating files.
- `artifacts intake` is the one-command restore path for received packages. It performs the same validation, reports `status` (`validated` or `restored`), can launch the refreshed index with `--open`, can write `artifact-intake-summary.json` with schema `luotsi-artifact-intake.v1` plus `artifact-intake.md`, and returns exact next commands for info, packet validation, open, and replay. `replay capsule` surfaces those intake files and compact status/share-safety/SHA verification fields when they are present in the restored root.
- `replay open` remains the canonical replay front door, and replay commands continue to provide the persisted JSON/Markdown/JSONL review artifacts described in their command rows above.


---

## Wireless

### Legacy (Android ≤10)

`wireless` infers the device Wi-Fi address from `adb shell ip route get 8.8.8.8` when `--host` is omitted, then switches the device to TCP/IP mode.

```bash
luotsi wireless --device <usb-serial> --host 192.168.0.44
```

### TLS/mDNS (Android 11+)

Three commands cover the modern wireless debugging pairing flow:

| Command | Description |
|---|---|
| `wireless-scan` | Scan for `_adb-tls-pairing._tcp`, `_adb-tls-connect._tcp`, and legacy `_adb._tcp` services |
| `wireless-pair --endpoint <host:port> --code <code>` | Pair with a device; pass `--service <name>` from `wireless-scan` instead of `--endpoint` |
| `wireless-connect --endpoint <host:port>` | Connect to a paired device |
| `wireless-connect --service <service-name>` | Resolve a `_adb-tls-connect._tcp` service and connect |
| `wireless-connect ... --save-profile <name>` | Connect and save a view profile in one step |

`wireless-scan` is useful for inspecting available services. `wireless-pair` and `wireless-connect --service` perform their own mDNS discovery when no explicit endpoint is supplied — `wireless-scan` is not a prerequisite. If only one service of the required type is discovered, `--endpoint` and `--service` can be omitted.

`wireless-pair` without `--code` returns a structured error — `adb pair` requires interactive input that Luotsi cannot safely drive. Run `adb pair <host:port>` manually or always pass `--code`.

The returned `device_selector` from `wireless-connect` can be passed directly to `view --device`.

```bash
luotsi wireless-connect --service adb-14141FDF600081-TnSdi9 --save-profile desk-wifi
luotsi view --profile desk-wifi
```

---

## Port Forwarding

Endpoints use adb syntax: `tcp:8080`, `tcp:0`, `localabstract:service`.

| Command | Description |
|---|---|
| `forward --local <endpoint> --remote <endpoint>` | Forward a host port to a device port |
| `forward-list` | List active host→device forwards |
| `forward-remove --local <endpoint>` | Remove a host→device forward |
| `reverse --remote <endpoint> --local <endpoint>` | Forward a device port to a host port |
| `reverse-list` | List active device→host reverses |
| `reverse-remove --remote <endpoint>` | Remove a device→host reverse |

---

## App Lifecycle

| Command | Description |
|---|---|
| `start-app --package <app.id> [--activity <activity>] [--wait]` | Launch an app |
| `start-uri --uri <uri> [--package <app.id>] [--activity <activity>] [--action <intent>] [--wait]` | Launch a URI intent |
| `force-stop --package <app.id>` | Force-stop an app |
| `clear --package <app.id>` | Clear app data (alias: `clear-app`) |
| `is-app-installed --package <app.id>` | Check if a package is installed |
| `list-installed-packages [--third-party]` | List installed packages |
| `wait-for-activity --activity <activity-or-pattern>` | Wait until an activity is in the foreground |
| `wait-for-not-activity --activity <activity-or-pattern>` | Wait until an activity leaves the foreground |
| `grant-permission --package <app.id> --permission <permission>` | Grant a runtime permission |
| `revoke-permission --package <app.id> --permission <permission>` | Revoke a runtime permission |

---

## Interaction, Logs, and Capture

These commands are the direct device-control surface outside scenarios and `inspect`.

| Command | Description |
|---|---|
| `wait-visible --text <label> [--timeout-sec 15]` | Wait until a visible text selector appears on screen |
| `tap-text --device <serial> --text <text>` | Tap a UI element by visible text |
| `tap --x <px> --y <px>` | Tap an absolute screen coordinate |
| `type-text --text <value>` | Send text input to the focused field |
| `keyevent --code <code>` | Send an Android key event such as `KEYCODE_HOME` |
| `logcat [--tail 200]` | Snapshot recent raw logcat lines |
| `wait-log --device <serial> --contains <text> --timeout-sec <n>` | Wait for a logcat line matching a substring |
| `record --output <file.mp4> [--time-limit-sec 30]` | Record the device screen to a host video file |

`record` is the direct ADB screenrecord command and writes exactly to `--output`. It is separate from live-view F9 recording, which records the decoded live stream and defaults to the current artifact root.

---

## Telemetry & Semantic Waits

Luotsi reads the `LUOTSI_DEVICE_TELEMETRY` logcat marker to parse structured semantic events from the app under test.

| Command | Description |
|---|---|
| `telemetry-tail --device <serial> --tail <n>` | Snapshot recent telemetry from logcat |
| `telemetry-watch --device <serial> --timeout-sec <n>` | Collect telemetry over a bounded window |
| `wait-step --device <serial> --step <name>` | Wait for a `LUOTSI_DEVICE_TELEMETRY` step event |
| `wait-action-ready --device <serial> --action <name> [--step <name>]` | Wait for a `LUOTSI_DEVICE_TELEMETRY` action-ready event |

`telemetry-tail` and `telemetry-watch` write both `.txt` and `.json` artifacts alongside parsed events and any malformed telemetry lines.

---

## Scenarios & Inspect

| Command | Description |
|---|---|
| `journey-intake init [--output <path>] [--package <app.id>] [--device <serial>] [--scenario <scenario.json>] [--artifacts <directory>] [--run-artifacts <directory>] [--write-markdown]` | Create a non-executable Android CLI Journey-style intake handoff with review guardrails and next commands |
| `journey-intake validate --file <path>` | Validate a non-executable Android CLI Journey-style intake handoff before Luotsi scenario drafting |
| `journey-intake draft-scenario --file <path> --output <scenario.json>` | Convert a valid Journey intake into a review-required Luotsi evidence skeleton without creating a device host |
| `scenario-init [--file <path>] [--name <name>] [--package <app.id>]` | Generate a starter scenario with metadata, setup, screenshot-oriented steps, teardown, docs link, and next commands |
| `scenario-list --path <scenario-file-or-directory-or-glob> [filters]` | Discover scenario files and report matched names, tags, and actions without executing them |
| `scenario-validate (--file <path> | --path <path>)` | Validate one or many scenarios without creating a device host |
| `scenario-explain --file <path>` | Summarize scenario metadata, lifecycle step counts, actions, docs, and suggested commands |
| `discover --device <serial> --package <app.id> [--activity <activity>] [--budget 5m] [--max-actions 25] [--max-depth 2] [--allow-text <patterns>] [--deny-text <patterns>]` | Explore visible real-device UI state, write discovery and replay artifacts, and emit a review-required JSON scenario candidate |
| `run --device <serial> --file <path>` | Execute one JSON scenario playbook; also supports `--validate-only`, `--progress`, `--events-jsonl`, `--report-json`, `--report-junit`, `--capture-on`, and `--attach-artifacts` |
| `run --device <serial> --path <scenario-file-or-directory-or-glob>` | Execute one or many scenario files discovered from a file, directory, or glob; supports filtering, `--dry-run`, `--validate-only`, progress, reporting, artifact-policy flags, and sharding |
| `inspect --device <serial>` | Open an agent-driven JSONL inspection session |

See [scenarios.md](scenarios.md) for the playbook format and full action reference.

`discover` is the conservative autonomous layer over inspect, run, and replay. It starts the package unless `--no-start` is supplied, reads screen-state snapshots, applies built-in and configured tap policy, taps safe visible clickable elements, follows changed screens up to `--max-depth`, and backtracks when a branch is exhausted, the depth limit is reached, or the run ends. Use comma- or semicolon-separated policy patterns with `--allow-text`, `--deny-text`, `--deny-resource-id`, and `--deny-class` to constrain what discovery may tap; skipped candidates are emitted as `action_skipped` events and the active policy is persisted in `discovery-map.json`. Discovery stops on budget expiry, action limit, no new actions, or a recorded command failure. It writes `discovery-map.json`, `discovery-events.jsonl`, `session-timeline.jsonl`, and `session-replay.json` so the run can be reopened through replay. Generated scenario candidates follow the observed traversal/backtrack order and remain starter artifacts with provenance in the discovery map; review them before using them as CI coverage.

### Inspect mode protocol

`inspect` is a JSONL request/response session.

- Client writes one JSON command object per line.
- Luotsi writes JSONL events with snake_case keys.

Primary inspect events:

- `session_started`
- `screen_snapshot`
- `screen_delta`
- `command_result`
- `session_ended`
- `protocol_error`
- `session_error`

For command examples, see the public [AI agent workflows](https://digablesolutions.github.io/luotsi/docs/core-workflows/ai-agent-workflows/) guide.

### View mode events

A live `session-timeline.jsonl` supports concurrent readers. Luotsi reserves the same full path for a single live writer before opening it for overwrite. Windows enforces file sharing on independent handles. Unix coordinates Luotsi writers in the same user's local runtime namespace. Other tools, path aliases such as symlinks, separate containers and remote hosts can bypass that reservation. Use a distinct artifact root per live run. Closing a stream releases its reservation, including during cancellation.

`view` is an interactive session. It prints human progress by default, streams raw JSONL events with `-o jsonl`, `--output jsonl`, or `--json`, and always writes those events to `session-timeline.jsonl`. `-o json` is accepted as a JSONL alias because live view is a line-oriented stream. Core lifecycle events include `view_started`, `view_stats`, `view_reconnect_requested`, `view_reconnected`, `view_error`, and `view_ended`, with additional operational events for recording/share/input blocking.

See [view-session.md](view-session.md) for the complete event table and operator controls.

`scenario-list` and `run --path` share the same discovery filters: `--include-tag`, `--exclude-tag`, `--name`, and `--action`. `run --path` also supports `--shard-count`, `--shard-index`, and `--shard-strategy` for parallel execution.

Scenario runner flags:

- `--validate-only` validates the selected scenario file(s) and writes reports without creating a device host or executing device work.
- `--dry-run` is available only with `run --path`; it returns the selected scenario plan after filtering and sharding without validating or executing it.
- `--validate-only` and `--dry-run` are mutually exclusive.
- `--events-jsonl`, `--report-json`, and `--report-junit` write machine-readable run outputs for validation and execution flows. Run JSON payloads now include additive `governance`, `device_health`, and `ci_policy` objects. `governance` classifies whether the run looks product-, lab-, environment-, or harness-related; `device_health` tracks the rolling device state (`healthy`, `suspect`, `recovering`, `quarantined`) plus retry/pass-threshold counters; and `ci_policy` summarizes the recommended CI outcome and exit code. JUnit mirrors these signals under `luotsi.governance.*`, `luotsi.device_health.*`, and `luotsi.policy.*` testsuite and testcase properties.
- `--progress auto|line|plain|quiet|jsonl` controls live progress on stderr. `--quiet` also selects quiet progress for `run` unless `--progress quiet` is supplied explicitly. The final command envelope stays on stdout unless one-shot quiet output is enabled; `--events-jsonl` remains the durable event artifact.
- `--output-dir <directory>` is a scenario-run alias for `--artifacts <directory>`. Successful run results include `artifact_commands` with exact `replay open`, `artifacts open`, and `artifacts pack` commands for the run artifact root.
- `--capture-on failure|never` controls runtime failure capture during scenario execution.
- `--attach-artifacts never|on-failure|always` controls whether report outputs include artifact references.
- `--claim-device` creates a host-side lab lease for the selected `--device` or `--device-query` serial and releases it in a `finally` path after the scenario run. Use `--owner <name>` and `--ttl-sec <seconds>` to identify the run and set the safety expiry. Add `--claim-wait-sec <seconds>` to join the durable scheduler queue and wait fairly for the selected serial when it is already leased or already has queued claimers.
- `--device-pool <pool>` and `--require-capabilities <csv>` apply the same lab admission contract during `run` allocation. Devices can satisfy capabilities from durable `lab inventory` registration plus inferred live facts such as `adb`, transport, type, and `model:<model>`.
- `--ci-policy off|advisory|enforced` controls whether Luotsi only emits the CI policy (`advisory`) or also applies its recommended exit code directly (`enforced`). `--device-health-window-days`, `--retry-budget`, and `--pass-threshold` control the rolling registry window, auto-quarantine threshold, and recovery threshold for device trust.

### Device-boundary action permissions

`run`, `inspect`, and `discover` support host-side action permission enforcement before any device mutation executes:

- `--policy-mode permissive|restricted|unattended` (default `permissive`; `--restricted` is shorthand for `--policy-mode restricted`).
- `--allow-high-impact` explicitly grants consent for `high_impact` actions (such as `typeText`, `typePin`, `startUri`, `forceStop`, `clear`, `grantPermission`, `revokePermission`) when running under `restricted` or `unattended` policy.
- `--allow-packages <csv>` restricts device actions and live foreground-package probes to the listed Android package names.
- `--allow-actions <csv>` and `--deny-actions <csv>` specify explicit action allowlists and denylists.
- `--max-policy-actions <n>` and `--max-policy-duration-sec <seconds>` cap mutating device actions and policy wall-clock duration.
- `--action-policy <file.json>` loads policy defaults from JSON before CLI overrides.

Denied actions fail before touching the device, emit `error.category: "policy_denied"` with `continuation.outcome: "needs_input"`, skip post-denial failure capture/teardown, and write a redacted `action-policy-audit.json` artifact whenever a policy is enforced.

---

## Output Envelopes

When present, follow the top-level [`continuation`](../examples/agents/README.md#follow-one-continuation) after checking exit status and `ok`. Only `runnable` supplies `executable` and `arguments`. Review the reason, side effects and prerequisites. Stop on `terminal` or `needs_input`. Legacy hints remain available for older clients.

Normal command mode returns a single JSON envelope with `schema`, `ok`, `command`, `started_at`, `ended_at`, `data`, `artifacts`, `provenance`, and `error`. Use `--human` or `--console-output human` on one-shot commands when local terminal readability matters; use `--quiet` or `--console-output quiet` to suppress successful command output while still printing failure envelopes; rerun with `--json` or omit the human flag for the full machine-readable envelope. Luotsi intentionally does not use a global `--output` mode for command envelopes because existing commands such as `record` and `replay scenario-draft` already use `--output` as a file path.

Human output for artifact roots includes `guide: artifact root is durable evidence; replay packet writes run-summary.json and run-summary.md` plus a `next:` command when Luotsi can name the follow-up. When no direct next action is available, the fallback is `luotsi replay packet --artifacts <artifact-root>` before generic artifact-browser commands.

Human output for artifact roots and replay capsules includes a compact `intake:` line when a restored package audit is present, so operators can see lab-safe and SHA verification status without opening the JSON envelope.

Source checkouts include executable parser examples at `examples/agents/extract-next-command.py` and `examples/agents/extract-next-command.mjs`. They accept one JSON envelope or a saved JSONL-style log and print the best next command.

Long-lived `inspect` and `view` sessions are the main exceptions: `inspect` streams JSONL, while `view` prints human output by default and streams JSONL only with `-o jsonl`, `--output jsonl`, or `--json`. `replay summarize --format json|jsonl` is the other intentional exception for CI-oriented replay export.

Common `error.category` values currently include:

| Category | Typical meaning |
|---|---|
| `usage_error` | The command line or scenario input is invalid |
| `policy_denied` | An action permission policy blocked an unapproved, out-of-scope, or over-budget device action |
| `log_wait_timeout` | A `wait-log` operation timed out |
| `oracle_timeout` | A semantic telemetry wait such as `wait-step` or `wait-action-ready` timed out |
| `configuration_error` | Host, adb, device-availability, helper, or environment setup is not ready |
| `selector_or_screen_state` | A UI/screen-state wait timed out |
| `scenario_error` | A scenario failed for another runtime reason |

The exact classification is derived from the current command failure path, so treat these as the current public values rather than a forever-closed enum.

## Evidence retention

Available on main after v0.2.0-rc.1. Local evidence has **no automatic expiry**. Use a private local directory dedicated to Luotsi, with ordinary files and no external writers or mounted subtrees. Use the real path without symlinks. Keep this directory under one trusted operator's control. Advisory locks cannot coordinate arbitrary writers on network shares or across Windows and WSL.

```bash
luotsi artifacts prune ./runs --days 30 --max-bytes 10737418240 --dry-run
# After reviewing data.inventory, repeat with the exact data.plan digest
luotsi artifacts prune ./runs --days 30 --max-bytes 10737418240 --apply-plan "$REVIEWED_PLAN"
```

Omit both action flags for the same read-only preview. JSON output lists each recognized run, logical bytes, last activity, reason and proposed deletion. Specify at least one limit. Age uses whole 24-hour days (1–36500) since the later of session end and latest filesystem write. The byte limit includes protected runs. After age expiry, eligible runs go oldest first until the remaining size fits. Zero requests removal of every eligible run if feasible. If protected bytes alone exceed the budget or a scan is incomplete, budget eviction stops and `budget_met` is false. Explicit age expiry still applies. Sizes exclude skipped subtrees and unrelated files.

Only timestamped direct children ending in `-run`, `-inspect`, `-view` or `-discover` with matching replay metadata and timeline qualify. Other directories, ZIPs and loose reports remain outside this policy. Protect baselines by creating an empty `.luotsi-pin` file inside each run before preview. Keep the original when sending a reduced support export. Recent writes (under an hour), incomplete or nested sessions, open Luotsi timelines, read-only files, links and reparse points block removal.

Review the plan locally. It binds the root, policy, inventory, entry names, sizes and timestamps. Any mismatch requires another preview. It does not authenticate file contents. Applied deletions are permanent. Each apply creates a flushed `.luotsi-prune-*.jsonl` audit under the root containing policy, digest, counts in bytes, stages and operation identifiers with run timestamps and command kinds. It excludes payloads and private filenames. Keep or expire these audit files separately.

Ctrl+C stops between runs. On interruption, check the last audit entry and `data.pending`. If `audit_incomplete` is true, the final record could not be flushed. Deleted bytes count fully removed runs. A hard stop can leave a partially deleted `.luotsi-pending-*` directory. Further applies are blocked until you inspect it, recover remaining evidence to separate storage and move the pending directory out of the root. Preview again before continuing.

---

## Command Inventory (Generated)

Generated from `CommandRegistry` (`luotsi commands`). Device-dependent capability metadata is statically reported as `unknown` (`unknown_until_probed`) until probed against a live device.

<!-- BEGIN GENERATED: COMMAND_INVENTORY -->
| Command | Family | Effect | Targets Device | Output Shape | Aliases & Subcommands |
|---|---|---|---|---|---|
| `luotsi devices` | Device inventory and readiness | `read_only` | yes | `json_envelope` | — |
| `luotsi lab` | Device inventory and readiness | `read_only` | yes | `json_envelope` | `luotsi lab status`, `luotsi lab doctor`, `luotsi lab plan`, `luotsi lab claim`, `luotsi lab leases`, `luotsi lab queue`, `luotsi lab release`, `luotsi lab extend`, `luotsi lab quarantine`, `luotsi lab quarantines`, `luotsi lab unquarantine`, `luotsi lab inventory list`, `luotsi lab inventory set`, `luotsi lab inventory clear` |
| `luotsi device-status` | Device inventory and readiness | `read_only` | yes | `json_envelope` | — |
| `luotsi wait-for-device` | Device inventory and readiness | `read_only` | yes | `json_envelope` | `luotsi device-wait` |
| `luotsi preflight` | Device inventory and readiness | `read_only` | yes | `json_envelope` | — |
| `luotsi doctor` | Device inventory and readiness | `read_only` | yes | `json_envelope` | — |
| `luotsi adb` | ADB server and wireless | `read_only` | yes | `json_envelope` | `luotsi adb server-status`, `luotsi adb version`, `luotsi adb features`, `luotsi adb mdns check`, `luotsi adb wait-for-device`, `luotsi adb device-wait`, `luotsi adb reconnect` |
| `luotsi wireless` | ADB server and wireless | `high_impact` | yes | `json_envelope` | — |
| `luotsi wireless-scan` | ADB server and wireless | `read_only` | yes | `json_envelope` | — |
| `luotsi wireless-pair` | ADB server and wireless | `high_impact` | yes | `json_envelope` | — |
| `luotsi wireless-connect` | ADB server and wireless | `high_impact` | yes | `json_envelope` | — |
| `luotsi view` | Live view and profiles | `app_or_device_change` | yes | `human_or_jsonl_stream` | — |
| `luotsi reconnect` | Live view and profiles | `app_or_device_change` | yes | `human_or_jsonl_stream` | — |
| `luotsi view-setup` | Live view and profiles | `app_or_device_change` | yes | `json_envelope` | `luotsi view setup` |
| `luotsi view-doctor` | Live view and profiles | `read_only` | yes | `json_envelope` | — |
| `luotsi profile-list` | Live view and profiles | `read_only` | no | `json_envelope` | — |
| `luotsi profile-delete` | Live view and profiles | `app_or_device_change` | no | `json_envelope` | — |
| `luotsi forward-list` | App and port plumbing | `read_only` | yes | `json_envelope` | — |
| `luotsi forward` | App and port plumbing | `high_impact` | yes | `json_envelope` | — |
| `luotsi forward-remove` | App and port plumbing | `high_impact` | yes | `json_envelope` | — |
| `luotsi reverse-list` | App and port plumbing | `read_only` | yes | `json_envelope` | — |
| `luotsi reverse` | App and port plumbing | `high_impact` | yes | `json_envelope` | — |
| `luotsi reverse-remove` | App and port plumbing | `high_impact` | yes | `json_envelope` | — |
| `luotsi start-app` | App and port plumbing | `app_or_device_change` | yes | `json_envelope` | — |
| `luotsi start-uri` | App and port plumbing | `high_impact` | yes | `json_envelope` | — |
| `luotsi force-stop` | App and port plumbing | `high_impact` | yes | `json_envelope` | — |
| `luotsi clear` | App and port plumbing | `high_impact` | yes | `json_envelope` | `luotsi clear-app` |
| `luotsi wait-for-activity` | App and port plumbing | `read_only` | yes | `json_envelope` | — |
| `luotsi wait-for-not-activity` | App and port plumbing | `read_only` | yes | `json_envelope` | — |
| `luotsi is-app-installed` | App and port plumbing | `read_only` | yes | `json_envelope` | — |
| `luotsi list-installed-packages` | App and port plumbing | `read_only` | yes | `json_envelope` | — |
| `luotsi grant-permission` | App and port plumbing | `high_impact` | yes | `json_envelope` | — |
| `luotsi revoke-permission` | App and port plumbing | `high_impact` | yes | `json_envelope` | — |
| `luotsi screen-state` | Inspect, interact, and capture | `read_only` | yes | `json_envelope` | — |
| `luotsi inspect` | Inspect, interact, and capture | `app_or_device_change` | yes | `jsonl_session` | — |
| `luotsi discover` | Inspect, interact, and capture | `app_or_device_change` | yes | `json_envelope` | — |
| `luotsi telemetry-tail` | Inspect, interact, and capture | `read_only` | yes | `json_envelope` | — |
| `luotsi telemetry-watch` | Inspect, interact, and capture | `read_only` | yes | `json_envelope` | — |
| `luotsi wait-step` | Inspect, interact, and capture | `read_only` | yes | `json_envelope` | — |
| `luotsi wait-action-ready` | Inspect, interact, and capture | `read_only` | yes | `json_envelope` | — |
| `luotsi wait-visible` | Inspect, interact, and capture | `read_only` | yes | `json_envelope` | — |
| `luotsi tap-text` | Inspect, interact, and capture | `app_or_device_change` | yes | `json_envelope` | — |
| `luotsi tap` | Inspect, interact, and capture | `app_or_device_change` | yes | `json_envelope` | — |
| `luotsi type-text` | Inspect, interact, and capture | `high_impact` | yes | `json_envelope` | — |
| `luotsi keyevent` | Inspect, interact, and capture | `app_or_device_change` | yes | `json_envelope` | — |
| `luotsi logcat` | Inspect, interact, and capture | `read_only` | yes | `json_envelope` | — |
| `luotsi wait-log` | Inspect, interact, and capture | `read_only` | yes | `json_envelope` | — |
| `luotsi record` | Inspect, interact, and capture | `app_or_device_change` | yes | `json_envelope` | — |
| `luotsi artifacts` | Artifact replay and triage | `read_only` | no | `json_envelope` | `luotsi artifacts list`, `luotsi artifacts prune`, `luotsi artifacts info`, `luotsi artifacts open`, `luotsi artifacts pack`, `luotsi artifacts verify`, `luotsi artifacts unpack`, `luotsi artifacts intake` |
| `luotsi replay` | Artifact replay and triage | `read_only` | no | `json_envelope_or_raw` | `luotsi replay demo`, `luotsi replay open`, `luotsi replay packet`, `luotsi replay triage`, `luotsi replay summarize`, `luotsi replay capsule`, `luotsi replay timeline`, `luotsi replay scrub`, `luotsi replay graph`, `luotsi replay cluster`, `luotsi replay scenario-draft`, `luotsi replay draft-scenario`, `luotsi replay search` |
| `luotsi commands` | Install and update | `read_only` | no | `json_envelope` | — |
| `luotsi help` | Install and update | `read_only` | no | `text` | — |
| `luotsi quickstart` | Install and update | `read_only` | no | `json_envelope` | — |
| `luotsi quickstart-verify` | Install and update | `read_only` | no | `json_envelope` | — |
| `luotsi version` | Install and update | `read_only` | no | `json_envelope` | — |
| `luotsi update` | Install and update | `high_impact` | no | `json_envelope` | — |
| `luotsi journey-intake` | Scenarios and CI reports | `read_only` | no | `json_envelope` | `luotsi journey-intake init`, `luotsi journey-intake validate`, `luotsi journey-intake draft-scenario` |
| `luotsi scenario-init` | Scenarios and CI reports | `app_or_device_change` | no | `json_envelope` | — |
| `luotsi scenario-list` | Scenarios and CI reports | `read_only` | no | `json_envelope` | — |
| `luotsi scenario-validate` | Scenarios and CI reports | `read_only` | no | `json_envelope` | — |
| `luotsi scenario-explain` | Scenarios and CI reports | `read_only` | no | `json_envelope` | — |
| `luotsi run` | Scenarios and CI reports | `app_or_device_change` | yes | `json_envelope` | — |
<!-- END GENERATED: COMMAND_INVENTORY -->
