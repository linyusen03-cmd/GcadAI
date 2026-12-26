#Requires -Version 7.0
[CmdletBinding()]
param([ValidateSet('Debug','Release')][string]$Configuration = 'Release', [switch]$LabIO, [switch]$Controlled)
if ($LabIO -and $Controlled) { throw "受控读写构建与专项试验构建互斥。" }
. "$PSScriptRoot\Environment.ps1"
Push-Location -LiteralPath $ProjectRoot
try {
    $pin = Get-Content -LiteralPath 'config\host-2026.json' -Raw | ConvertFrom-Json
    foreach ($prop in $pin.sha256.PSObject.Properties) {
        $item = Get-Item -LiteralPath (Join-Path $HostRoot $prop.Name)
        if ($item.VersionInfo.FileVersion -ne $pin.fileVersion -or
            (Get-FileHash -LiteralPath $item.FullName -Algorithm SHA256).Hash -ne $prop.Value) {
            throw "未核验的宿主文件 $($prop.Name)"
        }
    }
    Invoke-ProjectDotnet build GcadAI.sln -c $Configuration --nologo -warnaserror "-p:GcadHome=$HostRoot" "-p:GcadAILabIO=$($LabIO.IsPresent)" "-p:GcadAIControlled=$($Controlled.IsPresent)"
    $out = Join-Path $ProjectRoot "src\GcadAI.Plugin\bin\$Configuration\net8.0-windows"
    $dlls = @(Get-ChildItem -LiteralPath $out -File -Filter '*.dll')
    if ($dlls.Count -ne 1 -or $dlls[0].Name -ne 'GcadAI.Plugin.dll') {
        throw '输出目录必须仅有插件自身的 DLL。请检查项目引用。'
    }
    Get-FileHash -LiteralPath $dlls[0].FullName -Algorithm SHA256 | Format-List
}
finally { Pop-Location }
