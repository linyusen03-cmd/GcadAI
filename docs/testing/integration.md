# 浩辰 CAD 2026 整合验证手册

适用于 GcadAI 协议 v2。仅在已授权的独立试验进程内进行。日常使用见[项目首页](../../README.md)和[首版验收报告](../../reports/09-first-release.md)。以下第 2～4 节保留原有试验驱动的用法。当前受控版另见第 6 节。

## 1. 隔离前提

- 浩辰 CAD 2026 专业版 `26.2.0.1226` x64，主程序、托管引用和模板按 `config/host-2026.json` 核验。
- 工程根目录使用普通本地目录。每次试验独占一个从未使用的 `sandbox/m2/<run>`。目录、样本、令牌和管道只限本机用户，不放入共享或同步目录。不修改全局启动项、注册表和受信任路径。
- 试验专用进程不得包含生产图。每轮记录进程号、启动时间、服务会话、完整路径、文档与激活标识、版本、权限、图层、单位和状态。进程退出后不要复用原授权。
- `tests/GcadAI.Lab` 是独立的原生验收助手。它核验文件和进程，创建合成夹具、切换指定副本并提供独立读回。产品 DLL 只处理自身的接口，不能通过正式协议任意开图、输入命令或授权。
- 所有实际图元结果由原生 API、独立读事务、进程日志或原生 PNG 验证。窗口交互仅用于独立进程管理、跳过可选升级和回答专用原生输入提示。双屏环境按进程和对话框的完整路径核对，不靠同名标题猜测。

## 2. 准备一轮试验

```powershell
. .\scripts\Environment.ps1
$package = Join-Path $Work 'm2-fa02541c0059'
.\scripts\Check-Package.ps1 -Package $package
Invoke-ProjectDotnet build tests\GcadAI.Lab -c Release "-p:RestoreLockedMode=true"
$run = 'lab-' + [guid]::NewGuid().ToString('N')
$fixture = .\tests\GcadAI.Lab\New-Run.ps1 -Run $run -Package $package
$fixture | Format-List
```

在独立浩辰进程打开上述生成的 A 图。核对安装目录、窗口和进程后，把已核对的进程号放入 `$cadPid`。首次只读验收使用普通目录的产品 DLL。隔离绘图试验用本轮 `lab` 目录内的同字节副本。两种模式不得装在同一进程内。

```powershell
.\tests\GcadAI.Lab\New-Run.ps1 -Run $run -CadPid $cadPid
```

生成本次身份绑定后，在该独立进程先 NETLOAD 已选定模式的 `GcadAI.Plugin.dll`，再加载同轮 `lab\GcadAI.Lab.dll`。本轮现场使用了只含这两条固定 NETLOAD 的一次性启动脚本，限定到专用程序和当轮路径。普通部署不需要这一步。若第三方插件弹出“检测到新版本”，仅选择“下次更新”。

```powershell
$py = @('-I','-S','-B','-X','utf8')
$driver = 'tests/GcadAI.Lab/lab.py'
& $Python @py $driver $run status
& $Python @py scripts/gcad.py --pid $cadPid discover
```

将已核对的目标会话标识放入 `$session`。切图后显式核对 `current` 和两条完整路径。处理新任务时再绑定，禁止把旧预检带入新图。`lab.json` 含临时认证信息，不打印、不复制进报告、不提交版本库。准备与撤回机制见 [Lab 说明](../../tests/GcadAI.Lab/README.md)。

```powershell
$scope = @('--run', $run, '--pid', $cadPid, '--session', $session)
& $Python @py scripts/gcad.py --pid $cadPid --session $session capabilities
& $Python @py scripts/gcad.py --pid $cadPid --session $session current
```

## 3. 夹具与互斥条件

| 别名 | 初始数据 | 用途 |
|---|---|---|
| A | 公制空白模板 | 空图、输入、外部命令、预选、工程数据交换及负载小样。会留下基线的用例需分轮 |
| B | `fixture B` 生成 M2_B 标记线 | 同名切换、真实只读打开、图层、节点样例 |
| B 的互斥变种 | `fixturestandards B` 或 `fixturebounds B` | 分别生成受保护图层及两对同前缀样式，或一条线、空块和空文字。与普通 B 不能同轮复用 |
| C | `fixture C` 生成 M2_C 标记线 | 关完所有图后接入、普通双支架、曲线和桥架 |
| C 的互斥变种 | `fixturelayout C` | 无单位、已有纸空间布局。不自动切回模型空间 |
| D | 公制空白模板 | M1 支架回归、参数组或图面，三者分轮 |
| E | `fixture E` 生成 1000 个双属性块及两个二级嵌套参照 | 属性、实例隔离、设备和小批性能。`fixtureannotated E` 另含叶定义尺寸，与普通 E 互斥 |
| F | `fixture F` 生成 10000 条线 | 米制、非零原点及旋转 UCS、大坐标及窗口几何 |
| G | 默认不存在 | 仅用于另行获准的参数组副本导出，不属于普通试验准备 |

