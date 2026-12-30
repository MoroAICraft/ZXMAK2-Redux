param([Parameter(Mandatory=$true)][string]$Zig,
      [Parameter(Mandatory=$true)][string]$Output,
      [switch]$Scalar)
$ErrorActionPreference='Stop'
if(-not [IO.Path]::IsPathRooted($Output)){throw 'Use an absolute new output directory'}
if(Test-Path -LiteralPath $Output){throw 'Preserve previous output; choose a new directory'}
$version=& $Zig version
if($version -ne '0.15.2'){throw "Recipe validated with Zig 0.15.2, not $version"}
$core=Join-Path $PSScriptRoot $(if($Scalar){'ScalarReference'}else{'Core'})
$files=@('SAAAmp.cpp','SAAConfig.cpp','SAADevice.cpp','SAAEnv.cpp','SAAFreq.cpp','SAAImpl.cpp','SAANoise.cpp','SAASndC.cpp','minIni/minIni.c') | ForEach-Object {Join-Path "$core\src" $_}
New-Item -ItemType Directory -Path $Output | Out-Null
$old=$env:ZIG_GLOBAL_CACHE_DIR
try {
 $env:ZIG_GLOBAL_CACHE_DIR=Join-Path $Output 'cache'
 & $Zig c++ -target x86-windows.win7-gnu -shared -O2 -std=c++14 -ffp-contract=off -DWIN32 -DNDEBUG -DWIN32_LEAN_AND_MEAN -DUNICODE -D_UNICODE "-I$core\include" "-I$core\src" -x c++ @files -x none "$PSScriptRoot\SAASound.def" -o "$Output\SAASound.dll" *> "$Output\build.txt"
 if($LASTEXITCODE -ne 0){throw "Native build failed; see $Output\build.txt"}
}finally{$env:ZIG_GLOBAL_CACHE_DIR=$old}
Get-FileHash -LiteralPath "$Output\SAASound.dll"
