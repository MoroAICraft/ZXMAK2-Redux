$ErrorActionPreference='Stop'
$task='L:\MoroAICraft\ZXMAK2-Redux\tmp\audio-v105-20261126'
$rows=@(Import-Csv "$task\evidence\guest-controls\results.csv")
$omni=@($rows|Where-Object Card -eq 'omni')
if($omni.Count -ne 1){throw 'Expected one Omni observation'}
$trace=Get-Content "$task\evidence\nedo-candidate-omni-midi-controls-plain\profile.txt"
$active=@($trace|Where-Object {$_ -match '^PCM_RANGE source=\d+:ZxmMoonSoundDevice .*varying=True'})
if($active.Count -ne 1){throw 'Expected active MoonSound child in Omni configuration'}
$omni[0].MusicBackendVarying='True'
$omni[0].Backend=$active[0]
foreach($row in $rows){
 $log=Get-Content "$task\evidence\nedo-candidate-$($row.Card)-$($row.Format)-controls-plain\profile.txt"
 $phase=@($log|Where-Object {$_ -match '^PROFILE mode=plain frames=600 clock=([0-9.]+)'})
 if($phase.Count -ne 1 -or $phase[0] -notmatch ' clock=([0-9.]+) '){throw 'Measured clock not found'}
 $row|Add-Member NoteProperty MeasuredClock $Matches[1]
 $row|Add-Member NoteProperty RequestedClock $row.Clock
 $row.PSObject.Properties.Remove('Clock')
}
$rows|Export-Csv "$task\evidence\guest-controls\results-reviewed.csv" -NoTypeInformation -Encoding UTF8
@('Original results.csv preserved. Its Omni False was a test classification omission, not silent audio.',
  'OmniPlayer screen18 identifies YMF278B/OPL4 and MoonSound/OPL4 output.',
  'OmniSound composite owns a ZxmMoonSoundDevice child; its varying PCM and exact baseline match are present in the original trace.',
  'Reviewed CSV adds that observed child to expected musical backend; no product change or retest claim.',
  'RequestedClock 1/2 is NOT measured clock: NedoOS switches back to4. These real musical runs are14MHz, not3.5/7MHz.',
  '3.5/7MHz coverage is the separate synthetic exact card/machine matrix, not real NedoOS music.')|
 Set-Content "$task\evidence\guest-controls\classification-review.txt" -Encoding UTF8
$rows|Format-Table -AutoSize
