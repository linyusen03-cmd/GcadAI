# GcadAI · 浩辰 CAD 2026 本地接入插件

**M3.6 候选版 `0.3.0-m3.6.0-rc.1`**　｜　协议 v2　｜　Windows x64　｜　浩辰 CAD 2026 专业版 `26.2.0.1226`

[单 DLL 交付文件](artifacts/delivery/M3.6.0-rc.1/GcadAI.Plugin.dll) · [版本与摘要](docs/deployment/verified-release.json) · [验收报告](reports/11-m3-acceptance.md) · [52 项逐项结果](docs/migration/m3-validation.md) · [可筛选清单](docs/migration/m3-validation.csv) · [性能对照](reports/12-m3-performance.md) · [备用演练](reports/13-m3-recovery.md)

在浩辰中用 `NETLOAD` 加载一次。一个进程可以连续处理多张图，每次操作都要按完整路径、文档标识、激活序号和工作空间核对实际目标。主通道通过本机命名管道和浩辰 .NET 接口工作。内嵌 Windows 客户端可独立运行，Python 和 MCP 为可选入口。

**默认不保存。** 普通绘图、表格填值、视口修改只改内存。保存、另存、删除、共享定义修改及其他专项操作共 11 项，均需针对本图和本次预检单独批准。无自动加载，无自动切换备用通道。用户在执行中自行切图时，旧请求会失效。先查原请求结果，避免重复提交。

**当前进度**　V1.2 规定的 30 项 P0 和 22 项 P1 按样例分项验证。主要证据来自本机同版 DLL 和项目合成图，现场输入由用户实际操作。未对真实业务总图、其他电脑或其他补丁作兼容承诺。见[版本记录和验证边界](reports/11-m3-acceptance.md)。M4 默认通道切换及自动加载未启用。

| 常用任务 | 接口与说明 |
|---|---|
| 比对已打开的新图和旧图 | [跨图与只读比对](docs/api/documents.md)支持明确指定打开、恢复和关闭临时只读文档 |
| 读取原生材料表、复制模板和改指定格 | [表格](docs/api/tables-3.md)按布局、句柄及从 0 开始的行列号定位 |
| 标注、引线、图案填充、几何边界 | [标注和轮廓](docs/api/detail-3.md)包括受控重绑、边界核查和精确几何计算 |
| 三图元成块、单双串换块、独立 DWG | [图块及选集](docs/api/blocks-3.md)说明定义与参照的不同影响范围 |
| 视口、A3 成套图、DXF、WMF 和嵌表 | [视口](docs/api/viewports.md) · [多页 PDF](docs/api/plot-pdf.md) · [矢量导出和嵌表](docs/development/vector-export.md) |
| 坐标台账、抱箍、跨页审查、箱变、用地 | [工程作业](docs/api/engineering-3.md)和本机可选 Python 工程模块，明确单位、原点、轴序及复算规则 |
| 保存、删除或其他高影响操作 | [单次授权](docs/deployment/approved-operations.md)和[协议 v2](docs/api/protocol-v2.md) |

**大批量图块限制**　旧版的一次万块原生撤销导致试验进程退出。新版在落图前限制单批最多 1000 个块参照及 2000 个属性。超限整批拒绝，禁止直接重试。[事件与处置](reports/06-block-undo.md)

**原生预览**　未改动模型用浩辰原生离屏设备输出 PNG，已有对象改动的模型沿用原生打印。两种路径均核对图纸、视图、布局、选择、图层和修改标记。限可写且已获准的模型空间，使用未旋转俯视图。离屏路径不会提交空白图像，也不会回退到可能改变修改标记的打印方式。

[保留的 M2.3.6 只读包](artifacts/delivery/GcadAI-0.2.0-m2.3.6-readonly-win-x64-fa02541c0059.zip) 供只需检查图纸的场合使用。不要把两种构建加载进同一浩辰进程。

## 1. 选用哪个文件

**两个已知限制。** 在已保存的干净图中单独建空层，若浩辰没有标记对象修改，插件会返回 `DIRTY_FLAG_MISSING` 并中止。先读回图层和原请求状态，不要直接重发。本轮确认建层和实际图元同批提交可用。WMF 输出要求 `FILEDIA=0` 且字体与字符集可核验。正式插件不切换该变量，遇到交互风险会拒绝输出。生产图纸不得套用试验授权。

