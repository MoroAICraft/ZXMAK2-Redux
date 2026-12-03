param(
 [Parameter(Mandatory=$true)][string]$Root,
 [string]$Python='C:\Users\Moro\.local\bin\python3.12.exe'
)
$ErrorActionPreference='Stop'
& $Python 'L:\MoroAICraft\_tools\workspace_guard.py' check ZXMAK2-Redux
if($LASTEXITCODE -ne 0){throw 'Workspace guard failed'}
$output=Join-Path $Root 'tape-functional'
if(Test-Path -LiteralPath $output){throw 'Preserve previous tape run; select a new root'}
New-Item -ItemType Directory -Path $output | Out-Null
foreach($variant in @('baseline','candidate')) {
 $runtime=Join-Path $Root "$variant\release"
 $refs=@(Get-ChildItem "$runtime\Lib\Managed" -Filter 'ZXMAK2*.dll' | ForEach-Object {'/r:'+$_.FullName})
 & C:\Windows\Microsoft.NET\Framework\v4.0.30319\csc.exe /nologo /platform:x86 /optimize+ /main:TapeFullLoadProbe /r:System.Windows.Forms.dll /r:System.Drawing.dll "/out:$runtime\TapeFullLoadProbe.exe" @refs "$Root\source\tools\AudioV99\TapeFullLoadProbe.cs" "$Root\source\src\PortableBootstrap.cs"
 if($LASTEXITCODE -ne 0){throw 'Compile failed'}
 Copy-Item -LiteralPath "$runtime\Test.exe.config" -Destination "$runtime\TapeFullLoadProbe.exe.config" -Force
 foreach($case in @(@{Name='spectrum48';Profile='ZX Spectrum 48'},@{Name='evo48';Profile='ZX-Evo BSconf'})) {
  $out=Join-Path $output "$variant-$($case.Name)"
  New-Item -ItemType Directory -Path $out | Out-Null
  $previousPath=$env:PATH
  Push-Location $runtime
  try {
   $env:PATH="$runtime\Lib\Native;"+$previousPath
   & "$runtime\TapeFullLoadProbe.exe" $case.Profile $out *> "$out\run.txt"
   $code=$LASTEXITCODE
   Get-Content -LiteralPath "$out\run.txt"
   if($code -ne 0){throw "Tape failed: $variant / $($case.Name)"}
  } finally {Pop-Location;$env:PATH=$previousPath}
 }
}
foreach($name in @('spectrum48','evo48')) {
 $a=Get-Content -LiteralPath "$output\baseline-$name\run.txt"
 $b=Get-Content -LiteralPath "$output\candidate-$name\run.txt"
 foreach($prefix in @('BOOT ','PAYLOAD ','IOHASH ')) {
  $aa=@($a|Where-Object {$_.StartsWith($prefix)})
  $bb=@($b|Where-Object {$_.StartsWith($prefix)})
  if($aa.Count -ne 1 -or $bb.Count -ne 1 -or $aa[0] -cne $bb[0]){throw "Mismatch $name / $prefix"}
 }
 $pattern='^RESULT marker=([0-9A-F]+) frames=([0-9]+) emulated_tacts=([0-9]+) '
 $aa=@($a|Where-Object {$_ -match $pattern});$bb=@($b|Where-Object {$_ -match $pattern})
 if($aa.Count -ne 1 -or $bb.Count -ne 1 -or [regex]::Match($aa[0],$pattern).Value -cne [regex]::Match($bb[0],$pattern).Value){throw "Timing mismatch: $name"}
 Write-Output "COMPARE PASS $name exact payload, PCM, I/O, frames and emulated tacts."
}
