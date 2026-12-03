param(
 [string]$Variant='baseline',
 [ValidateSet('ay','tsfm','multi','max','moon','omni','opl3','pair','extreme')][string]$Card='ay',
 [ValidateSet('perf','plain','sample')][string]$Mode='perf',
 [Parameter(Mandatory=$true)][string]$Name,
 [int]$Frames=1000,
 [int]$Rounds=1,
 [int]$Clock=4,
 [string]$Affinity='',
 [switch]$HashIo,
 [switch]$PrepareOnly
)
$ErrorActionPreference='Stop'
$task='L:\MoroAICraft\ZXMAK2-Redux\tmp\audio-v103-20261124'
$old='L:\MoroAICraft\ZXMAK2-Redux\tmp\audio-v100-20261113'
if ($Variant -notmatch '^[a-z0-9-]+$' -or $Name -notmatch '^[a-zA-Z0-9_-]+$') { throw 'Unsafe run identifier' }
if ($Frames -lt 1 -or $Frames -gt 100000 -or $Rounds -lt 1 -or $Rounds -gt 7) { throw 'Invalid run length' }
if ($Clock -notin @(1,2,4)) { throw 'Clock multiplier must be 1,2,4' }
if ($Mode -eq 'perf' -and $HashIo) { throw 'Performance mode excludes I/O trace' }
$runtime=Join-Path $task "$Variant\release"
$out=Join-Path $task "evidence\nedo-$Variant-$Card-$Name-$Mode"
if (Test-Path -LiteralPath $out) { throw 'Output already exists; choose a new Name' }
if (-not (Test-Path -LiteralPath "$runtime\ZXMAK2.exe")) { throw 'Disposable runtime missing' }
$fixture=Join-Path $task 'nedo-fixture'
if (-not (Test-Path -LiteralPath $fixture)) {
 Copy-Item -LiteralPath "$old\seed" -Destination $fixture -Recurse
 Copy-Item -LiteralPath "$old\inputs\AllaTurca.fxm" -Destination "$fixture\zzztrack.fxm"
 $timestamp=[datetime]::new(2026,11,13,12,0,0)
 foreach($item in @(Get-ChildItem -LiteralPath $fixture -Recurse -Force)+(Get-Item -LiteralPath $fixture)) {
  $item.CreationTime=$timestamp; $item.LastWriteTime=$timestamp
 }
}
New-Item -ItemType Directory -Path $out | Out-Null
$profile=[xml](Get-Content -LiteralPath "$old\profiles\$Card.vmz" -Raw)
foreach ($node in @($profile.SelectNodes('//Device'))) {
 if ($node.GetAttribute('type') -eq 'ZXMAK2.Hardware.General.AYCHRV, ZXMAK2.Hardware') {
  $node.SetAttribute('type','ZXMAK2.Hardware.Evo.AYCHRV, ZXMAK2.Hardware')
 }
 # Reject working-media references; only our explicit SD fixture is mounted.
 foreach($attr in @($node.Attributes)) {
  if ($attr.Name -match '(?i)(path|image|drive|filename)$' -and $attr.Value -match '^[A-Za-z]:[\\/]') {
   throw "Unexpected external media in test profile: $($attr.Name)"
  }
 }
}
$profile.Save("$out\profile.vmz")
$refs=@(Get-ChildItem -LiteralPath "$runtime\Lib\Managed" -Filter 'ZXMAK2*.dll' | ForEach-Object {'/r:'+$_.FullName})
& 'C:\Windows\Microsoft.NET\Framework\v4.0.30319\csc.exe' /nologo /platform:x86 /optimize+ /r:System.Windows.Forms.dll /r:System.Drawing.dll "/out:$runtime\NedoProfileProbe.exe" @refs "$PSScriptRoot\NedoProfileProbe.cs"
if ($LASTEXITCODE -ne 0) { throw 'Probe compile failed' }
Copy-Item -LiteralPath "$runtime\Test.exe.config" -Destination "$runtime\NedoProfileProbe.exe.config" -Force
if ($PrepareOnly) { Write-Output "Prepared $out"; return }
$guestArgs=@("$out\profile.vmz",$fixture,$out,'no-trace','frozen-inputs')
if ($HashIo) { $guestArgs+='iohash' }
$guestArgs+=@('key:D5','wait:300','key:F10','key:Return','gp','wait:120','key:Home','key:Return','key:End','key:Return','wait:300',"clock:$Clock")
for ($round=0;$round -lt $Rounds;$round++) { $guestArgs+="profile:${Mode}:$Frames" }
$savedPath=$env:PATH;$savedAffinity=$env:ZXMAK2_BENCH_AFFINITY
Push-Location $runtime
try {
 $env:PATH="$runtime\Lib\Native;"+$savedPath
 $env:ZXMAK2_BENCH_AFFINITY=$Affinity
 & "$runtime\NedoProfileProbe.exe" @guestArgs *> "$out\profile.txt"
 $code=$LASTEXITCODE
 Get-Content -LiteralPath "$out\profile.txt" | Select-Object -Last 35
 if ($code -ne 0) { throw "Guest run failed: $code" }
} finally { Pop-Location; $env:PATH=$savedPath;$env:ZXMAK2_BENCH_AFFINITY=$savedAffinity }
