$ErrorActionPreference='Stop'
$project='L:\MoroAICraft\ZXMAK2-Redux';$task="$project\tmp\audio-v105-20261126"
Get-Content L:/MoroAICraft/_docs/WORK_RULES.md | Out-Null
Get-Content L:/MoroAICraft/_docs/workspace.json | Out-Null
Get-Content "$project\STATUS.md" -TotalCount 50 | Out-Null
& C:/Users/Moro/.local/bin/python3.12.exe L:/MoroAICraft/_tools/workspace_guard.py check ZXMAK2-Redux
if($LASTEXITCODE -ne 0){throw 'Guard failed'}
if(Test-Path -LiteralPath "$task\build-profile"){throw 'Preserve previous build'}
& "$task\profile-source\tools\Build.ps1" -Output "$task\build-profile" *> "$task\evidence\build-profile.txt"
if(-not $?){throw 'Build failed'}
Copy-Item -LiteralPath "$task\build-profile\ZXMAK2.Hardware.dll" -Destination "$task\profile\release\Lib\Managed\ZXMAK2.Hardware.dll"
foreach($scenario in 'mod','midi','opl3'){
 & "$PSScriptRoot\RunNedo.ps1" -Variant profile -Scenario $scenario -Mode plain -Name idle-counts -Frames 300 *> "$task\evidence\profile-$scenario-console.txt"
 if(-not $?){throw 'Profile guest failed'}
 Get-Content "$task\evidence\nedo-profile-max-$scenario-idle-counts-plain\profile.txt" | Select-String '^COUNTERS'
}
'Counters characterize the workload; instrumented timing is NOT a speed comparison.'
