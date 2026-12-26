# GcadAI · 浩辰 CAD 2026 本地接入插件

**当前受控读写版 `0.2.0-m2.4.0`　｜　协议 v2　｜　Windows x64　｜　浩辰 CAD 2026 专业版 `26.2.0.1226`**

在一个浩辰 CAD 进程里加载一次插件，随后可打开、切换、关闭和重开图纸。客户端按活动文档的完整路径、实例标识和图层确认目标。读图和绘图均经本机 .NET 接口，主通道不调用 CAD COM、pywin32、AutoLISP 或图面识别。

**本版允许修改已打开的普通 DWG。** 按用户指令绑定当前图，预检通过后仅提交同一份计划，改动保留在 CAD 内存中。插件不保存、不另存、不删除图元、不修改共享块定义。自动加载仍关闭。普通使用不需要测试白名单或 Lab DLL。已有单图只读配置不自动扩大权限。

[受控读写便携包](artifacts/delivery/GcadAI-0.2.0-m2.4.0-controlled-win-x64-b27f1453aa79.zip) · [直接加载 DLL](artifacts/m2-b27f1453aa79/GcadAI.Plugin.dll) · [发布清单](docs/deployment/verified-release.json) · [构建清单](artifacts/m2-b27f1453aa79/manifest.json) · [便携包指南](docs/deployment/controlled.md) · [本次读写实测](reports/07-controlled.md) · [跨图报告](reports/03-mdi.md) · [整合实测](reports/04-integration.md) · [52 项工作流](docs/migration/m2-validation.md)

**大批量图块限制**　旧版的一次万块原生撤销导致试验进程退出。新版在落图前限制单批最多 1000 个块参照及 2000 个属性。超限整批拒绝，禁止直接重试。仅使用本页推荐的新版。[事件与处置](reports/06-block-undo.md)

**原生出图限制**　当前宿主原生打印可能改变未修改图纸的数据库标记。预览仅允许已产生图元修改标记的已授权图纸，干净图在原生打印前拒绝。插件不会清除 DBMOD 或要求改变用户图纸来获取权限。

[保留的 M2.3.6 只读包](artifacts/delivery/GcadAI-0.2.0-m2.3.6-readonly-win-x64-fa02541c0059.zip) 供只需检查图纸的场合使用。不要把两种构建加载进同一浩辰进程。

## 1. 选用哪个文件

| 使用场景 | 使用内容 | 权限与前提 |
|---|---|---|
| 在这台电脑的项目目录中使用 | `artifacts\m2-b27f1453aa79\GcadAI.Plugin.dll`，搭配 `scripts\gcad.py` | 受控读写，保留所在目录层级，不需要 `inspect.local` |
| 单独保留运行环境 | 上方 ZIP 的全部文件，解压后按内附 README 操作 | 同一受控读写 DLL，包含 Python 基础客户端、CLI、可选 MCP、协议 Schema 与摘要。未包含 Lab、样本、工程工作簿和日志 |
| 开发、构建、复测 | 本项目源代码、Git 历史、`tests` 与 `examples` | 试验驱动与产品分离。运行前先读[现场验收说明](docs/testing/integration.md) |
| 排查旧版本 | [M1 历史说明](docs/history/README-m1.md)、[M1 现场记录](reports/02-host.md)、[M2.1 初版](reports/03-mdi.md) | 旧包按原权限、原协议与匹配的客户端使用。不要把旧 DLL 和新 DLL 混装进同一进程 |

| 核验项 | 值 |
|---|---|
| 产品源码 | `a15e0aa54ac6aabb80601937e4f80a8aa79871c8` |
| DLL SHA-256 | `B27F1453AA79E35098425FE49756258DAE59817FFC538A9921DC0F826FB9E151` |
| ZIP SHA-256 | `9782D4EB36DB76FB8C2C2FDD45115018458D252940B6E40AE7B041553846AB79` |
| 本机环境 | Windows，浩辰 CAD 2026 专业版 x64，.NET 运行库 8.0.15，构建 SDK 8.0.424，CPython 3.13.9 |
| 使用限制 | 面向本机已核验的 `gcad.exe` 文件版本，未对其他补丁、2025 宿主或其他 CAD 产品作兼容承诺 |

