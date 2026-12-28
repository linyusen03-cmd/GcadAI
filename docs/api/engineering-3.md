# M3　几何复核、台账比对与工程联动

调用端在同一图纸版本上组织数据、计算和生成变更建议。插件负责原生图元读取、预检、提交、独立回读和撤销。适用范围包括 Q03、E04、E05、T05、T06、P02、P05、P09。本文中的轴序、容差、密度和计量规则均为合成样例参数，使用时须按项目另行指定。

## 入口与依赖

使用 [Python SDK](python-sdk.md) 和 [gcad_engineering](../../src/gcadai-python/gcad_engineering) 模块。项目的 [Python 依赖声明](../../src/gcadai-python/pyproject.toml) 要求 Python 3.11 及以上。工程扩展依赖 Shapely 2.x、openpyxl 3.1 至 4.0 之前的版本，安装在调用端。原生 DLL 不依赖这些 Python 库。

以下示例中的 `cad` 已选定获准的进程和会话，`dwg` 是已核实的完整路径。`Drawing` 的工程查询固定在模型空间。当前布局的原生表格读写见[表格接口](tables-3.md)。

```python
from gcad_engineering.session import Drawing
from gcad_engineering import boundaries as geom
from gcad_engineering.piles import UNITS

d = Drawing(cad, dwg)
unit = UNITS[d.insunits]
rows = {r["handle"]: r for r in d.entities(handles=selected_handles)}
d.assert_current()
```

`selected_handles` 由本次任务明确指定。下文的图元变量均取自同一轮完整快照，保留句柄、图层、样式、几何字段和 `etag`。`INSUNITS=4` 对应毫米，`6` 对应米。参数化计算不会通过列名猜坐标顺序，也不会把不同图中的相同句柄视为同一对象。

`Drawing.result(method, **args)` 返回业务结果。`d.validate(method, payload)` 仅生成计划。检查预检范围、原值和预计结果后，才可按已获准范围调用同一实例的 `d.apply(plan["validationId"], request_id=ref)`。`ref` 应在提交前记录。确认 `ok`、`committed`、`data.verified`、`saved=false` 及回执句柄，随后通过 `d.refreshed()` 独立回读。若源版本已变化，停止使用原数据和计划。切图、预览及其他命令可能改变版本或撤销资格。

## Q03　相交、净距与归属

[boundaries.py](../../src/gcadai-python/gcad_engineering/boundaries.py) 接收水平 WCS 点、直线和轻量多段线。平面运算要求高程相同。多段线需提供完整顶点、凸度和宽度数组，法向为 +Z。带宽、厚度、弦线采样、自交轮廓以及未支持的曲线均不能直接按直边区域计算。

```python
policy = {"unit": unit, "tolerance": 1e-7}
result = geom.audit(item, boundary_row, holes=[hole], clearance=0.5,
                    boundary="include", **policy)
```

`a`、`b` 为双方句柄，`holes` 为第二个对象内的独立闭合孔洞。闭合轮廓按实面处理。完全位于区域内的轮廓，其 `distance` 可以为零，`boundary_distance` 才是两者边线的最小距离。`closest` 给出实面或线点之间的最近点对。检查边界净距时要单独读取 `boundary_distance`。

| 字段 | 判定口径 |
|---|---|
| `relation` | `coincident` 同位、`touch` 接触、`inside` 被包含、`contains` 包含、`overlap` 部分重叠、`crossing` 穿越、`outside` 分离 |
| `intersects`、`collision` | 前者判断几何相交，后者按 `distance <= clearance + tolerance` 判断。接触时距离为零 |
| `assigned`、`boundary_contact` | 第二个对象为区域时返回。`include` 接受区域覆盖的边界点，`exclude` 还要求离边线大于容差。边界接触按边线净距判断 |
| `overlap_area`、`shared_edge_length` | 实面重叠面积和共边长度，分别采用图纸单位的平方和图纸单位 |
| `outside_area`、`outside_length` | 相对于第二个区域的越界面积、开口线越界长度。孔洞内部分计入区域外 |

独立核查支持的原生曲线交点，可用 `d.result("query_entities", analysis={"op": "intersect", "a": h1, "b": h2})`。原生曲线与平面区域的计算对象不同，不可用两条边线没有交点来证明没有包含或越界。

## E04、E05　镜像、偏移、合并与裁切

