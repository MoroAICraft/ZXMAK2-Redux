param([string]$Fixture='gui-test\TestMedia',[string]$RunName='autostart',[switch]$ManualLaunch)
$ErrorActionPreference='Stop'
$task='L:\MoroAICraft\ZXMAK2-Redux\tmp\audio-v105-20261126'
foreach($variant in 'baseline','candidate'){
 $runtime="$task\$variant\release"
 $out="$task\evidence\gui-$RunName-$variant"
 if(Test-Path -LiteralPath $out){throw 'Preserve evidence'}
 New-Item -ItemType Directory -Path $out|Out-Null
 $guestArgs=@("$task\gui-test\ZXMAK2.vmz","$task\$Fixture",$out,'no-trace','frozen-inputs','key:D5','wait:600')
 if($ManualLaunch){$guestArgs+=@('key:F10','key:Return','gp','wait:120')}
 $guestArgs+=@('key:Home','key:Return','key:End','key:Return','wait:300','profile:plain:120')
 $savedPath=$env:PATH
 Push-Location $runtime
 try{
  $env:PATH="$runtime\Lib\Native;"+$savedPath
  & "$runtime\NedoProfileProbe.exe" @guestArgs *> "$out\profile.txt"
  if($LASTEXITCODE -ne 0){throw 'Autostart diagnostic failed'}
 }finally{Pop-Location;$env:PATH=$savedPath}
 Write-Output "Recorded unchanged player autostart navigation: $variant"
}
