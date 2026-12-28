#Requires -Version 5.1
# One disposable standards drawing. Windows PowerShell 5.1 and Windows .NET only.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$TrialFile, [switch]$ReadOnly)
$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
$trial = Get-Content -LiteralPath $TrialFile -Raw -Encoding UTF8 | ConvertFrom-Json
$dwg = $trial.dwg
$parent = (Get-Item -LiteralPath $TrialFile).Directory
if ($parent.Parent.FullName -ne (Join-Path $root 'artifacts\validation') -or
    $dwg -ne [IO.Path]::GetFullPath($dwg) -or !(Test-Path -LiteralPath $dwg -PathType Leaf) -or
    !$dwg.StartsWith($parent.FullName+'\',[StringComparison]::OrdinalIgnoreCase) -or
    $trial.sha -ne '7D2AF619B20BC6D750AA6D8F4C5230D14818594B0DBB15FA799E526DD3B19C4D') { throw 'Not the sample' }
$testPid = $trial.pid
$proc = Get-Process -Id $testPid
if ($proc.StartTime.ToUniversalTime().Ticks.ToString() -ne $trial.start -or $proc.ProcessName -ne 'gcad') { throw 'Wrong host' }
$logs = @(Get-ChildItem -Path "$($trial.cache)\*\logs\$testPid-*.jsonl")
if ($logs.Count -ne 1) { throw 'No unique plugin session' }
$init = (Get-Content -LiteralPath $logs[0].FullName -Encoding UTF8 -First 1 | ConvertFrom-Json).detail
$cli = Join-Path $init.clientDirectory 'gcadai.exe'
$env:Path = "$env:SystemRoot\System32;$env:SystemRoot;$PSHOME"
$env:PYTHONHOME = ''
$env:PYTHONPATH = ''
[Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
$OutputEncoding = [Console]::OutputEncoding
$report = Join-Path $root ('reports\runs\portable-' + $testPid + '-' + [guid]::NewGuid().ToString('N') + '.jsonl')
$bind = @('--pid', $testPid, '--session', $init.sessionId)
$exact = $bind + @('--path',$dwg)
function Write-TrialStage($Name,$Data) {
    $line = [ordered]@{stage=$Name; data=$Data} | ConvertTo-Json -Depth 30 -Compress
    [IO.File]::AppendAllText($report, $line+[Environment]::NewLine, [Text.UTF8Encoding]::new($false))
}
function Get-DrawingDigest {
    $stream=[IO.File]::Open($dwg,'Open','Read','ReadWrite, Delete')
    try { (Get-FileHash -InputStream $stream -Algorithm SHA256).Hash }
    finally { $stream.Dispose() }
}
function Write-TrialInput($Value) {
    $p=Join-Path $parent.FullName ([guid]::NewGuid().ToString('N')+'.json')
    $Value|ConvertTo-Json -Depth 24 -Compress|Out-File -FilePath $p -Encoding utf8 -NoClobber
    return $p
}
function Invoke-PortableTrial($Action,$Options,$Expected='OK') {
    $env:GCADAI_TEST_CLI=$cli
    $env:GCADAI_TEST_ARGUMENTS=ConvertTo-Json -InputObject (@($Action)+@($Options)) -Compress
    $shell=Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
    $raw = & $shell -NoProfile -NonInteractive -Command '[Console]::OutputEncoding=[Text.UTF8Encoding]::new($false); if(Get-Command python,python3,py -ErrorAction SilentlyContinue){throw "Python on path"}; $values=@(ConvertFrom-Json -InputObject $env:GCADAI_TEST_ARGUMENTS); & $env:GCADAI_TEST_CLI @values'
    if(!$raw){throw "Client returned no data for $Action"}
    $r = $raw | ConvertFrom-Json
    Write-TrialStage $Action $r
    if ($r.code -ne $Expected -or ($r.ok -ne ($Expected -eq 'OK')) -or $r.saved) { throw "$Action result: $raw" }
    return $r
}
function Read-TrialEntities {
    $r=Invoke-PortableTrial read ($exact+@('--method','query_entities'))
    if($null -ne $r.data.result.next_offset){throw 'Unexpected pagination'}
    return $r.data.result.entities
}
function Invoke-CheckedBatch($Method,$Business,$Count) {
    $before = @(Read-TrialEntities)
    $p = Write-TrialInput $Business
    $v = Invoke-PortableTrial validate ($exact+@('--method',$Method,'--input',$p))
    if(!$v.data.preview.dry_run -or $v.data.preview.affected_count -ne $Count -or !$v.commitRequestId){throw 'Plan scope'}
    $check = @(Read-TrialEntities)
    if (($check.etag -join ',') -ne ($before.etag -join ',')) {throw 'Plan changed drawing'}
    $a = Invoke-PortableTrial apply ($exact+@('--plan',$v.data.validationId))
    if($a.requestId -ne $v.commitRequestId -or !$a.committed -or !$a.data.verified -or $a.data.receipt.affected_count -ne $Count){throw 'Commit not proved'}
    return $a
}
$report
if (Get-Command python,python3,py -ErrorAction SilentlyContinue) {throw 'Python still on PATH'}
if ((Get-DrawingDigest) -ne $trial.sha -or (Get-FileHash -LiteralPath $trial.plugin).Hash -ne $trial.dllSha -or
    @(Get-ChildItem -LiteralPath $trial.install -Force).Count -ne 1) {throw 'Files changed'}
Write-TrialStage 'environment' @{ps=$PSVersionTable.PSVersion.ToString();path=$env:Path;initial=$trial;pythonOnPath=$false}
$null=Invoke-PortableTrial discover @()
$cap=Invoke-PortableTrial capabilities $bind
if(!$cap.data.controlledWrite -or $cap.data.autoSave -or $cap.data.sandboxOnly -or $cap.data.testPaths.Count -ne 0 -or
   $cap.data.actions -contains 'export_copy' -or $cap.data.methods -contains 'erase_markers' -or
   $cap.data.methods -contains 'update_shared_definition'){throw 'Unsafe client mode'}
$current=Invoke-PortableTrial current $exact
if(!$current.verified -or $current.data.activeDatabasePath -ne $dwg -or $current.data.active.unit -ne 'mm' -or
    !$current.data.active.writeEnabled -or $current.data.active.dbmod -ne 0 -or $current.data.active.documentCount -ne 1){throw 'Need pristine sample'}
$initial = @(Read-TrialEntities)
if ($initial.Count -ne 7 -or $initial[0].handle -ne '2A8' -or $initial[0].end[1] -ne 500) {throw 'Wrong baseline'}
$null=Invoke-PortableTrial current ($bind+@('--path',($dwg+'.invalid'))) 'WRONG_DOCUMENT'
if ($cap.data.approvalMethods) {
    foreach ($method in @('erase_entities','save','save_as','update_shared_definition')) {
        if ($method -notin $cap.data.approvalMethods -or $method -in $cap.data.methods) {throw 'Approval list'}
    }
}
foreach($method in @('erase_markers')) {
    $null=Invoke-PortableTrial validate ($exact+@('--method',$method)) 'SCOPE_DENIED'
}
$null=Invoke-PortableTrial export_copy @() 'UNSUPPORTED'
if ($ReadOnly) {Write-TrialStage 'pass-read' @{count=7};'PASS read-only';exit 0}
$locked=@{updates=@(@{handle=$initial[1].handle;etag=$initial[1].etag;set=@{color_index=3}})}
$null=Invoke-PortableTrial validate ($exact+@('--method','update_entities_batch','--input',(Write-TrialInput $locked))) 'PROTECTED_LAYER'
$job = @{entities=@(
  @{type='Line';layer='0';start=@(7000,0,0);end=@(7000,2000,0)},
  @{type='Line';layer='0';start=@(12000,0,0);end=@(12000,3000,0)},
  @{type='Line';layer='0';start=@(7000,2000,0);end=@(12000,3000,0)},
  @{type='AlignedDimension';layer='0';start=@(7000,0,0);end=@(12000,0,0);dim_line_point=@(9500,-500,0);dim_style='ISO-25';dim_scale=50}
)}
$created=Invoke-CheckedBatch create_entities_batch $job 4
$before=@(Read-TrialEntities)
if ($before.Count -ne 11 -or $before[-1].measurement -ne 5000 -or ($before[0..6].etag -join ',') -ne ($initial.etag -join ',')){throw 'Drawing check'}
$edit=@{updates=@(
  @{handle=$before[0].handle;etag=$before[0].etag;set=@{end=@(2000,750,0);color_index=3}},
  @{handle=$before[8].handle;etag=$before[8].etag;set=@{end=@(12000,3600,0)}},
  @{handle=$before[9].handle;etag=$before[9].etag;set=@{end=@(12000,3600,0)}}
)}
$edited=Invoke-CheckedBatch update_entities_batch $edit 3
$after=@(Read-TrialEntities)
if($after.Count -ne 11 -or $after[0].end[1] -ne 750 -or $after[0].color_index -ne 3 -or
   $after[8].end[1] -ne 3600 -or $after[9].end[1] -ne 3600){throw 'Edit check'}
foreach($i in @(1,2,3,4,5,6,7,10)){if ($before[$i].etag -ne $after[$i].etag) {throw 'Non-target changed'}}
$undo = Invoke-PortableTrial undo ($exact+@('--source',$edited.requestId))
if(!$undo.data.verified -or !$undo.data.undone -or $undo.data.referenceId -ne $edited.requestId){throw 'Undo check'}
$restored=@(Read-TrialEntities)
if(($restored.etag -join ',') -ne ($before.etag -join ',')){throw 'Restore check'}
$null=Invoke-PortableTrial undo ($exact+@('--source',$edited.requestId)) 'STALE_UNDO'
$window=Write-TrialInput @{window=@(6200,-1200,12800,3600)}
$image=Invoke-PortableTrial preview ($exact+@('--input',$window))
if(!(Test-Path -LiteralPath $image.data.path) -or (Get-DrawingDigest) -ne $trial.sha){throw 'PNG or disk mismatch'}
$end=Invoke-PortableTrial current $exact
if ($end.data.pendingWriteId -or $end.data.blocked -or $end.data.active.dbmod -ne 1) {throw 'Host state'}
Write-TrialStage 'pass' @{created=$created.requestId;edited=$edited.requestId;restored=$restored;final=$end.data;image=$image.data.path}
"PASS native client; $($image.data.path)"
