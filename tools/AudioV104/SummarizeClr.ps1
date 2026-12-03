param([Parameter(Mandatory=$true)][string]$Xml,[Parameter(Mandatory=$true)][int]$ProcessId,[Parameter(Mandatory=$true)][string]$Output)
$ErrorActionPreference='Stop'
if(Test-Path -LiteralPath $Output){throw 'Preserve prior result'}
$trace=[xml](Get-Content -LiteralPath $Xml -Raw)
$events=@($trace.Events.Event | Where-Object {[string]$_.System.Execution.ProcessID -eq [string]$ProcessId})
if(-not $events.Count){throw 'No events for selected process'}
$allocation=@($events | Where-Object {$_.UserData.GCAllocationTick_V3})
$pauses=New-Object 'System.Collections.Generic.List[double]'
$suspend=$null;$unpaired=0
foreach($event in $events){
 $id=[int]$event.System.EventID
 # SuspendEEStart -> RestartEEEnd. Includes suspension coordination and all
 # reasons, not just stop-the-world collection; boot and music both included.
 if($id -eq 9){if($null -ne $suspend){$unpaired++};$suspend=[DateTimeOffset]::Parse($event.System.TimeCreated.SystemTime)}
 if($id -eq 3){if($null -eq $suspend){$unpaired++;continue};$end=[DateTimeOffset]::Parse($event.System.TimeCreated.SystemTime);$ms=($end-$suspend).TotalMilliseconds;if($ms -ge 0){$pauses.Add($ms)}else{$unpaired++};$suspend=$null}
}
if($null -ne $suspend){$unpaired++}
$sorted=@($pauses | Sort-Object)
$lines=@("CLR filtered process=$ProcessId events=$($events.Count)",
 'Scope: entire traced probe lifetime incl boot; NOT just timed music segment. No system-wide attribution.',
 'AllocationTick counts are sampled allocation events, NOT exact object counts or byte totals.')
$lines += $allocation | Group-Object {[string]$_.UserData.GCAllocationTick_V3.TypeName} | Sort-Object Count -Descending | Select-Object -First 20 | ForEach-Object {"allocation_ticks=$($_.Count) type=$($_.Name)"}
$lines+="suspend_to_restart_pairs=$($pauses.Count) unpaired=$unpaired"
if($sorted.Count){$lines+="pause_total_ms=$(($pauses | Measure-Object -Sum).Sum) pause_p95_ms=$($sorted[[int][Math]::Ceiling(.95*$sorted.Count)-1]) pause_max_ms=$($sorted[-1])"}
$lines | Out-File -LiteralPath $Output -Encoding utf8
$lines
