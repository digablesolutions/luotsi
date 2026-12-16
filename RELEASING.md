# Releasing

Luotsi releases are tag-driven and intentionally boring.

## Version Tags

Use semantic version tags:

- Stable: `v1.2.3`
- Pre-release: `v1.2.3-rc.1`

The release workflow rejects tags outside that shape.

## Release Flow

1. Make sure `main` is green. The required branch protection check should be
   `CI result`.
2. Before tagging a public release, work through the release-day checklist in
   [docs/distribution-playbook.md](docs/distribution-playbook.md).
   Minimum release-prep steps:

   - Confirm repo description, homepage, and topics are current.
   - Upload the repository social preview manually in GitHub settings if it is
     still missing. Current candidate asset:
     `website/public/images/buggy-commands.png`.
   - Confirm the docs hub, AI agent workflows page, installation page, and
     replay page match the release.
   - Prepare a handwritten release intro by copying
     `.github/release-notes/stable.template.md` to
     `.github/release-notes/stable.md`, copying
     `.github/release-notes/prerelease.template.md` to
     `.github/release-notes/prerelease.md`, or creating
     `.github/release-notes/<tag>.md` directly.

3. Create and push a signed or annotated tag:

   ```powershell
   git tag -a v1.2.3 -m "Luotsi v1.2.3"
   git push origin v1.2.3
   ```

4. GitHub Actions runs `.github/workflows/release.yml`.
5. The workflow verifies that the tag commit is reachable from the repository's
   default branch, validates the source with locked package restore, publishes
   all supported runtime archives, writes SHA-256 checksums, creates artifact
   attestations, and creates a GitHub Release.

## Handwritten Release Intro

The release workflow prepends optional checked-in text above GitHub-generated
release notes.

The workflow only consumes non-template files. Use one of these active intro
files:

- `.github/release-notes/stable.md` for normal public releases.
- `.github/release-notes/prerelease.md` for prereleases such as `-rc` tags.
- `.github/release-notes/<tag>.md` for tag-specific messaging that should only
  apply to one release.

The tag-specific file wins over the stable or prerelease default.

Copy from one of these templates under `.github/release-notes/` and keep the
intro short:

- `.github/release-notes/stable.template.md`
- `.github/release-notes/prerelease.template.md`

The point is to add the top-level framing that generated release notes cannot
infer:

1. What changed for agent builders.
2. What changed for real-device engineers or CI users.
3. Which docs page to open first.

## Produced Assets

Each release publishes:

- `luotsi-cli-<version>-win-x64.zip`
- `luotsi-cli-<version>-linux-x64.tar.gz`
- `luotsi-cli-<version>-osx-x64.tar.gz`
- `luotsi-cli-<version>-osx-arm64.tar.gz`
- `luotsi-install.ps1`
- `luotsi-install.sh`
- `SHA256SUMS`

Each runtime archive contains the self-contained `luotsi` executable
(`luotsi.exe` on Windows) plus any companion files emitted by `dotnet publish`.
The installer scripts are published alongside the archives so the documented
quick-install flows can consume release-backed assets instead of source-tree
build outputs.

Release validation diagnostics and MSBuild binlogs are kept as workflow
artifacts for debugging failed releases.

## Manual Re-run

If a GitHub Release was not created because of an infrastructure failure, use
the `Release` workflow's manual dispatch with the existing tag. Manual reruns
are only for retrying the same tagged release assets. Do not rebuild from an
untagged branch for a production release.

## Dependency Locking

Package locks are part of the release contract. Update them intentionally with:

```powershell
dotnet restore Luotsi.sln --use-lock-file
```

CI and release restore in locked mode, so stale lock files fail the build.

## Bad Release

Do not rewrite or move published tags. Mark the bad GitHub Release as
pre-release or delete the release entry if no one should consume it, then issue
a new patch version.

## Required checks on main

