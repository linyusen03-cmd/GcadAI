#Requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidatePattern('^m3[A-Za-z0-9_-]{1,62}$')][string]$Run,
    [Parameter(Mandatory)][int]$CadPid
)
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot\..\..\scripts\Environment.ps1"
$root = $ProjectRoot
$base = Join-Path $root "sandbox\m2\$Run"
$lab = Join-Path $base 'lab'
$a = Join-Path $base 'A\同名测试.dwg'
$g = Join-Path $base 'G\同名测试.dwg'
$grant = Join-Path $lab 'dim-more.local'
foreach ($item in @($root,$base,$lab,(Join-Path $base 'A'),(Join-Path $base 'G'))) {
    for ($p = [IO.DirectoryInfo]::new($item); $null -ne $p; $p = $p.Parent) {
        if (-not $p.Exists -or $p.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) {
            throw 'Invalid Lab directory'
        }
    }
}
$proc = Get-Process -Id $CadPid
$start = $proc.StartTime.ToUniversalTime().Ticks
$auth = Get-Content -Raw -Encoding UTF8 -LiteralPath (Join-Path $lab 'export.local')
$ready = Get-Content -Raw -Encoding UTF8 -LiteralPath (Join-Path $lab 'ready.json') | ConvertFrom-Json
if ($proc.Path -ne (Join-Path $HostRoot 'gcad.exe') -or $proc.SessionId -ne (Get-Process -Id $PID).SessionId -or
    $ready.pid -ne $CadPid -or $ready.startTicks -ne $start -or $auth -cne ("${CadPid}:${start}:G") -or
    -not [IO.File]::Exists($a) -or [IO.Path]::Exists($g) -or [IO.Path]::Exists("$g.sha256")) {
    throw 'Need the exact pre-authorized A and an unused G path'
}
$bytes = [Text.Encoding]::ASCII.GetBytes("${CadPid}:${start}:D05")
$file = [IO.File]::Open($grant, 'CreateNew', 'Write', 'None')
try { $file.Write($bytes) }
finally { $file.Dispose() }
