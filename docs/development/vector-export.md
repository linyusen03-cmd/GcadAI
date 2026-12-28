# O02 矢量输出与 Q05 离线嵌表核对

浩辰 2026 专业版 x64，26.2.0.1226。[开发大纲](m3-plan.md) · [接口核验](m3-compatibility.md) · [单次授权](../deployment/approved-operations.md)

## 受控版矢量输出

[VectorExport.cs](../../src/GcadAI.GstarCAD/VectorExport.cs) 提供 `export_dxf` 和 `export_wmf`。图纸须为完整打开、可写且绑定正确的当前模型空间。沿用协议 v2 的 `validate`、核对影响范围、`approve_once` 和同一计划的 `apply`。每份输出单独确认。禁止自动保存、覆盖或对未知结果重发写入。

| 参数 | 约束 |
|---|---|
| `destination` | 本机规范绝对路径，扩展名匹配。父目录已存在且没有重定向，目标不存在 |
| `scope` | `selection` 只写出列出的完整对象。用 `model` 时必须列出全部模型对象。均不含布局出图，也不截断越界曲线 |
| `targets` | 1～10000 个 `{handle, etag}`，不重复，以当前图查询结果为准。按选集检验图块和样式依赖 |
| 通用绑定 | SDK 的 `Operations` 填充文档标识、空间、变化序号、图形单位和坐标约定。预检还核对源 DWG 摘要、DBMOD、模型及输出范围 |

以下只准备选集预检。调用者先核实当前文档、路径、目标行和输出目录。原生写出另需与预检编号及摘要绑定的单次授权。

```python
from gcadai.operations import Operations

ops = Operations(client, expected_dwg_path)
targets = [{"handle": row["handle"], "etag": row["etag"]} for row in confirmed_rows]
plan = ops.validate("export_dxf", {
    "destination": new_dxf_path,
    "scope": "selection",
    "targets": targets,
})
```

预检结果中的 `affected_count` 是模型对象数，另有源文件与模型摘要、目标句柄、临时文件位置、验证方式等。确认输出后核对回执中的 `destination`、`sha256`、`source_saved`、`dbmod_before` 和 `dbmod_after`。回执缺失或状态不明时按原请求编号查询，保留源图、暂存件与已生成的文件。输出文件与源图保存分开核查。

### DXF

受控版在空闲状态锁定源图。原生 `Wblock` 以原点为基点构造旁库，保留 WCS 及单位。先比对选集和依赖，再通过 `Database.DxfOut` 写出 AC1021 文本 DXF。另一新库用 `DxfIn` 读回并核对对象、几何和依赖。复查源图及文件摘要后移动到未被占用的目标路径。不同数据库中的句柄不要求相同。

当前沿用静态图块、普通曲线和文字的选集保护规则，另支持无关联注释、无自定义箭头的平面折线引线。字段、扩展数据、持久依赖、代理和不支持的类型会阻止整个批次。已测格式和对象以本页样例为限。需要审核中文实际字形时还应核对原生图面。

### WMF

受控版仅在既有 `FILEDIA=0`、空预选集、无扭转顶视图等条件下使用固定的 `WMFOUT` 参数。使用 `Editor.Command` 和确定的原生对象选集。产品不更改 `FILEDIA`，检测到文件对话框启用时返回 `WMF_DIALOG`。`Editor.UseCommandLineInterface` 的读值不能单独保证命令不会弹出文件对话框。

随安装提供的 `Help/gcad_gsv.chm` 中 `WMFBKGND.htm` 和 `WMFFOREGND.htm` 说明这两个变量用于插入 WMF 时的背景和前景显示。可读取时记录值，读取不到则标为未知。不能据此推断导出文件中实际文字颜色。

**文字必须可无损核对。** 产品预检检查选定单行文字的本机 TTF 字体、字体名称、字形覆盖和字符集编码往返。缺字或编码不符时拒绝。暂不接受多行文字、块内文字或属性、特殊符号转义、大字体及无法核对的轮廓字。生产插件不会替用户更换已有样式或字体。

