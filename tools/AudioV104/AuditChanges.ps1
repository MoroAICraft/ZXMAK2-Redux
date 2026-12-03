$ErrorActionPreference='Stop'
$task='L:\MoroAICraft\ZXMAK2-Redux\tmp\audio-v104-20261126'
$parent='K:\MoroAICraft-Releases\ZXMAK2-Redux\Builds\v103-Audio-Performance-Test-20261124'
$expected=@('src/ZXMAK2.Engine/BusManager.cs','src/ZXMAK2.Hardware/General/TapeDevice.cs',
 'src/ZXMAK2.Host/Entities/JoystickInput.cs','src/ZXMAK2.Host.Presentation/MainViewModel.cs',
 'src/ZXMAK2.Host.WinForms/Services/AudioDiagnosticReport.cs','src/ZXMAK2.Host.WinForms/Views/AudioDiagnosticsForm.cs',
 'src/ZXMAK2/Properties/AssemblyInfo.cs','tools/AudioV100/Diagnostics/ReportProbe.cs')
function HashStream($entry){$s=$entry.Open();$h=[Security.Cryptography.SHA256]::Create();try{[BitConverter]::ToString($h.ComputeHash($s)).Replace('-','')}finally{$h.Dispose();$s.Dispose()}}
Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip=[IO.Compression.ZipFile]::OpenRead("$parent\Sources\ZXMAK2-Redux-v103-Test-Source.zip")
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
$changed|Export-Csv -LiteralPath "$task\evidence\source-changes-v103.csv" -NoTypeInformation -Encoding UTF8
$zip=[IO.Compression.ZipFile]::OpenRead("$parent\ZXMAK2-Redux-v103-Audio-Performance-Test-Clean.zip")
$binaries=@()
try{
 foreach($e in $zip.Entries){
  if($e.FullName -notmatch '\.(dll|exe)$'){continue}
  $name=$e.FullName.Substring('ZXMAK2-Redux-v103-Audio-Performance-Test/'.Length)
  $before=HashStream $e;$after=(Get-FileHash -LiteralPath (Join-Path "$task\candidate\release" $name)).Hash
  if($name -like 'Lib/Native/*' -and $before -ne $after){throw "Native DLL changed: $name"}
  $binaries+=[pscustomobject]@{File=$name;Parent=$before;Candidate=$after;Changed=($before -ne $after)}
 }
}finally{$zip.Dispose()}
$binaries|Export-Csv -LiteralPath "$task\evidence\runtime-binaries-v103.csv" -NoTypeInformation -Encoding UTF8
Write-Output "PASS exact source change allowlist: $($changed.Count) files, including test; native DLL bytes unchanged"
Write-Output "Runtime original whitelist: $($binaries.Count) EXE/DLL, changed=$(@($binaries|Where-Object Changed).Count)"
$changed.File
