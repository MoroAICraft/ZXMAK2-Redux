param([string]$Name='final')
$ErrorActionPreference='Stop'
if($Name -notmatch '^[a-zA-Z0-9_-]+$'){throw 'Unsafe name'}
$task='L:\MoroAICraft\ZXMAK2-Redux\tmp\audio-v103-20261124'
$source=Join-Path $task 'source'
$out=Join-Path $task "probes\source-diff-$Name"
if(Test-Path $out){throw 'Preserve prior source audit'}
New-Item -ItemType Directory $out | Out-Null
$parent='K:\MoroAICraft-Releases\ZXMAK2-Redux\Builds\v102-Audio-Performance-Test-20261123\Sources\ZXMAK2-Redux-v102-Test-Source.zip'
if((Get-FileHash $parent).Hash -ne '163540BF837A514AE25ADEEB8D5E7613E197AF2A73563FC46CA32EDF059156B6'){throw 'Parent archive changed'}
$expected=@(
 'src/ZXMAK2.Hardware/Evo/MemoryPentEvo.cs',
 'src/ZXMAK2.Hardware/SoundDeviceBase.cs',
 'src/ZXMAK2.Host/Services/AudioDiagnostics.cs',
 'src/ZXMAK2.Engine/VirtualMachine.cs',
 'src/ZXMAK2.Host.WinForms/Mdx/DirectSound.cs',
 'src/ZXMAK2.Host.WinForms/Services/AudioDiagnosticReport.cs',
 'src/ZXMAK2.Host.WinForms/Views/AudioDiagnosticsForm.cs',
 'src/ZXMAK2/Properties/AssemblyInfo.cs',
 'tools/AudioV100/Diagnostics/ReportProbe.cs',
 'tools/AudioV100/Diagnostics/HostInstrumentationProbe.cs')
$changed=@();$count=0
Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip=[IO.Compression.ZipFile]::OpenRead($parent)
try{
 foreach($entry in $zip.Entries){
  if($entry.FullName.EndsWith('/')){continue}
  $rel=$entry.FullName
  $current=Join-Path $source $rel
  if(!(Test-Path -LiteralPath $current -PathType Leaf)){throw "Source removed: $rel"}
  $stream=$entry.Open();$sha=[Security.Cryptography.SHA256]::Create()
  try{$a=[BitConverter]::ToString($sha.ComputeHash($stream)).Replace('-','')}finally{$stream.Dispose();$sha.Dispose()}
  $b=(Get-FileHash -LiteralPath $current).Hash
  if($a -ne $b){
   if($rel -notin $expected){throw "Unexpected source change: $rel"}
   $changed+=[pscustomobject]@{Path=$rel;V102=$a;V103=$b}
   $copy=Join-Path "$out\parent" $rel
   New-Item -ItemType Directory (Split-Path -Parent $copy) -Force | Out-Null
   [IO.Compression.ZipFileExtensions]::ExtractToFile($entry,$copy,$false)
   $patch=Join-Path $out ($rel.Replace('/','_')+'.diff')
   & git diff --no-index --text -- $copy $current > $patch
   if($LASTEXITCODE -gt 1){throw 'Diff failed'}
  }
  $count++
 }
}finally{$zip.Dispose()}
if($changed.Count -ne $expected.Count){throw 'Unexpected missing change'}
$changed | Export-Csv "$out\source-changes.csv" -NoTypeInformation -Encoding UTF8
Write-Output "PASS parent entries=$count existing changed files=$($changed.Count); 8 production + 2 tests. Native sources/payloads and HostService ordering unchanged. New AudioV103 tools reviewed separately."
