param([ValidateSet('baseline','candidate')][string]$Variant='candidate',[string]$Name='final')
$ErrorActionPreference='Stop'
if($Name -notmatch '^[a-zA-Z0-9_-]+$'){throw 'Unsafe name'}
$task='L:\MoroAICraft\ZXMAK2-Redux\tmp\audio-v104-20261126'
$session='ZXMAK2V104ClrRead';$base="$task\evidence\clr-$Variant-$Name"
if(Test-Path -LiteralPath "$base.etl"){throw 'Preserve previous trace'}
& logman create trace $session -p Microsoft-Windows-DotNETRuntime 0x1 5 -o "$base.etl" -ets *> "$base-start.txt"
if($LASTEXITCODE -ne 0){throw 'User CLR provider unavailable; no OS/security changes permitted'}
try {
 & "$PSScriptRoot\RunNedo.ps1" -Variant $Variant -Scenario midi -Mode perf -Name "clr-$Name" -Frames 500 *> "$base-probe.txt"
 if(-not $?){throw 'Guest capture failed'}
}finally{& logman stop $session -ets *> "$base-stop.txt"}
& tracerpt "$base.etl" -o "$base.xml" -of XML -y *> "$base-decode.txt"
if($LASTEXITCODE -ne 0){throw 'Trace decode failed'}
$log=Get-Content -LiteralPath "$task\evidence\nedo-$Variant-max-midi-clr-$Name-perf\profile.txt"
$marker=@($log | Where-Object {$_ -match '^MEASURE_BEGIN pid='})
if($marker.Count -ne 1){throw 'Missing process ID marker'}
$processId=[int][regex]::Match($marker[0],'pid=(\d+)').Groups[1].Value
& "$PSScriptRoot\SummarizeClr.ps1" -Xml "$base.xml" -ProcessId $processId -Output "$base-filtered.txt"
'Raw user-provider ETW can contain other process metadata: keep private, do not include raw trace/XML in user kit.'
