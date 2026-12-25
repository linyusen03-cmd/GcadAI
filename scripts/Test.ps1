#Requires -Version 7.0
[CmdletBinding()]
param()
. "$PSScriptRoot\Environment.ps1"
Push-Location -LiteralPath $ProjectRoot
try {
    & "$PSScriptRoot\Build.ps1" -Configuration Release
    $runner = if ($env:GCADAI_RUNTIME) { $env:GCADAI_RUNTIME } else { $Dotnet }
    $env:GCADAI_TEST_RUNTIME = $runner
    & $runner .\tests\GcadAI.Offline\bin\Release\net8.0-windows\GcadAI.Offline.dll
    if ($LASTEXITCODE -ne 0) { throw 'C# 离线测试失败。' }
    & $Python -I -S -B -X utf8 -m unittest discover -s tests/integration -p 'test_*.py' -v
    if ($LASTEXITCODE -ne 0) { throw '离线管道测试失败。' }
}
finally { Pop-Location }
