# 浩辰 CAD 2026 插件 M3.6.0 RC1 复测说明

本说明对应 2026-12-28 的受控候选版。已有证据可在不运行 CAD 的情况下核查。重新执行现场试验须另建隔离进程和专用图纸副本。历史试验名只用于索引，不能拿来重跑或覆盖原记录。

## 1　锁定交付物

| 项目 | 本轮基准 |
|---|---|
| 宿主 | 浩辰 CAD 2026 专业版 x64，26.2.0.1226 |
| 版本和源码 | `0.3.0-m3.6.0-rc.1`，`2911b2fda67dba34b81b7805cf048c0d0c49081e` |
| 交付 | [单 DLL](../../artifacts/delivery/M3.6.0-rc.1/GcadAI.Plugin.dll)，1,091,584 字节 |
| 试验包 | [artifacts/m3-9b9f00b6bc9e](../../artifacts/m3-9b9f00b6bc9e/manifest.json)，协议 v2，受控写入，默认不保存 |
| DLL SHA-256 | `9B9F00B6BC9E3804F03A2CD0A73F0F5285D401B197EC4B9125C7C2E1A63742EA` |
| 嵌入客户端目录标识 | `1483897d7e3a4df0a9b51ae67fe1c32a` |
| 核验依据 | [试验配置及工作流映射](m3-rc1.json)、[审计程序](../../scripts/Audit-M3.py)、[迁移主表](../migration/workflows.csv) |

使用 PowerShell 7，在项目根目录执行。下列文件核查不连接 CAD。`Check-Package.ps1` 还会比对本机宿主文件和模板的固定摘要，换机或升级后应先确认环境差异。

```powershell
$ErrorActionPreference = 'Stop'
$cfg = Get-Content -LiteralPath 'docs/testing/m3-rc1.json' -Raw | ConvertFrom-Json
$kit = Join-Path $PWD "artifacts/$($cfg.package)"
$dll = Join-Path $kit 'GcadAI.Plugin.dll'
$sha = $cfg.sha256
foreach ($file in @($dll, $cfg.delivery)) {
    $item = Get-Item -LiteralPath $file
    if ($item.Length -ne 1091584 -or (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash -ne $sha) {
        throw "文件与 RC1 不一致 $file"
    }
}
& ./scripts/Check-Package.ps1 -Package $kit
$py = 'D:\Python\python.exe'
& $py -I -S -B -X utf8 ./scripts/Audit-M3.py
if ($LASTEXITCODE -ne 0) { throw '证据或索引不一致，保留现场核查。' }
```

审计使用 Python 3.11 或更高版本的标准库。默认模式核实既有记录并逐字节比对索引。`--inspect` 用于检查准备状态，仍会核对已存在的必需证据。`--write` 会生成或更新工作流表、验收索引和比对 CSV，仅供获准更新验收资料时使用。审计脚本固定引用本轮试验名、辅助证据和选定文件，新增一次试验不会自动替换其基准。

## 2　复测边界

- **产品与助手分开。** 日常部署只使用产品 DLL。`GcadAI.Lab.dll` 是试验助手，负责生成已知合成图、执行固定试验动作、独立读回和核对关闭条件。助手的读写不算作产品能力，亦不得加载到业务进程。
- **限定进程和图纸。** 只使用本项目 `sandbox/m2/<新试验名>` 中的登记副本。禁止接入或修改业务图、复用用户进程、改注册表、信任路径、全局启动设置或生产配置。CAD 绘图、改图、预览和复核不用 Computer Use。图面检查用浩辰原生输出，要求真人输入时由操作人直接使用 CAD 原生命令提示。
- **核对授权。** 场景名称和 Lab 标志限定测试范围，不代表取得操作授权。保存、另存、删除、共享定义变更、删列、文件输出和丢弃未保存试验内容等须先确认具体对象和范围。产品声明的 `approvalMethods` 还须按预检返回的文档、方法、计划号和摘要逐次批准。不得跨文档、跨会话或跨版本复用。
- **通道分离。** G 只计主通道的受控版试验。主客户端使用随 DLL 解出的程序或隔离 Python 进程，不加载 pywin32，不调用 COM、AutoLISP 或备用脚本。I 是另行授权的独立备用只读演练。对照测速和专用故障注入也单列。

