$ErrorActionPreference='Stop'
$project='L:\MoroAICraft\ZXMAK2-Redux'
Get-Content L:/MoroAICraft/_docs/WORK_RULES.md | Out-Null
$ws=Get-Content L:/MoroAICraft/_docs/workspace.json -Raw | ConvertFrom-Json
Get-Content "$project\AGENTS.md" | Out-Null
Get-Content "$project\STATUS.md" -TotalCount 75 | Out-Null
if($ws.projects.'ZXMAK2-Redux'.active -ne $project){throw 'Active path changed'}
& C:/Users/Moro/.local/bin/python3.12.exe L:/MoroAICraft/_tools/workspace_guard.py check ZXMAK2-Redux
if($LASTEXITCODE -ne 0){throw 'Guard failed'}
$task="$project\tmp\audio-v105-20261126"
$base="$project\tmp\audio-v104-20261126\checkpoint-checked-r3"
if(Test-Path -LiteralPath $task){throw 'Preserve previous work'}
$expected=@{'v104-Internal-Source.zip'='41767716DD1EE980F1F977AD149C929C7A98F2C933EC087825D3C8556A824E4A';'v104-Internal-Runtime.zip'='23D3CF237E800FE70BAB022F98A4DB036278800D431473FBEA05E6F456EA991D'}
foreach($name in $expected.Keys){if((Get-FileHash -LiteralPath "$base\$name").Hash -ne $expected[$name]){throw 'Baseline changed'}}
foreach($receipt in 'CHECKPOINT_VERIFIED.txt','REBUILD_VERIFIED.txt'){if(-not(Test-Path -LiteralPath "$base\$receipt")){throw 'Missing baseline completion gate'}}
Add-Type -AssemblyName System.IO.Compression.FileSystem
New-Item -ItemType Directory -Path "$task\evidence","$task\probes" | Out-Null
[IO.Compression.ZipFile]::ExtractToDirectory("$base\v104-Internal-Source.zip","$task\source")
foreach($variant in 'baseline','candidate'){
 [IO.Compression.ZipFile]::ExtractToDirectory("$base\v104-Internal-Runtime.zip","$task\$variant\release")
}
foreach($row in Import-Csv -LiteralPath "$base\source-files.csv"){
 if((Get-FileHash -LiteralPath (Join-Path "$task\source" $row.File)).Hash -ne $row.SHA256){throw 'Extracted source mismatch'}
}
foreach($variant in 'baseline','candidate'){
 foreach($row in Import-Csv -LiteralPath "$base\runtime-files.csv"){
  if((Get-FileHash -LiteralPath (Join-Path "$task\$variant\release" $row.File)).Hash -ne $row.SHA256){throw 'Extracted runtime mismatch'}
 }
}
# Only already frozen disposable test media. No installed/user-mounted directory.
Copy-Item -LiteralPath "$project\tmp\audio-v104-20261126\fixtures" -Destination "$task\fixtures" -Recurse
foreach($name in 'fixture-inputs.json','fixture-manifest.csv'){
 Copy-Item -LiteralPath "$project\tmp\audio-v104-20261126\evidence\$name" -Destination "$task\evidence\$name"
}
Write-Output "PASS exact v104 source/runtime extracted into $task; baseline remains immutable"
