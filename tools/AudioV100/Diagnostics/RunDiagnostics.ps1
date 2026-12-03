[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][string]$Runtime,
    [Parameter(Mandatory=$true)][string]$Source,
    [Parameter(Mandatory=$true)][string]$Output,
    [switch]$NativeLive
)
$ErrorActionPreference='Stop'
Set-StrictMode -Version 2.0
$Runtime=(Resolve-Path -LiteralPath $Runtime).Path
$Source=(Resolve-Path -LiteralPath $Source).Path
$Output=[IO.Path]::GetFullPath($Output)
if (Test-Path -LiteralPath $Output) { throw 'Fresh test directory required' }
if ($Output.IndexOf('report-probe',[StringComparison]::OrdinalIgnoreCase) -lt 0) { throw 'Output name must contain report-probe' }
$csc='C:\Windows\Microsoft.NET\Framework\v4.0.30319\csc.exe'
foreach($required in @($csc,(Join-Path $Runtime 'Lib\Managed\ZXMAK2.Host.dll'),(Join-Path $Runtime 'Test.exe.config'))) {
    if(-not(Test-Path -LiteralPath $required -PathType Leaf)){throw "Missing $required"}
}
New-Item -ItemType Directory -Path $Output | Out-Null
# Explicit, small runtime components only: no Data/VMZ/media/SoundFont copies.
foreach($directory in @('Lib','Config')) {
    Copy-Item -LiteralPath (Join-Path $Runtime $directory) -Destination (Join-Path $Output $directory) -Recurse
}
if($NativeLive) {
    foreach($file in @('ROMS.PAK','boot.zip')) {
        Copy-Item -LiteralPath (Join-Path $Runtime $file) -Destination (Join-Path $Output $file)
    }
}
$managed=Join-Path $Output 'Lib\Managed'
$probeSource=Join-Path $Source 'tools\AudioV100\Diagnostics'
function Build-Probe([string]$Name,[string[]]$Files,[string[]]$Assemblies,[string[]]$Options=@()) {
    $args=@('/nologo','/optimize+','/platform:x86',('/out:'+(Join-Path $Output ($Name+'.exe'))))
    foreach($reference in $Assemblies) {
        $target=Join-Path $managed $reference
        if(Test-Path -LiteralPath $target){$args+=('/r:'+$target)}else{$args+=('/r:'+$reference)}
    }
    $args+=$Options
    $args+=$Files
    & $csc @args 2>&1 | Tee-Object -FilePath (Join-Path $Output ($Name+'-build.txt'))
    if($LASTEXITCODE -ne 0){throw "$Name build failed"}
    Copy-Item -LiteralPath (Join-Path $Runtime 'Test.exe.config') -Destination (Join-Path $Output ($Name+'.exe.config'))
}
Build-Probe 'CollectorProbe' @((Join-Path $probeSource 'CollectorProbe.cs')) @('ZXMAK2.Host.dll')
Build-Probe 'HostInstrumentationProbe' @((Join-Path $probeSource 'HostInstrumentationProbe.cs')) @('ZXMAK2.Host.dll','System.Drawing.dll')
Build-Probe 'OutputCountersProbe' @(
    (Join-Path $probeSource 'OutputCountersProbe.cs'),
    (Join-Path $Source 'src\ZXMAK2.Host.WinForms\Mdx\DirectSound.cs'),
    (Join-Path $Source 'tests\AudioV99\SoundRecoveryProbe99.cs')) @(
    'ZXMAK2.Host.dll','ZXMAK2.Logging.dll','System.Drawing.dll','System.Windows.Forms.dll') @('/unsafe','/main:OutputCountersProbe')
Build-Probe 'ReportProbe' @((Join-Path $probeSource 'ReportProbe.cs')) @(
    'ZXMAK2.Host.dll','ZXMAK2.Host.WinForms.dll','ZXMAK2.Host.Presentation.dll',
    'ZXMAK2.Logging.dll','ZXMAK2.Mvvm.dll','ZXMAK2.Engine.dll','ZipLib.dll','System.Drawing.dll','System.Windows.Forms.dll')
if($NativeLive) {
    Build-Probe 'LiveVmProbe' @((Join-Path $probeSource 'LiveVmProbe.cs'),(Join-Path $Source 'src\PortableBootstrap.cs')) @(
        'ZXMAK2.Host.dll','ZXMAK2.Host.WinForms.dll','ZXMAK2.Engine.dll','ZXMAK2.Engine.Cpu.dll',
        'ZXMAK2.Logging.dll','ZXMAK2.Dependency.dll','ZXMAK2.Resources.dll','System.Drawing.dll','System.Windows.Forms.dll') @('/main:LiveVmProbe')
}
function Run-Probe([string]$Name,[string[]]$Arguments=@()) {
    & (Join-Path $Output ($Name+'.exe')) @Arguments 2>&1 | Tee-Object -FilePath (Join-Path $Output ($Name+'-result.txt'))
    if($LASTEXITCODE -ne 0){throw "$Name failed"}
}
Push-Location $Output
try {
    Run-Probe 'CollectorProbe'
    Run-Probe 'HostInstrumentationProbe'
    Run-Probe 'OutputCountersProbe'
    Run-Probe 'ReportProbe' @('--allow-own-fixtures','--full60')
    if($NativeLive){Run-Probe 'LiveVmProbe'}
} finally {Pop-Location}
Write-Output ('PASS diagnostic suite; output='+$Output)
