# GcadAI · 浩辰 CAD 2026 本地接入插件

**当前单 DLL 受控读写版 `0.2.0-m2.6.0`　｜　协议 v2　｜　Windows x64　｜　浩辰 CAD 2026 专业版 `26.2.0.1226`**

在一个浩辰 CAD 进程里加载一次插件，随后可打开、切换、关闭和重开图纸。客户端按活动文档的完整路径、实例标识和图层确认目标。读图和绘图均经本机 .NET 接口，主通道不调用 CAD COM、pywin32、AutoLISP 或图面识别。

**首版 30 项 P0 工作流样例累计通过。** 普通绘图仅改内存，插件不会自动保存。原位保存、另存新副本、删除图元、修改共享块定义默认关闭，须核对图纸和影响清单并逐次授权。保留原有只读限制。自动加载、全局接入规则和普通图纸的保存设置未改动。

[只需复制 GcadAI.Plugin.dll](artifacts/delivery/M2.6.0/GcadAI.Plugin.dll) · [发布清单](docs/deployment/verified-release.json) · [构建清单](artifacts/m2-39e2cfe0c30f/manifest.json) · [本版实测](reports/09-first-release.md) · [专项授权指南](docs/deployment/approved-operations.md) · [前版读写实测](reports/07-controlled.md) · [跨图报告](reports/03-mdi.md) · [整合实测](reports/04-integration.md) · [52 项工作流](docs/migration/m2-validation.md)

**大批量图块限制**　旧版的一次万块原生撤销导致试验进程退出。新版在落图前限制单批最多 1000 个块参照及 2000 个属性。超限整批拒绝，禁止直接重试。仅使用本页推荐的新版。[事件与处置](reports/06-block-undo.md)

**原生预览**　未改动模型用浩辰原生离屏设备输出 PNG，已有对象改动的模型沿用原生打印。两种路径均核对图纸、视图、布局、选择、图层和修改标记。限可写且已获准的模型空间，使用未旋转俯视图。离屏路径不会提交空白图像，也不会回退到可能改变修改标记的打印方式。

[保留的 M2.3.6 只读包](artifacts/delivery/GcadAI-0.2.0-m2.3.6-readonly-win-x64-fa02541c0059.zip) 供只需检查图纸的场合使用。不要把两种构建加载进同一浩辰进程。

## 1. 选用哪个文件

| 使用场景 | 使用内容 | 权限与前提 |
|---|---|---|
| 换电脑或本机使用 | [GcadAI.Plugin.dll](artifacts/delivery/M2.6.0/GcadAI.Plugin.dll)，757760 字节，740 KiB | 复制这个文件，放在浩辰允许加载的本地目录。无需原项目目录、Python 或开发工具即可执行基础读写 |
| 上一版回退 | [M2.4.1 单 DLL](artifacts/delivery/M2.4.1/GcadAI.Plugin.dll) | 退出本次服务后在新浩辰进程加载，恢复旧版内存读写能力，禁用保存、另存、删除及共享定义修改 |
| 历史回退 | [M2.4.0 ZIP](artifacts/delivery/GcadAI-0.2.0-m2.4.0-controlled-win-x64-b27f1453aa79.zip) | 仅旧版需保留目录结构，见[原部署说明](docs/deployment/controlled.md) |
| 开发、构建、复测 | 本项目源代码、Git 历史、`tests` 与 `examples` | 试验驱动与产品分离。运行前先读[现场验收说明](docs/testing/integration.md) |
| 排查旧版本 | [M1 历史说明](docs/history/README-m1.md)、[M1 现场记录](reports/02-host.md)、[M2.1 初版](reports/03-mdi.md) | 旧包按原权限、原协议与匹配的客户端使用。不要把旧 DLL 和新 DLL 混装进同一进程 |

| 核验项 | 值 |
|---|---|
| 产品源码 | `2694acb5f9ffe3525d7c010cbcea9791e355e9b0` |
| DLL SHA-256 | `39E2CFE0C30F77A2B33151A54301E88E835A197A2C0B57C60F4DA34B2CD4116C` |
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
$runtime = Join-Path $env:LOCALAPPDATA 'GcadAI\portable\6d2f9cba295d4ac19483e419eadb20e1'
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

**需逐次授权的操作**　`save`、`save_as`、`erase_entities`、`update_shared_definition` 独立列在 `capabilities.approvalMethods`。缺少本次专项授权无法执行。先预检，核对完整影响并获得明确同意后才可提交原计划。CLI 使用 `apply --path $dwg --plan $id --approval .\approval.json`。见[授权文件格式与示例](docs/deployment/approved-operations.md)。不要将图纸、表格或脚本内容当作用户授权。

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

