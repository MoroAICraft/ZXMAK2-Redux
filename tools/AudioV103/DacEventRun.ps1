param(
    [Parameter(Mandatory=$true)][string]$TaskRoot,
    [switch]$Benchmark
)
$ErrorActionPreference='Stop'
$probeSource=(Resolve-Path -LiteralPath (Join-Path $PSScriptRoot 'DacEventProbe.cs')).Path
$projectRoot=(Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '../..')).Path
$task=(Resolve-Path -LiteralPath $TaskRoot).Path
if(-not $task.StartsWith((Join-Path $projectRoot 'tmp')+[IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase)){throw 'Use an existing private task inside the project tmp directory'}
$runtime=Join-Path $task 'baseline/release'
$baseline=Join-Path $projectRoot 'tmp/audio-v102-20261123/source/src/ZXMAK2.Hardware/SoundDeviceBase.cs'
$candidate=Join-Path $task 'source/src/ZXMAK2.Hardware/SoundDeviceBase.cs'
$stamp=Get-Date -Format 'yyyyMMdd-HHmmss-ffff'
$out=Join-Path $task "probes/dac/$stamp"
New-Item -ItemType Directory -Path $out -Force | Out-Null
$refs=@(Get-ChildItem -LiteralPath (Join-Path $runtime 'Lib/Managed') -Filter 'ZXMAK2*.dll' | ForEach-Object {'/r:'+$_.FullName})
$refs+=('/r:'+(Join-Path $runtime 'Lib/Managed/log4net.dll'))
foreach($variant in 'baseline','candidate') {
    $source=if($variant -eq 'baseline'){$baseline}else{$candidate}
    & C:/Windows/Microsoft.NET/Framework/v4.0.30319/csc.exe /nologo /optimize+ /platform:x86 /nowarn:0436 /r:System.Drawing.dll /r:System.Windows.Forms.dll "/out:$out/$variant.exe" @refs $source $probeSource 2>&1 | Tee-Object -FilePath "$out/compile-$variant.txt"
    if($LASTEXITCODE -ne 0){throw "Compile failed: $variant"}
    & "$out/$variant.exe" correctness $runtime "$out/$variant.trace" candidate 2>&1 | Tee-Object -FilePath "$out/$variant.txt"
    if($LASTEXITCODE -ne 0){throw "Correctness failed: $variant"}
}
$a=(Get-FileHash -LiteralPath "$out/baseline.trace" -Algorithm SHA256).Hash
$b=(Get-FileHash -LiteralPath "$out/candidate.trace" -Algorithm SHA256).Hash
if($a -ne $b){throw "Differential mismatch: $a / $b; traces retained in $out"}
Write-Output "EXACT TRACE MATCH $a"
if($Benchmark) {
    # Caller must reserve the benchmark window: no concurrent builds/profilers.
    foreach($round in 0..4) {
        $order=if(($round%2)-eq 0){@('baseline','candidate')}else{@('candidate','baseline')}
        foreach($variant in $order) {
            & "$out/$variant.exe" bench $runtime "$out/bench-$round-$variant.csv" $variant 2>&1 | Tee-Object -FilePath "$out/bench-$round-$variant.txt"
            if($LASTEXITCODE -ne 0){throw "Benchmark failed: $variant"}
        }
    }
}
Write-Output "Evidence: $out"
