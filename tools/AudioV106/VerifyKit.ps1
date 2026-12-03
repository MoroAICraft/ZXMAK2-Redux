param([string]$KitName='kit-r1',[string]$CheckName='archive-rebuild-r1')
$ErrorActionPreference='Stop'
$project='L:\MoroAICraft\ZXMAK2-Redux';$task="$project\tmp\audio-v106-20261202"
Get-Content L:/MoroAICraft/_docs/WORK_RULES.md|Out-Null
Get-Content L:/MoroAICraft/_docs/workspace.json|Out-Null
Get-Content "$project\STATUS.md" -TotalCount 80|Out-Null
& C:/Users/Moro/.local/bin/python3.12.exe L:/MoroAICraft/_tools/workspace_guard.py check ZXMAK2-Redux
if($LASTEXITCODE -ne 0){throw 'Guard failed'}
if($KitName -notmatch '^kit-r[0-9]+$' -or $CheckName -notmatch '^archive-rebuild-[a-zA-Z0-9-]+$'){throw 'Invalid names'}
$kit="$task\$KitName";$check="$task\$CheckName";$label='ZXMAK2-Redux-v106-Exact-Audio-Test'
if(Test-Path $check){throw 'Preserve old rebuild'}
Add-Type -AssemblyName System.IO.Compression.FileSystem
function ExpandSafe($archive,$root){
 $z=[IO.Compression.ZipFile]::OpenRead($archive)
 try{foreach($e in $z.Entries){$path=[IO.Path]::GetFullPath((Join-Path $root $e.FullName));if(-not $path.StartsWith($root+'\',[StringComparison]::OrdinalIgnoreCase)){throw 'ZIP escape'}}}finally{$z.Dispose()}
 [IO.Compression.ZipFile]::ExtractToDirectory($archive,$root)
}
ExpandSafe "$kit\Sources\ZXMAK2-Redux-v106-Test-Source.zip" "$check\source"
ExpandSafe "$kit\$label-Clean.zip" "$check\clean"
$source="$check\source";$runtime="$check\clean\$label"
foreach($kind in 'source','runtime'){
 $root=if($kind -eq 'source'){$source}else{$runtime}
 $rows=@(Import-Csv "$kit\Verification\$kind-files.csv")
 if(@(Get-ChildItem $root -Recurse -File).Count -ne $rows.Count){throw 'Count differs'}
 foreach($r in $rows){if((Get-FileHash (Join-Path $root $r.File)).Hash -ne $r.SHA256){throw "Archive bytes differ: $($r.File)"}}
 Write-Output "PASS $kind archive exact SHA ($($rows.Count) files)"
}
$zig='C:\Users\Moro\.codex\tmp\omnisound-native-tools\zig-x86_64-windows-0.15.2\zig.exe'
& "$source\src\Libraries\SAASound\Build.ps1" -Zig $zig -Output "$check\native" *> "$check\native-build.txt"
if(-not $?){throw 'Independent native rebuild failed'}
$csc='C:\Windows\Microsoft.NET\Framework\v4.0.30319\csc.exe'
& $csc /nologo /platform:x86 /optimize+ "/out:$check\SaaEquivalence.exe" "$source\tools\AudioV106\SaaEquivalence.cs"
if($LASTEXITCODE -ne 0){throw 'Native probe compile failed'}
& "$check\SaaEquivalence.exe" "$runtime\Lib\Native\SAASound.dll" "$check\native\SAASound.dll" extended *> "$check\native-exact.txt"
if($LASTEXITCODE -ne 0){throw 'Independent native PCM differs'}
Copy-Item "$check\native\SAASound.dll" "$runtime\Lib\Native\SAASound.dll"
& "$source\tools\Build.ps1" -Output "$check\build" *> "$check\managed-build.txt"
if(-not $?){throw 'Independent managed build failed'}
foreach($f in Get-ChildItem "$check\build" -Filter '*.dll'){
 $target="$runtime\Lib\Managed\$($f.Name)";if(Test-Path $target){Copy-Item $f.FullName $target}
}
foreach($file in 'ZXMAK2.exe','Test.exe'){Copy-Item "$check\build\$file" "$runtime\$file"}
& "$source\tools\AudioV101\CheckRuntimeArchitecture.ps1" -Runtime $runtime *> "$check\architecture.txt"
if(-not $?){throw 'Rebuilt architecture failed'}
$foreign="$check\foreign-cwd";New-Item -ItemType Directory $foreign|Out-Null
Push-Location $foreign
try{
 foreach($mode in '/master-volume','/hostfoldersd','/evo-display'){
  & "$runtime\Test.exe" $mode *> "$check\portable-$($mode.Substring(1)).txt"
  if($LASTEXITCODE -ne 0){throw "Foreign CWD failed $mode"}
 }
 if(@(Get-ChildItem $foreign -Force).Count){throw 'Foreign CWD polluted'}
}finally{Pop-Location}
foreach($name in 'ArbiterCompositionProbe','RomIdentityProbe','ClockScaleProbe'){
 & $csc /nologo /platform:x86 /optimize+ "/out:$check\$name.exe" "$source\tools\AudioV106\$name.cs"
 if($LASTEXITCODE -ne 0){throw 'Compile exact probe'}
 & "$check\$name.exe" "$runtime\Lib\Managed" *> "$check\$name.txt"
 if($LASTEXITCODE -ne 0){throw 'Rebuilt exact probe failed'}
}
& "$source\tools\AudioV102\RunRegressions.ps1" -Runtime $runtime -WorkDirectory "$check\probes\cards" -Execute -ExpectedOmniHash F2C3D9FB3FB76D29BD83E4B973212E0EF9FBFA94BB091171159AD3ECE5B679FE -MoonServiceBinary "$project\tmp\audio-v102-20261123\probes\moonservice-fixture\MoonService.bin" *> "$check\cards.txt"
if(-not $?){throw 'Rebuilt card suite failed'}
& "$source\tools\AudioV100\Diagnostics\RunDiagnostics.ps1" -Runtime $runtime -Source $source -Output "$check\probes\report-probe" *> "$check\diagnostics.txt"
if(-not $?){throw 'Rebuilt diagnostics failed'}
$proof="$kit\Verification\IndependentRebuild";New-Item -ItemType Directory $proof|Out-Null
Get-ChildItem $check -File -Filter '*.txt'|Copy-Item -Destination $proof
@('PASS exact source/runtime ZIP manifests; independent managed AND native build.',
 'PASS rebuilt native extended PCM, architecture, portable foreign-CWD, arbiter/ROM/clock,19cards,diagnostics.',
 'No remote notebook/Win7 or user acceptance implied.')|Set-Content "$proof\REBUILD_VERIFIED.txt" -Encoding UTF8
Write-Output 'PASS independent rebuild and regression gates.'