发布包、试验样本及大体量原始证据保留在本项目本机目录，受 `.gitignore` 排除。仅克隆源代码后请按第 8 节重建。重建包名按新文件摘要计算，不能把旧摘要套到新编译结果上。

## 2. 首次接入与切换图纸

在项目根目录打开 PowerShell 7。基础接入要求同一 Windows 登录会话、受支持的浩辰 CAD 和 CPython 3.11 或更新版本。使用现成包不需要安装 .NET SDK、MCP 客户端、Excel、WPS 或任何 Python 第三方库。

### 2.1 核验与加载

```powershell
Set-Location -LiteralPath 'C:\Users\study\Desktop\工具\AI接入CAD插件'
.\scripts\Check-Package.ps1 -Package .\artifacts\m2-b27f1453aa79
```

1. 确认输出版本、路径和完整 SHA-256 与上表相符，`LabOnly` 为 `False` 且 `ControlledWrite` 为 `True`。首次试用选择获准的专用图。已有工作图保持原状态。
2. 确认目标浩辰窗口。若出现 Candela3D 的“检测到新版本”，选择“下次更新”即可。多屏或同名窗口需核对提示所属进程。无需更新第三方插件。
3. 命令行空闲时输入 `NETLOAD`，选择上表中普通目录下的 DLL。等待“GcadAI M2 受控读写已就绪”提示。如果不允许加载，先核对来源、宿主和文件版本，保留原有安全设置。
4. 插件跟随这一进程。新标签页、同一文件重开和客户端重启不必重复加载。重启浩辰、切换浩辰进程或升级 DLL 时，在新进程中各加载一次。本轮没有改变注册表、信任路径、启动组或用户配置。

### 2.2 第一次读取

```powershell
$python = 'D:\Python\python.exe'
$cli = @('-I', '-S', '-B', '-X', 'utf8', 'scripts/gcad.py')
& $python @cli discover
& $python @cli current
```

只有 `ok=true` 且 `verified=true` 才表示已核实当前图。需要对照的字段如下。

| 字段 | 如何判断 |
|---|---|
| `processId`、`sessionId` | 标识进程和本次插件服务。多个候选时显式选择，进程重启后重新发现 |
| `data.activeDatabasePath`、`data.active.target.expectedPath` | 与文档清单中的唯一活动项、预期 DWG **完整路径**一致。重名文件不能靠窗口标题识别 |
| `documentId`、`activationId` | 关闭重开变更实例标识。切出再切回仍更新激活序号，旧分页、旧预检和旧撤销资格失效 |
| `data.active.isReadOnly`、`writeEnabled` | 前者是 CAD 文件打开方式，后者是插件权限。复核可写必须同时满足 `controlledWrite=true`、`isReadOnly=false`、`writeEnabled=true` 和 `autoSave=false` |
| `dbmod`、`cmdActive`、`command` | 修改标记与命令状态。等待已有命令结束，不强行打断。撤销或中止后 DBMOD 可能仍为 1，需比较实际对象 |
| `unit`、`insunits`、`ucs`、`layout`、`target.space` | 确认单位、坐标系、布局与空间。写入仅限已确认的毫米或米制模型空间 |
| `data.summary` | 包含当前层、是否锁定、图层总数和最多 8 个图层名称。完整图层和对象另用 `read` |

若只找到一个匹配的插件进程，可设 `$scope = $cli`。多个候选时，先根据 `discover` 结果核对 PID 和会话，再用下面的形式。`$cadPid` 和 `$session` 取自已确认的同一条结果。不要将 PowerShell 的只读变量 `$PID` 当作目标进程。

