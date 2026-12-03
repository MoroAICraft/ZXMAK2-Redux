param([Parameter(Mandatory=$true)][string]$TaskRoot,[string[]]$Variants=@('base','hoist','block','rom4','block-rom4'),[switch]$NoTests)
$ErrorActionPreference='Stop'
$task=(Resolve-Path -LiteralPath $TaskRoot).Path
$projectRoot=(Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '../..')).Path
if(-not $task.StartsWith((Join-Path $projectRoot 'tmp')+[IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase)){throw 'Task must be under project tmp'}
$probeSource=(Resolve-Path -LiteralPath (Join-Path $PSScriptRoot 'MemoryIdleProbe.cs')).Path
$oldProbe=(Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '../AudioV100/MemoryTimingDifferentialProbe.cs')).Path
$sourceRoot=Join-Path $task 'source/src/ZXMAK2.Hardware'
$out=Join-Path $task 'probes/memory'
$runtime=Join-Path $task 'candidate/release/Lib/Managed'
[xml]$project=Get-Content -LiteralPath (Join-Path $sourceRoot 'ZXMAK2.Hardware.csproj') -Raw
$items=$project.Project.ItemGroup
$sources=@($items.Compile | Where-Object {$_ -and $_.Include} | ForEach-Object {Join-Path $sourceRoot $_.Include})
$refs=@($items.Reference | Where-Object {$_ -and $_.Include} | ForEach-Object {if($_.HintPath){'/r:'+(Join-Path $sourceRoot $_.HintPath)}else{'/r:'+ $_.Include+'.dll'}})
$refs+=@($items.ProjectReference | Where-Object {$_ -and $_.Name} | ForEach-Object {'/r:'+(Join-Path $runtime ($_.Name+'.dll'))})
$resources=@($items.EmbeddedResource | Where-Object {$_ -and $_.Include} | ForEach-Object {'/resource:'+(Join-Path $sourceRoot $_.Include)+','+$_.LogicalName})
& C:/Windows/Microsoft.NET/Framework/v4.0.30319/csc.exe /nologo /optimize+ /platform:x86 "/out:$out/MemoryIdleProbe.exe" $probeSource
if($LASTEXITCODE -ne 0){throw 'Idle probe compile failed'}
& C:/Windows/Microsoft.NET/Framework/v4.0.30319/csc.exe /nologo /optimize+ /platform:x86 "/out:$out/MemoryTimingDifferentialProbe.exe" $oldProbe
if($LASTEXITCODE -ne 0){throw 'Old differential probe compile failed'}
foreach($variant in $Variants){
  if($variant -notin @('base','hoist','block','rom4','block-rom4','hoist-rom4')){throw 'Unknown private prototype'}
  $dir=Join-Path $out $variant
  New-Item -ItemType Directory -Path $dir -Force | Out-Null
  Get-ChildItem -LiteralPath $runtime -Filter '*.dll' | Copy-Item -Destination $dir
  $variantSource=Join-Path $out "source/Memory-$variant.cs"
  $variantSources=@($sources | ForEach-Object {if([IO.Path]::GetFileName($_) -eq 'MemoryPentEvo.cs'){$variantSource}else{$_}})
  & C:/Windows/Microsoft.NET/Framework/v4.0.30319/csc.exe /nologo /optimize+ /unsafe+ /define:TRACE /target:library /platform:anycpu "/out:$dir/ZXMAK2.Hardware.dll" @refs @resources @variantSources 2>&1 | Tee-Object -FilePath "$out/compile-$variant.txt"
  if($LASTEXITCODE -ne 0){throw "Hardware compile failed: $variant"}
  if(-not $NoTests){
    & "$out/MemoryIdleProbe.exe" $dir correctness 2>&1 | Tee-Object -FilePath "$out/idle-$variant.txt"
    if($LASTEXITCODE -ne 0){throw "Idle correctness failed: $variant"}
    & "$out/MemoryTimingDifferentialProbe.exe" $dir all 2>&1 | Tee-Object -FilePath "$out/differential-$variant.txt"
    if($LASTEXITCODE -ne 0){throw "Differential correctness failed: $variant"}
  }
}
Write-Output "PRIVATE PROTOTYPES: $out; no candidate source or shared runtime has been changed."
