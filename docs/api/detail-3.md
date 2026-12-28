# 标注、引线、填充与精确轮廓

本页覆盖 D04～D07、Q03、E04 和 E05。适用受控版协议 v2 的当前可写模型空间。示例为毫米合成样例，角度为度，点为 WCS 三元组。请以实际图形、图层、文字样式、标注样式和单位建立预期。先核对 `cad.current(dwg)` 及 `capabilities`，再创建 `Operations(cad, dwg)`。产品不会把读图、校对或生成预检当作写入同意。

## 1. 原生对象

| 类型 | 关键参数与核验 |
|---|---|
| `RadialDimension` | `center`、`chord`、`dim_style`、`leader_length`。弦点应在圆上，检查原生半径量测和标注文字落点 |
| `DiametricDimension` | `chord`、`far_chord`、`dim_style`、`leader_length`。两端位于直径两端，核对实际直径 |
| `Point3AngularDimension` | `center`、`start`、`end`、`arc_point`。用弧点确定标注角所在扇区 |
| `Leader` | `vertices`、`arrow`、`dim_style`、`dim_scale`。独立说明文字另传 `Text` |
| `MLeader` | 单分支用 `vertices`，多分支用 `branches`。同时传 `text` 和 `height`。修改一支时使用原生回读的 `line_index` |
| `Ellipse` | `center`、`major_axis` 和短长轴比 `ratio`。主轴参数是矢量 |
| `Solid` | 二维实填区域的 `vertices`。三角焊缝标记可传三个顶点 |
| `Hatch` | 通过 `boundary_handle` 和 `boundary_etag` 选取已存在的闭合对象。孔洞逐一给出句柄和摘要。样例为非关联填充 |

[实测原生图面](../../sandbox/m2/m3rcann/clients/1483897d7e3a4df0a9b51ae67fe1c32a/sandbox/previews/8e242675278e432eb5516f18c58395d0.png)对应[驱动](../../tests/host/annotations3.py)。圆心 (0,82) 到弦点 (6,90) 的距离是 10，半径标注为 R10。另一个圆的两端为 (42,82) 和 (62,82)，直径为 20。角标以斜梁的实际方向复算 30°。

### 多重引线只改一个端点

```python
from gcadai.operations import Operations

op = Operations(cad, dwg)
row, = op.read("query_entities", {"handles": [handle]})["result"]["entities"]
branch, = (b for b in row["branches"] if b["line_index"] == chosen_line_index)
change = {"line_index": branch["line_index"],
          "before": branch["vertices"][0], "after": [130, 19, 0]}
plan = op.validate("update_entities_batch", {"updates": [
    {"handle": row["handle"], "etag": row["etag"], "set": {"branch": change}}
]})
```

`chosen_line_index` 必须来自本次选定分支的原生结果。批次提交后另读该引线，把端点、另一支全部顶点、引线文字与样式同原快照核对。原端点已改变会返回 `STALE_BRANCH`。

### 带孔的图案填充

```python
outer, hole = outline_row, hole_row
payload = {"type": "Hatch", "layer": layer,
           "boundary_handle": outer["handle"], "boundary_etag": outer["etag"],
           "holes": [{"handle": hole["handle"], "etag": hole["etag"]}],
           "pattern": "ANSI31", "pattern_angle": 20, "pattern_scale": 0.8}
op = Operations(cad, dwg)
plan = op.validate("create_entities_batch", {"entities": [payload]})
```

`outline_row` 与 `hole_row` 来自同一版本。30×25 的外框及半径 4 的孔，净面积应为 `750 - 16π`。实测还覆盖半径 12 的实心圆，面积 `144π`。检查孔数、闭合、面积和原边界不变。开放轮廓预检会失败。上述示例只生成预检，提交须保留对应的 `Operations` 实例。

## 2. 修复对齐标注的原生关联

`reassociate_dimension` 需要[单次授权](../deployment/approved-operations.md)。当前能力限定为毫米、完整打开的模型、XY 平面局部对象、未扭转正俯视、UCS 与 WCS 一致，`DIMASSOC=2`、`PICKFIRST=1` 且无预选集。标注使用默认文字位置，无测量覆盖，线性因子为 1。要同时核实一条对齐标注、原来绑定的直线、目标直线和周围捕捉范围。未选对象上限 10000。代理对象、无法分辨的捕捉、额外关联、受保护的图层或对象都可能拒绝。

```python
def pin(row):
    return {"handle": row["handle"], "etag": row["etag"]}

op = Operations(cad, dwg)
plan = op.validate("reassociate_dimension", {
    "dimension": pin(dimension_row),
    "original": pin(old_line),
    "target_line": pin(target_line),
})
print(plan["preview"])
```

原关联须能从 `ACAD_DIMASSOC` 与两侧持久反应器交叉确认。程序用明确选择集先解除错误关联，查验旧反应器已解除，再定位目标两端并重绑。两个原生命令之间可能发生部分修改。若返回未知或核验失败，须保留现场和原请求号，先读关联和定义点，不能直接重试或连续撤销。手工打开文件后仍应先确认目标图及原生量测值。

以[四对象测试](../../tests/host/dimension_more.py)为例，移动邻线时量测不变，移动目标线两端后量测由 5100 依次变成 5610、6630。另一条 2040 标注全程不变。撤销与另存重开由不同进程验证，详见[接口试验记录](../development/m3-compatibility.md)。

## 3. 几何与轮廓处理

`gcad_engineering.boundaries` 提供 `audit`、`mirror`、`offset`、`select_offset`、`clip`、`rebuild`。同轮回读对象交给调用端计算，明确传入 `unit`、`tolerance` 和边界计入规则。精确关系不能只凭包围盒判断。凹轮廓向内偏移可能产生多解，应查看候选、面积和坐标后明确选择。轮廓退化或拓扑不完整时停止。输出新轮廓前核对层与样式，保留原对象。另行删除必须按清单申请授权。

[工程模块示例](engineering-3.md)与[几何测试](../../tests/host/boundaries3.py)列明选取和误差条件。实测包含包围盒相交而三角形相离、净距 0.001、两块各 36 的偏移结果、带弧段偏移、接合面积 200、扣孔后 336 及去重后的闭合面积 100。这些数值仅用于核对本项目合成数据。
