param([Parameter(Mandatory=$true)][string]$OutputDir,[string]$Rustc="rustc.exe")
$ErrorActionPreference='Stop'
$OutputDir=[IO.Path]::GetFullPath($OutputDir)
$Rustc=(Get-Command $Rustc -CommandType Application).Source
$rustInfo=& $Rustc -vV
if(!($rustInfo -match '^host: x86_64-pc-windows-gnu$') -or !($rustInfo -match '^release: 1.101.0$')){
    throw 'Expected Rust 1.101.0 x86_64-pc-windows-gnu'
}
[IO.Directory]::CreateDirectory($OutputDir)|Out-Null
$flags=@('--edition=2021','-O','-C','panic=abort','--remap-path-prefix',"$PSScriptRoot=.",'--out-dir',$OutputDir)
Push-Location -LiteralPath $PSScriptRoot
try {
    & $Rustc @flags --crate-name emu_core --crate-type rlib emu-core/src/lib.rs
    if($LASTEXITCODE){throw 'emu-core failed'}
    & $Rustc @flags --crate-name xtensa_lx7 --crate-type rlib xtensa-lx7/src/lib.rs --extern "emu_core=$OutputDir/libemu_core.rlib"
    if($LASTEXITCODE){throw 'xtensa-lx7 failed'}
    & $Rustc @flags --crate-name Vdac4LX7 -C overflow-checks=yes -C strip=symbols -C 'link-arg=-Wl,--no-insert-timestamp' --extern "xtensa_lx7=$OutputDir/libxtensa_lx7.rlib" -L $OutputDir main.rs
    if($LASTEXITCODE){throw 'worker failed'}
    Get-FileHash -LiteralPath "$OutputDir/Vdac4LX7.exe"
} finally { Pop-Location }
