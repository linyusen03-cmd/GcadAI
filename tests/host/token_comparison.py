"""离线复算 ext02 的 100 圆语料。没有 CAD 入口，stdio 只发初始化与工具清单。"""

import argparse
import hashlib
import json
import math
import os
from pathlib import Path
import subprocess
import sys
from uuid import uuid4

ROOT = Path(__file__).resolve().parents[2]
RUNS = ROOT / "reports/runs"
TOOLS = ROOT / "artifacts/token-tools"
URL = "https://openaipublic.blob.core.windows.net/encodings/o200k_base.tiktoken"
VOCAB = "446a9538cb6c348e3516120d7c08b09f57c36495e2acfffe59a5bf8b0cfb1a2d"
sys.path.insert(0, str(ROOT / "src/gcadai-python"))
from gcadai.presentation import encode, pack, present, unpack


def require(condition, reason):
    if not condition:
        raise ValueError(reason)


def sha(data):
    return hashlib.sha256(data).hexdigest()


def tokenizer():
    cache = TOOLS / "cache"
    vocab = cache / hashlib.sha1(URL.encode()).hexdigest()
    require(vocab.is_file() and sha(vocab.read_bytes()) == VOCAB, "本地 o200k_base 词表缺失或摘要不符。")
    os.environ["TIKTOKEN_CACHE_DIR"] = str(cache)
    sys.path.insert(0, str(TOOLS / "lib"))
    import tiktoken
    require(tiktoken.__version__ == "0.14.0", "需要项目本地 tiktoken 0.14.0。")
    enc = tiktoken.get_encoding("o200k_base")
    return lambda obj: len(enc.encode_ordinary(encode(obj).decode("utf-8")))


def definitions():
    # 没有 tools/call、写入范围或端点参数，子进程不会发现或连接 CAD。
    messages = [
        {"jsonrpc": "2.0", "id": 1, "method": "initialize", "params": {
            "protocolVersion": "2025-11-25", "capabilities": {},
            "clientInfo": {"name": "token-comparison", "version": "1"}}},
        {"jsonrpc": "2.0", "method": "notifications/initialized"},
        {"jsonrpc": "2.0", "id": 2, "method": "tools/list"},
    ]
    out = subprocess.run([sys.executable, "-I", "-S", "-B", "-X", "utf8",
                          str(ROOT / "adapters/gcadai-mcp/server.py")],
                         input=b"".join(encode(m) + b"\n" for m in messages),
                         capture_output=True, timeout=15, check=True)
    init, listing = map(json.loads, out.stdout.splitlines())
    require(init["id"] == 1 and listing["id"] == 2, "stdio 握手失败。")
    return listing["result"]["tools"]


