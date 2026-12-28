# T01～T03　原生表格读取、建表与模板修订

适用浩辰 CAD 2026 和协议 v2。目标是原生 `Table` 图元。用直线和文字拼成的表、块内嵌表、OLE 工作表均不在这组接口的寻址范围内。一次操作只处理当前空间的一张表，默认不存盘。

## 先核对图纸和空间

以下示例中的 `cad` 是已按进程和会话选定的 [Python 客户端](python-sdk.md)，`dwg` 为已确认的 DWG 完整路径。先查 `cad.call("capabilities")` 和 `cad.current(dwg)["active"]`。读写均绑定当前图纸、激活序号、内容版本及空间。模型空间用 `Model`，纸空间用实际布局名。操作布局前退出浮动视口，确认 `CVPORT=1`。方法不会代为切图或换布局。

| 方法 | 用途 | 预检前需核对 |
|---|---|---|
| `read_table` | 按句柄读取整表或矩形窗口 | `capabilities.methods` 中包含该方法，句柄属于当前空间 |
| `create_table` | 按文字矩阵建表 | 目标图层、插入点、表样式、行高与列宽 |
| `update_table` | 修订现有表 | 原表 `handle`、整表 `etag`、目标格原文 |
| `copy_table` | 原生复制、重新定位并按需修订副本 | 原表 `handle`、整表 `etag`、不同于原位置的新插入点 |
| `trim_table` | 删除明确指定的连续空尾列 | 单列在 `capabilities.approvalMethods`，每次提交须另行授权 |

写入要求图纸完整打开、可写、单位为毫米或米且具备撤销条件。模型空间核对 `writeEnabled`，纸空间核对 `tableWriteEnabled` 和 `layout`。SDK 负责传入 `document_id`、`space`、`if_revision` 和写入所需的 `expected_insunits`。以下预检示例彼此独立。发起新预检会替换旧计划。

## T01　读取单元格

先按当前图纸和布局确认表格，可用 `query_entities` 筛选 `types=["Table"]`，按位置、尺寸和内容核实后选定 `handle`。不同空间即使插入点相同也必须分别寻址。

```python
from gcadai.operations import Operations

op = Operations(cad, dwg)
table = op.read("read_table", {"handle": handle})["result"]
part = op.read("read_table", {
    "handle": handle,
    "table_range": {"row": 2, "column": 1, "rows": 1, "columns": 2},
})["result"]
texts = {(cell["row"], cell["column"]): cell["text"] for cell in part["cells"]}
```

所有行列号从 **0** 开始。上例读取第 3 行的第 2、3 列，返回的地址仍为 `(2, 1)`、`(2, 2)`。`table_range` 的后两项是数量。合并范围使用 `[上行, 左列, 下行, 右列]`，两端均包含。例如 `[0, 0, 0, 3]` 表示首行前四格。

| 返回字段 | 读法 |
|---|---|
| `document_id`、`space`、`handle`、`insunits` | 同时保留图纸、空间、对象和单位。句柄不能跨图复用 |
| `position`、`rotation`、`direction`、`normal` | WCS 三维插入点、旋转角度、方向与法向。尺寸值使用图纸单位 |
| `rows`、`columns`、`row_heights`、`column_widths`、`merges` | 行列总数、逐行高度、逐列宽度及合并区域 |
| `cells` | 按行排列的一维列表。每项含 `row`、`column`、原始 `text`、`empty`、`merged` 和适用时的 `merge_range` |
| 单元格格式 | `style` 为单元格样式，`text_style` 为可解析的文字样式，另有 `height`、`alignment`、`data_type`、`unit_type`、`data_format`、颜色和四边 `borders` |
| 单元格状态 | `linked`、`editable`、`format_editable`、`content_types`、`content_count`、`has_formula`。合并覆盖格可显示空串，须先检查合并区域 |
| `etag` | 专用表格方法的整表摘要，包含地址、文字、格式、边框及图纸空间信息。不能与普通图元摘要互换 |

每个读取窗口最多 10,000 格。整表不超过此限时，即便只请求一个窗口，插件也核对整张表，返回整表尺寸数组、合并清单和同一整表摘要。超过此限时按窗口读取，尺寸数组对应窗口，合并清单限窗口涉及的区域，不返回写入用 `etag`。不要把局部空值当作整列为空的证明。

## T02　建表和排版