| 使用场景 | 使用内容 | 权限与前提 |
|---|---|---|
| 换电脑或本机使用 | [GcadAI.Plugin.dll](artifacts/delivery/M3.6.0-rc.1/GcadAI.Plugin.dll)，1091584 字节，约 1.04 MiB | 复制这个文件，放在浩辰允许加载的本地目录。无需原项目目录、Python 或开发工具即可执行基础读写 |
| 回退或单独试用 | [M2.6.0 首版](artifacts/delivery/M2.6.0/GcadAI.Plugin.dll) · [M3.1.1 跨图和表格版](artifacts/delivery/M3.1.1/GcadAI.Plugin.dll) | 在新进程中只加载其中一版。旧版不理解新增方法，先核实版本和能力 |
| 历史内存版 | [M2.4.1 单 DLL](artifacts/delivery/M2.4.1/GcadAI.Plugin.dll) | 退出本次服务后在新浩辰进程加载，恢复旧版内存读写能力，禁用保存、另存、删除及共享定义修改 |
| 历史回退 | [M2.4.0 ZIP](artifacts/delivery/GcadAI-0.2.0-m2.4.0-controlled-win-x64-b27f1453aa79.zip) | 仅旧版需保留目录结构，见[原部署说明](docs/deployment/controlled.md) |
| 开发、构建、复测 | 本项目源代码、Git 历史、`tests` 与 `examples` | 试验驱动与产品分离。运行前先读[现场验收说明](docs/testing/integration.md) |
| 排查旧版本 | [M1 历史说明](docs/history/README-m1.md)、[M1 现场记录](reports/02-host.md)、[M2.1 初版](reports/03-mdi.md) | 旧包按原权限、原协议与匹配的客户端使用。不要把旧 DLL 和新 DLL 混装进同一进程 |

| 核验项 | 值 |
|---|---|
| 产品源码 | `2911b2fda67dba34b81b7805cf048c0d0c49081e` |
| DLL SHA-256 | `9B9F00B6BC9E3804F03A2CD0A73F0F5285D401B197EC4B9125C7C2E1A63742EA` |
| 内嵌客户端 | Windows .NET Framework 控制台程序，Python SDK、CLI、MCP 源文件和协议文件 |
| 本机环境 | Windows，浩辰 CAD 2026 专业版 x64，.NET 运行库 8.0.15，构建 SDK 8.0.424，CPython 3.13.9 |
| 使用限制 | 面向本机已核验的 `gcad.exe` 文件版本，未对其他补丁、2025 宿主或其他 CAD 产品作兼容承诺 |

发布包、试验样本及大体量原始证据保留在本项目本机目录，受 `.gitignore` 排除。仅克隆源代码后请按第 8 节重建。重建包名按新文件摘要计算，不能把旧摘要套到新编译结果上。

## 2. 首次接入与切换图纸

在目标电脑使用同一 Windows 用户和登录会话。确认本机有浩辰 CAD 2026 专业版 x64 及其运行库，允许启动 .NET Framework 客户端。无需安装 SDK。插件不会为其他电脑配置 AI 工具，也不会自动运行客户端。

### 2.1 核验与加载

1. 仅复制上方 DLL。用 `Get-FileHash -LiteralPath 'D:\CAD工具\GcadAI.Plugin.dll'` 核对 SHA-256，示例路径请替换为实际路径。
2. 打开目标 DWG，空闲时执行 `NETLOAD`，选择 DLL。看到受控读写就绪和本机客户端路径后即可接入。遇到宿主限制应检查来源、版本和单位管理策略，保留原有安全设置。
3. 同一浩辰进程切图及重开 DWG 无需重复加载，重启浩辰或升级需在新进程加载一次。切图后重新读取并核对完整路径与图层。不要沿用旧图的写入计划。
4. 默认缓存位于 `%LOCALAPPDATA%\GcadAI\portable\<构建标识>`。首次加载释放资源，再次加载校验内容。若文件不一致，停止并保留现场核查。`logs`、`plans` 和 `sandbox\previews` 可能含图纸信息，不随 DLL 分发。测试可用进程级 `GCADAI_PORTABLE_HOME` 指向独立本地目录。

### 2.2 无 Python 读写

下例适用于本页列出的这一版。重建或升级后以 CAD 输出的客户端路径为准。

```powershell
$runtime = Join-Path $env:LOCALAPPDATA 'GcadAI\portable\1483897d7e3a4df0a9b51ae67fe1c32a'
$gc = Join-Path $runtime 'gcadai.exe'
& $gc discover
& $gc current
$dwg = 'D:\图纸\示例.dwg'   # 替换为已核实的目标
& $gc read --path $dwg --method get_layers
& $gc read --path $dwg --method query_entities
```

