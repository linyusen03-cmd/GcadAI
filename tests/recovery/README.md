# 综合用例 I　备用只读与恢复

本目录仅用于已明确授权的隔离试验。两套脚本必须分进程顺序执行。它们不会启动 CAD、加载插件、切换图纸、保存或关闭文档。只有 `lost` 的主通道触发阶段会在唯一空白 A 的内存中提交一条固定直线。备用入口没有任何写入路径。本轮日志属于 I，不能计入主通道独立运行用例 G。

## 样本与身份

1. 使用本项目 `sandbox/m2/m3...` 下的新建专用试验目录。A 必须是原始空白毫米模板 `A/同名测试.dwg`。选择 B 时必须使用本轮 Lab 登记的 `B/同名测试.dwg`，且另有空白 A。脚本核查路径、硬链接数及磁盘摘要。
2. 由试验负责人单独启动获准进程，记录 PID 与启动 UTC 时间的 .NET ticks。脚本检查程序路径、进程创建时间、Windows 会话和用户 SID 是否一致。只记录身份核对结果。主通道还会核对命名管道服务器进程、会话、DWG 完整路径和文档绑定。
3. 备用入口使用独立安装的 Python 与 pywin32。它调用 `GetActiveObject("Gcad.Application.26")` 后首先确认应用窗口属于指定 PID。若系统返回另一个实例，直接停止，不读取该实例的文档。不得为通过测试切换业务图、关闭业务进程或修改 COM 注册。若当前活动对象不可准确识别，记录受阻。
4. 触发、备用只读、恢复依次执行。每个命令退出码必须为零才能转到下一步。任何超时、证据不全、目标不明确或结果异常都须保留记录并核对现场。禁止覆盖、删除标志或重放原写请求。

## PowerShell 调用

在项目根目录执行。下面用 `$trialPid` 表示专用进程 PID，`$pluginSession` 表示本轮独立插件会话编号。每次更换进程都重新取启动时间和会话。试验进程启动和插件接入由负责人另行执行，示例只运行验收工具。

```powershell
$tool = Join-Path $PWD 'tests/recovery'
$main = Join-Path $tool 'dotnet_trial.py'
$standby = Join-Path $tool 'standby_read.py'
$python = 'D:\Python\python.exe'
$ticks = (Get-Process -Id $trialPid).StartTime.ToUniversalTime().Ticks
$common = @('--case','offline','--run','m3offline01','--alias','A','--pid',$trialPid,'--start',$ticks)
& $python -I -S -B -X utf8 $main @common --phase trigger
if ($LASTEXITCODE -ne 0) { throw '触发失败，停止。' }
```

确认主通道确实报告指定进程没有 v2 端点，再单独执行以下备用只读命令。普通进程参数不包含 `--session`，备用工具不会连接插件。

```powershell
& $python -I -B -X utf8 $standby @common --explicit-read-only
if ($LASTEXITCODE -ne 0) { throw '备用检查未核实，停止。' }
```

备用进程退出后，用已加载受控版的隔离进程重新核对同一副本。离线试验允许为同一试验目录、同一张 A 使用另一个 PID 和启动时间。此时重新设置 `$trialPid`、`$ticks`、`$common` 与 `$pluginSession`。不要沿用旧端点、原图编号或激活序号。

```powershell
& $python -I -S -B -X utf8 $main @common --phase recover --session $pluginSession
if ($LASTEXITCODE -ne 0) { throw '恢复未完成，保留现场。' }
```

## 缺少能力与提交后断线

另外两个场景使用具备有效 `lab/ready.json` 的受控版新试验进程。触发与恢复均传入 `--session`，三步使用同一 PID、启动时间和图纸。替换上一节公共参数中的试验名与案例名。不同场景独立执行，禁止并发。

```powershell
$ticks = (Get-Process -Id $trialPid).StartTime.ToUniversalTime().Ticks
$common = @('--case','missing','--run','m3missing01','--alias','A','--pid',$trialPid,'--start',$ticks)
& $python -I -S -B -X utf8 $main @common --phase trigger --session $pluginSession
if ($LASTEXITCODE -ne 0) { throw '触发未通过，保留记录。' }
```

检查日志后，仍须分别运行上节的显式备用命令和恢复命令。断线场景将 `missing` 和 `m3missing01` 分别换为 `lost` 与新试验名，要求唯一打开空白 A。

| 案例 | 触发条件 | 备用核查与恢复判据 |
|---|---|---|
| `offline` | 不加载主插件的独立进程，按指定 PID 验证不存在 v2 端点。 | 备用确认空白 A、图层及状态。恢复后新握手、新绑定并回读同一副本。 |
| `missing` | 用明确不存在的模拟读取方法 `unavailable_fixture_reader`，先核对能力清单，再要求宿主明确拒绝。 | 拒绝前后模型与状态相同。可用带标记的 B 核对精确句柄、图层、起终点。 |
| `lost` | 仅在 A 写一条从 [100,40,0] 到 [420,40,0] 的线。另一路按原编号查到已提交并核实，原写入连接不读取任何回复即断开。 | 原编号仍为待确认，写入不可用。备用核对唯一新增直线及其原生句柄、图层、端点和 DBMOD。主客户端重连后先查原编号、确认仍是同一目标、独立回读并确认原提交，核对待确认状态清除与写权限恢复。 |

每个场景最后都会发送一个全新编号的 `.NET query_entities` 请求，确认当前图元和图层仍一致，未重放旧请求。离线时原本没有文档绑定，故不虚构旧会话或句柄。空白图使用当前图层句柄与零模型对象核查。这个试验不验证备用写入。

## 证据和故障处理

- 每个阶段的 JSONL 在 `reports/runs/i3-试验名-案例-图别-阶段-随机编号.jsonl`，标准输出也会打印路径。完成检查点分别为 `triggered.json`、`inspected.json`、`recovered.json`，均使用同前缀且禁止覆盖。仅恢复日志末行 `stage=pass`、对应三份检查点和插件日志相符时记为完成。
- `lost` 在发送前另写 `issued.json`，内含原编号。若只有该记录，停止后续自动操作，按原会话和编号查询状态。没有记录或查询不到结果均不能推断未提交。程序不会再次发送这条写请求。
- 比对主通道宿主日志中的原始提交、请求历史和回执确认记录。JSONL 不保存确认凭据。COM 脚本只记录只读证据。状态、身份或图元不一致时，不能以重新发起写入作为恢复手段。
