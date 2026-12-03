$ErrorActionPreference='Stop'
$project='L:\MoroAICraft\ZXMAK2-Redux';$task="$project\tmp\audio-v106-20261202";$gui="$task\gui-test"
Get-Content L:/MoroAICraft/_docs/WORK_RULES.md|Out-Null
Get-Content L:/MoroAICraft/_docs/workspace.json|Out-Null
Get-Content "$project\STATUS.md" -TotalCount 65|Out-Null
& C:/Users/Moro/.local/bin/python3.12.exe L:/MoroAICraft/_tools/workspace_guard.py check ZXMAK2-Redux
if($LASTEXITCODE -ne 0){throw 'Guard failed'}
if(Test-Path $gui){throw 'Preserve earlier GUI fixture'}
$runtime="$task\candidate\release"
if((Get-Item "$runtime\ZXMAK2.exe").VersionInfo.FileVersion -ne '0.106.0.0'){throw 'Not final candidate'}
New-Item -ItemType Directory $gui|Out-Null
foreach($name in 'Lib','Resources','Config','ZXMAK2.exe','ZXMAK2.exe.config','Test.exe','Test.exe.config','ROMS.PAK','boot.zip'){
 Copy-Item "$runtime\$name" "$gui\$name" -Recurse
}
Copy-Item "$task\fixtures\saa" "$gui\TestMedia" -Recurse
$profile=[xml](Get-Content "$task\profiles\pair.vmz" -Raw)
foreach($node in @($profile.SelectNodes('//Device'))){
 if($node.GetAttribute('type') -eq 'ZXMAK2.Hardware.General.AYCHRV, ZXMAK2.Hardware'){$node.SetAttribute('type','ZXMAK2.Hardware.Evo.AYCHRV, ZXMAK2.Hardware')}
}
$sd=$profile.SelectSingleNode("//Device[contains(@type,'ZsdPentEvo')]")
$sd.SetAttribute('sdSource','HostFolder');$sd.SetAttribute('sdPath','TestMedia')
$profile.Save("$gui\ZXMAK2.vmz")
Write-Output "Private ordinary EXE with independent MUSIC006.SAA/NedoOS/OmniPlayer: $gui"
Write-Output 'Before launch, edit ONLY TestMedia/bin/autoexec.bat via apply_patch to wizcfg.com -S then gp.com.'
