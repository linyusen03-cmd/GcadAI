# M3.0 浩辰 2026 接口兼容性核验

2026-12-28 · [M3 大纲](m3-plan.md) · [工作流与验收条件](../migration/m3-workflows.csv) · [试验代码](../../tests/GcadAI.Lab/ApiProbe.cs)

本页区分安装文件核对、公开接口签名、旁库调用和工作流验收。旁库中的对象仅存活到当前事务结束，无法验证提交、重开、撤销、图面或真实外部文件。

## 固定基线

- 实际安装的 `gcad.exe`、`GcCoreMgd.dll`、`GcDbMgd.dll` 和 `GcMgd.dll` 文件版本均为 **26.2.0.1226**，四个 SHA-256 均符合[宿主清单](../../config/host-2026.json)。本机工程 SDK 为 8.0.424，已安装 x64 .NET 和 Windows Desktop 8.0.15。
- 回退文件 [M2.6.0 单 DLL](../../artifacts/delivery/M2.6.0/GcadAI.Plugin.dll) 的 SHA-256 为 `39E2CFE0C30F77A2B33151A54301E88E835A197A2C0B57C60F4DA34B2CD4116C`。文件产品版本 `0.2.0-m2.6.0+2694acb5f9ffe3525d7c010cbcea9791e355e9b0` 与对应发行清单相符。该清单记录协议 v2，本页不计入旧客户端回归。
- [Lab](../../tests/GcadAI.Lab/README.md) 用 `sandbox/rack-demo.dwg` 的项目副本 `sandbox/m2/<run>/A/同名测试.dwg`。实测底图文件 SHA-256 为 `7B84A7298D7798465015FD8AEDC5214A056B885D93C7FA2F748FBDAA5706FF54`，与固定公制模板一致。

## 公开接口与剩余风险

从上述三个托管程序集的 PE 元数据重新读取 `Gssoft.Gscad` 下的公开类型及公开方法签名。未检出仅指本次检索范围，不推断其他版本或宿主命令的可用性。未调用内部 API。

| 编号 | 已核对的签名 | 还需验证的行为 |
|---|---|---|
| D05 | `Database.DimAssoc` 为整数属性。可见 `AssocDimDependencyBodyBase.GetFromEntity` 和 `AssocDimDependencyBody.CreateAndPostToDatabase`。未见独立的 `DimAssoc` 或 `OsnapPointRef` 公开类型 | 约束依赖和普通标注的几何关联需分开核查。没有已验证的绑点入口。待验证两条邻边、错绑解除、移动后自动更新、撤销和重开 |
| O02 | `Database.GetSupportedDxfOutVersions`、`DxfOut`、`DxfOutEx`、按选集及基点的 `Wblock`。未找到 WMF 专用托管输出方法，已用受限 `WMFOUT` 验证 | DXF 和 WMF 均验证选集与整模型。WMF 中文必须核对每条实际文字记录。圆弧和圆在本样本中离散为折线 |
| Q05 | `Ole2Frame` 有位置、类型、链接状态和 `OleObject` 属性。未见直接读取嵌表字节的专用方法 | 不访问 `OleObject`，不激活外部程序。待以含已知内容的脱敏 DXF 离线核对对象数、坐标、嵌表内容和不可读原因 |
| O03 | `Layout.GetViewports`、`Viewport.CenterPoint`、`ViewCenter`、`CustomScale`、`Locked` | 纸面中心与视图中心分别验证。双布局归属、非目标保护和异常恢复待验 |
| O04 | `PlotSettings.CopyFrom`、`PlotSettingsValidator.SetPlotRotation`、设备和介质及样式列表方法 | 临时参数副本与实际打印设备分开核验。缺设备、横竖页、多页顺序、黑白和彩色 PDF、后台设置恢复待验 |
| T01～T03 | `Cell.GetMergeRange`、`GetExtents`、单格对齐和字高、行高列宽、合并和拆分、`Table.GenerateLayout`、`RecomputeTableBlock`、克隆，以及 `CanDeleteColumns`、`DeleteColumns` | 模型和布局同位置双表、版面、撤销和双列组保护待验。探针不删列，删列仍需单独授权 |

