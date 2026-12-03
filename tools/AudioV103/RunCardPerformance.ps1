param([string]$Name='final', [int]$Pairs=3)
$ErrorActionPreference='Stop'
$task='L:\MoroAICraft\ZXMAK2-Redux\tmp\audio-v103-20261124'
$rows=@()
for($round=0;$round -lt $Pairs;$round++){
 $order=if($round%2 -eq 0){@('baseline','candidate')}else{@('candidate','baseline')}
 foreach($variant in $order){
  & "$PSScriptRoot\CardCostRun.ps1" -Variant $variant -Mode perf -Name "$Name-card-$round" -Frames 600 -Warmup 150 -Matrix small -Affinity '1' -CaseFilter '^(ay,psg|multi,all|omni,all|pair,all)' *> "$task\evidence\card-perf-$Name-$round-$variant.txt"
  if(-not $?){throw 'Card performance failed'}
  $dir="$task\probes\card-cost\$variant-$Name-card-$round-perf-evo"
  foreach($file in Get-ChildItem $dir -File -Filter '*.txt'){
   $line=Get-Content $file.FullName | Where-Object {$_ -like 'RESULT *'}
   $v=@{}
   foreach($match in [regex]::Matches($line,'(\w+)=([0-9.]+)')){$v[$match.Groups[1].Value]=[double]::Parse($match.Groups[2].Value,[Globalization.CultureInfo]::InvariantCulture)}
   $rows+=[pscustomobject]@{Pair=$round;Variant=$variant;Case=$file.BaseName;Mean=$v.mean_ms;P95=$v.p95;P99=$v.p99;Max=$v.max;Allocated=$v.allocated;Frames=600;CPU=$v.cpu_ms}
  }
 }
}
$rows | Export-Csv "$task\evidence\card-perf-$Name.csv" -NoTypeInformation -Encoding UTF8
$rows | Format-Table
Write-Output 'Synthetic whole-frame costs. GS idle ROM; not actual guest MOD playback.'
