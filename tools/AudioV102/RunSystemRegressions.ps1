param([Parameter(Mandatory=$true)][string]$Name)
$ErrorActionPreference='Stop'
if($Name -notmatch '^[a-zA-Z0-9_-]+$'){throw 'Unsafe run name'}
$task='L:\MoroAICraft\ZXMAK2-Redux\tmp\audio-v102-20261123'
$source=Join-Path $task 'source'
$out=Join-Path $task "probes\system-$Name"
if(Test-Path -LiteralPath $out){throw 'Preserve prior results; choose a new name'}
& 'C:\Users\Moro\.local\bin\python3.12.exe' 'L:\MoroAICraft\_tools\workspace_guard.py' check ZXMAK2-Redux
if($LASTEXITCODE -ne 0){throw 'Workspace guard failed'}
if((New-Object IO.DriveInfo('L:\')).AvailableFreeSpace -lt 6GB){throw 'Need 6 GiB for private full SD export tests'}
$runtime=Join-Path $out 'runtime';$logs=Join-Path $out 'logs'
New-Item -ItemType Directory -Path $runtime,$logs | Out-Null
$donor=Join-Path $task 'candidate\release'
foreach($name in @('Lib','Config','Resources','Test.exe','Test.exe.config','ROMS.PAK','boot.zip')){
 Copy-Item -LiteralPath (Join-Path $donor $name) -Destination (Join-Path $runtime $name) -Recurse
}
$temporary=Join-Path $runtime 'Data\Temp'
New-Item -ItemType Directory -Path $temporary -Force | Out-Null
$probes=[ordered]@{
 KeyboardRouting='tools\BaseConfInputAudioTest\KeyboardRoutingProbe.cs'
 PrintScreenNmiProbe='tools\BaseConfInputAudioTest\PrintScreenNmiProbe.cs'
 GoldenRenderer='tools\BaseConfVideoTest\GoldenRendererProbe-B40.cs'
 ContentionFloatingBus='tools\BaseConfVideoTest\ContentionFloatingBusProbe-B40.cs'
 InterruptNmi='tools\BaseConfInterruptTest\InterruptNmiProbe-B36.cs'
 NmiPrefix='tools\BaseConfInterruptTest\NmiPrefixProbe.cs'
 WaitPort='tools\BaseConfInterruptTest\WaitPortProbe-B37.cs'
 VideoTiming='tools\BaseConfVideoTest\VideoTimingProbe-B30.cs'
 TapeClock='tools\BaseConfInputAudioTest\TapeClockProbe-B40.cs'
 SdLifecycleProbe='tools\SdSessionTest\LifecycleProbe.cs'
 RefreshFolder='tools\SdSessionTest\RefreshProbe.cs'
 SdWriteProtocol='tools\SdWriteProtocolProbe.cs'
 PentEvoProfile='tools\BaseConfConfigTest\PentEvoProfileProbe.cs'
}
$managed=Join-Path $runtime 'Lib\Managed'
$refs=@(Get-ChildItem -LiteralPath $managed -Filter 'ZXMAK2*.dll' | ForEach-Object {'/r:'+$_.FullName})
foreach($entry in $probes.GetEnumerator()){
 & 'C:\Windows\Microsoft.NET\Framework\v4.0.30319\csc.exe' /nologo /platform:x86 /optimize+ /r:System.Windows.Forms.dll /r:System.Drawing.dll "/out:$runtime\$($entry.Key).exe" @refs (Join-Path $source $entry.Value) *> "$logs\$($entry.Key)-compile.txt"
 if($LASTEXITCODE -ne 0){throw "Compile failed: $($entry.Key)"}
 Copy-Item -LiteralPath "$runtime\Test.exe.config" -Destination "$runtime\$($entry.Key).exe.config"
}
$savedPath=$env:PATH;$savedTemp=$env:TEMP;$savedTmp=$env:TMP
Push-Location $runtime
try {
 $env:PATH="$runtime\Lib\Native;"+$savedPath;$env:TEMP=$temporary;$env:TMP=$temporary
 foreach($entry in $probes.GetEnumerator()){
  $probeArgs=@($managed)
  if($entry.Key -eq 'SdWriteProtocol'){$probeArgs=@("$managed\ZXMAK2.Hardware.Circuits.dll")}
  elseif($entry.Key -eq 'RefreshFolder'){$probeArgs=@($temporary)}
  elseif($entry.Key -in @('KeyboardRouting','PrintScreenNmiProbe','TapeClock','SdLifecycleProbe','PentEvoProfile')){$probeArgs=@()}
  & "$runtime\$($entry.Key).exe" @probeArgs *> "$logs\$($entry.Key).txt"
  if($LASTEXITCODE -ne 0){Get-Content -LiteralPath "$logs\$($entry.Key).txt" -Tail 15;throw "Failed $($entry.Key)"}
  Get-Content -LiteralPath "$logs\$($entry.Key).txt" -Tail 2
 }
 foreach($mode in @('/hostfoldersd','/master-volume','/evo-display')){
  & "$runtime\Test.exe" $mode *> "$logs\Test-$($mode.Substring(1)).txt"
  if($LASTEXITCODE -ne 0){throw "Test failed: $mode"}
  Get-Content -LiteralPath "$logs\Test-$($mode.Substring(1)).txt" -Tail 2
 }
} finally {Pop-Location;$env:PATH=$savedPath;$env:TEMP=$savedTemp;$env:TMP=$savedTmp}
Write-Output "PASS 13 system probes plus 3 Test modes; only own temporary fixtures. $logs"
