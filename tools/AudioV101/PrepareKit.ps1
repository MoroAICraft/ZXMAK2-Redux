[CmdletBinding()]
param([Parameter(Mandatory=$true)][string]$TaskRoot)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$workspace = Get-Content -LiteralPath 'L:\MoroAICraft\_docs\workspace.json' -Raw | ConvertFrom-Json
$project = [IO.Path]::GetFullPath($workspace.projects.'ZXMAK2-Redux'.active).TrimEnd('\')
$task = [IO.Path]::GetFullPath($TaskRoot).TrimEnd('\')
if ($task -ne (Join-Path $project 'tmp\audio-v101-20261113')) { throw 'Unexpected task root. Do not change approved release paths implicitly.' }
& 'C:\Users\Moro\.local\bin\python3.12.exe' 'L:\MoroAICraft\_tools\workspace_guard.py' check ZXMAK2-Redux
if ($LASTEXITCODE -ne 0) { throw 'Workspace check failed.' }
$baseSha = 'c453f270b30a777f49c48638a254c8f9fd522d38'
if ((& git -C $project rev-parse origin/main).Trim() -ne $baseSha) { throw 'Accepted source reference changed; reread status.' }
$source = Join-Path $task 'source'
$built = Join-Path $task 'built-final'
$kit = Join-Path $task 'kit'
$metadata = Join-Path $task 'metadata.json'
if ((Test-Path -LiteralPath $kit) -or (Test-Path -LiteralPath $metadata)) { throw 'Kit/metadata already exists. Preserve it; do not overwrite a prepared revision.' }
$releaseRoot = [IO.Path]::GetFullPath($workspace.release_root)
$parent = Join-Path $releaseRoot 'ZXMAK2-Redux\Builds\v100-Audio-Performance-Test-20261113'
$sdEvidence = Join-Path $releaseRoot 'ZXMAK2-Redux\Diagnostics\v100-SD-Verification-20261113'
$parentLabel = 'ZXMAK2-Redux-v100-Audio-Performance-Test'
$parentClean = Join-Path $parent ($parentLabel + '-Clean.zip')
$parentSource = Join-Path $parent 'Sources\ZXMAK2-Redux-v100-Test-Source.zip'
$baseZip = Join-Path $parent 'Sources\Accepted-0.99-c453f270.zip'
$rollbackZip = Join-Path $parent 'Rollback\ZXMAK2-Redux-0.99-Clean.zip'
$gate = Join-Path $PSScriptRoot 'CheckRuntimeArchitecture.ps1'
$label = 'ZXMAK2-Redux-v101-Audio-Performance-Test'
$overlayName = 'v101-Test-Overlay-for-COPY-of-0.99-or-v100.zip'
$replaced = @('ZXMAK2.exe','Lib\Managed\ZXMAK2.Host.WinForms.dll')
$overlayFiles = @('ZXMAK2.exe','Lib\Managed\ZXMAK2.Hardware.dll','Lib\Managed\ZXMAK2.Engine.dll',
    'Lib\Managed\ZXMAK2.Host.dll','Lib\Managed\ZXMAK2.Host.Presentation.dll','Lib\Managed\ZXMAK2.Host.WinForms.dll')
foreach ($file in @($parentClean,$parentSource,$baseZip,$rollbackZip,$gate,
    (Join-Path $task 'VERIFICATION.txt'),(Join-Path $task 'SOURCE_CHANGES.txt'),
    (Join-Path $task 'build-final.log'),(Join-Path $source 'src\ZXVM.sln'))) {
    if (-not (Test-Path -LiteralPath $file -PathType Leaf)) { throw "Required input missing: $file" }
}
$donors = @{
    $parentClean = '363A5C63DE5D4B8C2D8853269FEDB85ECF79C668371BF476FA31FE1B98C30551'
    $parentSource = 'FE7EDE2C6AD18DF76D05F83B0DE74330156C7AD44EDCC41BBEC493443242C6EC'
    $baseZip = 'F7BDD7BDAD2321774DCED2E29B6F7E73D403290BF6AADD11F7417908BC1AE8CE'
    $rollbackZip = 'D04B8420324F53BEDEB194A5BA923A43F7E83D9FE2EB3E53A68336AB3BF74301'
}
foreach ($file in $donors.Keys) {
    if ((Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash -ne $donors[$file]) { throw "Donor changed: $file" }
}
foreach ($relative in $replaced) {
    if (-not (Test-Path -LiteralPath (Join-Path $built ([IO.Path]::GetFileName($relative))) -PathType Leaf)) { throw "Built binary missing: $relative" }
}
if ([Diagnostics.FileVersionInfo]::GetVersionInfo((Join-Path $built 'ZXMAK2.exe')).FileVersion -ne '0.101.0.0') { throw 'Built EXE is not v101.' }
$drive = New-Object IO.DriveInfo([IO.Path]::GetPathRoot($task))
if ($drive.AvailableFreeSpace -lt 400MB) { throw 'Less than 400 MB free in task scratch. Stop without deleting anything.' }
Add-Type -AssemblyName System.IO.Compression.FileSystem
New-Item -ItemType Directory -Path $kit | Out-Null
$zip = [IO.Compression.ZipFile]::OpenRead($parentClean)
try {
    foreach ($entry in $zip.Entries) {
        $target = [IO.Path]::GetFullPath((Join-Path $kit $entry.FullName.Replace('/','\')))
        if (-not $target.StartsWith($kit + '\',[StringComparison]::OrdinalIgnoreCase)) { throw 'Archive target escapes new kit.' }
        if (-not $entry.FullName.StartsWith($parentLabel + '/',[StringComparison]::Ordinal)) { throw 'Unexpected parent Clean archive layout.' }
    }
} finally { $zip.Dispose() }
[IO.Compression.ZipFile]::ExtractToDirectory($parentClean,$kit)
$donor = [IO.Path]::GetFullPath((Join-Path $kit $parentLabel))
$runtime = [IO.Path]::GetFullPath((Join-Path $kit $label))
if (-not $donor.StartsWith($kit + '\',[StringComparison]::OrdinalIgnoreCase) -or
    -not $runtime.StartsWith($kit + '\',[StringComparison]::OrdinalIgnoreCase)) { throw 'Runtime rename escapes new staging kit.' }
if (-not (Test-Path -LiteralPath (Join-Path $donor 'ZXMAK2.exe') -PathType Leaf)) { throw 'Parent EXE missing after extraction.' }
Move-Item -LiteralPath $donor -Destination $runtime
$original = @{}
foreach ($file in Get-ChildItem -LiteralPath $runtime -Recurse -File) {
    $relative = $file.FullName.Substring($runtime.Length + 1)
    $original[$relative] = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash
}
foreach ($relative in $replaced) {
    if (-not $original.ContainsKey($relative)) { throw "Unexpected replacement target: $relative" }
    Copy-Item -LiteralPath (Join-Path $built ([IO.Path]::GetFileName($relative))) -Destination (Join-Path $runtime $relative) -Force
}
# This is only the old label in the newly extracted disposable copy, not an installed file.
$oldInstructions = [IO.Path]::GetFullPath((Join-Path $runtime 'V100_TEST_RU.txt'))
if (-not $oldInstructions.StartsWith($runtime + '\',[StringComparison]::OrdinalIgnoreCase)) { throw 'Unexpected instruction target.' }
if (Test-Path -LiteralPath $oldInstructions -PathType Leaf) { Remove-Item -LiteralPath $oldInstructions }
foreach ($relative in $original.Keys) {
    if ($replaced -contains $relative -or $relative -eq 'V100_TEST_RU.txt') { continue }
    if ((Get-FileHash -LiteralPath (Join-Path $runtime $relative) -Algorithm SHA256).Hash -ne $original[$relative]) { throw "Unrelated parent runtime file changed: $relative" }
}
$instructions = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'USER_INSTRUCTIONS_RU.txt') -Raw -Encoding UTF8
$utf8bom = New-Object Text.UTF8Encoding($true)
foreach ($file in @((Join-Path $kit 'START_HERE_RU.txt'),(Join-Path $runtime 'V101_TEST_RU.txt'))) { [IO.File]::WriteAllText($file,$instructions,$utf8bom) }
foreach ($directory in @('Sources','Rollback','Verification')) { New-Item -ItemType Directory -Path (Join-Path $kit $directory) | Out-Null }
# Fail before creating distributable ZIPs if the exact staged entry point cannot use the x86 dependencies.
& $gate -Runtime $runtime | Tee-Object -FilePath (Join-Path $kit 'Verification\architecture-gate.txt')
if (-not $?) { throw 'Runtime architecture gate failed.' }
[IO.Compression.ZipFile]::CreateFromDirectory($runtime,(Join-Path $kit ($label+'-Clean.zip')),[IO.Compression.CompressionLevel]::Optimal,$true)
$zip = [IO.Compression.ZipFile]::Open((Join-Path $kit $overlayName),[IO.Compression.ZipArchiveMode]::Create)
try {
    foreach ($relative in $overlayFiles) { [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip,(Join-Path $runtime $relative),$relative.Replace('\','/'),[IO.Compression.CompressionLevel]::Optimal) | Out-Null }
    [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip,(Join-Path $runtime 'V101_TEST_RU.txt'),'V101_TEST_RU.txt',[IO.Compression.CompressionLevel]::Optimal) | Out-Null
} finally { $zip.Dispose() }
Copy-Item -LiteralPath $baseZip -Destination (Join-Path $kit 'Sources\Accepted-0.99-c453f270.zip')
Copy-Item -LiteralPath $rollbackZip -Destination (Join-Path $kit 'Rollback\ZXMAK2-Redux-0.99-Clean.zip')
# The exact source archive includes current build/gate/package helpers. Historical AudioV100 helpers remain as provenance only.
$sourceHelpers = Join-Path $source 'tools\AudioV101'
New-Item -ItemType Directory -Path $sourceHelpers -Force | Out-Null
foreach ($file in Get-ChildItem -LiteralPath $PSScriptRoot -File) {
    $destination = Join-Path $sourceHelpers $file.Name
    if (-not $file.FullName.Equals($destination,[StringComparison]::OrdinalIgnoreCase)) { Copy-Item -LiteralPath $file.FullName -Destination $destination -Force }
}
$sourceArchiveName = 'Sources\ZXMAK2-Redux-v101-Test-Source.zip'
$zip = [IO.Compression.ZipFile]::Open((Join-Path $kit $sourceArchiveName),[IO.Compression.ZipArchiveMode]::Create)
try {
    foreach ($file in Get-ChildItem -LiteralPath $source -Recurse -File) {
        $relative = $file.FullName.Substring($source.Length + 1).Replace('\','/')
        if ($relative -match '(^|/)(bin|obj|\.git)(/|$)') { continue }
        if (($file.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) { throw "Linked source file is not allowed: $relative" }
        [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip,$file.FullName,$relative,[IO.Compression.CompressionLevel]::Optimal) | Out-Null
    }
} finally { $zip.Dispose() }
foreach ($name in @('VERIFICATION.txt','SOURCE_CHANGES.txt','build-final.log','FINAL_CHECKS.txt','source-scope.txt')) {
    if (Test-Path -LiteralPath (Join-Path $task $name) -PathType Leaf) { Copy-Item -LiteralPath (Join-Path $task $name) -Destination (Join-Path $kit 'Verification') }
}
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'BUILD_AND_TEST.txt') -Destination (Join-Path $kit 'Verification')
# Only curated evidence directories are included, never runtime copies, probe EXEs, user media or arbitrary scratch files.
foreach ($evidence in @(
    @{From=(Join-Path $task 'Evidence'); To='Verification\Current'},
    @{From=(Join-Path $parent 'Verification'); To='Verification\Inherited-v100'},
    @{From=$sdEvidence; To='Verification\Inherited-v100-SD'})) {
    if (-not (Test-Path -LiteralPath $evidence.From -PathType Container)) { continue }
    foreach ($file in Get-ChildItem -LiteralPath $evidence.From -Recurse -File) {
        if ($file.Extension -notin @('.txt','.log','.json','.png','.cs','.ps1')) { continue }
        $relative = $file.FullName.Substring($evidence.From.Length + 1)
        $destination = Join-Path $kit ($evidence.To + '\' + $relative)
        New-Item -ItemType Directory -Path (Split-Path -Parent $destination) -Force | Out-Null
        Copy-Item -LiteralPath $file.FullName -Destination $destination
    }
}
$binaryEvidence = foreach ($relative in ($original.Keys | Sort-Object)) {
    if ([IO.Path]::GetExtension($relative) -notin @('.exe','.dll')) { continue }
    $hash=(Get-FileHash -LiteralPath (Join-Path $runtime $relative) -Algorithm SHA256).Hash
    [ordered]@{file=$relative; parent_v100_sha256=$original[$relative]; v101_sha256=$hash; changed=($hash -ne $original[$relative])}
}
$binaryEvidence | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $kit 'Verification\runtime-binaries-vs-v100.json') -Encoding UTF8
if (@($binaryEvidence | Where-Object { $_.changed }).Count -ne 2) { throw 'Expected exactly two changed runtime binaries versus v100.' }
if (@($binaryEvidence).Count -ne 37) { throw 'Unexpected runtime binary inventory.' }
$provenance = @(
    'v101 TEST. Not user accepted. Current test results: VERIFICATION.txt.',
    ('Accepted source: ' + $baseSha),
    ('Parent v100 Clean SHA256: ' + $donors[$parentClean]),
    ('Parent v100 complete source SHA256: ' + $donors[$parentSource]),
    'v101 source is the included full snapshot, based on that exact v100 source, not the active dirty branch.',
    'Only ZXMAK2.exe and ZXMAK2.Host.WinForms.dll replaced versus v100; all other 35 runtime binaries are byte-identical.',
    'Test.exe remains the accepted packaged binary. Its project source is corrected for future x86 rebuilds.',
    'Inherited-v100 and Inherited-v100-SD are historical proof, not new runs or successful original v100 EXE-startup proof.',
    'The old v100 startup defect was missed by x86 probe launchers; see current actual-entry-point verification.',
    'tools/AudioV100 packaging/build labels are historical. Current instructions: tools/AudioV101/BUILD_AND_TEST.txt.'
)
$provenance | Set-Content -LiteralPath (Join-Path $kit 'Verification\PROVENANCE.txt') -Encoding UTF8
$result = [ordered]@{
    build_id = 'v101-Audio-Performance-Test-20261113'
    source_identity = "Accepted 0.99 $baseSha -> exact v100 source SHA256 $($donors[$parentSource]) -> included full v101 snapshot. Active dirty branch preserved. Vendored ZX-OmniSound 08ce287380b29acf8abc1eebeeff6ffdc924e876 unchanged."
    build_instructions = 'Source tools/AudioV101/BUILD_AND_TEST.txt. VS2022 MSBuild Release Any CPU; executable projects explicitly target x86. No binary CorFlags patch. v100 Clean plus ZXMAK2.exe and Host.WinForms.dll; other 35 binaries unchanged.'
    verification = 'See current Verification/VERIFICATION.txt and architecture-gate.txt. Historical v100 timing/PCM/SD results are separately labelled inherited evidence. Packaging alone is not actual EXE startup or affected-PC acceptance.'
    limitations = 'TEST, not accepted. Windows 7, affected PCs and subjective audio acceptance require separate results. No universal sound-fix promise. Diagnostic recording adds overhead.'
    rollback = 'Existing installations/media untouched. Close v101 copy and use accepted 0.99. Clean 0.99 rollback included. Optional overlay only for a COPY of 0.99, 0.99 D1 or v100; external media references are not copied.'
    user_accepted = $false
    required_files = @('START_HERE_RU.txt',($label+'-Clean.zip'),$overlayName,$sourceArchiveName.Replace('\','/'),
        'Sources/Accepted-0.99-c453f270.zip','Rollback/ZXMAK2-Redux-0.99-Clean.zip','Verification/VERIFICATION.txt',
        'Verification/SOURCE_CHANGES.txt','Verification/BUILD_AND_TEST.txt','Verification/architecture-gate.txt',($label+'/ZXMAK2.exe'))
}
$result | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $metadata -Encoding UTF8
Write-Output "Prepared UNREGISTERED test kit: $kit"
Write-Output "Metadata: $metadata"
Write-Output 'Next: independently verify source/archive and ACTUAL EXE startup, then workspace_guard publish --category Builds and verify. No automatic cleanup or GitHub publication.'
