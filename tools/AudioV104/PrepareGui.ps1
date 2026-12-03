$ErrorActionPreference='Stop'
$project='L:\MoroAICraft\ZXMAK2-Redux';$task="$project\tmp\audio-v104-20261126";$gui="$task\gui-test"
Get-Content L:/MoroAICraft/_docs/WORK_RULES.md | Out-Null
$ws=Get-Content L:/MoroAICraft/_docs/workspace.json -Raw | ConvertFrom-Json
if($ws.projects.'ZXMAK2-Redux'.active -ne $project){throw 'Active path changed'}
Get-Content "$project\STATUS.md" -TotalCount 45 | Out-Null
& C:/Users/Moro/.local/bin/python3.12.exe L:/MoroAICraft/_tools/workspace_guard.py check ZXMAK2-Redux
if($LASTEXITCODE -ne 0){throw 'Guard failed'}
if(Test-Path -LiteralPath $gui){throw 'Preserve existing GUI fixture'}
$runtime="$task\candidate\release"
if((Get-Item "$runtime\ZXMAK2.exe").VersionInfo.FileVersion -ne '0.104.0.0'){throw 'Final candidate not yet built'}
New-Item -ItemType Directory -Path $gui | Out-Null
foreach($name in @('Lib','Resources','Config','ZXMAK2.exe','ZXMAK2.exe.config','Test.exe','Test.exe.config','ROMS.PAK','boot.zip')){
 Copy-Item -LiteralPath "$runtime\$name" -Destination "$gui\$name" -Recurse
}
Copy-Item -LiteralPath "$task\fixtures\mod" -Destination "$gui\TestMedia" -Recurse
$profile=[xml](Get-Content -LiteralPath "$task\evidence\nedo-candidate-max-mod-exact-final-plain\profile.vmz" -Raw)
$sd=$profile.SelectSingleNode("//Device[contains(@type,'ZsdPentEvo')]")
$sd.SetAttribute('sdSource','HostFolder');$sd.SetAttribute('sdPath','TestMedia')
$profile.Save("$gui\ZXMAK2.vmz")
Write-Output "Prepared actual EXE with independent NedoOS/MOD fixture: $gui"
