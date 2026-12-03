param([string]$Name='controls')
$ErrorActionPreference='Stop'
if($Name -notmatch '^[a-zA-Z0-9_-]+$'){throw 'Invalid name'}
$task='L:\MoroAICraft\ZXMAK2-Redux\tmp\audio-v106-20261202'
$out="$task\evidence\guest-$Name"
if(Test-Path $out){throw 'Preserve old results'}
New-Item -ItemType Directory -Path $out | Out-Null
$cases=@(
 @{Card='ay';Scenario='fxm';Backend='AYCHRV'},
 @{Card='ay';Scenario='pt3';Backend='AYCHRV'},
 @{Card='pair';Scenario='mod';Backend='ZxMultiSoundDevice'},
 @{Card='pair';Scenario='midi';Backend='MidiSynthRenderer'},
 @{Card='pair';Scenario='opl3';Backend='ZxOpl3Ur4qbpDevice'},
 @{Card='pair';Scenario='saa';Backend='TsFmSaa1099Renderer'},
 @{Card='tsfm';Scenario='saa0';Backend='TsFmSaa1099Renderer'},
 @{Card='extreme';Scenario='saa7';Backend='TsFmSaa1099Renderer'},
 @{Card='max';Scenario='saa';Backend='TsFmSaa1099Renderer'},
 @{Card='omni';Scenario='midi';Backend='ZxmMoonSoundDevice'},
 @{Card='moon';Scenario='midi';Backend='ZxmMoonSoundDevice'}
)
$rows=@()
foreach($case in $cases){
 foreach($variant in 'baseline','candidate'){
  & "$PSScriptRoot\RunNedo.ps1" -Variant $variant -Card $case.Card -Scenario $case.Scenario -Mode plain -HashIo -Name $Name -Frames 600 *> "$out\$variant-$($case.Card)-$($case.Scenario).txt"
  if(-not $?){throw 'Guest failed'}
 }
 $a=Get-Content "$task\evidence\nedo-baseline-$($case.Card)-$($case.Scenario)-$Name-plain\profile.txt"
 $b=Get-Content "$task\evidence\nedo-candidate-$($case.Card)-$($case.Scenario)-$Name-plain\profile.txt"
 $x=@($a|Where-Object {$_ -match '^(SOURCE_PCM|FINGERPRINT|CPU_STATE|PCM_RANGE|AUDIO_ACTIVITY)'})
 $y=@($b|Where-Object {$_ -match '^(SOURCE_PCM|FINGERPRINT|CPU_STATE|PCM_RANGE|AUDIO_ACTIVITY)'})
 if(-not $x -or (Compare-Object $x $y)){throw "Guest PCM/state/I/O differs: $($case.Card)/$($case.Scenario)"}
 $active=@($b|Where-Object {$_ -match "^PCM_RANGE source=\d+:$($case.Backend) .*varying=True"})
 $phase=@($b|Where-Object {$_ -match '^PROFILE mode=plain frames=600 clock='})
 $rows+=[pscustomobject]@{Card=$case.Card;Format=$case.Scenario;Exact=$true;IntendedBackendVarying=($active.Count -gt 0);Backend=$active -join ';';ObservedProfile=$phase -join ';'}
 $rows|Export-Csv "$out\results.csv" -NoTypeInformation -Encoding UTF8
 Write-Output "Exact $($case.Card)/$($case.Scenario); intended backend varying=$($active.Count -gt 0)"
}
Write-Output 'Silent/not-observed cases are NOT positive musical tests. Inspect raw source activity before classification.'
