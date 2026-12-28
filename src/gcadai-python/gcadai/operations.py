"""GcadAI v2 方法适配。一个 Operations 对应同一文档、激活序号和内容版本。"""

import json
import threading
import time

from .client import make_request
from .presentation import MODES, encode, expand_rows, present
from .transport import MAX_FRAME


READ_METHODS = ("get_layers", "get_selection", "query_entities", "verify_entities", "catalog", "read_block",
                "read_group", "inspect_shared_block", "read_table", "read_viewports", "plot_catalog")
TABLE_WRITES = ("create_table", "update_table", "copy_table", "trim_table")
WRITE_METHODS = ("create_entities_batch", "update_entities_batch", "create_layers_batch", "update_layers_batch",
                 "isolate_block", "create_group", "update_group", "update_shared_definition", "erase_markers",
                 "erase_entities", "save", "save_as", *TABLE_WRITES,
                 "create_block", "copy_block", "switch_blocks", "reassociate_dimension", "rename_block", "export_selection",
                 "update_viewport",
                 "export_dxf", "export_wmf",
                 "plot_pdf")
_RESERVED = {
    "pid", "document_id", "space", "if_revision", "expected_insunits", "target", "coordinates",
    "session_id", "activation_id", "dry_run", "plan_id", "reuse_plan", "validationId", "output",
}


class Operations:
    """读取和预检基于首次核实的状态。内容变化后应新建实例，不能改写原计划。"""

    def __init__(self, client, expected_path=None):
        self._client = client
        self._endpoint = client.endpoint
        self._lock = threading.RLock()
        self._plan = None
        self.last_read = None
        capabilities = client.call("capabilities")
        self._named_scope = expected_path is not None or capabilities.get("controlledWrite") is not True
        self._gated = frozenset(capabilities.get("approvalMethods", ()))
        self._methods = frozenset(capabilities.get("methods", ())) | self._gated
        active = client.current(expected_path)["active"]
        self._target = active["target"].copy()
        self._revision = active.get("revision")
        self._units = active.get("insunits"), active.get("unit")
        self._space = "Model" if self._target["space"] == "model" else active.get("layout")
        if not self._space:
            raise ValueError("缺少当前布局名称。")
        self._check_revision(active)

    def _check_revision(self, data):
        value = data.get("revision")
        if type(value) is not int or value < 0 or value != self._revision:
            raise ValueError("变化序号缺失或已改变，停止使用旧分页和计划。")

    def _check_write(self, method):
        if not self._named_scope:
            raise ValueError("受控写入必须在 Operations(client, dwg) 中明确指定预期 DWG 完整路径。")
        if self._client.endpoint != self._endpoint:
            raise ValueError("原进程或会话已改变。")
        active = self._client.current(self._target["expectedPath"])["active"]
        self._check_revision(active)
        flag = "viewportWriteEnabled" if method == "update_viewport" else "tableWriteEnabled"
        writable = active.get("writeEnabled") if self._target["space"] == "model" else (
            active.get(flag) and active.get("layout") == self._space)
        if (active["target"] != self._target or writable is not True
                or active.get("isReadOnly") is not False or active.get("cmdActive") != 0):
            raise ValueError("图纸身份已变化，或当前图未获准写入。")
        if (self._units not in ((4, "mm"), (6, "m"))
                or (active.get("insunits"), active.get("unit")) != self._units):
            raise ValueError("图纸单位未知、不支持或已改变，禁止自动换算。")

    def _fields(self, method, args, *, write):
        if self._target["space"] != "model" and write and method not in (*TABLE_WRITES, "update_viewport", "plot_pdf"):
            raise ValueError("布局仅允许绑定到当前纸空间的表格、视口和出图操作。")
        if method not in (WRITE_METHODS if write else READ_METHODS) or method not in self._methods:
            raise ValueError("方法与操作类型不符，或宿主未声明支持该方法。")
        if not isinstance(args, dict) or not all(isinstance(key, str) for key in args):
            raise ValueError("args 必须为 JSON 对象。")
        if _RESERVED.intersection(args):
            raise ValueError("禁止传入绑定、计划、坐标约定或输出控制字段。")
        params = {**expand_rows(method, args), "document_id": self._target["documentId"],
                  "space": self._space, "if_revision": self._revision}
        fields = {"method": method, "args": params, "target": self._target.copy()}
        if write:
            params["expected_insunits"] = self._units[0]
            fields["coordinates"] = {"frame": "WCS", "unit": self._units[1], "angleUnit": "deg"}
        return fields

    def read(self, method, args=None, *, output="full"):
        """返回 data，按需投影 result。分页参数由调用方指定，每页使用同一 if_revision。"""
        with self._lock:
            if output not in MODES:
                raise ValueError("output 仅允许 full、compact 或 summary。")
            if self._client.endpoint != self._endpoint:
                raise ValueError("原进程或会话已改变。")
            fields = self._fields(method, {} if args is None else args, write=False)
            data = self._client.call("read", **fields)
            self._check_revision(data)
            if not isinstance(data.get("result"), dict):
                raise ValueError("读取响应缺少 result 对象。")
            self.last_read = data
            return {**data, "result": present(data["result"], output)}

    def validate(self, method, args):
        """新预检替换旧计划。只保留准确序列化的参数，不缓存活动选择集。"""
        with self._lock:
            self._plan = None
            payload = encode(self._fields(method, args, write=True))
            if len(payload) > MAX_FRAME:
                raise ValueError("预检数据超过单帧上限，未发送或拆分。")
            self._check_write(method)
            deadline = time.monotonic() + 120
            data = self._client.call("validate", **json.loads(payload))
            self._check_revision(data)
            key = data.get("validationId")
            if not isinstance(key, str) or not key or not isinstance(data.get("preview"), dict):
                raise ValueError("预检结果缺少有效编号或预演明细。")
            if method in self._gated and (data.get("approvalRequired") is not True or
                                          len(data.get("previewDigest", "")) != 64):
                raise ValueError("缺少单次授权预检摘要。")
            self._plan = key, payload, deadline, data.get("previewDigest")
            return data

    def apply(self, validation_id, *, request_id=None, verify=None, approval=None):
        """提交同一实例的冻结批次。无论提交结果如何，票据均不再次使用。"""
        with self._lock:
            if self._plan is None or self._plan[0] != validation_id:
                raise ValueError("未找到对应的单次预检计划，请核对原请求的状态。")
            key, payload, deadline, digest = self._plan
            method = json.loads(payload)["method"]
            if method in self._gated:
                if approval != dict(decision="approve_once", expectedPath=self._target["expectedPath"],
                                    validationId=key, method=method, previewDigest=digest):
                    raise ValueError("需单独授权本张 DWG、指定操作、预检编号与影响摘要。")
            elif approval is not None:
                raise ValueError("不能将专项授权用于其他操作。")
            self._plan = None
            self._check_write(method)
            if time.monotonic() >= deadline:
                raise ValueError("计划已过期，请重新核对目标和范围。")
            request = make_request("apply", request_id=request_id, validationId=key, **json.loads(payload))
            if approval is not None:
                request["approval"] = dict(approval)

            def check(reply):
                if not isinstance(reply["data"].get("receipt"), dict):
                    raise ValueError("已提交结果缺少业务回执。")
                if verify is not None:
                    return verify(reply)

            return self._client.send(request, verify=check)