## 首轮旁库样例

仅在已绑定的隔离 Lab 实例中执行 `python tests/GcadAI.Lab/lab.py <run> apiprobe A`。要求 A 是空闲的活动空白模型，`DBMOD=0`，没有活动事务。每项从 A 只读载入独立旁库，核对与活动图的对象 ID 隔离。所有写入限于旁库或临时对象，事务在 `finally` 中中止。逐项复核 A 路径、文件摘要、空模型、事务和 `DBMOD`。不切换工作数据库，不写 DWG，不生成外部输出。

读取 `sandbox/m2/<run>/lab/<序号>.json`。顶层 `ok` 表示调度结果，`results` 下各项的 `completed` 记录调用是否结束。还需核对原始字段和预期值。若有异常，保留该项已有读数、失败阶段和错误类型或宿主状态码。若回执缺失，先查原序号，停止后续请求。若 A 发生变化，保留现场，禁止自动保存、关闭或重放。

| 键 | 核对方式 |
|---|---|
| O02 | 列出宿主声明的 DXF 版本，仅验证查询调用 |
| Q05 | 通过 `RXObject.GetClass` 查 `Ole2Frame` 的 DXF 注册名，预期为 `OLE2FRAME` |
| D05 | 反例。以坐标创建长度 100 的对齐标注，未传几何关联。将直线端点改至 120，记录同一事务中的量测值、定义点和依赖。此处不期待关联自动建立 |
| O03 | 纸面中心 (90,70,0) 保持不动。视图中心 (320,210)，比例 0.02，纸面高度 60 对应视图高度 3000，显示锁依次为开、关、开 |
| O04 | 只读纸空间布局，复制打印设置，翻转打印样式开关并更换旋转角度，再从原布局复制恢复。比较角度、样式开关、设备、介质和样式表五项 |
| T01_T02_T03 | 3 行 3 列，零基表头合并区 [0,0,0,1]，标题“材料表”。[2,1] 行高 25、列宽 50、字高 3.5、垂直居中靠右，预期边界 X=50～100、Y=35～60。[2,2] 空白。复制后插点从 (10,100,0) 移至 (210,100,0)，仅副本由“12 mm”改成“13 mm”，保留标题、合并状态及相邻“Q355C” |

本页几何读数和比例采用绝对误差不大于 `1e-7` 的首轮判据。字符串、枚举、布尔量及索引按原始值核对。单元格角点按边界核对，保留宿主返回的点序。

## 调用记录

### m3probe01 首轮

本轮 Lab DLL 的 SHA-256 为 `70769F934EA8063A3754F30225D7099A522FE6BE98FB2DAC5451A5AC3BBB086F`。[前态](../../sandbox/m2/m3probe01/lab/1.json)、[接口回执](../../sandbox/m2/m3probe01/lab/2.json)、[后态](../../sandbox/m2/m3probe01/lab/3.json) 均保留在本机试验目录。前后仅打开 A，模型对象数 0、图层 0、`DBMOD=0`。没有写出 DWG。

