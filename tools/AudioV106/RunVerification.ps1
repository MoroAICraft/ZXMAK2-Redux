param([string]$Name='final',[switch]$SkipBuild,[switch]$ReuseSystem,[switch]$ResumeAfterCards)
$ErrorActionPreference='Stop'
if($Name -notmatch '^[a-zA-Z0-9_-]+$'){throw 'Unsafe name'}
$project='L:\MoroAICraft\ZXMAK2-Redux';$task="$project\tmp\audio-v106-20261202";$source="$task\source";$runtime="$task\candidate\release"
$out="$task\evidence\validation-$Name"
if((Test-Path -LiteralPath $out) -and -not $ResumeAfterCards){throw 'Preserve earlier verification'}
Get-Content L:/MoroAICraft/_docs/WORK_RULES.md | Out-Null
Get-Content L:/MoroAICraft/_docs/workspace.json | Out-Null
Get-Content "$project\STATUS.md" -TotalCount 45 | Out-Null
& C:/Users/Moro/.local/bin/python3.12.exe L:/MoroAICraft/_tools/workspace_guard.py check ZXMAK2-Redux
if($LASTEXITCODE -ne 0){throw 'Guard failed'}
if(-not $ResumeAfterCards){
New-Item -ItemType Directory -Path $out | Out-Null
if(-not $SkipBuild){
 & "$PSScriptRoot\BuildCandidate.ps1" -Name "verified-$Name" *> "$out\build.txt"
 if(-not $?){throw 'Build failed'}
}elseif((Get-Item "$runtime\ZXMAK2.exe").VersionInfo.FileVersion -ne '0.106.0.0'){throw 'Need final v105 build'}
$csc='C:\Windows\Microsoft.NET\Framework\v4.0.30319\csc.exe'
foreach($probe in 'ArbiterCompositionProbe','RomIdentityProbe'){
 & $csc /nologo /platform:x86 /optimize+ "/out:$out\$probe.exe" "$PSScriptRoot\$probe.cs"
 if($LASTEXITCODE -ne 0){throw 'Compile exact v105 probe failed'}
 & "$out\$probe.exe" "$runtime\Lib\Managed" *> "$out\$probe.txt"
 if($LASTEXITCODE -ne 0){throw "Exact v105 probe failed: $probe"}
}
foreach($variant in 'baseline','candidate'){
 $inputRuntime="$task\$variant\release"
 $refs=@(Get-ChildItem -LiteralPath "$inputRuntime\Lib\Managed" -Filter 'ZXMAK2*.dll' | ForEach-Object {'/r:'+$_.FullName})
 & $csc /nologo /platform:x86 /optimize+ /r:System.Drawing.dll /r:System.Windows.Forms.dll "/out:$inputRuntime\InputExactProbe.exe" @refs "$PSScriptRoot\InputExactProbe.cs"
 if($LASTEXITCODE -ne 0){throw 'Compile input probe'}
 Copy-Item -LiteralPath "$inputRuntime\Test.exe.config" -Destination "$inputRuntime\InputExactProbe.exe.config"
 Push-Location $inputRuntime
 try{& "$inputRuntime\InputExactProbe.exe" *> "$out\input-$variant.txt";if($LASTEXITCODE -ne 0){throw 'Input regression failed'}}finally{Pop-Location}
}
if((Get-FileHash "$out\input-baseline.txt").Hash -ne (Get-FileHash "$out\input-candidate.txt").Hash){throw 'Input transcripts differ'}
& $csc /nologo /platform:x86 /optimize+ "/out:$out\ClockScaleProbe.exe" "$PSScriptRoot\ClockScaleProbe.cs"
if($LASTEXITCODE -ne 0){throw 'Compile clock'}
& "$out\ClockScaleProbe.exe" "$runtime\Lib\Managed" *> "$out\clock.txt"
if($LASTEXITCODE -ne 0){throw 'Clock differs'}
& $csc /nologo /platform:x86 /optimize+ "/out:$out\Memory.exe" "$source\tools\AudioV100\MemoryTimingDifferentialProbe.cs"
if($LASTEXITCODE -ne 0){throw 'Compile memory'}
foreach($variant in 'baseline','candidate'){
 & "$out\Memory.exe" "$task\$variant\release\Lib\Managed" all *> "$out\memory-$variant.txt"
 if($LASTEXITCODE -ne 0){throw "Memory failed $variant"}
}
if((Get-FileHash "$out\memory-baseline.txt").Hash -ne (Get-FileHash "$out\memory-candidate.txt").Hash){throw 'Memory differs'}
& "$source\tools\AudioV102\RunRegressions.ps1" -Runtime $runtime -WorkDirectory "$task\probes\cards-$Name" -Execute -ExpectedOmniHash F2C3D9FB3FB76D29BD83E4B973212E0EF9FBFA94BB091171159AD3ECE5B679FE -MoonServiceBinary "$project\tmp\audio-v102-20261123\probes\moonservice-fixture\MoonService.bin" *> "$out\cards.txt"
if(-not $?){throw 'Card regressions failed'}
Write-Output 'PASS clock, memory, 19 card suites'
}else{
 if(-not(Select-String -LiteralPath "$task\evidence\verification-prebrand-console.txt" -SimpleMatch 'PASS clock, memory, 19 card suites')){throw 'Missing completed core/card receipt'}
 if((Get-Item "$runtime\ZXMAK2.exe").VersionInfo.FileVersion -ne '0.106.0.0'){throw 'Runtime changed'}
 Write-Output 'Resuming after recorded PASS clock, memory, 19 card suites; previous evidence retained.'
}
if($ReuseSystem){
 if(-not(Select-String -LiteralPath "$task\evidence\system-prebrand-console.txt" -SimpleMatch 'PASS 13 system probes plus 3 Test modes')){throw 'Missing system receipt'}
 Copy-Item "$task\evidence\system-prebrand-console.txt" "$out\system.txt"
}else{
 & "$PSScriptRoot\RunSystemRegressions.ps1" -Name $Name *> "$out\system.txt"
 if(-not $?){throw 'System regression failed'}
}
Write-Output 'PASS system probes'
& "$PSScriptRoot\RunTapeFullLoad.ps1" -Workspace $task -Python C:/Users/Moro/.local/bin/python3.12.exe *> "$out\tape-frozen.txt"
if(-not $?){throw 'Full tape regression failed'}
Write-Output 'PASS full ROM tape loading, traps off'
foreach($speed in 4,1,2){
 foreach($variant in 'baseline','candidate'){
  $params=@{Variant=$variant;Mode='hash';Name="$Name-$speed";Frames=40;Warmup=50;Matrix='full';Speed=$speed}
  if($speed -ne 4){$params.CaseFilter='^(none|ay|pair|omni),'}
  & "$PSScriptRoot\CardCostRun.ps1" @params *> "$out\matrix-$variant-$speed.txt"
  if(-not $?){throw 'Matrix failed'}
 }
 $a="$task\probes\card-cost\baseline-$Name-$speed-hash-evo";$b="$task\probes\card-cost\candidate-$Name-$speed-hash-evo";$count=0
 foreach($file in Get-ChildItem -LiteralPath $a -File -Filter '*.txt'){
  $x=Get-Content -LiteralPath $file.FullName | Where-Object {$_ -match '^(STATE|PCM)'}
  $y=Get-Content -LiteralPath (Join-Path $b $file.Name) | Where-Object {$_ -match '^(STATE|PCM)'}
  if(-not $x -or (Compare-Object $x $y)){throw "Matrix differs $speed $($file.Name)"};$count++
 }
 Write-Output "PASS exact matrix speed=$speed cases=$count"
}
& "$source\tools\AudioV102\RunOutputRegressions.ps1" -BaselineSourceRoot "$project\tmp\audio-v105-20261126\source-r2" -CandidateSourceRoot $source -BaselineRuntime "$task\baseline\release" -CandidateRuntime $runtime -OutputRoot "$task\probes\output-$Name" *> "$out\output.txt"
if(-not $?){throw 'Output regression failed'}
& "$source\tools\AudioV100\Diagnostics\RunDiagnostics.ps1" -Runtime $runtime -Source $source -Output "$task\probes\report-probe-$Name" *> "$out\diagnostics.txt"
if(-not $?){throw 'Diagnostic regression failed'}
Write-Output "PASS existing output, recovery, diagnostic report tests; $out"
