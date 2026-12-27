#!/usr/bin/env python3
"""Validate Luotsi Draft 2020-12 JSON Schemas, compatibility fixtures, and reference clients.

Works with zero external pip dependencies (pure Python stdlib Draft 2020-12 subset)
and additionally runs `jsonschema.Draft202012Validator` if installed.
"""

from __future__ import annotations

import copy
from datetime import datetime
import json
import math
from pathlib import Path
import re
import subprocess
import sys
from typing import Any

EXPECTED_DRAFT_2020_12 = "https://json-schema.org/draft/2020-12/schema"
EXPECTED_ID_PREFIX = "https://digablesolutions.github.io/luotsi/schemas/"

PUBLISHED_SCHEMAS = [
    "luotsi-command.v1.schema.json",
    "luotsi-continuation.v1.schema.json",
    "luotsi-inspect-event.v1.schema.json",
    "luotsi-view-event.v1.schema.json",
    "luotsi-run-summary.v1.schema.json",
    "luotsi-run-summary-envelope.v1.schema.json",
    "luotsi-run-summary-check.v1.schema.json",
    "luotsi-artifact-package.v1.schema.json",
    "luotsi-command-discovery.v1.schema.json",
]

RFC3339_DATETIME_RE = re.compile(
    r"^\d{4}-\d{2}-\d{2}[Tt ]\d{2}:\d{2}:\d{2}(?:\.\d+)?(?:[Zz]|[+-]\d{2}:\d{2})$"
)


def is_valid_rfc3339_datetime(value: str) -> bool:
    if not RFC3339_DATETIME_RE.match(value):
        return False
    # Truncate fractional seconds to 6 digits for older Python fromisoformat compatibility.
    normalized = re.sub(r"(\.\d{6})\d+", r"\1", value)
    if normalized.endswith(("Z", "z")):
        normalized = normalized[:-1] + "+00:00"
    try:
        datetime.fromisoformat(normalized)
        return True
    except ValueError:
        return False


def json_type_matches(instance: Any, expected_type: str) -> bool:
    if expected_type == "null":
        return instance is None
    if expected_type == "boolean":
        return isinstance(instance, bool)
    if expected_type == "integer":
        if isinstance(instance, bool):
            return False
        if isinstance(instance, int):
            return True
        return isinstance(instance, float) and math.isfinite(instance) and instance.is_integer()
    if expected_type == "number":
        return isinstance(instance, (int, float)) and not isinstance(instance, bool)
    if expected_type == "string":
        return isinstance(instance, str)
    if expected_type == "array":
        return isinstance(instance, list)
    if expected_type == "object":
        return isinstance(instance, dict)
    raise ValueError(f"Unsupported JSON Schema type '{expected_type}'")


def json_values_equal(left: Any, right: Any) -> bool:
    if isinstance(left, bool) != isinstance(right, bool):
        return False
    if isinstance(left, (int, float)) and isinstance(right, (int, float)):
        return left == right
    if type(left) is not type(right):
        return False
    if isinstance(left, list):
        return len(left) == len(right) and all(json_values_equal(a, b) for a, b in zip(left, right))
    if isinstance(left, dict):
        return left.keys() == right.keys() and all(json_values_equal(left[k], right[k]) for k in left)
    return left == right


def resolve_json_pointer(root: dict[str, Any], pointer: str) -> dict[str, Any]:
    if not pointer or pointer == "#":
        return root
    if not pointer.startswith("#/"):
        raise ValueError(f"Unsupported JSON pointer '{pointer}'")
    current: Any = root
    for raw_part in pointer[2:].split("/"):
        part = raw_part.replace("~1", "/").replace("~0", "~")
        if not isinstance(current, dict) or part not in current:
            raise ValueError(f"Unresolvable JSON pointer '{pointer}'")
        current = current[part]
    if not isinstance(current, dict):
        raise ValueError(f"JSON pointer '{pointer}' did not resolve to a schema object")
    return current


