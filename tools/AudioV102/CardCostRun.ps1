param(
 [string]$Root='L:\MoroAICraft\ZXMAK2-Redux\tmp\audio-v102-20261123',
 [ValidateSet('baseline','candidate')][string]$Variant='baseline',
 [ValidateSet('perf','profile','hash')][string]$Mode='profile',
 [string]$Name='initial',
 [ValidateSet('small','full')][string]$Matrix='small',
 [int]$Frames=150, [int]$Warmup=100,
 [ValidateSet('spectrum48','evo')][string]$Machine='evo',
 [ValidateSet(1,2,4)][int]$Speed=4,
 [string]$Affinity='', [string]$CaseFilter='', [switch]$PrepareOnly
)
$ErrorActionPreference='Stop'
& 'C:\Users\Moro\.local\bin\python3.12.exe' 'L:\MoroAICraft\_tools\workspace_guard.py' check ZXMAK2-Redux
if($LASTEXITCODE -ne 0){throw 'Workspace guard failed'}
$resolvedRoot=(Resolve-Path -LiteralPath $Root).Path.TrimEnd('\')
$allowed='L:\MoroAICraft\ZXMAK2-Redux\tmp\audio-v102-20261123'
if($resolvedRoot -ne $allowed){throw 'This runner is restricted to the exact private v102 workspace'}
if($Name -notmatch '^[a-zA-Z0-9_-]+$'){throw 'Name must be a single safe component'}
$out=Join-Path $resolvedRoot "probes\card-cost\$Variant-$Name-$Mode-$Machine"
if(Test-Path -LiteralPath $out){throw 'Preserve earlier run; use a new Name'}
New-Item -ItemType Directory -Path $out | Out-Null
$runtime=Join-Path $out 'runtime'
Copy-Item -LiteralPath (Join-Path $resolvedRoot "$Variant\release") -Destination $runtime -Recurse
$refs=@(Get-ChildItem -LiteralPath "$runtime\Lib\Managed" -Filter 'ZXMAK2*.dll' | ForEach-Object {'/r:'+$_.FullName})
& 'C:\Windows\Microsoft.NET\Framework\v4.0.30319\csc.exe' /nologo /platform:x86 /optimize+ /r:System.Windows.Forms.dll /r:System.Drawing.dll "/out:$runtime\CardCostProbe.exe" @refs "$PSScriptRoot\CardCostProbe.cs" "$resolvedRoot\source\src\PortableBootstrap.cs"
if($LASTEXITCODE -ne 0){throw 'Compile failed'}
Copy-Item -LiteralPath "$runtime\Test.exe.config" -Destination "$runtime\CardCostProbe.exe.config"
$cases=@('none,idle,0,0','ay,idle,0,0','ay,psg,0,0','tsfm,idle,0,0','tsfm,all,0,1','multi,idle,0,0','multi,idle,1,0','multi,all,1,1','pair,idle,1,0','pair,all,1,1','omni,idle,0,0','omni,all,0,1')
if($Matrix -eq 'full'){
 $cases=@('none,idle,0,0','ay,idle,0,0','ay,psg,0,0')
 foreach($card in @('tsfm','multi','max','omni','extreme')){
  $cases+="$card,idle,0,0"; $cases+="$card,idle,0,1"; $cases+="$card,psg,0,0"; $cases+="$card,fm,0,0"; $cases+="$card,saa,0,1"; $cases+="$card,all,0,1"
  if($card -in @('multi','max')){$cases+="$card,idle,1,0";$cases+="$card,all,1,1"}
  if($card -in @('multi','max','omni')){$cases+="$card,midi,0,0"}
 }
 foreach($card in @('moon','opl3')){$cases+="$card,idle,0,0";$cases+="$card,opl,0,0"}
 $cases+=@('moon,pcm,0,0','moon,all,0,0','max,opl,0,0','omni,pcm,0,0','neogs,idle,0,0','pair,idle,0,0','pair,idle,1,0','pair,all,1,1')
}
if($CaseFilter){$cases=@($cases | Where-Object {$_ -match $CaseFilter})}
if(!$cases.Count){throw 'No cases selected'}
if($PrepareOnly){Write-Output "Prepared $runtime; selected $($cases.Count) cases";return}
$previousPath=$env:PATH; $previousAffinity=$env:ZXMAK2_BENCH_AFFINITY
Push-Location $runtime
try {
 $env:PATH="$runtime\Lib\Native;"+$previousPath; $env:ZXMAK2_BENCH_AFFINITY=$Affinity
 foreach($case in $cases){
  $parts=$case.Split(',');$log=Join-Path $out (($parts -join '-')+'.txt')
  & "$runtime\CardCostProbe.exe" @parts $Mode $Frames $Warmup $Machine $Speed *> $log
  if($LASTEXITCODE -ne 0){Get-Content -LiteralPath $log;throw "Case failed: $case"}
  Write-Output "DONE $case";Get-Content -LiteralPath $log | Select-String '^RESULT|^STATE'
 }
} finally {Pop-Location;$env:PATH=$previousPath;$env:ZXMAK2_BENCH_AFFINITY=$previousAffinity}
Write-Output "Results: $out"
