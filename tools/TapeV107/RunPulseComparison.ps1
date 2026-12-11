param([string]$Label='')
$ErrorActionPreference='Stop'
if($Label -and $Label -notmatch '^[a-zA-Z0-9_-]+$'){throw 'Invalid label'}
$suffix=if($Label){'-'+$Label}else{''}
$task='L:\MoroAICraft\ZXMAK2-Redux\tmp\tape-v107-20261211'
foreach($variant in @('baseline','candidate')) {
 if($variant -eq 'baseline'){$input=(Get-ChildItem "$task\baseline" -Directory | Select-Object -First 1).FullName}else{$input="$task\candidate\release"}
 $runtime="$task\pulse-$variant$suffix"
 if(Test-Path $runtime){throw 'Preserve pulse evidence'}
 New-Item -ItemType Directory $runtime | Out-Null
 foreach($dir in @('Lib','Config','Resources')){Copy-Item -LiteralPath "$input\$dir" -Destination $runtime -Recurse}
 foreach($file in @('ROMS.PAK','boot.zip','Test.exe.config')){Copy-Item "$input\$file" $runtime}
 $refs=@(Get-ChildItem "$runtime\Lib\Managed" -Filter 'ZXMAK2*.dll' | ForEach-Object {'/r:'+$_.FullName})
 & 'C:\Windows\Microsoft.NET\Framework\v4.0.30319\csc.exe' /nologo /optimize+ /platform:x86 /r:System.Drawing.dll /r:System.Windows.Forms.dll "/out:$runtime\TapeFullLoadProbe.exe" @refs "$task\source\tools\AudioV106\TapeFullLoadProbe.cs" "$task\source\src\PortableBootstrap.cs"
 if($LASTEXITCODE -ne 0){throw 'Pulse probe compile failed'}
 Copy-Item "$runtime\Test.exe.config" "$runtime\TapeFullLoadProbe.exe.config"
 foreach($profile in @('ZX Spectrum 48','ZX-Evo BSconf')) {
  $label=if($profile -eq 'ZX Spectrum 48'){'spectrum48'}else{'evo48'}
  $output="$task\evidence\pulse-$variant-$label$suffix";New-Item -ItemType Directory $output | Out-Null
  $previousPath=$env:PATH; Push-Location $runtime
  try{
   $env:PATH="$runtime\Lib\Native;"+$env:PATH
   & "$runtime\TapeFullLoadProbe.exe" $profile $output *> "$output\run.txt"
   $code=$LASTEXITCODE; Get-Content "$output\run.txt"
   if($code -ne 0){throw "Full pulse test failed: $variant $profile"}
  }finally{Pop-Location;$env:PATH=$previousPath}
 }
}
foreach($label in @('spectrum48','evo48')) {
 $old=Get-Content "$task\evidence\pulse-baseline-$label$suffix\run.txt"
 $new=Get-Content "$task\evidence\pulse-candidate-$label$suffix\run.txt"
 foreach($prefix in @('BOOT ','PAYLOAD ','IOHASH ')) {
  $a=@($old | Where-Object { $_.StartsWith($prefix) }); $b=@($new | Where-Object { $_.StartsWith($prefix) })
  if($a.Count -ne 1 -or $b.Count -ne 1 -or $a[0] -cne $b[0]){throw "Pulse comparison mismatch: $label $prefix"}
 }
 $pattern='^RESULT marker=([0-9A-F]+) frames=([0-9]+) emulated_tacts=([0-9]+) '
 $a=@($old | Where-Object {$_ -match $pattern});$b=@($new | Where-Object {$_ -match $pattern})
 if($a.Count -ne 1 -or $b.Count -ne 1 -or [regex]::Match($a[0],$pattern).Value -cne [regex]::Match($b[0],$pattern).Value){throw "CPU/tact comparison mismatch: $label"}
 Write-Output "PASS $label baseline/candidate exact tape payload, PCM, I/O, frame count and emulated tacts"
}
