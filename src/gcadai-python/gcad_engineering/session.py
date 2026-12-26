"""工程数据读取使用固定的 v2 进程、活动图、空间、单位和变化序号。"""

from gcadai.operations import Operations


class Drawing(Operations):
    @property
    def insunits(self):
        return self._units[0]

    def assert_current(self):
        active = self._client.current(self._target["expectedPath"])["active"]
        self._check_revision(active)
        if (active["target"] != self._target or self._client.endpoint != self._endpoint
                or (active["insunits"], active["unit"]) != self._units):
            raise ValueError("接入目标或单位改变，原数据不可继续使用。")

    def refreshed(self):
        fresh = Drawing(self._client, self._target["expectedPath"])
        if (fresh._target, fresh._units, fresh._endpoint) != (self._target, self._units, self._endpoint):
            raise ValueError("提交后目标或单位改变，暂停写入。")
        return fresh

    def result(self, method, **args):
        data = self.read(method, args)["result"]
        if (data.get("document_id") != self._target["documentId"] or data.get("space") != "Model"
                or data.get("insunits") != self.insunits):
            raise ValueError("读取结果的图纸、空间或单位与原绑定不一致。")
        return data

    def _pages(self, method, page_size, filters):
        if {"count_only", "offset", "limit", "selection_id"}.intersection(filters):
            raise ValueError("工程端统一管理分页和选区标识。")
        args = {**filters, "limit": page_size}
        seen, rows = set(), []
        count = stamp = None
        while True:
            page = self.result(method, **args, offset=len(rows))
            if page.get("missing_in_space") or (page.get("unavailable_bounds") and "bbox" in filters):
                raise ValueError("存在缺失句柄或不可用的范围，请核查原数据。")
            if count is None:
                count = page["count"]
            if page["count"] != count or page["offset"] != len(rows):
                raise ValueError("分页总数或偏移发生变化。")
            if method == "get_selection":
                if stamp is None:
                    stamp = page["selection_id"]
                    args["selection_id"] = stamp
                if not stamp or page["selection_id"] != stamp or page["selection_status"] != "OK":
                    raise ValueError("预选集为空、不可用或已变化。")
            for item in page["entities"]:
                key = item["handle"].upper()
                if not key or key in seen:
                    raise ValueError("结果中的句柄为空或重复。")
                seen.add(key)
                rows.append(item)
            if page["next_offset"] is None:
                if len(rows) != count:
                    raise ValueError("返回行数与总数不一致。")
                self.assert_current()
                return stamp, rows
            if not page["entities"] or page["next_offset"] != len(rows) or len(rows) >= count:
                raise ValueError("分页游标未按实际返回行数推进。")

    def entities(self, *, page_size=128, **filters):
        return self._pages("query_entities", page_size, filters)[1]

    def selected(self, *, fields, page_size=128):
        return self._pages("get_selection", page_size, {"fields": fields})
