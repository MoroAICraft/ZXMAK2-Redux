# Rebuild a NEW disposable Clean copy. Keep the unpacked sources separate from it.
param(
    [Parameter(Mandatory)][string]$Runtime,
    [Parameter(Mandatory)][string]$Output,
    [Parameter(Mandatory)][string]$Worker,
    [Parameter(Mandatory)][int]$Version
)
$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
$Runtime = (Resolve-Path -LiteralPath $Runtime).Path
$Worker = (Resolve-Path -LiteralPath $Worker).Path
$Output = [IO.Path]::GetFullPath($Output)
if(Test-Path -LiteralPath $Output){throw 'Use a new empty output path.'}
if((Test-Path -LiteralPath "$Runtime/TestMedia") -or (Test-Path -LiteralPath "$Runtime/Config/active-machine.xml")){throw 'Use a separate Clean copy.'}
if(!(Test-Path -LiteralPath "$Runtime/Lib/Managed/ZXMAK2.Hardware.dll")){throw 'Wrong runtime folder.'}
if ($Version -ne 195 -or (Get-Content "$root/src/ZXMAK2/Properties/AssemblyInfo.cs" -Raw) -notmatch 'AssemblyFileVersion\("0\.195\.0\.0"\)') {throw 'Expected v195 sources.'}
foreach ($item in @((Get-Item -LiteralPath $Runtime)) + @(Get-ChildItem -LiteralPath $Runtime -Recurse -Force)) {
    if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) {throw "Unexpected link in Clean tree: $item"}
}
$roms = Join-Path $root 'src/ZXMAK2/ROMS.PAK'
$archive = [IO.Compression.ZipFile]::OpenRead($roms)
try {
    foreach ($rom in $archive.Entries) {
        if ($rom.Name -match 'YRW801|ZX-MultiSound-Max-GS') {throw 'Use the matching ROMS.PAK without external ROMs.'}
    }
} finally { $archive.Dispose() }
$cor = Join-Path ([Environment]::GetEnvironmentVariable('ProgramFiles(x86)')) 'Microsoft SDKs/Windows/v10.0A/bin/NETFX 4.8 Tools/CorFlags.exe'
if(!(Test-Path -LiteralPath $cor)){$cor = (Get-Command CorFlags.exe).Source}
$bytes = [IO.File]::ReadAllBytes($Worker)
$pe = [BitConverter]::ToInt32($bytes,60)
if($pe -lt 64 -or [BitConverter]::ToUInt16($bytes,0) -ne 0x5a4d -or [BitConverter]::ToUInt32($bytes,$pe) -ne 0x4550 -or
   [BitConverter]::ToUInt16($bytes,$pe+4) -ne 0x8664 -or [BitConverter]::ToUInt16($bytes,$pe+24) -ne 0x20b -or
   ([BitConverter]::ToUInt16($bytes,$pe+22) -band 0x2002) -ne 2){throw 'Expected standalone AMD64 LX7 worker'}
$target = Join-Path $Runtime 'Lib/Native/Vdac4LX7.exe'
if(Test-Path -LiteralPath $target){
    if((Resolve-Path -LiteralPath $target).Path -eq $Worker){throw 'Worker must be built separately.'}
    if((Get-Item -LiteralPath $target).Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'Invalid worker path.'}
}
Push-Location -LiteralPath $root
try {
    & "$root/tools/Build.ps1" -Output $Output -Distribution
    if($LASTEXITCODE){throw 'Build failed.'}
    foreach($dll in Get-ChildItem -LiteralPath "$Runtime/Lib/Managed" -Filter 'ZXMAK2*.dll' -File){
        Copy-Item -LiteralPath "$Output/$($dll.Name)" -Destination $dll.FullName -Force
    }
    Copy-Item -LiteralPath "$Output/ZipLib.dll" -Destination "$Runtime/Lib/Managed/ZipLib.dll" -Force
    Copy-Item -LiteralPath "$root/src/Test/app.config" -Destination "$Runtime/Test.exe.config" -Force
    foreach($name in 'ZXMAK2.exe','Test.exe'){
        Copy-Item -LiteralPath "$Output/$name" -Destination "$Runtime/$name" -Force
        & $cor "$Runtime/$name" /32BIT+ /nologo
        if($LASTEXITCODE){throw "CorFlags failed on $name"}
    }
    if((Get-Item -LiteralPath "$Runtime/ZXMAK2.exe").VersionInfo.FileVersion -ne "0.$Version.0.0"){throw 'Wrong FileVersion'}
    Copy-Item -LiteralPath "$root/src/ZXMAK2/machines.config" -Destination "$Runtime/Config/machines.config" -Force
    Copy-Item -LiteralPath $roms -Destination "$Runtime/ROMS.PAK" -Force
    if ((Get-FileHash $roms).Hash -ne (Get-FileHash "$Runtime/ROMS.PAK").Hash) {throw 'ROMS.PAK mismatch.'}
    & "$root/tools/Portable/InstallHelp.ps1" -Runtime $Runtime
    # The unmodified x86 gate sees all binaries except the separately validated x64 worker.
    $check = $Runtime
    if(Test-Path -LiteralPath $target){
        $check = Join-Path $Output 'x86-probe'
        foreach($file in Get-ChildItem -LiteralPath $Runtime -Recurse -File -Force){
            if($file.Extension -notin @('.exe','.dll') -or $file.FullName -eq $target){continue}
            $path = Join-Path $check $file.FullName.Substring($Runtime.Length+1)
            [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($path)) | Out-Null
            Copy-Item -LiteralPath $file.FullName -Destination $path
        }
    }
    & "$root/tools/AudioV101/CheckRuntimeArchitecture.ps1" -Runtime $check
    Copy-Item -LiteralPath $Worker -Destination $target -Force
    Copy-Item -LiteralPath "$root/tools/Vdac4LX7/LICENSE-MIT-esp32sim.txt" -Destination "$Runtime/Docs/Licenses/LICENSE-MIT-esp32sim.txt" -Force
    if((Get-FileHash -LiteralPath $Worker).Hash -ne (Get-FileHash -LiteralPath $target).Hash){throw 'Worker changed'}
    Write-Output "PASS standalone x64 Vdac4LX7.exe, x86 runtime 0.$Version.0.0"
} finally { Pop-Location }
