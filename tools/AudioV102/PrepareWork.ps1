param()
$ErrorActionPreference = 'Stop'
& 'C:\Users\Moro\.local\bin\python3.12.exe' 'L:\MoroAICraft\_tools\workspace_guard.py' check ZXMAK2-Redux
if ($LASTEXITCODE -ne 0) { throw 'Workspace guard failed' }
$task = 'L:\MoroAICraft\ZXMAK2-Redux\tmp\audio-v102-20261123'
if (Test-Path -LiteralPath $task) { throw 'Task already exists; preserve prior work' }
$parent = 'K:\MoroAICraft-Releases\ZXMAK2-Redux\Builds\v101-Audio-Performance-Test-20261113'
$source = Join-Path $parent 'Sources\ZXMAK2-Redux-v101-Test-Source.zip'
$clean = Join-Path $parent 'ZXMAK2-Redux-v101-Audio-Performance-Test-Clean.zip'
if ((Get-FileHash -LiteralPath $source -Algorithm SHA256).Hash -ne 'FD81D96F603EFE3178FF5889EB12D38FF05EE36BF65B7578313DA2D62AD3B9C9') { throw 'Unexpected source archive' }
if ((Get-FileHash -LiteralPath $clean -Algorithm SHA256).Hash -ne 'AE1C7E11FA179C52628DC0AB737AC2C0050419E916EF6BD03D5085E3E636CD84') { throw 'Unexpected runtime archive' }
Add-Type -AssemblyName System.IO.Compression.FileSystem
New-Item -ItemType Directory -Path $task | Out-Null
[System.IO.Compression.ZipFile]::ExtractToDirectory($source, (Join-Path $task 'source'))
[System.IO.Compression.ZipFile]::ExtractToDirectory($clean, (Join-Path $task 'baseline\release'))
[System.IO.Compression.ZipFile]::ExtractToDirectory($clean, (Join-Path $task 'candidate\release'))
foreach ($variant in @('baseline','candidate')) {
    $runtime = Join-Path $task "$variant\release"
    $nested = Join-Path $runtime 'ZXMAK2-Redux-v101-Audio-Performance-Test'
    if (-not (Test-Path -LiteralPath (Join-Path $nested 'ZXMAK2.exe'))) { throw 'Unexpected clean ZIP layout' }
    foreach ($item in Get-ChildItem -LiteralPath $nested -Force) {
        $target = [IO.Path]::GetFullPath((Join-Path $runtime $item.Name))
        if (-not $item.FullName.StartsWith($task+'\',[StringComparison]::OrdinalIgnoreCase) -or
            -not $target.StartsWith($task+'\',[StringComparison]::OrdinalIgnoreCase)) { throw 'Move escapes new task' }
        if (Test-Path -LiteralPath $target) { throw 'Unexpected target collision' }
        Move-Item -LiteralPath $item.FullName -Destination $target
    }
}
New-Item -ItemType Directory -Path (Join-Path $task 'evidence'), (Join-Path $task 'probes') | Out-Null
Write-Output "Prepared $task from SHA-verified v101 source/runtime; originals unchanged."
