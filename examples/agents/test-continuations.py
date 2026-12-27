"""Feed the same one-shot and streaming fixtures to both extractors."""
import json
from pathlib import Path
import subprocess
import sys

here = Path(__file__).parent
repo_root = here.parent.parent
schema_fixtures = repo_root / "Luotsi.Cli.Tests" / "Fixtures" / "schemas"
root = '/tmp/ää "quoted" path/代 $(echo nope)'
packet = dict(outcome="runnable", executable="luotsi", arguments=["replay", "packet", "--artifacts", root],
              reason="Build a local evidence packet.", side_effects=["Write summaries"], prerequisites=["Writable root"])
failed = dict(schema="luotsi-command.v1", ok=False, command="run", artifacts=dict(artifact_root=root),
              data=dict(recommended_next_action_command="ignored"), continuation=packet)
fixtures = [
    (json.dumps(failed), packet),
    (json.dumps(dict(failed, schema="luotsi-run-summary.v1")), None),
    (json.dumps(dict(type="session_error", continuation=packet)), packet),
    ('{"type":"session_started"}\n' + json.dumps(dict(type="session_ended", continuation=packet)), packet),
    ('{"schema":"luotsi-command.v1","data":{"recommended_next_action_command":"luotsi devices"}}', "luotsi devices"),
]
for outcome in ["terminal", "needs_input"]:
    stop = dict(outcome=outcome, reason="Stop here.", prerequisites=[], side_effects=[])
    fixtures.append((json.dumps(dict(failed, continuation=stop)), stop))
for invalid in [None, dict(packet, executable="sh"), dict(packet, arguments=["doctor", "--device", "<serial>"]),
                dict(packet, outcome="terminal"), dict(packet, arguments=["doctor", 1]), dict(packet, reason=None),
                dict(packet, reason="   "), dict(packet, arguments=["replay", "<"]), dict(packet, arguments=["replay", "a<b"]),
                dict(packet, arguments=["replay", "a>b"]), dict(packet, arguments=["replay", "{"]),
                dict(packet, arguments=["replay", "a\x00b"]), dict(packet, arguments=["replay", "packet\n"]),
                dict(packet, arguments=["replay", "   "]),
                dict(packet, arguments=["--help"]), dict(packet, side_effects="unknown")]:
    fixtures.append((json.dumps(dict(failed, continuation=invalid)), None))

# Compatibility cases: legacy v0.1.0 (no continuation) + policy_denied (needs_input) + additive fields + inspect command_result
legacy_v01 = json.loads((schema_fixtures / "command-legacy-v0.1.0.json").read_text(encoding="utf-8"))
fixtures.append((json.dumps(legacy_v01), "luotsi replay packet --artifacts artifacts/legacy-run"))

legacy_fallback_only = {
    "schema": "luotsi-command.v1",
    "ok": False,
    "command": "run",
    "artifacts": {"artifact_root": root, "poll_artifacts": "final"},
    "data": {"status": "failed"},
}
fixtures.append((json.dumps(legacy_fallback_only), f"luotsi replay packet --artifacts '{root}'"))

legacy_run_summary = json.loads((schema_fixtures / "run-summary-v1.json").read_text(encoding="utf-8"))
fixtures.append((json.dumps(legacy_run_summary), "luotsi replay packet --artifacts artifacts/20260601-120100-run --check"))

policy_denied = json.loads((schema_fixtures / "command-policy-denied-v1.json").read_text(encoding="utf-8"))
fixtures.append((json.dumps(policy_denied), policy_denied["continuation"]))

additive_envelope = json.loads((schema_fixtures / "command-additive-fields-v1.json").read_text(encoding="utf-8"))
fixtures.append((json.dumps(additive_envelope), additive_envelope["continuation"]))

inspect_lines = [
    json.loads(line)
    for line in (schema_fixtures / "inspect-events-v1.jsonl").read_text(encoding="utf-8").splitlines()
    if line.strip()
]
inspect_command_result = next(item for item in inspect_lines if item.get("type") == "command_result" and "continuation" in item)
fixtures.append((json.dumps(inspect_command_result), inspect_command_result["continuation"]))
inspect_stream = (schema_fixtures / "inspect-events-v1.jsonl").read_text(encoding="utf-8")
inspect_end = inspect_lines[-1]
fixtures.append((inspect_stream, inspect_end["continuation"]))

for runtime, extension in [(sys.executable, "py"), ("node", "mjs")]:
    for text, expected in fixtures:
        result = subprocess.run([runtime, here / f"extract-next-command.{extension}"], input=text,
                                encoding="utf-8", capture_output=True, check=False)
        if expected is None:
            assert result.returncode == 1 and not result.stdout, result
        else:
            assert result.returncode == 0, result
            actual = result.stdout.strip() if isinstance(expected, str) else json.loads(result.stdout)
            assert actual == expected, result
    print(f"{extension} passed {len(fixtures)} continuation fixtures")
