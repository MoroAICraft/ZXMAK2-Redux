param([string]$Name='final', [int]$Pairs=5, [int]$Frames=1000,
 [ValidateSet('pair','ay','omni')][string]$Card='pair', [string]$Affinity='')
$ErrorActionPreference='Stop'
if($Name -notmatch '^[a-zA-Z0-9_-]+$' -or $Pairs -lt 2 -or $Pairs -gt 7) { throw 'Invalid run specification' }
$task='L:\MoroAICraft\ZXMAK2-Redux\tmp\audio-v103-20261124'
$summary="$task\evidence\perf-$Name-$Card.csv"
if(Test-Path -LiteralPath $summary) { throw 'Preserve prior result' }
$rows=@()
for($i=0;$i -lt $Pairs;$i++) {
 $order=if($i % 2 -eq 0){@('baseline','candidate')}else{@('candidate','baseline')}
 foreach($variant in $order) {
  $run="$Name-$i"
  & "$PSScriptRoot\RunNedo.ps1" -Variant $variant -Card $Card -Mode perf -Name $run -Frames $Frames -Affinity $Affinity
  if(-not $?) { throw 'Run failed' }
  $log=Get-Content -LiteralPath "$task\evidence\nedo-$variant-$Card-$run-perf\profile.txt"
  $line=@($log | Where-Object {$_ -like 'PER_FRAME *'})
  if($line.Count -ne 1){throw 'Expected one measured segment'}
  $fields=@{}
  foreach($match in [regex]::Matches($line[0],'(\w+)=([0-9.]+)')){$fields[$match.Groups[1].Value]=[double]::Parse($match.Groups[2].Value,[Globalization.CultureInfo]::InvariantCulture)}
  $rows += [pscustomobject]@{Pair=$i;Variant=$variant;Frames=$Frames;Mean=$fields.mean_ms;P50=$fields.p50_ms;P95=$fields.p95_ms;P99=$fields.p99_ms;Max=$fields.max_ms;ThreadCpuMs=$fields.thread_cpu_ms;Allocation=$fields.allocated_per_frame;Affinity=$Affinity}
  $rows | Export-Csv -LiteralPath $summary -NoTypeInformation -Encoding UTF8
 }
}
$rows | Format-Table -AutoSize
Write-Output 'Uninstrumented headless complete guest+audio+mix measurement. No UI/DirectSound. Do not run concurrently with other tests/builds.'