| 项 | 实测结果 | 判断 |
|---|---|---|
| D05 | `DimAssoc=2`，直线长度从 100 改至 120，标注读值保持 100，第二定义点 X=100，持久反应器数量 0。调用 `AssocDimDependencyBodyBase.GetFromEntity` 返回宿主错误码 **3030** | 仅靠坐标未建立联动。错误发生于无显式关联的标注样本，未据此推断其他样本结果，也未将 3030 解释成无关联 |
| O02 | 查询返回 AC1012、AC1013、AC1014、AC1500、AC1015、AC1800、AC1021 | 已验证查询。列表不证明实际写出或其他版本不可写 |
| Q05 | 原生注册名为 `OLE2FRAME` | 已验证类型识别，未读取嵌入数据 |
| O03 | 纸面中心 (90,70,0)，视图中心 (320,210)，比例 0.02，视图高度 3000，锁定状态开→关→开 | 单视口正常路径符合预期 |
| O04 | 旋转角从 0° 改为 90°，样式开关从开改为关。恢复副本后五项与原布局一致，布局本身保持原值 | 副本恢复符合预期。模板含历史设备路径，介质和样式表为空，不能据此认定打印设备可用 |
| T01～T03 | 样式 Standard，合并区、标题、尺寸、空白、字高、对齐、内容、插点和副本改值均符合预期。唯 `Cell.GetExtents()` 返回 X=51.5～98.5、Y=36.5～58.5 | 本样例比格线外框每侧内缩 1.5。禁止直接当格线坐标，也不固定加减 1.5 推算其他样式 |

### m3mdi01 补测

本轮 Lab DLL 的 SHA-256 为 `9D7A4D9B4B9708F0FB7D60CAF55EE47B1CD9725B96F54DEA516AB399229BD90B`。[前态](../../sandbox/m2/m3mdi01/lab/1.json)为空白 A，[接口回执](../../sandbox/m2/m3mdi01/lab/2.json)中 `dbmodAfter=0`。首轮已有字段复现，包括 D05 的 3030。新增观察如下。

| 项 | 旁库实测 | 对后续实现的影响 |
|---|---|---|
| [2,1] 格线 | `Table.GetCellExtents(2,1,true,...)` 依次得 (50,60)、(100,60)、(50,35)、(100,35)，Z 均为 0。与格线预期一致 | 与 `Cell.GetExtents()` 返回的内缩区域分开使用。点序为左上、右上、左下、右下，直接串联会交叉 |
| 被合并覆盖的 [0,1] | 空字符串，`IsEmpty=true`，`IsFormatEditable=true` | 两个布尔值不足以识别可编辑空白，先查合并范围 |
| 真空白 [2,2] | `General`、`ContentTypes=Value`、`Contents.Count=0`、`IsEmpty=true` | 判断空白时不能只依赖内容类型 |
| 图形块 | 克隆追加后，源表与副本均引用 2A8。副本改值并调用 `RecomputeTableBlock(true)` 后，源表仍为 2A8，副本为 2B6 | 不能在追加时就认定图形块已分离。重算后复查两表及块引用。当前观察不区分改值与重算哪个步骤触发分离 |

### 宿主命令帮助核查

核对本机浩辰 2026 安装目录 `Help` 下的官方帮助。以下是文档结论，未计入命令实测。

- `gcad_gcr.chm` 中 `GCR_DIMREASSOCIATE.htm` 和 `GCR_DIMDISASSOCIATE.htm` 说明可对指定标注重建关联或解除关联，后者只处理当前空间、未锁图层上的关联标注。重新关联途中停止可能保留已完成的关联。禁止用全选未关联标注选项。文档未给出完整的托管参数序列。
- `gcad_gug.chm` 中 `GUG_DIM_LABLE_DIMASSOC.htm` 提醒只关联一端也会被认作关联。需分别移动目标线两端，并移动非目标线作对照。`GUG_ET_DIMENSIONTOOLS_DIMREASSOC.htm` 对应的短命令仅恢复标注文字，不可替代几何重绑。
- `gcad_gsv.chm` 中 `DIMASSOC.htm`、`OSNAPCOORD.htm` 和 `APERTURE.htm` 说明关联设置、键盘坐标与捕捉优先级、捕捉靶框大小。试验只读这些设置。
- `gcad_gcr.chm` 中 `GCR_WMFOUT.htm` 说明原生命令 `WMFOUT` 接收文件名及选集。`FILEDIA=1` 会显示对话框，`FILEDIA=0` 才有文档所述的命令行路径提示。旁库探针不改设置、不运行该命令。

