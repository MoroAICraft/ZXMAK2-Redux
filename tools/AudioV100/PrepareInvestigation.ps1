param([string]$WorkRoot = 'L:\MoroAICraft\ZXMAK2-Redux\tmp\audio-v100-20261113')
$ErrorActionPreference = 'Stop'
& 'C:\Users\Moro\.local\bin\python3.12.exe' 'L:\MoroAICraft\_tools\workspace_guard.py' check ZXMAK2-Redux
if ($LASTEXITCODE -ne 0) { throw 'Workspace guard failed' }
$project = 'L:\MoroAICraft\ZXMAK2-Redux'
$previous = Join-Path $project 'tmp\audio-diagnostics-099-20261111'
if (Test-Path -LiteralPath $WorkRoot) { throw 'Keep prior results; WorkRoot must be new' }
if ([IO.Path]::GetFullPath($WorkRoot) -ne "$project\tmp\audio-v100-20261113") { throw 'Unexpected work path' }
$base = (& git -C $project rev-parse origin/main).Trim()
if ($base -ne 'c453f270b30a777f49c48638a254c8f9fd522d38') { throw 'Published base changed' }
$clean = 'K:\MoroAICraft-Releases\ZXMAK2-Redux\Milestones\0.99\ZXMAK2-Redux-0.99-Clean.zip'
$baseZip = Join-Path $previous 'base-c453f270.zip'
New-Item -ItemType Directory -Path $WorkRoot | Out-Null
Expand-Archive -LiteralPath $baseZip -DestinationPath "$WorkRoot\source"
foreach ($variant in @('baseline','candidate')) {
    Expand-Archive -LiteralPath $clean -DestinationPath "$WorkRoot\$variant\release"
    $release = [IO.Path]::GetFullPath("$WorkRoot\$variant\release")
    $nested = Join-Path $release 'ZXMAK2-Redux-0.99-Clean'
    foreach ($item in Get-ChildItem -LiteralPath $nested -Force) {
        if (-not $item.FullName.StartsWith($release + '\', [StringComparison]::OrdinalIgnoreCase)) { throw 'Archive item outside scratch runtime' }
        Move-Item -LiteralPath $item.FullName -Destination $release
    }
    New-Item -ItemType Directory -Path "$WorkRoot\$variant\diagnostics" | Out-Null
}
Copy-Item -LiteralPath "$previous\seed" -Destination "$WorkRoot\seed" -Recurse
Copy-Item -LiteralPath "$previous\profiles" -Destination "$WorkRoot\profiles" -Recurse
New-Item -ItemType Directory -Path "$WorkRoot\inputs" | Out-Null
Copy-Item -LiteralPath 'L:\Work_two\ZX\ZX_IMG\flash_test_redux\TESTING_PLAYER\FXM\Fuxoft - Alla Turca.fxm' -Destination "$WorkRoot\inputs\AllaTurca.fxm"
Get-FileHash -LiteralPath "$WorkRoot\inputs\AllaTurca.fxm"
Write-Output "Prepared isolated exact $base at $WorkRoot; user media unchanged."
