# M2.5 工程作业迁移与离线复现

本地数据处理、SDK 适配和内存模拟均已完成。2026 合成图实测包括桩位、顶点、支架、组串、分区、设备与桥架，完整范围及未验证项见[现场报告](../../reports/04-integration.md)。

## 运行样例

从项目根目录执行。工程扩展依赖 `openpyxl>=3.1,<4` 与 `shapely>=2,<3`，本机离线验证版本为 3.1.5、2.2.0，未安装新包。工程扩展可选，基础管道客户端仍只依赖标准库。下列命令需要可访问这两个库，故不加 `-S`。

```powershell
python -I -B -X utf8 examples/engineering/offline.py
python -I -B -X utf8 -m unittest discover -s tests/engineering -v
```

[离线示例](../../examples/engineering/offline.py)仅读取[合成工作簿](../../examples/engineering/demo.xlsx)，在标准输出打印 JSON，不枚举端点、不修改图纸或工作簿。数据包括有意设置的异常。

- `桩位` 页 A 为文本编号、B 为 Y、C 为 X、D 为 Z、E 为带正负号的坡度角。按来源米、图纸毫米换算后，首个 WCS 点为 (12875, −2250, 3500)，角度 −10°。第 3 行空白，第 4 行坡度缺测。编号 001 同时出现在第 2、5 行。保留原行号，缺测值保持空值。
- `分区` 页比对两条独立的示例外框。001 唯一归属东区，002 跨越共边。`regions.ok=false` 和一项 `review_geometry` 是预期发现。
- 两组折线共六个原始顶点，编号从 1 连续至 6。首点文字含线号，第二组为闭合线。输出 `vertices_csv`、六个原生文字提案及三个支架的唯一归属、共点冲突和断开结果。
- 8 项测试还覆盖换算后单位误标、容差边界、工作簿变化、只修改指定块参照、选区跨页变化、预检计划一次性及独立回读异常。测试用内存应答模拟读写，未运行 DevKit 的程序或脚本。

## 代码与接口

[工程模块](../../src/gcadai-python/gcad_engineering/)移植自项目保留的 AI-GCAD Bridge 0.8.0 `project/client/gcad_engineering`。沿用工作簿只读检查、列映射、容差去重、分区索引和台账比对。会话、选区和提交改用 [GcadAI v2 Operations](../api/operations-python.md)，不依赖旧管道、MCP、COM 或界面自动化。

`Drawing(client, expected_path)` 继承 `Operations`。从同一客户端取得目标和变化序号。仅处理模型空间。工程查询按页核对偏移、总量、句柄唯一性、空间、单位和版本，末页再次核实活动图。整页缺失、错误或超限即停止。选择集第二页起需携带原 `selection_id`。查询可调小页长，写入不得静默拆单。

以下只读示例要求服务端已开放相应 `read` 方法，变量 `client` 和 `dwg` 由调用方按已核实的会话和完整路径提供。

```python
from gcad_engineering.session import Drawing
from gcad_engineering.geometry import centers

drawing = Drawing(client, dwg)
stamp, items = drawing.selected(fields=["center", "vertices", "closed", "bulges"])
rows = centers(items, tolerance=1e-8)
```

工程端没有自动提交入口。`preview_piles`、`preview_move` 和 `preview_changes` 只生成预检结果。所有提交必须明确授权并使用原客户端的冻结计划。桩位使用 `apply_piles(drawing, plan, workbook=path, request_id=original_id)`，在提交前重新核对工作簿完整路径和 SHA-256，检查回执句柄数量与唯一性，并在同一激活下按新版本回读圆心、半径和图层。其余预检由业务端保留原计划编号，明确授权后调用 `drawing.apply` 并传入业务回读函数。通过 `drawing.refreshed()` 获取提交后的同一图纸新版本。结果不明时停止写入，按原提交编号查询，不换编号重发。示例不执行上述真实提交。

## 迁移清单与待验项

| 编号 | 可用的能力 | 尚待补齐或核实 |
|---|---|---|
| T04 | `piles.read_locations` 显式指定工作表、起始行和 Excel 列字母，Z 列与来源单位的固定 Z 必选其一。仅 m、mm。公式及无效坐标报位置。现有未锁定图层内按 XY 欧氏距离查重，容差含边界。原生圆和水平直边矩形中心逐项返回 | 无效坐标、重复点当前遇首项即停。整行空白跳过，可传入 `blank_rows` 记录工作表和行号。圆弧多段线不推算圆心，曲线和不支持类型列入错误。待验证大表容量与现场图层权限 |
| T07 | `geometry.number_vertices` 保留 WCS 三维顶点，普通及轻量多段线分组、连续编号，闭合首点不重复。文字偏移和度数显式传入。`vertex_csv` 返回真正 CSV 文本 | 多选、取消、原生文字和逐行 CSV 已实测，复杂标号避让待验 |
| P03 | `jobs.regions` 按水平外框的 XY 投影分类，识别跨界、重叠和外部。曲线采样、高程不一致或边界歧义需复核。`selection.preview_move` 核对预选数量和单位，冻结句柄、etag 与三维位移 | 提交作用于原始句柄，不重新取选集。用户在预检后换选区并不会撤销原目标。单双串判定、复制、施工锁定与变更后计数需要业务规则 |
| P04 | `ledger.reconcile` 保留前导零、重复及冲突来源。`changes.preview_changes` 按允许句柄和属性原值指定单个块参照，核对标签、线路顶点 | 提供已确认映射后可批量联动更新测试属性、标签及线路。实际容量和配置由调用方确定 |
| P06 | 显式列出允许句柄及 before/after，核对文字、图层、色号、顶点和属性原值。属性要求标签唯一 | 编号冲突、相邻边界拓扑及施工保护范围由项目提供，须另行回读比对 |
| P07 | `geometry.station_points` 按显式三维里程在直线、直段折线上取点，拒绝重复里程、零长段和曲线 | 未自动确定支架间距、横担方向、三通规则和转角做法。闭合路径起终点仍须检查空间重合 |
| P08 | `support_ownership` 按调用方给出的锚点与 WCS 三维直段距离核对，容差含边界。保留原色号，冲突和断开只报告，不执行改色 | 路线分组、架体几何至锚点的映射和色别方案需明确。当前为直接遍历，未验证大规模性能 |
| P10 | `piles.delivery` 导出坐标、来源行、标高、角度及缺测、重号明细。坡度仅接受明确给出的度数 | 不把百分坡自动当度数，不插补坡度，不直接操作 WPS、SketchUp 或结构软件 |

所有长度及距离容差按图纸单位，面积容差按图纸单位平方，`radius_m` 始终为米。图层、编号、等级及方阵方案没有全局默认映射。材料和净距模块仍保留在原 DevKit，留待 M3。
