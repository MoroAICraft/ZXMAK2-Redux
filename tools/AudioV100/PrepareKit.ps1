[CmdletBinding()]
param([Parameter(Mandatory=$true)][string]$TaskRoot)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$workspace = Get-Content -LiteralPath 'L:\MoroAICraft\_docs\workspace.json' -Raw | ConvertFrom-Json
$project = [IO.Path]::GetFullPath($workspace.projects.'ZXMAK2-Redux'.active).TrimEnd('\')
$task = [IO.Path]::GetFullPath($TaskRoot).TrimEnd('\')
if ($task -ne (Join-Path $project 'tmp\audio-v100-20261113')) { throw 'Unexpected investigation root; do not change release paths implicitly.' }
& 'C:\Users\Moro\.local\bin\python3.12.exe' 'L:\MoroAICraft\_tools\workspace_guard.py' check ZXMAK2-Redux
if ($LASTEXITCODE -ne 0) { throw 'Workspace check failed' }
$baseSha = 'c453f270b30a777f49c48638a254c8f9fd522d38'
if ((& git -C $project rev-parse origin/main).Trim() -ne $baseSha) { throw 'Accepted source reference changed; recheck status.' }
$source = Join-Path $task 'source'
$built = Join-Path $task 'built-final'
$kit = Join-Path $task 'kit'
$metadata = Join-Path $task 'metadata.json'
if ((Test-Path -LiteralPath $kit) -or (Test-Path -LiteralPath $metadata)) { throw 'Kit or metadata already exists; preserve it and choose a separately approved revision.' }
$releaseRoot = [IO.Path]::GetFullPath($workspace.release_root)
$clean = Join-Path $releaseRoot 'ZXMAK2-Redux\Milestones\0.99\ZXMAK2-Redux-0.99-Clean.zip'
$baseZip = Join-Path $project 'tmp\audio-diagnostics-099-20261111\base-c453f270.zip'
$label = 'ZXMAK2-Redux-v100-Audio-Performance-Test'
$overlayName = 'v100-Test-Overlay-for-COPY-of-0.99.zip'
$changed = @('ZXMAK2.exe','Lib\Managed\ZXMAK2.Hardware.dll','Lib\Managed\ZXMAK2.Engine.dll',
    'Lib\Managed\ZXMAK2.Host.dll','Lib\Managed\ZXMAK2.Host.Presentation.dll','Lib\Managed\ZXMAK2.Host.WinForms.dll')
foreach ($file in @($clean,$baseZip,(Join-Path $task 'VERIFICATION.txt'),(Join-Path $task 'SOURCE_CHANGES.txt'),
    (Join-Path $task 'build-final.log'),(Join-Path $source 'src\ZXVM.sln'))) {
    if (-not (Test-Path -LiteralPath $file -PathType Leaf)) { throw "Required input missing: $file" }
}
foreach ($relative in $changed) {
    if (-not (Test-Path -LiteralPath (Join-Path $built ([IO.Path]::GetFileName($relative))) -PathType Leaf)) { throw "Built binary missing: $relative" }
}
# Conservative scratch budget; never free space by deleting historical/user files.
$drive = New-Object IO.DriveInfo([IO.Path]::GetPathRoot($task))
if ($drive.AvailableFreeSpace -lt 300MB) { throw 'Less than300MB free in scratch; stop without deleting anything.' }
Add-Type -AssemblyName System.IO.Compression.FileSystem
New-Item -ItemType Directory -Path $kit | Out-Null
# Validate archive targets before extraction, and require the known Clean wrapper.
$zip = [IO.Compression.ZipFile]::OpenRead($clean)
try {
    foreach ($entry in $zip.Entries) {
        $target = [IO.Path]::GetFullPath((Join-Path $kit $entry.FullName.Replace('/','\')))
        if (-not $target.StartsWith($kit + '\',[StringComparison]::OrdinalIgnoreCase)) { throw 'Archive path escapes new kit.' }
        if (-not $entry.FullName.StartsWith('ZXMAK2-Redux-0.99-Clean/',[StringComparison]::Ordinal)) { throw 'Unexpected accepted Clean layout.' }
    }
} finally { $zip.Dispose() }
[IO.Compression.ZipFile]::ExtractToDirectory($clean,$kit)
$donor = Join-Path $kit 'ZXMAK2-Redux-0.99-Clean'
$runtime = Join-Path $kit $label
if (-not (Test-Path -LiteralPath (Join-Path $donor 'ZXMAK2.exe'))) { throw 'Accepted EXE missing after extraction.' }
# Both exact paths were resolved under the newly created kit, not a user directory.
Move-Item -LiteralPath $donor -Destination $runtime
$original = @{}
foreach ($file in Get-ChildItem -LiteralPath $runtime -Recurse -File) {
    $relative = $file.FullName.Substring($runtime.Length + 1)
    $original[$relative] = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash
}
foreach ($relative in $changed) {
    if (-not $original.ContainsKey($relative)) { throw "Unexpected replacement target: $relative" }
    Copy-Item -LiteralPath (Join-Path $built ([IO.Path]::GetFileName($relative))) -Destination (Join-Path $runtime $relative) -Force
}
foreach ($relative in $original.Keys) {
    if ($changed -contains $relative) { continue }
    if ((Get-FileHash -LiteralPath (Join-Path $runtime $relative) -Algorithm SHA256).Hash -ne $original[$relative]) { throw "Unrelated runtime file changed: $relative" }
}
$instructions = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'USER_INSTRUCTIONS_RU.txt') -Raw -Encoding UTF8
$utf8bom = New-Object Text.UTF8Encoding($true)
foreach ($file in @((Join-Path $kit 'START_HERE_RU.txt'),(Join-Path $runtime 'V100_TEST_RU.txt'))) { [IO.File]::WriteAllText($file,$instructions,$utf8bom) }
[IO.Compression.ZipFile]::CreateFromDirectory($runtime,(Join-Path $kit ($label+'-Clean.zip')),[IO.Compression.CompressionLevel]::Optimal,$true)
$zip = [IO.Compression.ZipFile]::Open((Join-Path $kit $overlayName),[IO.Compression.ZipArchiveMode]::Create)
try {
    foreach ($relative in $changed) { [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip,(Join-Path $runtime $relative),$relative.Replace('\','/'),[IO.Compression.CompressionLevel]::Optimal) | Out-Null }
    [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip,(Join-Path $runtime 'V100_TEST_RU.txt'),'V100_TEST_RU.txt',[IO.Compression.CompressionLevel]::Optimal) | Out-Null
} finally { $zip.Dispose() }
foreach ($directory in @('Sources','Rollback','Verification')) { New-Item -ItemType Directory -Path (Join-Path $kit $directory) | Out-Null }
Copy-Item -LiteralPath $baseZip -Destination (Join-Path $kit 'Sources\Accepted-0.99-c453f270.zip')
Copy-Item -LiteralPath $clean -Destination (Join-Path $kit 'Rollback\ZXMAK2-Redux-0.99-Clean.zip')
# Include current reproducibility helpers before taking the exact dirty snapshot.
$sourceHelpers = Join-Path $source 'tools\AudioV100'
New-Item -ItemType Directory -Path $sourceHelpers -Force | Out-Null
foreach ($file in Get-ChildItem -LiteralPath $PSScriptRoot -File) {
    $helperDestination = Join-Path $sourceHelpers $file.Name
    if (-not $file.FullName.Equals($helperDestination,[StringComparison]::OrdinalIgnoreCase)) {
        Copy-Item -LiteralPath $file.FullName -Destination $helperDestination -Force
    }
}
$sourceArchiveName = 'Sources\ZXMAK2-Redux-v100-Test-Source.zip'
$zip = [IO.Compression.ZipFile]::Open((Join-Path $kit $sourceArchiveName),[IO.Compression.ZipArchiveMode]::Create)
try {
    foreach ($file in Get-ChildItem -LiteralPath $source -Recurse -File) {
        $relative = $file.FullName.Substring($source.Length + 1).Replace('\','/')
        if ($relative -match '(^|/)(bin|obj|\.git)(/|$)') { continue }
        if (($file.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) { throw "Linked source file is not allowed: $relative" }
        [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip,$file.FullName,$relative,[IO.Compression.CompressionLevel]::Optimal) | Out-Null
    }
} finally { $zip.Dispose() }
foreach ($name in @('VERIFICATION.txt','SOURCE_CHANGES.txt','build-final.log','source-scope.txt','FINAL_CHECKS.txt')) {
    if (Test-Path -LiteralPath (Join-Path $task $name)) { Copy-Item -LiteralPath (Join-Path $task $name) -Destination (Join-Path $kit 'Verification') }
}
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'BUILD_AND_TEST.txt') -Destination (Join-Path $kit 'Verification')
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'HISTORY.txt') -Destination (Join-Path $kit 'Verification')
foreach ($evidence in @('baseline\diagnostics','candidate\diagnostics','profile','fetch-probe','tape-functional')) {
    $evidenceRoot = Join-Path $task $evidence
    if (-not (Test-Path -LiteralPath $evidenceRoot -PathType Container)) { continue }
    foreach ($file in Get-ChildItem -LiteralPath $evidenceRoot -Recurse -File) {
        if ($file.Extension -notin @('.txt','.log')) { continue }
        $relative = $file.FullName.Substring($evidenceRoot.Length + 1)
        if ($relative -match '(^|\\)(sd[^\\]*|media[^\\]*|seed[^\\]*|fixture[^\\]*|Data|release|source|Lib)(\\)') { continue }
        $destination = Join-Path $kit ('Verification\evidence\'+$evidence+'\'+$relative)
        New-Item -ItemType Directory -Path (Split-Path -Parent $destination) -Force | Out-Null
        Copy-Item -LiteralPath $file.FullName -Destination $destination
    }
}
foreach ($directory in Get-ChildItem -LiteralPath $task -Directory -Filter 'report-probe-v100*') {
    foreach ($file in Get-ChildItem -LiteralPath $directory.FullName -File) {
        if ($file.Extension -notin @('.txt','.log') -and $file.Name -ne 'report-ui.png') { continue }
        Copy-Item -LiteralPath $file.FullName -Destination (Join-Path $kit ('Verification\'+$directory.Name+'-'+$file.Name))
    }
}
$binaryEvidence = foreach ($relative in ($original.Keys | Sort-Object)) {
    if ([IO.Path]::GetExtension($relative) -notin @('.exe','.dll')) { continue }
    $hash=(Get-FileHash -LiteralPath (Join-Path $runtime $relative) -Algorithm SHA256).Hash
    [ordered]@{file=$relative; baseline_sha256=$original[$relative]; test_sha256=$hash; changed=($hash -ne $original[$relative])}
}
$binaryEvidence | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $kit 'Verification\runtime-binaries.json') -Encoding UTF8
$result = [ordered]@{
    build_id = 'v100-Audio-Performance-Test-20261113'
    source_identity = "Accepted0.99 $baseSha plus exact included v100 candidate snapshot; dirty active branch preserved. Vendored ZX-OmniSound08ce287380b29acf8abc1eebeeff6ffdc924e876 unchanged."
    build_instructions = 'See source tools/AudioV100/BUILD_AND_TEST.txt. VS2022 MSBuild Release AnyCPU /m:1 /nr:false /p:UseSharedCompilation=false. Accepted0.99 Clean plus EXE and five specified managed DLLs. No new native dependency.'
    verification = 'See Verification/VERIFICATION.txt, SOURCE_CHANGES.txt and preserved text evidence. Packaging alone does not establish source-rebuild or affected-PC acceptance.'
    limitations = 'Separate test candidate, not universal sound fix. No affected-PC/Windows7/subjective acceptance implied. Headless timing checks are not audio-endpoint tests. SD export checks may be space-limited as explicitly recorded. Diagnostic recording has overhead.'
    rollback = 'Original installation/media untouched. Close v100 copy and run accepted0.99; Clean rollback included. Overlay only for a COPY of0.99 or0.99D1; external media references remain external, do not save changes to working originals.'
    user_accepted = $false
    required_files = @('START_HERE_RU.txt',($label+'-Clean.zip'),$overlayName,$sourceArchiveName.Replace('\','/'),
        'Sources/Accepted-0.99-c453f270.zip','Rollback/ZXMAK2-Redux-0.99-Clean.zip','Verification/VERIFICATION.txt',
        'Verification/SOURCE_CHANGES.txt','Verification/BUILD_AND_TEST.txt',($label+'/ZXMAK2.exe'))
}
$result | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $metadata -Encoding UTF8
Write-Output "Prepared UNREGISTERED test kit: $kit"
Write-Output "Metadata: $metadata"
Write-Output 'Next: separately verify source/runtime, then workspace_guard publish --category Builds and verify. No automatic cleanup or GitHub publication.'
