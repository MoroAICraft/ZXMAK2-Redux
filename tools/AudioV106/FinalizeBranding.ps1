param([string]$Name='final-branding-r2')
$ErrorActionPreference='Stop'
$project='L:\MoroAICraft\ZXMAK2-Redux';$task="$project\tmp\audio-v106-20261202"
Get-Content L:/MoroAICraft/_docs/WORK_RULES.md|Out-Null
Get-Content L:/MoroAICraft/_docs/workspace.json|Out-Null
Get-Content "$project\STATUS.md" -TotalCount 70|Out-Null
& C:/Users/Moro/.local/bin/python3.12.exe L:/MoroAICraft/_tools/workspace_guard.py check ZXMAK2-Redux
if($LASTEXITCODE -ne 0){throw 'Guard failed'}
if($Name -notmatch '^final-branding(-r[0-9]+)?$'){throw 'Invalid check name'}
$out="$task\probes\$Name";if(Test-Path $out){throw 'Preserve previous check'}
New-Item -ItemType Directory $out|Out-Null
$old="$task\baseline\release\ROMS.PAK";$new="$task\branding\ROMS.PAK"
if((Get-FileHash $old).Hash -ne 'D16605DD0352C1691C8F288929A34BF5D45284CC8F795D91A2D3CC687AF5B3DF'){throw 'Parent pack changed'}
if((Get-FileHash $new).Hash -ne 'A79B71DCABAE0B2AB77ACE9D9C44DCECFFD9E764BFB04EC1547E2432E3561469'){throw 'New pack changed'}
Add-Type -AssemblyName System.IO.Compression.FileSystem
$a=[IO.Compression.ZipFile]::OpenRead($old);$b=[IO.Compression.ZipFile]::OpenRead($new)
try{
 if($a.Entries.Count -ne $b.Entries.Count){throw 'Pack entry count changed'}
 foreach($entry in $a.Entries){
  if($entry.FullName -eq 'EVO/zxevo.rom'){continue}
  $other=$b.GetEntry($entry.FullName);if(-not $other){throw 'Missing ROM entry'}
  $x=$entry.Open();$y=$other.Open();$sha=[Security.Cryptography.SHA256]::Create()
  try{$xh=[BitConverter]::ToString($sha.ComputeHash($x));$yh=[BitConverter]::ToString($sha.ComputeHash($y));if($xh -ne $yh){throw "Other ROM entry differs: $($entry.FullName)"}}finally{$x.Dispose();$y.Dispose();$sha.Dispose()}
 }
}finally{$a.Dispose();$b.Dispose()}
$a=[IO.File]::ReadAllBytes("$task\branding\before.bin");$b=[IO.File]::ReadAllBytes("$task\branding\after.bin")
if($a.Length -ne $b.Length){throw 'Unpacked menu length changed'}
$slots=@();$text=[Text.Encoding]::ASCII.GetString($a)
foreach($prefix in 'BaseConf Emu','Boot Emu'){$i=$text.IndexOf(($prefix+' (ZXMAK2-Fork)').PadRight(32),[StringComparison]::Ordinal);if($i -lt 0){throw 'Old label missing'};$slots+=,$i}
$changed=0
for($i=0;$i -lt $a.Length;$i++){
 if($a[$i] -eq $b[$i]){continue};$changed++
 if(-not(($i -ge $slots[0] -and $i -lt $slots[0]+32) -or ($i -ge $slots[1] -and $i -lt $slots[1]+32))){throw 'Menu changed outside label slots'}
}
"PASS all other ROM pack entries; unpacked menu only two32byte label slots, changed bytes=$changed."
$runtime="$task\candidate\release";$lib="$runtime\Lib\Managed"
# Copy only after all v105 exact-identity A/B tests are finished.
Copy-Item $new "$task\source\src\ZXMAK2\ROMS.PAK"
Copy-Item $new "$runtime\ROMS.PAK"
Copy-Item "$task\build-metadata2\Test.exe" "$runtime\Test.exe"
$csc='C:\Windows\Microsoft.NET\Framework\v4.0.30319\csc.exe'
$refs=@('System.Drawing.dll',"$lib\ZXMAK2.Engine.dll","$lib\ZXMAK2.Engine.Cpu.dll","$lib\ZXMAK2.Hardware.dll","$lib\ZXMAK2.Host.dll","$lib\ZXMAK2.Dependency.dll")
$args=@('/nologo','/platform:x86','/optimize+',"/out:$out\BootRomProbe.exe")+@($refs|ForEach-Object {"/r:$_"})+"$task\source\tools\BaseConfConfigTest\BootRomProbe.cs"
& $csc @args
if($LASTEXITCODE -ne 0){throw 'ROM probe compile failed'}
Get-ChildItem $lib -Filter '*.dll'|Copy-Item -Destination $out
Copy-Item $new "$out\ROMS.PAK"
Copy-Item "$runtime\Config" "$out\Config" -Recurse
Copy-Item "$runtime\Resources" "$out\Resources" -Recurse
Copy-Item "$runtime\Test.exe.config" "$out\BootRomProbe.exe.config"
& "$out\BootRomProbe.exe" "$task\branding\before.rom" "$task\branding\after.rom" "$out\ers-redux.png"
if($LASTEXITCODE -ne 0){throw 'Real guest ROM check failed'}
& "$task\source\tools\AudioV101\CheckRuntimeArchitecture.ps1" -Runtime $runtime
if(-not $?){throw 'Final architecture failed'}
& "$PSScriptRoot\AuditChanges.ps1"
if(-not $?){throw 'Scope audit failed'}
'PASS final candidate: exact menu scope, real guest boot/reset, architecture, source audit.'
