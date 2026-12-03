param([string]$Name='reference-zig', [string]$Source='reference-saa', [switch]$Audit, [switch]$Unicode, [string]$Target='x86-windows.win7-gnu')
$ErrorActionPreference='Stop'
$project='L:\MoroAICraft\ZXMAK2-Redux';$task="$project\tmp\audio-v106-20261202"
Get-Content L:/MoroAICraft/_docs/WORK_RULES.md | Out-Null
Get-Content L:/MoroAICraft/_docs/workspace.json | Out-Null
Get-Content "$project\STATUS.md" -TotalCount 30 | Out-Null
& C:/Users/Moro/.local/bin/python3.12.exe L:/MoroAICraft/_tools/workspace_guard.py check ZXMAK2-Redux
if($LASTEXITCODE -ne 0){throw 'Guard failed'}
if($Name -notmatch '^[a-z0-9-]+$' -or $Source -notmatch '^[a-z0-9-]+$'){throw 'Invalid name'}
$dest="$task\build-saa-$Name";$sourcePath="$task\$Source"
if(Test-Path $dest){throw 'Preserve old build'}
New-Item -ItemType Directory -Path $dest | Out-Null
$zig='C:\Users\Moro\.codex\tmp\omnisound-native-tools\zig-x86_64-windows-0.15.2\zig.exe'
$files=@('SAAAmp.cpp','SAAConfig.cpp','SAADevice.cpp','SAAEnv.cpp','SAAFreq.cpp','SAAImpl.cpp','SAANoise.cpp','SAASndC.cpp','minIni/minIni.c') | ForEach-Object {Join-Path "$sourcePath\src" $_}
if($Audit){$files+=Join-Path $PSScriptRoot 'SaaStateAudit.cpp'}
$unicodeFlags=@();if($Unicode){$unicodeFlags=@('-DUNICODE','-D_UNICODE')}
$oldCache=$env:ZIG_GLOBAL_CACHE_DIR
try {
 $env:ZIG_GLOBAL_CACHE_DIR="$task\zig-cache"
 & $zig c++ -target $Target -shared -O2 -std=c++14 -ffp-contract=off -DWIN32 -DNDEBUG -DWIN32_LEAN_AND_MEAN @unicodeFlags "-I$sourcePath\include" "-I$sourcePath\src" -x c++ @files -x none "$PSScriptRoot\SaaProbe.def" -o "$dest\SAASound.dll" *> "$task\evidence\build-saa-$Name.txt"
 if($LASTEXITCODE -ne 0){throw 'Zig native reference build failed'}
} finally {$env:ZIG_GLOBAL_CACHE_DIR=$oldCache}
Get-FileHash -LiteralPath "$dest\SAASound.dll"
