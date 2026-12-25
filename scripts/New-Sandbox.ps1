#Requires -Version 7.0
[CmdletBinding()]
param()
. "$PSScriptRoot\Environment.ps1"

# This is a byte-for-byte local fixture, not an exported or verified drawing.
$pin = Get-Content -LiteralPath (Join-Path $ProjectRoot 'config\host-2026.json') -Raw | ConvertFrom-Json
$template = Join-Path $HostRoot $pin.template.path
$target = Join-Path $ProjectRoot 'sandbox\rack-demo.dwg'
$hash = (Get-FileHash -LiteralPath $template -Algorithm SHA256).Hash
if ($hash -ne $pin.template.sha256) {
    throw '公制模板版本与 M0 核验记录不符，请先复核。'
}
[void][IO.Directory]::CreateDirectory((Split-Path -Parent $target))
if (-not (Test-Path -LiteralPath $target)) { [IO.File]::Copy($template, $target, $false) }
if ((Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash -ne $hash) {
    throw "已存在不同内容的测试图，请保留现场，不覆盖 $target"
}
Write-Output "测试图副本已核对 $target ($hash)"