Require `CI result` alongside `Validate solution`. The aggregate waits for Windows and Linux tests, website validation, the Android helper build, packaging, native archive launches and the Android emulator proof. A missing, skipped, cancelled or failed dependency must block it. Dedicated phones run separately and do not gate merges.

When changing jobs, update both `ci-result.needs` and the expected keys in its shell step. Run `python3 eng/ci/test-ci-result.py` from the repository root with yq v4, Bash and jq installed. It exercises the workflow command with one successful set and controlled negative cases. Run it only on trusted checkouts because it executes workflow code.

1. Confirm the exact check name on an [ordinary PR](https://github.com/digablesolutions/luotsi/pull/292) and a [Dependabot PR](https://github.com/digablesolutions/luotsi/actions/runs/49540024599/job/152530521031). In [the first attempt on #291](https://github.com/digablesolutions/luotsi/actions/runs/49745763981/attempts/1), [Windows passed](https://github.com/digablesolutions/luotsi/actions/runs/49745763981/job/153244995729), [Linux packaging failed](https://github.com/digablesolutions/luotsi/actions/runs/49745763981/job/153246397477) and [the aggregate failed](https://github.com/digablesolutions/luotsi/actions/runs/49745763981/job/153247334214).
2. Before rollout, record the current protection with `gh api repos/digablesolutions/luotsi/branches/main/protection` and check for additional rules with `gh api repos/digablesolutions/luotsi/rules/branches/main`. If rulesets apply, also record their bypass settings. In the branch protection editor, a maintainer adds only `CI result` from GitHub Actions to the required checks. Keep strict updates, existing checks, reviews and bypass settings unchanged.
3. Repeat both queries and compare with the baseline. Verify an ordinary PR reports the required aggregate. If GitHub cannot report the context, roll back only the new entry, verify the baseline again and repair the trigger before retrying.

## Installer verification

The native archive jobs in CI and Release run both installer implementations on their target hosts. To reproduce a job with Python 3.13 or newer, run the following from the matching checkout on the target OS. For a versioned archive, keep its published `.sha256` file beside it.

```sh
python3 eng/ci/smoke-archive.py candidate/luotsi-cli-linux-x64.tar.gz linux-x64 "$(git rev-parse HEAD)" --install
```

The check downloads the pinned v0.1.0 archive, verifies its digest and serves local release metadata and bytes to the installer. It runs a clean install with extras skipped and an upgrade with default extras. It invokes the installed shim, compares CLI and helper hashes, checks FFmpeg files where supported, and runs an offline replay. Both a partial transfer and a checksum mismatch must leave the previous version usable. Temporary homes and test files are discarded. The `native-smoke-<rid>` artifacts retain the results without raw installer logs or home paths.

Before promoting a prerelease, repeat the check on all four hosts with the downloaded prerelease archives and checksum sidecars. Record the run links and any unavailable hosts in the release notes. The local transport exercises the candidate before publication. It cannot verify the public release URLs or shell profile updates.

After publishing, repeat the native checks from the default branch against the public downloads. Download SHA256SUMS and verify its attestation against the expected tag and commit first. For example, from the checkout with the published tag fetched, run

```bash
set -euo pipefail
tag=v0.2.0-rc.1
gh release download "$tag" --pattern SHA256SUMS
gh attestation verify SHA256SUMS --repo digablesolutions/luotsi \
  --source-ref "refs/tags/$tag" --source-digest "$(git rev-parse "$tag^{commit}")" \
  --signer-workflow digablesolutions/luotsi/.github/workflows/release.yml
gh workflow run native-archives.yml --ref main -f source-ref="$tag" \
  -f manifest-sha256="$(sha256sum SHA256SUMS | cut -d' ' -f1)"
```

The manual run checks out the tag, compares the downloaded installer to the tagged script, checks both downloads against SHA256SUMS and runs the installer tests with the downloaded files. Record all four job links and compare the reported archive digests to the Release run. Verify attestations separately before promotion. This workflow requires a tag containing the installer test harness.
