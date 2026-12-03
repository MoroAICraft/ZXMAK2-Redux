$ErrorActionPreference='Stop'
$task='L:\MoroAICraft\ZXMAK2-Redux\tmp\audio-v103-20261124'
$dest="$task\source\tools\AudioV103"
foreach($name in 'LiveVmMinuteProbe.cs','RunNativeMinute.ps1'){Copy-Item "$PSScriptRoot\$name" "$dest\$name"}
$runs=@(
 @{Label='control';Runtime="$task\probes\native-r2-Time\runtime"},
 @{Label='early-publish';Runtime="$task\candidate\release"}
)
foreach($run in $runs){
 & "$dest\RunNativeMinute.ps1" -Runtime $run.Runtime -WorkDirectory "$task\probes\time-mainview-$($run.Label)" -SyncMode Time *> "$task\evidence\time-mainview-$($run.Label).txt"
 if(-not $?){throw "Failed native Time $($run.Label)"}
 Get-Content "$task\evidence\time-mainview-$($run.Label).txt" | Select-String 'MAINVIEW|SYNC=|METRIC Frames=|Underruns=|GuestOver20Ms=|SoundFailures='
}
