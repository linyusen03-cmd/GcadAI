#Requires -Version 7.0
[CmdletBinding()]
param([ValidateSet('Debug','Release')][string]$Configuration = 'Release')
. "$PSScriptRoot\Environment.ps1"
Push-Location -LiteralPath $ProjectRoot
try {
    foreach ($name in @('gcad.exe', 'GcCoreMgd.dll', 'GcDbMgd.dll')) {
        $item = Get-Item -LiteralPath (Join-Path $HostRoot $name)
        if ($item.VersionInfo.FileVersion -ne '26.2.0.1226') { throw "未核验的宿主文件 $name" }
    }
    Invoke-ProjectDotnet build GcadAI.sln -c $Configuration --nologo -warnaserror "-p:GcadHome=$HostRoot"
    $out = Join-Path $ProjectRoot "src\GcadAI.Plugin\bin\$Configuration\net8.0-windows"
    $dlls = @(Get-ChildItem -LiteralPath $out -File -Filter '*.dll')
    if ($dlls.Count -ne 1 -or $dlls[0].Name -ne 'GcadAI.Plugin.dll') {
        throw '输出目录必须仅有插件自身的 DLL。请检查项目引用。'
    }
    Get-FileHash -LiteralPath $dlls[0].FullName -Algorithm SHA256 | Format-List
}
finally { Pop-Location }
