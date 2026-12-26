# GcadAI

面向浩辰 CAD 2026 的本地 .NET 绘图与编辑插件。AI 或 Python 通过命名管道读取已打开的图纸、请求用户点选、执行绘图批次并回读结果。支架示例的尺寸与构件关系由 Python 计算，插件负责 CAD 操作。

## M2.1 跨图接入

**首次试用请优先阅读本节。** 本机已在 `26.2.0.1226` x64 独立测试进程完成同名图往返切换、关闭重开、无图恢复、会话重连和防跨图写入试验。详见[现场报告](reports/03-mdi.md)、[SDK 和 CLI](docs/api/python-sdk.md)及[整合大纲](docs/development/m2-integration-plan.md)。

1. 从项目根目录核实 [M2.1.3 插件](artifacts/m2-ecce05383c56/GcadAI.Plugin.dll)和[清单](artifacts/m2-ecce05383c56/manifest.json)。在专用测试进程中 NETLOAD 一次，不要在已加载旧版本的进程中热替换。
2. 选择普通发布目录的 DLL，默认只读。这个目录不需要 `inspect.local`。首次接入后，后续切图、开图、重新打开 DWG 或重新连接客户端，无需再次加载。重启浩辰或升级 DLL 后需要重新加载。
3. 在项目根目录运行以下命令。`current` 读取并核对活动图及图层。出现多个候选时，用 `discover` 核对进程后指定 PID 和会话。同一次任务始终锁定一个文档实例及激活序号。

```powershell
.\scripts\Check-Package.ps1 -Package .\artifacts\m2-ecce05383c56
& 'D:\Python\python.exe' -I -S -B -X utf8 .\scripts\gcad.py current
& 'D:\Python\python.exe' -I -S -B -X utf8 .\scripts\gcad.py discover
```

测试写入和普通只读部署分开。`tests/GcadAI.Lab` 只供受控的跨图回归，不属于插件交付件。M2.1 首版不提供生产图写入。M2 客户端改用协议 v2，与下面的 v1 候选包不能混用。

## M1 历史版本与验证记录

下文环境及示例按 M1 交付时的协议 v1 留存。历史客户端及构建步骤以提交 `933b7a7` 为准，当前源码请使用上面的 v2 入口。

**版本 `0.1.0-m1.6`　|　协议 v1　|　M1.5 隔离试画与 M1.6 单图只读接入已实测**

### M1.6 单图只读接入

本次另行授权的副本使用 `artifacts\m1-d53d9b30259d` 内的插件和同目录 `inspect.local`。加载时核对进程号、启动时刻、目标文件名、已命名状态和两条完整路径，并绑定当前文档实例。该配置只对应本次进程。切图或关闭文档后绑定失效，重启浩辰后旧配置不可复用。未设置自动加载。