发布到目标路径前，[C# 文字复核](../../src/GcadAI.GstarCAD/WmfTextProof.cs)跟踪 WMF 对象表、字体选择及保存与恢复的绘图状态，按每条 TEXTOUT 或 EXTTEXTOUT 实际选中的字体和字符集解码。逐项核对原文、字体、字符集及条数，出现丢字或多余文字时拒绝发布。仅检测有文字记录或文件中存在中文字体不能作为依据。当前字符集编号 0、1、134 分别按 Windows-1252、ASCII、代码页 936 严格核对。未知字符集、字形索引或无法确认的文字结构会停止输出。若已写入暂存件，应保留现场并按原请求编号核对。

产品和 [Python 复核程序](../../tests/host/wmf_records.py) 分别读取 WMF 文件头、记录边界、结束标志及常见图形、文字和位图记录。回执 `records.text_verified=true` 表示文字核对通过，`geometry_verified=false` 表示没有证明全部路径、文字位置或原始 CAD 几何精度。WMF 审查还应查看文件渲染结果。

## 隔离试验

[试验驱动](../../tests/host/vector_export.py) 仅供已获准的独立试验实例和项目专用空白 A 使用。要求仅打开 A，模板摘要、Lab PID、插件会话、实际活动路径、毫米单位、模型对象数 0 和 DBMOD 0 均符合。样本包含直线、圆、四分之一圆弧、中文“材料表 M3”、静态块参照和三顶点引线。选集为后四项，整模型为六项。不同模式使用全新的独立样本。下表各行都是该驱动的附加参数。

| 模式 | 参数 | 设置行为 |
|---|---|---|
| 正式 DXF | `--format dxf` | 无临时设置 |
| 正式 WMF | `--format wmf` | 既有 `FILEDIA=0` 才继续 |
| 独立 Lab 原生命令 | `--format wmf --lab-wmf --cn-style` | 仅在已授权的固定样本回调中临时调整，回调内立即恢复并复核 |
| 正式 WMF 路由与短时 Lab 配合 | `--format wmf --arm-wmf --cn-style` | 要求 A、六对象、原值 1、专用试验进程及分文件授权。产品本身不改设置 |

示例命令中的运行目录、进程及会话由本次隔离实例确定。

```powershell
python -I -S -B -X utf8 tests/host/vector_export.py --run <run> --pid <pid> --session <session> --format dxf
```

两个临时设置试验均须另有 `lab/wmf.local`，只对指定 PID 和启动时刻有效。只允许本轮获准的独立实例使用，普通产品会话不可沿用。应用程序挂起、异常退出或主线程无法处理消息时，主线程计时器不能保证恢复。遇到超时或回执缺失时停止后续请求，复核原编号、当前值和已有文件。

- [WmfFont.cs](../../tests/GcadAI.Lab/WmfFont.cs) 的 `--cn-style` 试验只在当前获准的空白 A 内存中新增样式 `M3_WMF_CN`，使用本机 `simhei.ttf` 黑体，字符集 134。读回样式并确认当前默认样式不变。合成文字创建时显式选择该新样式。
- [WmfTrial.cs](../../tests/GcadAI.Lab/WmfTrial.cs) 限定六对象及块内直线，限定选择集、输出文件名、原生参数和原图身份。在 `finally` 恢复并核对原值，主线程计时器为 5 秒。
- [WmfWindow.cs](../../tests/GcadAI.Lab/WmfWindow.cs) 的 `wmfarm` 在一次正式 WMF 预检和提交前临时调为 0。每份文件使用独立请求编号、预定句柄和路径。只接受本进程对应会话的 `export_wmf`，从本次授权开始后的日志核对 `received` 与 `vector_begin`。命令结束、异常、意外命令或 15 秒计时器到期会尝试恢复，客户端在 `finally` 通过 `wmfrestore` 再次确认。恢复不明或执行证据不足即停止，禁止自动重发。

### 实测结果

| 试验 | 已核实 | 边界 |
|---|---|---|
| [m3dxf01](../../reports/runs/vector-m3dxf01-13a4623f0b074703879659a232b713c2.jsonl) | 预检返回 `PROTECTED_OBJECT`，未提交 | 该轮未记录具体对象，原因不能确定为引线样式覆盖 |
| [m3dxf02](../../reports/runs/vector-m3dxf02-ffcb60d7ce744f58afc0a3ae859ebaca.jsonl) | 默认引线样式，[选集 DXF](../../sandbox/m2/m3dxf02/O02-selection.dxf) 4 项、[整模型 DXF](../../sandbox/m2/m3dxf02/O02-model.dxf) 6 项。独立组码检查及原生回读通过。同名重复预检均拒绝 | 未覆盖任意样式、裁剪或真实业务图 |
| [m3wmf01](../../reports/runs/vector-m3wmf01-31cc7236a2734bada1c908499634305d.jsonl) 与 [m3wmf02](../../reports/runs/vector-m3wmf02-9a6427dff0484339b3dc057d3fdfa33b.jsonl) | 原生命令、文件结构和设置恢复成功。[逐记录复核](../../reports/runs/wmf-text-86d7f967ede7437ebb1af7858ca2671f.jsonl)发现四份文件均为 Arial、字符集 0，实际字节 `3F3F3F204D33`，原文丢失为 `??? M3` | **两轮中文均未通过**。旧日志中的 pass 仅反映当时较窄的检查范围 |
| [m3wmf03](../../reports/runs/vector-m3wmf03-0df9b234258449da923bec7737f04b48.jsonl) | 专用黑体样式，Lab 原生命令输出选集和整模型，逐记录回读均为“材料表 M3” | 仅证明该试验样式的原生输出能力 |
| [m3wmf04](../../reports/runs/vector-m3wmf04-3c03f2b6c7924c0594690720e7d780a2.jsonl) | 受控产品路由逐文件授权。两份 WMF 的实际字体均为黑体，字符集 134，原始字节 `B2C4C1CFB1ED204D33`，中文和 ASCII 全部相符。FILEDIA 各自 1→0→1，命令结束回调分别在 125 和 110 毫秒恢复，客户端再次核对成功 | 已验证原图既定文字和本次合成样式，未覆盖其他字体及任意工程图 |

### m3wmf04 图面与记录对照

| 文件 | 矢量与文字记录 | 渲染复核 |
|---|---|---|
| [选集 WMF](../../sandbox/m2/m3wmf04/O02-selection.wmf)，946 字节 | 4 个源对象，1 条 POLYGON、4 条 POLYLINE、1 条 EXTTEXTOUT | [选集渲染图](../../sandbox/m2/m3wmf04/O02-selection.wmf.png)可辨认“材料表 M3”、圆弧、块内斜线及引线 |
| [整模型 WMF](../../sandbox/m2/m3wmf04/O02-model.wmf)，1502 字节 | 6 个源对象，1 条 POLYGON、6 条 POLYLINE、1 条 EXTTEXTOUT | [整模型渲染图](../../sandbox/m2/m3wmf04/O02-model.wmf.png)另见右上方圆和左下方斜线 |

两份文件均未发现解析器识别的位图记录。圆弧用 55 个顶点的折线表示，整模型的圆用 153 个顶点表示。块和引线以图形记录表示，语义和精确曲线未保留。引线末端的三角形在当前预览比例下较小，形状应结合原始路径核查。两次输出均未保存原图，DBMOD 前后均为 1。WMFBKGND 和 WMFFOREGND 现场均可读，前后值均为 0。

## Q05 离线嵌表读取

[embedded_tables.py](../../src/gcadai-python/gcad_engineering/embedded_tables.py) 独立于活动 CAD 文档。输入是已经取得的本机 UTF-8 文本 DXF，最多 64 MiB。函数只读指定文件，返回路径、SHA-256、对象数量、可读数量和记录列表。使用 olefile、openpyxl 解析 CFB 的 Package 流内的 OOXML 工作簿。没有调用 OLE、Office、WPS 或外部链接。公式按原文返回，不执行公式。

```python
from gcad_engineering.embedded_tables import inspect_embedded_tables

report = inspect_embedded_tables(local_dxf_path)
for frame in report["objects"]:
    print(frame["handle"], frame.get("points"), frame["status"])
    for cell in frame.get("cells", []):
        print(cell["sheet"], cell["address"], cell["type"], cell["value"])
```

位置来自 OLE2FRAME 的 10、11 组。若对象在块定义中，结果只表示定义内坐标，不展开多次插入或变换。记录按对象计数，外链、静态对象、损坏、缺少数据、未知类型和超限对象单独给出状态。旧 BIFF、加密包、含外链或嵌套对象的工作簿不当作普通 OOXML 表格读取。当前 CAD 选集导出保护仍不允许把 OLE 对象直接加入普通选集。

[样本生成及校验](../../tests/host/embedded_sample.py) 使用独立方式构造 CFB、XLSX 和 R2007 模型空间。默认仅内存验证，`--record` 为每轮创建新的项目内 DXF 和 JSONL，不覆盖已有结果。

```powershell
python -I -S -B -X utf8 tests/host/embedded_sample.py --record
```

本次[脱敏合成 DXF](../../sandbox/q05-bb81ab58d47c4e0dbac05cf90d5ea46f/embedded-table.dxf)为 28197 字节，SHA-256 为 `7363af555f11d4fa5bf40e65163780cd81f8f2266da7c47384e078a24e18b675`。[回执](../../reports/runs/q05-bb81ab58d47c4e0dbac05cf90d5ea46f.jsonl)记录独立重新打开后 1 个 OLE2FRAME，ezdxf 审计 0 错误、0 修复。正式文件接口读到句柄 30、TEST-OLE 层、框角 (10,70,0) 和 (90,20,0)，以及试验表的 A1“型材”、B1“数量”、A2“Q355C”、B2 数值 17。文件摘要前后一致。另在内存确认链接跳过、无 CFB、损坏容器三个反例。

该文件用于离线解析试验。合成内容没有真实应用的完整 OLE 包装和预览。尚未证明浩辰能将其作为可编辑的嵌入对象打开或原样导出。应以另行获准的真实脱敏 DXF 补测文件完整性、对象数、落点和原表单元格。
