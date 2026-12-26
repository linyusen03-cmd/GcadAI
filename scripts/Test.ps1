#Requires -Version 7.0
[CmdletBinding()]
param([switch]$LabIO, [switch]$Controlled)
. "$PSScriptRoot\Environment.ps1"
Push-Location -LiteralPath $ProjectRoot
try {
    & "$PSScriptRoot\Build.ps1" -Configuration Release -LabIO:$LabIO -Controlled:$Controlled
    $runner = if ($env:GCADAI_RUNTIME) { $env:GCADAI_RUNTIME } else { $Dotnet }
    $env:GCADAI_TEST_RUNTIME = $runner
    & $runner .\tests\GcadAI.Offline\bin\Release\net8.0-windows\GcadAI.Offline.dll
    if ($LASTEXITCODE -ne 0) { throw 'C# 离线测试失败。' }
    & $Python -I -S -B -X utf8 -m unittest discover -s tests/integration -p 'test_*.py' -v
    if ($LASTEXITCODE -ne 0) { throw '离线管道测试失败。' }
    foreach ($suite in @('Operations', 'Input', 'Tracking', 'Parameters')) {
        $project = "tests\GcadAI.$suite.Offline"
        Invoke-ProjectDotnet build $project -c Release --nologo -warnaserror
        $binary = Join-Path $project "bin\Release\net8.0-windows\GcadAI.$suite.Offline.dll"
        if ($suite -eq 'Parameters') {
            $sample = & $Python -I -S -B -X utf8 (Join-Path $project 'frame.py')
            if ($LASTEXITCODE -ne 0) { throw '参数化构图失败。' }
            $sample | & $runner $binary
        } else { & $runner $binary }
        if ($LASTEXITCODE -ne 0) { throw "$suite 离线测试失败。" }
    }
    & $Python -I -S -B -X utf8 -m unittest discover -s tests/mcp -v
    if ($LASTEXITCODE -ne 0) { throw 'MCP 标准输入输出测试失败。' }
}
finally { Pop-Location }
