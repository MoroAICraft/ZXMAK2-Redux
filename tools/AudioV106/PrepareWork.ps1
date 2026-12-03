$ErrorActionPreference='Stop'
$project='L:\MoroAICraft\ZXMAK2-Redux'
Get-Content L:/MoroAICraft/_docs/WORK_RULES.md | Out-Null
$ws=Get-Content L:/MoroAICraft/_docs/workspace.json -Raw | ConvertFrom-Json
Get-Content "$project\AGENTS.md" | Out-Null
Get-Content "$project\STATUS.md" -TotalCount 50 | Out-Null
if($ws.projects.'ZXMAK2-Redux'.active -ne $project){throw 'Active path changed'}
& C:/Users/Moro/.local/bin/python3.12.exe L:/MoroAICraft/_tools/workspace_guard.py check ZXMAK2-Redux
if($LASTEXITCODE -ne 0){throw 'Guard failed'}
$task="$project\tmp\audio-v106-20261202"
$parent="$project\tmp\audio-v105-20261126"
$kit="$parent\kit-r2"
if(Test-Path -LiteralPath $task){throw 'Preserve previous work'}
if(Get-ChildItem 'K:/MoroAICraft-Releases/ZXMAK2-Redux/Builds' -Directory -Filter 'v106*'){throw 'Version already allocated'}
foreach($entry in @(@('source-r2','source-files.csv'),@('kit-r2\ZXMAK2-Redux-v105-Audio-Headroom-Test','runtime-files.csv'))){
 foreach($row in Import-Csv "$kit\Verification\$($entry[1])"){
  if((Get-FileHash -LiteralPath (Join-Path "$parent\$($entry[0])" $row.File)).Hash -ne $row.SHA256){throw "Parent mismatch: $($row.File)"}
 }
}
New-Item -ItemType Directory -Path "$task\evidence","$task\probes","$task\baseline","$task\candidate" | Out-Null
Copy-Item -LiteralPath "$parent\source-r2" -Destination "$task\source" -Recurse
foreach($v in 'baseline','candidate'){
 Copy-Item -LiteralPath "$kit\ZXMAK2-Redux-v105-Audio-Headroom-Test" -Destination "$task\$v\release" -Recurse
}
Copy-Item -LiteralPath "$parent\fixtures" -Destination "$task\fixtures" -Recurse
Copy-Item -LiteralPath "$project\tmp\audio-v100-20261113\profiles" -Destination "$task\profiles" -Recurse
foreach($name in 'fixture-inputs.json','fixture-manifest.csv'){
 Copy-Item -LiteralPath "$parent\evidence\$name" -Destination "$task\evidence\$name"
}
Copy-Item -LiteralPath "$kit\Verification\source-files.csv" -Destination "$task\evidence\parent-source-files.csv"
Copy-Item -LiteralPath "$kit\Verification\runtime-files.csv" -Destination "$task\evidence\parent-runtime-files.csv"
Get-ChildItem "$task\fixtures" -Recurse -File | ForEach-Object {
 [pscustomobject]@{File=$_.FullName.Substring($task.Length+1);Size=$_.Length;SHA256=(Get-FileHash -LiteralPath $_.FullName).Hash}
} | Export-Csv "$task\evidence\fixtures-start.csv" -NoTypeInformation -Encoding UTF8
'PASS exact v105 source/runtime verified and copied. Only disposable fixtures. User approval 2026-12-02; v106 is work, not release/acceptance.' | Set-Content "$task\evidence\START.txt" -Encoding UTF8
Get-Content "$task\evidence\START.txt"