多个实例时，按 `discover` 的结果在动作名后补上 `--pid 进程号 --session 会话号`。只用当前用户有权访问的本机进程。

| 步骤 | 参数示例，接在 `& $gc` 后 |
|---|---|
| 预检已授权的绘制 | `validate --path $dwg --method create_entities_batch --input .\args.json`，文件为 UTF-8 业务参数对象，核对预检内容与 `commitRequestId` |
| 提交一次 | `apply --path $dwg --plan $id`，`$id` 来自上一步 `data.validationId`。只提交核对过的原计划，随后独立读回对象 |
| 受控撤销 | `undo --path $dwg --source $requestId`，仅对满足条件的最后一次提交执行 |
| 异常恢复 | 保留原进程、会话及提交号，用 `request_status --pid $processId --session $sid --source $requestId` 查询，超时不要重发 |

**需逐次授权的操作**　先预检，核对图纸、对象、保存位置、影响范围和预演摘要。用户明确同意后，使用 `apply --path $dwg --plan $id --approval .\approval.json` 提交同一计划。程序不会替你作授权决定。完整步骤见[专项操作](docs/deployment/approved-operations.md)。

| 类型 | `capabilities.approvalMethods` 中的受控方法 |
|---|---|
| 保存与独立文件 | `save`、`save_as`、`export_selection`、`export_dxf`、`export_wmf`、`plot_pdf` |
| 删除及共享影响 | `erase_entities`、`trim_table`、`update_shared_definition`、`rename_block` |
| 原生关联修复 | `reassociate_dimension` |

只有 `save` 成功会写回源 DWG。其他文件任务必须使用新路径。另存、导出或出图返回 `saved=true` 代表已核实新文件，同时应有 `source_saved=false`。

### 2.3 可选 Python 接口

后续 Python 示例使用 PowerShell 7 与 Python 3.11+。可在项目根目录运行，也可以先 `Set-Location -LiteralPath $runtime` 使用已释放的客户端。需自行提供样例和输入数据。MCP 入口为 `adapters\gcadai-mcp\server.py`，需配置支持本地 stdio 的客户端。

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
| `data.active.isReadOnly`、`writeEnabled` | 前者是 CAD 文件打开方式，后者是插件权限。模型空间常规写入必须同时满足 `controlledWrite=true`、`isReadOnly=false`、`writeEnabled=true` 和 `autoSave=false` |
| `dbmod`、`cmdActive`、`command` | 修改标记与命令状态。等待已有命令结束，不强行打断。撤销或中止后 DBMOD 可能仍为 1，需比较实际对象 |
| `unit`、`insunits`、`ucs`、`layout`、`target.space` | 确认单位、坐标系、布局与空间。普通几何写入限毫米或米制模型空间。当前纸空间另查 `tableWriteEnabled`、`viewportWriteEnabled`。PDF 仅限毫米图 |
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

### 2.4 新任务与原任务的区别

- **新任务接入当前图**　切换到目标标签页，然后重新运行 `current` 或 `scripts/probe.py`。验证新的完整路径及图层。使用 Python 长连接时显式调用 `rebind_current`。
- **继续同一任务**　保留原来的进程、会话、文档实例、激活序号、空间与数据版本。读取分页使用上一页完整响应。写入和撤销另核对冻结计划或原提交编号。
- **所有图纸已关闭**　`status` 仍可探活，`active=null`。打开一张已命名的图后重新核实，服务不会自动创建文件或空白图。
- **正在执行命令、图纸未命名或路径不符**　只允许确认已知状态。等命令结束或确认正确图纸后再继续。常规读取不自动打开或切换后台图。另行指定旧图时按下节处理。

### 2.5 让 Codex 接入

在允许执行本机命令的 Codex 会话中，先告诉它本机客户端的完整路径和目标，尤其是同一电脑存在多个构建或多个进程时。可以直接给出这段要求。

> 使用本机 GcadAI 的 gcadai.exe 接入浩辰 2026 当前图纸。先 discover，再按 PID 和会话查询 current、图层及一个对象。返回完整路径、只读状态、修改标记、当前布局和图层。只检查，不切图、不写入、不用 COM。若有多个候选，列出供我指定。

加载 DLL 不会自动给另一台电脑上的 AI 提供执行权限或注册 MCP。使用本机控制台程序无需另装 Python。历史 DLL、只读版和受控版的能力不同，以实际 `capabilities` 为准。

