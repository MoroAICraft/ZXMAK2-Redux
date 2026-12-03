$ErrorActionPreference='Stop'
$task='L:\MoroAICraft\ZXMAK2-Redux\tmp\audio-v106-20261202'
function Number([string]$s){[double]::Parse($s.Replace(',','.'),[Globalization.CultureInfo]::InvariantCulture)}
function Median($values){$s=@($values|Sort-Object);if($s.Count%2){$s[[int][Math]::Floor($s.Count/2)]}else{($s[$s.Count/2-1]+$s[$s.Count/2])/2}}
$lines=@('v105 exact clean control vs v106 pre-ROM-branding candidate.',
 'Five alternating pairs,1500measured frames after identical guest startup per run.',
 'Whole guest/audio/mix elapsed cost. Headless: no GUI/DirectSound pacing or endpoint underruns.',
 'Affinity=one logical CPU on local powerful PC, NOT the remote i7-3540M or Win7.',
 'No slow runs discarded. Thread CPU reported separately. Other user applications were not stopped.',
 'Reduction is elapsed cost reduction, not fps increase. Do not extrapolate to all tracks/cards.')
foreach($case in @(@('pair','saa'),@('pair','mod'),@('pair','midi'),@('ay','fxm'))){
 $rows=Import-Csv "$task\evidence\perf-final105-$($case[0])-$($case[1]).csv"
 $a=@($rows|Where-Object Variant -eq baseline);$b=@($rows|Where-Object Variant -eq candidate)
 if($a.Count -ne 5 -or $b.Count -ne 5){throw 'Five complete pairs required'}
 $lines+="SCENARIO=$($case[0])/$($case[1])"
 foreach($m in 'Mean','P50','P95','P99','ThreadCpuMs','Allocation'){
  $x=Median @($a|ForEach-Object {Number $_.$m});$y=Median @($b|ForEach-Object {Number $_.$m})
  $lines+=('{0} baseline={1:F6} candidate={2:F6} reduction_percent={3:F3}' -f $m,$x,$y,(100*(1-$y/$x)))
 }
 $pairChanges=@(0..4|ForEach-Object {$i=$_;$x=Number ($a|Where-Object Pair -eq $i).Mean;$y=Number ($b|Where-Object Pair -eq $i).Mean;100*(1-$y/$x)})
 $lines+=('Paired_mean_cost_reduction median={0:F3}% min={1:F3}% max={2:F3}%' -f (Median $pairChanges),($pairChanges|Measure-Object -Minimum).Minimum,($pairChanges|Measure-Object -Maximum).Maximum)
 $lines+=('Worst_frame_ms baseline={0} candidate={1}' -f ($a|ForEach-Object {Number $_.Max}|Measure-Object -Maximum).Maximum,($b|ForEach-Object {Number $_.Max}|Measure-Object -Maximum).Maximum)
}
$lines