## D05 受控重绑试验

[原生命令试验](../../tests/GcadAI.Lab/DimensionProbe.cs)和[独立读回客户端](../../tests/host/dimension_probe.py)仅用于专用隔离进程。与上方一次性旁库探针不同，此处会修改空白 A 的内存模型。实验前须确认只有固定 A，空模型、未修改，模型空间、毫米、顶视、世界坐标、0 层可写，无选择集、无活动事务，`DIMASSOC=2`。使用现有视野中心与比例生成一组尺寸足够的合成对象，不调整视图和捕捉设置。

由已绑定进程和会话启动 `python -I -S -B -X utf8 tests/host/dimension_probe.py --run <run> --pid <pid> --session <session>`。每步仅排队执行固定注册回调。在命令上下文中，同步传入单标注选择集和固定参数。重绑采用两个端点捕捉，解绑仅选择目标标注。若调用已返回但仍停在本次同名嵌套命令上，尝试在回调内中止并停止后续写入。此处不保证宿主卡住时能够自动恢复。客户端超时不表示已取消。

| 步 | 操作 | 预期量测值除以本轮缩放系数 |
|---|---|---:|
| 1 | 新建目标线、邻线和一条独立对齐标注 | 100 |
| 2～3 | 先有意关联邻线，移动邻线右端验证错绑 | 100 → 105 |
| 4～5 | 解除关联，再移动邻线右端，标注应保持不变 | 105 → 105 |
| 6～7 | 重绑目标线，再移动邻线左端，标注应保持不变 | 100 → 100 |
| 8～9 | 先移动目标线左端，再移动右端 | 110 → 130 |

建好标注后，除两种受限原生命令外，试验只改直线端点。各步检查固定三句柄、两条线的端点、尺寸两定义点与实际量测值。用 Lab 和协议 v2 的实体查询各自读回。出现偏差即停止，保留 `reports/runs/dimension-<run>-*.jsonl` 和 Lab 序号回执。关闭前需复核实际对象与活动命令状态，试验不自动保存、不自动关闭。即便九步均符合预期，也仍缺未选标注、撤销及存盘重开验证。

### D05 现场读数

- [m3mdi02 九步记录](../../reports/runs/dimension-m3mdi02-7e4271429f6f46ccb78485e84904455a.jsonl)中缩放系数为 51，目标线 2A8、邻线 2A9、标注 2AA，量测结果依次为 5100、5100、5355、5355、5355、5100、5100、5610、6630 mm。两次关联和一次解除关联均记录到对应命令的启动、结束事件。全程未保存。
- 在另一独立实例 m3dim01 中，[初始未绑](../../sandbox/m2/m3dim01/lab/4.json)时三个对象均无持久反应器。[绑定邻线](../../sandbox/m2/m3dim01/lab/7.json)和[移动邻线右端](../../sandbox/m2/m3dim01/lab/10.json)后，标注扩展词典 2B8 的 `ACAD_DIMASSOC` 项、标注自身及邻线的持久反应器共同指向 2B9，其 RX 类为 `AcDbDimAssoc`，DXF 类名为 `DIMASSOC`。目标线没有持久反应器。
- 单个持久反应器只证明关联到该对象，仍需核对两定义点，分别移动两端验证双端跟随。前文错误 3030 属于约束依赖查询，本试验不依赖该调用。

### D05 产品端修正与撤销

[受控版实现](../../src/GcadAI.GstarCAD/DimensionRepair.cs)与[试验程序](../../tests/host/dimension_repair.py)使用 `reassociate_dimension`。调用者提供 `dimension`、`original`、`target_line` 三个对象的句柄及最新 etag，预检冻结作用范围、关联项、预期测量值、视图和捕捉环境。实际执行需本次预检的单次授权。