在 A 干净且活动时创建后续需要的原始样本。每次只给一条命令并检查退出码。样本已存在时拒绝覆盖。打开、激活和独立审计仅在当前试验目录内使用。`openreadonly B` 只对未打开的普通 B 生效，不修改文件属性。

```powershell
& $Python @py $driver $run fixture B
& $Python @py $driver $run fixture C
& $Python @py $driver $run fixtureannotated E
```

## 4. 现场用例入口

表内参数接在 `& $Python @py tests/host/脚本名.py @scope` 后。先检查每一步日志和最后状态，再决定是否进入下一步。每个独立用例不代表有权执行其他操作。

| 脚本 | 动作或顺序 | 必要条件及核对 |
|---|---|---|
| `release.py` | 无额外参数 | 普通发布包，只有 A 打开，已生成普通 B、C 和 E。检查宿主与 SDK 的拒写、MCP 八工具、同名切换、旧绑定、无图恢复和属性筛选 |
| `mdi.py` | `across` → `return_to_a` → `reopen` → `zero` | 单独一轮，起始只有 A 打开、B/C 已生成。逐步核实两图数量与身份 |
| `mdi.py` | `write_undo` → `disconnect` → `lost_reply` | 接上述清洁状态。最后保留一条 A 标记线。丢失回执测试必须按原编号处理 |
| `observer.py` → `extended_recovery.py` | 各无额外参数 | 另一轮，仅空 A 活动且 B 已生成。真实外部命令更新图元、撤销重做。随后验证零字节回复、跨图历史和无权确认 |
| `guards.py` | `readonly`、`abort`、`selections`、`blocks`、`layer_updates` | 分别使用干净 A 与未开 B、空 A、空 A、基线 E、普通 B。中止后按真实图元核对，不能假设 DBMOD 清零 |
| `input_frame.py`、`prompts.py` | `frame`、`range`、`entity`、`selection`、`cancel_selection`，以及 `defaults`、`cancel`、`timeout` | 核对本轮提示。两点取 (100,100) 与 (5100,100)，高度 3000。单选与多选使用专用的一开一闭两条折线。Esc 只针对本轮测试提示 |
| `selected_vertices.py` | `--selection <原生多选成功日志的文件名>` | 原进程、原文档、原激活及原始两条线。按开口线在先编号，回读、导出并撤销标号 |
| `standards.py` | `standards`、`layout` | 分别激活同轮特殊 B、C。核对保护层、样式、标注覆盖、同名层拒绝、未改模型离屏预览及空窗口拒绝、未知单位和纸空间 |
| `geometry.py`、`curves.py` | 前者按 `layers`、`shapes`、`circles`、`transforms` 顺序，后者按 `create`、`vertices`、`transform` 顺序 | 前者使用 A，后者使用原始 C。验证样板、圆弧、带宽折线、旋转缩放、非目标和撤销 |
| `block_limits.py`、`block_cases.py` | 前者无附加参数，后者可指定 `inspect` 或 `attributes` | 干净 E 先验预检边界。超限只预检，不提交。`isolate` 须在本次绑定时已获准启用单实例隔离 |
| `grid_cases.py`、`large_read.py` | `inspect` 或 `measure` | 分别使用 F 及专用负载副本。性能与事件条件见[性能报告](../../reports/05-performance.md) |

工程扩展启用 `-I -S` 时，`engineering_cases.py` 从隔离测试入口显式允许导入 openpyxl、et_xmlfile、Shapely 和 NumPy。缺少依赖会停止。该步骤不加载用户 site 定制脚本或 COM 组件。见[工程样例](engineering-cases.md)、[坐标交换](exchange.md)、[普通支架节点](rack-nodes.md)、[桥架支路](tray-revision.md)、[图面演练](sheet.md)、[参数组](../development/parameters.md)。

## 5. 保留现场与退出

1. 记录请求号、回应、预演和独立读回。核对目标与未选对象。文字、标注和排版使用原生 PNG 复核。`DBMOD` 仅表示状态，不能替代对账。
2. M2.6.0 对未改的已授权可写模型使用原生离屏设备，已修改副本使用原生打印。成功和失败均检查视图、布局、UCS、选择集和图层。状态不明则停写。
3. 仅在已验证的原请求仍具有撤销资格时执行一次 U。不自动重发、跨图撤销、清标记、强关进程或覆盖文件。若宿主异常退出，原会话回执不可再查询，保留日志、锁文件、样本和摘要。[万块撤销事件](../../reports/06-block-undo.md)不得以旧版继续复现。
4. 结束前逐图盘点，比较当轮基线以及最后核验过的对象和修改状态。仅关闭已获准、已存证、没有用户改动的专用测试实例。保留原始模板，保存测试仅允许写本次新建的指定副本。现场记录在 `reports/runs`，文档正文和原始日志分别管理。
5. 另存、删除和共享定义的正向用例见[独立授权说明](privileged-cases.md)。授权缺失时保留未验状态。

