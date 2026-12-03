$ErrorActionPreference='Stop'
$task='L:\MoroAICraft\ZXMAK2-Redux\tmp\audio-v105-20261126'
$parent='L:\MoroAICraft\ZXMAK2-Redux\tmp\audio-v104-20261126\checkpoint-checked-r3'
$expected=@('src/ZXMAK2.Hardware/Evo/MemoryPentEvo.cs',
 'src/ZXMAK2.Host.WinForms/Services/AudioDiagnosticReport.cs',
 'src/ZXMAK2.Host.WinForms/Views/AudioDiagnosticsForm.cs',
 'src/ZXMAK2/Properties/AssemblyInfo.cs','tools/AudioV100/Diagnostics/ReportProbe.cs')
function HashStream($entry){$s=$entry.Open();$h=[Security.Cryptography.SHA256]::Create();try{[BitConverter]::ToString($h.ComputeHash($s)).Replace('-','')}finally{$h.Dispose();$s.Dispose()}}
Add-Type -AssemblyName System.IO.Compression.FileSystem
if((Get-FileHash "$parent\v104-Internal-Source.zip").Hash -ne '41767716DD1EE980F1F977AD149C929C7A98F2C933EC087825D3C8556A824E4A'){throw 'Parent source changed'}
$zip=[IO.Compression.ZipFile]::OpenRead("$parent\v104-Internal-Source.zip")
$changed=@();$original=@{}
try{
 foreach($e in $zip.Entries){
  if($e.FullName.EndsWith('/')){continue};$name=$e.FullName;$original[$name]=$true
  $file=Join-Path "$task\source" $name
  if(-not(Test-Path -LiteralPath $file -PathType Leaf)){throw "Missing source: $name"}
  $before=HashStream $e;$after=(Get-FileHash -LiteralPath $file).Hash
  if($before -ne $after){$changed+=[pscustomobject]@{File=$name;Parent=$before;Candidate=$after}}
 }
}finally{$zip.Dispose()}
if(Compare-Object ($expected|Sort-Object) @($changed.File|Sort-Object)){throw 'Unexpected source change scope'}
$changed|Export-Csv -LiteralPath "$task\evidence\source-changes-v104.csv" -NoTypeInformation -Encoding UTF8
$zip=[IO.Compression.ZipFile]::OpenRead("$parent\v104-Internal-Runtime.zip");$binaries=@()
try{
 foreach($e in $zip.Entries){
  if($e.FullName -notmatch '\.(dll|exe)$'){continue}
  $name=$e.FullName;$before=HashStream $e
  $after=(Get-FileHash -LiteralPath (Join-Path "$task\candidate\release" $name)).Hash
  if($name -like 'Lib/Native/*' -and $before -ne $after){throw "Native DLL changed: $name"}
  $binaries+=[pscustomobject]@{File=$name;Parent=$before;Candidate=$after;Changed=($before -ne $after)}
 }
}finally{$zip.Dispose()}
$binaries|Export-Csv -LiteralPath "$task\evidence\runtime-binaries-v104.csv" -NoTypeInformation -Encoding UTF8
Write-Output "PASS source allowlist: $($changed.Count) files including report test; all native DLL bytes unchanged"
$changed.File
