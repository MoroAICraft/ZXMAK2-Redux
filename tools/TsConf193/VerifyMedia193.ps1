param(
 [Parameter(Mandatory)][string]$Repository,
 [Parameter(Mandatory)][string]$Clean,
 [Parameter(Mandatory)][string]$Output
)
$ErrorActionPreference='Stop'
$root=(Resolve-Path -LiteralPath $Repository).Path
$runtime=(Resolve-Path -LiteralPath $Clean).Path
$work=[IO.Path]::GetFullPath($Output)
if ((Test-Path -LiteralPath $work) -or $work.StartsWith($runtime+'\',[StringComparison]::OrdinalIgnoreCase)) {throw 'Use a new empty directory outside Clean.'}
if (!(Test-Path -LiteralPath "$runtime\Test.exe.config") -or (Test-Path -LiteralPath "$runtime\Data") -or (Test-Path -LiteralPath "$runtime\Config\active-machine.xml") -or (Get-ChildItem -LiteralPath $runtime -Force -Recurse -Attributes ReparsePoint)) {throw 'Use a never started Clean copy.'}
$cc="$env:WINDIR\Microsoft.NET\Framework\v4.0.30319\csc.exe"
$envPrev=$env:PATH
$rt=Join-Path $work 'Isolated'
New-Item $work -ItemType Directory|Out-Null
Copy-Item -LiteralPath $runtime -Destination $rt -Recurse
$refs=@(Get-ChildItem "$rt\Lib\Managed" -Filter 'ZXMAK2*.dll' | ForEach-Object {'/r:'+$_.FullName})
& $cc /nologo /optimize+ /platform:x86 /main:EntryMedia /r:System.Drawing.dll /r:System.Windows.Forms.dll "/out:$rt\Media193.exe" @refs "$PSScriptRoot\Media193.cs" "$root\tools\ProfilesV108\ProfileProbe.cs" "$root\src\PortableBootstrap.cs"
if ($LASTEXITCODE){throw 'Compile error'}
Copy-Item "$rt\Test.exe.config" "$rt\Media193.exe.config"
$env:PATH="$rt\Lib\Native;"+$envPrev
Push-Location $rt
try {
 & .\Media193.exe *> "$work\Media.log"
 $code=$LASTEXITCODE
}finally{Pop-Location;$env:PATH=$envPrev}
Get-Content "$work\Media.log"
if ($code -eq 2) {throw 'One or more pulse lengths exceed rounding tolerance. See TIMING_MISMATCH.'}
if ($code) {throw 'Probe failed.'}
