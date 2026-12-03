param([Parameter(Mandatory=$true)][ValidatePattern('^[a-zA-Z0-9_-]+$')][string]$Name)
$ErrorActionPreference='Stop'
$project='L:\MoroAICraft\ZXMAK2-Redux'
$task=Join-Path $project 'tmp\audio-v105-20261126'
Get-Content L:/MoroAICraft/_docs/WORK_RULES.md | Out-Null
$ws=Get-Content L:/MoroAICraft/_docs/workspace.json -Raw | ConvertFrom-Json
if($ws.projects.'ZXMAK2-Redux'.active -ne $project){throw 'Active path changed'}
Get-Content "$project\AGENTS.md" | Out-Null
Get-Content "$project\STATUS.md" -TotalCount 35 | Out-Null
& C:/Users/Moro/.local/bin/python3.12.exe L:/MoroAICraft/_tools/workspace_guard.py check ZXMAK2-Redux
if($LASTEXITCODE -ne 0){throw 'Guard failed'}
$build="$task\build-$Name"
if(Test-Path -LiteralPath $build){throw 'Preserve prior build'}
& "$task\source\tools\Build.ps1" -Output $build *> "$task\evidence\build-$Name.txt"
if(-not $?){throw 'Build failed'}
foreach($file in Get-ChildItem -LiteralPath $build -Filter '*.dll'){
 $target="$task\candidate\release\Lib\Managed\$($file.Name)"
 if(Test-Path -LiteralPath $target){Copy-Item -LiteralPath $file.FullName -Destination $target}
}
Copy-Item -LiteralPath "$build\ZXMAK2.exe" -Destination "$task\candidate\release\ZXMAK2.exe"
Write-Output "Built private candidate: $build"
