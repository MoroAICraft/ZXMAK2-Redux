$ErrorActionPreference='Stop'
$task='L:\MoroAICraft\ZXMAK2-Redux\tmp\audio-v105-20261126'
$out="$task\evidence\guest-controls"
if(Test-Path -LiteralPath $out){throw 'Preserve existing checks'}
New-Item -ItemType Directory -Path $out | Out-Null
$cases=@(
 @{Card='ay';Scenario='fxm';Clock=1;Backend='AYCHRV'},
 @{Card='ay';Scenario='pt3';Clock=2;Backend='AYCHRV'},
 @{Card='pair';Scenario='mod';Clock=4;Backend='ZxMultiSoundDevice'},
 @{Card='omni';Scenario='midi';Clock=4;Backend='(ZxOmniSoundDevice|MidiSynthRenderer|ZxmMoonSoundDevice)'},
 @{Card='moon';Scenario='midi';Clock=4;Backend='ZxmMoonSoundDevice'},
 @{Card='max';Scenario='saa';Clock=4;Backend='TsFmSaa1099Renderer'}
)
$rows=@()
foreach($case in $cases){
 $id="$($case.Card)-$($case.Scenario)-$($case.Clock)"
 foreach($variant in 'baseline','candidate'){
  & "$PSScriptRoot\RunNedo.ps1" -Variant $variant -Card $case.Card -Scenario $case.Scenario -Clock $case.Clock -Mode plain -HashIo -Name controls -Frames 600 *> "$out\$variant-$id.txt"
  if(-not $?){throw "Guest failed: $variant $id"}
 }
 $a=Get-Content "$task\evidence\nedo-baseline-$($case.Card)-$($case.Scenario)-controls-plain\profile.txt"
 $b=Get-Content "$task\evidence\nedo-candidate-$($case.Card)-$($case.Scenario)-controls-plain\profile.txt"
 $x=@($a|Where-Object {$_ -match '^(SOURCE_PCM|FINGERPRINT|CPU_STATE|PCM_RANGE|AUDIO_ACTIVITY)'})
 $y=@($b|Where-Object {$_ -match '^(SOURCE_PCM|FINGERPRINT|CPU_STATE|PCM_RANGE|AUDIO_ACTIVITY)'})
 if(-not $x -or (Compare-Object $x $y)){throw "Actual guest differs: $id"}
 $active=@($b|Where-Object {$_ -match "^PCM_RANGE source=\d+:$($case.Backend) .*varying=True"})
 $rows+=[pscustomobject]@{Card=$case.Card;Format=$case.Scenario;Clock=$case.Clock;Exact=$true;MusicBackendVarying=($active.Count -gt 0);Backend=$active -join ';'}
 $rows|Export-Csv -LiteralPath "$out\results.csv" -NoTypeInformation -Encoding UTF8
 Write-Output "Exact real guest $id; intended music backend varying=$($active.Count -gt 0)"
}
$rows|Format-Table -AutoSize
Write-Output 'Silent/not-observed backend is NOT a passed positive-music test; retained separately from exactness.'