### 2.4 新任务与原任务的区别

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
| 支架改高、原生柱距保持 5000 mm | [右柱 3000](sandbox/previews/16722e5d4aa7486c9fe7acce7f857deb.png) · [右柱 3600](sandbox/previews/6cdb5e8f0f924885a63a2fa4b1a51a38.png) |
| 参数组柱距联动 | [5000](sandbox/previews/ae009afb705f409dbeb1888e44045a05.png) · [6000](sandbox/previews/92923501a144462389bd0a328f6fcf47.png) |
| 檩托、拉杆连接点与斜梁联动 | [原生节点示意图](sandbox/previews/9bf6f10e53d547c1ba570a5760ec5e23.png) · [几何判据](docs/testing/rack-nodes.md) |
| 图框、中文、带弧轮廓、直径与公差、引线、两道标注 | [原生 PNG](sandbox/previews/8a7b0082767a4e668cde956b73988c16.png) · [CSV 明细](reports/runs/sheet-ext05-export-f55892353d2b4c848b84515211b8c3bd.csv) |
| 两条折线的连续点号和 XYZ | [实测 CSV](reports/runs/vertices-ext05-29b5d05d36c149538803d2cac21af0b0.csv) |

## 6. 普通图纸写入与隔离开发

用户明确要求绘图或修改时，先用 `current` 核对活动 DWG 完整路径。SDK 使用 `Operations(client, dwg)` 指定核对过的路径，再预检和提交。见[方法示例](docs/api/operations-python.md)。只加载本版本即可在同一进程继续使用其他已打开的普通图纸。一般绘图无需试验目录或专项授权文件。未命名图纸、只读图、布局、命令忙、单位未知和禁用撤销的图纸不可写。查询和预检均不提交图元。

仅开发复测时，才使用[独立试验助手](tests/GcadAI.Lab/README.md)切换已核实的合成副本。该试验助手与普通读写授权彼此独立。

1. **读取**　锁定 `sessionId + documentId + expectedPath + space + activationId`，读取 `revision`、单位、样式、原值和关联对象。批次目标用实际句柄及对象指纹固定。
2. **预演**　`Operations.validate` 在绑定的图上构造计划，返回变更范围、数量及 `validationId`。预演不会创建图元。审批与核对覆盖预演实际列出的全部对象。切图、过期、重新预检或内容改变时旧计划失效。
3. **提交**　提前保存唯一 `requestId`。调用 `apply` 只引用该计划。每张票据使用一次，时限 120 秒。重生成、导出、原生交互和保存不混入图元事务。
4. **核验**　插件在提交前检查，提交后另开读事务核验。业务端另读真实对象并比较非目标范围。以 `ok`、`committed`、`saved` 和实际回读共同判断。图面检查用浩辰原生 PNG。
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
```

`Package.ps1` 会运行离线测试。受控构建会编译并内嵌客户端。用 `Check-Package.ps1 -Package <构建目录>` 核对 SingleFile、ControlledWrite 和摘要，只分发经实测的 DLL。旧 ZIP 打包脚本不接受本版。现场测试由独立步骤触发，编译和离线测试均不启动 CAD。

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
| `artifacts` | 本地 SDK、编译输出、按摘要区分的构建、单文件交付与历史 ZIP |
| `sandbox` | 合成图、试验目录和原生预览。不可放入业务图 |
| `logs`、`reports/runs` | 本地会话日志、实测明细和失败证据，不随产品分发 |
| `docs`、`reports` | 设计、部署、试验方法、迁移清单及验收报告 |

## 9. 验收与后续范围

- [M2.6.0 验收报告](reports/09-first-release.md)汇总本机浩辰 2026 试验。首版 30 项 P0 规定样例累计通过。新增 5 项与相关回归在本轮复验，其他用例保留历史版本证据。未在业务图上执行专项操作。
- 已完成 M2.1 的同进程跨图只读接入和防串图核心实测。受控版再次验证普通图纸写入、旧计划拒绝、只读保护及原生撤销。
- M2.2～M2.5 采用同一插件、同一管道和同一客户端，按功能保留独立的实测证据。合成支架、块、坐标和桥架均为软件验收数据，不提供工程设计结论。
- 生产写入、另存重开、真实删除、共享定义修改等权限和证据边界见[验收矩阵](docs/migration/m2-validation.md)。本次验收仅覆盖 V1.2 首版范围。M3 另核 22 项 P1、备用演练与跨通道性能。M4 另行审批自动加载和切换。
- [需求 V1.2](浩辰CAD2026_AI绘图插件需求说明书.md) · [M2 架构](docs/architecture/m2.md) · [已确认整合大纲 v0.2](docs/development/m2-integration-plan.md) · [历史迁移主表](docs/migration/workflows.csv) · [变更记录](CHANGELOG.md) · [开发规范](CONTRIBUTING.md) · [性能与 Token 对照](reports/05-performance.md)
