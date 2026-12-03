$ErrorActionPreference='Stop'
$project='L:\MoroAICraft\ZXMAK2-Redux';$task="$project\tmp\audio-v106-20261202"
$parent="$project\tmp\audio-v105-20261126\kit-r2\Verification\source-files.csv"
$allow=@(
 'src/ZXMAK2.Host/Tools/KeyBinding.cs','src/ZXMAK2.Host/Tools/KeyMultiCondition.cs',
 'src/ZXMAK2.Hardware/Evo/ZxMultiSoundDevice.cs',
 'src/ZXMAK2.Host.WinForms/Views/FormAbout.cs','src/ZXMAK2.Host.WinForms/Views/FormAbout.resx',
 'src/ZXMAK2.Host.WinForms/Views/AudioDiagnosticsForm.cs',
 'src/ZXMAK2.Host.WinForms/Services/AudioDiagnosticReport.cs',
 'src/ZXMAK2/Properties/AssemblyInfo.cs','src/ZXMAK2/ROMS.PAK',
 'src/Libraries/SAASound/SAASound.dll','src/Libraries/SAASound/README.txt',
 'tools/BaseConfConfigTest/BuildForkBootRom.ps1','tools/BaseConfConfigTest/BootRomProbe.cs',
 'tools/AudioV100/Diagnostics/ReportProbe.cs'
)
$changed=@();$known=@{}
foreach($row in Import-Csv $parent){
 $known[$row.File]=$true;$file=Join-Path "$task\source" $row.File
 if(-not(Test-Path $file)){throw "Deleted baseline source: $($row.File)"}
 if((Get-FileHash $file).Hash -ne $row.SHA256){
  if($row.File -notin $allow){throw "Unexpected source change: $($row.File)"}
  $changed+=$row.File
 }
}
foreach($file in Get-ChildItem "$task\source" -Recurse -File){
 $rel=$file.FullName.Substring("$task\source\".Length).Replace('\','/')
 if($rel -match '(^|/)(bin|obj|\.git)(/|$)' -or $known.ContainsKey($rel)){continue}
 if($rel -notmatch '^(V106_SOURCE.txt$|src/Libraries/SAASound/|tools/AudioV106/|docs/releases/(AUDIO_(POST_V105_STAGED_PLAN|V106_WORKER_DECISION)_20261202.txt|REDUX_BRANDING_PLAN_20261202.txt)$)'){throw "Unexpected added source: $rel"}
}
foreach($f in Get-ChildItem "$task\baseline\release\Lib\Native" -File){
 if($f.Name -eq 'SAASound.dll'){continue}
 if((Get-FileHash $f.FullName).Hash -ne (Get-FileHash "$task\candidate\release\Lib\Native\$($f.Name)").Hash){throw "Unrelated native changed $($f.Name)"}
}
'PASS production source allowlist; unchanged native libraries except SAASound; no baseline source deletions.'
$changed
