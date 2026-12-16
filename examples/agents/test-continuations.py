"""Feed the same one-shot and streaming fixtures to both extractors."""
import json
from pathlib import Path
import subprocess
import sys

here = Path(__file__).parent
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
                dict(packet, arguments=["--help"]), dict(packet, side_effects="unknown")]:
    fixtures.append((json.dumps(dict(failed, continuation=invalid)), None))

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
