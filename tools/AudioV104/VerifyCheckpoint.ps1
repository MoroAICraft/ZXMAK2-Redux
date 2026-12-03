param([string]$Name='checked-r3')
$ErrorActionPreference='Stop'
if($Name -notmatch '^[a-zA-Z0-9_-]+$'){throw 'Unsafe name'}
$project='L:\MoroAICraft\ZXMAK2-Redux';$task="$project\tmp\audio-v104-20261126"
Get-Content L:/MoroAICraft/_docs/WORK_RULES.md | Out-Null
$ws=Get-Content L:/MoroAICraft/_docs/workspace.json -Raw | ConvertFrom-Json
Get-Content "$project\AGENTS.md" | Out-Null
Get-Content "$project\STATUS.md" -TotalCount 50 | Out-Null
if($ws.projects.'ZXMAK2-Redux'.active -ne $project){throw 'Workspace moved'}
& C:/Users/Moro/.local/bin/python3.12.exe L:/MoroAICraft/_tools/workspace_guard.py check ZXMAK2-Redux
if($LASTEXITCODE -ne 0){throw 'Guard failed'}
$checkpoint="$task\checkpoint-$Name";$out="$task\verify-checkpoint-$Name"
if(-not(Test-Path -LiteralPath "$checkpoint\CHECKPOINT_VERIFIED.txt")){throw 'Archive gate not complete'}
if(Test-Path -LiteralPath $out){throw 'Preserve previous verification'}
New-Item -ItemType Directory -Path $out | Out-Null
Add-Type -AssemblyName System.IO.Compression.FileSystem
foreach($kind in 'Source','Runtime'){
 $zip=[IO.Compression.ZipFile]::OpenRead("$checkpoint\v104-Internal-$kind.zip")
 try{
  $root=[IO.Path]::GetFullPath("$out\$kind")+'\'
  foreach($e in $zip.Entries){
   $target=[IO.Path]::GetFullPath((Join-Path $root $e.FullName))
   if(-not $target.StartsWith($root,[StringComparison]::OrdinalIgnoreCase)){throw 'Unsafe archive entry'}
  }
 }finally{$zip.Dispose()}
 [IO.Compression.ZipFile]::ExtractToDirectory("$checkpoint\v104-Internal-$kind.zip","$out\$kind")
 foreach($row in Import-Csv -LiteralPath "$checkpoint\$($kind.ToLowerInvariant())-files.csv"){
  if((Get-FileHash -LiteralPath (Join-Path "$out\$kind" $row.File)).Hash -ne $row.SHA256){throw 'Extracted bytes differ'}
 }
}
$source="$out\Source";$runtime="$out\Runtime"
& "$source\tools\Build.ps1" -Output "$out\build" *> "$out\build.txt"
if(-not $?){throw 'Independent build failed'}
foreach($f in Get-ChildItem -LiteralPath "$out\build" -Filter '*.dll'){
 $target="$runtime\Lib\Managed\$($f.Name)"
 if(Test-Path -LiteralPath $target){Copy-Item -LiteralPath $f.FullName -Destination $target}
}
Copy-Item -LiteralPath "$out\build\ZXMAK2.exe" -Destination "$runtime\ZXMAK2.exe"
& "$source\tools\AudioV101\CheckRuntimeArchitecture.ps1" -Runtime $runtime *> "$out\architecture.txt"
if(-not $?){throw 'Architecture failed'}
$csc='C:\Windows\Microsoft.NET\Framework\v4.0.30319\csc.exe'
& $csc /nologo /platform:x86 /optimize+ "/out:$out\ClockScaleProbe.exe" "$source\tools\AudioV104\ClockScaleProbe.cs"
if($LASTEXITCODE -ne 0){throw 'Compile clock failed'}
& "$out\ClockScaleProbe.exe" "$runtime\Lib\Managed" *> "$out\clock.txt"
if($LASTEXITCODE -ne 0){throw 'Clock failed'}
$refs=@(Get-ChildItem -LiteralPath "$runtime\Lib\Managed" -Filter 'ZXMAK2*.dll' | ForEach-Object {'/r:'+$_.FullName})
& $csc /nologo /platform:x86 /optimize+ /r:System.Drawing.dll /r:System.Windows.Forms.dll "/out:$runtime\InputExactProbe.exe" @refs "$source\tools\AudioV104\InputExactProbe.cs"
if($LASTEXITCODE -ne 0){throw 'Compile input failed'}
Copy-Item -LiteralPath "$runtime\Test.exe.config" -Destination "$runtime\InputExactProbe.exe.config"
Push-Location $runtime
try{& "$runtime\InputExactProbe.exe" *> "$out\input.txt";if($LASTEXITCODE -ne 0){throw 'Input failed'}}finally{Pop-Location}
if((Get-FileHash -LiteralPath "$out\input.txt").Hash -ne (Get-FileHash -LiteralPath "$task\evidence\validation-final\input-baseline.txt").Hash){throw 'Input differs'}
& "$source\tools\AudioV102\RunRegressions.ps1" -Runtime $runtime -WorkDirectory "$out\probes\cards" -Execute -ExpectedOmniHash F2C3D9FB3FB76D29BD83E4B973212E0EF9FBFA94BB091171159AD3ECE5B679FE -MoonServiceBinary "$project\tmp\audio-v102-20261123\probes\moonservice-fixture\MoonService.bin" *> "$out\cards.txt"
if(-not $?){throw 'Cards failed'}
Write-Output 'PASS independent source build, architecture, clock, input, 19 card suites'
& "$source\tools\AudioV100\Diagnostics\RunDiagnostics.ps1" -Runtime $runtime -Source $source -Output "$out\probes\report-probe" *> "$out\diagnostics.txt"
if(-not $?){throw 'Diagnostics failed'}
@('PASS independent extracted Source ZIP build; 0 errors.',
 'PASS extracted Source/Runtime SHA manifests; architecture gate before probes (37 EXE/DLL).',
 'PASS 204000 clock checks, exact tape/joystick transcript, 19 card suites, diagnostic suite.',
 'This is NOT a new release or the missing 30-minute musical GUI/remote-PC test.',
 "Evidence: $out") | Set-Content -LiteralPath "$checkpoint\REBUILD_VERIFIED.txt" -Encoding UTF8
Write-Output "PASS independent checkpoint rebuild: $out"
