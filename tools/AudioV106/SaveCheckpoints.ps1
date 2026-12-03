param([string]$Name='checkpoints-r2')
$ErrorActionPreference='Stop'
$project='L:\MoroAICraft\ZXMAK2-Redux';$task="$project\tmp\audio-v106-20261202"
Get-Content L:/MoroAICraft/_docs/WORK_RULES.md|Out-Null
Get-Content L:/MoroAICraft/_docs/workspace.json|Out-Null
Get-Content "$project\STATUS.md" -TotalCount 70|Out-Null
& C:/Users/Moro/.local/bin/python3.12.exe L:/MoroAICraft/_tools/workspace_guard.py check ZXMAK2-Redux
if($LASTEXITCODE -ne 0){throw 'Guard failed'}
if($Name -notmatch '^checkpoints(-r[0-9]+)?$'){throw 'Invalid checkpoint name'}
$root="$task\$Name"
if(Test-Path $root){throw 'Preserve prior checkpoints'}
Add-Type -AssemblyName System.IO.Compression.FileSystem
foreach($stage in 'A','B'){
 $dir="$root\$stage";New-Item -ItemType Directory "$dir\SourceDelta\src\Libraries","$dir\RuntimeDelta\Lib\Native" -Force|Out-Null
 Copy-Item "$task\source\src\Libraries\SAASound" "$dir\SourceDelta\src\Libraries\SAASound" -Recurse
 Copy-Item "$task\source\src\Libraries\SAASound\SAASound.dll" "$dir\RuntimeDelta\Lib\Native"
 if($stage -eq 'B'){
  foreach($rel in 'src/ZXMAK2.Host/Tools/KeyBinding.cs','src/ZXMAK2.Host/Tools/KeyMultiCondition.cs','src/ZXMAK2.Hardware/Evo/ZxMultiSoundDevice.cs'){
   $target=Join-Path "$dir\SourceDelta" $rel;New-Item -ItemType Directory (Split-Path $target -Parent) -Force|Out-Null
   Copy-Item (Join-Path "$task\source" $rel) $target
  }
  New-Item -ItemType Directory "$dir\RuntimeDelta\Lib\Managed"|Out-Null
  foreach($name in 'ZXMAK2.Host.dll','ZXMAK2.Hardware.dll'){Copy-Item "$task\common\release\Lib\Managed\$name" "$dir\RuntimeDelta\Lib\Managed"}
 }
 @('INTERNAL CHECKPOINT ONLY, not a released/accepted installation.',
   "Stage=$stage. A=exact SAA; B=A plus keyboard array loops and GS local IRQ phase.",
   'Reconstruct on a NEW copy of the exact parent v105 source/runtime, overlay the matching delta.',
   'Parent Source SHA256 E506851E42F7EABE5AB075E157E0F770B2A61BA3D588DDFDE4AE0BDBADC6EA13',
   'Parent Clean SHA256 91D037C62F29262BA3A2267F2874AEDED6FFB716ADCBCA6F96D6FD6E720CB8A2',
   'No Redux ROM/About/version changes in this checkpoint; inherited numeric version is105.',
   'Source and binaries are fixed by files.csv. Rollback: reconstruct the parent, not a mixed DLL installation.'
 )|Set-Content "$dir\README.txt" -Encoding UTF8
 $rows=@(Get-ChildItem $dir -Recurse -File|ForEach-Object {[pscustomobject]@{File=$_.FullName.Substring($dir.Length+1);SHA256=(Get-FileHash $_.FullName).Hash;Size=$_.Length}})
 $rows|Export-Csv "$dir\files.csv" -NoTypeInformation -Encoding UTF8
 [IO.Compression.ZipFile]::CreateFromDirectory($dir,"$root\Checkpoint-$stage.zip")
}
Get-FileHash "$root\Checkpoint-A.zip","$root\Checkpoint-B.zip"
