param([Parameter(Mandatory)][string]$Output,[string]$Zig='zig')
$ErrorActionPreference='Stop'
$Output=[IO.Path]::GetFullPath($Output)
if(Test-Path -LiteralPath $Output){throw 'Use a new DLL path'}
if((& $Zig version) -ne '0.14.1'){throw 'Expected Zig 0.14.1'}
& $Zig cc -target x86-windows-gnu -mcpu=pentium4 -std=c11 -O2 -ffp-contract=off -fno-strict-aliasing -fwrapv -shared -s -o $Output "$PSScriptRoot/bridge.c" "$PSScriptRoot/bitmap.c" "$PSScriptRoot/ft_3d.c" "$PSScriptRoot/scene.c"
if($LASTEXITCODE -or !(Test-Path -LiteralPath $Output)){throw 'VDAC4 native build failed'}
Get-FileHash -LiteralPath $Output
