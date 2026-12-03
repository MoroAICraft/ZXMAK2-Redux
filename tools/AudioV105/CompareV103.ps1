$ErrorActionPreference='Stop'
$project='L:\MoroAICraft\ZXMAK2-Redux';$task="$project\tmp\audio-v105-20261126"
Get-Content L:/MoroAICraft/_docs/WORK_RULES.md | Out-Null
$ws=Get-Content L:/MoroAICraft/_docs/workspace.json -Raw | ConvertFrom-Json
Get-Content "$project\AGENTS.md" | Out-Null
Get-Content "$project\STATUS.md" -TotalCount 55 | Out-Null
if($ws.projects.'ZXMAK2-Redux'.active -ne $project){throw 'Workspace moved'}
& C:/Users/Moro/.local/bin/python3.12.exe L:/MoroAICraft/_tools/workspace_guard.py check ZXMAK2-Redux
if($LASTEXITCODE -ne 0){throw 'Guard failed'}
$donor='K:\MoroAICraft-Releases\ZXMAK2-Redux\Builds\v103-Audio-Performance-Test-20261124\ZXMAK2-Redux-v103-Audio-Performance-Test-Clean.zip'
if((Get-FileHash -LiteralPath $donor).Hash -ne '8BA5F1ABFBE2C2A70A2B5CF78D2A72A8066EFC9D9BB3F00E42E490A8664D7327'){throw 'Donor differs'}
$root="$task\v103\release"
if(Test-Path -LiteralPath $root){throw 'Preserve prior runtime'}
Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip=[IO.Compression.ZipFile]::OpenRead($donor)
try{
 foreach($e in $zip.Entries){
  $prefix='ZXMAK2-Redux-v103-Audio-Performance-Test/'
  if(-not $e.FullName.StartsWith($prefix,[StringComparison]::Ordinal)){throw 'Unexpected ZIP root'}
  $rel=$e.FullName.Substring($prefix.Length)
  if(-not $rel -or $e.FullName.EndsWith('/')){continue}
  $target=[IO.Path]::GetFullPath((Join-Path $root $rel))
  if(-not $target.StartsWith($root+'\',[StringComparison]::OrdinalIgnoreCase)){throw 'ZIP escape'}
  New-Item -ItemType Directory -Path (Split-Path -Parent $target) -Force | Out-Null
  [IO.Compression.ZipFileExtensions]::ExtractToFile($e,$target,$false)
 }
}finally{$zip.Dispose()}
foreach($scenario in 'mod','midi','opl3'){
 & "$PSScriptRoot\RunAlternating.ps1" -Name final-v103 -Baseline v103 -Pairs 3 -Frames 2000 -Scenario $scenario *> "$task\evidence\final-v103-$scenario.txt"
 if(-not $?){throw "Performance failed: $scenario"}
 Get-Content "$task\evidence\final-v103-$scenario.txt" -Tail 13
}
