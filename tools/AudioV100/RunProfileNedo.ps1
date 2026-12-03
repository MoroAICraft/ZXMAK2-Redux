param(
 [Parameter(Mandatory=$true)][string]$Root,
 [string]$Variant='baseline',
 [ValidateSet('plain','sample')][string]$Mode='sample',
 [string]$Name='profile',
 [int]$Frames=300,
 [int]$Rounds=1,
 [string]$ReuseFixture,
 [switch]$HashIo,
 [switch]$FreezeInputs,
 [switch]$PrepareOnly,
 [string]$Python='C:\Users\Moro\.local\bin\python3.12.exe'
)
$ErrorActionPreference='Stop'
& $Python 'L:\MoroAICraft\_tools\workspace_guard.py' check ZXMAK2-Redux
if($LASTEXITCODE -ne 0){throw 'Workspace guard failed'}
$runtime=Join-Path $Root "$Variant\release"
$out=Join-Path $Root "profile\$Variant-$Name-$Mode"
if(Test-Path -LiteralPath $out){throw 'Preserve prior run; choose a new Name'}
New-Item -ItemType Directory -Path $out -Force | Out-Null
$fixtureSd=Join-Path $out 'sd'
if($ReuseFixture) {
 $allowed=(Resolve-Path -LiteralPath (Join-Path $Root 'profile')).Path.TrimEnd('\')+'\'
 $fixtureSd=(Resolve-Path -LiteralPath (Join-Path $ReuseFixture 'sd')).Path
 if(!$fixtureSd.StartsWith($allowed,[StringComparison]::OrdinalIgnoreCase)){throw 'Reuse is restricted to existing own profile fixtures'}
} else {
 Copy-Item -LiteralPath "$Root\seed" -Destination $fixtureSd -Recurse
 Copy-Item -LiteralPath "$Root\inputs\AllaTurca.fxm" -Destination "$fixtureSd\zzztrack.fxm"
}
if($FreezeInputs) {
 # Only this newly created disposable fixture is normalized. Real media and
 # the seed are untouched. Host-folder FAT exposes both timestamps to guests.
 $fixtureRoot=(Resolve-Path -LiteralPath $fixtureSd).Path
 $fixtureTime=[datetime]::new(2026,11,13,12,0,0)
 $items=@(Get-ChildItem -LiteralPath $fixtureRoot -Recurse -Force)
 foreach($item in $items){$item.CreationTime=$fixtureTime;$item.LastWriteTime=$fixtureTime}
 $folder=Get-Item -LiteralPath $fixtureRoot
 $folder.CreationTime=$fixtureTime;$folder.LastWriteTime=$fixtureTime
}
$profile=[xml](Get-Content -LiteralPath "$Root\profiles\ay.vmz" -Raw)
foreach($node in @($profile.SelectNodes('//Device'))) {
 if($node.GetAttribute('type') -eq 'ZXMAK2.Hardware.General.AYCHRV, ZXMAK2.Hardware'){
  $node.SetAttribute('type','ZXMAK2.Hardware.Evo.AYCHRV, ZXMAK2.Hardware')
 }
}
$profile.Save("$out\profile.vmz")
$refs=@(Get-ChildItem "$runtime\Lib\Managed" -Filter 'ZXMAK2*.dll' | ForEach-Object {'/r:'+$_.FullName})
& C:\Windows\Microsoft.NET\Framework\v4.0.30319\csc.exe /nologo /platform:x86 /optimize+ /r:System.Windows.Forms.dll /r:System.Drawing.dll "/out:$runtime\ProfileNedoProbe.exe" @refs "$PSScriptRoot\ProfileNedoProbe.cs"
if($LASTEXITCODE -ne 0){throw 'Compile failed'}
Copy-Item -LiteralPath "$runtime\Test.exe.config" -Destination "$runtime\ProfileNedoProbe.exe.config" -Force
if($PrepareOnly){Write-Output "Prepared $out";return}
$argsGuest=@("$out\profile.vmz",$fixtureSd,$out,'no-trace')
if($HashIo){$argsGuest+='iohash'}
if($FreezeInputs){$argsGuest+='frozen-inputs'}
$argsGuest+=@('key:D5','wait:300','key:F10','key:Return','gp','wait:120','key:Home','key:Return','key:End','key:Return','wait:300')
if($Rounds -lt 1 -or $Rounds -gt 10){throw 'Rounds must be 1..10'}
for($round=0;$round -lt $Rounds;$round++){$argsGuest+="profile:${Mode}:$Frames"}
$previousPath=$env:PATH
Push-Location $runtime
try {
 $env:PATH="$runtime\Lib\Native;"+$previousPath
 & "$runtime\ProfileNedoProbe.exe" @argsGuest *> "$out\profile.txt"
 $code=$LASTEXITCODE
 Get-Content -LiteralPath "$out\profile.txt" | Select-Object -Last 40
 if($code -ne 0){throw "Profile run failed $code"}
} finally {Pop-Location;$env:PATH=$previousPath}