```python
mirrored = geom.mirror(bent, start=[40, 100, 0], end=[40, 120, 0], **policy)
proposal = geom.offset(neck, direction="inward", distance=2, **policy)
candidates = proposal["candidates"]
# 已核实本样例有两个候选，明确选择右侧的第 2 个。
chosen = geom.select_offset(proposal, index=1)
parts = geom.rebuild([left, right], **policy)
ring = geom.rebuild([outer], holes=[hole], **policy)
segments = geom.clip(route, outer, holes=[hole], **policy)
entities = [mirrored, *chosen, *segments]
for part in [*parts, *ring]:
    entities.extend(part["entities"])
plan = d.validate("create_entities_batch", {"entities": entities})
```

- `mirror` 使用同高程非零轴线，保留顶点顺序，圆弧凸度变号。`offset` 的方向须为 `inward` 或 `outward`，距离为大于容差的正数。直边闭合轮廓采用斜接角偏移并复核内外关系和最小边距。
- 偏移候选按包围盒排序，逐项提供 `area`、`hole_count` 和 `entities`。多解时省略索引会被拒绝。弧段偏移限可构成一整圈、方向一致、相切的凸形链，每段弧不超过半圆。保留原生凸度，半径退化、接头不合或混合转向时停止。
- `rebuild` 可将闭合面求并，或从直线和开口直边多段线组成的网络构面。公共边及重合边经拓扑运算消解，存在悬边、未闭合接头或无效环时拒绝。不会按容差自动补缝。显式孔洞应严格位于区域内。每个结果先列外环，再列内环，均为独立的闭合多段线。净面积须扣除内环，不能直接把各环面积相加。
- `clip` 返回边界内的全部有效线段，扣除穿过孔洞的部分。无有效线段或存在退化结果时停止。合并输入要求图层、索引色、线型、线型比例和线宽一致。不可见对象或需要保留真彩色时不自动生成这组复制提案。

这些调用只提出新增对象。提交前逐项复核候选、方向、端点、闭合、孔洞、面积和样式。提交后对照原句柄和非目标快照。源图元保持原位，若确需删除须另行明确范围并单独授权。

## T05　台账与 CAD 坐标表双向核对

[register.py](../../src/gcadai-python/gcad_engineering/register.py) 对照图块标识属性、单行文字、分区多段线、原生 CAD 表格和本地 Excel/WPS 导出的 `.xlsx`。指定工作表、列映射、共享关系和两端原点。工作簿行号从 1 开始，CAD 表格行列从 0 开始。

```python
from pathlib import Path
from gcad_engineering.register import SurveyMap, reconcile_register, register_edits
from gcad_engineering.workbooks import digest

book = Path(workbook_path)
table = d.result("read_table", handle=table_handle)
frame = SurveyMap(axes="yx", source_unit="m", drawing_insunits=d.insunits,
                  source_origin=(1000, 2000), drawing_origin=(0, 0, 0))
report = reconcile_register(
    table, blocks, labels, {"A": north, "B": south}, book,
    book_map=frame, table_map=frame, sheets={"North": "A", "South": "B"},
    shared={"ID-01": ["A", "B"]}, id_tag="ID",
    book_columns={"id": "B", "first": "A", "second": "D", "pile": "C"},
    table_columns={"id": 0, "first": 1, "second": 2, "pile": 3},
    first_row=2, cad_rows=range(1, 8), boundary="include", tolerance=0.01,
)
payload = register_edits(report, workbook=book, selected_rows=[1])
plan = d.validate("update_table", payload)
```

`blocks`、`labels` 是本次核对范围内的图块参照与编号文字列表。`north`、`south` 是两个分区闭合轮廓。`first`、`second` 表示按映射顺序读取的两列。`yx` 表示先读 Y 再读 X。原点始终按 X、Y 顺序给出，源原点用来源单位，目标原点用图纸单位并含 Z。`frame.wcs(pair)` 按轴序重排、减源原点、换算单位、加目标原点。CAD 表和工作簿坐标系不同时分别指定两个 `SurveyMap`。

[工作簿读取](../../src/gcadai-python/gcad_engineering/workbooks.py) 采用只读模式，不刷新链接、不执行公式。标识需保留原文字及前导零。读取前后核对 SHA-256，报告保留来源工作表、行号、物理路径和摘要。预检前 `register_edits` 再核对路径与摘要。提交前也须确认 `digest(book) == report["sha256"]`，提交后复核源文件未变。工作簿不参与 DWG 事务，不写回原表。

