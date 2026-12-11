param([string]$Variant='baseline',[string]$Quick='1',[string]$Auto='1',[string]$L='0',[switch]$Empty,[string]$Label='')
$ErrorActionPreference='Stop'
$task='L:\MoroAICraft\ZXMAK2-Redux\tmp\tape-v107-20261211'
if($Variant -eq 'baseline') { $runtime=(Get-ChildItem "$task\baseline" -Directory | Select-Object -First 1).FullName }
elseif($Variant -eq 'candidate') { $runtime="$task\candidate\release" }
else { throw 'Unknown variant' }
$refs=@(Get-ChildItem "$runtime\Lib\Managed" -Filter 'ZXMAK2*.dll' | ForEach-Object {'/r:'+$_.FullName})
& 'C:\Windows\Microsoft.NET\Framework\v4.0.30319\csc.exe' /nologo /optimize+ /platform:x86 /r:System.Drawing.dll /r:System.Windows.Forms.dll "/out:$runtime\TapeMenuProbe.exe" @refs "$PSScriptRoot\TapeMenuProbe.cs" "$task\source\src\PortableBootstrap.cs"
if($LASTEXITCODE -ne 0){throw 'Probe compile failed'}
Copy-Item "$runtime\Test.exe.config" "$runtime\TapeMenuProbe.exe.config" -Force
$output="$task\evidence\$Variant-q$Quick-a$Auto-l$L"
if($Empty){$output+='-empty'}
if($Label){if($Label -notmatch '^[a-zA-Z0-9_-]+$'){throw 'Invalid label'};$output+='-'+$Label}
if(Test-Path $output){throw 'Preserve prior evidence'}
New-Item -ItemType Directory $output | Out-Null
$previousPath=$env:PATH
Push-Location $runtime
try {
 $env:PATH="$runtime\Lib\Native;"+$env:PATH
 & "$runtime\TapeMenuProbe.exe" $Quick $Auto $L $output $(if($Empty){'empty'}else{'tape'}) *> "$output\run.txt"
 $code=$LASTEXITCODE
 Get-Content "$output\run.txt"
 Write-Output "Probe exit=$code"
 if($code -ne 0){throw 'Menu probe failed'}
}finally{Pop-Location;$env:PATH=$previousPath}
