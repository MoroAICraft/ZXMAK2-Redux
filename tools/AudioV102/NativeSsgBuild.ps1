param(
    [Parameter(Mandatory=$true)][string]$BaselineSource,
    [Parameter(Mandatory=$true)][string]$CandidateSource,
    [Parameter(Mandatory=$true)][string]$OutputDirectory,
    [string]$Zig = 'C:\Users\Moro\.codex\tmp\omnisound-native-tools\zig-x86_64-windows-0.15.2\zig.exe',
    [switch]$SkipBuild,
    [switch]$Benchmark
)
$ErrorActionPreference='Stop'
$baseline=Join-Path $BaselineSource 'src\ZX-OmniSound\native\YmfmOpn'
$candidate=Join-Path $CandidateSource 'src\ZX-OmniSound\native\YmfmOpn'
$out=[IO.Path]::GetFullPath($OutputDirectory)
$null=New-Item -ItemType Directory -Path $out -Force
$baselineDll=Join-Path $out 'omni_opn_baseline.dll'
$candidateDll=Join-Path $out 'omni_opn_candidate.dll'
$exe=Join-Path $out 'NativeSsgProbe.exe'
if (-not $SkipBuild) {
    foreach($name in @('ymfm_opn.cpp','ymfm_opn.h','ymfm_ssg.cpp','ymfm_ssg.h','ymfm_adpcm.cpp','ymfm_adpcm.h','ymfm_fm.ipp','ymfm_fm.h','ymfm.h')) {
        if((Get-FileHash -LiteralPath (Join-Path $baseline $name)).Hash -ne (Get-FileHash -LiteralPath (Join-Path $candidate $name)).Hash) {
            throw "Native core changed outside bridge: $name"
        }
    }
    foreach($variant in @(@($baseline,$baselineDll,'baseline'),@($candidate,$candidateDll,'candidate'))) {
        $native=$variant[0]
        $arguments=@('c++','-target','x86-windows-gnu','-shared','-O2','-std=c++14','-o',$variant[1],
            (Join-Path $native 'ymfm_opn_bridge.cpp'),(Join-Path $native 'ymfm_opn.cpp'),
            (Join-Path $native 'ymfm_ssg.cpp'),(Join-Path $native 'ymfm_adpcm.cpp'))
        & $Zig @arguments 2>&1 | Tee-Object -FilePath (Join-Path $out ($variant[2]+'-build.log'))
        if($LASTEXITCODE -ne 0){throw ('Native build failed: '+$variant[2])}
    }
    $csc=Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe'
    & $csc /nologo /optimize+ /platform:x86 /target:exe "/out:$exe" (Join-Path $PSScriptRoot 'NativeSsgProbe.cs') 2>&1 | Tee-Object -FilePath (Join-Path $out 'probe-build.log')
    if($LASTEXITCODE -ne 0){throw 'Probe build failed'}
    $registerExe=Join-Path $out 'NativeSsgRegisterProbe.exe'
    & $Zig c++ -target x86-windows-gnu -O2 -std=c++14 -I $candidate -o $registerExe (Join-Path $PSScriptRoot 'NativeSsgRegisterProbe.cpp') (Join-Path $candidate 'ymfm_opn.cpp') (Join-Path $candidate 'ymfm_ssg.cpp') (Join-Path $candidate 'ymfm_adpcm.cpp') 2>&1 | Tee-Object -FilePath (Join-Path $out 'register-probe-build.log')
    if($LASTEXITCODE -ne 0){throw 'Register probe build failed'}
    & $registerExe 2>&1 | Tee-Object -FilePath (Join-Path $out 'register-shadow.txt')
    if($LASTEXITCODE -ne 0){throw 'SSG register shadow mismatch'}
}
$probeArgs=@($baselineDll,$candidateDll)
$log='differential.txt'
if($Benchmark){$probeArgs+='--benchmark';$log='benchmark.txt'}
& $exe @probeArgs 2>&1 | Tee-Object -FilePath (Join-Path $out $log)
if($LASTEXITCODE -ne 0){throw 'Native SSG probe failed'}
Get-FileHash -Algorithm SHA256 -LiteralPath $baselineDll,$candidateDll,$exe
