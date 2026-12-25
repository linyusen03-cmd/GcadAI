#Requires -Version 7.0
[CmdletBinding()]
param()
. "$PSScriptRoot\Environment.ps1"

# This is a byte-for-byte local fixture, not an exported or verified drawing.
$template = Join-Path $HostRoot 'UserDataCache\Template\gcadiso.dwt'
$target = Join-Path $ProjectRoot 'sandbox\rack-demo.dwg'
$hash = (Get-FileHash -LiteralPath $template -Algorithm SHA256).Hash
if ($hash -ne '7B84A7298D7798465015FD8AEDC5214A056B885D93C7FA2F748FBDAA5706FF54') {
    throw '公制模板版本与 M0 核验记录不符，请先复核。'
}
[void][IO.Directory]::CreateDirectory((Split-Path -Parent $target))
if (-not (Test-Path -LiteralPath $target)) { [IO.File]::Copy($template, $target, $false) }
if ((Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash -ne $hash) {
    throw "已存在不同内容的测试图，请保留现场，不覆盖 $target"
}
Write-Output "测试图副本已核对 $target ($hash)"