class StdlibDraft202012Validator:
    """Zero-dependency Draft 2020-12 validator covering Luotsi's schema vocabulary."""

    def __init__(self, schemas_by_name: dict[str, dict[str, Any]]) -> None:
        self.schemas_by_name = schemas_by_name
        self.schemas_by_id = {
            schema["$id"]: (name, schema)
            for name, schema in schemas_by_name.items()
            if isinstance(schema.get("$id"), str)
        }

    def validate(self, instance: Any, schema_name: str, *, schema_override: dict[str, Any] | None = None) -> list[str]:
        root_schema = schema_override if schema_override is not None else self.schemas_by_name[schema_name]
        return self._validate_node(instance, root_schema, root_schema, schema_name, "$")

    def _resolve_ref(
        self, ref: str, current_root: dict[str, Any], current_name: str
    ) -> tuple[dict[str, Any], dict[str, Any], str]:
        if ref.startswith("#"):
            return resolve_json_pointer(current_root, ref), current_root, current_name

        file_part, _, fragment = ref.partition("#")
        if file_part in self.schemas_by_name:
            target_name = file_part
            target_root = self.schemas_by_name[target_name]
        elif file_part in self.schemas_by_id:
            target_name, target_root = self.schemas_by_id[file_part]
        else:
            raise ValueError(f"Unresolvable $ref '{ref}' from '{current_name}'")

        target_schema = resolve_json_pointer(target_root, f"#{fragment}" if fragment else "#")
        return target_schema, target_root, target_name

    def _validate_node(
        self,
        instance: Any,
        schema: dict[str, Any] | bool,
        root_schema: dict[str, Any],
        schema_name: str,
        path: str,
    ) -> list[str]:
        if isinstance(schema, bool):
            return [] if schema else [f"{path}: schema is false"]

        errors: list[str] = []

        if "$ref" in schema:
            target, next_root, next_name = self._resolve_ref(schema["$ref"], root_schema, schema_name)
            errors.extend(self._validate_node(instance, target, next_root, next_name, path))

        if "const" in schema:
            expected = schema["const"]
            if not json_values_equal(instance, expected):
                errors.append(f"{path}: expected const {expected!r}, got {instance!r}")

        if "enum" in schema:
            allowed = schema["enum"]
            if not any(json_values_equal(instance, item) for item in allowed):
                errors.append(f"{path}: value {instance!r} not in enum {allowed!r}")

        if "type" in schema:
            allowed_types = schema["type"] if isinstance(schema["type"], list) else [schema["type"]]
            if not any(json_type_matches(instance, t) for t in allowed_types):
                errors.append(f"{path}: expected type {allowed_types}, got {type(instance).__name__}")
                return errors

        if isinstance(instance, str):
            if "minLength" in schema and len(instance) < schema["minLength"]:
                errors.append(f"{path}: string length {len(instance)} < minLength {schema['minLength']}")
            if "pattern" in schema and re.search(schema["pattern"], instance) is None:
                errors.append(f"{path}: string {instance!r} does not match pattern {schema['pattern']!r}")
            if schema.get("format") == "date-time" and not is_valid_rfc3339_datetime(instance):
                errors.append(f"{path}: string {instance!r} is not a valid RFC 3339 date-time")

        if isinstance(instance, (int, float)) and not isinstance(instance, bool):
            if "minimum" in schema and instance < schema["minimum"]:
                errors.append(f"{path}: number {instance} < minimum {schema['minimum']}")

        if isinstance(instance, dict):
            for req in schema.get("required", []):
                if req not in instance:
                    errors.append(f"{path}: missing required property '{req}'")

            properties = schema.get("properties", {})
            for prop_name, prop_value in instance.items():
                if prop_name in properties:
                    errors.extend(
                        self._validate_node(
                            prop_value, properties[prop_name], root_schema, schema_name, f"{path}.{prop_name}"
                        )
                    )
                elif "additionalProperties" in schema:
                    add_prop = schema["additionalProperties"]
                    if add_prop is False:
                        errors.append(f"{path}: additional property '{prop_name}' is disallowed")
                    elif isinstance(add_prop, dict):
                        errors.extend(
                            self._validate_node(
                                prop_value, add_prop, root_schema, schema_name, f"{path}.{prop_name}"
                            )
                        )

        if isinstance(instance, list):
            if "minItems" in schema and len(instance) < schema["minItems"]:
                errors.append(f"{path}: array length {len(instance)} < minItems {schema['minItems']}")

            prefix_items = schema.get("prefixItems", [])
            for idx, prefix_schema in enumerate(prefix_items):
                if idx < len(instance):
                    errors.extend(
                        self._validate_node(instance[idx], prefix_schema, root_schema, schema_name, f"{path}[{idx}]")
                    )

            items_schema = schema.get("items")
            if items_schema is not None:
                start_idx = len(prefix_items) if prefix_items else 0
                for idx in range(start_idx, len(instance)):
                    errors.extend(
                        self._validate_node(instance[idx], items_schema, root_schema, schema_name, f"{path}[{idx}]")
                    )

        if "allOf" in schema:
            for sub in schema["allOf"]:
                errors.extend(self._validate_node(instance, sub, root_schema, schema_name, path))

        if "anyOf" in schema:
            if not any(
                not self._validate_node(instance, sub, root_schema, schema_name, path)
                for sub in schema["anyOf"]
            ):
                errors.append(f"{path}: did not match anyOf")

        if "oneOf" in schema:
            matches = sum(
                1
                for sub in schema["oneOf"]
                if not self._validate_node(instance, sub, root_schema, schema_name, path)
            )
            if matches != 1:
                errors.append(f"{path}: expected exactly 1 oneOf match, got {matches}")

        if "not" in schema:
            if not self._validate_node(instance, schema["not"], root_schema, schema_name, path):
                errors.append(f"{path}: matched disallowed 'not' schema")

        if "if" in schema:
            if not self._validate_node(instance, schema["if"], root_schema, schema_name, path):
                if "then" in schema:
                    errors.extend(self._validate_node(instance, schema["then"], root_schema, schema_name, path))
            elif "else" in schema:
                errors.extend(self._validate_node(instance, schema["else"], root_schema, schema_name, path))

        return errors


