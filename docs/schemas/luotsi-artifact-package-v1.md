# `luotsi-artifact-package.v1`

Machine-readable JSON Schema (Draft 2020-12):
- Manifest (`luotsi-artifact-package.json`, including `redaction` and `support_export`): [luotsi-artifact-package.v1.schema.json](luotsi-artifact-package.v1.schema.json)
- Full schema inventory & versioning policy: [README.md](README.md)

`luotsi-artifact-package.json` is the manifest embedded at the root of every `luotsi artifacts pack` zip. It is the durable handoff contract for replayable artifact packages. Use `luotsi artifacts verify <artifact.zip> [--sha256 <digest>]` to validate the manifest, archive entries, SHA-256, and redaction status without extracting the package. Use `luotsi artifacts verify <artifact.zip> --require-lab-safe [--sha256 <digest>]` or `luotsi artifacts unpack <artifact.zip> --require-lab-safe [--sha256 <digest>]` when support or CI must reject unredacted packages before unpacking.

Use `luotsi artifacts info <artifact.zip>` to inspect and validate a package manifest, redaction metadata, SHA-256, and unpack/packet-check/replay commands before extracting files. Use `luotsi artifacts intake <artifact.zip> --require-lab-safe --write-json --write-readme --sha256 <digest>` to enforce lab-safe redaction, verify package bytes, restore the artifact root, persist the intake audit summary, and return info/packet-check/open/replay commands in one step. The lower-level `luotsi artifacts unpack <artifact.zip> --require-lab-safe --sha256 <digest>` command enforces the same gates before extraction; failures happen before files are written.

## Top-level fields

| Field | Type | Required | Meaning |
|---|---|---|---|
| `schema` | string | yes | Exact schema identifier. Current value: `luotsi-artifact-package.v1`. |
| `run_id` | string | yes | Artifact root/run identifier used for the packaged bundle. |
| `created_at` | string | yes | RFC 3339 timestamp for when the package manifest was created. |
| `source_file_count` | integer | yes | Number of source artifact files included in the package, excluding the manifest itself. |
| `category_counts` | object | yes | Aggregate file-category counts for the packaged source files. |
| `redaction` | object | no | Optional packaging redaction policy and counts. Present when `artifacts pack --redact lab-safe` was used. |
| `recommended_commands` | array | yes | Suggested post-unpack commands. These use `<unpacked-artifact-root>` placeholders because the final local path is chosen at unpack time. |
| `files` | array of strings | yes | Ordered relative file paths included from the source artifact root. |

## `category_counts`

`category_counts` uses these integer fields:

- `screenshots`
- `videos`
- `reports`
- `logs`
- `timelines`
- `other`

## `redaction`

`redaction` is omitted for default exact-copy packages. When present, it uses these fields:

| Field | Type | Required | Meaning |
|---|---|---|---|
| `mode` | string | yes | Redaction mode used while writing zip entries. Current values: `lab-safe` or `off`. |
| `redacted_file_count` | integer | yes | Number of text-like package entries whose contents changed during packaging. |
| `text_file_count` | integer | yes | Number of package entries considered text-like by the packaging policy. |
| `scope` | string | no | `text_only` for lab-safe, `none` for off. |
| `coverage` | string | no | `counted` when both counts are available, otherwise `unknown`. |
| `unreviewed_media_count` | integer | no | Images and video copied unchanged, identified by extension (PNG, JPG, JPEG, WebP, BMP, GIF, MP4, WebM, MOV, MKV, H264). |
| `other_uninspected_count` | integer | no | Other files copied without text redaction, including unknown extensions. |
| `warning` | string | no | Review reminder for unknown coverage or nonzero counts. |

Check `data.manifest.redaction` in pack previews, pack, verify and intake results. Luotsi derives counts from file names when both fields are present and the text counts are consistent with the file list. Treat missing counts on older manifests as unknown. The `--require-lab-safe` gate checks the declared mode only. A matching mode or zero counts cannot certify that an archive is safe to share. Review text for missed secrets and inspect copied content before handing it off.

`lab-safe` is conservative and intended for support, CI, and agent handoff. It redacts obvious secrets from text-like entries and copies binary media byte-for-byte; it does not mutate source artifact files.

## `recommended_commands`

Each `recommended_commands` item is an object with:

| Field | Type | Required | Meaning |
|---|---|---|---|
| `kind` | string | yes | Stable machine-readable command kind. |
| `summary` | string | yes | Short human-readable explanation. |
| `command` | string | yes | Suggested CLI command template. |

## Example

