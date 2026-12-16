"""Run only on an isolated CI emulator. Publish a small allowlisted report."""
import hashlib
import json
import os
from pathlib import Path
import subprocess
import time

work = Path(os.environ["RUNNER_TEMP"])
cli = work / "candidate/luotsi"
serial = "emulator-5554"
adb = ["adb", "-s", serial]
fixture = Path(__file__).with_name("confirm.json").resolve()
report = {"api": 35, "image_revision": 2, "trials": [], "phase": "infrastructure"}


def require(condition, reason):
    if not condition:
        raise RuntimeError(reason)


def command(*args, timeout=30):
    return subprocess.run(args, capture_output=True, timeout=timeout, check=True).stdout.decode().strip()


def luotsi(*args, negative=False):
    result = subprocess.run([cli, *args], capture_output=True, timeout=75)
    envelope = json.loads(result.stdout)
    if result.returncode != int(negative) or envelope["ok"] != (not negative):
        error = envelope.get("error") or {}
        step = ((envelope.get("data") or {}).get("failed_step") or {}).get("name")
        raise RuntimeError(f"{args[0]} exited {result.returncode}, step={step}, category={error.get('category')}")
    return envelope


def run_trial(number, scenario, negative=False):
    trial = {"trial": number, "expected_failure": negative, "matched": False}
    report["trials"].append(trial)
    start = time.monotonic()
    try:
        result = luotsi("run", "--device", serial, "--file", scenario,
                        "--artifacts", work / f"trial-{number}", negative=negative)
        root = Path(result["artifacts"]["artifact_root"])
        events = [json.loads(line) for line in (root / "session-timeline.jsonl").read_text().splitlines()]
        passed = [event["action"] for event in events if event["type"] == "scenario_step_passed"]
        require("tapText" in passed, "Missing tap in timeline")
        if negative:
            failed = result["data"]["failed_step"]
            require(failed["name"] == "verify confirmation" and failed["action"] == "waitVisible"
                    and "IMPOSSIBLE" in result["error"]["message"], "Wrong failure in negative control")
        else:
            require(result["data"]["status"] == "passed" and "waitVisible" in passed, "Missing assertion")
            state = json.loads((root / "proof-screen-state.json").read_bytes())
            require(any(e.get("text") == "CONFIRMED" for e in state["elements"]), "Missing confirmed UI")
            image = (root / "proof-screenshot.png").read_bytes()
            require(image.startswith(b"\x89PNG\r\n\x1a\n") and len(image) > 100, "Missing PNG")
            trial.update(screen_text="CONFIRMED", screenshot_sha256=hashlib.sha256(image).hexdigest())
        trial.update(matched=True, passed_actions=passed)
        return root
    finally:
        trial["seconds"] = round(time.monotonic() - start, 2)
        print(trial, flush=True)


def check_offline(root, negative):
    packet = ["replay", "packet", "--artifacts", root]
    luotsi(*packet)
    data = luotsi(*packet, "--check")["data"]
    require(data["status"] == "valid" and data["execution_evidence"] == "observed"
            and data["failure_count"] == int(negative), "Unexpected packet verdict")
    if negative:
        failure = data["primary_failure"]
        require(failure["step"] == "verify confirmation" and failure["action"] == "waitVisible",
                "Offline replay lost the failed assertion")
        report["failed_step"] = failure["step"]
    luotsi("replay", "open", "--artifacts", root, "--dry-run")


def main():
    report["cli"] = command(cli, "--version")
    require(report["cli"].endswith("+" + os.environ["GITHUB_SHA"]), "Unexpected source revision")
    negative = work / "wrong.json"
    scenario = json.loads(fixture.read_text())
    scenario["steps"][3].update(text="IMPOSSIBLE", timeoutSec=2)
    negative.write_text(json.dumps(scenario))
    for path in (fixture, negative):
        luotsi("scenario-validate", "--file", path)

    emulator = work / "emulator/emulator"
    report["emulator"] = command(emulator, "-version").splitlines()[0]
    command("adb", "start-server")
    require(serial not in command("adb", "devices"), "Emulator port occupied")
    start = time.monotonic()
    with (work / "emulator.log").open("w") as log:
        process = subprocess.Popen([emulator, "@proof", "-port", "5554", "-no-window", "-no-audio",
                                    "-no-snapshot", "-wipe-data", "-gpu", "swiftshader", "-accel", "on",
                                    "-no-boot-anim", "-no-metrics"], stdout=log, stderr=log)
    roots = []
    try:
        while time.monotonic() - start < 180:
            require(process.poll() is None, "Emulator exited during boot")
            try:
                boot = subprocess.run([*adb, "shell", "getprop", "sys.boot_completed"], capture_output=True, timeout=10)
            except subprocess.TimeoutExpired:
                continue
            if boot.stdout.strip() == b"1":
                break
            time.sleep(2)
        else:
            raise TimeoutError("Emulator boot timed out")
        report["boot_seconds"] = round(time.monotonic() - start, 2)
        command(*adb, "shell", "wm", "dismiss-keyguard")
        command(*adb, "install", work / "proof.apk")
        ready = luotsi("preflight", "--device", serial)["data"]
        require(ready["serial"] == command(*adb, "shell", "getprop", "ro.serialno") and str(ready["sdk"]) == "35", "Preflight mismatch")
        report["phase"] = "scenario"
        for number in range(1, 11):
            roots.append((run_trial(number, fixture), False))
        roots.append((run_trial("negative", negative, True), True))
    finally:
        if process.poll() is None:
            try:
                subprocess.run([*adb, "emu", "kill"], capture_output=True, timeout=10)
                process.wait(timeout=20)
            except subprocess.TimeoutExpired:
                process.kill()
                process.wait(timeout=10)

    report["phase"] = "offline replay"
    for _ in range(10):
        if serial not in command("adb", "devices"):
            break
        time.sleep(1)
    else:
        raise RuntimeError("Emulator is still connected")
    for root, expected_failure in roots:
        check_offline(root, expected_failure)
    report["phase"] = "passed"


if __name__ == "__main__":
    started = time.monotonic()
    try:
        main()
    finally:
        report["seconds"] = round(time.monotonic() - started, 2)
        Path("emulator-proof.json").write_text(json.dumps(report, indent=2))
        print(f"Emulator proof phase: {report['phase']}, {report['seconds']} seconds")
