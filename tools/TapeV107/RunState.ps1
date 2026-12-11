param([string]$Label='final')
$ErrorActionPreference='Stop'
$task='L:\MoroAICraft\ZXMAK2-Redux\tmp\tape-v107-20261211'
$runtime="$task\candidate\release"
$refs=@(Get-ChildItem "$runtime\Lib\Managed" -Filter 'ZXMAK2*.dll' | ForEach-Object {'/r:'+$_.FullName})
& 'C:\Windows\Microsoft.NET\Framework\v4.0.30319\csc.exe' /nologo /optimize+ /platform:x86 /r:System.Drawing.dll /r:System.Windows.Forms.dll "/out:$runtime\StateProbe.exe" @refs "$PSScriptRoot\StateProbe.cs" "$task\source\src\PortableBootstrap.cs"
if($LASTEXITCODE -ne 0){throw 'State probe compile failed'}
Copy-Item "$runtime\Test.exe.config" "$runtime\StateProbe.exe.config" -Force
$previousPath=$env:PATH
Push-Location $runtime
try {
 $env:PATH="$runtime\Lib\Native;"+$env:PATH
 & "$runtime\StateProbe.exe" "$task\evidence\baseline-q1-a1-l0\generated-menu.tap" "$task\evidence\renderer-$Label" *> "$task\evidence\state-$Label.txt"
 $code=$LASTEXITCODE; Get-Content "$task\evidence\state-$Label.txt"
 if($code -ne 0){throw 'State probe failed'}
}finally{Pop-Location;$env:PATH=$previousPath}
