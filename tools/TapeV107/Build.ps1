param([string]$Label='first')
$ErrorActionPreference='Stop'
if($Label -notmatch '^[a-zA-Z0-9_-]+$'){throw 'Invalid label'}
$project='L:\MoroAICraft\ZXMAK2-Redux'; $task="$project\tmp\tape-v107-20261211"
Get-Content 'L:\MoroAICraft\_docs\WORK_RULES.md' | Out-Null
$ws=Get-Content 'L:\MoroAICraft\_docs\workspace.json' -Raw | ConvertFrom-Json
Get-Content "$project\AGENTS.md" | Out-Null
Get-Content "$project\STATUS.md" -TotalCount 80 | Out-Null
if($ws.projects.'ZXMAK2-Redux'.active -ne $project){throw 'Active workspace changed'}
& 'C:\Users\Moro\.local\bin\python3.12.exe' 'L:\MoroAICraft\_tools\workspace_guard.py' check ZXMAK2-Redux
if($LASTEXITCODE -ne 0){throw 'Guard failed'}
$build="$task\build-$Label"
if(Test-Path $build){throw 'Preserve prior build'}
& "$task\source\tools\Build.ps1" -Output $build *> "$task\evidence\build-$Label.txt"
if(-not $?){throw 'Build failed'}
# Change only the three assemblies containing the requested fixes. Retain the
# accepted runtime's audio/CPU/engine/native DLL bytes everywhere else.
$baseline=(Get-ChildItem "$task\baseline" -Directory | Select-Object -First 1).FullName
foreach($dll in Get-ChildItem "$baseline\Lib\Managed" -Filter '*.dll'){
 Copy-Item $dll.FullName "$task\candidate\release\Lib\Managed\$($dll.Name)" -Force
}
foreach($name in @('ZXMAK2.Host.WinForms.dll','ZXMAK2.Hardware.dll','ZXMAK2.Hardware.WinForms.dll')){
 Copy-Item "$build\$name" "$task\candidate\release\Lib\Managed\$name" -Force
}
Copy-Item "$build\ZXMAK2.exe" "$task\candidate\release\ZXMAK2.exe" -Force
Write-Output "Built isolated v107 candidate: $build"
