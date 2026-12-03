$ErrorActionPreference='Stop'
$project='L:\MoroAICraft\ZXMAK2-Redux'
$task=Join-Path $project 'tmp\audio-v104-20261126'
$parent='K:\MoroAICraft-Releases\ZXMAK2-Redux\Builds\v103-Audio-Performance-Test-20261124'
Get-Content L:/MoroAICraft/_docs/WORK_RULES.md | Out-Null
$ws=Get-Content L:/MoroAICraft/_docs/workspace.json -Raw | ConvertFrom-Json
if($ws.projects.'ZXMAK2-Redux'.active -ne $project){throw 'Active workspace changed'}
Get-Content "$project\AGENTS.md" | Out-Null
Get-Content "$project\STATUS.md" -TotalCount 90 | Out-Null
& C:/Users/Moro/.local/bin/python3.12.exe L:/MoroAICraft/_tools/workspace_guard.py check ZXMAK2-Redux
if($LASTEXITCODE -ne 0){throw 'Guard failed'}
if(Test-Path -LiteralPath $task){throw 'Task exists; preserve prior work'}
$source=Join-Path $parent 'Sources\ZXMAK2-Redux-v103-Test-Source.zip'
$clean=Join-Path $parent 'ZXMAK2-Redux-v103-Audio-Performance-Test-Clean.zip'
if((Get-FileHash -LiteralPath $source).Hash -ne '0E935CA5FDACB7B39E7E9DA1791D682BA2B04D4CA034C7B393547AF16DA51FB7'){throw 'Source hash mismatch'}
if((Get-FileHash -LiteralPath $clean).Hash -ne '8BA5F1ABFBE2C2A70A2B5CF78D2A72A8066EFC9D9BB3F00E42E490A8664D7327'){throw 'Runtime hash mismatch'}
Add-Type -AssemblyName System.IO.Compression.FileSystem
New-Item -ItemType Directory -Path $task | Out-Null
[IO.Compression.ZipFile]::ExtractToDirectory($source,"$task\source")
foreach($variant in 'baseline','candidate'){
 $runtime="$task\$variant\release"
 [IO.Compression.ZipFile]::ExtractToDirectory($clean,$runtime)
 $nested=Join-Path $runtime 'ZXMAK2-Redux-v103-Audio-Performance-Test'
 if(!(Test-Path -LiteralPath "$nested\ZXMAK2.exe")){throw 'Unexpected clean layout'}
 foreach($item in Get-ChildItem -LiteralPath $nested -Force){
  $target=[IO.Path]::GetFullPath((Join-Path $runtime $item.Name))
  if(!$item.FullName.StartsWith($task+'\',[StringComparison]::OrdinalIgnoreCase) -or !$target.StartsWith($task+'\',[StringComparison]::OrdinalIgnoreCase)){throw 'Target escapes private task'}
  if(Test-Path -LiteralPath $target){throw 'Collision'}
  Move-Item -LiteralPath $item.FullName -Destination $target
 }
}
New-Item -ItemType Directory -Path "$task\evidence","$task\probes","$task\fixtures" | Out-Null
$music='L:\Work_two\ZX\ZX_IMG\flash_test_redux\TESTING_PLAYER'
$inputs=@(
 @{Scenario='mod';Path="$music\MOD\ALL_THAT.MOD";Name='zzztrack.mod'},
 @{Scenario='midi';Path="$music\MIDI_UNO\10.MID";Name='zzztrack.mid'},
 @{Scenario='opl3';Path="$music\OPL3\Agargara\Frozen Cottage.vgz";Name='zzztrack.vgz'},
 @{Scenario='fxm';Path="$project\tmp\audio-v103-20261124\nedo-fixture\zzztrack.fxm";Name='zzztrack.fxm'}
)
$provenance=@()
foreach($input in $inputs){
 $fixture=Join-Path "$task\fixtures" $input.Scenario
 New-Item -ItemType Directory -Path $fixture | Out-Null
 foreach($item in Get-ChildItem -LiteralPath "$project\tmp\audio-v103-20261124\nedo-fixture" -Force){
  if($item.Name -ne 'zzztrack.fxm'){Copy-Item -LiteralPath $item.FullName -Destination $fixture -Recurse}
 }
 Copy-Item -LiteralPath $input.Path -Destination (Join-Path $fixture $input.Name)
 $timestamp=[datetime]::new(2026,11,13,12,0,0)
 foreach($item in @(Get-ChildItem -LiteralPath $fixture -Recurse -Force)+(Get-Item -LiteralPath $fixture)){
  $item.CreationTime=$timestamp;$item.LastWriteTime=$timestamp
 }
 $provenance += [pscustomobject]@{Scenario=$input.Scenario;Original=$input.Path;Copy=(Join-Path $fixture $input.Name);Sha256=(Get-FileHash -LiteralPath $input.Path).Hash}
}
$provenance | ConvertTo-Json | Set-Content -LiteralPath "$task\evidence\fixture-inputs.json" -Encoding UTF8
Get-ChildItem -LiteralPath "$task\fixtures" -Recurse -File | ForEach-Object {
 [pscustomobject]@{File=$_.FullName.Substring($task.Length+1);Size=$_.Length;Sha256=(Get-FileHash -LiteralPath $_.FullName).Hash}
} | Export-Csv -LiteralPath "$task\evidence\fixture-manifest.csv" -NoTypeInformation -Encoding UTF8
Write-Output "Prepared exact v103 source/runtime and private real-media fixtures: $task"
