# 浩辰 CAD 2026 整合验证手册

适用于 GcadAI 协议 v2。在已获准的独立试验进程里使用。日常用户按[只读指南](../deployment/readonly.md)操作，无需加载 Lab，也无需运行本手册中的写入用例。现场结论和未决项见[综合报告](../../reports/04-integration.md)。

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
| `standards.py` | `standards`、`layout` | 分别激活同轮特殊 B、C。核对保护层、样式、标注覆盖、同名层拒绝、干净图预览拒绝、未知单位和纸空间 |
| `geometry.py`、`curves.py` | 前者按 `layers`、`shapes`、`circles`、`transforms` 顺序，后者按 `create`、`vertices`、`transform` 顺序 | 前者使用 A，后者使用原始 C。验证样板、圆弧、带宽折线、旋转缩放、非目标和撤销 |
| `block_limits.py`、`block_cases.py` | 前者无附加参数，后者可指定 `inspect` 或 `attributes` | 干净 E 先验预检边界。超限只预检，不提交。`isolate` 须在本次绑定时已获准启用单实例隔离 |
| `grid_cases.py`、`large_read.py` | `inspect` 或 `measure` | 分别使用 F 及专用负载副本。性能与事件条件见[性能报告](../../reports/05-performance.md) |

工程扩展启用 `-I -S` 时，`engineering_cases.py` 从隔离测试入口显式允许导入 openpyxl、et_xmlfile、Shapely 和 NumPy。缺少依赖会停止。该步骤不加载用户 site 定制脚本或 COM 组件。见[工程样例](engineering-cases.md)、[坐标交换](exchange.md)、[普通支架节点](rack-nodes.md)、[桥架支路](tray-revision.md)、[图面演练](sheet.md)、[参数组](../development/parameters.md)。

## 5. 保留现场与退出

1. 记录请求号、回应、预演和独立读回。核对目标与未选对象。文字、标注和排版使用原生 PNG 复核。`DBMOD` 仅表示状态，不能替代对账。
2. 出图限本来就有数据库修改标记且已授权的副本。干净图拒绝原生打印，不能人为更改图纸来规避。成功和失败均检查视图、布局、UCS、选择集和图层。状态不明则停写。
3. 仅在已验证的原请求仍具有撤销资格时执行一次 U。不自动重发、跨图撤销、清标记、强关进程或覆盖文件。若宿主异常退出，原会话回执不可再查询，保留日志、锁文件、样本和摘要。[万块撤销事件](../../reports/06-block-undo.md)不得以旧版继续复现。
4. 结束前逐图盘点，比较当轮基线以及最后核验过的对象和修改状态。仅关闭已获准、已存证、没有用户改动的专用测试实例。试验过程不保存回基线文件。现场记录在 `reports/runs`，文档正文和原始日志分别管理。
5. 另存、删除和共享定义的正向用例见[独立授权说明](privileged-cases.md)。授权缺失时保留未验状态。
