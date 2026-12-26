# GcadAI · 浩辰 CAD 2026 只读接入指南

适用于本地 x64 专业版 `26.2.0.1226`、Windows、CPython 3.11 及以上版本。插件使用浩辰自带的 .NET 接口。读取命令仅用 Python 标准库。此指南随只读便携包提供，命令在解压后的根目录执行。使用工程目录时，按工程 README 选定已核对的包。

## 1. 加载前核对

完整解压到本地可写目录，保留 `artifacts/m2-<摘要前12位>/GcadAI.Plugin.dll` 的层级。避免从压缩文件内打开 DLL。包内 `SHA256SUMS.txt` 列出每个文件的摘要，解压前先核对交付方提供的 ZIP 摘要。用 PowerShell 7 在解压目录执行下列检查。

```powershell
$ErrorActionPreference = 'Stop'
$root = (Get-Location).Path
foreach ($line in Get-Content -LiteralPath .\SHA256SUMS.txt -Encoding utf8) {
    if ($line -notmatch '^([0-9A-F]{64})  ([a-zA-Z0-9_./-]+)$') { throw '摘要格式异常' }
    $expected = $Matches[1]
    $relative = $Matches[2]
    if ($relative.Contains('..') -or [IO.Path]::IsPathRooted($relative)) { throw '相对路径异常' }
    $file = Join-Path $root $relative
    if ((Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash -ne $expected) { throw "文件不符 $relative" }
}
$plugins = @(Get-ChildItem -Path .\artifacts\m2-*\GcadAI.Plugin.dll -File)
if ($plugins.Count -ne 1) { throw '请使用独立解压目录' }
$plugins[0].FullName
```

1. 保留正常工作图的保存状态。首次试用请选择获准的测试图和已核对的浩辰进程。若出现 Candela3D 的“检测到新版本”，在所属窗口选择“下次更新”即可，双屏环境需核对该弹窗所属进程。
2. 等浩辰命令行空闲，键入 `NETLOAD`，选择上一步输出的 DLL。看到“GcadAI M2 已就绪，可切换当前图纸。只读接入”后再连接。若安全策略阻止加载，核实来源和文件摘要，保持现有信任与安全设置。
3. 每个进程只需加载一次。同一进程里新开 DWG、切换标签、关图后重开、重新连接客户端均不需要重新加载。关闭全部图纸时服务仍可用，当前图为空。重启进程或更换版本后需要重新加载。没有设置开机自启或 CAD 自动加载。

## 2. 确认活动图

```powershell
$python = 'python'
$cli = @('-I','-S','-B','-X','utf8','scripts/gcad.py')
& $python @cli discover
& $python @cli current
```

如果同一登录会话有多个进程，先读取 `discover` 的候选，人工按进程、会话和活动路径确认。将已核对的两个值分别放入 `$cadPid`、`$session`，再运行下例。未指定时仅允许一个候选。

```powershell
$scope = $cli + @('--pid', $cadPid, '--session', $session)
& $python @scope documents
$reply = & $python @scope current | ConvertFrom-Json
if ($LASTEXITCODE -ne 0 -or !$reply.ok -or !$reply.verified) { throw '当前图未核实' }
$dwg = $reply.data.activeDatabasePath
$reply.data.active | Format-List
$reply.data.summary | Format-List
$dwg
```

核对 `$dwg` 是否为预期完整路径，确认图层、只读状态、修改标记、空间、单位和命令状态。`isReadOnly` 记录 CAD 对该图的打开方式，`writeEnabled` 记录插件写权限。普通发布包始终禁止写入。未命名、无图、路径不一致或命令未结束时，可查询 `status`，不能将握手成功当作图纸已核实。

## 3. 读取与翻页

确认目标后，在同一个 PowerShell 会话执行。只运行过单进程命令时，将 `$scope` 设为 `$cli`，并将 `$dwg` 设为已核对的绝对路径。

```powershell
& $python @scope read get_layers --path $dwg
& $python @scope read query_entities --path $dwg --args '{"count_only":true,"summary":true}'
$file = "page-$([guid]::NewGuid().ToString('N')).json"
& $python @scope read query_entities --path $dwg --args '{"fields":["handle","type","layer"],"limit":20}' |
    Out-File -Encoding utf8 -NoClobber -FilePath $file
if ($LASTEXITCODE -ne 0) { throw '读取失败，保留本次回执' }
$page = Get-Content -Raw -LiteralPath $file | ConvertFrom-Json
if ($page.ok -and $null -ne $page.data.result.next_offset) {
    $args2 = @{fields=@('handle','type','layer'); limit=20; offset=$page.data.result.next_offset} | ConvertTo-Json -Compress
    & $python @scope read query_entities --binding $file --args $args2
}
```

每次翻页都要保留同一组筛选条件和字段，引用上一页的完整回执。切图、切出又切回、重开、图纸变化或切换空间后放弃旧分页。新任务重新执行 `current`。窗口选取和包围盒初筛的含义不同。无法确定几何关系时，缩小对象类型和句柄范围，再核对。

## 4. 退出与故障定位

- `AMBIGUOUS_ENDPOINT` 表示匹配到多个进程。按上节指定原进程及会话。
- `UNVERIFIED_DOCUMENT`、`WRONG_DOCUMENT`、`STALE_ACTIVATION` 或 `STALE_READ` 表示绑定失效。核对正在操作的窗口、图名和完整路径，重新读取。
- `INSPECTION_ONLY` 或 `READ_ONLY` 表示只读保护生效。不要增加授权文件或改动信任设置。
- 遇到 `BUSY` 或 `CAD_BUSY` 等待原命令结束，不发送 Esc 取消他人操作。找不到端点时检查同一 Windows 登录会话、浩辰版本、加载提示和 `logs` 中最新的本地 JSONL。
- 在浩辰命令行执行 `GCADAISTOP` 可停用当前服务。停止服务不会卸载已加载的程序集。需要恢复服务、升级或回退时，按正常流程处理自己的未保存图纸，在新的浩辰进程加载选定版本。
- 本包不包含写入试验助手、样本图、自动加载配置或用户数据。运行后生成的日志、读取结果及会话信息仅供本机核对，分享前应脱敏。