def checked_sources(geometry, mcp):
    expected = ROOT / "sandbox/m2/ext02/A/同名测试.dwg"
    status = geometry["status"][0]
    active = status["active"]
    target = active["target"]
    cap = geometry["capabilities"][0]
    require(cap["sandboxOnly"] and not cap["inspectionOnly"] and not cap["blocked"]
            and str(expected) == target["expectedPath"] == status["activeDatabasePath"]
            and str(expected) in cap["testPaths"] and target["space"] == "model"
            and active["isActive"] and active["writeEnabled"] and active["cmdActive"] == 0
            and active["insunits"] == 4 and active["unit"] == "mm" and target["activationId"] > 0,
            "记录不属于目标测试副本或原始授权范围。")
    commits = [r["result"] for r in geometry["commit"]]
    pid = commits[0]["processId"]
    session = target["sessionId"]
    base = dict(pid=pid, session_id=session, activation_id=target["activationId"],
                document_id=target["documentId"], expected_path=str(expected))
    for req, pre, reply, name in zip(geometry["pending"], geometry["preview"], commits,
                                     ("create_entities_batch", "update_entities_batch"), strict=True):
        receipt = reply["data"]["receipt"]
        require(req["target"] == target and req["method"] == name and req["id"] == reply["requestId"]
                and all(reply[k] == v for k, v in target.items()) and reply["processId"] == pid
                and reply["ok"] and reply["committed"] and not reply["saved"] and reply["data"]["verified"]
                and receipt["plan_id"] == pre["result"]["validationId"] and receipt["count"] == 100
                and pre["result"]["preview"]["dry_run"] and not pre["result"]["preview"]["committed"]
                and "receipt" not in reply, "原始预检与提交未通过一致性检查。")
    undo = geometry["undo"][0]
    require(undo["data"]["referenceId"] == commits[1]["requestId"] and undo["data"]["verified"]
            and undo["data"]["undone"] and all(undo[k] == v for k, v in target.items())
            and geometry["stale"][0]["code"] == "STALE_READ" and len(geometry["pass"]) == 1,
            "未找到原更新的撤销或旧版本拒绝证据。")
    original = geometry["original"][0]
    circles = original["entities"]
    handles = [c["handle"] for c in circles]
    require(original == geometry["restored"][0] and original["count"] == len(set(handles)) == 100
            and len(circles) == 100 and len({c["etag"] for c in circles}) == 100
            and all(r["data"]["receipt"]["handles"] == handles for r in commits),
            "句柄、对象指纹、顺序或撤销后状态不一致。")
    native = [s["result"]["model"] for s in geometry["lab.status"]]
    require([s["count"] for s in native] == [0, 100, 100]
            and native[1]["entities"] == native[2]["entities"], "独立核查未恢复初始 100 圆。")
    features = {r["handle"]: r["feature"] for r in native[1]["entities"]}
    for i, c in enumerate(circles):
        feature = features[c["handle"]]
        require(c["layer"] == "0" and c["type"] == "Circle"
                and c["center"] == feature["center"] == [500 * (i % 10), 500 * (i // 10), 0]
                and c["radius"] == feature["radius"] == 100 + 10 * (i % 3), "原生数据与圆语料不一致。")
    stats = geometry["stats"][0]["stats"]
    radii = [c["radius"] for c in circles]
    outside = [{"handle": c["handle"], "value": c["radius"]} for c in circles if not 100 <= c["radius"] <= 110]
    require([stats[k] for k in ("min", "max", "sum", "mean", "valid", "missing", "outside", "omitted")]
            == [min(radii), max(radii), math.fsum(radii), math.fsum(radii)/100, 100, 0, len(outside), 30]
            and stats["exceptions"] == outside[:3] and stats["range"] == [100, 110], "半径统计不符。")
    verify = geometry["verify"][0]
    require(verify["ok"] and verify["checked"] == verify["passed"] == 100 and verify["failed"] == 0
            and not verify["results"], "创建后独立核验不符。")
    for record in mcp[2:]:
        sent, reply = record["sent"], record["reply"]
        args, result = sent["params"]["arguments"], reply["result"]
        require(sent["method"] == "tools/call" and sent["id"] == reply["id"]
                and args["pid"] == pid and args["session_id"] == session
                and json.loads(result["content"][0]["text"]) == result["structuredContent"],
                "原始 MCP 路由或双份输出不一致。")
        for item in (args, result["structuredContent"].get("binding", {})):
            if "document_id" in item:
                require(item.items() >= {**base, "expected_insunits": 4,
                                         "if_revision": undo["data"]["revision"]}.items(), "MCP 目标或版本不符。")
    raw = [r["reply"]["result"].get("structuredContent") for r in mcp]
    require(raw[2]["capabilities"] == cap and raw[2]["adapter_read_only"]
            and raw[6]["result"]["stats"] == stats and raw[8]["result"]["passed"] == 8
            and raw[9]["code"] == "READ_ONLY", "MCP 只读结果不符。")
    return base, circles, commits


def measurement(tokens, payload, reply):
    a, b = tokens(payload), tokens(reply)
    return {"input": a, "output": b, "total": a + b,
            "input_sha256": sha(encode(payload)), "output_sha256": sha(encode(reply))}


def total(costs):
    rows = list(costs)
    sums = {key: sum(row[key] for row in rows) for key in ("input", "output", "total")}
    require(sums["total"] == sums["input"] + sums["output"] and min(sums.values()) > 0, "计数不闭合。")
    return sums


def workflow(tokens, g, base, circles, commits, slim):
    costs = {}
    route = dict(pid=base["pid"], session_id=base["session_id"])
    status = g["status"][0]
    start = status["active"]["revision"]
    created = commits[0]["data"]["revision"]
    require([p["result"]["revision"] for p in g["preview"]] == [start, created], "预检版本不符。")

    def bind(revision):
        return {**base, "if_revision": revision, "expected_insunits": 4}

    def count(label, name, args, reply):
        costs[label] = measurement(tokens, {"name": name, "arguments": args}, reply)

    def query(label, args, result, mode="full", method="query_entities"):
        out = mode if slim else "full"
        view = present(result, out)
        if "clientSummary" in view:
            view["clientSummary"]["details"] = "以原绑定、相同筛选和分页条件重新调用，output=full。"
        if out == "compact":
            require(unpack(view["entities"]) == result["entities"], "列式结果未能无损还原。")
        extra = {"output": out} if out != "full" else {}
        count(label, method, {**bind(created), **args, **extra},
              {"binding": bind(created), "revision": created, "result": view})

    def batch(index, label, method, key, items, packed):
        preview = g["preview"][index]["result"]
        binding = bind(preview["revision"])
        reply = commits[index]
        require(unpack(packed) == items, "列式输入与原始参数不一致。")
        output = {"output": "summary"} if slim else {}
        count(label + "_preview", method, {**binding, key: packed if slim else items, **output},
              {"binding": binding, "dry_run": True, "reuse_plan": True, "plan_id": preview["validationId"],
               "requestId": reply["requestId"], "preview": preview["preview"]})
        if slim:
            receipt = reply["data"]["receipt"].copy()
            receipt["handles_sample"] = receipt.pop("handles")[:8]
            receipt["handles_omitted"] = 92
            receipt["details"] = "用原会话和原提交 requestId 查询 request_status。"
            reply = {**reply, "data": {**reply["data"], "receipt": receipt}}
        count(label + "_commit", method, {**binding, "dry_run": False, "reuse_plan": True,
              "plan_id": preview["validationId"], **output}, reply)

    def projection(keys):
        return {**g["original"][0], "entities": [{k: v for k, v in row.items() if k in keys}
                                                 for row in circles]}

    count("ping", "ping", route, {**route, "capabilities": g["capabilities"][0], "adapter_read_only": False})
    doc_args = {**route, "expected_path": base["expected_path"]}
    if slim:
        doc_args["output"] = "summary"
        status = {k: status[k] for k in ("active", "summary", "activeDatabasePath")}
    count("document", "get_active_document", doc_args, {"binding": bind(start), "data": status})
    entities = [{k: c[k] for k in ("type", "layer", "center", "radius")} for c in circles]
    batch(0, "create", "create_entities_batch", "entities", entities, pack(entities))
    filters = {"types": ["Circle"], "layers": ["0"]}
    query("count", {**filters, "count_only": True}, {**g["original"][0], "entities": []})
    keys = ["handle", "center", "radius", "layer"]
    query("four_fields", {**filters, "fields": keys}, projection([*keys, "type"]), "compact")
    if slim:
        query("radius_stats", {**filters, "stats": {"field": "radius", "range": [100, 110],
              "sample_limit": 3}}, g["stats"][0], "summary")
    else:
        query("radius_stats", {**filters, "fields": ["radius"]}, projection(["handle", "type", "radius"]))
    query("read_etags", {**filters, "fields": ["etag"]}, projection(["handle", "type", "etag"]), "compact")
    updates = [dict(handle=c["handle"], etag=c["etag"], set={"radius": 125}) for c in circles]
    require(all(item["radius"] == 125 for item in g["preview"][1]["result"]["preview"]["sample"]),
            "更新预演与目标半径不符。")
    batch(1, "update", "update_entities_batch", "updates", updates,
          {"columns": ["handle", "etag"], "common": {"set": {"radius": 125}},
           "rows": [[c["handle"], c["etag"]] for c in circles]})
    checks = [{"handle": c["handle"], "expect": spec} for c, spec in zip(circles, entities, strict=True)]
    packed = {"columns": ["handle", "expect"], "rows": [[r["handle"], r["expect"]] for r in checks]}
    require(unpack(packed) == checks, "核验范围不符。")
    query("verify_failures", {"checks": packed if slim else checks, "failures_only": True},
          g["verify"][0], method="verify_entities")
    return {"calls": costs, "workflow": total(costs.values())}


def compare(geometry, mcp):
    tokens = tokenizer()
    g = {}
    for line in geometry.read_text(encoding="utf-8-sig").splitlines():
        event = json.loads(line)
        g.setdefault(event["stage"], []).append(event["data"])
    log = json.loads(mcp.read_text(encoding="utf-8-sig"))
    base, circles, commits = checked_sources(g, log)
    tools = log[1]["reply"]["result"]["tools"]
    require(len(tools) == 8 and tools == definitions(), "当前本地工具定义与现场记录不一致。")
    observed = {}
    for i, record in enumerate(log[2:], 1):
        params = record["sent"]["params"]
        reply = record["reply"]["result"]
        label = f"{i:02d}_" + params["name"]
        observed[label] = {**measurement(tokens, params, reply["structuredContent"]), "is_error": reply["isError"]}
    full, slim = [workflow(tokens, g, base, circles, commits, flag) for flag in (False, True)]
    schema_cost = tokens(tools)
    for profile in (full, slim):
        profile["tool_definitions"] = schema_cost
        profile["with_tools"] = schema_cost + profile["workflow"]["total"]
    savings = {k: round(100 * (1 - slim["workflow"][k] / full["workflow"][k]), 2)
               for k in ("input", "output", "total")}
    savings["with_tools"] = round(100 * (1 - slim["with_tools"] / full["with_tools"]), 2)
    success = total(r for r in observed.values() if not r["is_error"])
    all_calls = total(observed.values())
    require(len(observed) == 9 and [r["is_error"] for r in observed.values()].count(True) == 1
            and all(all_calls[k] == success[k] + observed["08_create_entities_batch"][k] for k in success),
            "现场成功调用和拒绝调用计数不符。")
    return {"format": 2, "encoding": "o200k_base", "tokenizer": "tiktoken 0.14.0", "vocab_sha256": VOCAB,
            "sources": {p.name: sha(p.read_bytes()) for p in (geometry, mcp, Path(__file__))},
            "tools_sha256": sha(encode(tools)), "n": 100, "geometry": "ext02/A, layer 0, spacing 500 mm",
            "checks": {"original_count": 100, "sum": 10990, "outside": 33, "verified_before_update": 100,
                       "updated": 100, "restored_after_update_undo": 100, "create_undo_recorded": False},
            "observed_mcp": {"calls": observed, "all_calls_including_denial": all_calls, "success_only": success},
            "comparison": "Offline paired representations, not live A/B. Both use frozen short commits. "
                          "Verification is the recorded post-create check, not an invented post-update response.",
            "projected_full": full, "projected_efficient": slim, "projected_savings_percent": savings}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--geometry", default="geometry-ext02-circles-8cf2cba873d04b6f89046dde46f3194b.jsonl")
    parser.add_argument("--mcp", default="mcp-ext02-1261d489f28949828e5d3ee3f328e525.json")
    parser.add_argument("--check", help="复算已有报告，只接受 reports/runs 下的文件名。")
    args = parser.parse_args()

    def source(name, prefix, suffix):
        path = RUNS / name
        require(path.resolve().parent == RUNS.resolve() and path.name == name and name.startswith(prefix)
                and name.endswith(suffix), "只允许项目内指定类型的报告文件。")
        return path

    result = compare(source(args.geometry, "geometry-ext02-circles-", ".jsonl"),
                     source(args.mcp, "mcp-ext02-", ".json"))
    if args.check:
        path = source(args.check, "token-", ".json")
        require(result == json.loads(path.read_text(encoding="utf-8")), "报告与复算不符。")
    else:
        path = RUNS / ("token-ext02-" + uuid4().hex + ".json")
        with path.open("x", encoding="utf-8", newline="\n") as f:
            json.dump(result, f, ensure_ascii=False, indent=2, allow_nan=False)
            f.write("\n")
    print(path.name, result["projected_full"]["workflow"], result["projected_efficient"]["workflow"],
          result["projected_full"]["tool_definitions"], result["projected_savings_percent"])


if __name__ == "__main__":
    main()