def build_optional_jsonschema_validators(schemas_by_name: dict[str, dict[str, Any]]) -> dict[str, Any] | None:
    try:
        import jsonschema  # type: ignore
    except ImportError:
        return None

    format_checker = jsonschema.FormatChecker()

    @format_checker.checks("date-time", ValueError)
    def _check_rfc3339_datetime(value: object) -> bool:
        if not isinstance(value, str):
            return True
        if not is_valid_rfc3339_datetime(value):
            raise ValueError(f"Invalid RFC 3339 date-time: {value!r}")
        return True

    validators: dict[str, Any] = {}
    try:
        from referencing import Registry, Resource  # type: ignore

        registry = Registry()
        for name, schema in schemas_by_name.items():
            resource = Resource.from_contents(schema)
            registry = registry.with_resource(schema["$id"], resource)
            registry = registry.with_resource(name, resource)

        for name, schema in schemas_by_name.items():
            jsonschema.Draft202012Validator.check_schema(schema)
            validators[name] = jsonschema.Draft202012Validator(
                schema, registry=registry, format_checker=format_checker
            )
        return validators
    except ImportError:
        store: dict[str, dict[str, Any]] = {}
        for name, schema in schemas_by_name.items():
            store[schema["$id"]] = schema
            store[name] = schema
        for name, schema in schemas_by_name.items():
            jsonschema.Draft202012Validator.check_schema(schema)
            resolver = jsonschema.RefResolver(base_uri=schema["$id"], referrer=schema, store=store)
            validators[name] = jsonschema.Draft202012Validator(
                schema, resolver=resolver, format_checker=format_checker
            )
        return validators


def load_json(path: Path) -> Any:
    return json.loads(path.read_text(encoding="utf-8"))


def load_jsonl(path: Path) -> list[Any]:
    return [
        json.loads(line)
        for line in path.read_text(encoding="utf-8").splitlines()
        if line.strip()
    ]