```python
spec = {
    "layer": "0", "position": [0, 100, 0],
    "row_heights": [16, 13, 15, 15],
    "column_widths": [48, 33, 38, 32, 30, 30],
    "cells": [
        ["支架材料表", "", "", "", "", ""],
        ["构件", "规格", "数量", "单位", "", ""],
        ["立柱", "Q355C", "2", "件", "", ""],
        ["斜梁", "Q235B", "1", "件", "", ""],
    ],
    "merges": [[0, 0, 0, 3]],
    "formats": [
        {"row": 0, "column": 0, "height": 5,
         "alignment": "MiddleCenter", "text_style": "Standard"},
        {"row": 2, "column": 2, "height": 3.5, "alignment": "MiddleRight"},
    ],
}
op = Operations(cad, dwg)
plan = op.validate("create_table", spec)
```

文字矩阵须为矩形，单元格一律传字符串，空单元格用空串表示。新表限 1～1000 行、1～128 列，合计不超过 10,000 格。省略 `table_style` 时采用图中当前表样式。显式指定时使用现有本地表样式。按请求调整模板自带的合并标题，最终核对实际合并范围。

预检应显示 `dry_run=true`、`committed=false`、`affected_count=1`。核对 `changes`、目标位置、行列及样式后，使用同一 `op` 提交。示例中的 `ref` 是调用方在提交前已记录的唯一请求编号。

```python
reply = op.apply(plan["validationId"], request_id=ref)
if not (reply["ok"] and reply["committed"] and reply["data"]["verified"]
        and reply["saved"] is False):
    raise RuntimeError("停止写入，按原请求编号核实结果")
receipt = reply["data"]["receipt"]
op = Operations(cad, dwg)
table = op.read("read_table", {"handle": receipt["handle"]})["result"]
if table["etag"] != receipt["etag"]:
    raise RuntimeError("提交后表格已变化")
```

下面解除整段表头合并并调整排版。`row_heights` 和 `column_widths` 一旦提供，必须给出完整数组。它们不会插入或删除行列。

```python
plan = op.validate("update_table", {
    "handle": table["handle"], "etag": table["etag"],
    "unmerges": [[0, 0, 0, 3]],
    "row_heights": [18, 14, 16, 16],
    "column_widths": [52, 38, 38, 32, 30, 30],
    "formats": [{"row": 2, "column": 2, "height": 4, "alignment": "MiddleCenter"}],
})
```

- `formats` 按格指定 `style`、`text_style`、`height`、`alignment` 中的一项或多项。命名单元格样式须属于当前表样式，切换时可带入该格的新默认格式。对齐名由 `Top`、`Middle`、`Bottom` 与 `Left`、`Center`、`Right` 组合。
- 合并区域必须完整且不重叠，除左上角外不得有被隐藏的文字。修改合并表头时定位左上角，或先按完整原范围解除合并。每组 `edits` 和 `formats` 内地址各自不重复。
- 插件在重生成后核对实际行高、列宽及原生最小尺寸。文字挤压、字形与边线仍需原生预览复核。打印或预览可能改变内容版本和撤销资格，验收时将图面检查与撤销分开。

## T03　复制并填入指定列

从原表重新读取 `table`。下例保留源表，修改副本的规格，另在两个空白格中补入批次。

```python
op = Operations(cad, dwg)
table = op.read("read_table", {"handle": handle})["result"]
plan = op.validate("copy_table", {
    "handle": handle, "etag": table["etag"], "position": [255, 100, 0],
    "edits": [
        {"row": 2, "column": 1, "before": "Q355C", "after": "Q355D"},
        {"row": 1, "column": 4, "before": "", "after": "批次"},
        {"row": 2, "column": 4, "before": "", "after": "A-01"},
    ],
})
```

`before` 与原始文字逐字匹配。只允许替换可编辑的普通字符串或填充空白 `General` 格。填入后可转为 `String`。单格文本最多 4096 字符，不接收控制字符、字段表达式或以等号开头的公式。已有内嵌格式的单元格须保留格式前缀。关联、带字段、公式、块、多内容或数据链接的表，以及受保护图层、分段表等会受限。

浩辰克隆表格时可能暂时共用匿名图形块。插件在重算后检查两块已分离，并按原点和成员图元的几何、文字、样式及数量核对重建结果。内部编号可以随重生成变化。回执中的 `source_handle` 和 `handle` 为两张表的句柄，`source_graphics_handle` 和 `graphics_handle` 为提交后各自的图形块句柄，后两者必须不同。另核对源表完整摘要、两块内容摘要和副本非目标格。无须直接编辑匿名块。