### 2.6 显式跨图和自动恢复

普通读取不改变活动图。要求比对旧版时，使用 `document` 动作或 [`comparing_document`](docs/api/documents.md)。旧图已经打开时只选定该文档。本次允许只读打开的新文档，可以明确要求比对结束时关闭。恢复前会核对本次切换凭据、当前图、原图和变化状态。切换过程发生外部操作时停止，不抢回活动图。一个图中的句柄或表格坐标不能单独作为另一个图的定位依据。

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

`Operations` 绑定当前模型或布局名称及初次读取的变化序号。写入、出图或切换后重新创建 `Operations`。纸空间操作须退出浮动视口，确认 `CVPORT=1`。在布局浮动视口中不要假定自己处于模型标签页。

`gcadai.coordinates` 提供 `relative`、`polar`、`to_wcs` 和 `rectangle`。相对与极坐标指定基点，不依赖 LASTPOINT。输入按图纸单位、角度按逆时针度数。坐标交换使用 WCS 三维点，二维任务也应明确 Z 值。非零 UCS 先显式转换。原生输入当前要求 UCS 与 WCS 重合，插件不会自动旋转用户坐标系。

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
| 增量读取 | 外部原生命令新增、移动、改字、删除、撤销和重做，插件批次增删改及撤销。无法证明完整性时要求重读 | 客户端按游标拉取，不提供网络推送 |
| 原生输入 | 单点、两点、距离、角度、整数、实数、中文、关键字、单选、多选、取消和超时 | 部分类型只验证了回车默认值，未覆盖全部交互变体 |
| 基础绘制与编辑 | 直线、圆、圆弧、多段线、矩形、单行与多行文字、两类线性标注、引线、图层和变换 | 遵守活动图、图层保护、样式来源和受影响对象约束 |
| 图块与属性 | 已有块插入、1000 个参照中只改 200 个、逐路径读取嵌套块内的线、文字与原生标注、隔离一个实例 | 一般使用按路径隔离。改共享定义需逐次授权，当前支持直线端点和普通单行文字原文 |
| 参数化及工程作业 | 普通支架候选识别、构件组联动、坐标表、顶点编号、组串、分区、设备、桥架、三维归属 | 参数组随 DWG 重开，按持久标识核对。可选工程模块需 Python 及相应依赖 |
| 质量与恢复 | 预演、原生 PNG、独立回读、一次 U、失联后查原编号、阻断重复或错图写入 | 文件操作和删除需逐次授权。另存副本不切换活动图。磁盘保存不能用 U 恢复 |

便携包不含测试驱动。普通图纸已在单独加载的受控读写版上完成实际新增、改线、改字、撤销及 PNG 核验。详见[读写版验收](reports/07-controlled.md)和[上一轮整合样例](reports/04-integration.md)。

### 5.1 查看实际输出