## 3　新建、绑定和加载

以下示例复测空白 A 的 `basic`。每轮使用新名称。除按先后关系共用样本的步骤外，不同样本或不兼容的初始状态应分轮执行。

```powershell
. ./scripts/Environment.ps1
& $Dotnet restore ./tests/GcadAI.Lab/GcadAI.Lab.csproj --locked-mode
if ($LASTEXITCODE -ne 0) { throw '助手依赖核对失败。' }
& $Dotnet build ./tests/GcadAI.Lab/GcadAI.Lab.csproj -c Release --no-restore
if ($LASTEXITCODE -ne 0) { throw '助手编译失败。' }
$run = 'm3check' + (Get-Date -Format 'yyyyMMddHHmmss')
$new = & ./tests/GcadAI.Lab/New-Run.ps1 -Run $run -Package $kit
$base = Join-Path $PWD "sandbox/m2/$run"
$lab = $new.Lab
$draw = $new.Drawing
$plugin = Join-Path $lab 'GcadAI.Plugin.dll'
$helper = Join-Path $lab 'GcadAI.Lab.dll'
if ((Get-FileHash -LiteralPath $plugin).Hash -ne $sha -or
    (Get-FileHash -LiteralPath $helper).Hash -ne $new.LabHash) { throw '加载文件不符。' }
$env:GCADAI_PORTABLE_HOME = Join-Path $base 'clients'
```

在上述**专用终端**的环境中另行启动已获准的独立浩辰进程，使其继承本轮 `GCADAI_PORTABLE_HOME`。只打开 `$draw` 指向的 A，不接管已打开的业务实例。`New-Run.ps1` 不会启动宿主。确认新进程的实际 PID 和唯一活动图路径，再执行以下绑定。只在需要相应夹具且已授权时，首次绑定加 `-EnableReopen` 或 `-EnableMarkerErase` 等专用参数。

```powershell
$trialPid = [int] (Read-Host '本轮独立浩辰进程 PID')
$proc = Get-Process -Id $trialPid
$bound = & ./tests/GcadAI.Lab/New-Run.ps1 -Run $run -CadPid $trialPid
if ($bound.Path -ne $draw -or $bound.Lab -ne $lab) { throw '试验绑定不符。' }
$plugin
$helper
```

在同一试验进程按顺序执行两次原生 `NETLOAD`，先选 `$plugin`，再选 `$helper`。本轮一次性 `lab/load.scr` 只负责两次固定加载，不含绘图逻辑。不得照搬旧路径。不要输出或复制 `lab.json` 的认证令牌。助手应生成 `ready.json`，产品应在本轮客户端目录生成 `gcadai.exe` 和初始化日志。若缺一项，停止并核对进程、路径及版本。

新试验须有启动记录。已有启动助手生成 `start.json` 时直接核对，手工准备时只在缺少记录且完成下列身份核实后新建。示例按配置中的客户端标识找到日志，不猜选端点。