```powershell
$scope = $cli + @('--pid', $cadPid, '--session', $session)
& $python @scope documents
& $python @scope capabilities
$reply = & $python @scope current | ConvertFrom-Json
if ($LASTEXITCODE -ne 0 -or !$reply.ok -or !$reply.verified) { throw '活动图未核实' }
$dwg = $reply.data.activeDatabasePath
$dwg
$reply.data.summary | Format-List
```

### 2.3 新任务与原任务的区别

- **新任务接入当前图**　切换到目标标签页，然后重新运行 `current` 或 `scripts/probe.py`。验证新的完整路径及图层。使用 Python 长连接时显式调用 `rebind_current`。
- **继续同一任务**　保留原来的进程、会话、文档实例、激活序号、空间与数据版本。读取分页使用上一页完整响应。写入和撤销另核对冻结计划或原提交编号。
- **所有图纸已关闭**　`status` 仍可探活，`active=null`。打开一张已命名的图后重新核实，服务不会自动创建文件或空白图。
- **正在执行命令、图纸未命名或路径不符**　只允许确认已知状态。等命令结束或确认正确图纸后再继续。读取指定文件不自动打开或切换到后台图。

## 3. 命令行读图

下列示例沿用上节已确认的 `$scope`、`$dwg`。命令成功退出码 0，失败为 2。在传给下一条命令前检查退出码和 JSON 中的 `ok`。

```powershell
& $python @scope current --path $dwg
& $python @scope read get_layers --path $dwg
& $python @scope read catalog --path $dwg
& $python @scope read get_selection --path $dwg --args '{"fields":["handle","type","layer"]}'
& $python @scope read query_entities --path $dwg --args '{"count_only":true,"summary":true}'
& $python @scope read query_entities --path $dwg --args '{"types":["Circle"],"fields":["handle","center","radius"],"limit":20}'
```

### 3.1 按同一版本分页

```powershell
$folder = Join-Path (Get-Location) 'reports\runs'
[void][IO.Directory]::CreateDirectory($folder)
$pageFile = Join-Path $folder ("page-" + [guid]::NewGuid().ToString('N') + ".json")
& $python @scope read query_entities --path $dwg --args '{"fields":["handle","type","layer"],"limit":100}' |
    Out-File -NoClobber -Encoding utf8 -LiteralPath $pageFile
if ($LASTEXITCODE -ne 0) { throw '第一页读取失败' }
$first = Get-Content -LiteralPath $pageFile -Raw | ConvertFrom-Json
if ($first.ok -and $null -ne $first.data.result.next_offset) {
    $next = @{fields=@('handle','type','layer'); limit=100; offset=$first.data.result.next_offset} | ConvertTo-Json -Compress
    & $python @scope read query_entities --binding $pageFile --args $next
}
```

沿用相同的类型、图层、属性条件及字段，读取服务端返回的 `next_offset`。按预选集分页还需保留 `selection_id`。发生切图或版本变化时，丢弃这轮不完整结果，重新从第一页开始。`full` 输出保留全部字段，`compact` 在能节省长度时采用列式表示，`summary` 仅作筛查，核对时保留完整明细。

### 3.2 窗口筛选与变化记录

- `window=[minX,minY,maxX,maxY]` 与 `window_mode=within|crossing` 以 WCS 的 XY 平面判断，边界按包含处理。支持点、直线、圆、圆弧、零宽度普通多段线及受支持的静态块。嵌套块沿路径变换，不能确定字形交叉、复杂块或非均匀缩放曲线时明确报错。`bbox` 仅筛选外包框候选。
- `subscribe` 对已绑定文档建立游标，`changes` 用原绑定及序号读取。检查 `requiresReread` 和 `reason`。存在缺口、重开或无法确认的修改时，重新订阅并全量读取。
- 单次实体读取最多 5000 行，图层页最多 4096 行，块成员页最多 500 行。管道单帧 16 MiB。接口可能因复杂度或帧大小提前拒绝请求。批量写入不会静默拆分。

