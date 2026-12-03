param([string]$Name='final')
$ErrorActionPreference='Stop'
if($Name -notmatch '^[a-zA-Z0-9_-]+$'){throw 'Unsafe verification name'}
$project='L:\MoroAICraft\ZXMAK2-Redux'
$task=Join-Path $project 'tmp\audio-v103-20261124'
$kit=Join-Path $task 'kit'
$check=Join-Path $task "archive-rebuild-$Name"
Get-Content L:/MoroAICraft/_docs/WORK_RULES.md | Out-Null
$ws=Get-Content L:/MoroAICraft/_docs/workspace.json -Raw | ConvertFrom-Json
if($ws.projects.'ZXMAK2-Redux'.active -ne $project){throw 'Workspace changed'}
Get-Content "$project\STATUS.md" -TotalCount 30 | Out-Null
& C:/Users/Moro/.local/bin/python3.12.exe L:/MoroAICraft/_tools/workspace_guard.py check ZXMAK2-Redux
if($LASTEXITCODE -ne 0){throw 'Guard failed'}
if(Test-Path $check){throw 'Preserve independent rebuild evidence'}
New-Item -ItemType Directory $check | Out-Null
Add-Type -AssemblyName System.IO.Compression.FileSystem
function Expand-Safe([string]$archive,[string]$destination){
 New-Item -ItemType Directory $destination | Out-Null
 $zip=[IO.Compression.ZipFile]::OpenRead($archive)
 try{
  foreach($entry in $zip.Entries){
   if($entry.FullName.EndsWith('/')){continue}
   $path=[IO.Path]::GetFullPath((Join-Path $destination $entry.FullName))
   if(!$path.StartsWith($destination+'\',[StringComparison]::OrdinalIgnoreCase)){throw 'Unsafe archive path'}
   New-Item -ItemType Directory (Split-Path -Parent $path) -Force | Out-Null
   [IO.Compression.ZipFileExtensions]::ExtractToFile($entry,$path,$false)
  }
 }finally{$zip.Dispose()}
}
$source="$check\source"
Expand-Safe "$kit\Sources\ZXMAK2-Redux-v103-Test-Source.zip" $source
$count=0
foreach($f in Get-ChildItem $source -Recurse -File){
 $rel=$f.FullName.Substring($source.Length+1)
 if((Get-FileHash $f.FullName).Hash -ne (Get-FileHash (Join-Path "$task\source" $rel)).Hash){throw "Snapshot differs: $rel"}
 $count++
}
Write-Output "PASS all $count archived source files equal authoritative candidate snapshot"
& "$source\tools\Build.ps1" -Output "$check\build" *> "$check\build.txt"
if(-not $?){throw 'Independent source rebuild failed'}
Expand-Safe "$kit\ZXMAK2-Redux-v103-Audio-Performance-Test-Clean.zip" "$check\clean"
$runtime="$check\clean\ZXMAK2-Redux-v103-Audio-Performance-Test"
foreach($file in 'ZXMAK2.Hardware.dll','ZXMAK2.Engine.dll','ZXMAK2.Host.dll','ZXMAK2.Host.WinForms.dll'){
 Copy-Item "$check\build\$file" "$runtime\Lib\Managed\$file"
}
Copy-Item "$check\build\ZXMAK2.exe" "$runtime\ZXMAK2.exe"
& "$project\tools\AudioV101\CheckRuntimeArchitecture.ps1" -Runtime $runtime *> "$check\architecture.txt"
if(-not $?){throw 'Rebuilt architecture failed'}
& "$task\probes\validation-final\Arbiter.exe" "$runtime\Lib\Managed" *> "$check\arbiter.txt"
if($LASTEXITCODE -ne 0){throw 'Rebuilt arbiter failed'}
& "$task\probes\validation-final\Memory.exe" "$runtime\Lib\Managed" all *> "$check\memory.txt"
if($LASTEXITCODE -ne 0){throw 'Rebuilt memory failed'}
if((Get-FileHash "$check\memory.txt").Hash -ne (Get-FileHash "$task\probes\validation-final\memory-baseline.txt").Hash){throw 'Rebuilt memory differs'}
& "$source\tools\AudioV102\RunRegressions.ps1" -Runtime $runtime -WorkDirectory "$check\probes\cards" -Execute -ExpectedOmniHash F2C3D9FB3FB76D29BD83E4B973212E0EF9FBFA94BB091171159AD3ECE5B679FE -MoonServiceBinary "$project\tmp\audio-v102-20261123\probes\moonservice-fixture\MoonService.bin" *> "$check\cards.txt"
if(-not $?){throw 'Rebuilt sound cards failed'}
& "$source\tools\AudioV100\Diagnostics\RunDiagnostics.ps1" -Runtime $runtime -Source $source -Output "$check\report-probe" *> "$check\diagnostics.txt"
if(-not $?){throw 'Rebuilt diagnostics failed'}
Write-Output 'PASS independent source rebuild, x86 architecture, exact memory/arbiter, 19 card suites and diagnostic reports. Byte-identical compiled DLLs are not claimed.'
