$ErrorActionPreference = 'Stop'
$project = 'L:\MoroAICraft\ZXMAK2-Redux'
Get-Content 'L:\MoroAICraft\_docs\WORK_RULES.md' | Out-Null
$ws = Get-Content 'L:\MoroAICraft\_docs\workspace.json' -Raw | ConvertFrom-Json
Get-Content "$project\AGENTS.md" | Out-Null
Get-Content "$project\STATUS.md" -TotalCount 80 | Out-Null
if ($ws.projects.'ZXMAK2-Redux'.active -ne $project) { throw 'Active workspace changed' }
& 'C:\Users\Moro\.local\bin\python3.12.exe' 'L:\MoroAICraft\_tools\workspace_guard.py' check ZXMAK2-Redux
if ($LASTEXITCODE -ne 0) { throw 'Workspace guard failed' }
$task = "$project\tmp\tape-v107-20261211"
$parent = 'K:\MoroAICraft-Releases\ZXMAK2-Redux\Milestones\0.106'
if (Test-Path -LiteralPath $task) { throw 'Preserve existing task' }
if (Get-ChildItem 'K:\MoroAICraft-Releases\ZXMAK2-Redux\Builds' -Directory -Filter 'v107*') { throw 'Version already allocated' }
$expected = @{
 'ZXMAK2-Redux-0.106-Clean.zip' = '392AD101EEAAD4673928B7D5F4EC7C4D2B364C6F770E7FA7F79B689DB9DCD1B8'
 'ZXMAK2-Redux-0.106-Source.zip' = '83EC2EFDAEB77ADAD279D14D765C66EC431DC29ECB5F53C92E1C3D8A97A897C2'
}
foreach ($name in $expected.Keys) {
 if ((Get-FileHash -LiteralPath "$parent\$name").Hash -ne $expected[$name]) { throw "Parent mismatch: $name" }
}
Add-Type -AssemblyName System.IO.Compression.FileSystem
New-Item -ItemType Directory "$task\evidence", "$task\probes", "$task\baseline", "$task\candidate" | Out-Null
[IO.Compression.ZipFile]::ExtractToDirectory("$parent\ZXMAK2-Redux-0.106-Source.zip", "$task\source")
[IO.Compression.ZipFile]::ExtractToDirectory("$parent\ZXMAK2-Redux-0.106-Clean.zip", "$task\baseline")
$runtime = @(Get-ChildItem "$task\baseline" -Directory)
if ($runtime.Count -ne 1 -or !(Test-Path "$($runtime[0].FullName)\ZXMAK2.exe")) { throw 'Unexpected clean archive layout' }
Copy-Item -LiteralPath $runtime[0].FullName -Destination "$task\candidate\release" -Recurse
Write-Output "Verified accepted v106 archives; isolated source/runtime prepared: $task"