```json
{
  "schema": "luotsi-artifact-package.v1",
  "run_id": "20260526-120000-run",
  "created_at": "2026-05-26T12:00:00Z",
  "source_file_count": 2,
  "category_counts": {
    "screenshots": 0,
    "videos": 0,
    "reports": 0,
    "logs": 0,
    "timelines": 1,
    "other": 1
  },
  "redaction": {
    "mode": "lab-safe",
    "redacted_file_count": 1,
    "text_file_count": 2,
    "scope": "text_only",
    "coverage": "counted",
    "unreviewed_media_count": 0,
    "other_uninspected_count": 0
  },
  "recommended_commands": [
    {
      "kind": "info_artifacts",
      "summary": "Inspect the unpacked artifact root without opening it.",
      "command": "luotsi artifacts info <unpacked-artifact-root>"
    },
    {
      "kind": "replay_packet",
      "summary": "Regenerate local navigation metadata for the restored root; retain the original ZIP as source evidence.",
      "command": "luotsi replay packet --artifacts <unpacked-artifact-root>"
    },
    {
      "kind": "replay_packet_check",
      "summary": "Validate the restored run summary packet before triage.",
      "command": "luotsi replay packet --artifacts <unpacked-artifact-root> --check"
    },
    {
      "kind": "open_artifacts",
      "summary": "Open the unpacked artifact root locally.",
      "command": "luotsi artifacts open <unpacked-artifact-root>"
    },
    {
      "kind": "replay_open",
      "summary": "Open the replay workbench for the unpacked artifact root.",
      "command": "luotsi replay open --artifacts <unpacked-artifact-root>"
    }
  ],
  "files": [
    "index.html",
    "session-timeline.jsonl"
  ]
}
```

## Compatibility rules

- Unknown fields must be ignored.
- Use `info_artifacts` for a non-mutating file/category check, `replay_packet` to regenerate local navigation metadata at the restored root, then `replay_packet_check` to validate the restored `run-summary.json` before broad triage. Regeneration is an explicit caller action, not automatic execution of packaged commands. Retain the original ZIP and expected SHA-256 as source evidence; generated summaries describe the local review location, not a new device run.
- Use `replay_open` for the replay workbench, and `open_artifacts` only when you specifically need the generic artifact browser.
- Missing `redaction` means the package was created before redaction metadata existed or with the default exact-copy policy.
- `artifacts verify --require-lab-safe` treats missing `redaction` or any non-`lab-safe` mode as a blocked handoff gate and exits non-zero while still reporting manifest/SHA details.
- `artifacts unpack --require-lab-safe` treats missing `redaction` or any non-`lab-safe` mode as a usage error before files are extracted.
- `artifacts intake --require-lab-safe` uses the same extraction-time gate as unpack, then reports whether the package was only `validated` (`--dry-run`) or `restored`; when `--write-json` or `--write-readme` is used on a restore, Luotsi writes `artifact-intake-summary.json` with schema `luotsi-artifact-intake.v1` or `artifact-intake.md` into the restored root and refreshes the artifact index.
- Older `artifact-intake-summary.json` files without a top-level schema remain readable by artifact indexes and replay capsules when the filename matches the persisted intake summary.
- Missing `luotsi-artifact-package.json` is invalid for supported packages and `artifacts info` / `artifacts verify` / `artifacts unpack` / `artifacts intake` fail with a usage error.
- Invalid manifest JSON or missing required fields must fail info/verify/unpack/intake validation early with a clear usage error.
- New manifest revisions should use a new `schema` value rather than changing the meaning of existing required fields in place.

## Support export

On builds after v0.2.0-rc.1, preview with `luotsi artifacts pack ./run --redact support --output support.zip --dry-run`. Review the counts, remove `--dry-run` and use a new file outside the source root. Keep the original for replay, strict checks and step-level diagnosis. Share the ZIP alone. Local command output can contain paths.

The ZIP contains a v1 manifest with run ID `support`, creation time and no suggested commands, plus `support-summary.json`. This compact UTF-8 JSON file contains only omission counts, numbers of recognized session summaries and failures, and optional approved media name and digest. Unreadable session metadata counts as other. Categories are filename hints. Original paths, logs, UI trees, timelines, credentials, reports and unknown files are discarded regardless of their contents. Review counts, ZIP name and timestamps for sensitive context.

To include one original PNG, JPG, JPEG, WebP, BMP, GIF, MP4, WebM, MOV, MKV or H264 file (64 MiB maximum), inspect all bytes including metadata, visible identifiers, every frame and audio. Compute its SHA-256 locally and pass `--approve-media-sha256 <hex>` on both commands. The first match becomes `approved.<extension>`. No format validation or scrubbing occurs.

`manifest.support_export.sender_declaration` mirrors the summary. Receivers verify `summary_sha256` against the compact serialized declaration and actual file, then the optional media digest and file set. Only trust `integrity=payload_hashes_verified` from your own current info, verify or intake command. Sender counts, consent and absence of private data cannot be independently established. Authenticate the whole ZIP using `--sha256` with a digest from a trusted separate channel. Legacy v1 readers can extract files but skip these extra checks. Ordinary v1 bundles still work. Support exports do not qualify for `--require-lab-safe`.
