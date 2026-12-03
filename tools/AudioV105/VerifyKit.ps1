param([string]$KitName='kit',[string]$CheckName='archive-rebuild-final')
$ErrorActionPreference='Stop'
$project='L:\MoroAICraft\ZXMAK2-Redux';$task="$project\tmp\audio-v105-20261126"
Get-Content L:/MoroAICraft/_docs/WORK_RULES.md | Out-Null
$ws=Get-Content L:/MoroAICraft/_docs/workspace.json -Raw | ConvertFrom-Json
Get-Content "$project\AGENTS.md" | Out-Null
Get-Content "$project\STATUS.md" -TotalCount 65 | Out-Null
if($ws.projects.'ZXMAK2-Redux'.active -ne $project){throw 'Workspace moved'}
& C:/Users/Moro/.local/bin/python3.12.exe L:/MoroAICraft/_tools/workspace_guard.py check ZXMAK2-Redux
if($LASTEXITCODE -ne 0){throw 'Guard failed'}
if($KitName -notmatch '^kit(-[a-zA-Z0-9]+)?$' -or $CheckName -notmatch '^archive-rebuild-[a-zA-Z0-9-]+$'){throw 'Invalid staging name'}
$kit="$task\$KitName";$check="$task\$CheckName"
if(Test-Path -LiteralPath $check){throw 'Preserve rebuild evidence'}
Add-Type -AssemblyName System.IO.Compression.FileSystem
function ExpandSafe($archive,$root){
 $zip=[IO.Compression.ZipFile]::OpenRead($archive)
 try{
  foreach($e in $zip.Entries){
   $dest=[IO.Path]::GetFullPath((Join-Path $root $e.FullName))
   if(-not $dest.StartsWith($root+'\',[StringComparison]::OrdinalIgnoreCase)){throw 'ZIP escape'}
  }
 }finally{$zip.Dispose()}
 [IO.Compression.ZipFile]::ExtractToDirectory($archive,$root)
}
ExpandSafe "$kit\Sources\ZXMAK2-Redux-v105-Test-Source.zip" "$check\source"
ExpandSafe "$kit\ZXMAK2-Redux-v105-Audio-Headroom-Test-Clean.zip" "$check\clean"
$source="$check\source";$runtime="$check\clean\ZXMAK2-Redux-v105-Audio-Headroom-Test"
foreach($kind in 'source','runtime'){
 $root=if($kind -eq 'source'){$source}else{$runtime}
 $rows=@(Import-Csv "$kit\Verification\$kind-files.csv")
 if(@(Get-ChildItem -LiteralPath $root -Recurse -File).Count -ne $rows.Count){throw 'Archive file count differs'}
 foreach($row in $rows){if((Get-FileHash -LiteralPath (Join-Path $root $row.File)).Hash -ne $row.SHA256){throw "Archived bytes differ: $($row.File)"}}
 Write-Output "PASS $kind archive exact bytes: $($rows.Count) files"
}
& "$source\tools\Build.ps1" -Output "$check\build" *> "$check\build.txt"
if(-not $?){throw 'Independent build failed'}
foreach($f in Get-ChildItem -LiteralPath "$check\build" -Filter '*.dll'){
 $target="$runtime\Lib\Managed\$($f.Name)"
 if(Test-Path -LiteralPath $target){Copy-Item -LiteralPath $f.FullName -Destination $target}
}
Copy-Item -LiteralPath "$check\build\ZXMAK2.exe" -Destination "$runtime\ZXMAK2.exe"
Copy-Item -LiteralPath "$check\build\Test.exe" -Destination "$runtime\Test.exe"
& "$source\tools\AudioV101\CheckRuntimeArchitecture.ps1" -Runtime $runtime *> "$check\architecture.txt"
if(-not $?){throw 'Rebuilt architecture failed'}
$foreign="$check\foreign-cwd"
New-Item -ItemType Directory -Path $foreign | Out-Null
Push-Location $foreign
try{
 foreach($mode in '/master-volume','/hostfoldersd','/evo-display'){
  & "$runtime\Test.exe" $mode *> "$check\portable-$($mode.Substring(1)).txt"
  if($LASTEXITCODE -ne 0){throw "Foreign-CWD test failed: $mode"}
 }
 if(@(Get-ChildItem -LiteralPath $foreign -Force).Count -ne 0){throw 'Foreign CWD polluted'}
}finally{Pop-Location}
$csc='C:\Windows\Microsoft.NET\Framework\v4.0.30319\csc.exe'
foreach($name in 'ArbiterCompositionProbe','RomIdentityProbe','ClockScaleProbe'){
 & $csc /nologo /platform:x86 /optimize+ "/out:$check\$name.exe" "$source\tools\AudioV105\$name.cs"
 if($LASTEXITCODE -ne 0){throw 'Compile exact probe failed'}
 & "$check\$name.exe" "$runtime\Lib\Managed" *> "$check\$name.txt"
 if($LASTEXITCODE -ne 0){throw 'Rebuilt exact probe failed'}
}
& $csc /nologo /platform:x86 /optimize+ "/out:$check\Memory.exe" "$source\tools\AudioV100\MemoryTimingDifferentialProbe.cs"
if($LASTEXITCODE -ne 0){throw 'Compile memory failed'}
& "$check\Memory.exe" "$runtime\Lib\Managed" all *> "$check\memory.txt"
if($LASTEXITCODE -ne 0 -or (Get-FileHash "$check\memory.txt").Hash -ne (Get-FileHash "$task\evidence\validation-final\memory-baseline.txt").Hash){throw 'Rebuilt memory differs'}
& "$source\tools\AudioV102\RunRegressions.ps1" -Runtime $runtime -WorkDirectory "$check\probes\cards" -Execute -ExpectedOmniHash F2C3D9FB3FB76D29BD83E4B973212E0EF9FBFA94BB091171159AD3ECE5B679FE -MoonServiceBinary "$project\tmp\audio-v102-20261123\probes\moonservice-fixture\MoonService.bin" *> "$check\cards.txt"
if(-not $?){throw 'Rebuilt cards failed'}
& "$source\tools\AudioV100\Diagnostics\RunDiagnostics.ps1" -Runtime $runtime -Source $source -Output "$check\probes\report-probe" *> "$check\diagnostics.txt"
if(-not $?){throw 'Rebuilt diagnostics failed'}
$proof="$kit\Verification\IndependentRebuild"
New-Item -ItemType Directory -Path $proof | Out-Null
Get-ChildItem -LiteralPath $check -File -Filter '*.txt'|Copy-Item -Destination $proof
@('PASS source/runtime ZIP exact SHA manifests and independent Release build.',
 'PASS x86/native architecture, foreign-CWD volume/hostfolder/display (CWD empty), composed arbiter, ROM membership,204000clock,17426874memory,19card suites,diagnostic suite.',
 'This does not imply remote-PC, Windows7 or listening acceptance.')|Set-Content -LiteralPath "$proof\REBUILD_VERIFIED.txt" -Encoding UTF8
Write-Output 'PASS independent exact source archive build and regression gates; ready for explicit local registration.'
