$ErrorActionPreference='Stop'
$project='L:\MoroAICraft\ZXMAK2-Redux'
$task="$project\tmp\audio-v105-20261126"
Get-Content L:/MoroAICraft/_docs/WORK_RULES.md | Out-Null
$ws=Get-Content L:/MoroAICraft/_docs/workspace.json -Raw | ConvertFrom-Json
Get-Content "$project\AGENTS.md" | Out-Null
Get-Content "$project\STATUS.md" -TotalCount 65 | Out-Null
if($ws.projects.'ZXMAK2-Redux'.active -ne $project){throw 'Workspace moved'}
& C:/Users/Moro/.local/bin/python3.12.exe L:/MoroAICraft/_tools/workspace_guard.py check ZXMAK2-Redux
if($LASTEXITCODE -ne 0){throw 'Guard failed'}
$old="$task\kit"; $kit="$task\kit-r2"; $source="$task\source-r2"
if((Test-Path -LiteralPath $kit) -or (Test-Path -LiteralPath $source)){throw 'Preserve existing final staging'}
$label='ZXMAK2-Redux-v105-Audio-Headroom-Test'
$runtime="$kit\$label"
$oldSource="$old\Sources\ZXMAK2-Redux-v105-Test-Source.zip"
if((Get-FileHash $oldSource).Hash -ne 'DD539C4E593E4D364BB2431D77562D86232E71807FF1FDFBE697C6E56F4192F2'){throw 'Prior checked source changed'}
if((Get-FileHash "$old\$label-Clean.zip").Hash -ne '883A70114EBFEFA31DDA63BC0AEBEDA15E4DF353F67B8936729123727F9B2285'){throw 'Prior checked runtime changed'}
New-Item -ItemType Directory -Path $kit,"$kit\Sources","$kit\Verification" | Out-Null
Copy-Item -LiteralPath "$old\$label" -Destination $runtime -Recurse
Copy-Item -LiteralPath "$old\Rollback" -Destination "$kit\Rollback" -Recurse
Copy-Item -LiteralPath "$old\Sources\Parent-v104-Internal-Source.zip" -Destination "$kit\Sources"
foreach($entry in Get-ChildItem -LiteralPath "$old\Verification"){
 if($entry.Name -eq 'IndependentRebuild'){continue}
 Copy-Item -LiteralPath $entry.FullName -Destination "$kit\Verification" -Recurse
}
Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip=[IO.Compression.ZipFile]::OpenRead($oldSource)
try { foreach($entry in $zip.Entries){
 $dest=[IO.Path]::GetFullPath((Join-Path $source $entry.FullName))
 if(-not $dest.StartsWith($source+'\',[StringComparison]::OrdinalIgnoreCase)){throw 'ZIP path escape'}
}} finally {$zip.Dispose()}
[IO.Compression.ZipFile]::ExtractToDirectory($oldSource,$source)
Copy-Item -Path "$project\tools\AudioV105\*" -Destination "$source\tools\AudioV105" -Recurse -Force
Copy-Item -LiteralPath "$project\docs\releases\AUDIO_V105_IMPLEMENTATION_20261126.txt" -Destination "$source\docs\releases" -Force
# All previous files outside documentation/v105 tooling must remain exact.
$sourceRows=@(Import-Csv "$old\Verification\source-files.csv")
$checked=0
foreach($row in $sourceRows){
 if($row.File.Replace('\','/') -match '^(tools/AudioV105/|docs/releases/AUDIO_V105_IMPLEMENTATION_20261126.txt$)'){continue}
 if((Get-FileHash -LiteralPath (Join-Path $source $row.File)).Hash -ne $row.SHA256){throw "Production source changed: $($row.File)"}
 $checked++
}
Copy-Item -LiteralPath "$task\START_HERE_RU.txt" -Destination "$kit\START_HERE_RU.txt" -Force
Copy-Item -LiteralPath "$task\START_HERE_RU.txt" -Destination "$runtime\V105_TEST_RU.txt" -Force
foreach($name in 'RESULT_RU.txt','BUILD_AND_TEST.txt') {Copy-Item -LiteralPath "$task\$name" -Destination "$kit\Verification" -Force}
foreach($f in Get-ChildItem -LiteralPath "$task\evidence" -File){
 if($f.Name -match '^gui-(soak-(live|final)|startup-followup)\.txt$'){
  Copy-Item -LiteralPath $f.FullName -Destination "$kit\Verification\evidence" -Force
 }
}
$diagOut="$kit\Verification\GuiDiagnostics"
New-Item -ItemType Directory -Path $diagOut | Out-Null
foreach($session in '20261126-164819-bdd7dc75','20261126-170053-2268ad70'){
 $diag="$task\gui-test\Data\Logs\AudioDiagnostics\$session\AudioDiagnostics-$session.zip"
 if(-not(Test-Path -LiteralPath $diag)){throw 'GUI diagnostic missing'}
 Copy-Item -LiteralPath $diag -Destination $diagOut
}
foreach($row in Import-Csv "$old\Verification\runtime-files.csv"){
 if($row.File -eq 'V105_TEST_RU.txt'){continue}
 if((Get-FileHash -LiteralPath (Join-Path $runtime $row.File)).Hash -ne $row.SHA256){throw "Runtime changed: $($row.File)"}
}
function MakeManifest($root,$file){
 $rows=@(foreach($f in Get-ChildItem -LiteralPath $root -Recurse -File | Sort-Object FullName){
  if(($f.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0){throw 'Reparse point'}
  [pscustomobject]@{File=$f.FullName.Substring($root.Length+1).Replace('\','/');Size=$f.Length;SHA256=(Get-FileHash -LiteralPath $f.FullName).Hash}
 })
 $rows | Export-Csv -LiteralPath $file -NoTypeInformation -Encoding UTF8
 return $rows.Count
}
$runtimeCount=MakeManifest $runtime "$kit\Verification\runtime-files.csv"
$sourceCount=MakeManifest $source "$kit\Verification\source-files.csv"
[IO.Compression.ZipFile]::CreateFromDirectory($runtime,"$kit\$label-Clean.zip",[IO.Compression.CompressionLevel]::Optimal,$true)
[IO.Compression.ZipFile]::CreateFromDirectory($source,"$kit\Sources\ZXMAK2-Redux-v105-Test-Source.zip",[IO.Compression.CompressionLevel]::Optimal,$false)
$cleanHash=(Get-FileHash "$kit\$label-Clean.zip").Hash
$sourceHash=(Get-FileHash "$kit\Sources\ZXMAK2-Redux-v105-Test-Source.zip").Hash
@("Final staging revision r2; previous kit preserved.","Production source unchanged against checked source: $checked files outside v105 tools/report.","Runtime86 files unchanged; only V105_TEST_RU.txt updated.","Source files:$sourceCount; runtime files:$runtimeCount.","Clean SHA256:$cleanHash","Source SHA256:$sourceHash","Fresh independent rebuild must pass before local registration.") | Set-Content -LiteralPath "$kit\Verification\FINALIZATION.txt" -Encoding UTF8
Get-FileHash -LiteralPath "$kit\$label-Clean.zip","$kit\Sources\ZXMAK2-Redux-v105-Test-Source.zip" | Format-List | Out-File "$kit\Verification\SHA256.txt" -Encoding UTF8
$metadata=Get-Content "$task\metadata.json" -Raw | ConvertFrom-Json
$metadata.source_identity="Exact final v105 Source ZIP $sourceHash; $sourceCount files; parent v104 checkpoint-checked-r3 source41767716DD1EE980F1F977AD149C929C7A98F2C933EC087825D3C8556A824E4A/runtime23D3CF237E800FE70BAB022F98A4DB036278800D431473FBEA05E6F456EA991D; not dirtyHEAD. Accepted/public0.99 unchanged."
$metadata.build_instructions="Verification/BUILD_AND_TEST.txt; tools/Build.ps1 managed Release/x86 on Windows; unchanged bundled nativeDLLs. Clean SHA256:$cleanHash. Fresh independent rebuild receipt required."
$metadata.verification='Verification/RESULT_RU.txt, FINALIZATION.txt and IndependentRebuild/REBUILD_VERIFIED.txt. Exact memory/arbiter/ROM/clock,19cards,13system+3Test,52+14+14matrix,ROMtape,actualNedoOS/Omni141 musicPCM/state tests. Performance3pairs2000frames vs103:10.46/12.27/10.64% including104. User10–15min ordinaryGUI Max/GS MOD without noticed problems;two60sGUIreports0underruns/errors,diagnosticsOFFinterval. Not full build acceptance.'
$metadata.limitations='25–30% target NOT reached. Remote-PC/Windows7 untested; stutter complaint open. Full30min and lateGUIpause/resume/format/close not claimed. Powerful localPC only. TimeROMidle1underrun eachv104/v105,not proven harmless. ActualNedoOSmusic clock4;3.5/7MHz syntheticonly. Existing2rulesetwarnings. No bit-reproduciblePE or universalgain claim.'
$metadata.required_files += @('Verification/evidence/gui-soak-live.txt','Verification/evidence/gui-soak-final.txt','Verification/evidence/gui-startup-followup.txt','Verification/FINALIZATION.txt')
$metadata | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath "$task\metadata-r2.json" -Encoding UTF8
Write-Output "Prepared $kit with $sourceCount source files and $runtimeCount runtime files. Not yet registered."
