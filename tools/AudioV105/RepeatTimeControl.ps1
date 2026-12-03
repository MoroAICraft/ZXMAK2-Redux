$ErrorActionPreference='Stop'
$task='L:\MoroAICraft\ZXMAK2-Redux\tmp\audio-v105-20261126'
# Run serially after other probes; do not run during musical GUI playback.
foreach($variant in 'baseline','candidate'){
 & "$task\source\tools\AudioV103\RunNativeMinute.ps1" -Runtime "$task\$variant\release" -WorkDirectory "$task\probes\native-Time-control-$variant" -SyncMode Time *> "$task\evidence\Time-control-$variant.txt"
 if(-not $?){throw "Native Time control failed: $variant"}
 Write-Output "VARIANT=$variant (baseline=v104)"
 Get-Content "$task\probes\native-Time-control-$variant\logs\LiveVmMinuteProbe.txt" |
  Select-String '^METRIC (Frames|SoundFramesConsumed|SoundUnderruns|SoundFailures|SoundWaitTimeouts|SoundNotificationTimeouts)='
}