## 6. M2.6.0 受控单 DLL 回归

对应 [first_release.py](../../tests/host/first_release.py)。启动前确认取得测试副本的保存、另存、删除、共享定义修改及撤销重做权限。本脚本只对固定合成数据生成测试同意记录，不在普通业务路径运行。试验版 `-LabIO` 与受控产品 `-Controlled` 互斥。

按第 2 节编译独立助手，用本次 `-Controlled` 包创建全新的 `p0c` 前缀目录。为测试进程设置 `GCADAI_PORTABLE_HOME` 指向 `sandbox\m2\<run>\clients`。将进程绑定命令改用 `-EnableReopen -EnableMarkerErase`。仅在该进程加载当轮 `lab` 下的产品 DLL 同字节副本和独立核验助手。实际产品权限以 `controlledWrite=true`、`testPaths=[]` 及 `approvalMethods` 为准。独立助手的权限不会传给产品 DLL。

每轮保留启动记录。以下代码中的 `$run`、`$cadPid`、`$package` 均来自第 2 节已核验的启动步骤。不得根据同名标题选择进程。

```powershell
$base = Join-Path $ProjectRoot "sandbox\m2\$run"
$plugin = Join-Path $base 'lab\GcadAI.Plugin.dll'
$process = Get-Process -Id $cadPid
$meta = Get-Content "$package\manifest.json" -Raw | ConvertFrom-Json
if (!$meta.controlledWrite -or !$meta.singleFile -or $meta.labOnly -or
    (Get-FileHash $plugin).Hash -ne $meta.sha256) { throw 'Build mismatch' }
@{
    run=$run
    pid=$cadPid
    start=$process.StartTime.ToUniversalTime().Ticks.ToString()
    drawing=Join-Path $base 'A\同名测试.dwg'
    plugin=$plugin
    sha=$meta.sha256
    version=$meta.informationalVersion
    controlled=$true
    labHash=(Get-FileHash "$base\lab\GcadAI.Lab.dll").Hash
} | ConvertTo-Json | Out-File -LiteralPath "$base\start.json" -NoClobber -Encoding utf8
```

独立助手命令沿用 `& $Python @py $driver $run <动作> <图号>`，产品验收命令为 `& $Python @py tests/host/first_release.py @scope <用例>`。每步先看返回值和当前图，再执行下一步。发生异常保留原请求和文件，不重放。

| 独立轮次 | 准备及顺序 |
|---|---|
| 受控版第一轮 | 在初始 A 上用 `fixturestandards B` 和 `fixtureannotated E` 合成两份样本。打开 E，分步运行 `shared`、`isolate`、`attributes`。打开 D，分步执行 `create`、`copy`、`save`。后两项会验证并登记新建的 G 及本轮保存后的 D |
| 继续第一轮 | 打开 G、关闭 G、再打开 G，执行 `reopen`。打开 B 执行 `standards`。激活 A 执行 `erase`。只有在相应步骤尚未执行时才使用全新目标 |
| 受控版第二轮 | 在全新进程的空 A 上先生成普通 `fixture B` 和 `fixture C`，运行 `mdi`，核实回到仅打开 A 后执行 `observe`。外部命令由助手独立发起 |
| 专项中止轮次 | 使用独立 `-LabIO` 构建，另起试验进程，仅启用 `-EnableMarkerErase`，运行 `& $Python @py tests/host/privileged_cases.py @scope erase --abort-after-first`。先核验抛错后的恢复和增量，再验正常提交及撤销 |
| 纯单 DLL | 仅将产品复制至新目录，另起专用进程打开本轮 G 的字节副本。无辅助程序集、无 Python 搜索路径，绑定完整路径执行 `current`、`read --method read_group` 和 `preview`。比较组摘要、图纸标记与磁盘散列 |

**退出**　对每张仅由本试验创建、无用户修改的图，先令其为活动图，用 `reviewclose` 核对路径、模型和摘要，并与最后已核实结果对照。只有同一图未变化且在 90 秒内，`discardreviewed` 才能丢弃其试验内存状态。独立助手未对实际产品开放这两个动作。清空试验进程后正常退出，核对独立试验日志 `stopped` 和副本 SHA-256。
