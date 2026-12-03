param([string]$KitName='kit-r1')
$ErrorActionPreference='Stop'
$project='L:\MoroAICraft\ZXMAK2-Redux';$task="$project\tmp\audio-v106-20261202"
Get-Content L:/MoroAICraft/_docs/WORK_RULES.md | Out-Null
$ws=Get-Content L:/MoroAICraft/_docs/workspace.json -Raw | ConvertFrom-Json
Get-Content "$project\AGENTS.md" | Out-Null
Get-Content "$project\STATUS.md" -TotalCount 80 | Out-Null
if($ws.projects.'ZXMAK2-Redux'.active -ne $project){throw 'Workspace moved'}
& C:/Users/Moro/.local/bin/python3.12.exe L:/MoroAICraft/_tools/workspace_guard.py check ZXMAK2-Redux
if($LASTEXITCODE -ne 0){throw 'Guard failed'}
if($KitName -notmatch '^kit-r[0-9]+$'){throw 'Invalid kit name'}
$kit="$task\$KitName";$source="$task\source";$candidate="$task\candidate\release"
$parent="$project\tmp\audio-v105-20261126\kit-r2"
$label='ZXMAK2-Redux-v106-Exact-Audio-Test';$runtime="$kit\$label"
if(Test-Path $kit){throw 'Preserve immutable kit'}
if((Get-Item "$candidate\ZXMAK2.exe").VersionInfo.FileVersion -ne '0.106.0.0'){throw 'Wrong version'}
foreach($name in 'START_HERE_RU.txt','RESULT_RU.txt','BUILD_AND_TEST.txt'){
 if(-not(Test-Path "$task\$name")){throw "Missing report $name"}
}
foreach($name in 'verification-prebrand-frozen-console.txt','final-checks.txt','gui-result.txt','source-audit-final5.txt','performance-summary.txt','diagnostics-final4.txt','metadata-only-final3.txt'){
 if(-not(Test-Path "$task\evidence\$name")){throw "Missing evidence $name"}
}
if(-not(Select-String -LiteralPath "$task\evidence\verification-prebrand-frozen-console.txt" -SimpleMatch 'PASS existing output, recovery, diagnostic report tests')){throw 'Regression gate missing'}
if(-not(Select-String -LiteralPath "$task\evidence\final-checks.txt" -SimpleMatch 'PASS final candidate')){throw 'Final checks missing'}
if(-not(Select-String -LiteralPath "$task\evidence\gui-result.txt" -SimpleMatch 'PASS bounded GUI music and lifecycle')){throw 'GUI music/lifecycle gate is still open; do not package a pending receipt as PASS'}
if(-not(Select-String -LiteralPath "$task\evidence\diagnostics-final4.txt" -SimpleMatch 'PASS diagnostic suite')){throw 'Final report gate missing'}
if(-not(Select-String -LiteralPath "$task\evidence\source-audit-final5.txt" -SimpleMatch 'PASS production source allowlist')){throw 'Final source gate missing'}
New-Item -ItemType Directory -Path $runtime,"$kit\Sources","$kit\Rollback","$kit\Verification" | Out-Null
foreach($row in Import-Csv "$parent\Verification\runtime-files.csv"){
 if($row.File -eq 'V105_TEST_RU.txt'){continue}
 $target=Join-Path $runtime $row.File
 New-Item -ItemType Directory -Path (Split-Path $target -Parent) -Force | Out-Null
 Copy-Item -LiteralPath (Join-Path $candidate $row.File) -Destination $target
}
$notices="$runtime\Docs\ThirdParty\SAASound"
New-Item -ItemType Directory $notices -Force | Out-Null
$native="$source\src\Libraries\SAASound"
Copy-Item "$native\Core\LICENCE" "$notices\SAASound-BSD.txt"
Copy-Item "$native\Licenses\*" $notices
Copy-Item "$native\README.txt" "$notices\README.txt"
Copy-Item "$task\START_HERE_RU.txt" "$runtime\V106_TEST_RU.txt"
Copy-Item "$task\START_HERE_RU.txt" "$kit\START_HERE_RU.txt"
foreach($name in 'RESULT_RU.txt','BUILD_AND_TEST.txt'){Copy-Item "$task\$name" "$kit\Verification"}
function Manifest($root,$target){
 Get-ChildItem -LiteralPath $root -Recurse -File | ForEach-Object {
  [pscustomobject]@{File=$_.FullName.Substring($root.Length+1).Replace('\','/');Size=$_.Length;SHA256=(Get-FileHash -LiteralPath $_.FullName).Hash}
 }|Export-Csv -LiteralPath $target -NoTypeInformation -Encoding UTF8
}
Manifest $runtime "$kit\Verification\runtime-files.csv"
& "$source\tools\AudioV101\CheckRuntimeArchitecture.ps1" -Runtime $runtime *> "$kit\Verification\architecture.txt"
if(-not $?){throw 'Architecture gate failed'}
Add-Type -AssemblyName System.IO.Compression.FileSystem
[IO.Compression.ZipFile]::CreateFromDirectory($runtime,"$kit\$label-Clean.zip",[IO.Compression.CompressionLevel]::Optimal,$true)
# Freeze the exact test/build helpers once, alongside the actual native source.
if(Test-Path "$source\tools\AudioV106"){throw 'Helper snapshot already frozen; do not silently overwrite it'}
Copy-Item $PSScriptRoot "$source\tools\AudioV106" -Recurse
foreach($name in 'AUDIO_POST_V105_STAGED_PLAN_20261202.txt','AUDIO_V106_WORKER_DECISION_20261202.txt','REDUX_BRANDING_PLAN_20261202.txt'){
 Copy-Item "$project\docs\releases\$name" "$source\docs\releases\$name"
}
$zip=[IO.Compression.ZipFile]::Open("$kit\Sources\ZXMAK2-Redux-v106-Test-Source.zip",[IO.Compression.ZipArchiveMode]::Create)
$rows=@()
try{
 foreach($f in Get-ChildItem $source -Recurse -File){
  $rel=$f.FullName.Substring($source.Length+1).Replace('\','/')
  if($rel -match '(^|/)(bin|obj|\.git)(/|$)'){continue}
  if(($f.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0){throw 'Source link'}
  [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip,$f.FullName,$rel,[IO.Compression.CompressionLevel]::Optimal)|Out-Null
  $rows+=[pscustomobject]@{File=$rel;Size=$f.Length;SHA256=(Get-FileHash $f.FullName).Hash}
 }
}finally{$zip.Dispose()}
$rows|Export-Csv "$kit\Verification\source-files.csv" -NoTypeInformation -Encoding UTF8
$old="$parent\ZXMAK2-Redux-v105-Audio-Headroom-Test-Clean.zip"
if((Get-FileHash $old).Hash -ne '91D037C62F29262BA3A2267F2874AEDED6FFB716ADCBCA6F96D6FD6E720CB8A2'){throw 'Parent runtime mismatch'}
Copy-Item $old "$kit\Rollback"
$old="$parent\Sources\ZXMAK2-Redux-v105-Test-Source.zip"
if((Get-FileHash $old).Hash -ne 'E506851E42F7EABE5AB075E157E0F770B2A61BA3D588DDFDE4AE0BDBADC6EA13'){throw 'Parent source mismatch'}
Copy-Item $old "$kit\Sources\Parent-v105-Source.zip"
$old="$parent\Rollback\ZXMAK2-Redux-0.99-Clean.zip"
if((Get-FileHash $old).Hash -ne 'D04B8420324F53BEDEB194A5BA923A43F7E83D9FE2EB3E53A68336AB3BF74301'){throw 'Accepted rollback mismatch'}
Copy-Item $old "$kit\Rollback"
foreach($root in 'evidence','probes'){
 foreach($f in Get-ChildItem "$task\$root" -Recurse -File){
  if($f.Extension -notin @('.txt','.csv','.json','.patch')){continue}
  $rel=$f.FullName.Substring("$task\$root\".Length)
  if($rel -match '(^|\\)(runtime|Lib|Data|Config|Resources)(\\|$)'){continue}
  $dest="$kit\Verification\$root\$rel"
  New-Item -ItemType Directory (Split-Path $dest -Parent) -Force|Out-Null
  Copy-Item $f.FullName $dest
 }
}
New-Item -ItemType Directory "$kit\Verification\Checkpoints"|Out-Null
Copy-Item "$task\checkpoints-r2\Checkpoint-A.zip","$task\checkpoints-r2\Checkpoint-B.zip" "$kit\Verification\Checkpoints"
New-Item -ItemType Directory "$kit\Verification\GUI"|Out-Null
Copy-Item "$task\gui-test\Data\Logs\AudioDiagnostics\20261202-084224-5b841650\AudioDiagnostics-20261202-084224-5b841650.zip" "$kit\Verification\GUI"
Get-ChildItem "$task\gui-test\Data\Logs\AudioDiagnostics" -Recurse -File -Filter '*.zip' | Where-Object {$_.Name -ne 'AudioDiagnostics-20261202-084224-5b841650.zip'} | Copy-Item -Destination "$kit\Verification\GUI"
Get-FileHash "$kit\$label-Clean.zip","$kit\Sources\ZXMAK2-Redux-v106-Test-Source.zip" | Format-List | Out-File "$kit\Verification\SHA256.txt" -Encoding UTF8
Write-Output "Staged v106 kit. Independent source/native rebuild and guard publish/verify still required: $kit"
