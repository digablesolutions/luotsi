"""Install real archives with deterministic release responses in isolated homes."""
import hashlib
import json
import os
from pathlib import Path
import shutil
import subprocess
import time

HERE = Path(__file__).resolve().parent
SCRIPTS = HERE.parents[2] / "scripts"
WINDOWS = os.name == "nt"
STABLE = "0.1.0+eeb37c85a3b5277cbb241ae32425356b9b1092ba"
HASHES = {
    "linux-x64": "995d16c9afb2c4955ccbfc1a809e28151e980286ff2b813bfcd23b649a0dc7c6",
    "win-x64": "2b8db19f3f268f77ee5bcbca2d4eb543a0651c128f187e6c999cea5763f80ffb",
    "osx-x64": "180e90f847ade371fa40ce1101ca6891f2f22cdbdeecf6fa890cfb874bb9984e",
    "osx-arm64": "a6198ab3dbb4ac1f09633b111bc410f0cee89c23ba0a3a90cfbd87e2c30ccf2d",
}


def digest(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def check(ok, reason):
    if not ok:
        raise SystemExit(reason)


def exercise(root, candidate, rid, version, replay):
    suffix = "zip" if WINDOWS else "tar.gz"
    stable = root / f"luotsi-cli-0.1.0-{rid}.{suffix}"
    url = "https://github.com/digablesolutions/luotsi/releases/download/v0.1.0/" + stable.name
    subprocess.run(["curl.exe" if WINDOWS else "curl", "-fsSL", "--retry", "3", url, "-o", stable],
                   check=True, timeout=180)
    check(digest(stable) == HASHES[rid], "Unexpected v0.1.0 digest")
    tag = "v" + version.split("+")[0]
    sha = digest(candidate)
    if candidate.name != f"luotsi-cli-{rid}.{suffix}":
        check(candidate.name == f"luotsi-cli-{tag[1:]}-{rid}.{suffix}", "Wrong release asset name")
        sidecar = Path(str(candidate) + ".sha256").read_text(encoding="ascii").split()
        check(sidecar == [sha, candidate.name], "Wrong release checksum")
    sums = root / "SHA256SUMS"
    helper = Path("Luotsi.ViewServer.Android/app/build/outputs/apk/release/app-release.apk")
    binary = "luotsi.exe" if WINDOWS else "luotsi"
    reference = {file: digest(root / "package" / file) for file in (binary, helper)}

    def install(home, release, fault="", skip=True, old=False):
        asset = f"luotsi-cli-{release[1:]}-{rid}.{suffix}"
        sums.write_text(f"{HASHES[rid] if old else sha}  {asset}\n", encoding="ascii")
        env = dict(os.environ, HOME=str(home), USERPROFILE=str(home), LOCALAPPDATA=str(home),
                   TEST_TAG=release, TEST_ASSET=asset, TEST_ARCHIVE=str(stable if old else candidate),
                   TEST_SUMS=str(sums), TEST_FAULT=fault)
        env.pop("LUOTSI_INSTALL_ROOT", None)
        if WINDOWS:
            cmd = ["pwsh", "-NoProfile", "-File", HERE / "transport.ps1", SCRIPTS / "install.ps1"]
            if skip:
                cmd.append("-SkipFfmpeg")
        else:
            env["TEST_CURL"] = shutil.which("curl")
            env["PATH"] = str(HERE) + os.pathsep + env["PATH"]
            cmd = ["sh", SCRIPTS / "install.sh", "--version", release, "--skip-path-update"]
            if skip:
                cmd.append("--skip-ffmpeg")
        result = subprocess.run(cmd, env=env, cwd=home, capture_output=True, timeout=240)
        if fault:
            message = b"SHA-256 mismatch" if fault == "corrupt" else b"simulated interruption"
            check(result.returncode != 0 and message in result.stderr, f"Wrong rejection for {fault}")
        else:
            check(result.returncode == 0, f"Installation failed for {release}")
        return env

    for upgrade in (False, True):
        home = root / ("upgrade home" if upgrade else "clean home")
        home.mkdir()
        target = home / ("Luotsi" if WINDOWS else ".local/share/luotsi")
        shim = target / "bin" / ("luotsi.cmd" if WINDOWS else "luotsi")

        def verify(env, expected, requested):
            runtime = dict(env, PATH=str(shim.parent) + os.pathsep + os.environ["PATH"])
            found = shutil.which("luotsi", path=runtime["PATH"])
            check(found and Path(found).samefile(shim), "Wrong command on PATH")
            output = subprocess.run([shim, "version"], env=runtime, cwd=home, capture_output=True, timeout=60)
            check(output.returncode == 0, "Installed version command failed")
            report = json.loads(output.stdout)
            data = report["data"]
            check(report["ok"] and data["runtime_version"] == expected and data["installed_tag"] == requested
                  and Path(data["command_path"]) == shim and data["helper_apk_present"]
                  and Path(data["helper_apk_path"]) == target / "current" / helper, "Wrong installed version or helper")
            return runtime, data

        if upgrade:
            env = install(home, "v0.1.0", old=True)
            verify(env, STABLE, "v0.1.0")
            saved = [target / "install.json", shim, target / "current" / binary, target / "current" / helper]
            for name in (".config/luotsi/config.json", "evidence/session-timeline.jsonl"):
                path = home / name
                path.parent.mkdir(parents=True, exist_ok=True)
                path.write_text("{}\n", encoding="ascii")
                saved.append(path)
            before = list(map(digest, saved))
            for fault in ("interrupted", "corrupt"):
                install(home, tag, fault)
                check(list(map(digest, saved)) == before, f"{fault} changed prior files")
                verify(env, STABLE, "v0.1.0")
                print(f"{rid} | {fault} download rejected, v0.1.0 still usable", flush=True)

        env = install(home, tag, skip=not upgrade)
        if not upgrade:
            start = time.monotonic()
            demo = subprocess.run([shim, "replay", "demo"], cwd=home, env=env, capture_output=True, timeout=30)
            elapsed = time.monotonic() - start
            check(demo.returncode == 0, f"Offline demo failed with exit {demo.returncode}")
            packet = json.loads(demo.stdout)
            example = Path(packet["artifacts"]["artifact_root"])
            check(packet["ok"] and packet["data"]["failed_action"] == "screen-state"
                  and (example / "index.html").is_file() and (example / "screen-state-fallback.png").is_file(),
                  "Missing demo evidence")
            reopen = subprocess.run([shim, "replay", "open", "--dry-run", "--artifacts", example],
                                    cwd=home, env=env, capture_output=True, timeout=30)
            check(reopen.returncode == 0 and json.loads(reopen.stdout)["data"]["session_count"] == 2,
                  f"Demo reopen failed to show both sessions (exit {reopen.returncode})")
            print(f"{rid} | first installed replay demo {elapsed:.2f}s | offline reopen passed", flush=True)
        runtime, data = verify(env, version, tag)
        for file, expected in reference.items():
            check(digest(target / "current" / file) == expected, "Installed bytes differ from package")
        extras = ("unsupported" if rid.startswith("osx") else "installed") if upgrade else "skipped"
        check(data["view_extras"] == extras and data["ffmpeg_staged"] == (extras == "installed"),
              "Unexpected FFmpeg staging result")
        if extras == "installed":
            libs = (["avcodec-63.dll", "avutil-61.dll", "swscale-10.dll"] if WINDOWS else
                    ["libavcodec.so.63", "libavutil.so.61", "libswscale.so.10"])
            for name in libs:
                check((target / "current/ffmpeg/bin" / name).stat().st_size > 0, "Empty FFmpeg library")
        if upgrade:
            check(list(map(digest, saved[-2:])) == before[-2:], "Upgrade changed configuration or evidence")
        replay(shim, home, runtime)
        mode = "upgrade from v0.1.0" if upgrade else "clean install"
        print(f"{rid} | {mode} | luotsi version, CLI and APK hashes, replay packet --check passed | FFmpeg {extras}",
              flush=True)