1. [m3fix01 直接重绑后的原生记录](../../sandbox/m2/m3fix01/lab/12.json)显示尺寸定义点已移到新线上，量测值 5100 mm 正确，但旧线、新线和标注的持久反应器均指向 2B9。该轮复核失败并停写。不能仅依据测量值或命令完成事件报告修复成功。
2. 修正后在同一宿主命令内先单选解除关联，再独立读取标注扩展词典、三对象反应器、原图几何与捕捉环境。只在旧关联完全解除且其他检查通过后继续重绑。两个原生命令之间可能已发生部分修改。中途结果不明时停止写入，保留原编号、日志和现场，不自动重试。
3. [m3fix02 单次撤销](../../reports/runs/dimrepair-m3fix02-040c6981c62146cbaa8bf854eeb8167e.jsonl)实测通过。预检前后[旧线关联 2B9](../../sandbox/m2/m3fix02/lab/10.json)。修复后[仅新线与标注共用 2BA](../../sandbox/m2/m3fix02/lab/11.json)，旧线反应器为空。执行一次原生 U 后[恢复旧线 2B9](../../sandbox/m2/m3fix02/lab/12.json)，目标线反应器为空。独立几何对照和 A 的磁盘摘要相符。
4. [m3fix03 产品修复后两端跟随](../../reports/runs/dimrepair-m3fix03-01a63103ee2640668e0d3fd8b43276c7.jsonl)实测通过。重绑后移动邻线左端，标注保持 5100 mm。移动目标线左端和右端后分别得到 5610、6630 mm，定义点与目标端点一致。三对象句柄不变，DWG 文件摘要未变。当前三对象例未包含另一条标注，未验证未选标注及保存重开。

### D05 四对象复测

[四对象驱动](../../tests/host/dimension_more.py)先建立已证实错绑的两线一标注，再加一条独立的 2040 mm 对齐标注。指定标注 `2AA` 和未选标注 `2BA` 分别跟踪。两个隔离进程使用不同版本，后续候选版的统一回归另见总报告。

| 路径 | 核验结果 |
|---|---|
| [修复和一次 U](../../reports/runs/dimmore-m3d05undo03-30b0b84e214d4c84a79539ccf41c7577.jsonl) | `2AA` 原关联 `2B9` 对应邻线，5355 mm。修复后关联 `2C7` 对应目标线，5100 mm。一次 U 还原 5355 mm 及原关联。未选标注的几何、反应器和摘要不变。 |
| [另存与重开](../../reports/runs/dimmore-m3d05open01-d98dcb57e5284e0c83724b86c9f79e9c.jsonl) | 产品 `save_as` 只写[新 G](../../sandbox/m2/m3d05open01/G/同名测试.dwg)。旁库核对后打开。在 G 内移邻线左端，量测仍为 5100 mm。分别移目标线左右端，量测依次为 5610、6630 mm。未选标注始终为 2040 mm，两个实体的关联及非目标均已复核。 |

重开后只在内存移动端点，未把测试移动保存到 G。G 的 SHA-256 为 `C7B9AA34D7835C098827553CBF0A1B7A1E727EC0371A769237B5DF36E7FCDC50`。两次 A 的磁盘摘要均与原始空模板一致。此结论限于已实现的直线端点与对齐标注场景，不能直接推广到块内几何、曲线或其他尺寸类型。

## O02 受控矢量输出

接口、样例、WMF 专项试验与 Q05 磁盘样本见[矢量输出与离线嵌表核对](vector-export.md)。

[产品实现](../../src/GcadAI.GstarCAD/VectorExport.cs)与[试验驱动](../../tests/host/vector_export.py)均以明确的句柄、etag 和未占用的目标路径核对范围。整模型模式要求选集覆盖整个模型空间。选集模式按对象写出，不裁切与窗口边界相交的图形。