def main() -> int:
    here = Path(__file__).resolve().parent
    repo_root = here.parent.parent
    schemas_dir = repo_root / "docs" / "schemas"
    fixtures_dir = repo_root / "Luotsi.Cli.Tests" / "Fixtures"
    schema_fixtures = fixtures_dir / "schemas"
    invalid_fixtures = schema_fixtures / "invalid"
    demo_outputs = repo_root / "docs" / "assets" / "tutorials" / "buggy-controller-live-demo" / "outputs"

    readme_path = schemas_dir / "README.md"
    assert readme_path.is_file(), f"Missing {readme_path}"
    readme_text = readme_path.read_text(encoding="utf-8")

    schemas_by_name: dict[str, dict[str, Any]] = {}
    for name in PUBLISHED_SCHEMAS:
        schema_path = schemas_dir / name
        assert schema_path.is_file(), f"Missing schema file {schema_path}"
        assert name in readme_text, f"{name} is not referenced in docs/schemas/README.md"
        schema = load_json(schema_path)
        assert schema.get("$schema") == EXPECTED_DRAFT_2020_12, f"{name}: unexpected $schema"
        assert schema.get("$id") == f"{EXPECTED_ID_PREFIX}{name}", f"{name}: unexpected $id"
        assert schema.get("additionalProperties") is True, f"{name}: expected additionalProperties: true"
        schemas_by_name[name] = schema

    stdlib_validator = StdlibDraft202012Validator(schemas_by_name)
    jsonschema_validators = build_optional_jsonschema_validators(schemas_by_name)

    def assert_valid(instance: Any, schema_name: str, label: str) -> None:
        stdlib_errors = stdlib_validator.validate(instance, schema_name)
        assert not stdlib_errors, f"Stdlib schema failure for {label} ({schema_name}): {stdlib_errors}"
        if jsonschema_validators is not None:
            js_errors = sorted(jsonschema_validators[schema_name].iter_errors(instance), key=lambda e: str(e.path))
            assert not js_errors, f"jsonschema failure for {label} ({schema_name}): {[e.message for e in js_errors]}"

    def assert_invalid(instance: Any, schema_name: str, label: str) -> None:
        stdlib_errors = stdlib_validator.validate(instance, schema_name)
        assert stdlib_errors, f"Expected stdlib schema failure for invalid fixture {label} ({schema_name})"
        if jsonschema_validators is not None:
            js_errors = list(jsonschema_validators[schema_name].iter_errors(instance))
            assert js_errors, f"Expected jsonschema failure for invalid fixture {label} ({schema_name})"

    positive_json_cases = [
        (schema_fixtures / "command-legacy-v0.1.0.json", "luotsi-command.v1.schema.json"),
        (schema_fixtures / "command-success-v1.json", "luotsi-command.v1.schema.json"),
        (schema_fixtures / "command-failure-continuation-v1.json", "luotsi-command.v1.schema.json"),
        (schema_fixtures / "command-policy-denied-v1.json", "luotsi-command.v1.schema.json"),
        (schema_fixtures / "command-additive-fields-v1.json", "luotsi-command.v1.schema.json"),
        (schema_fixtures / "run-summary-v1.json", "luotsi-run-summary.v1.schema.json"),
        (schema_fixtures / "run-summary-envelope-v1.json", "luotsi-run-summary-envelope.v1.schema.json"),
        (schema_fixtures / "run-summary-check-v1.json", "luotsi-run-summary-check.v1.schema.json"),
        (schema_fixtures / "command-discovery-v1.json", "luotsi-command-discovery.v1.schema.json"),
        (fixtures_dir / "artifacts" / "package-manifest-v1.json", "luotsi-artifact-package.v1.schema.json"),
    ]
    for path, schema_name in positive_json_cases:
        assert_valid(load_json(path), schema_name, str(path.relative_to(repo_root)))

    # Real sanitized demo outputs (skip deep-tour-report.json which uses luotsi-scenario-run-report.v1)
    demo_envelope_count = 0
    for demo_json in sorted(demo_outputs.glob("*.json")):
        if demo_json.name == "deep-tour-report.json":
            continue
        assert_valid(load_json(demo_json), "luotsi-command.v1.schema.json", str(demo_json.relative_to(repo_root)))
        demo_envelope_count += 1
    assert demo_envelope_count > 0

    positive_jsonl_cases = [
        (schema_fixtures / "inspect-events-v1.jsonl", "luotsi-inspect-event.v1.schema.json"),
        (schema_fixtures / "view-events-v1.jsonl", "luotsi-view-event.v1.schema.json"),
        (demo_outputs / "inspect-failure-transcript.jsonl", "luotsi-inspect-event.v1.schema.json"),
        (fixtures_dir / "ReplayWorkbench" / "failure" / "session-timeline.jsonl", "luotsi-view-event.v1.schema.json"),
    ]
    jsonl_line_count = 0
    for path, schema_name in positive_jsonl_cases:
        lines = load_jsonl(path)
        assert lines, f"Expected non-empty JSONL file {path}"
        for idx, line_obj in enumerate(lines, start=1):
            assert_valid(line_obj, schema_name, f"{path.relative_to(repo_root)}:{idx}")
            jsonl_line_count += 1

    # Negative fixtures must fail
    negative_cases = [
        (invalid_fixtures / "command-missing-schema-and-ok.json", "luotsi-command.v1.schema.json"),
        (invalid_fixtures / "command-failure-missing-error.json", "luotsi-command.v1.schema.json"),
        (invalid_fixtures / "command-invalid-continuation-outcome.json", "luotsi-command.v1.schema.json"),
        (invalid_fixtures / "command-terminal-with-executable.json", "luotsi-command.v1.schema.json"),
        (invalid_fixtures / "run-summary-missing-verdict.json", "luotsi-run-summary.v1.schema.json"),
        (invalid_fixtures / "run-summary-envelope-missing-artifact-root.json", "luotsi-run-summary-envelope.v1.schema.json"),
        (invalid_fixtures / "run-summary-check-missing-execution-evidence.json", "luotsi-run-summary-check.v1.schema.json"),
        (invalid_fixtures / "inspect-event-invalid-type.json", "luotsi-inspect-event.v1.schema.json"),
        (invalid_fixtures / "view-event-missing-session-id.json", "luotsi-view-event.v1.schema.json"),
        (invalid_fixtures / "command-discovery-invalid-effect-class.json", "luotsi-command-discovery.v1.schema.json"),
        (invalid_fixtures / "artifact-package-invalid-sha256.json", "luotsi-artifact-package.v1.schema.json"),
    ]
    for path, schema_name in negative_cases:
        assert_invalid(load_json(path), schema_name, str(path.relative_to(repo_root)))

    # Edge-case negative regressions (whitespace reason, forbidden argument characters, invalid RFC 3339 date-times)
    base_command = load_json(schema_fixtures / "command-failure-continuation-v1.json")
    edge_negative_cases: list[tuple[Any, str, str]] = [
        (
            {**base_command, "continuation": {**base_command["continuation"], "reason": "   "}},
            "luotsi-command.v1.schema.json",
            "whitespace-only continuation.reason",
        ),
        *[
            (
                {
                    **base_command,
                    "continuation": {**base_command["continuation"], "arguments": ["replay", bad_arg]},
                },
                "luotsi-command.v1.schema.json",
                f"forbidden continuation argument {bad_arg!r}",
            )
            for bad_arg in ("<", "a<b", "a>b", "{", "a\u0000b", "packet\n", "   ")
        ],
        (
            {**base_command, "started_at": "not-a-date"},
            "luotsi-command.v1.schema.json",
            "non-datetime started_at",
        ),
        (
            {**base_command, "started_at": "2026-02-30T12:00:00Z"},
            "luotsi-command.v1.schema.json",
            "impossible calendar date started_at",
        ),
        (
            {**base_command, "error": None},
            "luotsi-command.v1.schema.json",
            "ok=false with null error",
        ),
    ]
    for instance, schema_name, label in edge_negative_cases:
        assert_invalid(instance, schema_name, label)

    # Incompatible-change detection checks (mutated in-memory schemas must reject legacy/additive fixtures)
    strict_command_schema = copy.deepcopy(schemas_by_name["luotsi-command.v1.schema.json"])
    strict_command_schema["additionalProperties"] = False
    assert stdlib_validator.validate(
        load_json(schema_fixtures / "command-additive-fields-v1.json"),
        "luotsi-command.v1.schema.json",
        schema_override=strict_command_schema,
    ), "Removing additionalProperties: true should fail additive-field compatibility"

    require_continuation_schema = copy.deepcopy(schemas_by_name["luotsi-command.v1.schema.json"])
    require_continuation_schema["required"] = [*require_continuation_schema["required"], "continuation"]
    assert stdlib_validator.validate(
        load_json(schema_fixtures / "command-legacy-v0.1.0.json"),
        "luotsi-command.v1.schema.json",
        schema_override=require_continuation_schema,
    ), "Requiring continuation should fail legacy v0.1.0 compatibility"

    # Reference client checks (both Python and Node) on legacy + current fixtures
    inspect_lines = load_jsonl(schema_fixtures / "inspect-events-v1.jsonl")
    inspect_command_result = next(
        item for item in inspect_lines if item.get("type") == "command_result" and "continuation" in item
    )
    client_cases: list[tuple[str, str, Any]] = [
        (
            "command-legacy-v0.1.0.json",
            (schema_fixtures / "command-legacy-v0.1.0.json").read_text(encoding="utf-8"),
            "luotsi replay packet --artifacts artifacts/legacy-run",
        ),
        (
            "screen-state-failure-envelope.json",
            (demo_outputs / "screen-state-failure-envelope.json").read_text(encoding="utf-8"),
            r"luotsi replay packet --artifacts 'C:\tmp\device-e2e-lab\artifacts\live-demo-20260520-204309\luotsi-artifacts\20260520-174405-screen-state'",
        ),
        (
            "run-summary-v1.json",
            (schema_fixtures / "run-summary-v1.json").read_text(encoding="utf-8"),
            "luotsi replay packet --artifacts artifacts/20260601-120100-run --check",
        ),
        (
            "command-failure-continuation-v1.json",
            (schema_fixtures / "command-failure-continuation-v1.json").read_text(encoding="utf-8"),
            load_json(schema_fixtures / "command-failure-continuation-v1.json")["continuation"],
        ),
        (
            "command-policy-denied-v1.json",
            (schema_fixtures / "command-policy-denied-v1.json").read_text(encoding="utf-8"),
            load_json(schema_fixtures / "command-policy-denied-v1.json")["continuation"],
        ),
        (
            "inspect command_result continuation (needs_input)",
            json.dumps(inspect_command_result),
            inspect_command_result["continuation"],
        ),
        (
            "inspect-events-v1.jsonl",
            (schema_fixtures / "inspect-events-v1.jsonl").read_text(encoding="utf-8"),
            inspect_lines[-1]["continuation"],
        ),
    ]
    for runtime, extension in [(sys.executable, "py"), ("node", "mjs")]:
        extractor = here / f"extract-next-command.{extension}"
        for label, text, expected in client_cases:
            result = subprocess.run(
                [runtime, str(extractor)],
                input=text,
                encoding="utf-8",
                capture_output=True,
                check=False,
            )
            assert result.returncode == 0, f"{extension} failed on {label}: {result.stderr}"
            actual = result.stdout.strip() if isinstance(expected, str) else json.loads(result.stdout)
            assert actual == expected, f"{extension} mismatch on {label}: expected {expected!r}, got {actual!r}"

    jsonschema_note = " + jsonschema.Draft202012Validator" if jsonschema_validators is not None else " (stdlib only)"
    print(
        f"Validated {len(PUBLISHED_SCHEMAS)} schemas{jsonschema_note}, "
        f"{len(positive_json_cases) + demo_envelope_count} JSON fixtures, "
        f"{jsonl_line_count} JSONL events, "
        f"{len(negative_cases) + len(edge_negative_cases)} negative checks, "
        f"and {len(client_cases) * 2} Python/Node client compatibility checks."
    )
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
