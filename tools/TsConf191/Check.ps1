# Use a fresh extracted Clean runtime. The probe operates on a new copy only.
param(
    [Parameter(Mandatory)][string]$Runtime,
    [Parameter(Mandatory)][string]$Output
)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path -LiteralPath $Runtime).Path
$out = [IO.Path]::GetFullPath($Output)
if ((Test-Path -LiteralPath $out) -or $out.StartsWith($root + '\', [StringComparison]::OrdinalIgnoreCase)) {
    throw 'The output folder must be new and outside the supplied Clean directory.'
}
foreach ($name in 'TestMedia','Config/active-machine.xml','Config/interface.xml','Data','PixelProbe.exe') {
    if (Test-Path -LiteralPath (Join-Path $root $name)) {throw 'Use a fresh extracted Clean runtime.'}
}
foreach ($name in 'ZXMAK2.exe.config','Lib/Managed/ZXMAK2.Host.WinForms.dll') {
    if (!(Test-Path -LiteralPath (Join-Path $root $name))) {throw 'Missing runtime files.'}
}
foreach ($item in @((Get-Item -LiteralPath $root)) + @(Get-ChildItem -LiteralPath $root -Recurse -Force)) {
    if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) {throw 'Unexpected link in the supplied directory.'}
}
Copy-Item -LiteralPath $root -Destination $out -Recurse
Push-Location -LiteralPath $out
try {
    $refs = @(Get-ChildItem 'Lib/Managed' -Filter 'ZXMAK2*.dll' -File | ForEach-Object { "/r:$($_.FullName)" })
    & "$env:WINDIR\Microsoft.NET\Framework\v4.0.30319\csc.exe" /nologo /target:exe /platform:x86 /optimize+ /out:PixelProbe.exe @refs (Join-Path $PSScriptRoot 'PixelProbe.cs')
    if ($LASTEXITCODE) {throw 'Cannot compile the probe.'}
    Copy-Item -LiteralPath 'ZXMAK2.exe.config' -Destination 'PixelProbe.exe.config'
    & .\PixelProbe.exe
    if ($LASTEXITCODE) {throw 'PixelProbe did not pass. This integration test requires a hardware D3D9 device with ps_3_0 support.'}
}
finally { Pop-Location }
