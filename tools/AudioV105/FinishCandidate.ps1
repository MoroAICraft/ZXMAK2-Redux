param([string]$Name='metadata-final',[switch]$SkipBuild)
$ErrorActionPreference='Stop'
if($Name -notmatch '^[a-zA-Z0-9_-]+$'){throw 'Unsafe run name'}
$project='L:\MoroAICraft\ZXMAK2-Redux';$task="$project\tmp\audio-v105-20261126"
$source="$task\source";$runtime="$task\candidate\release";$out="$task\evidence\$Name"
if(Test-Path -LiteralPath $out){throw 'Preserve previous finalization'}
if(Get-Process NedoProfileProbe -ErrorAction SilentlyContinue){throw 'Wait for benchmarks to stop before building'}
if(Get-CimInstance Win32_Process | Where-Object { $_.Name -eq 'ZXMAK2.exe' -and $_.ExecutablePath -like "$task\*" }){throw 'Wait for private GUI to stop'}
New-Item -ItemType Directory -Path $out | Out-Null
if(-not $SkipBuild){
 & "$PSScriptRoot\BuildCandidate.ps1" -Name $Name *> "$out\build.txt"
 if(-not $?){throw 'Final build failed'}
}elseif((Get-Item "$runtime\ZXMAK2.exe").VersionInfo.FileVersion -ne '0.105.0.0'){throw 'Need final v105 build'}
& "$project\tools\AudioV101\CheckRuntimeArchitecture.ps1" -Runtime $runtime *> "$out\architecture.txt"
if(-not $?){throw 'Architecture failed'}
& "$source\tools\AudioV100\Diagnostics\RunDiagnostics.ps1" -Runtime $runtime -Source $source -Output "$task\probes\report-probe-$Name" *> "$out\diagnostics.txt"
if(-not $?){throw 'Final report regression failed'}
foreach($scenario in 'mod','midi','opl3'){
 foreach($variant in 'baseline','candidate'){
  & "$PSScriptRoot\RunNedo.ps1" -Variant $variant -Scenario $scenario -Mode plain -HashIo -Name $Name -Frames 600 *> "$out\guest-$variant-$scenario.txt"
  if(-not $?){throw 'Final guest failed'}
 }
 $a=Get-Content "$task\evidence\nedo-baseline-max-$scenario-$Name-plain\profile.txt" | Where-Object {$_ -match '^(SOURCE_PCM|FINGERPRINT|CPU_STATE|PCM_RANGE|AUDIO_ACTIVITY)'}
 $b=Get-Content "$task\evidence\nedo-candidate-max-$scenario-$Name-plain\profile.txt" | Where-Object {$_ -match '^(SOURCE_PCM|FINGERPRINT|CPU_STATE|PCM_RANGE|AUDIO_ACTIVITY)'}
 if(-not $a -or (Compare-Object $a $b)){throw "Final guest state/PCM differ: $scenario"}
 Write-Output "PASS final real NedoOS/OmniPlayer Max $scenario PCM/state/I/O/tacts"
}
foreach($sync in 'Sound','Time'){
 & "$source\tools\AudioV103\RunNativeMinute.ps1" -Runtime $runtime -WorkDirectory "$task\probes\native-$Name-$sync" -SyncMode $sync *> "$out\native-$sync.txt"
 if(-not $?){throw "Native final $sync failed"}
 Write-Output "PASS native direct output $sync (built-in ROM; NOT musical GUI soak)"
}
Write-Output 'Final candidate checks complete; no release or user acceptance implied.'