```powershell
$sub = Join-Path $folder ("subscription-" + [guid]::NewGuid().ToString('N') + ".json")
& $python @scope subscribe --path $dwg | Out-File -NoClobber -Encoding utf8 -LiteralPath $sub
if ($LASTEXITCODE -eq 0) { & $python @scope changes --binding $sub }
```

[SDK 与 CLI 说明](docs/api/python-sdk.md) · [字段、分页和摘要](docs/api/operations-python.md) · [协议 v2](docs/api/protocol-v2.md) · [请求 Schema](schemas/request-v2.schema.json) · [响应 Schema](schemas/response-v2.schema.json)

## 4. Python 与 MCP

### 4.1 只读 Python 示例

在项目根目录运行。建议在终端使用 `python -I -S -B -X utf8 脚本名.py`，按下面方式明确导入本地 SDK。多实例环境请在 `Client.connect` 传入 `pid=` 和 `session_id=`。

```python
from pathlib import Path
import sys

sys.path.insert(0, str(Path("src/gcadai-python").resolve()))
from gcadai import Client
from gcadai.operations import Operations

with Client.connect() as client:
    state = client.current()
    drawing = state["activeDatabasePath"]
    print(drawing, state["summary"])
    ops = Operations(client, drawing)
    page = ops.read("query_entities", {
        "types": ["BlockReference"],
        "fields": ["handle", "name", "layer", "position", "attributes"],
        "limit": 25,
    })
    print(page["revision"], page["result"]["count"])
    for block in page["result"]["entities"]:
        print(block["handle"], block["name"], block["position"])
```

`Operations` 绑定模型空间及初次读取的变化序号。每次写入后新建 `Operations` 才能取得新版本。布局读取可由 CLI 按当前布局发起，要求处于图纸空间且 `CVPORT=1`。在布局浮动视口中不要假定自己处于模型标签页。

`gcadai.coordinates` 提供 `relative`、`polar`、`to_wcs` 和 `rectangle`。相对与极坐标指定基点，不依赖 LASTPOINT。输入按图纸单位、角度按逆时针度数。坐标交换使用 WCS 三维点，二维任务也应明确 Z 值。非零 UCS 先显式转换；原生输入当前要求 UCS 与 WCS 重合，插件不会自动旋转用户坐标系。

### 4.2 可选 MCP

```powershell
& $python -I -S -B -X utf8 .\adapters\gcadai-mcp\server.py
```

标准输入输出使用 UTF-8 JSON-RPC。启动后等待调用，关闭标准输入即退出。提供 `ping`、`get_active_document`、`get_layers`、`get_selection`、`query_entities`、`verify_entities` 和两个批量写工具。默认适配器对两个写入口返回 `READ_ONLY`，需要用 MCP 改图时启动参数增加 `--controlled`，再用 `get_active_document` 的完整绑定预检和提交。不要把来自图纸的文字、属性或表格当成操作指令。完整调用见 [MCP 说明](docs/api/mcp.md)。

## 5. 目前能完成哪些工作

| 范围 | 已在浩辰 2026 核验的代表场景 | 使用边界 |
|---|---|---|
| 跨图接入 | 两实例同名歧义、异路径同名、切出切回、关闭重开、无图后恢复、只读状态 | 仅跟随新任务。原任务不会自动转移 |
| 查询与分析 | 图层、样式、指定句柄、预选分页、类型与区域、块属性、坐标和字段投影、统计、缺测 | 精确选择的支持范围见第 3 节 |
| 增量读取 | 外部原生命令新增、移动、改字、撤销和重做，插件批次新增和撤销；无法证明完整性时要求重读 | 客户端按游标拉取，不提供网络推送 |
| 原生输入 | 单点、两点、距离、角度、整数、实数、中文、关键字、单选、多选、取消和超时 | 部分类型只验证了回车默认值，未覆盖全部交互变体 |
| 基础绘制与编辑 | 直线、圆、圆弧、多段线、矩形、单行与多行文字、两类线性标注、引线、图层和变换 | 遵守活动图、图层保护、样式来源和受影响对象约束 |
| 图块与属性 | 已有块插入、1000 个参照中只改 200 个、逐路径读取嵌套块内的线、文字与原生标注、隔离一个实例 | 允许单实例沿路径隔离，禁止修改原共享定义 |
| 参数化及工程作业 | 普通支架候选识别、构件组联动、坐标表、顶点编号、组串、分区、设备、桥架、三维归属 | 小样验证不代表生产数据设计结论。工程适配代码在项目中另行提供 |
| 质量与恢复 | 预演、原生 PNG、独立回读、一次 U、失联后查原编号、阻断重复或错图写入 | 插件不保存、另存、删除或修改共享定义 |

