"""Check an extracted Luotsi download in a fresh directory, without ADB or an installed CLI."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import platform
import subprocess
import tarfile
import tempfile
import zipfile


def require(condition, message):
    if not condition:
        print(message, flush=True)
        raise SystemExit(1)


def check_host(rid):
    system = {"Linux": "linux", "Darwin": "osx", "Windows": "win"}.get(platform.system())
    machine = platform.machine().lower()
    arch = {"amd64": "x64", "x86_64": "x64", "arm64": "arm64", "aarch64": "arm64"}.get(machine)
    if system == "osx" and arch == "x64":
        arm = subprocess.run(["sysctl", "-n", "hw.optional.arm64"], capture_output=True, text=True)
        require(arm.stdout.strip() != "1", "Translated execution on Apple Silicon cannot verify Intel support.")
    require(f"{system}-{arch}" == rid, f"Native {rid} runner unavailable on {system}-{arch}.")
    return arch


def smoke(archive, rid, revision, root, install):
    arch = check_host(rid)
    with archive.open("rb") as stream:
        digest = hashlib.file_digest(stream, "sha256").hexdigest()
    print(f"Host {rid} | archive SHA-256 {digest}", flush=True)
    package = root / "package"
    if archive.suffix == ".zip":
        with zipfile.ZipFile(archive) as bundle:
            bundle.extractall(package)
    else:
        with tarfile.open(archive, "r:gz") as bundle:
            bundle.extractall(package, filter="data")

    cli = package / ("luotsi.exe" if os.name == "nt" else "luotsi")
    require(cli.is_file() and not cli.is_symlink() and cli.resolve().parent == package,
            "Missing or redirected CLI in archive.")
    require(os.access(cli, os.X_OK), "Archived CLI lacks execute permission.")
    work = root / "work"
    work.mkdir()

    version = verify_cli(cli, work, None, arch, revision)
    if install:
        from installer import exercise
        exercise(root, archive.resolve(), rid, version.removeprefix("luotsi "),
                 lambda shim, home, env: verify_cli(shim, home, env, arch, revision))


def verify_cli(cli, work, env, arch, revision):
    def run(*args):
        result = subprocess.run([str(cli), *args], cwd=work, env=env, capture_output=True, timeout=60)
        require(result.returncode == 0, f"Archived CLI failed {args[0]} with exit {result.returncode}.")
        return result.stdout + result.stderr if args == ("--help",) else result.stdout

    version = run("--version").decode().strip()
    require(version.startswith("luotsi ") and version.endswith("+" + revision), "Unexpected version or revision.")
    require(b"luotsi <command>" in run("--help"), "Help missing CLI usage.")

    evidence = work / "fixture"
    evidence.mkdir()
    (evidence / "session-replay.json").write_text(json.dumps({
        "schema": "luotsi-session-replay.v1", "sessionKind": "run", "sessionId": "archive-check",
        "startedAt": "2026-01-01T10:00:00Z", "endedAt": "2026-01-01T10:01:00Z",
        "reason": "completed", "exitCode": 0, "eventCount": 1,
        "timelineFileName": "session-timeline.jsonl", "eventTypes": ["scenario_step_passed"]
    }), encoding="utf-8")
    (evidence / "session-timeline.jsonl").write_text(
        '{"type":"scenario_step_passed","action":"tap","status":"passed"}\n', encoding="utf-8")
    packet = ["replay", "packet", "--artifacts", "fixture"]
    require(json.loads(run(*packet))["ok"] is True, "Could not create replay packet.")
    result = json.loads(run(*packet, "--check"))
    data = result["data"]
    provenance = result["provenance"]
    require(result["ok"] is True and data["status"] == "valid" and data["session_count"] == 1
            and data["failure_count"] == 0, "Synthetic replay did not round-trip.")
    require(provenance["architecture"] == arch and "luotsi " + provenance["version"] == version,
            "Architecture or version changed during replay.")
    print(f"Passed help, source revision {revision}, process architecture {arch} and offline replay.")
    return version


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("archive", type=Path)
    parser.add_argument("rid")
    parser.add_argument("revision")
    parser.add_argument("--install", action="store_true")
    args = parser.parse_args()
    with tempfile.TemporaryDirectory(dir=os.environ.get("RUNNER_TEMP")) as directory:
        root = Path(directory).resolve()
        require(not root.is_relative_to(Path.cwd()), "Smoke test must run outside the checkout.")
        smoke(args.archive, args.rid, args.revision, root, args.install)