`report["records"]` 逐编号列出表行、图块和标签句柄、分区、坐标差及 `issues`。仅当共享归属、点位、标识和桩型来源明确，且唯一待修订项是桩型不符时才生成 `edit`。空桩型、重号、近邻、漏项和偏移单列复核，不能用最近对象替换原编号。样例中 `ID-01` 同属两方阵，只有 CAD 第 1 行桩型从 `OLD` 改为 `PC`。`ID-03` 重号、`ID-04` 缺台账、`ID-05` 偏移、`ID-06` 缺 CAD 行、`ID-07` 近邻、`ID-08` 桩型为空，均不会随本次修订写入。

## T06　按图签归页并核对小计

[pages.py](../../src/gcadai-python/gcad_engineering/pages.py) 接收当前模型空间的图框、图签、原生标注、说明及表格句柄。图框为零高程闭合直边多段线。按对象完整包围盒归属到唯一图框，每框须有一个明确指定、编号互异的单行图签文字。找不到归属、跨框或同时落入多个图框时停止。当前示例按以下规则核对。

```python
from gcad_engineering.pages import review_pages

review = review_pages(
    d, frames=[frame_1, frame_2], titles=[title_1, title_2],
    details=[{"table": detail_handle, "row": 1, "dimension": dim_handle,
              "note": note_handle, "expected_note": "Cut lengths govern"}],
    summary=[{"table": total_handle, "row": 1}],
    detail_columns={"id": 0, "cut": 1, "sketch": 2, "quantity": 3},
    total_columns={"id": 0, "total": 1}, unit="mm", tolerance=1e-6,
)
```

每条明细的标注、说明和明细表必须在同一框内。示意长度对照无文字覆盖、`dim_lfac=1` 的原生线性尺寸，说明按指定文本逐字检查。加工长度乘正整数数量，按构件编号累计。汇总行须与明细一一对应到编号，重复引用、缺行或额外编号会中止核对。

`checks` 记录明细和复算值，`issues` 给出图号、表格句柄、行列和实测差异，`locations` 记录对象范围，`pages` 记录图框、图签和原生预览窗口。样例 `M3-01` 的加工长度为 100 mm、示意长度和实测值均为 80 mm，数量 3。`M3-02` 汇总格 `(1, 1)` 填了 240 mm，按加工长度应为 **300 mm**。程序只报告差异。

## P02、P05　几何与材料表同一事务联动

[linked.py](../../src/gcadai-python/gcad_engineering/linked.py) 中的 `clamp_revision` 和 `relocate` 生成普通批量更新。每张表须在同一 `Drawing` 上取两份数据。`read_table` 给出格值，`query_entities` 给出混合事务所需的图元摘要。后者的 `set` 仅允许 `cells`。每格同时提交 `row`、`column`、`before`、`after`。不要在两笔独立提交之间拆开几何和表值。

```python
from gcad_engineering.linked import clamp_revision, relocate

table = d.result("read_table", handle=table_handle)
snapshot, = d.entities(handles=[table_handle])
revision = clamp_revision(
    section, outer_arc, dimension, table, snapshot,
    row=1, key="K1", width=50, thickness=5, tolerance=1e-6,
    columns={"id": 0, "width": 1, "thickness": 2, "quantity": 3,
             "length": 4, "mass": 5, "subtotal": 6},
    current={"width": 40, "thickness": 4, "radius": 30, "legs": 50,
             "density": 7850, "quantity": 2, "decimals": 3},
)
plan = d.validate("update_entities_batch", {"updates": revision["updates"]})
```

**P02 抱箍。** 本例限毫米图纸，使用水平矩形截面、上半圆外弧和自动量测的对齐尺寸。内半径保持 30 mm，外半径为内半径加厚度。按中线展开，长度为 `π × (内半径 + 厚度 / 2) + 2 × 单腿长`。单重为展开长度乘宽度、厚度和密度再乘 `10⁻⁹`，结果为千克。小计按未舍入单重乘数量，最终按指定小数位四舍五入。套用前确认截面、方向、展开规则和密度。

样例 K1 从 40 × 4 改为 50 × 5，真实宽度量测由 40 改为 50，保留自动尺寸文字。展开长度从 200.531 改为 202.102 mm。数量仍为 2，单重由 0.252 改为 0.397 kg，小计由 0.504 改为 0.793 kg。需核对 K2 几何和全部未选格。此处显式联动尺寸端点，不证明后续任意拖动都会自动关联。

