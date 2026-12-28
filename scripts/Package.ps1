#Requires -Version 7.0
[CmdletBinding()]
param([switch]$LabIO, [switch]$Controlled)
. "$PSScriptRoot\Environment.ps1"
Push-Location -LiteralPath $ProjectRoot
try {
    $stamp = [DateTime]::UtcNow.ToString('yyyyMMddTHHmmssfffZ')
    $dir = Join-Path $ProjectRoot 'reports\runs'
    [void][IO.Directory]::CreateDirectory($dir)
    $report = Join-Path $dir "offline-$stamp.txt"
    & "$PSScriptRoot\Test.ps1" -LabIO:$LabIO -Controlled:$Controlled *>&1 | Tee-Object -FilePath $report
    & "$PSScriptRoot\New-Sandbox.ps1"
    $artifact = Get-Item -LiteralPath 'src\GcadAI.Plugin\bin\Release\net8.0-windows\GcadAI.Plugin.dll'
    $hash = (Get-FileHash -LiteralPath $artifact.FullName -Algorithm SHA256).Hash
    $versions = ([xml](Get-Content 'Directory.Build.props' -Raw)).SelectNodes('/Project/PropertyGroup/Version')
    if ($versions.Count -ne 1) { throw '要求单一工程版本。' }
    $version = $versions[0].InnerText
    $head = git rev-parse HEAD
    if ($LASTEXITCODE -ne 0 -or $artifact.VersionInfo.ProductVersion -ne "$version+$head") {
        throw '程序集标识与当前源码提交不符。'
    }
    $changed = git status --porcelain -- 'src' 'Directory.Build.props' 'schemas' 'tests' 'scripts' 'examples/json' 'adapters/gcadai-mcp' ':(exclude)tests/host'
    if ($LASTEXITCODE -ne 0 -or $changed) { throw '发布前请先提交源码、接口及离线测试。' }
    $prefix = if ($version -match '-m3\.') { 'm3-' } else { 'm2-' }
    $package = Join-Path $Work ($prefix + $hash.Substring(0, 12).ToLowerInvariant())
    [void][IO.Directory]::CreateDirectory($package)
    $dll = Join-Path $package $artifact.Name
    if (-not (Test-Path -LiteralPath $dll)) { [IO.File]::Copy($artifact.FullName, $dll, $false) }
    if ((Get-FileHash -LiteralPath $dll -Algorithm SHA256).Hash -ne $hash) { throw "已有同名不同内容的 DLL，停止打包。" }
    $manifest = Join-Path $package 'manifest.json'
    if (-not (Test-Path -LiteralPath $manifest)) {
        [ordered]@{
            product = 'GcadAI'
            version = $version
            informationalVersion = $artifact.VersionInfo.ProductVersion
            host = 'GstarCAD 2026 26.2.0.1226 x64'
            sdk = (& $Dotnet --version)
            binary = $artifact.Name
            sha256 = $hash
            fixture = 'sandbox/rack-demo.dwg'
            fixtureSha256 = Get-SandboxDigest (Join-Path $ProjectRoot 'sandbox\rack-demo.dwg')
            offlineReport = "reports/runs/offline-$stamp.txt"
            protocol = 2
            labOnly = $LabIO.IsPresent
            controlledWrite = $Controlled.IsPresent
            singleFile = $Controlled.IsPresent
            embeddedClient = if ($Controlled) { 'Windows .NET Framework x64 CLI, Python SDK, Python CLI, MCP stdio' } else { $null }
            autoSave = $false
            scope = if ($LabIO) { 'Isolated Lab only. Never load in a normal CAD session.' }
                    elseif ($Controlled) { 'Controlled, verified active DWG, no autosave. See capabilities.approvalMethods for all single-use approvals, including file outputs.' }
                    else { 'Read-only. Write tests require a separate process-bound project fixture.' }
        } | ConvertTo-Json | Set-Content -LiteralPath $manifest -Encoding utf8NoBOM
    }
    & "$PSScriptRoot\Check-Package.ps1" -Package $package
}
finally { Pop-Location }