```powershell
$ready = Get-Content -LiteralPath (Join-Path $lab 'ready.json') -Raw | ConvertFrom-Json
$ticks = $proc.StartTime.ToUniversalTime().Ticks.ToString()
$client = Join-Path $base "clients/$($cfg.client)"
$exe = Join-Path $client 'gcadai.exe'
if ((Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash -ne
    '94CDAB659F325432146C6A7175639796559AEE32D4DB1400CC7F3DFD54EE6F6B') {
    throw '解包客户端与 RC1 基准不一致。'
}
$logs = @(Get-ChildItem -LiteralPath (Join-Path $client 'logs') -Filter "$trialPid-*.jsonl")
if ($logs.Count -ne 1) { throw '初始化日志不唯一。' }
$head = Get-Content -LiteralPath $logs[0].FullName -TotalCount 1 | ConvertFrom-Json
$init = $head.detail
if ($ready.pid -ne $trialPid -or "$($ready.startTicks)" -ne $ticks -or
    $head.kind -ne 'initialized' -or $head.channel -ne 'dotnet' -or
    $init.processId -ne $trialPid -or $init.clientDirectory -ne $client -or
    $init.version -ne "$($cfg.version)+$($cfg.source)" -or -not $init.controlled) {
    throw '助手与候选版身份不符。'
}
$sid = $init.sessionId
& $exe current --pid $trialPid --session $sid --path $draw
if ($LASTEXITCODE -ne 0) { throw '活动图未核实。' }
$record = Join-Path $base 'start.json'
if (-not (Test-Path -LiteralPath $record)) {
    $startup = [ordered]@{
        run=$run
        pid=$trialPid
        start=$ticks
        drawing=$draw
        plugin=$plugin
        sha=$sha
        labHash=$new.LabHash
        version=$init.version
        controlled=$true
        time=[DateTime]::UtcNow.ToString('o')
    }
    $startup | ConvertTo-Json | Out-File -LiteralPath $record -Encoding utf8 -NoClobber
}
$check = Get-Content -LiteralPath $record -Raw | ConvertFrom-Json
if ($check.pid -ne $trialPid -or $check.start -ne $ticks -or $check.version -ne $init.version -or
    $check.drawing -ne $draw -or $check.sha -ne $sha -or $check.labHash -ne $new.LabHash) {
    throw '启动记录与本轮不符。'
}
```

核对 `current` 的双路径、文档编号、激活序号、只读标记、命令状态、单位、图层、DBMOD 和未决请求。初始 A 应为可写、空闲、未修改的毫米制空白模型。用本轮助手独立读取，随后运行受控主通道。

```powershell
$labCli = 'tests/GcadAI.Lab/lab.py'
$driver = 'tests/host/candidate3.py'
$ident = @('--run',$run,'--pid',$trialPid,'--session',$sid,'--sha',$sha)
& $py -I -S -B -X utf8 $labCli $run status
if ($LASTEXITCODE -ne 0) { throw '独立状态读取失败。' }
& $py -I -S -B -X utf8 $driver @ident regression3 --case basic
if ($LASTEXITCODE -ne 0) { throw '保留日志并核对原编号，禁止重发。' }
```

[候选版入口](../../tests/host/candidate3.py) 会检查解释器隔离参数、加载目录、启动时间、DLL 摘要和会话，并记录实际导入的 SDK 文件及被拦截的导入。驱动参数放在驱动名之后。不要重复提供 PID、会话或 DLL 摘要。

## 4　按场景准备样本

完整试验名和阶段见 [m3-rc1.json](m3-rc1.json) 的 `runs`。下表给出 `candidate3.py @ident` 后面的参数。助手动作另行使用 `lab.py <新试验名> <动作> [图别]`，每步核对回执和活动图。不同类型的 B 或 C 分别创建，不在原样本上改造成另一种样本。

