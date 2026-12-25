"""Synchronous client. Use a separate connection for cancellation or status while busy."""

import json
import threading
from uuid import uuid4

from .transport import Pipe, TransportError, endpoints


class GcadError(Exception):
    def __init__(self, response):
        self.response = response
        super().__init__(f"{response.get('code')} {response.get('message')}")


def make_request(action, *, request_id=None, **fields):
    if {"requestId", "version", "action"}.intersection(fields):
        raise ValueError("协议字段重复。")
    return {"version": 1, "requestId": request_id or uuid4().hex, "action": action, **fields}


def discover(timeout=9):
    """Discover every candidate explicitly, including failed handshakes."""
    found = []
    for endpoint in endpoints():
        with Client(endpoint, timeout=timeout) as client:
            try:
                found.append(client.send(make_request("discover")))
            except TransportError as exc:
                found.append({"ok": False, "processId": endpoint.pid, "sessionId": endpoint.session_id,
                              "code": "TRANSPORT", "message": str(exc)})
    return found


class Client:
    def __init__(self, endpoint, *, timeout=12):
        self.endpoint = endpoint
        self.timeout = timeout
        self._pipe = Pipe(endpoint)
        self._lock = threading.RLock()
        self._uncertain = None

    @classmethod
    def connect(cls, *, pid=None, session_id=None, timeout=12):
        choices = [item for item in endpoints() if (pid is None or item.pid == pid)
                   and (session_id is None or item.session_id == session_id)]
        if len(choices) != 1:
            raise TransportError(f"发现 {len(choices)} 个匹配端点。请核对插件加载状态、PID 与会话。")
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
        self._pipe.close()

    def send(self, request, *, timeout=None, verify=None):
        """Never retry a write. Acknowledge a received commit with its original receipt."""
        if not isinstance(request, dict) or not isinstance(request.get("requestId"), str):
            raise ValueError("请求必须提供字符串 requestId。")
        body = json.dumps(request, ensure_ascii=False, separators=(",", ":"), allow_nan=False).encode("utf-8")
        with self._lock:
            if self._uncertain and request.get("action") in ("validate", "apply", "undo"):
                raise TransportError("上次写入结果未核清，请先按原编号查询。",
                                     self._uncertain, self.endpoint.session_id)
            try:
                raw = self._pipe.exchange(body, self.timeout if timeout is None else timeout)
                result = json.loads(raw.decode("utf-8"))
                if (not isinstance(result, dict) or result.get("version") != 1
                        or result.get("channel") != "dotnet" or result.get("processId") != self.endpoint.pid
                        or result.get("sessionId") != self.endpoint.session_id
                        or result.get("requestId") != request["requestId"]
                        or result.get("action") != request.get("action")
                        or not isinstance(result.get("ok"), bool)
                        or (result.get("ok") and request.get("action") in ("apply", "undo")
                            and (result.get("committed") is not True or result.get("saved") is not False))):
                    raise OSError("响应编号、操作、会话或协议不匹配。")
            except (EOFError, OSError, UnicodeError, json.JSONDecodeError) as exc:
                self.close()
                if request.get("action") in ("apply", "undo"):
                    self._uncertain = request["requestId"]
                raise TransportError(f"连接异常，未自动重发。{exc}", request["requestId"],
                                     self.endpoint.session_id) from exc
            original = result
            if result["ok"] and request.get("action") == "request_status":
                original = result["data"]["result"]
                if original is None:
                    return result
                if (original.get("requestId") != request.get("referenceId")
                        or original.get("sessionId") != self.endpoint.session_id):
                    raise TransportError("原请求的身份不符。", request.get("referenceId"), self.endpoint.session_id)
                if original["requestId"] == self._uncertain and original["committed"] is False:
                    self._uncertain = None
            if original["ok"] and original["action"] in ("apply", "undo"):
                ref = original["requestId"]
                receipt = original.pop("receipt", None)
                if verify is not None and request["action"] in ("apply", "undo"):
                    self._uncertain = ref
                    try:
                        verify(original)
                    except Exception as exc:
                        return {**original, "ok": False, "code": "CLIENT_CHECK_FAILED",
                                "message": f"已提交，独立回读失败。已暂停写入，保留现场。{exc}"}
                try:
                    if not receipt or original.get("committed") is not True:
                        raise TransportError("原提交结果缺少有效回执。")
                    self.call("acknowledge", sessionId=self.endpoint.session_id,
                              referenceId=ref, receipt=receipt)
                    if self._uncertain == ref:
                        self._uncertain = None
                except (TransportError, GcadError) as exc:
                    self._uncertain = ref
                    return {**result, "ok": False, "code": "RECEIPT_PENDING",
                            "message": f"收到已提交结果，但回执核对失败。请保留现场并按原编号查询。{exc}"}
            return result

    def call(self, action, *, request_id=None, timeout=None, **fields):
        result = self.send(make_request(action, request_id=request_id, **fields), timeout=timeout)
        if not result["ok"]:
            raise GcadError(result)
        return result["data"]

    def bind(self, expected_path):
        """Refuse implicit binding, including a matching name in a different directory."""
        data = self.call("status")
        active = data.get("active")
        if not active or active["documentCount"] != 1 or not active["isActive"]:
            raise ValueError("专用测试图不是唯一活动图。")
        target = active["target"]
        if (target["sessionId"] != self.endpoint.session_id or target["space"] != "model"
                or target["expectedPath"].casefold() != str(expected_path).casefold()):
            raise ValueError("会话、模型空间或图纸完整路径不符。")
        return active

    def request_status(self, reference_id):
        return self.call("request_status", sessionId=self.endpoint.session_id, referenceId=reference_id)

    def cancel(self, reference_id):
        return self.call("cancel", sessionId=self.endpoint.session_id, referenceId=reference_id)