- [m3dxf01](../../reports/runs/vector-m3dxf01-13a4623f0b074703879659a232b713c2.jsonl) 使用显式引线标注样式及比例，预检因受保护对象而停止。此轮没有记录具体对象与字段，无法确认原因是样式覆盖。后续增加拒绝原因诊断，保留所有保护条件。
- [m3dxf02](../../reports/runs/vector-m3dxf02-ffcb60d7ce744f58afc0a3ae859ebaca.jsonl) 使用默认引线样式。原生 `Wblock` 生成独立数据库，按 AC1021 用 `DxfOut` 写出，再通过独立库 `DxfIn` 比较目标与依赖。[选集文件](../../sandbox/m2/m3dxf02/O02-selection.dxf)含圆弧、中文单行文字、块参照和引线共 4 个模型对象。[整模型文件](../../sandbox/m2/m3dxf02/O02-model.dxf)另含一条直线及一个圆，共 6 个模型对象。调用端独立核对实体段组码、坐标、圆弧角度、中文、块名和引线顶点。两次输出前后源图 DBMOD 均为 1，源图磁盘摘要未变，两次同名再预检均返回 `OUTPUT_EXISTS`。

- [m3wmf01 与 m3wmf02 追加核对](../../reports/runs/wmf-text-86d7f967ede7437ebb1af7858ca2671f.jsonl)发现 Arial 字符集 0 将“材料表 M3”写成 `??? M3`，四份文件均未通过中文验收。新增预检字形覆盖和无损编码验证，并在发布前逐条核实真实选用的字体和原始字节。无法核对的文字拒绝输出。
- [m3wmf03](../../reports/runs/vector-m3wmf03-0df9b234258449da923bec7737f04b48.jsonl) 通过新建的黑体样式验证原生命令。[m3wmf04 产品回执](../../reports/runs/vector-m3wmf04-3c03f2b6c7924c0594690720e7d780a2.jsonl)中[选集](../../sandbox/m2/m3wmf04/O02-selection.wmf)和[整模型](../../sandbox/m2/m3wmf04/O02-model.wmf)分别含 5 和 7 条图形记录，各含 1 条黑体文字记录，字符集 134。原始字节均为 `B2C4C1CFB1ED204D33`。[选集渲染](../../sandbox/m2/m3wmf04/O02-selection.wmf.png)与[整模型渲染](../../sandbox/m2/m3wmf04/O02-model.wmf.png)均能读出“材料表 M3”。圆弧与圆分别为 55、153 个顶点的折线。产品未修改系统变量。获准的 Lab 仅在对应请求期间临时调整 FILEDIA，命令结束后恢复原值 1 并读回。文件及文字检查通过，未验证所有几何精度。

## Q05 离线合成样本

运行 `python -I -S -B -X utf8 tests/host/embedded_sample.py`。用本机 ezdxf 1.4.5 在内存内创建一份公制 R2007 文本 DXF，包含 `TEST-OLE` 层、一个 OLE2FRAME 和一条对照直线。重新读入后，ezdxf 审计 0 错误、0 修复。[离线读取器](../../src/gcadai-python/gcad_engineering/embedded_tables.py)从 310 组拼接 6144 字节，解析 CFB 的 Package 流，读出框角 (10,70,0)、(90,20,0)，试验表 A1“型材”、B1“数量”、A2“Q355C”、B2 数值 17。链接、缺少 CFB 和损坏容器各自返回诊断。

文件接口 `inspect_embedded_tables(path)` 仅接收本机绝对路径的 UTF-8 文本 DXF，限制 64 MiB，识别实体段及块定义内记录。块定义中的位置仅为局部坐标。识别 Package 内的 OOXML 工作簿需要 olefile 和 openpyxl，公式只返回原文。未调用 Office、OLE 服务器或外部链接。该合成对象不含由真实宿主写出的应用专用包装。真实文件导出完整性、可渲染性、旧 BIFF、其他嵌入格式和原图对照仍待验证。
