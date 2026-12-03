$ErrorActionPreference='Stop'
$project='L:\MoroAICraft\ZXMAK2-Redux';$task="$project\tmp\audio-v105-20261126"
Get-Content L:/MoroAICraft/_docs/WORK_RULES.md | Out-Null
$ws=Get-Content L:/MoroAICraft/_docs/workspace.json -Raw | ConvertFrom-Json
Get-Content "$project\AGENTS.md" | Out-Null
Get-Content "$project\STATUS.md" -TotalCount 65 | Out-Null
if($ws.projects.'ZXMAK2-Redux'.active -ne $project){throw 'Workspace moved'}
& C:/Users/Moro/.local/bin/python3.12.exe L:/MoroAICraft/_tools/workspace_guard.py check ZXMAK2-Redux
if($LASTEXITCODE -ne 0){throw 'Guard failed'}
$kit="$task\kit";$source="$task\source";$candidate="$task\candidate\release"
if(Test-Path -LiteralPath $kit){throw 'Immutable kit already exists'}
if((Get-Item "$candidate\ZXMAK2.exe").VersionInfo.FileVersion -ne '0.105.0.0'){throw 'Wrong version'}
foreach($name in 'START_HERE_RU.txt','RESULT_RU.txt','BUILD_AND_TEST.txt'){
 if(-not(Test-Path -LiteralPath "$task\$name")){throw "Missing final report: $name"}
}
foreach($gate in 'verification-console.txt','finish-candidate-console.txt','gui-soak.txt','source-audit.txt'){
 if(-not(Test-Path -LiteralPath "$task\evidence\$gate")){throw "Missing evidence: $gate"}
}
if(-not(Select-String -LiteralPath "$task\evidence\verification-console.txt" -SimpleMatch 'PASS existing output, recovery, diagnostic report tests')){throw 'Full regression gate incomplete'}
if(-not(Select-String -LiteralPath "$task\evidence\finish-candidate-console.txt" -SimpleMatch 'Final candidate checks complete')){throw 'Final candidate gate incomplete'}
$label='ZXMAK2-Redux-v105-Audio-Headroom-Test';$runtime="$kit\$label"
New-Item -ItemType Directory -Path $runtime,"$kit\Sources","$kit\Rollback","$kit\Verification" | Out-Null
Add-Type -AssemblyName System.IO.Compression.FileSystem
$parent="$project\tmp\audio-v104-20261126\checkpoint-checked-r3"
if((Get-FileHash "$parent\v104-Internal-Runtime.zip").Hash -ne '23D3CF237E800FE70BAB022F98A4DB036278800D431473FBEA05E6F456EA991D'){throw 'Parent runtime changed'}
$zip=[IO.Compression.ZipFile]::OpenRead("$parent\v104-Internal-Runtime.zip")
$manifest=@()
try{
 foreach($e in $zip.Entries){
  if($e.FullName.EndsWith('/')){continue}
  $rel=$e.FullName;$target=[IO.Path]::GetFullPath((Join-Path $runtime $rel))
  if(-not $target.StartsWith($runtime+'\',[StringComparison]::OrdinalIgnoreCase)){throw 'ZIP path escape'}
  $file=Join-Path $candidate $rel
  New-Item -ItemType Directory -Path (Split-Path -Parent $target) -Force | Out-Null
  Copy-Item -LiteralPath $file -Destination $target
  $manifest+=[pscustomobject]@{File=$rel;Size=(Get-Item $target).Length;SHA256=(Get-FileHash $target).Hash}
 }
}finally{$zip.Dispose()}
Copy-Item -LiteralPath "$task\START_HERE_RU.txt" -Destination "$runtime\V105_TEST_RU.txt"
Copy-Item -LiteralPath "$task\START_HERE_RU.txt" -Destination "$kit\START_HERE_RU.txt"
$manifest+=[pscustomobject]@{File='V105_TEST_RU.txt';Size=(Get-Item "$runtime\V105_TEST_RU.txt").Length;SHA256=(Get-FileHash "$runtime\V105_TEST_RU.txt").Hash}
$manifest|Export-Csv -LiteralPath "$kit\Verification\runtime-files.csv" -NoTypeInformation -Encoding UTF8
& "$project\tools\AudioV101\CheckRuntimeArchitecture.ps1" -Runtime $runtime *> "$kit\Verification\architecture.txt"
if(-not $?){throw 'Architecture gate failed'}
[IO.Compression.ZipFile]::CreateFromDirectory($runtime,"$kit\$label-Clean.zip",[IO.Compression.CompressionLevel]::Optimal,$true)
$helpers="$source\tools\AudioV105"
if(Test-Path -LiteralPath $helpers){throw 'Review existing helper snapshot before freezing'}
Copy-Item -LiteralPath $PSScriptRoot -Destination $helpers -Recurse
foreach($name in 'AUDIO_V105_PLAN_20261126.txt','AUDIO_V105_IMPLEMENTATION_20261126.txt'){
 Copy-Item -LiteralPath "$project\docs\releases\$name" -Destination "$source\docs\releases\$name"
}
$zip=[IO.Compression.ZipFile]::Open("$kit\Sources\ZXMAK2-Redux-v105-Test-Source.zip",[IO.Compression.ZipArchiveMode]::Create)
$sourceManifest=@()
try{
 foreach($f in Get-ChildItem -LiteralPath $source -Recurse -File){
  $rel=$f.FullName.Substring($source.Length+1).Replace('\','/')
  if($rel -match '(^|/)(bin|obj|\.git)(/|$)'){continue}
  if(($f.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0){throw 'Source reparse point'}
  [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip,$f.FullName,$rel,[IO.Compression.CompressionLevel]::Optimal)|Out-Null
  $sourceManifest+=[pscustomobject]@{File=$rel;Size=$f.Length;SHA256=(Get-FileHash -LiteralPath $f.FullName).Hash}
 }
}finally{$zip.Dispose()}
$sourceManifest|Export-Csv -LiteralPath "$kit\Verification\source-files.csv" -NoTypeInformation -Encoding UTF8
Copy-Item -LiteralPath "$parent\v104-Internal-Source.zip" -Destination "$kit\Sources\Parent-v104-Internal-Source.zip"
Copy-Item -LiteralPath "$parent\v104-Internal-Runtime.zip" -Destination "$kit\Rollback\Parent-v104-Internal-Runtime.zip"
$v103='K:\MoroAICraft-Releases\ZXMAK2-Redux\Builds\v103-Audio-Performance-Test-20261124'
$old="$v103\ZXMAK2-Redux-v103-Audio-Performance-Test-Clean.zip"
if((Get-FileHash $old).Hash -ne '8BA5F1ABFBE2C2A70A2B5CF78D2A72A8066EFC9D9BB3F00E42E490A8664D7327'){throw 'v103 rollback changed'}
Copy-Item -LiteralPath $old -Destination "$kit\Rollback"
$old="$v103\Rollback\ZXMAK2-Redux-0.99-Clean.zip"
if((Get-FileHash $old).Hash -ne 'D04B8420324F53BEDEB194A5BA923A43F7E83D9FE2EB3E53A68336AB3BF74301'){throw 'Accepted rollback changed'}
Copy-Item -LiteralPath $old -Destination "$kit\Rollback"
foreach($name in 'RESULT_RU.txt','BUILD_AND_TEST.txt'){Copy-Item -LiteralPath "$task\$name" -Destination "$kit\Verification"}
# Evidence is local only: no working media, screenshots, PCM or user config.
foreach($root in 'evidence','probes'){
 foreach($f in Get-ChildItem -LiteralPath "$task\$root" -Recurse -File){
  if($f.Extension -notin @('.txt','.csv','.json')){continue}
  $rel=$f.FullName.Substring("$task\$root\".Length)
  if($rel -match '(^|\\)(runtime|Lib|Data|Config|Resources)(\\|$)'){continue}
  $dest="$kit\Verification\$root\$rel"
  New-Item -ItemType Directory -Path (Split-Path -Parent $dest) -Force|Out-Null
  Copy-Item -LiteralPath $f.FullName -Destination $dest
 }
}
Get-FileHash -LiteralPath "$kit\$label-Clean.zip","$kit\Sources\ZXMAK2-Redux-v105-Test-Source.zip" | Format-List | Out-File "$kit\Verification\SHA256.txt" -Encoding UTF8
Write-Output "Prepared immutable staged v105 kit. NOT released yet: $kit"
