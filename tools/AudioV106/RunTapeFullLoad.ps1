param(
    [string]$Workspace = 'L:\MoroAICraft\ZXMAK2-Redux\tmp\audio-v99-20261111',
    [string]$Python,
    [switch]$PrepareOnly
)
$ErrorActionPreference = 'Stop'
if (!$Python) { throw 'Supply the verified Python executable for workspace_guard.' }
& $Python 'L:\MoroAICraft\_tools\workspace_guard.py' check ZXMAK2-Redux
if ($LASTEXITCODE -ne 0) { throw 'Workspace guard failed' }
$scratch = Join-Path $Workspace 'tape-frozen-probe'
New-Item -ItemType Directory -Path $scratch -Force | Out-Null
foreach ($variant in @('baseline','candidate')) {
    $inputRuntime = Join-Path $Workspace "$variant\release"
    $runtime = Join-Path $scratch "$variant\runtime"
    if (!(Test-Path -LiteralPath $runtime)) {
        New-Item -ItemType Directory -Path $runtime | Out-Null
        foreach ($directory in @('Lib','Resources','Config')) {
            $source = Join-Path $inputRuntime $directory
            if (Test-Path -LiteralPath $source) { Copy-Item -LiteralPath $source -Destination $runtime -Recurse }
        }
        foreach ($file in @('boot.zip','ROMS.PAK','Test.exe.config')) {
            Copy-Item -LiteralPath (Join-Path $inputRuntime $file) -Destination $runtime
        }
    }
    $refs = @(Get-ChildItem (Join-Path $runtime 'Lib\Managed') -Filter 'ZXMAK2*.dll' | ForEach-Object { '/r:' + $_.FullName })
    & 'C:\Windows\Microsoft.NET\Framework\v4.0.30319\csc.exe' /nologo /optimize+ /platform:x86 /main:TapeFullLoadProbe /r:System.Drawing.dll /r:System.Windows.Forms.dll "/out:$runtime\TapeFullLoadProbe.exe" @refs "$PSScriptRoot\TapeFullLoadProbe.cs" "$Workspace\source\src\PortableBootstrap.cs"
    if ($LASTEXITCODE -ne 0) { throw "Compile failed: $variant" }
    Copy-Item -LiteralPath "$runtime\Test.exe.config" -Destination "$runtime\TapeFullLoadProbe.exe.config" -Force
    if ($PrepareOnly) { continue }
    foreach ($case in @(@{Name='spectrum48';Profile='ZX Spectrum 48'},@{Name='evo48';Profile='ZX-Evo BSconf'})) {
        $output = Join-Path $scratch "$variant\$($case.Name)"
        New-Item -ItemType Directory -Path $output -Force | Out-Null
        $previousPath = $env:PATH
        Push-Location $runtime
        try {
            $env:PATH = "$runtime\Lib\Native;" + $previousPath
            & "$runtime\TapeFullLoadProbe.exe" $case.Profile $output *> "$output\run.txt"
            $result = $LASTEXITCODE
            Get-Content -LiteralPath "$output\run.txt"
            if ($result -ne 0) { throw "Full tape load failed: $variant / $($case.Name)" }
        } finally { Pop-Location; $env:PATH = $previousPath }
    }
}
if (!$PrepareOnly) {
    foreach ($caseName in @('spectrum48','evo48')) {
        $baselineLog = Get-Content -LiteralPath (Join-Path $scratch "baseline\$caseName\run.txt")
        $candidateLog = Get-Content -LiteralPath (Join-Path $scratch "candidate\$caseName\run.txt")
        foreach ($prefix in @('BOOT ','PAYLOAD ','IOHASH ')) {
            $baselineLine = @($baselineLog | Where-Object { $_.StartsWith($prefix) })
            $candidateLine = @($candidateLog | Where-Object { $_.StartsWith($prefix) })
            if ($baselineLine.Count -ne 1 -or $candidateLine.Count -ne 1 -or $baselineLine[0] -cne $candidateLine[0]) {
                throw "Baseline/candidate mismatch: $caseName / $prefix"
            }
        }
        $resultPattern = '^RESULT marker=([0-9A-F]+) frames=([0-9]+) emulated_tacts=([0-9]+) '
        $baselineResult = @($baselineLog | Where-Object { $_ -match $resultPattern })
        $candidateResult = @($candidateLog | Where-Object { $_ -match $resultPattern })
        if ($baselineResult.Count -ne 1 -or $candidateResult.Count -ne 1) { throw "Missing result: $caseName" }
        $baselineState = [regex]::Match($baselineResult[0], $resultPattern).Value
        $candidateState = [regex]::Match($candidateResult[0], $resultPattern).Value
        if ($baselineState -cne $candidateState) { throw "CPU result/timing mismatch: $caseName" }
        Write-Output "COMPARE PASS $caseName : exact payload, PCM, I/O, frame count and emulated tacts."
    }
}
