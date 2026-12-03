param(
    [Parameter(Mandatory=$true)][string]$Runtime,
    [Parameter(Mandatory=$true)][string]$WorkDirectory,
    [string[]]$Only=@(),
    [string]$MoonServiceBinary,
    [ValidatePattern('^[A-Fa-f0-9]{64}$')][string]$ExpectedOmniHash,
    [switch]$Execute
)
$ErrorActionPreference='Stop'
# This is a plan unless -Execute is supplied. Coordinate an exclusive slot:
# SoundCardsProbe and Opl3Probe include bounded performance loops; their timing
# output here is NOT an accepted performance comparison.
# Never run the old convenience scripts against installed/user runtimes.
$taskSource=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
$taskRoot=[IO.Path]::GetFullPath((Join-Path $taskSource '..'))
$taskRuntime=[IO.Path]::GetFullPath($Runtime).TrimEnd('\')
$taskWork=[IO.Path]::GetFullPath($WorkDirectory).TrimEnd('\')
$taskPrefix=$taskRoot.TrimEnd('\')+'\'
$taskProbePrefix=(Join-Path $taskRoot 'probes').TrimEnd('\')+'\'
if(!$taskRuntime.StartsWith($taskPrefix,[StringComparison]::OrdinalIgnoreCase)) {
    throw 'Runtime must be a private baseline/candidate runtime below this task root.'
}
if(!$taskWork.StartsWith($taskProbePrefix,[StringComparison]::OrdinalIgnoreCase) -or
   $taskRuntime.StartsWith($taskWork+'\',[StringComparison]::OrdinalIgnoreCase) -or
   $taskWork.StartsWith($taskRuntime+'\',[StringComparison]::OrdinalIgnoreCase)) {
    throw 'Use a NEW independent directory below this task root/probes.'
}
if(Test-Path -LiteralPath $taskWork){throw 'Preserve previous evidence: WorkDirectory already exists.'}
foreach($taskRequired in @('Test.exe','Test.exe.config','Lib\Managed','Lib\Native','Config','Resources','ROMS.PAK','boot.zip')) {
    if(!(Test-Path -LiteralPath (Join-Path $taskRuntime $taskRequired))){throw "Missing runtime dependency: $taskRequired"}
}
$taskCases=@(
    @{Name='tsfm';Exe='Test';Args=@('/tsfm')},
    @{Name='multisound';Exe='Test';Args=@('/multisound')},
    @{Name='max';Exe='Test';Args=@('/multisoundmax')},
    @{Name='moon';Exe='Test';Args=@('/moonsound')},
    @{Name='omni';Exe='Test';Args=@('/omnisound')},
    @{Name='omni-opl';Exe='Test';Args=@('/omni-opl')},
    @{Name='midi';Exe='Test';Args=@('/midisynth')},
    @{Name='master-volume';Exe='Test';Args=@('/master-volume')},
    @{Name='soundcards';Exe='SoundCardsProbe';Args=@()},
    @{Name='extreme';Exe='ExtremeProbe';Args=@()},
    @{Name='opl3';Exe='Opl3Probe';Args=@()},
    @{Name='neogs';Exe='NeoGsProbe';Args=@()},
    @{Name='psg-zero';Exe='PsgNoiseZeroProbe';Args=@('fixed')},
    @{Name='psg-routes';Exe='PsgNoiseRoutesProbe';Args=@()},
    @{Name='card-levels';Exe='CardLevelProbe';Args=@('--expect-fix','--expect-max-fix')},
    @{Name='held-dac';Exe='CardLevelProbe';Args=@('--held-dac','--expect-held-fix')},
    @{Name='max-model';Exe='CardLevelProbe';Args=@('--max-model','--expect-max-fix')},
    @{Name='pcm-output';Exe='PcmOutputProbe';Args=@('--no-cost')}
)
if($MoonServiceBinary) {
    if(!(Test-Path -LiteralPath $MoonServiceBinary -PathType Leaf) -or
       (Get-Item -LiteralPath $MoonServiceBinary).Length -ne 10451) {
        throw 'MoonServiceBinary must be the unmodified 10451-byte v0.3a binary, not a TRD/BASIC container.'
    }
    $taskCases+=@{Name='moonservice';Exe='Test';Args=@('/moonservice','MoonService.bin')}
}
# CardLevelProbe embeds a historical v97 hash, not the frozen v101 reference.
# Override that historical expectation ONLY with an explicitly supplied,
# independently measured frozen-baseline hash; retain all other assertions.
if($ExpectedOmniHash) {
    ($taskCases | Where-Object {$_.Name -eq 'card-levels'}).Args+=@('--skip-v97-hash')
    Write-Output ('Omni PCM reference explicitly pinned to: '+$ExpectedOmniHash)
}
foreach($taskName in $Only){if($taskName -notin @($taskCases | ForEach-Object {$_.Name})){throw "Unknown/unavailable case: $taskName"}}
if($Only.Count -gt 0){$taskCases=@($taskCases | Where-Object {$_.Name -in $Only})}
$taskCases | ForEach-Object {Write-Output ('PLAN: '+$_.Name+' => '+$_.Exe+'.exe '+($_.Args -join ' '))}
if(!$Execute){Write-Output 'No files changed. Supply -Execute only after reserving a serial test slot.';return}

# Copy only immutable distribution dependencies. Never import a .vmz/.vmide,
# CMOS, user Data, journals, mounted media, or an accidental nested release.
$taskCopy=Join-Path $taskWork 'runtime'
$taskLogs=Join-Path $taskWork 'logs'
New-Item -ItemType Directory -Path $taskCopy,$taskLogs | Out-Null
foreach($taskName in @('Test.exe','Test.exe.config','ROMS.PAK','boot.zip')) {
    Copy-Item -LiteralPath (Join-Path $taskRuntime $taskName) -Destination $taskCopy
}
foreach($taskName in @('Lib','Config','Resources')) {
    Copy-Item -LiteralPath (Join-Path $taskRuntime $taskName) -Destination (Join-Path $taskCopy $taskName) -Recurse
}
New-Item -ItemType Directory -Path (Join-Path $taskCopy 'Data\Temp') -Force | Out-Null
if($MoonServiceBinary){Copy-Item -LiteralPath $MoonServiceBinary -Destination (Join-Path $taskCopy 'MoonService.bin')}
Get-ChildItem -LiteralPath $taskCopy -Recurse -File | ForEach-Object {
    [pscustomobject]@{File=$_.FullName.Substring($taskCopy.Length+1);Length=$_.Length;SHA256=(Get-FileHash -LiteralPath $_.FullName).Hash}
} | Export-Csv -LiteralPath (Join-Path $taskLogs 'input-manifest.csv') -NoTypeInformation -Encoding UTF8

$taskCsc='C:\Windows\Microsoft.NET\Framework\v4.0.30319\csc.exe'
$taskRefs=@(Get-ChildItem -LiteralPath (Join-Path $taskCopy 'Lib\Managed') -Filter '*.dll' |
    Where-Object {$_.Name -like 'ZXMAK2*.dll' -or $_.Name -eq 'ZX-OmniSound.dll'} |
    ForEach-Object {'/r:'+$_.FullName})
$taskProbes=@{
    SoundCardsProbe=@('tools\SoundCards\SoundCardsProbe.cs','tools\SoundCards\MusicFixtures.cs');
    ExtremeProbe=@('tools\SoundCards\ExtremeProbe.cs','src\PortableBootstrap.cs');
    Opl3Probe=@('tools\SoundCards\Opl3Probe.cs','src\PortableBootstrap.cs');
    NeoGsProbe=@('tools\BaseConfConfigTest\NeoGsProbe.cs');
    PsgNoiseZeroProbe=@('tools\SoundCards\PsgNoiseZeroProbe.cs');
    PsgNoiseRoutesProbe=@('tools\SoundCards\PsgNoiseRoutesProbe.cs');
    CardLevelProbe=@('tools\AudioV98\CardLevelProbe.cs','src\PortableBootstrap.cs');
    PcmOutputProbe=@('tools\AudioV98\PcmOutputProbe.cs')
}
foreach($taskName in @($taskCases | ForEach-Object {$_.Exe} | Select-Object -Unique)) {
    if($taskName -eq 'Test'){continue}
    $taskSources=@($taskProbes[$taskName] | ForEach-Object {Join-Path $taskSource $_})
    & $taskCsc /nologo /unsafe /optimize+ /platform:x86 /r:System.Core.dll /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Configuration.dll "/out:$taskCopy\$taskName.exe" @taskRefs @taskSources *> (Join-Path $taskLogs ($taskName+'-build.txt'))
    if($LASTEXITCODE -ne 0){throw "Probe compilation failed: $taskName; see isolated build log."}
    Copy-Item -LiteralPath (Join-Path $taskCopy 'Test.exe.config') -Destination (Join-Path $taskCopy ($taskName+'.exe.config'))
}
$taskOldPath=$env:PATH;$taskOldTemp=$env:TEMP;$taskOldTmp=$env:TMP
$taskOldAffinity=$env:ZXMAK2_BENCH_AFFINITY;$taskOldReverse=$env:ZXMAK2_SOUND_REVERSE
$taskResults=@()
Push-Location $taskCopy
try {
    $env:PATH=(Join-Path $taskCopy 'Lib\Native')+';'+$taskOldPath
    $env:TEMP=Join-Path $taskCopy 'Data\Temp';$env:TMP=$env:TEMP
    $env:ZXMAK2_BENCH_AFFINITY='';$env:ZXMAK2_SOUND_REVERSE='0'
    foreach($taskCase in $taskCases) {
        $taskLog=Join-Path $taskLogs ($taskCase.Name+'.txt')
        $taskExe=Join-Path $taskCopy ($taskCase.Exe+'.exe')
        $taskArgs=@($taskCase.Args)
        & $taskExe @taskArgs *> $taskLog
        $taskCode=$LASTEXITCODE
        if($taskCode -eq 0 -and $taskCase.Name -eq 'card-levels' -and $ExpectedOmniHash) {
            $taskMatch=Select-String -LiteralPath $taskLog -Pattern 'Omni OPL PCM volume=100 .*hash=([A-Fa-f0-9]{64})'
            if(!$taskMatch -or $taskMatch.Count -ne 1 -or
               $taskMatch.Matches[0].Groups[1].Value -ne $ExpectedOmniHash) {
                $taskCode=2
                Write-Warning 'Omni PCM differs from the explicitly pinned frozen baseline.'
            }
        }
        $taskResults+=[pscustomobject]@{Case=$taskCase.Name;ExitCode=$taskCode;Log=$taskLog}
        $taskResults | Export-Csv -LiteralPath (Join-Path $taskLogs 'results.csv') -NoTypeInformation -Encoding UTF8
        Get-Content -LiteralPath $taskLog -Tail 3
        if($taskCode -ne 0){throw "Regression failed: $($taskCase.Name), exit $taskCode. Evidence preserved; do not reinterpret as a pass."}
    }
} finally {
    Pop-Location;$env:PATH=$taskOldPath;$env:TEMP=$taskOldTemp;$env:TMP=$taskOldTmp
    $env:ZXMAK2_BENCH_AFFINITY=$taskOldAffinity;$env:ZXMAK2_SOUND_REVERSE=$taskOldReverse
}
Write-Output "PASS selected structural/core tests: $($taskResults.Count). Evidence: $taskLogs"
Write-Output 'NOT a full real-player or remote-hardware verdict. Guest TRD/NedoOS, audible playback, concurrent Omni blocks and cold/warm restart must be recorded separately.'
