"""Optional development check. No dependency on jsonschema in the shipping client."""

from pathlib import Path
import json
import re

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
    source = (ROOT / "src/GcadAI.Protocol/Protocol.cs").read_text(encoding="utf-8")
    enums = {"Actions": request["properties"]["action"],
             "DocumentMethods": request["$defs"]["documentMethod"],
             "Reads": request["$defs"]["readMethod"], "Writes": request["$defs"]["writeMethod"],
             "Prompts": next(row["properties"]["kind"] for row in request["oneOf"] if "kind" in row["properties"])}
    for name, schema in enums.items():
        group = re.search(r"string\[\] " + name + r" = \[(.*?)\];", source, re.S)
        if not group or set(schema["enum"]) != set(re.findall(r'"([^"]+)"', group[1])):
            raise AssertionError(f"Schema 与 Wire.{name} 不一致。")
    examples = {}
    for example in sorted((ROOT / "examples" / "json").glob("*.json")):
        body = load(example)
        validator.validate(body)
        if "args" in body and body["args"]["document_id"] != body["target"]["documentId"]:
            raise AssertionError(example)
        examples[example.stem] = body
        print("PASS", example.name)
    read = examples["read-circles"]
    batch = examples["validate-circle"]
    for body in (
        {"version": 2, "requestId": "bad", "action": "save"},
        {"version": 2, "requestId": "bad", "action": "status", "operations": []},
        {"version": 2, "requestId": "bad", "action": "apply"},
        {**read, "method": "update_entities_batch"},
        {**read, "args": {"space": "Model"}},
        {**read, "args": {**read["args"], "fields": ["layer", None]}},
        {**read, "args": {**read["args"], "if_revision": -1}},
        {**examples["changes"], "since": 9007199254740992},
        {**examples["subscribe"], "since": 0},
        {**examples["prompt-keyword"], "options": {}},
        {**batch, "operations": examples["validate-rack"]["operations"]},
        {**batch, "method": "get_selection"},
        {**batch, "action": "apply"},
    ):
        if validator.is_valid(body):
            raise AssertionError(body)
    validate_reply = Draft202012Validator(response)
    envelope = {"version": 2, "processId": 1, "channel": "dotnet", "ok": True,
                "code": "OK", "message": "", "committed": False, "saved": False,
                "requestId": read["requestId"], "action": "read", **read["target"]}
    for action, data in (
        ("read", {"revision": 0, "result": {}}),
        ("subscribe", {"revision": 0, "sequence": 0, "documentId": "D", "activationId": 1}),
        ("changes", {"sequence": 1, "documentId": "D", "requiresReread": True, "reason": "expired", "changes": []}),
        ("request_status", {"phase": "running", "historical": False, "referenceId": "A",
                            "cancelAccepted": False, "result": None}),
    ):
        validate_reply.validate({**envelope, "action": action, "data": data})
        if validate_reply.is_valid({**envelope, "action": action, "data": {}}):
            raise AssertionError(action)
    print("PASS request/response schemas, wire enums and negative examples")


if __name__ == "__main__":
    main()
