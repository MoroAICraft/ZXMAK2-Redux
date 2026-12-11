$ErrorActionPreference='Stop'
$project='L:\MoroAICraft\ZXMAK2-Redux';$task="$project\tmp\tape-v107-20261211"
Get-Content 'L:\MoroAICraft\_docs\WORK_RULES.md' | Out-Null
$ws=Get-Content 'L:\MoroAICraft\_docs\workspace.json' -Raw | ConvertFrom-Json
Get-Content "$project\AGENTS.md" | Out-Null;Get-Content "$project\STATUS.md" -TotalCount 80 | Out-Null
if($ws.projects.'ZXMAK2-Redux'.active -ne $project){throw 'Active workspace changed'}
& 'C:\Users\Moro\.local\bin\python3.12.exe' 'L:\MoroAICraft\_tools\workspace_guard.py' check ZXMAK2-Redux
if($LASTEXITCODE -ne 0){throw 'Workspace guard failed'}
$kit="$task\kit-r2";$source="$task\source";$candidate="$task\candidate\release"
$baseline=(Get-ChildItem "$task\baseline" -Directory | Select-Object -First 1).FullName
if(Test-Path $kit){throw 'Preserve immutable kit'}
if((Get-Item "$candidate\ZXMAK2.exe").VersionInfo.FileVersion -ne '0.107.0.0'){throw 'Wrong EXE version'}
foreach($test in @(@('state-final2.txt','PASS 51'),@('regressions-final.txt','PASS focused'),@('pulse-comparison-final2.txt','PASS evo48'))){
 if(!(Select-String -LiteralPath "$task\evidence\$($test[0])" -SimpleMatch -Pattern $test[1])){throw "Missing final gate $($test[0])"}
}
Add-Type -AssemblyName System.IO.Compression.FileSystem
$label='ZXMAK2-Redux-v107-Tape-Test';$runtime="$kit\$label"
New-Item -ItemType Directory $runtime,"$kit\Sources","$kit\Rollback","$kit\Verification","$kit\TestMedia" | Out-Null
# Copy only the original clean distribution's allowlisted files, never test-run
# Data, VMZ/CMOS, flash outputs, probe EXEs, external media paths or logs.
$allowedRuntime=@('ZXMAK2.exe','Lib/Managed/ZXMAK2.Host.WinForms.dll','Lib/Managed/ZXMAK2.Hardware.dll','Lib/Managed/ZXMAK2.Hardware.WinForms.dll')
$changes=@()
foreach($row in Import-Csv "$project\tmp\audio-v106-20261202\kit-r1\Verification\runtime-files.csv"){
 $rel=$row.File.Replace('\','/')
 $parentFile=Join-Path $baseline $rel
 if((Get-FileHash $parentFile).Hash -ne $row.SHA256){throw "Original Clean file changed: $rel"}
 if($rel -match '(^|/)Data/' -or $rel -match '\.(vmz|vmide|cmos)$'){throw "Parent Clean contains mutable data: $rel"}
 if($rel -eq 'V106_TEST_RU.txt'){continue}
 $inputFile=Join-Path $candidate $rel
 if($rel -notin $allowedRuntime -and (Get-FileHash $inputFile).Hash -ne $row.SHA256){throw "Unexpected runtime change: $rel"}
 if($rel -in $allowedRuntime){$changes+=$rel}
 $dest=Join-Path $runtime $rel;New-Item -ItemType Directory (Split-Path $dest -Parent) -Force | Out-Null
 Copy-Item $inputFile $dest
}
if($changes.Count -ne 4){throw 'Runtime delta should be exactly EXE plus 3 managed DLLs'}
Copy-Item "$task\START_HERE_RU.txt" "$runtime\V107_TEST_RU.txt"
Copy-Item "$task\START_HERE_RU.txt" "$kit\START_HERE_RU.txt"
Copy-Item "$task\evidence\baseline-q1-a1-l0\generated-menu.tap" "$kit\TestMedia\generated-menu.tap"
Copy-Item "$task\RESULT_RU.txt" "$kit\Verification\RESULT_RU.txt"
Copy-Item "$task\BUILD_AND_TEST.txt" "$kit\Verification\BUILD_AND_TEST.txt"
Copy-Item "$task\RESULT_RU.txt" "$source\docs\releases\V107_TAPE_TEST_RU.txt"
Copy-Item "$task\BUILD_AND_TEST.txt" "$source\docs\releases\V107_BUILD_AND_TEST.txt"
if(Test-Path "$source\tools\TapeV107"){throw 'Do not silently replace frozen helper snapshot'}
Copy-Item $PSScriptRoot "$source\tools\TapeV107" -Recurse
$allowedSource=@('src/ZXMAK2.Host.WinForms/Views/MainView.cs','src/ZXMAK2.Hardware/General/TapeDevice.cs','src/ZXMAK2.Hardware.WinForms/TapeForm.cs','src/ZXMAK2/Properties/AssemblyInfo.cs')
$manifest=Import-Csv "$project\tmp\audio-v106-20261202\kit-r1\Verification\source-files.csv"
$sourceChanges=@()
foreach($row in $manifest){
 $path=Join-Path $source $row.File
 if(!(Test-Path $path)){throw "Missing parent source $($row.File)"}
 if((Get-FileHash $path).Hash -ne $row.SHA256){
  if($row.File -notin $allowedSource){throw "Unexpected source change: $($row.File)"}
  $sourceChanges+=$row.File
 }
}
if($sourceChanges.Count -ne 4){throw 'Expected four production source changes'}
function Manifest([string]$root,[string]$output){
 Get-ChildItem $root -Recurse -File | ForEach-Object {
  [pscustomobject]@{File=$_.FullName.Substring($root.Length+1).Replace('\','/');Size=$_.Length;SHA256=(Get-FileHash $_.FullName).Hash}
 } | Export-Csv $output -NoTypeInformation -Encoding UTF8
}
Manifest $runtime "$kit\Verification\runtime-files.csv"
$rows=@();$archive=[IO.Compression.ZipFile]::Open("$kit\Sources\$label-Source.zip",[IO.Compression.ZipArchiveMode]::Create)
try{
 foreach($f in Get-ChildItem $source -Recurse -File){
  $rel=$f.FullName.Substring($source.Length+1).Replace('\','/')
  if($rel -match '(^|/)(bin|obj|\.git)(/|$)'){continue}
  if(($f.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0){throw 'Source reparse point'}
  [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive,$f.FullName,$rel,[IO.Compression.CompressionLevel]::Optimal)|Out-Null
  $rows+=[pscustomobject]@{File=$rel;Size=$f.Length;SHA256=(Get-FileHash $f.FullName).Hash}
 }
}finally{$archive.Dispose()}
$rows|Export-Csv "$kit\Verification\source-files.csv" -NoTypeInformation -Encoding UTF8
[IO.Compression.ZipFile]::CreateFromDirectory($runtime,"$kit\$label-Clean.zip",[IO.Compression.CompressionLevel]::Optimal,$true)
$parent='K:\MoroAICraft-Releases\ZXMAK2-Redux\Milestones\0.106'
Copy-Item "$parent\ZXMAK2-Redux-0.106-Clean.zip" "$kit\Rollback"
Copy-Item "$parent\ZXMAK2-Redux-0.106-Source.zip" "$kit\Sources\Parent-v106-Source.zip"
Copy-Item "$task\evidence" "$kit\Verification\evidence" -Recurse
& "$source\tools\AudioV101\CheckRuntimeArchitecture.ps1" -Runtime $runtime *> "$kit\Verification\architecture.txt"
if(-not $?){throw 'Runtime architecture failed'}
@('PASS exact source allowlist: four production files', 'PASS runtime allowlist: EXE and three managed DLLs',
 'All other accepted managed/native DLLs, ROMS.PAK, boot.zip and configs are byte-identical.',
 'No mutable test state / own probe EXEs / user media in Clean.') | Out-File "$kit\Verification\source-audit.txt" -Encoding UTF8
Get-FileHash "$kit\$label-Clean.zip","$kit\Sources\$label-Source.zip" | Format-List | Out-File "$kit\Verification\SHA256.txt" -Encoding UTF8
Write-Output "Staged v107 kit; independent archive rebuild and guard publish/verify still required: $kit"
