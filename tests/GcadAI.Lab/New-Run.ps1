#Requires -Version 7.0
# Prepare disposable fixtures only. No CAD process, startup setting or command is invoked.
[CmdletBinding(DefaultParameterSetName='Create')]
param(
    [Parameter(Mandatory)][ValidatePattern('^[A-Za-z0-9_-]{1,64}$')][string]$Run,
    [Parameter(Mandatory, ParameterSetName='Create')][string]$Package,
    [Parameter(Mandatory, ParameterSetName='Bind')][int]$CadPid,
    [Parameter(ParameterSetName='Bind')][switch]$EnableBlockIsolation
)

. "$PSScriptRoot\..\..\scripts\Environment.ps1"
$base = Join-Path $ProjectRoot "sandbox\m2\$Run"
$lab = Join-Path $base 'lab'
$first = Join-Path $base 'A\同名测试.dwg'
$cfg = Join-Path $lab 'lab.json'
if ($PSCmdlet.ParameterSetName -eq 'Bind') {
    $proc = Get-Process -Id $CadPid
    if ($proc.Path -ne (Join-Path $HostRoot 'gcad.exe') -or
        $proc.SessionId -ne (Get-Process -Id $PID).SessionId -or
        (Get-SandboxDigest $first) -ne (Get-Content "$ProjectRoot\config\host-2026.json" -Raw | ConvertFrom-Json).template.sha256) {
        throw '进程、登录会话或初始样本不符。'
    }
    $config = [ordered]@{
        pid = $proc.Id
        startTicks = $proc.StartTime.ToUniversalTime().Ticks
        token = [Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
        drawings = [ordered]@{
            A = 'A/同名测试.dwg'
            B = 'B/同名测试.dwg'
            C = 'C/同名测试.dwg'
            D = 'D/同名测试.dwg'
            E = 'E/同名测试.dwg'
            F = 'F/同名测试.dwg'
        }
    }
    $file = [IO.File]::Open($cfg, 'CreateNew', 'Write', 'None')
    try { $file.Write([Text.Encoding]::UTF8.GetBytes(($config | ConvertTo-Json))) }
    finally { $file.Dispose() }
    if ($EnableBlockIsolation) {
        $grant = [IO.File]::Open((Join-Path $lab 'isolate.local'), 'CreateNew', 'Write', 'None')
        try { $grant.Write([Text.Encoding]::ASCII.GetBytes(('{0}:{1}:E' -f $proc.Id, $config.startTicks))) }
        finally { $grant.Dispose() }
    }
    return [pscustomobject]@{ Pid = $proc.Id; Path = $first; Lab = $lab }
}

$release = (Get-Item -LiteralPath $Package).FullName
$null = & "$ProjectRoot\scripts\Check-Package.ps1" -Package $release
if ((Get-Content "$release\manifest.json" -Raw | ConvertFrom-Json).protocol -ne 2) { throw '仅支持 v2。' }
if (Test-Path -LiteralPath $base) { throw '已有同名试验目录，拒绝覆盖。' }
foreach ($candidate in @("$ProjectRoot\sandbox","$ProjectRoot\sandbox\m2")) {
    if ((Test-Path -LiteralPath $candidate) -and (Get-Item -LiteralPath $candidate).Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) {
        throw '测试目录不能重定向。'
    }
}
$labDll = Get-Item -LiteralPath "$PSScriptRoot\bin\Release\net8.0-windows\GcadAI.Lab.dll"
foreach ($child in @('A','B','C','D','E','F','lab')) {
    [void][IO.Directory]::CreateDirectory((Join-Path $base $child))
}
[IO.File]::Copy("$ProjectRoot\sandbox\rack-demo.dwg", $first, $false)
[IO.File]::Copy($first, "$base\D\同名测试.dwg", $false)
foreach ($src in @("$release\GcadAI.Plugin.dll", $labDll.FullName)) {
    $dst = Join-Path $lab ([IO.Path]::GetFileName($src))
    [IO.File]::Copy($src, $dst, $false)
    if ((Get-FileHash -LiteralPath $src).Hash -ne (Get-FileHash -LiteralPath $dst).Hash) { throw '复制件摘要不符。' }
}
[pscustomobject]@{ Drawing = $first; Lab = $lab; LabHash = (Get-FileHash -LiteralPath $labDll.FullName).Hash }
