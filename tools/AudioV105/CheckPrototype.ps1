param([Parameter(Mandatory=$true)][ValidatePattern('^[a-zA-Z0-9_-]+$')][string]$Name)
$ErrorActionPreference='Stop'
$task='L:\MoroAICraft\ZXMAK2-Redux\tmp\audio-v105-20261126';$out="$task\evidence\check-$Name"
if(Test-Path -LiteralPath $out){throw 'Preserve earlier evidence'}
New-Item -ItemType Directory -Path $out | Out-Null
$csc='C:\Windows\Microsoft.NET\Framework\v4.0.30319\csc.exe'
& $csc /nologo /platform:x86 /optimize+ "/out:$out\Arbiter.exe" "$PSScriptRoot\ArbiterCompositionProbe.cs"
if($LASTEXITCODE -ne 0){throw 'Compile arbiter failed'}
& "$out\Arbiter.exe" "$task\candidate\release\Lib\Managed" *> "$out\arbiter.txt"
if($LASTEXITCODE -ne 0){throw 'Arbiter differs'}
& $csc /nologo /platform:x86 /optimize+ "/out:$out\Memory.exe" "$task\source\tools\AudioV100\MemoryTimingDifferentialProbe.cs"
if($LASTEXITCODE -ne 0){throw 'Compile memory failed'}
foreach($variant in 'baseline','candidate'){
 & "$out\Memory.exe" "$task\$variant\release\Lib\Managed" all *> "$out\memory-$variant.txt"
 if($LASTEXITCODE -ne 0){throw 'Memory failed'}
}
if((Get-FileHash "$out\memory-baseline.txt").Hash -ne (Get-FileHash "$out\memory-candidate.txt").Hash){throw 'Memory differs'}
Write-Output 'PASS composed arbiter and complete memory differential tests'
foreach($variant in 'baseline','candidate'){
 & "$PSScriptRoot\RunNedo.ps1" -Variant $variant -Scenario mod -Mode plain -HashIo -Name $Name -Frames 600 *> "$out\guest-$variant.txt"
 if(-not $?){throw 'Real guest failed'}
}
$a=Get-Content "$task\evidence\nedo-baseline-max-mod-$Name-plain\profile.txt" | Where-Object {$_ -match '^(SOURCE_PCM|FINGERPRINT|CPU_STATE|PCM_RANGE|AUDIO_ACTIVITY)'}
$b=Get-Content "$task\evidence\nedo-candidate-max-mod-$Name-plain\profile.txt" | Where-Object {$_ -match '^(SOURCE_PCM|FINGERPRINT|CPU_STATE|PCM_RANGE|AUDIO_ACTIVITY)'}
if(-not $a -or (Compare-Object $a $b)){throw 'Real guest differs'}
Write-Output 'PASS real Max MOD/GS exact PCM/CPU/RAM/I/O/tacts'
& "$PSScriptRoot\RunAlternating.ps1" -Name $Name -Pairs 3 -Frames 1000 -Scenario mod *> "$out\perf.txt"
if(-not $?){throw 'Performance comparison failed'}
Get-Content "$out\perf.txt" -Tail 14
