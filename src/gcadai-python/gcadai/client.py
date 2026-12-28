"""GcadAI v2 同步客户端。取消和运行中状态查询使用另一条连接。"""

import json
import threading
from pathlib import PureWindowsPath
from uuid import uuid4

from .transport import Pipe, TransportError, endpoints


_READ = ("capabilities", "discover", "documents", "status")
_BOUND_READ = ("read", "changes", "subscribe")
_TARGET = ("document", "query", "verify", "prompt", "preview", "export_copy", "validate", "apply", "undo", *_BOUND_READ)
_WRITE = ("apply", "undo")


class GcadError(Exception):
    def __init__(self, response):
        self.response = response
        super().__init__(f"{response.get('code')} {response.get('message')}")


def make_request(action, *, request_id=None, **fields):
    if {"requestId", "version", "action"}.intersection(fields):
        raise ValueError("协议字段重复。")
    return {"version": 2, "requestId": request_id or uuid4().hex, "action": action, **fields}


def _same_path(path, expected):
    return (isinstance(path, str) and PureWindowsPath(path).is_absolute()
            and isinstance(expected, str) and path.lower() == expected.lower())


def _valid_target(target, session):
    return (isinstance(target, dict) and target.get("sessionId") == session
            and isinstance(target.get("documentId"), str) and bool(target["documentId"])
            and type(target.get("activationId")) is int and 0 < target["activationId"] < 2**53
            and target.get("space") in ("model", "layout")
            and isinstance(target.get("expectedPath"), str) and PureWindowsPath(target["expectedPath"]).is_absolute())


def _matches(reply, target):
    return all(reply.get(k) == target[k] for k in
               ("sessionId", "documentId", "activationId", "expectedPath", "space"))


def _verified(data, session, expected_path):
    active = data.get("active")
    if not active:
        raise ValueError("当前没有活动图纸，请手动打开或切换到目标图。")
    target = active.get("target")
    if active.get("named") is not True:
        raise ValueError("活动图未命名，无法核实完整路径。")
    if active.get("isActive") is not True or not _valid_target(target, session):
        raise ValueError("活动文档身份、激活序号或空间不明。")
    path = target["expectedPath"]
    rows = [row for row in data.get("documents", []) if row.get("active") is True]
    if (len(rows) != 1 or rows[0].get("named") is not True
            or rows[0].get("documentId") != target["documentId"]
            or not _same_path(path, rows[0].get("path"))
            or not _same_path(path, data.get("activeDatabasePath"))
            or type(active.get("isReadOnly")) is not bool
            or rows[0].get("readOnly") is not active["isReadOnly"]):
        raise ValueError("活动文档、文档列表与数据库信息不一致。")
    if expected_path is not None and not _same_path(path, str(expected_path)):
        raise ValueError("指定完整路径与活动图不符，请手动切换到目标图后重试。")
    if type(active.get("cmdActive")) is not int or active["cmdActive"] != 0:
        raise ValueError("CAD 命令尚未结束，请在空闲时重新核实。")
    summary = data.get("summary") or {}
    if (not isinstance(summary.get("currentLayer"), str) or not summary["currentLayer"]
            or type(summary.get("currentLocked")) is not bool
            or type(summary.get("layerCount")) is not int or summary["layerCount"] < 1
            or not isinstance(summary.get("sample"), list) or not summary["sample"]
            or not all(isinstance(name, str) and name for name in summary["sample"])):
        raise ValueError("未获得当前图层和有效图层样本。")
    return target


def _discover(choices, timeout):
    found = []
    for endpoint in choices:
        try:
            with Client(endpoint, timeout=timeout) as client:
                result = client.send(make_request("discover"))
        except GcadError as exc:
            result = exc.response
        except (TransportError, OSError, ValueError) as exc:
            result = {"ok": False, "code": "TRANSPORT", "message": str(exc)}
        found.append({**result, "processId": endpoint.pid, "sessionId": endpoint.session_id})
    return found


