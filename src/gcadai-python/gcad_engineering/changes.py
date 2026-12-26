"""按明确的句柄、原值和已批准范围构造工程修改预检。"""

from .session import Drawing


def _read_tags(attributes, expected):
    result = {}
    for tag in expected:
        matches = [a for a in attributes if a["tag"].casefold() == tag.casefold()]
        if len(matches) != 1 or matches[0].get("multiline"):
            raise ValueError(f"属性 {tag} 缺失、重名或为多行。")
        result[tag] = matches[0]["text"]
    return result


def preview_changes(drawing: Drawing, changes, *, allowed_handles):
    """仅按明确清单复核。容量、编号、边界和色号均需调用方给出。"""
    if not changes:
        raise ValueError("缺少变更清单。")
    allowed = {h.upper() for h in allowed_handles}
    requested = {}
    fields = set()
    for item in changes:
        handle = item["handle"].upper()
        if handle in requested or handle not in allowed:
            raise ValueError(f"句柄 {handle} 重复或未获准。")
        before, after = item["before"], item["after"]
        if (not before or before.keys() != after.keys()
                or before.keys() - {"attributes", "text", "layer", "color_index", "vertices"}):
            raise ValueError(f"{handle} 的变更字段缺少原值或超出支持范围。")
        if "attributes" in before and (not before["attributes"]
                or before["attributes"].keys() != after["attributes"].keys()):
            raise ValueError("属性变更须显式指定相同的原标签和目标标签。")
        requested[handle] = item
        fields.update(before)
    rows = drawing.entities(handles=list(requested), fields=["etag", *sorted(fields)])
    if {r["handle"].upper() for r in rows} != set(requested):
        raise ValueError("未读全清单中的目标。")
    updates = []
    for row in rows:
        h = row["handle"].upper()
        item = requested[h]
        for key, expected in item["before"].items():
            value = _read_tags(row["attributes"], expected) if key == "attributes" else row[key]
            if value != expected:
                raise ValueError(f"{h} 的 {key} 已改变，请核对原值。")
        updates.append({"handle": h, "etag": row["etag"], "set": item["after"]})
    return drawing.validate("update_entities_batch", {"updates": updates})