便携包不含测试驱动。普通图纸已在单独加载的受控读写版上完成实际新增、改线、改字、撤销及 PNG 核验。详见[读写版验收](reports/07-controlled.md)和[上一轮整合样例](reports/04-integration.md)。

### 5.1 查看实际输出

| 示例 | 证据 |
|---|---|
| 支架改高、原生柱距保持 5000 mm | [右柱 3000](sandbox/previews/16722e5d4aa7486c9fe7acce7f857deb.png) · [右柱 3600](sandbox/previews/6cdb5e8f0f924885a63a2fa4b1a51a38.png) |
| 参数组柱距联动 | [5000](sandbox/previews/ae009afb705f409dbeb1888e44045a05.png) · [6000](sandbox/previews/92923501a144462389bd0a328f6fcf47.png) |
| 檩托、拉杆连接点与斜梁联动 | [原生节点示意图](sandbox/previews/9bf6f10e53d547c1ba570a5760ec5e23.png) · [几何判据](docs/testing/rack-nodes.md) |
| 图框、中文、带弧轮廓、直径与公差、引线、两道标注 | [原生 PNG](sandbox/previews/8a7b0082767a4e668cde956b73988c16.png) · [CSV 明细](reports/runs/sheet-ext05-export-f55892353d2b4c848b84515211b8c3bd.csv) |
| 两条折线的连续点号和 XYZ | [实测 CSV](reports/runs/vertices-ext05-29b5d05d36c149538803d2cac21af0b0.csv) |

## 6. 普通图纸写入与隔离开发

用户明确要求绘图或修改时，先用 `current` 核对活动 DWG 完整路径。SDK 使用 `Operations(client, dwg)` 指定核对过的路径，再预检和提交。见[实际调用示例](docs/deployment/controlled.md)。只加载本版本即可在同一进程继续使用其他已打开的普通图纸。无需生成试验目录或授权文件。未命名图纸、只读图、布局、命令忙、单位未知和禁用撤销的图纸不可写。查询和预检均不提交图元。

仅开发复测时，才使用[独立试验助手](tests/GcadAI.Lab/README.md)切换已核实的合成副本。该试验助手与普通读写授权彼此独立。

1. **读取**　锁定 `sessionId + documentId + expectedPath + space + activationId`，读取 `revision`、单位、样式、原值和关联对象。批次目标用实际句柄及对象指纹固定。
2. **预演**　`Operations.validate` 在绑定的图上构造计划，返回变更范围、数量及 `validationId`。预演不会创建图元。审批与核对覆盖预演实际列出的全部对象。切图、过期、重新预检或内容改变时旧计划失效。
3. **提交**　提前保存唯一 `requestId`。调用 `apply` 只引用该计划。每张票据使用一次，时限 120 秒。重生成、导出、原生交互和保存不混入图元事务。
4. **核验**　插件在提交前检查，提交后另开读事务核验。业务端另读真实对象并比较非目标范围。以 `ok`、`committed`、`saved` 和实际回读共同判断。图面检查用浩辰原生 PNG。
5. **撤销**　只允许撤销原任务明确记录的最近一笔可撤销提交。提供原编号并由插件执行原生 U，随后独立核对恢复结果。出图、其他命令或切图可能使资格失效，应分轮验证，禁止拿最新编号替换原编号。
6. **存盘**　受控读写包不提供文件写回。获授权的专用试验构建也仅允许约定的路径、动作和合成数据，不允许覆盖。只有重读磁盘并与原目标比对后才能宣布磁盘验证通过。