def _choices(pid, session_id):
    return [item for item in endpoints() if (pid is None or item.pid == pid)
            and (session_id is None or item.session_id == session_id)]


def discover(timeout=9, *, pid=None, session_id=None):
    """逐端点发现，失败的候选也保留 PID、会话及错误。"""
    return _discover(_choices(pid, session_id), timeout)


class Client:
    def __init__(self, endpoint, *, timeout=12):
        self.endpoint = endpoint
        self.timeout = timeout
        self._pipe = Pipe(endpoint)
        self._lock = threading.RLock()
        self._cap = None
        self._bound = None
        self._uncertain = None
        self._verification_failed = False

    @classmethod
    def connect(cls, *, pid=None, session_id=None, timeout=12):
        choices = _choices(pid, session_id)
        if not choices:
            raise TransportError("未发现匹配的 v2 端点，请核对插件版本、PID 和原会话。", session_id=session_id)
        if len(choices) > 1:
            raise GcadError({"ok": False, "code": "AMBIGUOUS_ENDPOINT",
                             "message": "存在多个候选，请明确指定 --pid 或 --session。",
                             "instances": _discover(choices, timeout)})
        client = cls(choices[0], timeout=timeout)
        try:
            client.call("capabilities")
        except BaseException:
            client.close()
            raise
        return client

    def __enter__(self):
        return self

    def __exit__(self, *args):
        self.close()

    def close(self):
        with self._lock:
            self._cap = None
            self._pipe.close()

    def reconnect(self):
        """只与原端点重新握手，保留旧绑定与未决提交，不重发任何请求。"""
        with self._lock:
            self.close()
            return self.call("capabilities")

    def _guard(self, request):
        action = request["action"]
        if self._verification_failed and action in ("document", "validate", "acknowledge", "export_copy", *_WRITE):
            raise GcadError({"ok": False, "code": "WRITE_BLOCKED", "message": "独立复核失败，本会话已停写。"})
        if self._uncertain and action in ("document", "validate", "export_copy", *_WRITE):
            raise TransportError("上次写入结果未核清，请先按原编号查询。",
                                 self._uncertain[0], self.endpoint.session_id)
        if action in _READ:
            return
        controlled = (self._cap.get("controlledWrite") is True and self._cap.get("sandboxOnly") is False
                      and self._cap.get("inspectionOnly") is False and self._cap.get("autoSave") is False
                      and self._cap.get("testPaths") == ())
        if action == "document":
            if (not controlled or action not in self._cap.get("actions", ())
                    or request.get("method") not in self._cap.get("documentMethods", ())):
                raise ValueError("当前会话未开放指定的显式文档操作。")
        elif action in _BOUND_READ:
            actions = self._cap.get("actions")
            if not isinstance(actions, list) or action not in actions:
                raise GcadError({"ok": False, "code": "UNSUPPORTED", "message": "会话未声明此读取能力。"})
        elif not controlled and (self._cap.get("inspectionOnly") is not False or self._cap.get("sandboxOnly") is not True):
            raise GcadError({"ok": False, "code": "INSPECTION_ONLY", "message": "此会话仅允许只读接入。",
                             "requestId": request["requestId"], "committed": False})
        if action not in _TARGET:
            return
        target = request.get("target")
        if not _valid_target(target, self.endpoint.session_id):
            raise ValueError("要求本会话完整的 v2 target，禁止补填旧请求。")
        if controlled and action not in _BOUND_READ and self._bound is None:
            # Read the actual active drawing but never replace a target in a frozen request.
            self.current(target["expectedPath"])
        if self._bound is not None and self._bound != target:
            raise ValueError("请求与本任务已绑定的文档、激活序号或空间不符。")
        if action not in _BOUND_READ:
            if target["space"] != "model" and not (controlled and (
                    action in ("document", "undo") or request.get("method") in
                    ("create_table", "update_table", "copy_table", "trim_table", "update_viewport", "plot_pdf"))):
                raise ValueError("请核对当前图纸的模型空间。")
            if controlled:
                if self._bound is None or PureWindowsPath(target["expectedPath"]).suffix.lower() != ".dwg":
                    raise ValueError("请先核对并绑定已打开的 DWG 完整路径。")
                method = request.get("method")
                if action == "export_copy" or method == "erase_markers":
                    raise ValueError("禁止在受控版中使用试验专用操作。")
                if method in ("save", "save_as", "erase_entities", "update_shared_definition", "trim_table", "reassociate_dimension", "rename_block", "export_selection", "export_dxf", "export_wmf", "plot_pdf"):
                    if method not in self._cap.get("approvalMethods", ()):
                        raise ValueError("当前插件不支持这项单次授权。")
                    if action == "apply" and not isinstance(request.get("approval"), dict):
                        raise ValueError("缺少本次操作的专项授权。")
            elif not any(_same_path(target["expectedPath"], p) for p in self._cap.get("testPaths", [])):
                raise ValueError("此操作仅适用于会话明确授权的测试副本模型空间。")
        self._bound = target.copy()

    def _check_response(self, reply, ref, action, target=None, *, method=None, history=False):
        if (not isinstance(reply, dict) or type(reply.get("version")) is not int or reply["version"] != 2
                or reply.get("channel") != "dotnet" or reply.get("processId") != self.endpoint.pid
                or reply.get("sessionId") != self.endpoint.session_id or reply.get("requestId") != ref
                or reply.get("action") != action or not isinstance(reply.get("ok"), bool)):
            raise OSError("响应编号、操作、会话或协议不匹配。")
        if not reply["ok"]:
            return
        if not isinstance(reply.get("data"), dict):
            raise OSError("成功响应缺少数据。")
        if action in _TARGET and (not _valid_target(reply, self.endpoint.session_id)
                                  or (target is not None and not _matches(reply, target))):
            raise OSError("响应的目标文档或激活序号不匹配。")
        if action in _WRITE:
            receipt = reply["data"].get("receipt")
            if history and isinstance(receipt, dict):
                method = receipt.get("mode")
            saving = action == "apply" and method in ("save", "save_as", "export_selection", "export_dxf", "export_wmf", "plot_pdf")
            if reply.get("committed") is not True or reply.get("saved") is not saving:
                raise OSError("提交或保存状态异常。")
            if saving and (not isinstance(receipt, dict) or receipt.get("mode") != method
                           or receipt.get("disk_verified") is not True or receipt.get("source") != reply["expectedPath"]
                           or receipt.get("source_saved") is not (method == "save")):
                raise OSError("缺少可信的磁盘读回结果。")

    def _history(self, request, result):
        data = result["data"]
        ref = request.get("referenceId")
        original = data.get("result")
        if data.get("referenceId") != ref or (data.get("phase") == "done") != (original is not None):
            raise OSError("历史记录的编号或阶段不一致。")
        if original is None:
            return None
        if data.get("historical") is not True:
            raise OSError("缺少历史结果标识。")
        pending = self._uncertain if self._uncertain and self._uncertain[0] == ref else None
        if not isinstance(original, dict) or original.get("action") not in (*_WRITE, "prompt", "preview", "export_copy", "document"):
            raise OSError("历史记录格式错误。")
        self._check_response(original, ref, pending[1] if pending else original.get("action"),
                             pending[2] if pending else None, history=True)
        if pending and not _matches(original, pending[2]):
            raise OSError("历史记录与未决写入的文档或激活序号不一致。")
        if pending and original.get("committed") is False:
            self._uncertain = None
        return original

    def send(self, request, *, timeout=None, verify=None):
        """首次提交成功可确认回执。查询和缓存重放始终不确认。"""
        return self._send(request, timeout=timeout, verify=verify)

    def _send(self, request, *, timeout=None, verify=None, recovery=False):
        if (not isinstance(request, dict) or not isinstance(request.get("requestId"), str)
                or not isinstance(request.get("action"), str)
                or type(request.get("version")) is not int or request["version"] != 2):
            raise ValueError("请求必须提供 v2 版本号、字符串 requestId 和 action。")
        body = json.dumps(request, ensure_ascii=False, separators=(",", ":"), allow_nan=False).encode("utf-8")
        with self._lock:
            action, ref = request["action"], request["requestId"]
            if self._cap is None and action != "capabilities":
                self.call("capabilities")
            self._guard(request)
            try:
                raw = self._pipe.exchange(body, self.timeout if timeout is None else timeout)
                result = json.loads(raw.decode("utf-8"))
                self._check_response(result, ref, action, request.get("target"), method=request.get("method"))
                if (result["ok"] and action == "apply" and request.get("method") in ("save", "save_as", "export_selection", "export_dxf", "export_wmf", "plot_pdf")
                        and result["data"]["receipt"].get("destination") !=
                        request["args"].get("destination", request["target"]["expectedPath"])):
                    raise OSError("保存位置与预检不一致。")
                if action == "capabilities" and result["ok"]:
                    cap = result["data"]
                    if (cap.get("protocol") != 2 or not isinstance(cap.get("testPaths"), list)
                            or not all(isinstance(path, str) for path in cap["testPaths"])):
                        raise OSError("握手未返回有效的 v2 协议和测试范围。")
                    self._cap = result["data"].copy()
                    self._cap["testPaths"] = tuple(cap["testPaths"])
                if action == "acknowledge" and result["ok"]:
                    if (result["data"].get("referenceId") != request.get("referenceId")
                            or result["data"].get("received") is not True):
                        raise OSError("回执编号或确认状态不符。")
                if action == "request_status" and result["ok"]:
                    original = self._history(request, result)
                    if original and not recovery:
                        original.pop("receipt", None)
                    return result
                if action == "cancel" and result["ok"]:
                    original = result["data"].get("result")
                    if isinstance(original, dict):
                        original.pop("receipt", None)
                    return result
                if result.get("replayed") is True:
                    result.pop("receipt", None)
                    return result
            except (EOFError, OSError, UnicodeError, json.JSONDecodeError, RecursionError) as exc:
                self.close()
                if action in _WRITE:
                    self._uncertain = (ref, action, self._bound)
                raise TransportError(f"连接异常，未自动重发。{exc}", ref, self.endpoint.session_id) from exc
            if action in _WRITE and result.get("committed") is not False:
                self._uncertain = (ref, action, self._bound)
            if not result["ok"] or action not in _WRITE:
                return result
            return self._confirm(result, verify)

    def _confirm(self, original, verify):
        ref = original["requestId"]
        receipt = original.pop("receipt", None)
        if not isinstance(receipt, str) or not receipt:
            return {**original, "ok": False, "code": "RECEIPT_PENDING", "message": "原提交结果缺少有效回执。"}
        fields = dict(sessionId=self.endpoint.session_id, referenceId=ref, receipt=receipt)
        if verify is not None:
            try:
                if verify(original) is False:
                    raise ValueError("回读结果不符合预期。")
            except Exception as exc:
                self._verification_failed = True
                try:
                    blocked = self.call("verification_failed", **fields).get("blocked") is True
                except (TransportError, GcadError):
                    blocked = False
                note = "宿主已停写。" if blocked else "本客户端已停写，宿主停写状态未知。"
                return {**original, "ok": False, "code": "CLIENT_CHECK_FAILED",
                        "message": f"已提交，独立回读失败。{note}请保留现场。{exc}"}
        try:
            self.call("acknowledge", **fields)
        except (TransportError, GcadError) as exc:
            return {**original, "ok": False, "code": "RECEIPT_PENDING",
                    "message": f"已提交，回执未确认。请按原编号 {ref} 查询。{exc}"}
        self._uncertain = None
        return original

    def reconcile(self, reference_id, *, verify):
        """回到原文档后独立核实已提交结果，成功后显式确认。允许新激活序号。"""
        if not callable(verify):
            raise TypeError("必须提供独立回读函数。")
        with self._lock:
            if self._verification_failed:
                raise GcadError({"ok": False, "code": "WRITE_BLOCKED", "message": "独立复核失败，本会话已停写。"})
            if self._uncertain and self._uncertain[0] != reference_id:
                raise TransportError("请先核清未决写入。", self._uncertain[0], self.endpoint.session_id)
            request = make_request("request_status", sessionId=self.endpoint.session_id, referenceId=reference_id)
            result = self._send(request, recovery=True)
            if not result["ok"]:
                raise GcadError(result)
            original = result["data"].get("result")
            if not original or not original["ok"] or original["action"] not in _WRITE:
                raise GcadError({"ok": False, "code": "UNVERIFIED_COMMIT", "message": "未取得可核实的成功提交结果。"})
            state = self.call("status")
            if state.get("blocked") is True:
                raise GcadError({"ok": False, "code": "WRITE_BLOCKED", "message": "宿主已停写。"})
            try:
                target = _verified(state, self.endpoint.session_id, original["expectedPath"])
                if target["documentId"] != original["documentId"] or target["space"] != original["space"]:
                    raise ValueError("原文档已重开或空间发生变化。")
                if state.get("pendingWriteId") != reference_id and not (
                        self._uncertain and state.get("pendingWriteId") is None):
                    raise ValueError("待确认的写入编号与原请求不符。")
            except ValueError as exc:
                raise GcadError({"ok": False, "code": "UNVERIFIED_DOCUMENT", "message": str(exc)}) from exc
            self._bound = target.copy()
            self._uncertain = (reference_id, original["action"], {
                key: original[key] for key in ("sessionId", "documentId", "activationId", "expectedPath", "space")
            })

            def check(reply):
                verified = verify(reply)
                self.current(target["expectedPath"])
                return verified

            confirmed = self._confirm(original, check)
            if not confirmed["ok"]:
                raise GcadError(confirmed)
            return confirmed

    def call(self, action, *, request_id=None, timeout=None, **fields):
        result = self.send(make_request(action, request_id=request_id, **fields), timeout=timeout)
        if not result["ok"]:
            raise GcadError(result)
        return result["data"]

    def current(self, expected_path=None):
        """核对当前活动图和图层，并固定本任务文档。返回完整 status.data。"""
        return self._current(expected_path, replace=False)

    def rebind_current(self, expected_path=None):
        """显式开始新任务。核实失败时继续保留旧绑定。"""
        return self._current(expected_path, replace=True)

    def _current(self, expected_path, replace):
        with self._lock:
            if replace and self._uncertain:
                raise TransportError("先核清上次写入再开始新任务。", self._uncertain[0], self.endpoint.session_id)
            data = self.call("status")
            try:
                target = _verified(data, self.endpoint.session_id, expected_path)
                if self._bound is not None and self._bound != target and not replace:
                    raise ValueError("原文档、激活序号或空间已变化，旧任务失效。")
            except ValueError as exc:
                raise GcadError({"ok": False, "code": "UNVERIFIED_DOCUMENT", "message": str(exc),
                                 "processId": self.endpoint.pid, "sessionId": self.endpoint.session_id,
                                 "data": data}) from exc
            self._bound = target.copy()
            return data

    def bind(self, expected_path):
        return self.current(expected_path)["active"]

    def request_status(self, reference_id):
        return self.call("request_status", sessionId=self.endpoint.session_id, referenceId=reference_id)

    def cancel(self, reference_id):
        return self.call("cancel", sessionId=self.endpoint.session_id, referenceId=reference_id)
