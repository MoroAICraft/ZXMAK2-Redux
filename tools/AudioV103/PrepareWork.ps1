$ErrorActionPreference='Stop'
& C:/Users/Moro/.local/bin/python3.12.exe L:/MoroAICraft/_tools/workspace_guard.py check ZXMAK2-Redux
if($LASTEXITCODE -ne 0){throw 'Workspace guard failed'}
$task='L:\MoroAICraft\ZXMAK2-Redux\tmp\audio-v103-20261124'
$parent='K:\MoroAICraft-Releases\ZXMAK2-Redux\Builds\v102-Audio-Performance-Test-20261123'
if(Test-Path -LiteralPath $task){throw 'Task exists; preserve previous work'}
$source=Join-Path $parent 'Sources\ZXMAK2-Redux-v102-Test-Source.zip'
$clean=Join-Path $parent 'ZXMAK2-Redux-v102-Audio-Performance-Test-Clean.zip'
if((Get-FileHash -LiteralPath $source).Hash -ne '163540BF837A514AE25ADEEB8D5E7613E197AF2A73563FC46CA32EDF059156B6'){throw 'Source hash mismatch'}
if((Get-FileHash -LiteralPath $clean).Hash -ne '367D05458037E8D45D78069074C85C029C59C910F44B29E95FFEDB986BB219F1'){throw 'Runtime hash mismatch'}
Add-Type -AssemblyName System.IO.Compression.FileSystem
New-Item -ItemType Directory -Path $task | Out-Null
[IO.Compression.ZipFile]::ExtractToDirectory($source,"$task\source")
foreach($variant in @('baseline','candidate')){
 $runtime="$task\$variant\release"
 [IO.Compression.ZipFile]::ExtractToDirectory($clean,$runtime)
 $nested=Join-Path $runtime 'ZXMAK2-Redux-v102-Audio-Performance-Test'
 if(!(Test-Path -LiteralPath "$nested\ZXMAK2.exe")){throw 'Unexpected clean layout'}
 foreach($item in Get-ChildItem -LiteralPath $nested -Force){
  $target=[IO.Path]::GetFullPath((Join-Path $runtime $item.Name))
  if(!$item.FullName.StartsWith($task+'\',[StringComparison]::OrdinalIgnoreCase) -or !$target.StartsWith($task+'\',[StringComparison]::OrdinalIgnoreCase)){throw 'Target escapes task'}
  if(Test-Path -LiteralPath $target){throw 'Collision'}
  Move-Item -LiteralPath $item.FullName -Destination $target
 }
}
New-Item -ItemType Directory -Path "$task\evidence","$task\probes" | Out-Null
Copy-Item -LiteralPath 'L:\MoroAICraft\ZXMAK2-Redux\tmp\audio-v102-20261123\nedo-fixture' -Destination "$task\nedo-fixture" -Recurse
Write-Output "Prepared SHA-verified private v103 work area: $task"
