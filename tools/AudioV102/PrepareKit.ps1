[CmdletBinding()]
param([string]$TaskRoot='L:\MoroAICraft\ZXMAK2-Redux\tmp\audio-v102-20261123')
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
$workspace=Get-Content -LiteralPath 'L:\MoroAICraft\_docs\workspace.json' -Raw | ConvertFrom-Json
$project=[IO.Path]::GetFullPath($workspace.projects.'ZXMAK2-Redux'.active).TrimEnd('\')
$task=[IO.Path]::GetFullPath($TaskRoot).TrimEnd('\')
if ($task -ne (Join-Path $project 'tmp\audio-v102-20261123')) { throw 'Unexpected staging path' }
& 'C:\Users\Moro\.local\bin\python3.12.exe' 'L:\MoroAICraft\_tools\workspace_guard.py' check ZXMAK2-Redux
if ($LASTEXITCODE -ne 0) { throw 'Workspace check failed' }
$parent=Join-Path $workspace.release_root 'ZXMAK2-Redux\Builds\v101-Audio-Performance-Test-20261113'
$donor=Join-Path $parent 'ZXMAK2-Redux-v101-Audio-Performance-Test-Clean.zip'
$sourceDonor=Join-Path $parent 'Sources\ZXMAK2-Redux-v101-Test-Source.zip'
$donors=@{
 $donor='AE1C7E11FA179C52628DC0AB737AC2C0050419E916EF6BD03D5085E3E636CD84'
 $sourceDonor='FD81D96F603EFE3178FF5889EB12D38FF05EE36BF65B7578313DA2D62AD3B9C9'
 (Join-Path $parent 'Sources\Accepted-0.99-c453f270.zip')='F7BDD7BDAD2321774DCED2E29B6F7E73D403290BF6AADD11F7417908BC1AE8CE'
 (Join-Path $parent 'Rollback\ZXMAK2-Redux-0.99-Clean.zip')='D04B8420324F53BEDEB194A5BA923A43F7E83D9FE2EB3E53A68336AB3BF74301'
}
foreach($p in $donors.Keys) { if ((Get-FileHash -LiteralPath $p).Hash -ne $donors[$p]) { throw "Changed donor: $p" } }
$kit=Join-Path $task 'kit'; $metadata=Join-Path $task 'metadata.json'
if ((Test-Path -LiteralPath $kit) -or (Test-Path -LiteralPath $metadata)) { throw 'Kit already exists; preserve it' }
$source=Join-Path $task 'source'; $candidate=Join-Path $task 'candidate\release'
$label='ZXMAK2-Redux-v102-Audio-Performance-Test'
$runtime=Join-Path $kit $label
$replaced=@('ZXMAK2.exe','Lib\Managed\ZXMAK2.Hardware.dll','Lib\Managed\ZXMAK2.Host.WinForms.dll','Lib\Native\omni_opn.dll')
foreach($p in @('VERIFICATION.txt','SOURCE_CHANGES.txt','BUILD_AND_TEST.txt','START_HERE_RU.txt')) {
 if (-not(Test-Path -LiteralPath (Join-Path $task $p) -PathType Leaf)) { throw "Report missing: $p" }
}
if ([Diagnostics.FileVersionInfo]::GetVersionInfo("$candidate\ZXMAK2.exe").FileVersion -ne '0.102.0.0') { throw 'Not v102' }
if ((Get-FileHash -LiteralPath "$candidate\Lib\Native\omni_opn.dll").Hash -ne (Get-FileHash -LiteralPath "$source\src\ZX-OmniSound\native\YmfmOpn\omni_opn.dll").Hash) { throw 'Native source payload and runtime differ' }
Add-Type -AssemblyName System.IO.Compression.FileSystem
New-Item -ItemType Directory -Path $runtime | Out-Null
$original=@{}
$zip=[IO.Compression.ZipFile]::OpenRead($donor)
try {
 foreach($entry in $zip.Entries) {
  $prefix='ZXMAK2-Redux-v101-Audio-Performance-Test/'
  if (-not $entry.FullName.StartsWith($prefix,[StringComparison]::Ordinal)) { throw 'Unexpected Clean layout' }
  $rel=$entry.FullName.Substring($prefix.Length).Replace('/','\')
  if (-not $rel -or $entry.FullName.EndsWith('/')) { continue }
  $target=[IO.Path]::GetFullPath((Join-Path $runtime $rel))
  if (-not $target.StartsWith($runtime+'\',[StringComparison]::OrdinalIgnoreCase)) { throw 'Unsafe ZIP entry' }
  # Obsolete instructions are not extracted; immutable donor is untouched.
  if ($rel -eq 'V101_TEST_RU.txt') { continue }
  New-Item -ItemType Directory -Path (Split-Path -Parent $target) -Force | Out-Null
  [IO.Compression.ZipFileExtensions]::ExtractToFile($entry,$target,$false)
  $original[$rel]=(Get-FileHash -LiteralPath $target).Hash
 }
} finally { $zip.Dispose() }
foreach($rel in $replaced) { Copy-Item -LiteralPath (Join-Path $candidate $rel) -Destination (Join-Path $runtime $rel) -Force }
Copy-Item -LiteralPath "$task\START_HERE_RU.txt" -Destination "$runtime\V102_TEST_RU.txt"
Copy-Item -LiteralPath "$task\START_HERE_RU.txt" -Destination "$kit\START_HERE_RU.txt"
foreach($name in @('Sources','Rollback','Verification')) { New-Item -ItemType Directory -Path "$kit\$name" | Out-Null }
$inventory=foreach($rel in ($original.Keys | Sort-Object)) {
 $hash=(Get-FileHash -LiteralPath (Join-Path $runtime $rel)).Hash
 if ($hash -ne $original[$rel] -and $replaced -notcontains $rel) { throw "Unrelated file changed: $rel" }
 if ([IO.Path]::GetExtension($rel) -in @('.dll','.exe')) {
  [ordered]@{file=$rel;v101=$original[$rel];v102=$hash;changed=($hash -ne $original[$rel])}
 }
}
if (@($inventory).Count -ne 37 -or @($inventory | Where-Object {$_.changed}).Count -ne 4) { throw 'Wrong binary scope' }
$inventory | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath "$kit\Verification\runtime-binaries-vs-v101.json" -Encoding UTF8
& "$project\tools\AudioV101\CheckRuntimeArchitecture.ps1" -Runtime $runtime | Tee-Object -FilePath "$kit\Verification\architecture-gate.txt"
if (-not $?) { throw 'Architecture gate failed' }
[IO.Compression.ZipFile]::CreateFromDirectory($runtime,"$kit\$label-Clean.zip",[IO.Compression.CompressionLevel]::Optimal,$true)
$overlayName='v102-Test-Overlay-for-COPY-of-v101.zip'
$zip=[IO.Compression.ZipFile]::Open("$kit\$overlayName",[IO.Compression.ZipArchiveMode]::Create)
try {
 foreach($rel in $replaced+@('V102_TEST_RU.txt')) { [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip,(Join-Path $runtime $rel),$rel.Replace('\','/'),[IO.Compression.CompressionLevel]::Optimal) | Out-Null }
} finally { $zip.Dispose() }
Copy-Item -LiteralPath "$parent\Sources\Accepted-0.99-c453f270.zip" -Destination "$kit\Sources"
Copy-Item -LiteralPath $sourceDonor -Destination "$kit\Sources\Parent-v101-Source.zip"
Copy-Item -LiteralPath "$parent\Rollback\ZXMAK2-Redux-0.99-Clean.zip" -Destination "$kit\Rollback"
Copy-Item -LiteralPath $donor -Destination "$kit\Rollback\ZXMAK2-Redux-v101-Clean.zip"
$helpers=Join-Path $source 'tools\AudioV102'
New-Item -ItemType Directory -Path $helpers -Force | Out-Null
foreach($f in Get-ChildItem -LiteralPath $PSScriptRoot -File) { Copy-Item -LiteralPath $f.FullName -Destination (Join-Path $helpers $f.Name) -Force }
foreach($name in @('VERIFICATION.txt','SOURCE_CHANGES.txt','BUILD_AND_TEST.txt')) { Copy-Item -LiteralPath "$task\$name" -Destination "$kit\Verification" }
Copy-Item -LiteralPath "$task\BUILD_AND_TEST.txt" -Destination "$helpers\BUILD_AND_TEST.txt" -Force
$sourceName='Sources\ZXMAK2-Redux-v102-Test-Source.zip'
$zip=[IO.Compression.ZipFile]::Open((Join-Path $kit $sourceName),[IO.Compression.ZipArchiveMode]::Create)
try {
 foreach($f in Get-ChildItem -LiteralPath $source -Recurse -File) {
  $rel=$f.FullName.Substring($source.Length+1).Replace('\','/')
  if($rel -match '(^|/)(bin|obj|\.git)(/|$)') { continue }
  if(($f.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) { throw "Linked source: $rel" }
  [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip,$f.FullName,$rel,[IO.Compression.CompressionLevel]::Optimal) | Out-Null
 }
} finally { $zip.Dispose() }
# Curated reports/logs only. Never ship scratch runtime/media or screenshots of private folders.
foreach($tree in @('evidence','probes')) {
 foreach($f in Get-ChildItem -LiteralPath "$task\$tree" -Recurse -File) {
  if($f.Extension -notin @('.txt','.log','.csv')) { continue }
  if($f.FullName -match '\\(release|runtime|Data|fixture)\\') { continue }
  $rel=$f.FullName.Substring(("$task\$tree").Length+1)
  $dest=Join-Path $kit "Verification\Current\$tree\$rel"
  New-Item -ItemType Directory -Path (Split-Path -Parent $dest) -Force | Out-Null
  Copy-Item -LiteralPath $f.FullName -Destination $dest
 }
}
$meta=[ordered]@{
 build_id='v102-Audio-Performance-Test-20261123'
 source_identity='Accepted/public 0.99 c453f270b30a777f49c48638a254c8f9fd522d38 -> exact v101 Source FD81D96F603EFE3178FF5889EB12D38FF05EE36BF65B7578313DA2D62AD3B9C9 -> included full v102 snapshot. Dirty active branch preserved. Vendored OmniSound 08ce287380b29acf8abc1eebeeff6ffdc924e876 plus documented native bridge optimization.'
 build_instructions='Verification/BUILD_AND_TEST.txt. VS2022 MSBuild Release Any CPU, explicit x86 entries; Zig 0.15.2 x86 native bridge. Retain all unmodified v101 runtime binaries.'
 verification='Verification/VERIFICATION.txt and current logs. Exact PCM/state/timing and local runtime checks are distinct from affected-PC acceptance.'
 limitations='TEST ONLY. No affected notebook/desktop or Windows7 retest. No promise of eliminating every audio interruption. See explicit unperformed checks.'
 rollback='Installed copies and working media untouched. Close test copy and use accepted 0.99 or prior v101; both Clean archives included. Overlay only for a COPY of v101.'
 user_accepted=$false
 required_files=@('START_HERE_RU.txt',"$label-Clean.zip",$overlayName,$sourceName.Replace('\','/'),'Sources/Parent-v101-Source.zip','Sources/Accepted-0.99-c453f270.zip','Rollback/ZXMAK2-Redux-0.99-Clean.zip','Rollback/ZXMAK2-Redux-v101-Clean.zip','Verification/VERIFICATION.txt','Verification/FINAL_CHECKS.txt','Verification/SOURCE_CHANGES.txt','Verification/BUILD_AND_TEST.txt','Verification/architecture-gate.txt',"$label/ZXMAK2.exe")
}
$meta | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $metadata -Encoding UTF8
Write-Output "Prepared, not registered: $kit"
Write-Output 'Verify actual Clean EXE and source rebuild, then workspace_guard publish/verify. No GitHub action.'
