"""Optional development check. No dependency on jsonschema in the shipping client."""

from pathlib import Path
import json

from jsonschema import Draft202012Validator

ROOT = Path(__file__).resolve().parents[1]


def load(path):
    return json.loads(path.read_text(encoding="utf-8"))


def main():
    request = load(ROOT / "schemas" / "request-v2.schema.json")
    response = load(ROOT / "schemas" / "response-v2.schema.json")
    Draft202012Validator.check_schema(request)
    Draft202012Validator.check_schema(response)
    validator = Draft202012Validator(request)
    for example in (ROOT / "examples" / "json").glob("*.json"):
        validator.validate(load(example))
        print("PASS", example.name)
    for body in (
        {"version": 2, "requestId": "bad", "action": "save"},
        {"version": 2, "requestId": "bad", "action": "status", "operations": []},
        {"version": 2, "requestId": "bad", "action": "apply"},
    ):
        if validator.is_valid(body):
            raise AssertionError(body)
    print("PASS both schemas and negative examples")


if __name__ == "__main__":
    main()