| 示例 | 证据 |
|---|---|
| M3 双表对照，复制后单独填写 Q355D 和批次 | [模板与副本](sandbox/m2/m3rcclone/clients/1483897d7e3a4df0a9b51ae67fe1c32a/sandbox/previews/3bc4e857dabe48ae8134a19310786c15.png) · [调整后的表格](sandbox/m2/m3rcformat/clients/1483897d7e3a4df0a9b51ae67fe1c32a/sandbox/previews/11292d0b6ec3481f9101f3b777bf8b41.png) |
| 半径、直径、角度、引线和填充 | [原生图面](sandbox/m2/m3rcann/clients/1483897d7e3a4df0a9b51ae67fe1c32a/sandbox/previews/8e242675278e432eb5516f18c58395d0.png) |
| 两页 A3，彩色横图和单色竖图 | [按布局图框打印](sandbox/m2/m3rcv1/plot-paper-bfac1f1c181f437bb698caf0b87f14d4.pdf) · [按模型图框打印](sandbox/m2/m3rcpdf/plot-model-95bb11b8f0314fb5bf8fd8f1c4918500.pdf) |
| 图块与独立 DWG | [选集](sandbox/m2/m3rcblk/B05-selection.dwg) · [整图](sandbox/m2/m3rcblk/B05-full.dwg) |
| 原生文件导出 | [选集 DXF](sandbox/m2/m3rcdxf/O02-selection.dxf) · [WMF 图面](sandbox/m2/m3rcwmf/O02-selection.wmf.png) |
| 抱箍、用地、现场顶点选择 | [材料表联动](sandbox/m2/m3rcvis/clients/1483897d7e3a4df0a9b51ae67fe1c32a/sandbox/previews/572abff40bf74838b241ff18ca4397cb.png) · [区域扣重](sandbox/m2/m3rcvis/clients/1483897d7e3a4df0a9b51ae67fe1c32a/sandbox/previews/7eb17276991746c0b7d718f3310414d1.png) · [实选顶点 CSV](reports/runs/extra-p0-m3ha02-vertices-e842e33297224b369f3f0421453cf48e.csv) |
| M2 支架改高、原生柱距保持 5000 mm | [右柱 3000](sandbox/previews/16722e5d4aa7486c9fe7acce7f857deb.png) · [右柱 3600](sandbox/previews/6cdb5e8f0f924885a63a2fa4b1a51a38.png) |
| 参数组柱距联动 | [5000](sandbox/previews/ae009afb705f409dbeb1888e44045a05.png) · [6000](sandbox/previews/92923501a144462389bd0a328f6fcf47.png) |
| 檩托、拉杆连接点与斜梁联动 | [原生节点示意图](sandbox/previews/9bf6f10e53d547c1ba570a5760ec5e23.png) · [几何判据](docs/testing/rack-nodes.md) |
| 图框、中文、带弧轮廓、直径与公差、引线、两道标注 | [原生 PNG](sandbox/previews/8a7b0082767a4e668cde956b73988c16.png) · [CSV 明细](reports/runs/sheet-ext05-export-f55892353d2b4c848b84515211b8c3bd.csv) |
| 两条折线的连续点号和 XYZ | [实测 CSV](reports/runs/vertices-ext05-29b5d05d36c149538803d2cac21af0b0.csv) |

## 6. 普通图纸写入与隔离开发

用户明确要求绘图或修改时，先用 `current` 核对活动 DWG 完整路径。SDK 使用 `Operations(client, dwg)` 指定核对过的路径，再预检和提交。见[方法示例](docs/api/operations-python.md)。只加载本版本即可在同一进程继续使用其他已打开的普通图纸。一般绘图无需试验目录或专项授权文件。未命名图纸、只读图、命令忙、单位未知和禁用撤销的图纸不能写。纸空间只开放明确的表格、视口及打印操作。查询和预检均不提交图元。

仅开发复测时，才使用[独立试验助手](tests/GcadAI.Lab/README.md)切换已核实的合成副本。该试验助手与普通读写授权彼此独立。

1. **读取**　锁定 `sessionId + documentId + expectedPath + space + activationId`，读取 `revision`、单位、样式、原值和关联对象。批次目标用实际句柄及对象指纹固定。
2. **预演**　`Operations.validate` 在绑定的图上构造计划，返回变更范围、数量及 `validationId`。预演不会创建图元。审批与核对覆盖预演实际列出的全部对象。切图、过期、重新预检或内容改变时旧计划失效。
3. **提交**　提前保存唯一 `requestId`。调用 `apply` 只引用该计划。每张票据使用一次，时限 120 秒。重生成、导出、原生交互和保存不混入图元事务。
4. **核验**　图元批次在事务内检查，提交后另开读事务核验。业务端另读真实对象并比较非目标范围。以 `ok`、`committed`、`saved` 和实际回读共同判断。图面检查用浩辰原生 PNG，成套输出还须渲染并检查 PDF。
5. **撤销**　只允许撤销原任务明确记录的最近一笔可撤销提交。提供原编号并由插件执行原生 U，随后独立核对恢复结果。出图、其他命令或切图可能使资格失效，应分轮验证，禁止拿最新编号替换原编号。
6. **存盘**　独立预检并确认本图全部未保存改动。原位保存先保留备份，另存只接受全新目标。磁盘重读后核对 `saved`、`source_saved`、`disk_verified`、`destination` 和文件摘要。保存异常不得盲目重试。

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
| `EMPTY_PREVIEW` | 离屏窗口无可见内容。核对范围、单位、图层和模型空间 |
| `APPROVAL_REQUIRED`、`APPROVAL_MISMATCH` | 缺少明确授权或与预检不符。停止提交，先复核用户决定、完整路径、方法和摘要 |
| `BACKUP_EXISTS`、`OUTPUT_EXISTS` | 先核对备份保留方案或指定新的目标。不得覆盖已存在的另存文件 |
| `SAVE_UNKNOWN`、`SAVE_VERIFY_FAILED` | 已停写。保留源图、备份、暂存件和输出，查原编号与磁盘状态，禁止重放 |
| `WRONG_SHEET`、`SHEET_NUMBER`、`VIEWPORT_TOPOLOGY` | 按实际图签、布局和视口重新定位，核对文字是否在出图范围内 |
| `WRONG_PLOT_SPACE`、`PDF_EMPTY_PAGE`、`NO_DEVICE` | 分开模型和布局批次，检查方向、范围、出图设备和原始内容。不可只验页数 |
| `WMF_CHARSET`、`WMF_FONT`、`WMF_TEXT_LOSS` | 原文字体、编码或输出记录无法保证字形和原文一致。不要发布暂存件 |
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

