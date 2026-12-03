param([string]$Name='final')
$ErrorActionPreference='Stop'
if($Name -notmatch '^[a-zA-Z0-9_-]+$'){throw 'Unsafe name'}
$task='L:\MoroAICraft\ZXMAK2-Redux\tmp\audio-v103-20261124'
$source=Join-Path $task 'source'
& "$PSScriptRoot\RunAlternating.ps1" -Name "$Name-fixed" -Pairs 5 -Frames 1500 -Card pair -Affinity '1' *> "$task\evidence\perf-$Name-fixed.txt"
if(-not $?){throw 'Performance failed'}
foreach($variant in 'baseline','candidate'){
 & "$PSScriptRoot\RunNedo.ps1" -Variant $variant -Card pair -Mode plain -Name "$Name-exact" -Frames 500 -HashIo *> "$task\evidence\exact-$variant-$Name.txt"
 if(-not $?){throw 'Nedo exact failed'}
 & "$PSScriptRoot\RunNedo.ps1" -Variant $variant -Card omni -Mode plain -Name "$Name-exact" -Frames 300 -HashIo *> "$task\evidence\exact-omni-$variant-$Name.txt"
 if(-not $?){throw 'Omni Nedo exact failed'}
 & "$PSScriptRoot\CardCostRun.ps1" -Variant $variant -Mode hash -Name "$Name-hash" -Frames 50 -Warmup 80 -Matrix full *> "$task\evidence\matrix-hash-$variant-$Name.txt"
 if(-not $?){throw 'Card hashes failed'}
 foreach($speed in 1,2){
  & "$PSScriptRoot\CardCostRun.ps1" -Variant $variant -Mode hash -Name "$Name-hash$speed" -Frames 30 -Warmup 40 -Matrix full -Speed $speed -CaseFilter '^(none|ay|pair|omni),' *> "$task\evidence\matrix-hash$speed-$variant-$Name.txt"
  if(-not $?){throw 'Clock hashes failed'}
 }
}
foreach($card in 'pair','omni'){
 $a=Get-Content "$task\evidence\nedo-baseline-$card-$Name-exact-plain\profile.txt" | Where-Object {$_ -match '^(FINGERPRINT|CPU_STATE|PCM_RANGE|SOURCE_PCM|AUDIO_ACTIVITY)'}
 $b=Get-Content "$task\evidence\nedo-candidate-$card-$Name-exact-plain\profile.txt" | Where-Object {$_ -match '^(FINGERPRINT|CPU_STATE|PCM_RANGE|SOURCE_PCM|AUDIO_ACTIVITY)'}
 if(-not $a -or (Compare-Object $a $b)){throw "Exact guest differs: $card"}
 Write-Output "EXACT NEDO PASS $card"
}
foreach($suffix in '','1','2'){
 $a="$task\probes\card-cost\baseline-$Name-hash$suffix-hash-evo"
 $b="$task\probes\card-cost\candidate-$Name-hash$suffix-hash-evo"
 $count=0
 foreach($file in Get-ChildItem $a -File -Filter '*.txt'){
  $x=Get-Content $file.FullName | Where-Object {$_ -match '^(STATE|PCM)'}
  $y=Get-Content (Join-Path $b $file.Name) | Where-Object {$_ -match '^(STATE|PCM)'}
  if(-not $x -or (Compare-Object $x $y)){throw "Matrix differs: $suffix/$($file.Name)"}
  $count++
 }
 Write-Output "EXACT MATRIX PASS clockSuffix=$suffix cases=$count"
}
& "$source\tools\AudioV99\RunTapeFullLoad.ps1" -Workspace $task -Python C:/Users/Moro/.local/bin/python3.12.exe *> "$task\evidence\tape-$Name.txt"
if(-not $?){throw 'Tape failed'}
$runtime="$task\candidate\release"
$refs=@(Get-ChildItem "$runtime\Lib\Managed" -Filter 'ZXMAK2*.dll' | ForEach-Object {'/r:'+$_.FullName})
& C:/Windows/Microsoft.NET/Framework/v4.0.30319/csc.exe /nologo /optimize+ /platform:x86 /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll "/out:$runtime\PerfVmProbe.exe" @refs "$source\tools\AudioV100\Diagnostics\PerfVmProbe.cs"
if($LASTEXITCODE -ne 0){throw 'Diagnostic overhead compile failed'}
Copy-Item "$runtime\Test.exe.config" "$runtime\PerfVmProbe.exe.config"
& "$runtime\PerfVmProbe.exe" 3000 5 *> "$task\evidence\diagnostic-overhead-$Name.txt"
if($LASTEXITCODE -ne 0){throw 'Diagnostic overhead test failed'}
# Copy these owned runner sources into the private snapshot so path guards
# resolve taskRoot correctly. Production runtime binaries are not modified.
$nativeTools="$source\tools\AudioV103"
New-Item -ItemType Directory -Path $nativeTools -Force | Out-Null
foreach($file in 'RunNativeMinute.ps1','LiveVmMinuteProbe.cs'){
 Copy-Item "$PSScriptRoot\$file" "$nativeTools\$file"
}
foreach($mode in 'Sound','Time'){
 & "$nativeTools\RunNativeMinute.ps1" -Runtime "$task\candidate\release" -WorkDirectory "$task\probes\native-$Name-$mode" -SyncMode $mode *> "$task\evidence\native-$Name-$mode.txt"
 if(-not $?){throw "Native failed: $mode"}
}
Write-Output 'PASS separate performance, PCM/state/matrix, full-ROM tape, native Sound/Time. Remote-PC acceptance still pending.'
