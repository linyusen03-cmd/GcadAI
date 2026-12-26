"""MCP 工具与 GcadAI v2 的单向映射。只使用项目 SDK。"""

import re
from uuid import uuid4

from gcadai import Client, GcadError
from gcadai.operations import Operations
from gcadai.presentation import MODES, expand_rows


STR = {"type": "string", "minLength": 1}
INT = {"type": "integer", "minimum": 0}
POS = {"type": "integer", "minimum": 1}
BOOL = {"type": "boolean"}
OBJ = {"type": "object"}
ARRAY = {"type": "array", "minItems": 1}
TABLE = {"type": ["object", "array"]}
BASE = {"pid": POS, "session_id": STR}
BIND = {**BASE, "document_id": STR, "activation_id": POS, "expected_path": STR,
        "if_revision": INT, "expected_insunits": INT}
PAGE = {"offset": INT, "limit": POS}
FIELDS = {**PAGE, "fields": ARRAY, "table_range": OBJ, "chord_tolerance": {"type": "number"}}
WRITE = {"dry_run": BOOL, "reuse_plan": BOOL, "plan_id": STR, "new_layers": ARRAY}
WRITES = ("create_entities_batch", "update_entities_batch")
ARGS = {
    "ping": {},
    "get_active_document": {"expected_path": STR},
    "get_layers": {**PAGE, "names": ARRAY},
    "get_selection": {**FIELDS, "selection_id": STR},
    "query_entities": {**FIELDS, "types": ARRAY, "layers": ARRAY, "block_names": ARRAY, "handles": ARRAY,
                       "closed": BOOL, "text_contains": STR, "color_index": INT, "bbox": ARRAY,
                       "bbox_mode": STR, "window": ARRAY, "window_mode": STR, "count_only": BOOL,
                       "summary": BOOL, "length_range": ARRAY, "area_range": ARRAY, "linetypes": ARRAY,
                       "attribute_equals": OBJ, "include_extents": BOOL, "stats": OBJ, "analysis": OBJ},
    "verify_entities": {"checks": TABLE, "failures_only": BOOL, "tolerance": {"type": "number"}},
    "create_entities_batch": {**WRITE, "entities": TABLE},
    "update_entities_batch": {**WRITE, "updates": TABLE},
}
DESCRIPTIONS = {
    "ping": "核对指定进程的 v2 插件能力。多个候选时列出会话。",
    "get_active_document": "核实当前 DWG、空间、单位和图层。后续工具将 binding 的字段放在参数顶层。",
    "get_layers": "读取图层和锁定状态，可按名称筛选。",
    "get_selection": "只读当前预选集，翻页须回传首个 selection_id。",
    "query_entities": "按图层、类型、句柄等条件分页、统计或分析。角度单位为度。",
    "verify_entities": "按句柄独立核对 expect 字段或 exists=false，核查 result.ok。",
    "create_entities_batch": "在明确绑定的 DWG 新建图元。先预检，核对原计划并获准后提交。",
    "update_entities_batch": "按 handle、etag 和 set 预检原值。仅提交原计划，不重新读取选择集。",
}


def schema(name):
    discovery = name in ("ping", "get_active_document")
    props = {**(BASE if discovery else BIND), **ARGS[name], "output": {"enum": list(MODES)}}
    required = [] if discovery else list(BIND)
    if name == "verify_entities":
        required.append("checks")
    return {"type": "object", "properties": props, "required": required, "additionalProperties": False}


def definitions(writable):
    return [{"name": name, "description": description + (" 本服务只读，禁止预检及提交。"
             if not writable and name in WRITES else ""), "inputSchema": schema(name),
             "annotations": {"readOnlyHint": name not in WRITES, "destructiveHint": name in WRITES,
                             "idempotentHint": name not in WRITES, "openWorldHint": False}}
            for name, description in DESCRIPTIONS.items()]


def _validate(name, args):
    spec = schema(name)
    if set(spec["required"]) - args.keys() or args.keys() - spec["properties"].keys():
        raise ValueError("缺少绑定或必填字段，或含未声明参数。")
    for key, value in args.items():
        rule = spec["properties"][key]
        kind = rule.get("type")
        if ("enum" in rule and value not in rule["enum"]
                or kind == "string" and (not isinstance(value, str) or not value.strip())
                or kind == "integer" and (type(value) is not int or value < rule["minimum"])
                or kind == "number" and type(value) not in (float, int)
                or kind == "boolean" and type(value) is not bool
                or kind == "array" and (not isinstance(value, list) or not value)
                or kind == "object" and not isinstance(value, dict)
                or isinstance(kind, list) and not isinstance(value, (list, dict))):
            raise ValueError(f"无效参数 {key}。")


def _binding(endpoint, target, revision, insunits):
    return {"pid": endpoint.pid, "session_id": target["sessionId"], "activation_id": target["activationId"],
            "document_id": target["documentId"], "expected_path": target["expectedPath"],
            "if_revision": revision, "expected_insunits": insunits}


class BoundOps(Operations):
    def __init__(self, client, binding):
        super().__init__(client, binding["expected_path"])
        actual = _binding(self._endpoint, self._target, self._revision, self._units[0])
        if actual != binding:
            raise ValueError("原会话、文档、激活序号、路径、单位或版本已变化。")


def _write_guard(cap, name, path, controlled=False):
    allowed = ((cap.get("controlledWrite") is True and cap.get("sandboxOnly") is False
                and cap.get("autoSave") is False and not cap.get("testPaths")) if controlled else
               (cap.get("sandboxOnly") is True and path in cap.get("testPaths", [])))
    if (cap.get("inspectionOnly") is not False or not allowed or name not in cap.get("methods", [])
            or not {"validate", "apply"} <= set(cap.get("actions", []))
            or cap.get("blocked") is not False or cap.get("pendingWriteId")):
        raise ValueError("当前服务模式、目标或权限不符，或存在未核清写入。")


