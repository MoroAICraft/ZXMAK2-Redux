$ErrorActionPreference='Stop'
$task='L:\MoroAICraft\ZXMAK2-Redux\tmp\audio-v106-20261202'
$gui="$task\gui-test";$out="$task\evidence\gui-diagnostics.txt"
if(Test-Path $out){throw 'Preserve existing GUI diagnostic analysis'}
Add-Type -AssemblyName System.IO.Compression.FileSystem
$modules=@{}
foreach($file in Get-ChildItem $gui -Recurse -File){
 if($file.Extension -in @('.dll','.exe') -and $file.FullName -notlike '*\TestMedia\*'){$modules[$file.Name]=(Get-FileHash $file.FullName).Hash}
}
$lines=@('Actual ordinary-GUI v106 diagnostics, not headless; local powerful PC only.',
 'GUI build precedes final report Parent-label correction. All other functional binaries unchanged.')
$reports=@(Get-ChildItem "$gui\Data\Logs\AudioDiagnostics" -Recurse -File -Filter '*.zip')
if($reports.Count -ne 2){throw 'Expected exactly two deliberate GUI reports'}
foreach($report in $reports){
 $zip=[IO.Compression.ZipFile]::OpenRead($report.FullName)
 try{
  $reader=[IO.StreamReader]::new($zip.GetEntry('Summary.txt').Open())
  try{$summary=$reader.ReadToEnd()}finally{$reader.Dispose()}
  $lines+='ZIP '+$report.Name+' SHA256 '+(Get-FileHash $report.FullName).Hash
  $matches=[regex]::Matches($summary,'(?m)^([A-Za-z0-9._-]+\.(?:dll|exe))=([A-F0-9]{64})\r?$')
  if($matches.Count -lt 22){throw 'Missing loaded module hashes'}
  foreach($m in $matches){if($modules[$m.Groups[1].Value] -ne $m.Groups[2].Value){throw 'GUI module mismatch'}}
  $lines+="PASS all $($matches.Count) reported module SHA256 match the GUI runtime."
  foreach($key in 'SoundUnderruns','SoundFailures','SoundRecoveries','SoundWaitTimeouts','SoundNotificationTimeouts','SoundPoolDrops','SoundUnsafeSkips','SoundUnavailable','GuestOver20Ms'){
   $m=[regex]::Match($summary,"(?m)^$key=(\d+)\r?$");if(-not $m.Success -or $m.Groups[1].Value -ne '0'){throw "Unexpected GUI metric $key"};$lines+="$key=0"
  }
  $seconds=[double]([regex]::Match($summary,'Measured seconds: ([0-9.]+)').Groups[1].Value)
  $frames=[double]([regex]::Match($summary,'(?m)^Frames=(\d+)').Groups[1].Value)
  $ticks=[double]([regex]::Match($summary,'(?m)^GuestWorkTicks=(\d+)').Groups[1].Value)
  $frequency=[double]([regex]::Match($summary,'Stopwatch frequency: (\d+)').Groups[1].Value)
  if($seconds -lt 59 -or $frames -lt 2900){throw 'Incomplete minute'}
  $lines+=("Seconds={0}; Frames={1}; FPS={2:F4}; GuestWorkMeanMs={3:F6}" -f $seconds,$frames,($frames/$seconds),($ticks*1000/$frequency/$frames))
 }
 finally{$zip.Dispose()}
}
$lines+='PASS two actual GUI diagnostic minutes; zero recorded underruns/errors, not a remote-PC guarantee.'
$lines|Set-Content $out -Encoding UTF8
$lines