`Check-Schemas.py` 使用开发环境的 `jsonschema`。`gcad_engineering` 是可选工程模块，工作簿和几何算法可使用 `openpyxl`、`shapely`，解析 CFB 中的嵌入工作簿还需 `olefile`。依赖清单见 [pyproject.toml](src/gcadai-python/pyproject.toml)。这些包不参与基础发现、读图、绘图和验收脚本中的标准库通道。

```powershell
# 源码、协议与测试已提交后，生成带 Git 版本标识的普通候选包
.\scripts\Package.ps1 -Controlled
```

`Package.ps1` 会运行离线测试。受控构建会编译并内嵌客户端。用 `Check-Package.ps1 -Package <构建目录>` 核对 SingleFile、ControlledWrite 和摘要，只分发经实测的 DLL。旧 ZIP 打包脚本不接受本版。现场测试由独立步骤触发，编译和离线测试均不启动 CAD。

### 项目布局

| 目录 | 内容 |
|---|---|
| `src/GcadAI.Plugin`、`src/GcadAI.GstarCAD` | 插件入口、宿主事件、命令调度、原生事务、受控文件写出及打印 |
| `src/GcadAI.Core`、`src/GcadAI.Protocol` | 文档生命周期、请求调度、版本化协议、回执和撤销保护 |
| `src/GcadAI.Operations`、`src/GcadAI.Parameters` | 图层、图元、变换、统计、块路径、构件组及回读 |
| `src/GcadAI.Input`、`src/GcadAI.Tracking` | 原生交互、变化订阅与缺口处理 |
| `src/gcadai-python`、`adapters/gcadai-mcp` | 基础 SDK、工程作业和 MCP 适配器 |
| `schemas`、`examples` | 请求与响应规范、普通支架、参数组、样例表格 |
| `tests` | 离线测试、真实宿主演练、独立 Lab 试验程序集 |
| `artifacts` | 本地 SDK、编译输出、按摘要区分的构建、单文件交付与历史 ZIP |
| `sandbox` | 合成图、试验目录和原生预览。不可放入业务图 |
| `logs`、`reports/runs` | 本地会话日志、实测明细和失败证据，不随产品分发 |
| `docs`、`reports` | 设计、部署、试验方法、迁移清单及验收报告 |

## 9. 验收与后续范围

- [M3 大纲](docs/development/m3-plan.md)、[22 项 P1](docs/migration/m3-workflows.csv)、[52 项验收表](docs/migration/m3-validation.csv)与[证据索引](reports/m3-acceptance.json)。有本机原始记录时，在工程根目录运行 `& $Python -I -B -S -X utf8 scripts/Audit-M3.py` 核对资料。缺少受忽略的原始文件会明确失败。
- [现场验收报告](reports/11-m3-acceptance.md)、[可复测步骤](docs/testing/m3-verification.md)、[性能与数据量](reports/12-m3-performance.md)、[备用与恢复](reports/13-m3-recovery.md)分开描述。混合场景按各自的输入和读回方法判定。真实图纸仍须复核对象、坐标和工程规则。
- [首版报告](reports/09-first-release.md)、[首版范围](docs/migration/m2-validation.md)与[上一版发布清单](docs/deployment/m2.6.0.json)保留历史口径。两版沿用同一协议版本号，功能以当前连接实际返回的能力为准。
- 只有 CAD 主通道完全由 .NET 实现。坐标换算、台账、精确几何和文件分析还使用调用端算法及可选库。M4 的部署策略另行确认。本轮未修改用户启动项、自动加载、信任路径或系统注册。
- [需求 V1.2](浩辰CAD2026_AI绘图插件需求说明书.md) · [原始迁移清单](docs/migration/workflows.csv) · [变更记录](CHANGELOG.md) · [开发规范](CONTRIBUTING.md)
