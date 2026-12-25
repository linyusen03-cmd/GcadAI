# Dot-source from project scripts. Use a process-local SDK and keep all working files here.
$ErrorActionPreference = 'Stop'
$ProjectRoot = Split-Path -Parent $PSScriptRoot
$Work = Join-Path $ProjectRoot 'artifacts'
$env:DOTNET_CLI_HOME = Join-Path $Work 'cli'
$env:NUGET_PACKAGES = Join-Path $Work 'packages'
$env:NUGET_HTTP_CACHE_PATH = Join-Path $Work 'nuget-http'
$env:NUGET_PLUGINS_CACHE_PATH = Join-Path $Work 'nuget-plugins'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'
$env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = '0'
$env:DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
$env:DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE = '1'
$env:MSBUILDDISABLENODEREUSE = '1'
$env:TEMP = Join-Path $Work 'tmp'
$env:TMP = $env:TEMP
$env:PYTHONUTF8 = '1'
$env:PYTHONDONTWRITEBYTECODE = '1'
foreach ($folder in @($env:TEMP, $env:DOTNET_CLI_HOME, $env:NUGET_PACKAGES)) {
    [void][IO.Directory]::CreateDirectory($folder)
}
$local = Join-Path $ProjectRoot 'config\dotnet.local'
$Dotnet = if ($env:GCADAI_DOTNET) { $env:GCADAI_DOTNET }
          elseif (Test-Path -LiteralPath $local) { (Get-Content -LiteralPath $local -Raw -Encoding utf8).Trim() }
          else { (Get-Command dotnet.exe -CommandType Application).Source }
if (-not (Test-Path -LiteralPath $Dotnet -PathType Leaf)) { throw "找不到 .NET SDK 入口 $Dotnet" }
$env:DOTNET_ROOT = Split-Path -Parent $Dotnet
$Python = if ($env:GCADAI_PYTHON) { $env:GCADAI_PYTHON }
          elseif (Test-Path -LiteralPath 'D:\Python\python.exe') { 'D:\Python\python.exe' }
          else { (Get-Command python.exe -CommandType Application).Source }
$HostRoot = if ($env:GCADHOME) { $env:GCADHOME } else { 'C:\浩辰CAD\浩辰CAD 2026' }
function Invoke-ProjectDotnet {
    & $Dotnet @args
    if ($LASTEXITCODE -ne 0) { throw "dotnet 执行失败，退出码 $LASTEXITCODE" }
}

function Get-SandboxDigest([string] $Path) {
    # Match the plugin's read-only sharing mode while the test drawing is open.
    $sharing = [IO.FileShare]::ReadWrite -bor [IO.FileShare]::Delete
    $file = [IO.File]::Open($Path, [IO.FileMode]::Open, [IO.FileAccess]::Read, $sharing)
    try { return (Get-FileHash -InputStream $file -Algorithm SHA256).Hash }
    finally { $file.Dispose() }
}