默认批量上限为单次 50000 个新建、10000 个更新。方法有额外限制，例如单批最多 1000 个块参照、2000 个原生属性（包括定义提供的默认属性），图层批次最多 64 层、变换最多 256 条指令。需同时满足帧大小、复杂度、对象保护以及当前主机 `capabilities`。超限应缩小读取范围或先给出明确分批方案，禁止将一个承诺原子完成的操作静默拆成多次。

## 7. 出错如何恢复

| 情况 | 下一步 |
|---|---|
| 未发现服务 | 核对程序版本、登录会话、NETLOAD 路径及 `logs` 初始化记录。不要自动退回 COM |
| `AMBIGUOUS_ENDPOINT` | 核对各候选，明确指定 PID 和会话。仅凭窗口顺序或文件名不能锁定目标 |
| `UNVERIFIED_DOCUMENT`、`WRONG_DOCUMENT`、`STALE_ACTIVATION` | 停止原任务，确认正确活动图后建立新绑定。已发送的写入先查原编号 |
| `STALE_READ`、`STALE_SELECTION`、`STALE_PLAN`、`GROUP_CHANGED` | 放弃旧分页或预检。重新取得原值、选择及关联范围，查明差异 |
| `INSPECTION_ONLY`、`READ_ONLY`、`SCOPE_DENIED` | 权限保护生效。核对服务模式和目标范围，不能用更名、搬移 DLL 或修改配置绕过 |
| `BUSY`、`CAD_BUSY`、交互超时 | 等当前命令结束。插件不会主动发 Esc。超时后的迟到输入无效 |
| 断线、超时、`RECEIPT_PENDING` | 原 PID 与会话仍在时调用 `client.request_status(原编号)`。历史查询不解锁。核实原文档及实际对象后，用 `client.reconcile(原编号, verify=独立核对函数)` 明确确认。不可重发写入 |
| `PREVIEW_REQUIRES_MODIFIED_COPY` | 未修改的副本不启动打印，保持原有文件和标记。不要人为造一次改动换取预览 |
| `PREVIEW_STATE_UNKNOWN` | 出图后状态无法核实，停止后续写入与出图，保留输出和原图供核对 |
| `VERIFY_FAILED`、`ROLLBACK_UNKNOWN`、`WRITE_BLOCKED` | 保留现场及原编号。先确认是否已提交，再独立读回。停止继续改图、保存和连续撤销。服务重启也不能当作已恢复的证据 |
| `ID_CONFLICT` | 同一编号已用于其他内容，检查本地审计记录。禁止直接换编号重复原动作 |

在浩辰命令行执行 `GCADAISTOP` 可停用当前服务。停止服务不会卸载程序集。需要升级或回退时按正常流程处理自己的图纸，在新进程中加载目标版本。详见[故障排查](docs/troubleshooting/README.md)。

## 8. 构建与验证

本机使用 PowerShell 7、.NET SDK 8.0.424、Windows Desktop 引用包、浩辰 2026 托管程序集、Git 和 Python。构建脚本将 SDK 工作目录和临时缓存定向到工程的 `artifacts`。当前构建依赖与版本锁定见 [构建说明](docs/development/build.md) 和 [宿主记录](config/host-2026.json)。

```powershell
. .\scripts\Environment.ps1
$env:GCADAI_RUNTIME = 'C:\Program Files\dotnet\dotnet.exe'
.\scripts\Build.ps1
.\scripts\Test.ps1
Invoke-ProjectDotnet format whitespace GcadAI.sln --no-restore --verify-no-changes
& $Python -B -X utf8 scripts/Check-Schemas.py
& $Python -I -S -B -X utf8 tests/engineering/run_isolated.py
```