| 目标 | 准备和运行 |
|---|---|
| 常规 P0 | 每组新空 A，`regression3 --case` 分别指定 `basic`、`sheet`、`pickfirst`、`engineering`、`rack`、`curves`、`blocks`、`recovery`。 |
| 同名图、活动状态和图层 | 空 A 下先 `fixture B` 和 `fixture C`，未打开时运行 `extra_p0 mdi`。其他独立轮次分别用 `fixturestandards B`、`fixturebounds B`、`fixturelayout C`、`fixture F`、`fixture B`，再由助手 `open` 对应图，执行 `extra_p0 standards`、`bounds`、`layout`、`grid`、`layers`。 |
| 保存、另存和重开 | 首次绑定启用 `-EnableReopen`，助手打开 D。依次执行 `extra_p0 create`、`copy`、`save`、`reread`，再由助手打开 G 执行 `extra_p0 reopen`。核备份、已有目标拒绝、源图摘要和组记录。`reread` 只读已打开的 D，磁盘重开证据取 G。 |
| 共享定义、隔离和删除 | `fixtureannotated E` 后打开 E，分别执行 `extra_p0 nested`、`shared`、`isolate`、`attributes`。另取新空 A 跑 `extra_p0 erase`。`observe` 需已授权的 `-EnableMarkerErase` 和预制未打开的普通 B。 |
| 跨图和原生表格 | 新空 A 及未打开的普通 B、C 上运行 `mdi3`。`tables3 --case all`、`preview`、`formatted` 按配置独立准备。`paper` 使用 `fixturetables C` 并打开 C。 |
| 原生几何与块 | `annotations3 --preview`、`boundaries3`、`blocks3 --case both --preview` 使用各自的空白样本。D05 另用 `dimension_more --case undo` 和 `--case reopen`，按 [Enable-More.ps1](../../tests/GcadAI.Lab/Enable-More.ps1) 限定 D05 的本轮专用登记。 |
| 向量与嵌表 | `embedded_sample --record`、`vector_export --format dxf`，WMF 另用 `vector_export --format wmf --arm-wmf --cn-style`。FILEDIA 临时调整与恢复仅限试验助手，正式产品不代改。嵌表为合成 OOXML，不激活办公程序。 |
| 视口及 PDF | 分别用 `fixtureviewports C`、`fixtureunlocked C`、`fixtureplotmodel C` 并打开 C。锁定和未锁定视口分别运行 `viewports3`、`viewports3 --unlocked`。纸空间运行 `pdf3 --case paper`、`layout`、`scale`，模型空间运行 `pdf3 --case model`。用安装了 PyMuPDF 的独立核查环境执行 `python -I -B -X utf8 tests/host/check_pdf3.py --run <新试验名> --case <同一模式>`，核页序、横竖 A3、比例和彩色或黑白效果。 |
| 业务联动 | `engineering3 --case ledger`、`engineering3 --case pages`、`engineering3 --case pages --visual`。分别核对工作簿摘要、坐标轴序、非目标图元、图签归页、面积、原生图面和撤销。 |

未在表中展开的特殊参数以同名历史 `reports/runs/channel-<试验名>-<驱动>-*.json` 的 `args` 字段为准，只复用方法及合成输入。重新取得身份、句柄、路径、预检和授权，不能复制旧请求。试验名另有前缀约束时按驱动要求新建，例如 `m3large`、`m3drift`。

## 5　H 双实例及 C/T07 真人输入

本轮 H 的 [双实例回执](../../reports/runs/h3-pair-m3ha01-d678bd1b366040449b61e17ce5787df7.jsonl) 对应 `m3ha01` 和 `m3hb01`，两进程各自打开不同目录的同名 A。纯 C# 客户端只向第一进程提交一条试验线，收到结果后在确认回执前断开，重连查原编号，确认只出现一次且另一图未变，再执行一次撤销。原第一进程退出后，`m3ha02` 的 [重启核查](../../reports/runs/h3-restart-m3ha02-c8cf08b406934fd480458866fa9d8a44.jsonl) 验证旧会话、旧文档编号和旧请求失效。该次换了试验目录，同路径关闭重开的判据另见 `m3rcmdi`。

复测时分别记录新进程的三组身份。`--prior` 只填本次 `pair` 在 `reports/runs` 生成的文件名。重启步骤必须等原第一宿主退出后执行，不能根据 PID 不同就假定原会话失效。

```powershell
& ./tests/GcadAI.MultiHost/Build-H.ps1
$h = 'artifacts/tests/h/HTrial.exe'
& $h pair --run $runA --pid $pidA --session $sidA --other-run $runB --other-pid $pidB --other-session $sidB --sha $sha
if ($LASTEXITCODE -ne 0) { throw '双实例试验未通过。' }
```

```powershell
& $h restart --run $newRun --pid $newPid --session $newSid --prior $pairFileName --sha $sha
if ($LASTEXITCODE -ne 0) { throw '原会话或新绑定未核实。' }
```

本轮 `m3ha02` 在完成重启核查后继续进行真人输入。按第 3 节对新进程重新取得 `$ident`，不要沿用上一轮 PID 或会话。每一步独立运行，操作人在当前专用进程直接输入，不能模拟按键或把预选集当作真人多选。

