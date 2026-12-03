$ErrorActionPreference='Stop'
$task='L:\MoroAICraft\ZXMAK2-Redux\tmp\audio-v106-20261202'
$rows=@(Import-Csv "$task\evidence\guest-controls1\results.csv")
if($rows.Count -ne 11){throw 'Controls incomplete'}
$positive=0
foreach($row in $rows){
 $a=Get-Content "$task\evidence\nedo-baseline-$($row.Card)-$($row.Format)-controls1-plain\profile.txt"
 $b=Get-Content "$task\evidence\nedo-candidate-$($row.Card)-$($row.Format)-controls1-plain\profile.txt"
 $x=@($a|Where-Object {$_ -match '^(SOURCE_PCM|FINGERPRINT|CPU_STATE|PCM_RANGE|AUDIO_ACTIVITY)'})
 $y=@($b|Where-Object {$_ -match '^(SOURCE_PCM|FINGERPRINT|CPU_STATE|PCM_RANGE|AUDIO_ACTIVITY)'})
 if(-not $x -or (Compare-Object $x $y)){throw 'Identity differs'}
 if($row.Card -eq 'extreme'){
  if($b -match '^PCM_RANGE source=\d+:TsFmSaa1099Renderer .*varying=True'){throw 'Review unexpected Extreme result'}
  'LIMITATION extreme/saa7: exact baseline/candidate, but SAA silent in both; OmniPlayer141 selected TSFM (18.png). Not counted as positive SAA music. Card-specific synthetic tests passed separately.'
 }elseif($row.Format -eq 'opl3'){
  $found=@($b|Where-Object {$_ -match '^PCM_RANGE source=\d+:ZxOpl3Ur4qbpDevice .*varying=True'})
  if($found.Count -ne 1){throw 'OPL3 source not active'}
  'PASS pair/opl3: actual source ZxOpl3Ur4qbpDevice active; initial report classifier used incorrect short type name. Raw test unchanged.';$positive++
 }else{
  if($row.IntendedBackendVarying -ne 'True'){throw 'Missing expected musical source'}
  "PASS $($row.Card)/$($row.Format): exact PCM/CPU/RAM/I/O and intended source varies.";$positive++
 }
}
$a=Get-Content "$task\evidence\nedo-baseline-pair-saa7-extra-saa7-plain\profile.txt"
$b=Get-Content "$task\evidence\nedo-candidate-pair-saa7-extra-saa7-plain\profile.txt"
$x=@($a|Where-Object {$_ -match '^(SOURCE_PCM|FINGERPRINT|CPU_STATE|PCM_RANGE|AUDIO_ACTIVITY)'})
$y=@($b|Where-Object {$_ -match '^(SOURCE_PCM|FINGERPRINT|CPU_STATE|PCM_RANGE|AUDIO_ACTIVITY)'})
if(-not $x -or (Compare-Object $x $y)){throw 'Extra SAA7 identity differs'}
if(-not ($b -match '^PCM_RANGE source=\d+:TsFmSaa1099Renderer .*varying=True')){throw 'Extra SAA7 source not active'}
$positive++
"PASS pair/saa7 MUSIC007.SAA: exact PCM/CPU/RAM/I/O, SAA source active. Positive musical cases=$positive."
'All measured real guest cases restored clock4 (14MHz); 3.5/7MHz claims refer only to synthetic matrix.'
