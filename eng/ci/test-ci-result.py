"""Exercise the actual CI result shell step locally. Requires yq v4, bash and jq."""
import json
import os
from pathlib import Path
import subprocess
import unittest


class AggregateTest(unittest.TestCase):
    def setUp(self):
        workflow = Path(__file__).resolve().parents[2] / ".github/workflows/ci.yml"
        jobs = json.loads(subprocess.check_output(["yq", "-o=json", ".jobs", workflow]))
        gate = jobs.pop("ci-result")
        self.assertEqual(gate["name"], "CI result")
        self.assertEqual(gate["if"], "always()")
        self.assertCountEqual(gate["needs"], jobs.keys())
        step, = gate["steps"]
        self.assertEqual(step["env"]["JOBS"], "${{ toJSON(needs) }}")
        self.script = step["run"]
        self.passing = {name: {"result": "success"} for name in jobs}

    def check_gate(self, jobs, expected):
        result = subprocess.run(
            ["bash", "-eo", "pipefail", "-c", self.script],
            env={**os.environ, "JOBS": json.dumps(jobs)},
            capture_output=True, text=True, timeout=10,
        )
        self.assertEqual(result.returncode, expected, result.stdout + result.stderr)

    def test_all_success(self):
        self.check_gate(self.passing, 0)

    def test_incomplete_or_unsuccessful(self):
        self.check_gate({}, 1)
        self.check_gate({**self.passing, "unexpected": {"result": "success"}}, 1)
        for name in self.passing:
            with self.subTest(missing=name):
                self.check_gate({k: v for k, v in self.passing.items() if k != name}, 1)
            for status in ("failure", "cancelled", "skipped"):
                with self.subTest(job=name, status=status):
                    self.check_gate({**self.passing, name: {"result": status}}, 1)


if __name__ == "__main__":
    unittest.main()