### 单独授权删除空尾列

```python
op = Operations(cad, dwg)
source = op.read("read_table", {"handle": handle})["result"]
plan = op.validate("trim_table", {
    "handle": handle, "etag": source["etag"], "columns": [4, 5],
})
```

此例仅适用于原始六列表，最后两列均为空。填过批次的副本不满足该条件。列号必须升序、连续、直至最右列，且保留至少一列。每个待删格的原文必须为空串，原生 `empty` 为真，可修改内容和格式，且不与合并区相交。还须通过宿主的删列检查。此方法不接受顺带填值、清空非空列、删除行或改动其他格式。

先核对 `approvalRequired`、`preview.source_handle`、`before_etag`、`removed_columns`、`empty_cells_checked` 和保留列宽。本例应检查 8 格。展示当前路径、影响范围和预检摘要，取得针对本次的明确授权后，由可信调用方提供 `approval`，包含 `decision="approve_once"`、`method="trim_table"`、`expectedPath`、`validationId`、`previewDigest`。再以同一个 `op.apply(plan["validationId"], request_id=ref, approval=approval)` 提交。缺少授权时保持原图，禁止自动生成同意声明。执行后核对全部保留格及格式。

## 混合事务、拒绝和恢复

模型空间需要同时改几何和表内原文时，使用 `update_entities_batch`，表格项的 `set` 只允许 `cells`。此时取同轮 `query_entities` 的图元 `etag`，`cells` 使用与 `edits` 相同的逐格原值和新值。该路径不支持合并区域、样式排版或删列。详见[工程联动](engineering-3.md)。

`STALE_ENTITY` 或 `STALE_CELL` 表示原摘要或格值不符。`MERGE_CONFLICT`、`PROTECTED_CELL`、`NONEMPTY_COLUMN` 分别要求复核合并范围、保护状态、非空内容。空间不符时可能返回 `WRONG_SPACE` 或 `NOT_FOUND`。写入还受当前空间 25 万个对象的校验上限和复制时每个图形块 10 万个成员的校验上限约束。

提交前失败会中止事务并检查恢复结果。提交后复核失败、连接中断或结果未知时停止写入，保留现场并按原编号查 `request_status`，不要换号重发。已成功且可撤销的最近一笔操作，先确认 `undoableRequestId` 等于原编号，再发 `cad.call("undo", target=target, referenceId=ref)`，其中 `target` 为原写入目标。撤销后重新绑定并核对整表。撤销复制时还需确认源表和原图形内容不变，副本及其图形块均已移除。

## 本轮实测

[现场脚本](../../tests/host/tables3.py)仅用于登记过的合成试验副本。`all` 与 `trim` 含真实删列，复跑须另核本次权限。下列记录分别覆盖不同工况。

| 证据 | 已核实结果 |
|---|---|
| [模型空间建表、排版、删列和复制](../../reports/runs/table-m3tab02-all-e2094fec97e34ad0a9e7c1c834b05989.jsonl) | 4 行 6 列，窗口读数保留地址。错原值、合并冲突、非空尾列及无授权删列被拒绝。解除合并、删空尾列、单格修订副本分别通过读回和一次撤销 |
| [模型与布局同位置双表](../../reports/runs/table-m3tab02-paper-f799158459a945e19ab54febf89ad5d9.jsonl) | 从纸空间读取模型表句柄被拒绝。布局 `240 mm` 改为 `245 mm`，模型表保持不变，撤销恢复 |
| [复制修订、空格填充和双表预览](../../reports/runs/table-m3tab03-preview-b729af0b248f4f42a6237b045ad849d1.jsonl) | 副本改三格，核对其余 21 格、源表、插入点、独立图形块和原生 PNG |
| [排版后原生预览](../../reports/runs/table-m3view02-formatted-b15e0542e5a747d8abee232273be3820.jsonl) | 解除合并，调整列宽和行高，目标格字高 4、居中，在修改状态输出 PNG |

[读取实现](../../src/GcadAI.Operations/TableWorkflow.cs) · [变更预检](../../src/GcadAI.Operations/TablePlan.cs) · [提交与恢复证明](../../src/GcadAI.Operations/TableWrite.cs) · [协议 v2](protocol-v2.md)