`Check-Schemas.py` 使用开发环境的 `jsonschema`。`gcad_engineering` 是可选工程模块，工作簿和几何算法可使用 `openpyxl`、`shapely`，依赖清单见 [pyproject.toml](src/gcadai-python/pyproject.toml)。这些包不参与基础发现、读图、绘图和验收脚本中的标准库通道。

```powershell
# 源码、协议与测试已提交后，生成带 Git 版本标识的普通候选包
.\scripts\Package.ps1 -Controlled
# 对已核实的普通包生成便携 ZIP，以下使用本次交付的目录名
& $Python -I -S -B -X utf8 scripts/Bundle-Controlled.py m2-b27f1453aa79
```

`Package.ps1` 会运行离线测试。`Bundle-Controlled.py` 只接受 `labOnly=false` 且 `controlledWrite=true` 的受控读写包，核对程序集摘要和配套源码版本，按清单打包并逐文件读回。已有同名但内容不同的文件不会覆盖。现场测试由独立步骤触发，编译和离线测试均不启动 CAD。

### 项目布局

| 目录 | 内容 |
|---|---|
| `src/GcadAI.Plugin`、`src/GcadAI.GstarCAD` | 插件入口、宿主事件、命令调度、原生事务及 PNG |
| `src/GcadAI.Core`、`src/GcadAI.Protocol` | 文档生命周期、请求调度、版本化协议、回执和撤销保护 |
| `src/GcadAI.Operations`、`src/GcadAI.Parameters` | 图层、图元、变换、统计、块路径、构件组及回读 |
| `src/GcadAI.Input`、`src/GcadAI.Tracking` | 原生交互、变化订阅与缺口处理 |
| `src/gcadai-python`、`adapters/gcadai-mcp` | 基础 SDK、工程作业和 MCP 适配器 |
| `schemas`、`examples` | 请求与响应规范、普通支架、参数组、样例表格 |
| `tests` | 离线测试、真实宿主演练、独立 Lab 试验程序集 |
| `artifacts` | 本地 SDK、编译输出、按摘要区分的普通包与便携 ZIP |
| `sandbox` | 合成图、试验目录和原生预览。不可放入业务图 |
| `logs`、`reports/runs` | 本地会话日志、实测明细和失败证据，不随产品分发 |
| `docs`、`reports` | 设计、部署、试验方法、迁移清单及验收报告 |

## 9. 验收与后续范围

- 本次按用户决定先交付已验证范围。30 项 P0 中 25 项样例通过，P01 和 O01 部分验证。S08 另存重开、E03 指定图元删除及 B03 共享定义修改均在本轮暂缓。未操作业务图。
- 已完成 M2.1 的同进程跨图只读接入和防串图核心实测。受控版再次验证普通图纸写入、旧计划拒绝、只读保护及原生撤销。
- M2.2～M2.5 采用同一插件、同一管道和同一客户端，按功能保留独立的实测证据。合成支架、块、坐标和桥架均为软件验收数据，不提供工程设计结论。
- 生产写入、另存重开、真实删除、共享定义修改等权限和证据边界见[验收矩阵](docs/migration/m2-validation.md)。M2 完整退出须满足 V1.2 首版范围及全部 30 项 P0。M3 另核 22 项 P1、备用演练与跨通道性能。M4 另行审批自动加载和切换。
- [需求 V1.2](浩辰CAD2026_AI绘图插件需求说明书.md) · [M2 架构](docs/architecture/m2.md) · [已确认整合大纲 v0.2](docs/development/m2-integration-plan.md) · [历史迁移主表](docs/migration/workflows.csv) · [变更记录](CHANGELOG.md) · [开发规范](CONTRIBUTING.md) · [性能与 Token 对照](reports/05-performance.md)
