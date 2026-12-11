$ErrorActionPreference='Stop'
$task='L:\MoroAICraft\ZXMAK2-Redux\tmp\tape-v107-20261211'
$runtime="$task\candidate\release"; $source="$task\source"
$refs=@(Get-ChildItem "$runtime\Lib\Managed" -Filter 'ZXMAK2*.dll' | ForEach-Object {'/r:'+$_.FullName})
$probes=[ordered]@{
 KeyboardRouting='tools\BaseConfInputAudioTest\KeyboardRoutingProbe.cs'
 PrintScreenNmi='tools\BaseConfInputAudioTest\PrintScreenNmiProbe.cs'
 TapeClock='tools\BaseConfInputAudioTest\TapeClockProbe-B40.cs'
}
foreach($entry in $probes.GetEnumerator()) {
 & 'C:\Windows\Microsoft.NET\Framework\v4.0.30319\csc.exe' /nologo /optimize+ /platform:x86 /r:System.Drawing.dll /r:System.Windows.Forms.dll "/out:$runtime\$($entry.Key).exe" @refs "$source\$($entry.Value)" *> "$task\evidence\$($entry.Key)-compile.txt"
 if($LASTEXITCODE -ne 0){throw "Compile failed: $($entry.Key)"}
 Copy-Item "$runtime\Test.exe.config" "$runtime\$($entry.Key).exe.config" -Force
}
$previousPath=$env:PATH; Push-Location $runtime
try {
 $env:PATH="$runtime\Lib\Native;"+$env:PATH
 foreach($entry in $probes.GetEnumerator()) {
  & "$runtime\$($entry.Key).exe" *> "$task\evidence\$($entry.Key)-final.txt"
  $code=$LASTEXITCODE; Get-Content "$task\evidence\$($entry.Key)-final.txt" -Tail 4
  if($code -ne 0){throw "Failed: $($entry.Key)"}
 }
 foreach($mode in @('/multisound','/multisoundmax','/omnisound','/moonsound','/master-volume')) {
  & "$runtime\Test.exe" $mode *> "$task\evidence\test-$($mode.Substring(1)).txt"
  $code=$LASTEXITCODE; Get-Content "$task\evidence\test-$($mode.Substring(1)).txt" -Tail 3
  if($code -ne 0){throw "Failed: Test $mode"}
 }
}finally{Pop-Location;$env:PATH=$previousPath}
Write-Output 'PASS focused input/tape and inherited audio regression tests'
