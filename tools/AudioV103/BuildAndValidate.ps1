param([string]$Name='final')
$ErrorActionPreference='Stop'
if($Name -notmatch '^[a-zA-Z0-9_-]+$'){throw 'Unsafe name'}
$project='L:\MoroAICraft\ZXMAK2-Redux'
$task=Join-Path $project 'tmp\audio-v103-20261124'
$source=Join-Path $task 'source'
$candidate=Join-Path $task 'candidate\release'
$out=Join-Path $task "probes\validation-$Name"
if(Test-Path $out){throw 'Preserve previous evidence'}
Get-Content L:/MoroAICraft/_docs/WORK_RULES.md | Out-Null
$ws=Get-Content L:/MoroAICraft/_docs/workspace.json -Raw | ConvertFrom-Json
if($ws.projects.'ZXMAK2-Redux'.active -ne $project){throw 'Active workspace changed'}
Get-Content "$project\STATUS.md" -TotalCount 25 | Out-Null
& C:/Users/Moro/.local/bin/python3.12.exe L:/MoroAICraft/_tools/workspace_guard.py check ZXMAK2-Redux
if($LASTEXITCODE -ne 0){throw 'Guard failed'}
New-Item -ItemType Directory -Path $out | Out-Null
$build=Join-Path $task "build-$Name"
& "$source\tools\Build.ps1" -Output $build *> "$out\build.txt"
if(-not $?){throw 'Build failed'}
foreach($file in @('ZXMAK2.Hardware.dll','ZXMAK2.Engine.dll','ZXMAK2.Host.dll','ZXMAK2.Host.WinForms.dll')){
 Copy-Item -LiteralPath "$build\$file" -Destination "$candidate\Lib\Managed\$file"
}
Copy-Item -LiteralPath "$build\ZXMAK2.exe" -Destination "$candidate\ZXMAK2.exe"
$managed=Join-Path $candidate 'Lib\Managed'
$csc='C:\Windows\Microsoft.NET\Framework\v4.0.30319\csc.exe'
& $csc /nologo /optimize+ /platform:x86 "/out:$out\Arbiter.exe" "$PSScriptRoot\ArbiterSpecializationProbe.cs"
if($LASTEXITCODE -ne 0){throw 'Compile arbiter'}
& "$out\Arbiter.exe" $managed *> "$out\arbiter.txt"
if($LASTEXITCODE -ne 0){throw 'Arbiter differs'}
& $csc /nologo /optimize+ /platform:x86 "/out:$out\Memory.exe" "$source\tools\AudioV100\MemoryTimingDifferentialProbe.cs"
if($LASTEXITCODE -ne 0){throw 'Compile memory'}
foreach($variant in 'baseline','candidate'){
 & "$out\Memory.exe" "$task\$variant\release\Lib\Managed" all *> "$out\memory-$variant.txt"
 if($LASTEXITCODE -ne 0){throw "Memory failed $variant"}
}
if((Get-FileHash "$out\memory-baseline.txt").Hash -ne (Get-FileHash "$out\memory-candidate.txt").Hash){throw 'Memory differential differs'}
& "$PSScriptRoot\DacEventRun.ps1" -TaskRoot $task *> "$out\dac.txt"
if(-not $?){throw 'DAC failed'}
& "$source\tools\AudioV102\RunRegressions.ps1" -Runtime $candidate -WorkDirectory "$task\probes\cards-$Name" -Execute -ExpectedOmniHash F2C3D9FB3FB76D29BD83E4B973212E0EF9FBFA94BB091171159AD3ECE5B679FE -MoonServiceBinary "$project\tmp\audio-v102-20261123\probes\moonservice-fixture\MoonService.bin" *> "$out\cards.txt"
if(-not $?){throw 'Cards failed'}
& "$PSScriptRoot\RunSystemRegressions.ps1" -Name $Name *> "$out\system.txt"
if(-not $?){throw 'System failed'}
& "$source\tools\AudioV102\RunOutputRegressions.ps1" -BaselineSourceRoot "$project\tmp\audio-v102-20261123\source" -CandidateSourceRoot $source -BaselineRuntime "$task\baseline\release" -CandidateRuntime $candidate -OutputRoot "$task\probes\output-$Name" *> "$out\output.txt"
if(-not $?){throw 'Output failed'}
& "$source\tools\AudioV100\Diagnostics\RunDiagnostics.ps1" -Runtime $candidate -Source $source -Output "$task\probes\report-probe-$Name" *> "$out\diagnostics.txt"
if(-not $?){throw 'Diagnostics failed'}
$reportRuntime="$task\probes\report-probe-$Name"
& $csc /nologo /optimize+ /platform:x86 /r:System.Core.dll "/r:$managed\ZXMAK2.Host.dll" "/out:$reportRuntime\Histogram.exe" "$PSScriptRoot\HistogramProbe.cs"
if($LASTEXITCODE -ne 0){throw 'Histogram compile'}
Copy-Item "$candidate\Test.exe.config" "$reportRuntime\Histogram.exe.config"
& "$reportRuntime\Histogram.exe" *> "$out\histogram.txt"
if($LASTEXITCODE -ne 0){throw 'Histogram failed'}
Write-Output "PASS build, exact memory/DAC, 19 card suites, system, output, diagnostics: $out"
