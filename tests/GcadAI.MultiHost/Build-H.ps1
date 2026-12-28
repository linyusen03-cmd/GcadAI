#Requires -Version 7.0
# Offline compile against the same .NET Framework assemblies as the embedded client.
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot\..\..\scripts\Environment.ps1"
$root = $ProjectRoot
Push-Location -LiteralPath $root
try { $pin = (& $Dotnet --version).Trim() } finally { Pop-Location }
if ($pin -notmatch '^8\.0\.4\d\d$') { throw 'Expected project .NET 8.0.4xx SDK' }
$compiler = Join-Path $env:DOTNET_ROOT "sdk\$pin\Roslyn\bincore\csc.dll"
$clr = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$references = foreach ($ref in 'mscorlib','System','System.Core','System.Web.Extensions') {
    "/reference:$clr\$ref.dll"
}
$dest = Join-Path $Work 'tests\h'
[void][IO.Directory]::CreateDirectory($dest)
$output = Join-Path $dest 'HTrial.exe'
& $Dotnet $compiler /nologo /noconfig /nostdlib+ /target:exe /platform:x64 /langversion:12 /warnaserror+ /deterministic+ /optimize+ @references "/out:$output" (Join-Path $PSScriptRoot 'HTrial.cs') (Join-Path $root 'src\GcadAI.PortableClient\PipeClient.cs')
if ($LASTEXITCODE -ne 0) { throw 'HTrial compile failed.' }
Get-FileHash -LiteralPath $output -Algorithm SHA256