def _batch(name, params):
    fields = expand_rows(name, params)
    key = "entities" if name == WRITES[0] else "updates"
    if not fields.get(key):
        raise ValueError(f"预检需要非空 {key}。")
    if key == "updates":
        seen = set()
        for row in fields[key]:
            handle, tag = row.get("handle"), row.get("etag")
            if (set(row) != {"handle", "etag", "set"} or not isinstance(handle, str)
                    or not re.fullmatch("[1-9A-Fa-f][0-9A-Fa-f]*", handle) or handle.upper() in seen
                    or not isinstance(tag, str) or not tag.strip()
                    or not isinstance(row["set"], dict) or not row["set"]):
                raise ValueError("修改项须含唯一句柄、原始 etag 和非空 set。")
            seen.add(handle.upper())
    return fields


class Adapter:
    def __init__(self, scope=None, *, controlled=False):
        if scope is not None and controlled:
            raise ValueError("受控读写与测试范围互斥。")
        self.controlled = controlled
        self.scope = scope
        self.plan = None
        self.uncertain = None

    def invoke(self, name, arguments):
        _validate(name, arguments)
        params = arguments.copy()
        output = params.pop("output", "full")
        if name in ("ping", "get_active_document"):
            with Client.connect(pid=params.get("pid"), session_id=params.get("session_id")) as client:
                endpoint = client.endpoint
                if name == "ping":
                    return {"pid": endpoint.pid, "session_id": endpoint.session_id,
                            "capabilities": client.call("capabilities"),
                            "adapter_read_only": self.scope is None and not self.controlled}
                data = client.current(params.get("expected_path"))
                active = data["active"]
                binding = _binding(endpoint, active["target"], active["revision"], active["insunits"])
                if output == "summary":
                    data = {k: data[k] for k in ("active", "summary", "activeDatabasePath")}
                return {"binding": binding, "data": data}

        binding = {key: params.pop(key) for key in BIND}
        if name in WRITES:
            if self.scope is None and not self.controlled:
                return {"ok": False, "code": "READ_ONLY", "message": "适配器默认只读，未发送预检或写入。"}
            if self.uncertain:
                return {"ok": False, "code": "UNCERTAIN", "requestId": self.uncertain,
                        "message": "原提交结果待核清，停止后续写入。"}
            if not self.controlled and (binding["pid"], binding["session_id"], binding["expected_path"]) != self.scope:
                raise ValueError("目标超出服务启动时指定的单图范围。")
            if params.pop("dry_run", True) is False:
                return self._commit(name, binding, params, output)
            self.plan = None
            if "plan_id" in params or params.pop("reuse_plan", True) is not True:
                raise ValueError("预检不接受旧编号，提交只能复用冻结计划。")
            params = _batch(name, params)

        with Client.connect(pid=binding["pid"], session_id=binding["session_id"]) as client:
            ops = BoundOps(client, binding)
            if name not in WRITES:
                data = ops.read(name, params, output=output)
                info = data["result"].get("clientSummary")
                if info:
                    info["details"] = "以原绑定、相同筛选和分页条件重新调用，output=full。"
                return {"binding": binding, **data}
            _write_guard(client.call("capabilities"), name, binding["expected_path"], self.controlled)
            pre = ops.validate(name, params)
            ref = uuid4().hex
            targets = [item["handle"].upper() for item in params.get("updates", [])]
            self.plan = (name, binding, pre["validationId"], ref, client, ops,
                         targets, len(params.get("entities", targets)))
            return {"binding": binding, "dry_run": True, "reuse_plan": True, "plan_id": pre["validationId"],
                    "requestId": ref, "preview": pre["preview"]}

    def _commit(self, name, binding, params, output):
        if (self.plan is None or params.get("reuse_plan") is not True
                or set(params) != {"reuse_plan", "plan_id"}
                or (name, binding, params["plan_id"]) != self.plan[:3]):
            raise ValueError("仅接受原方法、完整绑定和本进程冻结的单次计划，不能附带新参数。")
        _, _, plan_id, ref, client, ops, targets, count = self.plan
        self.plan = None

        def verify(reply):
            receipt = reply["data"]["receipt"]
            handles = [h.upper() for h in receipt["handles"]]
            if (receipt.get("document_id") != binding["document_id"] or receipt.get("space") != "Model"
                    or receipt.get("committed") is not True or receipt.get("count") != count
                    or len(handles) != count or len(set(handles)) != count
                    or (targets and set(handles) != set(targets))):
                raise ValueError("业务回执中的图纸、数量或目标句柄不符，保留现场。")

        with client:
            _write_guard(client.reconnect(), name, binding["expected_path"], self.controlled)
            self.uncertain = ref
            try:
                reply = ops.apply(plan_id, request_id=ref, verify=verify)
            except (GcadError, ValueError):
                # SDK 在下发前拒绝旧目标或已过期的计划。传输异常仍按未决处理。
                self.uncertain = None
                raise
            if reply.get("ok") is True or reply.get("committed") is False:
                self.uncertain = None
            if output == "summary" and reply.get("ok") is True and count > 8:
                receipt = reply["data"]["receipt"].copy()
                receipt["handles_sample"] = receipt.pop("handles")[:8]
                receipt["handles_omitted"] = count - 8
                receipt["details"] = "用原会话和原提交 requestId 查询 request_status。"
                reply = {**reply, "data": {**reply["data"], "receipt": receipt}}
            return reply
