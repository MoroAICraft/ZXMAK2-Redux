param(
    [Parameter(Mandatory=$true)][string]$TaskRoot,
    [Parameter(Mandatory=$true)][string]$BaselineCleanZip
)
$ErrorActionPreference='Stop'
$repo=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
$task=[IO.Path]::GetFullPath($TaskRoot)
if(-not $task.StartsWith($repo+'\tmp\',[StringComparison]::OrdinalIgnoreCase)){throw 'Use an isolated project tmp task directory.'}
$kit=Join-Path $task 'kit'
if(Test-Path -LiteralPath $kit){throw 'Preserve existing kit; use a fresh staging root/revision.'}
foreach($required in @('source\src\ZXVM.sln','built\ZXMAK2.Host.dll','built\ZXMAK2.Host.WinForms.dll',
    'public-baseline-source.zip','TAPE_VERIFICATION.txt')) {
    if(-not(Test-Path -LiteralPath (Join-Path $task $required))){throw "Missing prerequisite $required"}
}
Add-Type -AssemblyName System.IO.Compression.FileSystem
New-Item -ItemType Directory -Path $kit | Out-Null
foreach($dir in @('Sources','Rollback','Diagnostics')){New-Item -ItemType Directory -Path (Join-Path $kit $dir) | Out-Null}
$runtime=Join-Path $kit 'ZXMAK2-Redux-v99-Audio-Stability-TEST'
[IO.Compression.ZipFile]::ExtractToDirectory($BaselineCleanZip,(Join-Path $task 'shipping-clean-extracted'))
$roots=@(Get-ChildItem -LiteralPath (Join-Path $task 'shipping-clean-extracted') -Directory)
if($roots.Count -ne 1){throw 'Expected exactly one Clean runtime root'}
Copy-Item -LiteralPath $roots[0].FullName -Destination $runtime -Recurse
foreach($dll in @('ZXMAK2.Host.dll','ZXMAK2.Host.WinForms.dll')) {
    Copy-Item -LiteralPath (Join-Path $task ('built\'+$dll)) -Destination (Join-Path $runtime ('Lib\Managed\'+$dll))
}
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'V99_TEST.txt') -Destination (Join-Path $runtime 'V99_TEST.txt')
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'V99_TEST.txt') -Destination (Join-Path $runtime 'README.txt')
Copy-Item -LiteralPath (Join-Path $repo 'docs\releases\AUDIO_V99_STABILITY_TEST.txt') -Destination (Join-Path $runtime 'Docs\AUDIO_V99_STABILITY_TEST.txt')
Copy-Item -LiteralPath (Join-Path $task 'TAPE_VERIFICATION.txt') -Destination (Join-Path $runtime 'Docs\TAPE_VERIFICATION.txt')
$binaryComparison=@()
foreach($file in (Get-ChildItem -LiteralPath $roots[0].FullName -Recurse -File | Where-Object {$_.Extension -in '.exe','.dll'})) {
    $rel=$file.FullName.Substring($roots[0].FullName.Length+1)
    $before=(Get-FileHash -LiteralPath $file.FullName).Hash
    $after=(Get-FileHash -LiteralPath (Join-Path $runtime $rel)).Hash
    $expected=$rel -in @('Lib\Managed\ZXMAK2.Host.dll','Lib\Managed\ZXMAK2.Host.WinForms.dll')
    if(($before -ne $after) -ne $expected){throw "Unexpected binary identity: $rel"}
    $binaryComparison += [pscustomobject]@{file=$rel;changed=$expected;baseline_sha256=$before;candidate_sha256=$after}
}
if($binaryComparison.Count -ne 37){throw 'Unexpected baseline executable inventory'}
$binaryComparison | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $kit 'Diagnostics\binary-comparison.json') -Encoding UTF8

# Archive exactly the tracked public snapshot entries, never obj/bin or user data.
$baseZip=[IO.Compression.ZipFile]::OpenRead((Join-Path $task 'public-baseline-source.zip'))
$sourceName='ZXMAK2-Redux-v99-Source'
$sourceZipPath=Join-Path $kit ('Sources\'+$sourceName+'.zip')
$sourceZip=[IO.Compression.ZipFile]::Open($sourceZipPath,[IO.Compression.ZipArchiveMode]::Create)
$sourceInventory=@()
try {
    foreach($entry in $baseZip.Entries) {
        if($entry.FullName.EndsWith('/')){continue}
        $inputFile=Join-Path (Join-Path $task 'source') $entry.FullName
        if(-not(Test-Path -LiteralPath $inputFile)){throw "Source snapshot entry missing: $($entry.FullName)"}
        [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($sourceZip,$inputFile,($sourceName+'/'+$entry.FullName),[IO.Compression.CompressionLevel]::Optimal) | Out-Null
        $sourceInventory += [pscustomobject]@{file=$entry.FullName;sha256=(Get-FileHash -LiteralPath $inputFile).Hash}
    }
    $extraFiles=@(Get-ChildItem -LiteralPath $PSScriptRoot -File)+
        @(Get-ChildItem -LiteralPath (Join-Path $repo 'tests\AudioV99') -File)+
        @((Get-Item -LiteralPath (Join-Path $repo 'docs\releases\AUDIO_V99_STABILITY_TEST.txt')))+
        @((Get-Item -LiteralPath (Join-Path $repo 'docs\history\AUDIO_V99_HISTORY_20261111.txt')))
    foreach($file in $extraFiles) {
        $rel=$file.FullName.Substring($repo.Length+1).Replace('\','/')
        if($sourceInventory.file -contains $rel){throw "Duplicate extra source: $rel"}
        [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($sourceZip,$file.FullName,($sourceName+'/'+$rel),[IO.Compression.CompressionLevel]::Optimal) | Out-Null
        $sourceInventory += [pscustomobject]@{file=$rel;sha256=(Get-FileHash -LiteralPath $file.FullName).Hash}
    }
} finally {$sourceZip.Dispose();$baseZip.Dispose()}
$sourceInventory | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $kit 'Sources\SOURCE_FILES_SHA256.json') -Encoding UTF8
Copy-Item -LiteralPath (Join-Path $task 'public-baseline-source.zip') -Destination (Join-Path $kit 'Sources\Base-e9c9e1f-Source.zip')
Copy-Item -LiteralPath $BaselineCleanZip -Destination (Join-Path $kit 'Rollback\ZXMAK2-Redux-0.98-Clean-r2.zip')
Copy-Item -LiteralPath (Join-Path $repo 'docs\releases\AUDIO_V99_STABILITY_TEST.txt') -Destination (Join-Path $kit 'REPORT_RU.txt')
Copy-Item -LiteralPath (Join-Path $task 'TAPE_VERIFICATION.txt') -Destination (Join-Path $kit 'TAPE_VERIFICATION.txt')
Copy-Item -LiteralPath (Join-Path $repo 'docs\history\AUDIO_V99_HISTORY_20261111.txt') -Destination (Join-Path $kit 'Diagnostics\HISTORY.txt')
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'BUILD_AND_CHECK.txt') -Destination (Join-Path $kit 'BUILD_AND_CHECK.txt')
foreach($file in (Get-ChildItem -LiteralPath (Join-Path $task 'diagnostics') -File)){Copy-Item -LiteralPath $file.FullName -Destination (Join-Path $kit 'Diagnostics')}
New-Item -ItemType Directory -Path (Join-Path $kit 'Diagnostics\regressions') | Out-Null
foreach($file in (Get-ChildItem -LiteralPath (Join-Path $task 'candidate\diagnostics') -File)){Copy-Item -LiteralPath $file.FullName -Destination (Join-Path $kit 'Diagnostics\regressions')}
foreach($variant in @('baseline','candidate')) {
    foreach($case in @('spectrum48','evo48')) {
        $target=Join-Path $kit ('Diagnostics\tape\'+$variant+'\'+$case)
        New-Item -ItemType Directory -Path $target -Force | Out-Null
        Copy-Item -LiteralPath (Join-Path $task ('tape-probe\'+$variant+'\'+$case+'\run.txt')) -Destination $target
    }
}
if(Test-Path -LiteralPath (Join-Path $task 'focused-repro-01\summary.json')) {
    $summary=Get-Content -LiteralPath (Join-Path $task 'focused-repro-01\summary.json') -Raw | ConvertFrom-Json
    if($summary.status -ne 'PASS'){throw 'Focused reproducibility runner did not pass'}
    $target=Join-Path $kit 'Diagnostics\focused-repro'
    New-Item -ItemType Directory -Path $target | Out-Null
    Copy-Item -LiteralPath (Join-Path $task 'focused-repro-01\logs') -Destination $target -Recurse
    foreach($name in @('summary.json','commands.jsonl','input-copy-sha256.csv','baseline-rename.txt')) {
        Copy-Item -LiteralPath (Join-Path $task ('focused-repro-01\'+$name)) -Destination $target
    }
}

# Exact guest output comparisons, excluding SD contents, player/ROM and settings.
$abZip=[IO.Compression.ZipFile]::Open((Join-Path $kit 'Diagnostics\NedoOS-AB-captures.zip'),[IO.Compression.ZipArchiveMode]::Create)
$abHashes=@()
try {
    foreach($card in @('ay','moon','tsfm')) {
        $before=Join-Path $task ('baseline\diagnostics\'+$card+'-v99-check')
        $after=Join-Path $task ('candidate\diagnostics\'+$card+'-v99-check')
        foreach($wav in (Get-ChildItem -LiteralPath $before -Filter '*.wav')) {
            $hash=(Get-FileHash -LiteralPath $wav.FullName).Hash
            if($hash -ne (Get-FileHash -LiteralPath (Join-Path $after $wav.Name)).Hash){throw "Guest PCM mismatch: $card/$($wav.Name)"}
            $abHashes += [pscustomobject]@{card=$card;file=$wav.Name;exact=$true;sha256=$hash}
        }
        foreach($variant in @('baseline','candidate')) {
            $dir=Join-Path $task ($variant+'\diagnostics\'+$card+'-v99-check')
            foreach($file in (Get-ChildItem -LiteralPath $dir -File | Where-Object {$_.Extension -in '.wav','.png' -or $_.Name -eq 'guest.txt'})) {
                [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($abZip,$file.FullName,($variant+'/'+$card+'/'+$file.Name),[IO.Compression.CompressionLevel]::Optimal) | Out-Null
            }
        }
    }
} finally {$abZip.Dispose()}
$abHashes | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $kit 'Diagnostics\guest-pcm-comparison.json') -Encoding UTF8
[IO.Compression.ZipFile]::CreateFromDirectory($runtime,(Join-Path $kit 'ZXMAK2-Redux-v99-Audio-Stability-TEST-Clean.zip'),[IO.Compression.CompressionLevel]::Optimal,$true)
Write-Output "Staged $kit"
Write-Output 'Only two runtime DLLs changed; all 37 executable identities checked. No GitHub publication or acceptance.'
