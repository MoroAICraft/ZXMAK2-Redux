param([string]$Name='checked-r3')
$ErrorActionPreference='Stop'
$project='L:\MoroAICraft\ZXMAK2-Redux';$task="$project\tmp\audio-v104-20261126"
Get-Content L:/MoroAICraft/_docs/WORK_RULES.md | Out-Null
$ws=Get-Content L:/MoroAICraft/_docs/workspace.json -Raw | ConvertFrom-Json
Get-Content "$project\AGENTS.md" | Out-Null
Get-Content "$project\STATUS.md" -TotalCount 80 | Out-Null
if($ws.projects.'ZXMAK2-Redux'.active -ne $project){throw 'Workspace moved'}
& C:/Users/Moro/.local/bin/python3.12.exe L:/MoroAICraft/_tools/workspace_guard.py check ZXMAK2-Redux
if($LASTEXITCODE -ne 0){throw 'Guard failed'}
if($Name -notmatch '^[a-zA-Z0-9_-]+$'){throw 'Unsafe checkpoint name'}
$out="$task\checkpoint-$Name";$source="$task\source"
if(Test-Path -LiteralPath $out){throw 'Checkpoint is immutable; use a new name'}
New-Item -ItemType Directory -Path $out | Out-Null
$helpers="$source\tools\AudioV104"
if(Test-Path -LiteralPath $helpers){
 foreach($f in Get-ChildItem -LiteralPath $PSScriptRoot -Recurse -File){
  $dest=Join-Path $helpers $f.FullName.Substring($PSScriptRoot.Length+1)
  if(-not(Test-Path -LiteralPath $dest) -or (Get-FileHash -LiteralPath $f.FullName).Hash -ne (Get-FileHash -LiteralPath $dest).Hash){throw 'Previously frozen helpers differ; review explicitly'}
 }
}else{Copy-Item -LiteralPath $PSScriptRoot -Destination $helpers -Recurse}
foreach($name in 'AUDIO_V104_IMPLEMENTATION_20261126.txt','AUDIO_V104_HEADROOM_PLAN_20261126.txt'){
 $dest="$source\docs\releases\$name"
 if(Test-Path -LiteralPath $dest){
  if((Get-FileHash -LiteralPath $dest).Hash -ne (Get-FileHash -LiteralPath "$project\docs\releases\$name").Hash){throw 'Previously frozen documentation differs'}
 }else{Copy-Item -LiteralPath "$project\docs\releases\$name" -Destination $dest}
}
Add-Type -AssemblyName System.IO.Compression.FileSystem
$manifest=New-Object 'System.Collections.Generic.List[object]'
$zip=[IO.Compression.ZipFile]::Open("$out\v104-Internal-Source.zip",[IO.Compression.ZipArchiveMode]::Create)
try{
 foreach($f in Get-ChildItem -LiteralPath $source -Recurse -File){
  $rel=$f.FullName.Substring($source.Length+1).Replace('\','/')
  if($rel -match '(^|/)(bin|obj|\.git)(/|$)'){continue}
  if(($f.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0){throw "Source link: $rel"}
  $manifest.Add([pscustomobject]@{File=$rel;Size=$f.Length;SHA256=(Get-FileHash -LiteralPath $f.FullName).Hash})
  [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip,$f.FullName,$rel,[IO.Compression.CompressionLevel]::Optimal)|Out-Null
 }
}finally{$zip.Dispose()}
$manifest|Export-Csv -LiteralPath "$out\source-files.csv" -NoTypeInformation -Encoding UTF8
$original='K:\MoroAICraft-Releases\ZXMAK2-Redux\Builds\v103-Audio-Performance-Test-20261124\ZXMAK2-Redux-v103-Audio-Performance-Test-Clean.zip'
if((Get-FileHash -LiteralPath $original).Hash -ne '8BA5F1ABFBE2C2A70A2B5CF78D2A72A8066EFC9D9BB3F00E42E490A8664D7327'){throw 'Base changed'}
# Archive only the baseline runtime whitelist: no probes, Data, private media,
# settings or ETW. This remains an INTERNAL checkpoint, not an issued kit.
$parent=[IO.Compression.ZipFile]::OpenRead($original)
$zip=[IO.Compression.ZipFile]::Open("$out\v104-Internal-Runtime.zip",[IO.Compression.ZipArchiveMode]::Create)
$binaries=@()
try{
 foreach($entry in $parent.Entries){
  $prefix='ZXMAK2-Redux-v103-Audio-Performance-Test/'
  if(-not $entry.FullName.StartsWith($prefix,[StringComparison]::Ordinal)){throw 'Unexpected baseline layout'}
  $rel=$entry.FullName.Substring($prefix.Length)
  if(-not $rel -or $entry.FullName.EndsWith('/') -or $rel -eq 'V103_TEST_RU.txt'){continue}
  $file=[IO.Path]::GetFullPath((Join-Path "$task\candidate\release" $rel))
  if(-not $file.StartsWith("$task\candidate\release\",[StringComparison]::OrdinalIgnoreCase)){throw 'Unsafe entry'}
  [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip,$file,$rel,[IO.Compression.CompressionLevel]::Optimal)|Out-Null
  $binaries+=[pscustomobject]@{File=$rel;SHA256=(Get-FileHash -LiteralPath $file).Hash}
 }
}finally{$zip.Dispose();$parent.Dispose()}
$binaries|Export-Csv -LiteralPath "$out\runtime-files.csv" -NoTypeInformation -Encoding UTF8
Copy-Item -LiteralPath "$project\docs\releases\AUDIO_V104_IMPLEMENTATION_20261126.txt" -Destination "$out\READ_FIRST_NOT_A_RELEASE.txt"
Get-FileHash -LiteralPath "$out\v104-Internal-Source.zip","$out\v104-Internal-Runtime.zip"|Format-List|Out-File -LiteralPath "$out\SHA256.txt" -Encoding UTF8
# Verify both archives byte-for-byte without loading any runtime or user media.
function VerifyArchive($path,$items){
 $zip=[IO.Compression.ZipFile]::OpenRead($path)
 try{
  if($zip.Entries.Count -ne $items.Count){throw 'Unexpected archive entries'}
  foreach($item in $items){
   $entry=$zip.GetEntry($item.File);if($null -eq $entry){throw 'Missing archived file'}
   $stream=$entry.Open();$sha=[Security.Cryptography.SHA256]::Create()
   try{$hash=[BitConverter]::ToString($sha.ComputeHash($stream)).Replace('-','')}finally{$sha.Dispose();$stream.Dispose()}
   if($hash -ne $item.SHA256){throw "Archived bytes differ: $($item.File)"}
  }
 }finally{$zip.Dispose()}
}
VerifyArchive "$out\v104-Internal-Source.zip" $manifest
VerifyArchive "$out\v104-Internal-Runtime.zip" $binaries
$proof="$out\Evidence"
New-Item -ItemType Directory -Path $proof | Out-Null
foreach($file in 'source-changes-v103.csv','runtime-binaries-v103.csv','source-audit.txt',
 'unchanged-il-baseline.txt','unchanged-il-candidate.txt','performance-final-summary.txt',
 'perf-final-max-mod.csv','perf-final-max-midi.csv','perf-final-max-opl3.csv',
 'clr-baseline-filtered.txt','clr-candidate-final-filtered.txt','finish-candidate-console.txt'){
 Copy-Item -LiteralPath "$task\evidence\$file" -Destination $proof
}
foreach($dir in 'validation-final','metadata-final'){
 New-Item -ItemType Directory -Path "$proof\$dir" | Out-Null
 Get-ChildItem -LiteralPath "$task\evidence\$dir" -File -Filter '*.txt' |
  Copy-Item -Destination "$proof\$dir"
}
@("PASS archive byte verification: source=$($manifest.Count), runtime=$($binaries.Count)",
 'INTERNAL checkpoint only. Target 25-30% and remote stutter fix NOT achieved.',
 'Independent source rebuild is recorded separately; no release registration/acceptance.') |
 Set-Content -LiteralPath "$out\CHECKPOINT_VERIFIED.txt" -Encoding UTF8
Write-Output "PASS saved/verified $($manifest.Count) source files and $($binaries.Count) runtime files; INTERNAL only: $out"
Write-Output 'No workspace_guard publish, no release index/acceptance change, no GitHub action.'
