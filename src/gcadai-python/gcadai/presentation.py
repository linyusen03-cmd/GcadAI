"""客户端列式参数与结果展示。保持 v2 管道上的参数为普通 JSON 数组。"""

import json

from .transport import MAX_FRAME


MODES = ("full", "compact", "summary")
_INPUT = {"create_entities_batch": "entities", "update_entities_batch": "updates", "verify_entities": "checks"}
_TABLES = ("layers", "entities", "results", "attributes", "blocks", "items", "rows")
_SAMPLE = 8


def encode(value):
    return json.dumps(value, ensure_ascii=False, separators=(",", ":"), allow_nan=False).encode("utf-8")


def pack(rows):
    """只对字段集合相同的对象行压缩，共享值保留 JSON 类型和浮点符号。"""
    if not isinstance(rows, list) or len(rows) < 2 or not all(isinstance(r, dict) for r in rows):
        return rows
    first = rows[0]
    if not first or any(r.keys() != first.keys() for r in rows):
        return rows
    common, columns = {}, []
    for key, value in first.items():
        if value is None or type(value) in (str, bool, int, float):
            literal = encode(value)
            if all(encode(r[key]) == literal for r in rows[1:]):
                common[key] = value
                continue
        columns.append(key)
    # 至少保留一列，重复的整行也能按同一规则还原。
    if not columns:
        columns.append(next(iter(common)))
        del common[columns[0]]
    table = {"columns": columns, "rows": [[r[k] for k in columns] for r in rows]}
    if common:
        table["common"] = common
    return table if len(encode(table)) < len(encode(rows)) else rows


def unpack(value):
    """还原列式行。禁止重名、宽度不同、公共字段覆盖和超大展开。"""
    if isinstance(value, list):
        return value
    if not isinstance(value, dict) or value.keys() - {"columns", "rows", "common"}:
        raise ValueError("列式参数仅允许 columns、rows 和可选 common。")
    columns, rows, common = value.get("columns"), value.get("rows"), value.get("common", {})
    if (not isinstance(columns, list) or not columns or not isinstance(rows, list)
            or not isinstance(common, dict) or not all(isinstance(k, str) and k for k in (*columns, *common))
            or len(set(columns)) != len(columns) or not set(columns).isdisjoint(common)):
        raise ValueError("列名须为非空字符串且不得重复或覆盖公共字段。")
    expanded, size = [], 2
    for row in rows:
        if not isinstance(row, list) or len(row) != len(columns):
            raise ValueError("列式行宽与列名数量不一致。")
        item = {**common, **dict(zip(columns, row, strict=True))}
        size += len(encode(item)) + int(bool(expanded))
        if size > MAX_FRAME:
            raise ValueError("展开的批次已超过单帧上限，未发送或拆分。")
        expanded.append(item)
    return expanded


def expand_rows(method, args):
    """只展开约定的批量字段，不更改原始参数。"""
    key = _INPUT.get(method)
    if key is None or key not in args:
        return args
    rows = unpack(args[key])
    if not rows or not all(isinstance(r, dict) and r for r in rows):
        raise ValueError(f"{key} 需要非空对象行。")
    if method == "create_entities_batch" and any(
            "layer" in row and (not isinstance(row["layer"], str) or not 1 <= len(row["layer"]) <= 255)
            for row in rows):
        raise ValueError("图层名称长度应为 1～255 个字符。")
    return {**args, key: rows}


def present(result, output):
    """只投影读结果。保留服务端计数、分页游标、异常、缺测和状态字段。"""
    if output not in MODES:
        raise ValueError("output 仅允许 full、compact 或 summary。")
    if output == "full":
        return result
    view = result.copy()
    tables = {k: result[k] for k in _TABLES if isinstance(result.get(k), list)}
    if output == "compact":
        for key, rows in tables.items():
            view[key] = pack(rows)
        return view

    samples = {}
    for key, rows in tables.items():
        del view[key]
        sample = rows[:_SAMPLE]
        if key == "results" and rows and all(isinstance(r, dict) and "ok" in r for r in rows):
            sample = [r for r in rows if r["ok"] is not True][:_SAMPLE]
        samples[key] = {"returned": len(rows), "sample": sample, "omitted": len(rows) - len(sample)}
    if samples:
        view["clientSummary"] = {"tables": samples, "details": "ops.last_read['result']"}
    return view