| 驱动参数 | 现场操作与判据 |
|---|---|
| `extra_p0 field` | 第一次输入 `100,100`，第二点按 Esc。再输入越界值 `12000`。第三次等两秒再输入 `3`。检查依次得到 `CANCELLED`、`OUT_OF_RANGE`、`TIMEOUT`，且模型未新增图元。正常输入左柱脚 `100,100`、右柱脚 `@5000,0`、柱高 `3000`，核对右点实际为 [5100,100,0]、原生尺寸量测为 5000，撤销后还原空图。 |
| `extra_p0 pair` | 在同一 A 创建一条开折线和一条闭折线，各三个顶点。 |
| `extra_p0 manual_escape` | 在原生多选提示按 Esc，检查取消回执、无残余选择和图元不变。 |
| `extra_p0 manual_select` | 在仅有两条试验折线的 A 中输入 `ALL` 并回车，再回车结束。保留本轮 `input-<试验名>-selection-*.jsonl` 原始文件。 |
| `extra_p0 vertices --selection <原始文件名>` | 保持原激活序号和原始句柄，先开线后闭线，逐点复核 CSV、六条编号文字和一次撤销。 |

已归档的证据包括 [C 输入与量测](../../reports/runs/extra-p0-m3ha02-field-6769e3efcfd647249651bf7a7f9f8260.jsonl)、[取消](../../reports/runs/input-m3ha02-cancel_selection-3e40356452e24527b96e3b36aca818e2.jsonl)、[多选](../../reports/runs/input-m3ha02-selection-532124cca68341b887f84c0e42854c66.jsonl) 和 [顶点 CSV](../../reports/runs/extra-p0-m3ha02-vertices-e842e33297224b369f3f0421453cf48e.csv)。这些记录证明本轮实测，不能作为新进程的输入或授权。

## 6　独立辅助验证及收尾

- **I 备用演练。** 按 [独立复现步骤](../../tests/recovery/README.md) 核对 `m3irecoveryrc` 的离线、缺能力和提交后断线三种场景。只有显式选择备用入口才允许独立 COM 进程只读核验，禁止跨通道写入或重发。恢复后重新握手、核图和读回，再由 .NET 处理新编号。离线阶段使用不同进程，不能将其并入主通道 G。
- **异常与性能。** `m3lababort` 用同源独立试验包 `m3-3a92110c65c9`，核实 `TEST_ABORT_AFTER_ERASE`、未提交且无虚假增量。它与 RC1 的 DLL 摘要不同，禁止作为产品加载。计时另查预热、正式轮次、源图复位及输出一致性。不得用测速结果替代工作流或图面验收。
- **现场结束。** 每个请求核对实际会话、对象、提交和保存状态。文件输出核摘要、路径、实际图面及源图是否保持原值。结果未知或未确认时停止写入，查 `request_status` 原编号，不重放。一次撤销后 DBMOD 可能仍非零，不能据此自动丢弃内容。
- **关闭证据。** 仅按授权处理试验图。先用助手 `reviewclose` 读取指定试验副本并核对实际内容，确认可丢弃且未变化后才可对该副本执行 `discardreviewed`。记录真实文件路径和关闭前后摘要至 `closed.json`。所有试验图关闭后，保留助手最后一次 `status` 的真实返回为 `final.json`，要求 `active=null` 且 `opened` 为空。不手造通过记录，不关闭业务宿主。
- **归档。** 保留 `start.json`、`ready.json`、候选版初始化和响应日志、`channel-*.json`、驱动 JSONL、独立核对、原生输出、CSV 和关闭证据。记录文件不得暴露认证令牌或未确认回执凭据。检查末行与对应阶段相符，H 分别为 `pair_pass`、`restart_pass`。有失败、缺失或版本不一致的记录时单列原因，不拼接不同试验结果。

[本轮验收表](../migration/m3-validation.csv) 按 30 项 P0 与 22 项 P1 归档。[审计索引](../../reports/m3-acceptance.json) 保留证据路径、摘要及分组。结论仅适用于记录中的宿主、候选文件和合成样例，不扩大到业务图、真实嵌表、工作簿写回或默认启动通道。
