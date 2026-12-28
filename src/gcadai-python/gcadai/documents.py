"""受控版 v2 显式切图与一次只读比对。不会搜索文件、自动重试或替代用户切图。"""

from contextlib import contextmanager
from pathlib import PureWindowsPath
from uuid import uuid4

from .client import GcadError, _same_path


def _path(value):
    path = str(value)
    p = PureWindowsPath(path)
    if not p.is_absolute() or p.suffix.lower() != ".dwg" or ".." in p.parts or str(p) != path:
        raise ValueError("请指定规范的 Windows DWG 完整路径。")
    return path


def _check(condition, message):
    if not condition:
        raise GcadError({"ok": False, "code": "UNVERIFIED_DOCUMENT", "message": message})


def _fields(active):
    t = active["target"]
    return {"document_id": t["documentId"], "if_revision": active["revision"],
            "space": "Model" if t["space"] == "model" else active["layout"]}


def _current(client, path, pinned=None):
    state = client.current(path)
    active = state["active"]
    _check(state.get("controlledWrite") is True and state.get("blocked") is False
           and state.get("pendingWriteId") is None and state.get("dispatchStalled") is False
           and active.get("quiescent") is True and active.get("editorQuiescent") is True
           and active.get("cmdNames") == active.get("command") == ""
           and type(active.get("dbmod")) is int and active["dbmod"] >= 0,
           "会话未授权、存在未决请求或 CAD 尚未空闲。")
    if pinned is not None:
        _check(all(active[k] == pinned[k] for k in
                   ("target", "dbmod", "revision", "layout", "isReadOnly")),
               "比对期间活动图或内容发生变化，已停止操作并保留现场。")
    return state


def _switch(client, active, path, method, *, document_id=None, switch_id=None, close=False):
    rid = uuid4().hex
    args = dict(_fields(active), if_dbmod=active["dbmod"], path=path)
    if document_id is not None:
        args["target_document_id"] = document_id
    if switch_id is not None:
        args.update(switch_id=switch_id, close_temporary=close)
    result = client.call("document", request_id=rid, method=method, target=active["target"], args=args)
    target = result.get("target") or {}
    opening = method == "open_read_only"
    _check(result.get("origin") == active["target"] and result.get("method") == method
           and result.get("switchId") == (switch_id or rid) and result.get("openedReadOnly") is opening
           and result.get("closedTemporary") is close and _same_path(target.get("expectedPath"), path)
           and (opening or target.get("documentId") == document_id)
           and target.get("documentId") != active["target"]["documentId"]
           and target.get("activationId", 0) > active["target"]["activationId"],
           "切图回执与目标不符，请核实活动图。")
    # Old requests and plans stay frozen. The new binding is independently checked before use.
    selected = client.rebind_current(path)["active"]
    _check(selected["target"] == target and selected["dbmod"] == result.get("dbmod")
           and selected["revision"] == result.get("revision")
           and (not opening or selected["isReadOnly"] is True),
           "切图后活动图、激活序号或修改标记不符，停止操作。")
    return result, selected


def _enter(client, source_path, path, opening):
    if _same_path(path, source_path):
        raise ValueError("需要两张不同的 DWG。")
    state = _current(client, source_path)
    candidates = [d for d in state["documents"] if _same_path(d["path"], path)]
    if opening:
        if candidates:
            raise ValueError("目标已打开，请显式选择已打开的文档。")
        method, doc_id = "open_read_only", None
    else:
        if len(candidates) != 1 or not candidates[0]["named"] or candidates[0]["active"]:
            raise ValueError("目标必须是清单中唯一匹配完整路径的非活动图。")
        method, doc_id = "activate_document", candidates[0]["documentId"]
    result, selected = _switch(client, state["active"], path, method, document_id=doc_id)
    return state["active"], result, selected


def select_document(client, source_path, path):
    """明确从 source_path 切至另一张已打开的图。返回独立复核后的 active，不自动切回。"""
    with client._lock:
        return _enter(client, _path(source_path), _path(path), False)[2]


class DocumentReader:
    """只提供只读查询。结果保留目标的会话、完整路径、文档编号和激活序号。"""

    def __init__(self, client, selected):
        self._client = client
        self._selected = selected

    @property
    def target(self):
        return self._selected["target"].copy()

    def read(self, method, args=None):
        params = _fields(self._selected)
        if args is not None:
            if not isinstance(args, dict) or params.keys() & args.keys():
                raise ValueError("请传入查询参数，不得覆盖文档、空间或版本。")
            params.update(args)
        data = self._client.call("read", target=self.target, method=method, args=params)
        _check(data.get("revision") == self._selected["revision"], "读取版本不符。")
        return {**data, "target": self.target}

    def query(self, handles=None):
        if self.target["space"] != "model":
            raise ValueError("query 仅支持模型空间。布局请使用 read。")
        fields = {} if handles is None else {"handles": list(handles)}
        data = self._client.call("query", target=self.target, **fields)
        _check(data.get("revision") == self._selected["revision"], "读取版本不符。")
        return {**data, "target": self.target}


@contextmanager
def comparing_document(client, source_path, path, *, open_read_only=False, close_temporary=False):
    """在指定图上比对，正常或异常退出均核对并恢复原图。用户另行切图时停止。"""
    source_path, path = _path(source_path), _path(path)
    if type(open_read_only) is not bool or type(close_temporary) is not bool:
        raise ValueError("只读打开和关闭授权须为布尔值。")
    if close_temporary and not open_read_only:
        raise ValueError("已打开文档不允许自动关闭。")
    with client._lock:
        original, receipt, selected = _enter(client, source_path, path, open_read_only)
    try:
        yield DocumentReader(client, selected)
    finally:
        with client._lock:
            current = _current(client, path, selected)["active"]
            _, restored = _switch(client, current, source_path, "restore_document",
                                  document_id=original["target"]["documentId"],
                                  switch_id=receipt["switchId"], close=close_temporary)
            _check(all(restored[k] == original[k] for k in ("dbmod", "layout", "isReadOnly"))
                   and restored["revision"] == receipt["originRevision"] >= original["revision"]
                   and restored["target"]["space"] == original["target"]["space"],
                   "已返回原文档，但其状态发生变化。")
