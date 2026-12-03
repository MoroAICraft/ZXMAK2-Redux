param([string]$Series='final-v103')
$ErrorActionPreference='Stop'
$task='L:\MoroAICraft\ZXMAK2-Redux\tmp\audio-v105-20261126'
if($Series -notmatch '^[a-zA-Z0-9_-]+$'){throw 'Unsafe series'}
function Number([string]$s){[double]::Parse($s.Replace(',','.'),[Globalization.CultureInfo]::InvariantCulture)}
function Median($values){$s=@($values | Sort-Object);if($s.Count%2){$s[[int]($s.Count/2-.5)]}else{($s[$s.Count/2-1]+$s[$s.Count/2])/2}}
$lines=@('Whole guest/audio/mix; no UI/DirectSound. Affinity one logical CPU; not an i7-3540M simulation.',
 'Baseline v103; candidate v105. Median across alternating paired 2000-frame runs. No filtering out slow runs. Percent is elapsed cost reduction, not fps gain.')
foreach($scenario in 'mod','midi','opl3'){
 $rows=Import-Csv -LiteralPath "$task\evidence\perf-$Series-max-$scenario.csv"
 $a=@($rows | Where-Object Variant -eq baseline);$b=@($rows | Where-Object Variant -eq candidate)
 if($a.Count -ne $b.Count -or $a.Count -lt 3){throw 'Incomplete paired series'}
 $lines+="SCENARIO=$scenario pairs=$($a.Count)"
 foreach($metric in 'Mean','P50','P95','P99','ThreadCpuMs','Allocation'){
  $x=Median @($a | ForEach-Object {Number $_.$metric});$y=Median @($b | ForEach-Object {Number $_.$metric})
  $lines+=('{0} baseline={1:F6} candidate={2:F6} reduction_percent={3:F3}' -f $metric,$x,$y,(100*(1-$y/$x)))
 }
 $x=($a|ForEach-Object {Number $_.Max}|Measure-Object -Maximum).Maximum
 $y=($b|ForEach-Object {Number $_.Max}|Measure-Object -Maximum).Maximum
 $lines+="Worst_frame_ms baseline=$x candidate=$y"
}
$lines