`capabilities` 返回 `inspectionOnly=true` 时只开放 `discover`、`documents`、`capabilities` 和 `status`。按第 6 节指定 PID 与会话，运行 `status` 即可取得当前图层及图层样本。DWG 自身的只读标志与插件权限分别报告。详见[只读模式](docs/api/protocol-v1.md)。本次实测共 23 个图层，当前层 0，读取前后 DBMOD 均为 0。[现场记录](reports/runs/inspection-14156-bb3d2b2f33dc4b31a7cf0abe0b9ad301.json) · [64 项 C# 和 12 项管道测试](reports/runs/offline-20261225T091221799Z.txt)。

### M1.5 隔离试画

以下绘制与编辑步骤仅适用于 `sandboxOnly=true` 的专用测试图会话。原有 M1.5 包和写入限制保留。

> 仅在浩辰 CAD 2026 `26.2.0.1226` 的独立测试进程加载。已通过 .NET 主通道完成发现、查询、原生点选、支架绘制、修改、自动撤销、独立回读和 PNG 导出。两点输入与 Esc 在 M1.4 实测，联动修改的自动撤销与预览在 M1.5 实测。完整范围及未测项见[现场记录](reports/02-host.md)。禁止在生产进程试用。
>
> [本版离线构建](reports/runs/offline-20261225T085514989Z.txt)为 0 警告、0 错误，62 项 C# 检查、12 项 Windows 管道测试通过。测试程序使用内存模拟图纸，尚无生产图性能数据。

[需求 V1.2](浩辰CAD2026_AI绘图插件需求说明书.md) · [M0 报告](reports/00-environment.md) · [离线测试报告](reports/01-offline.md) · [首次加载手册](docs/deployment/manual-load.md) · [现场试验](docs/testing/m1.md) · [迁移清单](docs/migration/README.md) · [接口文档](docs/api/protocol-v1.md)

### 本机实测结果

同一窗口导出的两张原生 PNG 可点击放大。右柱升高 600 mm，斜梁跟随柱顶，左柱高 2000 mm 和实测柱距 5000 mm 保持不变。两次出图前后均核对模型、图层和标注样式。

| [右柱 3000 mm · 自动撤销后](sandbox/previews/034664ed8ce14a1fa577075ee9b00257.png) | [右柱 3600 mm · 再次改高后](sandbox/previews/3ce18fa85cf345c1a7972084c3da993a.png) |
|---|---|
| ![右柱 3000 mm 的支架](sandbox/previews/034664ed8ce14a1fa577075ee9b00257.png) | ![右柱 3600 mm 的支架](sandbox/previews/3ce18fa85cf345c1a7972084c3da993a.png) |

试验结束时已将右柱调回 3000 mm，内存中的 4 个图元与第一次创建后完全匹配。磁盘测试图仍为空白基线，重新打开不会看到未保存的试画。上图和本机原始记录均保留在项目目录，不随 Git 分发。

## 1. 先看交付物

| 需要做什么 | 使用位置 |
|---|---|
| 了解项目和功能限制 | 本页与[架构设计](docs/architecture/design.md) |
| 打开测试图 | `sandbox\rack-demo.dwg`，本机公制模板的独立副本 |
| 选择本机实测插件 | [GcadAI.Plugin.dll](artifacts/m1-4739b5ab5563/GcadAI.Plugin.dll)，位于 `artifacts\m1-4739b5ab5563`，只在隔离进程内用 NETLOAD |
| 核对版本、二进制和测试图摘要 | 同目录 `manifest.json` 及 `scripts/Check-Package.ps1` |
| 编译、测试与打包 | [开发和构建](docs/development/build.md) |
| 调用命令行 | `scripts/gcad.py`，支持发现、查询、原生输入、JSON 文件及请求控制 |
| 运行完整支架示例 | [examples/python/rack.py](examples/python/rack.py) |
| 查找旧操作的替代方案 | [按功能查看](docs/migration/workflows.csv) · [按源文件查看](docs/migration/sources.csv) |
| 退出或遇到异常 | [停用和回退](docs/deployment/manual-load.md) · [排查手册](docs/troubleshooting/README.md) |

本机项目目录为 `C:\Users\study\Desktop\工具\AI接入CAD插件`。所有相对路径从该目录计算。运行记录、二进制和测试图留在本地，不入 Git。其他工作区需自行按构建流程生成测试包和模板副本。

## 2. 当前能力

| 范围 | 已编译的能力 | 验证边界 |
|---|---|---|
| 会话 | 当前 Windows 登录会话发现、PID 与插件会话绑定、活动图和已打开文档读取 | 多个匹配项时拒绝默认挑选。只允许唯一专用测试图执行图元操作 |
| 状态 | 路径、只读、DBMOD、命令、UNDOCTL、UCS、空间、单位、图层、标注样式和关联文字样式 | 已在公制测试图回读，图层 0，标注 ISO-25，文字 Standard |
| 交互 | 原生单点、两点、Esc 处理 | 已实测连续两点与第二点 Esc，独立单点提示尚未在浩辰中单独验证。只允许 UCS 与 WCS 重合 |
| 绘制 | `line`、`dimAligned` | 真实原生对象。示例为两柱、一根斜梁和一个柱距标注 |
| 编辑 | `setLine` 按 Handle、图层和原始端点修改直线 | 支架示例联动右柱和斜梁，保留其他图元 |
| 核验 | 预检、提交前检查、新事务回读、调用端再查 | 外层事务、只读及原值不符时拒绝执行 |
| 预览 | 模型空间矩形窗口，使用 `PublishToWeb PNG.pc3` | 未旋转俯视图实测 1600 × 1280，独立文件输出 |
| 恢复 | 取消、查询原请求、重复请求保护、回执、封锁不确定写入 | 记录限当前进程会话，重启后须先核对图纸 |
| 撤销 | `undo` 根据来源编号执行一次原生 U，并与写前快照对照 | 已实测只还原最近一次右柱与斜梁修改。期间有其他 CAD 命令则拒绝 |

本包没有开放保存、另存、删除、任意命令、脚本执行、动态 DLL 加载、自动开图或自启动。M2 的参数持久化、普通及嵌套块编辑、增量读取、批量属性和其余 P0 项仍待开发。实际迁移清单另有 52 项归并工作流，尚未通过 M3 验收。

## 3. 工作原理

```mermaid
flowchart LR
    A[AI 或 Python 业务程序] --> B[SDK 或 CLI]
    B -->|本机管道 · UTF-8 JSON| C[GcadAI.Plugin.dll]
    C --> D[请求校验与原编号记录]
    D --> E[宿主线程和固定命令]
    E --> F[浩辰 .NET 数据库与编辑器]
    F --> G[独立回读或原生 PNG]
    G --> B
```

主通道不依赖 CAD COM、pywin32 或 AutoLISP。原有 COM 工具独立保留，本次测试不调用。插件后台只处理管道与普通数据，CAD 对象留在宿主线程。详见[运行路径与事务边界](docs/architecture/design.md)和[本机 API 核验](docs/architecture/host-api.md)。

## 4. 环境和离线构建

| 依赖 | 本机核验值 |
|---|---|
| 操作系统 | Windows x64 |
| CAD | 浩辰 CAD 2026，文件版本 `26.2.0.1226` |
| 目标框架 | `net8.0-windows`、x64，插件为单一类库 |
| 编译工具 | .NET SDK 8.0.424，PowerShell 7.7.0 |
| 最终离线测试 | 系统 .NET 8.0.15、CPython 3.13.9，禁用 site-packages |
| 客户端依赖 | Windows CPython 标准库，无需 pip 安装 |
| 开发依赖 | Git。可选 `jsonschema` 仅用于结构文档检查 |

系统默认 dotnet 可能只有运行库。构建脚本优先读取本次 PowerShell 进程的 `GCADAI_DOTNET` 或 `config/dotnet.local` 中已有 SDK 的可执行文件路径。工具链细节见[开发说明](docs/development/build.md)。

在项目根目录执行以下 PowerShell 7 命令。选用当前任务所需的命令即可。构建、测试及打包均不会启动 CAD。

```powershell
Set-Location -LiteralPath 'C:\Users\study\Desktop\工具\AI接入CAD插件'

# 只检查已经交付的包及测试图
.\scripts\Check-Package.ps1 -Package .\artifacts\m1-4739b5ab5563

# 只构建工程
.\scripts\Build.ps1

# 重新构建并执行离线检查
.\scripts\Test.ps1

# 完整生成候选包，包含离线检查和专用图核验
.\scripts\Package.ps1
```

新包输出到 `artifacts/m1-<SHA256 前 12 位>`。测试报告放在 `reports/runs`。源码或 Git 版本变化后应以本次新清单为准。正式加载前先核对路径和摘要，禁止从编译缓存目录直接装载。

## 5. 手动加载

**首次操作由用户明确授权并手动完成。** 按[加载及退出手册](docs/deployment/manual-load.md)执行，先保存并关闭生产图，再启动独立浩辰测试进程，确保只有 `sandbox\rack-demo.dwg` 处于打开状态。

1. 输入 `NETLOAD`，选择本次核过摘要的 `GcadAI.Plugin.dll`。如出现信任拦截，停止并保留原提示。
2. 看到初始化消息后，保持测试图处于空闲模型空间。把加载结果告诉协作开发者。
3. 开发者先做发现与只读核对。确认图层、单位、标注样式、空图和锁状态符合预期后，再进入试画。

专用 DWG 来源为 `gcadiso.dwt` 的字节副本。实际单位以宿主状态为准。插件不会关闭用户图纸或强制取消用户命令。已加载 DLL 要彻底退出须关闭测试进程。

## 6. CLI 快速开始

以下现场调用只在用户加载且授权后运行。常规命令格式为 `gcad.py [全局参数] 子命令 [子命令参数]`。请使用本次发现得到的实际标识。PowerShell 的 `$PID` 是只读自动变量，示例使用 `$cadPid`。

```powershell
$py = 'D:\Python\python.exe'
& $py -I -S -B -X utf8 .\scripts\gcad.py --help
& $py -I -S -B -X utf8 .\scripts\gcad.py discover

$cadPid = 12345
$session = '替换为本次发现返回的会话标识'
$dwg = (Resolve-Path -LiteralPath '.\sandbox\rack-demo.dwg').Path
$cli = @('-I','-S','-B','-X','utf8','.\scripts\gcad.py','--pid',$cadPid,'--session',$session)

& $py @cli capabilities
& $py @cli status
& $py @cli documents
& $py @cli query --path $dwg
& $py -I -S -B -X utf8 .\scripts\probe.py --pid $cadPid --session $session
```

`probe.py` 仅读取能力、状态和模型图元，在项目目录生成一份只读诊断 JSON。若实例数、路径或状态不符则停止。`verify` 可按一组实际 Handle 回读。

```powershell
& $py @cli verify --path $dwg --handles 10 11 12 13
& $py @cli --timeout 180 prompt --path $dwg --kind twoPoints
& $py @cli send .\examples\json\status.json
```

`send` 完整发送 JSON 文件，不替换目标、不自动补图纸参数。`examples/json/validate-rack.json` 和 `validate-revision.json` 仅演示预检结构。必须按当前图纸替换占位标识、样式及原值，才可能通过。标准输出为 UTF-8 JSON。成功的进程退出码为 0，失败为 2。

## 7. Python SDK

在项目内直接导入，无需修改系统 Python。示例主动绑定发现得到的会话和固定测试路径。

```python
from pathlib import Path
import sys

root = Path.cwd()
sys.path.insert(0, str(root / "src" / "gcadai-python"))
from gcadai import Client, discover

print(discover())
pid = 12345
session = "替换为实际插件会话标识"
with Client.connect(pid=pid, session_id=session) as cad:
    active = cad.bind(root / "sandbox" / "rack-demo.dwg")
    snapshot = cad.call("query", target=active["target"])
    print(active["unit"], snapshot["modelCount"])
    print(snapshot["layers"], snapshot["dimStyles"])
```

- `Client.call` 将成功返回中的 `data` 提取出来，拒绝时抛出 `GcadError`，具体响应保存在 `exc.response`。
- `Client.send` 接收完整请求并返回完整响应。成功写入带接收确认，可提供 `verify` 回调在确认前做额外回读。
- 连接断开或超时时抛出 `TransportError`，包含请求和会话标识。写入不会自动重发。
- 一个客户端按顺序复用同一连接。交互等待期间请另建同会话连接查询或请求取消。

## 8. 完整支架演示

以下示例供新测试会话使用。先按[现场试验 L0 至 L4](docs/testing/m1.md)检查环境、点选取消、单线写入和撤销。当前图中已有支架时请直接使用本会话的原编号查询。下列尺寸只用于测试。预检不会新增图元，带 `--apply` 的操作将提交到测试图内存。

```powershell
$demo = @('-I','-S','-B','-X','utf8','.\examples\python\rack.py','--pid',$cadPid,'--session',$session)

# 先用指定点验证方案，再让用户现场选取正式插入点
& $py @demo draw --origin 0 0
& $py @demo draw --pick --apply
$drawId = '替换为 draw 返回的 requestId'
& $py @demo check --source $drawId
& $py @demo preview --source $drawId

# 修改右柱及斜梁，保留所有构件标识
& $py @demo raise --source $drawId --height 3600
& $py @demo raise --source $drawId --height 3600 --apply
$changeId = '替换为 raise 返回的 requestId'
& $py @demo check --source $changeId

# 仅撤销本次改高。核对来源后，由插件执行 U，不需手动输入
$state = & $py @cli status | ConvertFrom-Json
if (-not $state.ok -or $state.data.undoableRequestId -cne $changeId) {
    throw '写入批次或图纸状态已变，停止撤销。'
}
& $py @cli undo --path $dwg --source $changeId
if ($LASTEXITCODE -ne 0) { throw '先核对撤销请求与图元，禁止重发。' }
& $py @demo after-undo --source $changeId
& $py @demo check --source $drawId
```

预期新增 3 条直线与 1 个对齐标注。柱距为 5000 mm，初始柱高为 2000 和 3000 mm。修改后右柱高为 3600 mm，斜梁两端仍落在柱顶。一次撤销后只恢复右柱及对应梁端。模型空间已有其他对象时，首次试画会拒绝叠画。

**自动撤销有顺序要求。** 从要撤销的 `apply` 到 `undo` 之间可执行状态查询和独立回读。`preview`、`prompt` 或用户发起的其他 CAD 命令会使候选失效。需要修改后预览时，可按[现场试验](docs/testing/m1.md)将出图与撤销分为两轮。禁止用新取到的候选编号替代业务端原本要撤销的编号。

`sandbox/runs/<requestId>.jsonl` 记录写前快照、批次、Handle 和回读结果，供同一会话中检查与撤销对照。跨会话持久构件标识属于 M2。示例尺寸仅用于软件试验。

## 9. 通信失败及恢复

| 信号 | 应采取的操作 |
|---|---|
| `committed=false` | 本请求未提交图纸变更。预检、读取、预览也会返回此值 |
| `committed=true, saved=false` | 本次事务或已核实的原生撤销在内存中生效，尚未存盘 |
| `committed=null` | 结果不明，保留现场，禁止重发 |
| `VERIFY_FAILED`、`ROLLBACK_UNKNOWN`、`COMMIT_UNKNOWN` | 停止写入，独立读取现场，记录日志和最后请求 |
| `STALE_UNDO`、`UNDO_UNKNOWN` | 前者表示未执行，后者表示结果不确定。两者均需先核对现场，禁止盲退 |
| `RECEIPT_PENDING` | 核对 `pendingWriteId`。先查原编号，不能换新编号继续操作 |
| `QUEUE_TIMEOUT`、`IN_PROGRESS` | 等待原任务状态，不据通信超时判定执行失败 |

在第二条连接中通过原编号查询或取消。取消只对尚未越过提交边界的任务有效。若 CAD 仍等待原生输入，用户可按 Esc。

```powershell
$requestId = '替换为发生异常的原始请求编号'
& $py @cli request_status $requestId
& $py @cli cancel $requestId
```

原提交结果位于 `data.result`。查到已提交的原结果后，SDK 会向服务端确认接收。若已出现图元复核失败，先保留图纸和证据，不得把通信恢复当作图纸正确的依据。详见[协议与错误码](docs/api/protocol-v1.md)。

## 10. 目录结构

```text
GcadAI.sln                  Visual Studio 与 dotnet 解决方案
Directory.Build.props       目标框架、平台、版本和构建约束
config/                     宿主版本、文件摘要、本机 SDK 入口
src/
  GcadAI.Plugin/            NETLOAD 生命周期和命令注册
  GcadAI.Protocol/          帧内请求、响应与参数校验
  GcadAI.Core/              管道、调度、事务编排、幂等与回读
  GcadAI.GstarCAD/          浩辰原生接口适配
  gcadai-python/            Python SDK 与命令行
schemas/                    JSON Schema 2020-12
tests/GcadAI.Offline/       C# 独立测试和内存数据库
tests/integration/          Windows 实际管道与 Python 集成测试
examples/                   参数化调用示例和 JSON 预检样例
scripts/                    构建、打包、检查与 CLI 入口
docs/                       设计、协议、迁移、开发、测试、部署和排障
reports/                    环境报告、离线结果、现场证据
artifacts/                  各版本构建产物和本地工具缓存
sandbox/                    专用测试图、示例操作记录和原生预览
logs/                       加载后生成的本地结构化日志
```

## 11. 安全边界及版本路线

- M1 只在固定模板副本中执行。写入需要目标绑定、有效预检、原值校验、文档写锁及可用撤销条件。单批最多 32 项，测试图模型空间最多 128 个图元。
- 同一请求编号不会重复创建图元。主通道不任意运行脚本、不自动切换到备用写入。没有调用保存、删除图元或覆盖生产数据的接口。
- 停用命令为 `GCADAISTOP`。要完全释放程序集，请退出测试进程。更新与回退都使用独立目录和新测试进程，不修改全局配置。
- M2 验收全部 P0，M3 验收所有既有工作流并完成备用演练，M4 才会按另行授权调整部署方式。当前没有同口径实测速度，不能给出提速倍数。

开发约定见[贡献与代码规范](CONTRIBUTING.md)，版本演进见[变更记录](CHANGELOG.md)。