**P05 箱变移位。** 以下为独立坐标表场景，按 T05 的 `frame` 解释目标坐标。先核对设备插点、标识属性、标签和原表行。明确指定闭合轮廓与需移动的线端。

```python
table = d.result("read_table", handle=coordinate_handle)
snapshot, = d.entities(handles=[coordinate_handle])
move = relocate(
    device, outline, label, [(cable, "start")], table, snapshot,
    frame=frame, row=2, columns={"id": 0, "first": 1, "second": 2},
    id_tag="ID", destination=[2000.003, 1000.115], tolerance=0.01,
)
plan = d.validate("update_entities_batch", {"updates": move["updates"]})
```

毫米图样例由 `[100, 0, 0]` 移至 `[115, 3, 0]`。属性文字保持原编号，属性位置随块移动。轮廓和标签整体平移，接于旧插点的指定直线端移至新点，另一端不动。表内只更新选定行的两列坐标。轴序、原点、单位、线端或原值不明确时不得推算目标。

## P09　用地分区和面积守恒

```python
from gcad_engineering.linked import partition

layers = {"only_a": "M35_A", "only_b": "M35_B", "both": "M35_AB"}
land = partition(
    zone_a, zone_b, holes_a=[cutout], holes_b=[], layers=layers,
    unit="mm", area_unit="m2", tolerance=1e-7, area_tolerance=1e-6,
    text_height=600, decimals=1,
)
entities = [e for piece in land["pieces"] for e in piece["entities"]]
plan = d.validate("create_entities_batch", {"entities": entities})
```

上例假定三个目标层已存在且允许写入。新建图层时仅将获准且实际使用的图层放入同批 `new_layers`。`area_unit` 支持 `mm2` 和 `m2`，`area_tolerance` 采用输出面积单位。每个分区生成外环、可能存在的内环和位于区内代表点的面积文字。文字排布仍需原生输出检查。

本例两块外框各 400 m²，A 扣孔 16 m²，A 与 B 重叠 50 m²。独占区 A 为 334 m²，独占区 B 为 350 m²，共用区为 50 m²。三类之和为 **734 m²**，与 `384 + 400 − 50` 一致。验收时按图层读回每个原生环的面积，逐一扣除内环，再按图纸单位换算并核对文字，避免把重叠区重复计量。

## 现场脚本与证据

[几何脚本](../../tests/host/boundaries3.py) 和 [工程脚本](../../tests/host/engineering3.py) 仅连接已登记、专用、初始为空的受控 A 副本。各组使用独立试验图。脚本入口采用 `python -I -S -B -X utf8`，需要 `--run`、`--pid`、`--session`。工程脚本另选 `--case ledger` 或 `--case pages`，后者可加 `--visual` 另测图面。脚本以新文件创建合成台账，生产核对只读来源。不得将测试脚本直接用于项目原图。

| 现场记录 | 判据与结果 |
|---|---|
| [Q03、E04、E05](../../reports/runs/boundaries3-m3geo01-63f738e7dccd42258b9a59148b2c13d3.jsonl) | 原生短边交点 `[10,105,0]`，包围盒相交但实距为 √8 mm。凹形内偏移产生两个面积各 36 mm² 的候选。相接轮廓并集为 200 mm²，带孔净面积为 336 mm²，重复边网络为 100 mm²。新增 9 个结果后一次撤销恢复 22 个源对象 |
| [T05、P05](../../reports/runs/engineering3-m3eng02-ledger-0419878d99194a8b8ebb57b7220a97cb.jsonl) · [合成工作簿](../../reports/runs/engineering3-m3eng02-ledger-0419878d99194a8b8ebb57b7220a97cb.xlsx) | 核对共架、重号、近邻、空桩型、偏移及双向漏项。指定格修订和设备联动分别回读、撤销，工作簿摘要不变 |
| [T06、P02、P09 功能核验](../../reports/runs/engineering3-m3eng01-pages-8dda4c6e969a457fb86cd7a9e36a3ac5.jsonl) | 两页图签、说明、量测与小计复核，K1 量测和材料表各项差值为零，三类用地原生净面积守恒。联动修改和分区创建分别撤销 |
| [图面单独核验](../../reports/runs/engineering3-m3eng03-pages-db815d869d2f40c1bffb095be5e431ef.jsonl) | 按两张图框、改型后抱箍及分区窗口输出四幅原生 PNG。该轮保留图面状态，撤销结果见功能轮 |

这些证据对应各自记录内的构建和合成样本。实际工程须重新核对版本、单位、映射关系、容差与选定对象。
