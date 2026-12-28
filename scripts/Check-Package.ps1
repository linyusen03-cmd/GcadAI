#Requires -Version 7.0
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Package)
. "$PSScriptRoot\Environment.ps1"

$dir = Get-Item -LiteralPath $Package
if ($dir.Parent.FullName -ne $Work -or $dir.Name -notmatch '^m[123]-[a-f0-9]{12}$') {
    throw '请选择本项目 artifacts 目录中的 M1、M2 或 M3 测试包。'
}
$meta = Get-Content -LiteralPath (Join-Path $dir.FullName 'manifest.json') -Raw | ConvertFrom-Json
$binary = Join-Path $dir.FullName 'GcadAI.Plugin.dll'
$dwg = Join-Path $ProjectRoot 'sandbox\rack-demo.dwg'
$hash = (Get-FileHash -LiteralPath $binary -Algorithm SHA256).Hash
$fixture = Get-SandboxDigest $dwg
$prefix = if ($meta.protocol -eq 2 -and $meta.version -match '-m3\.') { 'm3-' } elseif ($meta.protocol -eq 2) { 'm2-' } else { 'm1-' }
if ($hash -ne $meta.sha256 -or $dir.Name -ne ($prefix + $hash.Substring(0, 12)) -or
    (Get-Item -LiteralPath $binary).VersionInfo.ProductVersion -ne $meta.informationalVersion -or
    $meta.binary -ne 'GcadAI.Plugin.dll' -or $fixture -ne $meta.fixtureSha256 -or
    @(Get-ChildItem -LiteralPath $dir.FullName -File -Filter '*.dll').Count -ne 1) {
    throw '测试包或测试图核对失败。请保留现场，不加载。'
}
$pin = Get-Content -LiteralPath (Join-Path $ProjectRoot 'config\host-2026.json') -Raw | ConvertFrom-Json
if ($fixture -ne $pin.template.sha256) { throw '测试图偏离 M0 基线。' }
foreach ($prop in $pin.sha256.PSObject.Properties) {
    if ((Get-FileHash -LiteralPath (Join-Path $HostRoot $prop.Name) -Algorithm SHA256).Hash -ne $prop.Value) {
        throw "宿主版本已变化，请重新核验 $($prop.Name)"
    }
}
[pscustomobject]@{
    Version = $meta.version
    Plugin = $binary
    SHA256 = $hash
    TestDrawing = $dwg
    Status = '文件核对通过。实际加载版本、行为和权限须另行核验。'
    LabOnly = $meta.labOnly -eq $true
    SingleFile = $meta.PSObject.Properties['singleFile'] -and $meta.singleFile -eq $true
    ControlledWrite = $meta.PSObject.Properties['controlledWrite'] -and $meta.controlledWrite -eq $true
} | Format-List
